using CapyRecorder.Core.Capture;

namespace CapyRecorder.Core.Camera;

/// <summary>
/// 降级实现：用户未启用摄像头、设备打不开、或无设备时使用。
/// 语义（architecture.md §7.1）：不只是"假装成功"——TryGetLatest 永远 false，合成层据此跳过画中画，
/// 录制继续、不掉帧、不抛异常。单测用它验证"摄像头不可用不崩溃"。
/// </summary>
public sealed class NullCameraSource : ICameraSource
{
    public const string ErrorCameraUnavailable = "CAPY-CAM-001";

    private readonly string _reason;

    public NullCameraSource(string reason = null)
    {
        _reason = string.IsNullOrWhiteSpace(reason) ? "摄像头不可用，已跳过画中画" : reason;
    }

    public string Reason => _reason;

    public bool TryOpen(int deviceIndex, out string errorCode)
    {
        errorCode = ErrorCameraUnavailable;
        return false;
    }

    public bool TryGetLatest(out FrameBuffer frame)
    {
        frame = default;
        return false;
    }

    public IReadOnlyList<string> EnumerateDeviceNames() => Array.Empty<string>();

    public void Dispose()
    {
        // 无句柄可释放
    }
}
