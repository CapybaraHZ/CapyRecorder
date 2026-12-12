namespace CapyRecorder.Core.Capture;

/// <summary>
/// 显示器信息。Index 从 1 开始；<c>monitorIndex = 0</c> 表示整个虚拟桌面（多屏拼接），
/// 因此 0 不会作为 MonitorInfo 出现在列表里。
/// </summary>
public sealed record MonitorInfo(int Index, string DeviceName, bool IsPrimary, int X, int Y, int Width, int Height)
{
    public string Label =>
        $"{(IsPrimary ? "主屏" : "副屏")} {Index} · {Width}×{Height}" + (X != 0 || Y != 0 ? $" @({X},{Y})" : "");
}

/// <summary>
/// 全项目统一的帧格式：BGRA32、自上而下、Stride = Width*4。
/// 用 readonly struct 避免每帧装箱；<see cref="Bgra"/> 由创建方持有，消费方不得跨帧持有。
/// </summary>
public readonly struct FrameBuffer
{
    public FrameBuffer(int width, int height, int stride, byte[] bgra, long timestampTicks)
    {
        Width = width;
        Height = height;
        Stride = stride;
        Bgra = bgra;
        TimestampTicks = timestampTicks;
    }

    /// <summary>常用构造：Stride 固定为 Width*4。</summary>
    public FrameBuffer(int width, int height, byte[] bgra, long timestampTicks = 0)
        : this(width, height, width * 4, bgra, timestampTicks)
    {
    }

    public int Width { get; init; }
    public int Height { get; init; }
    public int Stride { get; init; }
    public byte[] Bgra { get; init; }

    /// <summary>Stopwatch.GetTimestamp()，用于音画对齐与调试，不参与容器写入。</summary>
    public long TimestampTicks { get; init; }

    public bool IsValid => Bgra != null && Width > 0 && Height > 0 && Stride >= Width * 4 && Bgra.LongLength >= (long)Stride * Height;

    public long BufferBytes => (long)Stride * Height;

    /// <summary>取第 y 行第 0 字节在 Bgra 中的下标（按 Stride 计算，不假设紧密排列）。</summary>
    public int RowOffset(int y) => y * Stride;
}
