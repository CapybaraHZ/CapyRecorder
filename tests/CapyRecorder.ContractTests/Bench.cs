using System.Diagnostics;
using CapyRecorder.Core.Capture;
using CapyRecorder.Core.Compose;
using CapyRecorder.Core.Encode;

namespace CapyRecorder.ContractTests;

/// <summary>
/// 逐项耗时基准（诊断用）：抓屏 / 合成 / 编码分别计时，并对比"钉住内存的 Bitmap"与普通 Bitmap 的 DrawImage 差异。
/// 用法：<c>dotnet run -c Debug -- --bench</c> 与 <c>-c Release</c> 各跑一次，Debug 下数值会明显偏高（JIT 未优化）。
/// </summary>
public static class Bench
{
    public static int Run()
    {
        Console.WriteLine();
        Console.WriteLine($"==== 逐项耗时基准（Debug/Release 差异大，请两种配置都看）====");
        Console.WriteLine($"逻辑核数：{Environment.ProcessorCount}");

        // 内存带宽基线：8 MB 整块拷贝（1080p BGRA 一帧就是 8 MB）。
        // 如果这一项都要 20 ms，说明整机内存带宽约 400 MB/s，任何 1080p30 管线都不可能达标。
        var m1 = new byte[8 * 1024 * 1024];
        var m2 = new byte[8 * 1024 * 1024];
        Report("Buffer.BlockCopy 8 MB", TimeMs(20, () => Buffer.BlockCopy(m1, 0, m2, 0, m1.Length)));

        using var capture = new GdiScreenCapture();
        var monitors = capture.GetMonitors();
        Console.WriteLine($"显示器：{string.Join(" | ", monitors.Select(m => $"{m.Index}:{m.DeviceName} {m.Width}x{m.Height}"))}");

        int monitorIndex = monitors.Count > 0 ? monitors[0].Index : 0;

        // 预热
        for (int i = 0; i < 3; i++) capture.TryCapture(monitorIndex, out _, out _);

        var captureTimes = new List<double>();
        FrameBuffer last = default;
        for (int i = 0; i < 30; i++)
        {
            var sw = Stopwatch.StartNew();
            capture.TryCapture(monitorIndex, out FrameBuffer frame, out _);
            sw.Stop();
            if (frame.IsValid) last = frame;
            captureTimes.Add(sw.Elapsed.TotalMilliseconds);
        }

        if (!last.IsValid)
        {
            Console.WriteLine("抓屏失败，无法继续基准");
            return 1;
        }

        Console.WriteLine($"源分辨率：{last.Width}x{last.Height}");
        Report("抓屏 BitBlt(SRCCOPY)+Copy", captureTimes);

        // 对比 CAPTUREBLT（含分层窗口）
        capture.IncludeLayeredWindows = true;
        for (int i = 0; i < 2; i++) capture.TryCapture(monitorIndex, out _, out _);
        var captureBltTimes = new List<double>();
        for (int i = 0; i < 20; i++)
        {
            var sw = Stopwatch.StartNew();
            capture.TryCapture(monitorIndex, out _, out _);
            sw.Stop();
            captureBltTimes.Add(sw.Elapsed.TotalMilliseconds);
        }

        Report("抓屏 BitBlt(SRCCOPY|CAPTUREBLT)", captureBltTimes);
        capture.IncludeLayeredWindows = false;
        for (int i = 0; i < 2; i++) capture.TryCapture(monitorIndex, out _, out _);

        foreach (var (outW, outH) in new[] { (640, 360), (1280, 720), (1920, 1080) })
        {
            RunComposeEncode(last, outW, outH);
        }

        RunDrawImageVariants(last);
        return 0;
    }

    private static void RunComposeEncode(FrameBuffer screen, int outW, int outH)
    {
        Console.WriteLine();
        Console.WriteLine($"—— 输出 {outW}x{outH} ——");

        using var composer = new SoftwareFrameComposer();
        composer.Configure(outW, outH,
            new WatermarkOptions(true, "CapyRecorder {date} {time} {device4}", 22, 18) { DeviceCode = "B4BE-45EB-CDFD-86DB" },
            new CameraOverlayOptions(true, outW / 4, outH / 4, OverlayCorner.BottomRight) { MirrorHorizontal = true });

        // 合成用的假摄像头帧（640x480）
        var camBytes = new byte[640 * 480 * 4];
        Array.Fill(camBytes, (byte)0x80);
        var camera = new FrameBuffer(640, 480, 640 * 4, camBytes, 0);

        var encoder = new WicMjpegEncoder();

        for (int i = 0; i < 5; i++)
        {
            var warm = composer.Compose(screen, camera, DateTime.UtcNow);
            _ = encoder.Encode(warm, 75);
        }

        var composeTimes = new List<double>();
        var encodeTimes = new List<double>();
        FrameBuffer composed = default;

        for (int i = 0; i < 30; i++)
        {
            var sw = Stopwatch.StartNew();
            composed = composer.Compose(screen, camera, DateTime.UtcNow.AddMilliseconds(i * 33));
            sw.Stop();
            composeTimes.Add(sw.Elapsed.TotalMilliseconds);

            sw.Restart();
            _ = encoder.Encode(composed, 75);
            sw.Stop();
            encodeTimes.Add(sw.Elapsed.TotalMilliseconds);
        }

        Report("合成（缩放+画中画+水印混合）", composeTimes);
        Report("编码（WIC JPEG q75）", encodeTimes);
        Console.WriteLine($"        水印层单次重绘：{composer.LastOverlayRenderMs:F2} ms（每 1 秒一次）");
    }

    /// <summary>比较"钉住托管数组的 Bitmap"与"GDI+ 自建 Bitmap"的 DrawImage 开销，找出合成慢的根因。</summary>
    private static void RunDrawImageVariants(FrameBuffer screen)
    {
        Console.WriteLine();
        Console.WriteLine("—— DrawImage 变体（判断钉住内存是否拖慢 GDI+）——");

        int sw0 = screen.Width, sh0 = screen.Height;
        var pinnedSrcHandle = System.Runtime.InteropServices.GCHandle.Alloc(screen.Bgra, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            using var pinnedSrc = new System.Drawing.Bitmap(sw0, sh0, screen.Stride, System.Drawing.Imaging.PixelFormat.Format32bppRgb,
                pinnedSrcHandle.AddrOfPinnedObject());

            foreach (var (outW, outH) in new[] { (1920, 1080), (1280, 720) })
            {
                // A) 钉住内存的源 + 钉住内存的目标
                var dstBytes = new byte[outW * outH * 4];
                var dstHandle = System.Runtime.InteropServices.GCHandle.Alloc(dstBytes, System.Runtime.InteropServices.GCHandleType.Pinned);
                try
                {
                    using var pinnedDst = new System.Drawing.Bitmap(outW, outH, outW * 4,
                        System.Drawing.Imaging.PixelFormat.Format32bppRgb, dstHandle.AddrOfPinnedObject());
                    using var g = System.Drawing.Graphics.FromImage(pinnedDst);
                    g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                    g.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighSpeed;
                    var rect = new System.Drawing.Rectangle(0, 0, outW, outH);
                    var srcRect = new System.Drawing.Rectangle(0, 0, sw0, sh0);

                    Report($"钉住→钉住 {outW}x{outH}", TimeMs(20, () => g.DrawImage(pinnedSrc, rect, srcRect, System.Drawing.GraphicsUnit.Pixel)));
                }
                finally
                {
                    dstHandle.Free();
                }

                // B) GDI+ 自建的源与目标
                using var managedSrc = new System.Drawing.Bitmap(sw0, sh0, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                using var managedDst = new System.Drawing.Bitmap(outW, outH, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                using var g2 = System.Drawing.Graphics.FromImage(managedDst);
                g2.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                g2.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                g2.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                g2.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighSpeed;
                var rect2 = new System.Drawing.Rectangle(0, 0, outW, outH);
                var srcRect2 = new System.Drawing.Rectangle(0, 0, sw0, sh0);
                Report($"普通→普通 {outW}x{outH}", TimeMs(20, () => g2.DrawImage(managedSrc, rect2, srcRect2, System.Drawing.GraphicsUnit.Pixel)));

                // C) 最近邻（InterpolationMode.NearestNeighbor）走钉住路径
                var dstBytes2 = new byte[outW * outH * 4];
                var dstHandle2 = System.Runtime.InteropServices.GCHandle.Alloc(dstBytes2, System.Runtime.InteropServices.GCHandleType.Pinned);
                try
                {
                    using var pinnedDst2 = new System.Drawing.Bitmap(outW, outH, outW * 4,
                        System.Drawing.Imaging.PixelFormat.Format32bppRgb, dstHandle2.AddrOfPinnedObject());
                    using var g3 = System.Drawing.Graphics.FromImage(pinnedDst2);
                    g3.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                    g3.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Low;
                    g3.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                    g3.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighSpeed;
                    var rect3 = new System.Drawing.Rectangle(0, 0, outW, outH);
                    Report($"钉住 Low(最近邻) {outW}x{outH}", TimeMs(20, () => g3.DrawImage(pinnedSrc, rect3, new System.Drawing.Rectangle(0, 0, sw0, sh0), System.Drawing.GraphicsUnit.Pixel)));
                }
                finally
                {
                    dstHandle2.Free();
                }
            }
        }
        finally
        {
            pinnedSrcHandle.Free();
        }
    }

    private static List<double> TimeMs(int iterations, Action action)
    {
        var list = new List<double>(iterations);
        for (int i = 0; i < 2; i++) action();
        for (int i = 0; i < iterations; i++)
        {
            var sw = Stopwatch.StartNew();
            action();
            sw.Stop();
            list.Add(sw.Elapsed.TotalMilliseconds);
        }

        return list;
    }

    private static void Report(string name, List<double> times)
    {
        var ordered = times.OrderBy(x => x).ToList();
        double avg = times.Average();
        double p50 = ordered[ordered.Count / 2];
        Console.WriteLine($"        {name,-28} 平均 {avg,7:F2} ms · p50 {p50,7:F2} · 最大 {ordered[^1],7:F2}");
    }
}
