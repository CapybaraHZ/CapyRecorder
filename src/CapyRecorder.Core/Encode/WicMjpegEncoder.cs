using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CapyRecorder.Core.Capture;

namespace CapyRecorder.Core.Encode;

/// <summary>帧编码器：把 BGRA 帧压成可直接进容器的 JPEG 字节。</summary>
public interface IVideoEncoder
{
    byte[] Encode(FrameBuffer frame, int quality);
}

/// <summary>
/// WIC <see cref="JpegBitmapEncoder"/> 编码（复用 ScreenCast/Core/JpegEncoder.cs 的做法，architecture.md D3）。
/// 编码后按 §6.4 做 <c>AVI1</c> 标记原地改写：部分老播放器/采集卡工具链要求 MJPG 的 APP0 用 'AVI1'。
/// </summary>
public sealed class WicMjpegEncoder : IVideoEncoder
{
    /// <summary>AVI 要求宽高为偶数；奇数由调用方（RecordingEngine）在开始前对齐。</summary>
    public byte[] Encode(FrameBuffer frame, int quality)
    {
        if (!frame.IsValid) throw new ArgumentException("帧数据无效", nameof(frame));

        // 钉住 BGRA 数组后用 IntPtr 重载建 BitmapSource：
        // 否则 BitmapSource.Create(byte[]) 会再整块拷一份（1080p 是 8 MB/帧，白白多一次内存带宽）
        var handle = System.Runtime.InteropServices.GCHandle.Alloc(frame.Bgra, System.Runtime.InteropServices.GCHandleType.Pinned);
        try
        {
            IntPtr scan0 = System.Runtime.InteropServices.Marshal.UnsafeAddrOfPinnedArrayElement(frame.Bgra, 0);
            var source = BitmapSource.Create(
                frame.Width,
                frame.Height,
                96,
                96,
                PixelFormats.Bgr32,
                null,
                scan0,
                frame.Stride * frame.Height,
                frame.Stride);

            var encoder = new JpegBitmapEncoder { QualityLevel = Math.Clamp(quality, 1, 100) };
            encoder.Frames.Add(BitmapFrame.Create(source));

            using var ms = new MemoryStream(256 * 1024);
            encoder.Save(ms);
            var bytes = ms.ToArray();

            JpegMarkers.ApplyAvi1Marker(bytes);
            return bytes;
        }
        finally
        {
            handle.Free();
        }
    }
}

/// <summary>JPEG 标记改写工具（architecture.md §6.4）。</summary>
public static class JpegMarkers
{
    /// <summary>
    /// 若 JPEG 以 <c>FFD8 FFE0 &lt;len&gt; 'JFIF' 00</c> 开头，把 4 个字符原地改成 'AVI1'。
    /// 两者长度完全一致，因此 chunk 长度不变，不需要重排文件。
    /// </summary>
    public static bool ApplyAvi1Marker(byte[] jpeg)
    {
        if (jpeg == null || jpeg.Length < 12) return false;
        if (jpeg[0] != 0xFF || jpeg[1] != 0xD8 || jpeg[2] != 0xFF || jpeg[3] != 0xE0) return false;
        if (jpeg[6] != (byte)'J' || jpeg[7] != (byte)'F' || jpeg[8] != (byte)'I' || jpeg[9] != (byte)'F') return false;

        jpeg[6] = (byte)'A';
        jpeg[7] = (byte)'V';
        jpeg[8] = (byte)'I';
        jpeg[9] = (byte)'1';
        return true;
    }
}
