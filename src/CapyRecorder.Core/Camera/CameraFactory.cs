using CapyRecorder.Core.Camera;

namespace CapyRecorder.Core.Camera;

/// <summary>
/// 摄像头工厂：<b>绝不向上抛异常</b>。enabled=false 或打开失败一律返回 <see cref="NullCameraSource"/>，
/// 由录制管线把画中画当作"跳过"处理（architecture.md §7.1 降级矩阵）。
/// </summary>
public static class CameraFactory
{
    /// <param name="enabled">用户是否开启摄像头。false 时不开设备，零开销。</param>
    /// <param name="deviceIndex">OpenCV 设备序号，从 0 开始。</param>
    /// <param name="errorCode">仅当 enabled=true 但打开失败时给出 CAPY-CAM-001，其余为 null。</param>
    public static ICameraSource Create(bool enabled, int deviceIndex, out string errorCode)
    {
        errorCode = null;
        if (!enabled) return new NullCameraSource("未启用摄像头");

        OpenCvCameraSource source = null;
        try
        {
            source = new OpenCvCameraSource();
            if (source.TryOpen(deviceIndex, out string openError) && source.IsAlive)
            {
                return source;
            }

            errorCode = string.IsNullOrEmpty(openError) ? NullCameraSource.ErrorCameraUnavailable : openError;
        }
        catch (Exception ex)
        {
            errorCode = NullCameraSource.ErrorCameraUnavailable;
            try { source?.Dispose(); } catch { }
            return new NullCameraSource("摄像头初始化失败：" + ex.Message);
        }

        // 打开失败：释放句柄，返回降级实现
        string reason = source.LastError;
        try { source.Dispose(); } catch { }
        return new NullCameraSource(reason);
    }
}
