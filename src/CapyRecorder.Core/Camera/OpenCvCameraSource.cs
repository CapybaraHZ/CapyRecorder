using System.Diagnostics;
using System.Runtime.InteropServices;
using CapyRecorder.Core.Capture;
using OpenCvSharp;

namespace CapyRecorder.Core.Camera;

/// <summary>
/// OpenCvSharp4 摄像头采集（backend 顺序 DSHOW → MSMF → 默认，见 architecture.md D6 / §7.1）。
/// 独立线程持续 Read，只保留最新帧（单槽覆盖）；Mat → BGRA 手写转换，不依赖 OpenCvSharp4.Extensions。
/// </summary>
public sealed class OpenCvCameraSource : ICameraSource
{
    public const string ErrorCameraUnavailable = "CAPY-CAM-001";

    private readonly int _requestedWidth;
    private readonly int _requestedHeight;

    private readonly object _gate = new();
    private FrameBuffer _latest;
    private bool _hasFrame;
    private bool _opened;
    private volatile bool _dead;
    private string _lastError;

    private Thread _thread;
    private volatile bool _stop;
    private readonly ManualResetEventSlim _openSignal = new(false);

    // 只有在采集线程里访问：连续失败次数、复用缓冲
    private byte[] _convertBuffer;
    private byte[] _publishBuffer;

    public OpenCvCameraSource(int requestedWidth = 1280, int requestedHeight = 720)
    {
        _requestedWidth = requestedWidth;
        _requestedHeight = requestedHeight;
    }

    /// <summary>连续 Read 失败达到该次数即判定设备失效并释放句柄（§7.1：30 帧）。</summary>
    public int ConsecutiveFailureLimit { get; set; } = 30;

    public bool IsAlive => _opened && !_dead;

    public string LastError
    {
        get { lock (_gate) return _lastError; }
    }

    public bool TryOpen(int deviceIndex, out string errorCode)
    {
        errorCode = null;
        if (_thread != null) return _opened;

        _stop = false;
        _dead = false;
        _openSignal.Reset();
        _thread = new Thread(() => CaptureLoop(deviceIndex))
        {
            IsBackground = true,
            Name = "CapyRecorder.Camera"
        };
        _thread.Start();

        // 打开设备可能要 1–3 秒；等 6 秒仍未就绪按不可用处理，但线程会继续自愈（失败即置 dead）
        bool signaled = _openSignal.Wait(TimeSpan.FromSeconds(6));
        if (!signaled || !_opened)
        {
            errorCode = ErrorCameraUnavailable;
            return false;
        }

        return true;
    }

    public bool TryGetLatest(out FrameBuffer frame)
    {
        lock (_gate)
        {
            if (_hasFrame)
            {
                frame = _latest;
                return true;
            }
        }

        frame = default;
        return false;
    }

    /// <summary>
    /// 枚举设备名。OpenCV 没有跨后端可靠的设备名 API，这里用"能否打开"探测前 N 个索引。
    /// 调用一次约需数百毫秒，只应在 UI 打开设置页时调用。
    /// </summary>
    public IReadOnlyList<string> EnumerateDeviceNames()
    {
        var names = new List<string>();
        for (int i = 0; i < 5; i++)
        {
            bool ok = false;
            try
            {
                using var cap = new VideoCapture(i, VideoCaptureAPIs.DSHOW);
                ok = cap.IsOpened();
            }
            catch
            {
                ok = false;
            }

            if (ok) names.Add($"摄像头 {i}");
        }

        return names;
    }

    private void CaptureLoop(int deviceIndex)
    {
        VideoCapture cap = null;
        var frame = new Mat();
        try
        {
            cap = OpenWithFallback(deviceIndex);
            if (cap == null)
            {
                Fail("摄像头打开失败（DSHOW/MSMF/默认后端均不可用）");
                return;
            }

            _opened = true;
            SignalOpen();

            int failures = 0;
            while (!_stop)
            {
                bool ok;
                try
                {
                    ok = cap.Read(frame) && !frame.Empty();
                }
                catch (Exception)
                {
                    ok = false;
                }

                if (!ok)
                {
                    failures++;
                    if (failures >= ConsecutiveFailureLimit)
                    {
                        // 设备被占用/拔出：置 dead，画中画停止但不影响录制（§7.1 降级矩阵）
                        Fail($"摄像头连续 {failures} 次读取失败，已释放");
                        return;
                    }

                    Thread.Sleep(5);
                    continue;
                }

                failures = 0;
                Publish(frame);
            }
        }
        catch (Exception ex)
        {
            Fail("摄像头采集异常：" + ex.Message);
        }
        finally
        {
            try { frame.Dispose(); } catch { }
            try { cap?.Release(); } catch { }
            try { cap?.Dispose(); } catch { }
            SignalOpen();
        }
    }

    private VideoCapture OpenWithFallback(int deviceIndex)
    {
        // DSHOW 对 USB 摄像头兼容最好；MSMF 次之；最后让 OpenCV 自己挑
        var backends = new[] { VideoCaptureAPIs.DSHOW, VideoCaptureAPIs.MSMF, VideoCaptureAPIs.ANY };
        foreach (var api in backends)
        {
            VideoCapture cap = null;
            try
            {
                cap = new VideoCapture(deviceIndex, api);
                if (!cap.IsOpened())
                {
                    cap.Dispose();
                    continue;
                }

                // 请求分辨率，但不校验是否生效（本机实测只给 640×480，见 §7.1）
                try
                {
                    cap.Set(VideoCaptureProperties.FrameWidth, _requestedWidth);
                    cap.Set(VideoCaptureProperties.FrameHeight, _requestedHeight);
                    // 摄像头内部缓冲置 1，尽量降低"旧帧延迟"
                    cap.Set(VideoCaptureProperties.BufferSize, 1);
                }
                catch
                {
                    // 部分后端不支持这些属性，忽略
                }

                return cap;
            }
            catch
            {
                try { cap?.Dispose(); } catch { }
            }
        }

        return null;
    }

    /// <summary>Mat → BGRA32 手写转换（支持 8UC3 / 8UC4 / 8UC1），只保留最新一帧。</summary>
    private void Publish(Mat mat)
    {
        if (!mat.IsContinuous())
        {
            using var clone = mat.Clone();
            PublishCore(clone);
            return;
        }

        PublishCore(mat);
    }

    private void PublishCore(Mat mat)
    {
        int w = mat.Width;
        int h = mat.Height;
        if (w <= 0 || h <= 0) return;

        int channels = mat.Channels();
        int stride = w * 4;
        long need = (long)stride * h;
        if (_convertBuffer == null || _convertBuffer.LongLength != need) _convertBuffer = new byte[need];

        int pixelCount = w * h;
        int rawLen = pixelCount * channels;

        switch (channels)
        {
            case 3:
            case 4:
            case 1:
                break;
            default:
                return;  // 不支持的通道数（如 2 通道 YUY），直接丢帧
        }

        var raw = new byte[rawLen];
        Marshal.Copy(mat.Data, raw, 0, rawLen);

        byte[] dst = _convertBuffer;
        switch (channels)
        {
            case 3:
                for (int i = 0, s = 0, d = 0; i < pixelCount; i++, s += 3, d += 4)
                {
                    dst[d] = raw[s];
                    dst[d + 1] = raw[s + 1];
                    dst[d + 2] = raw[s + 2];
                    dst[d + 3] = 255;
                }

                break;
            case 4:
                Buffer.BlockCopy(raw, 0, dst, 0, (int)need);
                break;
            case 1:
                for (int i = 0, d = 0; i < pixelCount; i++, d += 4)
                {
                    byte g = raw[i];
                    dst[d] = g;
                    dst[d + 1] = g;
                    dst[d + 2] = g;
                    dst[d + 3] = 255;
                }

                break;
        }

        // 单槽覆盖：把写满的缓冲交给读者，自己换一块干净的，避免读方看到半帧
        var published = _convertBuffer;
        _convertBuffer = _publishBuffer;
        _publishBuffer = published;

        lock (_gate)
        {
            _latest = new FrameBuffer(w, h, stride, published, Stopwatch.GetTimestamp());
            _hasFrame = true;
        }
    }

    /// <summary>唤醒 TryOpen 的等待方；Dispose 之后（事件已释放）静默忽略。</summary>
    private void SignalOpen()
    {
        try { _openSignal.Set(); } catch (ObjectDisposedException) { }
    }

    private void Fail(string message)
    {
        _dead = true;
        lock (_gate) _lastError = message;
        SignalOpen();
    }

    public void Dispose()
    {
        _stop = true;
        var t = _thread;
        if (t != null && t.IsAlive && t.ManagedThreadId != Environment.CurrentManagedThreadId)
        {
            // Read() 可能阻塞在驱动里，给 2 秒；超时就让后台线程自行结束（IsBackground=true）
            t.Join(TimeSpan.FromSeconds(2));
        }

        _thread = null;
        _hasFrame = false;
        lock (_gate)
        {
            _latest = default;
            _hasFrame = false;
        }

        _openSignal.Dispose();
    }
}
