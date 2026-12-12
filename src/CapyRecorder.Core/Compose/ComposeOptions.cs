namespace CapyRecorder.Core.Compose;

/// <summary>画中画停靠角。</summary>
public enum OverlayCorner
{
    TopLeft = 0,
    TopRight = 1,
    BottomLeft = 2,
    BottomRight = 3
}

/// <summary>水印位置。四角之外还有"自定义偏移"（<see cref="Custom"/>）。</summary>
public enum WatermarkPosition
{
    TopLeft = 0,
    TopRight = 1,
    BottomLeft = 2,
    BottomRight = 3,
    Custom = 4
}

/// <summary>
/// 水印配置。前 4 个参数是 architecture.md §4.3 的契约形状（构造函数不要改），
/// 其余用 init 属性追加（架构文档允许"缺的方法可以加"），默认值等于"只画右下角文字"的最小行为。
/// </summary>
public sealed record WatermarkOptions(bool Enabled, string Text, int FontSize, int Margin)
{
    /// <summary>图片水印路径（PNG 建议带透明通道）。为空则只画文字。</summary>
    public string ImagePath { get; init; } = "";

    /// <summary>0–255，作用于文字与图片。</summary>
    public int Opacity { get; init; } = 200;

    public WatermarkPosition Position { get; init; } = WatermarkPosition.BottomRight;

    /// <summary>Position = Custom 时的左上角坐标（相对输出画面）。</summary>
    public int OffsetX { get; init; }
    public int OffsetY { get; init; }

    /// <summary>倾斜平铺（防翻录）。开启后覆盖整帧，逐帧按脏矩形全量混合。</summary>
    public bool Tiled { get; init; }
    public float TileAngle { get; init; } = -25f;

    public string FontFamily { get; init; } = "Microsoft YaHei UI";

    /// <summary>ARGB 颜色，默认不透明白色。</summary>
    public uint TextColorArgb { get; init; } = 0xFFFFFFFF;

    /// <summary>{device4} 变量的取值来源（设备码前 4 个十六进制字符）。</summary>
    public string DeviceCode { get; init; } = "";

    /// <summary>图片水印的目标宽度（px），0 表示用图片原始宽度。</summary>
    public int ImageWidth { get; init; }
}

/// <summary>
/// 摄像头画中画配置。前 3 个参数 + Corner 是契约形状；自定义坐标/镜像/边距用 init 属性追加。
/// </summary>
public sealed record CameraOverlayOptions(bool Enabled, int BoxWidth, int BoxHeight, OverlayCorner Corner)
{
    /// <summary>true 时用 CustomX/CustomY 定位（左上角），忽略 Corner。</summary>
    public bool UseCustomPosition { get; init; }
    public int CustomX { get; init; }
    public int CustomY { get; init; }

    /// <summary>水平镜像（摄像头对着用户时的"照镜子"效果）。</summary>
    public bool MirrorHorizontal { get; init; }

    /// <summary>贴边留白（像素）。</summary>
    public int Margin { get; init; } = 16;
}
