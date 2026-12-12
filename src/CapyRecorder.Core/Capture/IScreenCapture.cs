namespace CapyRecorder.Core.Capture;

/// <summary>
/// 屏幕采集。所有帧统一 BGRA32 / 自上而下 / Stride = Width*4。
/// 抓屏失败不抛异常——录制循环不允许因抓屏失败而终止（architecture.md §4.1）。
/// </summary>
public interface IScreenCapture : IDisposable
{
    /// <summary>枚举显示器；Index 从 1 开始。0 表示虚拟桌面，不在此列表内。</summary>
    IReadOnlyList<MonitorInfo> GetMonitors();

    /// <summary>
    /// 抓一帧。<paramref name="monitorIndex"/>=0 表示整个虚拟桌面，1..n 为 GetMonitors() 的 Index。
    /// 失败返回 false 并给出错误码：CAPY-CAP-001（GetDC/BitBlt 失败）、CAPY-CAP-002（区域越界/拓扑变化）。
    /// </summary>
    bool TryCapture(int monitorIndex, out FrameBuffer frame, out string errorCode);
}
