using CapyRecorder.Core.Capture;

namespace CapyRecorder.Core.Compose;

/// <summary>
/// 帧合成：缩放 + 摄像头画中画 + 水印。
/// <see cref="Compose"/> 返回的 buffer 可复用，调用方不得跨帧持有（architecture.md §4.3）。
/// </summary>
public interface IFrameComposer
{
    void Configure(int targetWidth, int targetHeight, WatermarkOptions watermark, CameraOverlayOptions overlay);

    /// <summary>screen 必须非空；camera 为 default/无效时跳过画中画。</summary>
    FrameBuffer Compose(in FrameBuffer screen, FrameBuffer camera, DateTime utcNow);

    /// <summary>水印文案/样式变更时调用，强制下一帧重绘缓存层。</summary>
    void InvalidateOverlay();
}
