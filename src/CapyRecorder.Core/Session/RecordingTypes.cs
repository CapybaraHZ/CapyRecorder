using CapyRecorder.Core.Compose;
using CapyRecorder.Core.Licensing;

namespace CapyRecorder.Core.Session;

/// <summary>录制请求（architecture.md §4.7 的形状）。追加字段用 init 属性，构造顺序不变。</summary>
public sealed record RecordingRequest(
    int MonitorIndex, int TargetWidth, int TargetHeight, int Fps, int JpegQuality,
    string OutputDirectory, bool WantSystemAudio, bool WantMicrophone, int CameraDeviceIndex,
    WatermarkOptions Watermark, CameraOverlayOptions Overlay, Entitlement Entitlement)
{
    /// <summary>分段阈值（RIFF 上限 4 GiB 的安全值），到阈值就关当前 writer 开新段。</summary>
    public long MaxSegmentBytes { get; init; } = 1_800_000_000;

    /// <summary>是否启用按键限制（Win 键 / Alt+Tab 等）。</summary>
    public bool EnableHotkeyGuard { get; init; }

    public Interop.HotkeyGuardOptions HotkeyOptions { get; init; }

    /// <summary>是否推预览帧（4–8 fps 的缩略 JPEG，给 UI 显示）。</summary>
    public bool EnablePreview { get; init; } = true;

    /// <summary>预览图宽度（高度按比例）。</summary>
    public int PreviewWidth { get; init; } = 480;

    /// <summary>预览帧率，默认 5 fps（不要每帧推全尺寸图）。</summary>
    public int PreviewFps { get; init; } = 5;

    /// <summary>会话 ID（GUID "n"）。为空时引擎自己生成；UI 可预先生成用于 sessions.json。</summary>
    public string SessionId { get; init; } = "";
}

/// <summary>停止原因。</summary>
public enum StopReason
{
    UserStop = 0,
    LicenseLimit = 1,
    SegmentRollover = 2,
    CaptureFatal = 3,
    AudioFatal = 4,
    DiskFull = 5,
    AppExit = 6
}

/// <summary>引擎错误。<paramref name="Fatal"/> = true 表示录制已/将被终止。</summary>
public sealed record EngineError(string Code, string Message, bool Fatal);

/// <summary>1 Hz 统计。</summary>
public sealed record RecordingStats(int Fps, double CpuPercent, long DroppedFrames, long WrittenBytes, TimeSpan Elapsed);

/// <summary>预览帧：默认 JPEG（体积小、WPF 直接可显示），4–8 fps 推送。</summary>
public sealed record PreviewFrame(int Width, int Height, int Stride, byte[] Data, bool IsJpeg, long TimestampTicks);

/// <summary>录制结果。<see cref="Files"/> 是本会话全部段文件（绝对路径）。</summary>
public sealed record RecordingResult(
    string SessionId, IReadOnlyList<string> Files, TimeSpan Duration,
    long TotalBytes, StopReason Reason, RecordingStats Stats, string ErrorCode);
