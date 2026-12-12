using CapyRecorder.Core.Audio;

namespace CapyRecorder.Core.Mux;

/// <summary>容器参数。Width/Height 必须是偶数；Audio 为 null 表示无音轨（dwStreams=1）。</summary>
public sealed record AviMuxOptions(
    int Width, int Height, int Fps, AudioFormatInfo Audio,
    long MaxSegmentBytes = 1_800_000_000);

/// <summary>收尾统计。</summary>
public sealed record AviMuxStats(long TotalVideoFrames, long TotalAudioBytes, long FileBytes, int IndexEntries);

/// <summary>容器异常，带错误码（CAPY-MUX-001 写盘失败 / CAPY-MUX-002 路径不可 seek）。</summary>
public sealed class AviMuxException : Exception
{
    public AviMuxException(string code, string message, Exception inner = null)
        : base(message, inner)
    {
        Code = code;
    }

    public string Code { get; }
}
