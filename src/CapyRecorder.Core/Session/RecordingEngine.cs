using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CapyRecorder.Core.Audio;
using CapyRecorder.Core.Camera;
using CapyRecorder.Core.Capture;
using CapyRecorder.Core.Compose;
using CapyRecorder.Core.Data;
using CapyRecorder.Core.Encode;
using CapyRecorder.Core.Interop;
using CapyRecorder.Core.Licensing;
using CapyRecorder.Core.Mux;

namespace CapyRecorder.Core.Session;

/// <summary>
/// 录制引擎：抓屏线程 + 合成/编码/写盘线程（architecture.md §5.1）。
///
/// 线程模型：
/// <list type="bullet">
/// <item>抓屏线程 A：按 fps 定时 <see cref="IScreenCapture.TryCapture"/> → 单槽覆盖（编码慢就丢最新帧，不排队）。</item>
/// <item>编码线程 B：按 fps 定时取最新帧 → 合成 → JPEG → muxer；落后时用"重复上一帧的同一 JPEG 字节"补齐时间轴。</item>
/// <item>NAudio 回调线程（若干）：推音频进环形缓冲；<see cref="AudioMixerPipeline.PumpFrame"/> 每帧取定长 PCM。</item>
/// </list>
///
/// 授权门控（§5.4 + 主理人口径）：未激活/已过期 <b>直接返回错误、不创建文件</b>；
/// 有效授权下按 <see cref="Entitlement.MaxWidth"/> / <see cref="Entitlement.WatermarkForced"/> 裁剪请求参数。
/// </summary>
public sealed class RecordingEngine : IAsyncDisposable
{
    /// <summary>授权门控：未激活时拒绝录制（本实现新增的错误码，architecture.md §12 表里没有对应项）。</summary>
    public const string ErrorNotActivated = "CAPY-LIC-000";

    public const string ErrorExpired = "CAPY-LIC-005";
    public const string ErrorDeviceMismatch = "CAPY-LIC-004";
    public const string ErrorTampered = "CAPY-LIC-003";
    public const string ErrorDiskFull = "CAPY-MUX-001";
    public const string ErrorCaptureFailed = "CAPY-CAP-001";
    public const string ErrorEncodeFailed = "CAPY-ENC-001";

    /// <summary>剩余空间低于该值时停止并保存（lead 口径：200 MB）。</summary>
    public const long LowDiskThresholdBytes = 200L * 1024 * 1024;

    private readonly object _gate = new();
    private readonly List<string> _files = new();

    private RecordingRequest _request;
    private string _sessionId = "";
    private int _width;
    private int _height;
    private int _fps;
    private int _quality;

    private IScreenCapture _capture;
    private ICameraSource _camera;
    private AudioMixerPipeline _audio;
    private SoftwareFrameComposer _composer;
    private IVideoEncoder _encoder;
    private AviMuxer _muxer;
    private HotkeyGuard _hotkeys;

    private Thread _captureThread;
    private Thread _encodeThread;

    private volatile bool _running;
    private volatile bool _paused;
    private volatile bool _stopRequested;
    private StopReason _stopReason = StopReason.UserStop;
    private string _errorCode;

    // 单槽最新帧
    private FrameBuffer _latestFrame;
    private long _frameSeq;
    private long _lastUsedSeq = -1;

    private byte[] _audioBuffer;
    private byte[] _lastJpeg;
    private long _encodedFrames;
    private long _droppedFrames;
    private long _completedSegmentBytes;
    private int _segmentIndex;
    private byte[] _previewBuffer;

    private TaskCompletionSource<RecordingResult> _completion;
    private RecordingResult _result;
    private DateTime _startedUtc;
    private volatile int _captureFailures;
    private long _lastCaptureErrorTicks;
    private long _lastDiskCheckTicks;

    public event EventHandler<RecordingStats> StatsChanged;
    public event EventHandler<EngineError> Error;
    public event EventHandler<PreviewFrame> PreviewReady;

    /// <summary>录制中（含暂停状态）。</summary>
    public bool IsRecording => _running;

    public bool IsPaused => _paused;

    public string SessionId => _sessionId;

    public IReadOnlyList<string> Files
    {
        get { lock (_gate) return _files.ToArray(); }
    }

    public AviMuxOptions CurrentMuxOptions => _muxer?.Options;

    /// <summary>
    /// 开始录制。返回的 Task 在录制结束时（StopAsync 调用、放量超限、磁盘不足或致命错误）完成，
    /// 与 <see cref="StopAsync"/> 返回同一个 <see cref="RecordingResult"/>；
    /// 因此 <c>var result = await engine.StartAsync(req, ct)</c> 就是"录到停为止"。
    /// 开始阶段的失败（未激活、磁盘不足、输出路径不可写）会立即完成并给出 ErrorCode，且<b>不创建文件</b>。
    /// </summary>
    public Task<RecordingResult> StartAsync(RecordingRequest request, CancellationToken ct)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));

        lock (_gate)
        {
            if (_running) throw new InvalidOperationException("已在录制中");

            _completion = new TaskCompletionSource<RecordingResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _files.Clear();
            _encodedFrames = 0;
            _droppedFrames = 0;
            _completedSegmentBytes = 0;
            _segmentIndex = 0;
            _lastUsedSeq = -1;
            _latestFrame = default;
            _frameSeq = 0;
            _lastJpeg = null;
            _errorCode = null;
            _stopRequested = false;
            _paused = false;
            _captureFailures = 0;
        }

        var failure = Prepare(request);
        if (failure != null)
        {
            CleanupResources();
            _result = failure;
            _completion.TrySetResult(failure);
            ct.Register(() => { });   // 已结束，注册空回调保持签名一致
            return _completion.Task;
        }

        _running = true;
        _startedUtc = DateTime.UtcNow;

        StartThreads();

        // 取消令牌：取消即视为"用户停止"
        if (ct.CanBeCanceled)
        {
            ct.Register(() => _ = StopAsync(StopReason.UserStop));
        }

        return _completion.Task;
    }

    /// <summary>开始前的校验与资源创建。失败返回结果对象（无文件、带 ErrorCode）。</summary>
    private RecordingResult Prepare(RecordingRequest request)
    {
        var ent = request.Entitlement ?? Entitlement.UnlicensedDefault();

        // 1) 授权门控：未激活/过期/被篡改 → 直接返回，不创建任何文件
        if (ent.Status != LicenseStatus.Active)
        {
            string code = ent.Status switch
            {
                LicenseStatus.Expired => ErrorExpired,
                LicenseStatus.DeviceMismatch => ErrorDeviceMismatch,
                LicenseStatus.Tampered => ErrorTampered,
                _ => ErrorNotActivated
            };
            return FailResult(code, StopReason.LicenseLimit, "未激活或授权无效，无法开始录制");
        }

        // 2) 参数裁剪：分辨率上限、强制水印（§5.4）
        int width = request.TargetWidth;
        int height = request.TargetHeight;
        if (ent.MaxWidth > 0 && width > ent.MaxWidth)
        {
            double scale = ent.MaxWidth / (double)width;
            width = ent.MaxWidth;
            height = (int)Math.Round(height * scale);
        }

        width = Math.Max(2, width & ~1);      // AVI 要求偶数
        height = Math.Max(2, height & ~1);

        int fps = request.Fps is >= 5 and <= 60 ? request.Fps : 30;
        int quality = Math.Clamp(request.JpegQuality, 1, 100);

        var watermark = request.Watermark ?? new WatermarkOptions(true, "", 18, 16);
        if (ent.WatermarkForced && !watermark.Enabled)
        {
            watermark = watermark with { Enabled = true };
        }

        // 3) 磁盘空间
        string dir = string.IsNullOrWhiteSpace(request.OutputDirectory) ? AppPaths.DefaultOutputDirectory : request.OutputDirectory;
        try
        {
            Directory.CreateDirectory(dir);
        }
        catch (Exception ex)
        {
            return FailResult(ErrorDiskFull, StopReason.DiskFull, "输出目录不可用：" + ex.Message);
        }

        long freeBytes = GetFreeBytes(dir);
        if (freeBytes >= 0 && freeBytes < LowDiskThresholdBytes)
        {
            return FailResult(ErrorDiskFull, StopReason.DiskFull, "磁盘剩余空间不足 200 MB");
        }

        _request = request;
        _width = width;
        _height = height;
        _fps = fps;
        _quality = quality;
        _sessionId = string.IsNullOrWhiteSpace(request.SessionId) ? Guid.NewGuid().ToString("n") : request.SessionId;

        // 4) 音频先初始化：决定 AVI 是否有音轨（dwStreams=1/2）
        var audio = new AudioMixerPipeline();
        bool hasAudio;
        try
        {
            hasAudio = audio.TryInitialize(fps, request.WantSystemAudio, request.WantMicrophone,
                out AudioFormatInfo audioFormat, out string audioWarning);
            if (!hasAudio)
            {
                // 两路都关或都失败：无音轨，录制继续（§7.2 最后一行）
                audio.Dispose();
                audio = null;
                if (!string.IsNullOrEmpty(audioWarning))
                {
                    RaiseError(audioWarning, "本次录制无音频（系统声/麦克风均不可用）", false);
                }
            }
            else if (!string.IsNullOrEmpty(audioWarning))
            {
                RaiseError(audioWarning, "音频部分可用", false);
            }
        }
        catch (Exception ex)
        {
            audio.Dispose();
            RaiseError(AudioMixerPipeline.WarnSourceLost, "音频初始化失败：" + ex.Message, false);
            audio = null;
            hasAudio = false;
        }

        _audio = audio;

        // 5) 容器
        string firstPath = BuildSegmentPath(dir, 0);
        var muxOptions = new AviMuxOptions(width, height, fps, hasAudio ? audio.OutputFormat : null, request.MaxSegmentBytes);
        try
        {
            _muxer = new AviMuxer(firstPath, muxOptions);
            lock (_gate) _files.Add(firstPath);
        }
        catch (AviMuxException ex)
        {
            return FailResult(ex.Code, StopReason.DiskFull, ex.Message);
        }

        _audioBuffer = hasAudio ? new byte[audio.BytesPerVideoFrame] : null;

        // 6) 合成与编码
        _composer = new SoftwareFrameComposer();
        _composer.Configure(width, height, watermark, request.Overlay ?? new CameraOverlayOptions(false, 320, 180, OverlayCorner.BottomRight));
        _encoder = new WicMjpegEncoder();

        // 7) 抓屏 / 摄像头 / 按键限制（全部可降级，不影响开始）
        _capture = new GdiScreenCapture();
        try
        {
            _camera = CameraFactory.Create(request.Overlay?.Enabled ?? false, request.CameraDeviceIndex, out string camError);
            if (!string.IsNullOrEmpty(camError))
            {
                RaiseError(camError, "摄像头不可用，已跳过画中画", false);
            }
        }
        catch (Exception ex)
        {
            _camera = new NullCameraSource("摄像头初始化失败：" + ex.Message);
        }

        if (request.EnableHotkeyGuard)
        {
            try
            {
                _hotkeys = new HotkeyGuard(request.HotkeyOptions);
                _hotkeys.UnlockRequested += (_, _) =>
                {
                    RaiseError("CAPY-HOTKEY-001", "按键限制已解除（Ctrl+Alt+Shift+F12）", false);
                    _ = StopAsync(StopReason.UserStop);
                };
                if (!_hotkeys.TryInstall())
                {
                    RaiseError("CAPY-HOTKEY-002", "按键限制安装失败：" + (_hotkeys.LastError ?? "未知原因"), false);
                    _hotkeys.Dispose();
                    _hotkeys = null;
                }
            }
            catch (Exception ex)
            {
                RaiseError("CAPY-HOTKEY-002", "按键限制安装异常：" + ex.Message, false);
                _hotkeys = null;
            }
        }

        return null;
    }

    private void StartThreads()
    {
        _captureThread = new Thread(CaptureLoop) { IsBackground = true, Name = "CapyRecorder.Capture" };
        _encodeThread = new Thread(EncodeLoop) { IsBackground = true, Name = "CapyRecorder.Encode" };
        _captureThread.Start();
        _encodeThread.Start();
    }

    // ---------------- 抓屏线程 ----------------

    private void CaptureLoop()
    {
        var sw = Stopwatch.StartNew();
        double period = 1000.0 / Math.Max(1, _fps);
        double nextDue = 0;

        while (_running && !_stopRequested)
        {
            if (_paused)
            {
                Thread.Sleep(15);
                nextDue = sw.Elapsed.TotalMilliseconds;
                continue;
            }

            double now = sw.Elapsed.TotalMilliseconds;
            if (now < nextDue)
            {
                WaitUntil(sw, nextDue);
            }
            else if (now > nextDue + period * 3)
            {
                nextDue = now;   // 落后太多就重新对齐，避免补偿性连拍
            }

            try
            {
                if (_capture.TryCapture(_request.MonitorIndex, out FrameBuffer frame, out string code))
                {
                    _captureFailures = 0;
                    lock (_gate)
                    {
                        _latestFrame = frame;
                        _frameSeq++;
                    }
                }
                else
                {
                    HandleCaptureFailure(code);
                }
            }
            catch (Exception ex)
            {
                HandleCaptureFailure(ErrorCaptureFailed + ":" + ex.Message);
            }

            nextDue += period;
        }
    }

    private void HandleCaptureFailure(string code)
    {
        int failures = Interlocked.Increment(ref _captureFailures);

        // 1 Hz 限流：锁屏时不要每秒刷几十条错误
        long now = Stopwatch.GetTimestamp();
        if (now - Interlocked.Read(ref _lastCaptureErrorTicks) > Stopwatch.Frequency)
        {
            Interlocked.Exchange(ref _lastCaptureErrorTicks, now);
            RaiseError(string.IsNullOrEmpty(code) ? ErrorCaptureFailed : code, "当前无法抓屏（可能已锁屏或显示器布局变化）", failures >= 30);
        }

        if (failures >= 30)
        {
            // 约 1 秒完全抓不到画面：按致命错误停止，但保留已录部分
            _ = StopAsync(StopReason.CaptureFatal);
        }
    }

    // ---------------- 编码线程 ----------------

    /// <summary>
    /// 编码线程：按墙钟推进"应写帧号"，落后就用重复帧补齐（§5.2），
    /// 这样即使某台机器编码慢，AVI 的播放时长仍等于真实录制时长。
    /// </summary>
    private void EncodeLoop()
    {
        var sw = Stopwatch.StartNew();
        double period = 1000.0 / Math.Max(1, _fps);
        double pausedMs = 0;
        double pauseStart = -1;

        var lastStats = 0.0;
        TimeSpan lastCpu = SafeCpuTime();
        double lastPreviewMs = -1;
        double previewInterval = 1000.0 / Math.Clamp(_request.PreviewFps <= 0 ? 5 : _request.PreviewFps, 1, 30);
        long lastStatsFrames = 0;
        long lastStatsFresh = 0;

        while (_running && !_stopRequested)
        {
            if (_paused)
            {
                if (pauseStart < 0) pauseStart = sw.Elapsed.TotalMilliseconds;
                Thread.Sleep(15);
                continue;
            }

            if (pauseStart >= 0)
            {
                // 暂停期间不推进时间轴：恢复后 AVI 里不会出现"暂停的空洞"
                pausedMs += sw.Elapsed.TotalMilliseconds - pauseStart;
                pauseStart = -1;
                lastStats = sw.Elapsed.TotalMilliseconds - pausedMs;
                lastCpu = SafeCpuTime();
                lastStatsFrames = Interlocked.Read(ref _encodedFrames);
                lastStatsFresh = Interlocked.Read(ref _freshFrames);
            }

            double activeMs = sw.Elapsed.TotalMilliseconds - pausedMs;
            long target = (long)(activeMs / period);

            try
            {
                Tick(target, ref lastPreviewMs, previewInterval);
            }
            catch (AviMuxException ex)
            {
                RaiseError(ex.Code, ex.Message, true);
                _errorCode = ex.Code;
                _ = StopAsync(ex.Code == AviMuxer.ErrorNotSeekable ? StopReason.CaptureFatal : StopReason.DiskFull);
                break;
            }
            catch (Exception ex)
            {
                // 单帧异常（编码失败等）计丢帧继续，不让整场录制挂掉
                Interlocked.Increment(ref _droppedFrames);
                RaiseError(ErrorEncodeFailed, "画面编码失败，已跳过一帧：" + ex.Message, false);
            }

            // 睡到下一次真正需要写帧的时刻（不做无意义的高频唤醒）
            double nextDue = (Interlocked.Read(ref _encodedFrames) + 1) * period + pausedMs;
            double remain = nextDue - sw.Elapsed.TotalMilliseconds;
            if (remain > 0.5) Thread.Sleep((int)Math.Min(15, remain));
            else if (remain > 0) Thread.SpinWait(300);

            // 1 Hz 统计 + 时长/磁盘检查
            double statsActiveMs = sw.Elapsed.TotalMilliseconds - pausedMs;
            if (statsActiveMs - lastStats >= 1000)
            {
                double seconds = (statsActiveMs - lastStats) / 1000.0;
                long totalFrames = Interlocked.Read(ref _encodedFrames);
                long freshFrames = Interlocked.Read(ref _freshFrames);
                int fpsNow = seconds > 0 ? (int)Math.Round((totalFrames - lastStatsFrames) / seconds) : 0;
                int realFps = seconds > 0 ? (int)Math.Round((freshFrames - lastStatsFresh) / seconds) : 0;
                lastStatsFrames = totalFrames;
                lastStatsFresh = freshFrames;
                lastStats = statsActiveMs;

                var cpuNow = SafeCpuTime();
                double cpuPercent = 0;
                if (seconds > 0 && cpuNow > lastCpu)
                {
                    cpuPercent = Math.Round((cpuNow - lastCpu).TotalMilliseconds / (seconds * 1000) / Environment.ProcessorCount * 100, 1);
                }

                lastCpu = cpuNow;
                LastCpuPercent = cpuPercent;

                var stats = new RecordingStats(fpsNow, cpuPercent, Interlocked.Read(ref _droppedFrames), CurrentBytes(), Duration());
                try { StatsChanged?.Invoke(this, stats); } catch { }
                _ = realFps;

                CheckDurationLimit();
                CheckDisk();
            }
        }
    }

    /// <summary>落后多少帧以上才先用"重复帧"补齐（重复帧几乎零成本，只写容器和音频）。</summary>
    private const int CatchUpGap = 1;

    /// <summary>单次 tick 最多补多少重复帧（防御性上限，正常不会触发）。</summary>
    private const int MaxDuplicateBurst = 60;

    private long _freshFrames;

    /// <summary>
    /// 推进到"应写帧号"。策略（§5.2 的强化版）：
    /// 落后 &gt; <see cref="CatchUpGap"/> 帧时先快速写重复帧补齐时间轴（只花容器+音频写入的代价），
    /// 然后最多再写一帧真正"新"的（合成+编码）。这样即使机器编码慢，AVI 时长仍等于真实时长，
    /// 只是画面会冻在最近一帧上——这与"宁可掉帧也不让时间轴错位"的取舍一致。
    /// </summary>
    private void Tick(long target, ref double lastPreviewMs, double previewInterval)
    {
        int guard = 0;
        while (Interlocked.Read(ref _encodedFrames) < target - CatchUpGap && guard++ < MaxDuplicateBurst && !_stopRequested)
        {
            if (!WriteDuplicateFrame()) return;
        }

        if (Interlocked.Read(ref _encodedFrames) < target && !_stopRequested)
        {
            WriteOneFrame(ref lastPreviewMs, previewInterval);
        }
    }

    /// <summary>写一帧"重复上一帧"，返回 false 表示还没有任何可用帧。</summary>
    private bool WriteDuplicateFrame()
    {
        var jpeg = _lastJpeg;
        if (jpeg == null) return false;

        _muxer.WriteVideoFrame(jpeg);
        if (_audio != null)
        {
            _audio.PumpFrame(_audioBuffer);
            _muxer.WriteAudioBlock(_audioBuffer);
        }

        Interlocked.Increment(ref _encodedFrames);
        Interlocked.Increment(ref _droppedFrames);

        if (_muxer.NeedsRollover) RolloverSegment();
        return true;
    }

    private void WriteOneFrame(ref double lastPreviewMs, double previewInterval)
    {
        FrameBuffer screen;
        long seq;
        lock (_gate)
        {
            screen = _latestFrame;
            seq = _frameSeq;
        }

        byte[] jpeg;
        FrameBuffer composed = default;
        bool fresh = false;

        if (screen.IsValid && seq != _lastUsedSeq)
        {
            _camera.TryGetLatest(out FrameBuffer cam);
            composed = _composer.Compose(screen, cam, DateTime.UtcNow);
            jpeg = _encoder.Encode(composed, _quality);
            _lastUsedSeq = seq;
            _lastJpeg = jpeg;
            fresh = true;
        }
        else if (_lastJpeg != null)
        {
            // 抓屏/编码落后：用"上一帧同一 JPEG 字节"补齐时间轴，保证 AVI 帧数 = 墙钟时长（§5.2）
            jpeg = _lastJpeg;
            Interlocked.Increment(ref _droppedFrames);
        }
        else
        {
            return;   // 还没抓到任何一帧：本帧不写，等抓屏线程
        }

        _muxer.WriteVideoFrame(jpeg);
        if (_audio != null)
        {
            _audio.PumpFrame(_audioBuffer);
            _muxer.WriteAudioBlock(_audioBuffer);
        }

        Interlocked.Increment(ref _encodedFrames);
        if (fresh) Interlocked.Increment(ref _freshFrames);

        // 预览（默认 5 fps；缩略 JPEG，避免每帧推全尺寸）
        if (_request.EnablePreview && composed.IsValid && previewInterval > 0)
        {
            double elapsedMs = frameElapsedMs();
            if (lastPreviewMs < 0 || elapsedMs - lastPreviewMs >= previewInterval)
            {
                lastPreviewMs = elapsedMs;
                PushPreview(composed);
            }
        }

        // 分段（1.8 GB）
        if (_muxer.NeedsRollover) RolloverSegment();
    }

    private double frameElapsedMs() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency * 1000.0;

    private void PushPreview(FrameBuffer frame)
    {
        try
        {
            int targetW = Math.Clamp(_request.PreviewWidth, 80, 1280);
            if (targetW >= frame.Width) targetW = frame.Width;
            int targetH = Math.Max(1, (int)Math.Round(frame.Height * (targetW / (double)frame.Width)));
            int stride = targetW * 4;
            long need = (long)stride * targetH;

            if (_previewBuffer == null || _previewBuffer.LongLength != need) _previewBuffer = new byte[need];

            // 最近邻缩放（缩略图不需要高质量）
            for (int y = 0; y < targetH; y++)
            {
                int sy = (int)((long)y * frame.Height / targetH);
                int srcRow = sy * frame.Stride;
                int dstRow = y * stride;
                for (int x = 0; x < targetW; x++)
                {
                    int sx = (int)((long)x * frame.Width / targetW);
                    int s = srcRow + sx * 4;
                    int d = dstRow + x * 4;
                    _previewBuffer[d] = frame.Bgra[s];
                    _previewBuffer[d + 1] = frame.Bgra[s + 1];
                    _previewBuffer[d + 2] = frame.Bgra[s + 2];
                    _previewBuffer[d + 3] = 255;
                }
            }

            var source = BitmapSource.Create(targetW, targetH, 96, 96, PixelFormats.Bgr32, null, _previewBuffer, stride);
            var encoder = new JpegBitmapEncoder { QualityLevel = 60 };
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var ms = new MemoryStream(targetW * targetH);
            encoder.Save(ms);

            PreviewReady?.Invoke(this, new PreviewFrame(targetW, targetH, stride, ms.ToArray(), true, Stopwatch.GetTimestamp()));
        }
        catch
        {
            // 预览失败绝不能影响录制
        }
    }

    private void RolloverSegment()
    {
        var stats = _muxer.Complete();
        _completedSegmentBytes += stats.FileBytes;
        _muxer.Dispose();

        _segmentIndex++;
        string dir = Path.GetDirectoryName(_files.Count > 0 ? _files[0] : AppPaths.DefaultOutputDirectory) ?? AppPaths.DefaultOutputDirectory;
        string path = BuildSegmentPath(dir, _segmentIndex);
        var options = new AviMuxOptions(_width, _height, _fps, _audio?.OutputFormat, _request.MaxSegmentBytes);
        _muxer = new AviMuxer(path, options);
        lock (_gate) _files.Add(path);
    }

    private void CheckDurationLimit()
    {
        int limit = _request.Entitlement?.MaxDurationSeconds ?? 0;
        if (limit <= 0) return;
        if (Duration().TotalSeconds >= limit)
        {
            _errorCode ??= "CAPY-LIC-007";   // 放量上限（时长）
            _ = StopAsync(StopReason.LicenseLimit);
        }
    }

    private void CheckDisk()
    {
        long now = Stopwatch.GetTimestamp();
        if (now - Interlocked.Read(ref _lastDiskCheckTicks) < Stopwatch.Frequency * 5) return;
        Interlocked.Exchange(ref _lastDiskCheckTicks, now);

        string dir = Path.GetDirectoryName(_files.Count > 0 ? _files[0] : AppPaths.DefaultOutputDirectory) ?? AppPaths.DefaultOutputDirectory;
        long free = GetFreeBytes(dir);
        if (free >= 0 && free < LowDiskThresholdBytes)
        {
            _errorCode ??= ErrorDiskFull;
            _ = StopAsync(StopReason.DiskFull);
        }
    }

    private TimeSpan Duration() => TimeSpan.FromSeconds(Interlocked.Read(ref _encodedFrames) / (double)Math.Max(1, _fps));

    private long CurrentBytes()
    {
        long done = Interlocked.Read(ref _completedSegmentBytes);
        long current = 0;
        try { current = _muxer?.EstimatedBytes ?? 0; } catch { }
        return done + current;
    }

    // ---------------- 停止 ----------------

    /// <summary>暂停：不写帧、不推进时间轴（恢复后 AVI 里不会出现"暂停期间"的空洞帧）。</summary>
    public void Pause() => _paused = true;

    public void Resume() => _paused = false;

    public Task<RecordingResult> StopAsync(StopReason reason)
    {
        lock (_gate)
        {
            if (_completion == null) return Task.FromResult(_result ?? FailResult(ErrorNotActivated, reason, "未开始录制"));
            if (!_running && _result != null) return Task.FromResult(_result);
            _stopRequested = true;
            _running = false;
            _stopReason = reason;
        }

        try
        {
            JoinThread(_captureThread, 3000);
            JoinThread(_encodeThread, 8000);
        }
        catch
        {
            // 线程卡在驱动里：继续收尾，已写内容仍要保存
        }

        var result = Finalize(reason);
        _result = result;
        _completion.TrySetResult(result);
        return Task.FromResult(result);
    }

    private RecordingResult Finalize(StopReason reason)
    {
        long fileBytes = 0;
        int audioBytes = 0;
        try
        {
            if (_muxer != null)
            {
                var stats = _muxer.Complete();
                fileBytes = stats.FileBytes;
                audioBytes = (int)stats.TotalAudioBytes;
                _muxer.Dispose();
                _muxer = null;
            }
        }
        catch (Exception ex)
        {
            RaiseError(ErrorDiskFull, "收尾写入失败，已保留可播放部分：" + ex.Message, true);
            _errorCode ??= ErrorDiskFull;
        }

        CleanupResources();

        long totalBytes = Interlocked.Read(ref _completedSegmentBytes) + fileBytes;
        var duration = Duration();
        var result = new RecordingResult(
            _sessionId,
            Files,
            duration,
            totalBytes,
            reason,
            new RecordingStats((int)Math.Round(Interlocked.Read(ref _encodedFrames) / Math.Max(1.0, duration.TotalSeconds)),
                LastCpuPercent, Interlocked.Read(ref _droppedFrames), totalBytes, duration),
            _errorCode);

        _ = audioBytes;
        return result;
    }

    private double LastCpuPercent;

    private void CleanupResources()
    {
        try { _hotkeys?.Dispose(); } catch { }
        _hotkeys = null;

        try { _camera?.Dispose(); } catch { }
        _camera = null;

        try { _capture?.Dispose(); } catch { }
        _capture = null;

        try { _audio?.Dispose(); } catch { }
        _audio = null;

        try { _composer?.Dispose(); } catch { }
        _composer = null;

        try { _muxer?.Dispose(); } catch { }
        _muxer = null;
    }

    private RecordingResult FailResult(string code, StopReason reason, string message)
    {
        RaiseError(code, message, true);
        return new RecordingResult(_sessionId ?? "", Array.Empty<string>(), TimeSpan.Zero, 0, reason,
            new RecordingStats(0, 0, 0, 0, TimeSpan.Zero), code);
    }

    private string BuildSegmentPath(string directory, int segmentIndex)
    {
        string sessionId = _sessionId ?? Guid.NewGuid().ToString("n");
        DateTime stamp = _startedUtc == default ? DateTime.Now : _startedUtc.ToLocalTime();
        string baseName = $"CapyRecorder_{stamp:yyyyMMdd_HHmmss}_{sessionId[..Math.Min(6, sessionId.Length)]}";
        string suffix = segmentIndex <= 0 ? "" : $"_p{segmentIndex + 1}";
        string path = Path.Combine(directory, baseName + suffix + ".avi");

        // 同一秒连点两次：绝不覆盖已有文件（§12 幂等 2）
        int n = 2;
        while (File.Exists(path))
        {
            path = Path.Combine(directory, baseName + suffix + "_" + n++ + ".avi");
        }

        return path;
    }

    private static long GetFreeBytes(string directory)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(directory));
            if (string.IsNullOrEmpty(root)) return -1;
            var drive = new DriveInfo(root);
            return drive.IsReady ? drive.AvailableFreeSpace : -1;
        }
        catch
        {
            return -1;
        }
    }

    private static TimeSpan SafeCpuTime()
    {
        try { return Process.GetCurrentProcess().TotalProcessorTime; }
        catch { return TimeSpan.Zero; }
    }

    private static void JoinThread(Thread thread, int timeoutMs)
    {
        if (thread == null || !thread.IsAlive) return;
        if (thread.ManagedThreadId == Environment.CurrentManagedThreadId) return;
        thread.Join(timeoutMs);
    }

    private static void WaitUntil(Stopwatch sw, double dueMs)
    {
        while (true)
        {
            double remain = dueMs - sw.Elapsed.TotalMilliseconds;
            if (remain <= 0) return;
            if (remain > 2.5) Thread.Sleep((int)Math.Min(15, remain - 1));
            else Thread.SpinWait(400);
        }
    }

    private void RaiseError(string code, string message, bool fatal)
    {
        try { Error?.Invoke(this, new EngineError(code, message, fatal)); } catch { }
    }

    public async ValueTask DisposeAsync()
    {
        if (_running) await StopAsync(StopReason.AppExit).ConfigureAwait(false);
        CleanupResources();
    }
}
