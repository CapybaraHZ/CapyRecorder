using CapyRecorder.Core.Capture;

namespace CapyRecorder.Core.Camera;

/// <summary>
/// 摄像头源。约定：只在独立线程持续 Read，<see cref="TryGetLatest"/> 非阻塞且永远只返回最新一帧。
/// 打不开 / 没有设备时由 <see cref="CameraFactory"/> 返回 <see cref="NullCameraSource"/>，录制不中断。
/// </summary>
public interface ICameraSource : IDisposable
{
    /// <summary>打开设备（索引从 0 开始）。失败返回 false 并给出 CAPY-CAM-001。</summary>
    bool TryOpen(int deviceIndex, out string errorCode);

    /// <summary>非阻塞取最新帧；从未出帧或已失效返回 false。</summary>
    bool TryGetLatest(out FrameBuffer frame);

    IReadOnlyList<string> EnumerateDeviceNames();
}
