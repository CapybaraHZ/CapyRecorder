namespace CapyRecorder.Core.Audio;

/// <summary>
/// 音频格式。BlockAlign / BytesPerSecond 由三个基础字段推导（architecture.md §4.4）。
/// <see cref="IsFloat"/> 是加法字段：设备原生可能是 32-bit float（本机 WASAPI loopback 实测 fmtTag=3），
/// 与 32-bit 整型 PCM 的位宽相同但解释方式不同，必须区分。
/// </summary>
public sealed record AudioFormatInfo(int SampleRate, int Channels, int BitsPerSample)
{
    public bool IsFloat { get; init; }

    public int BlockAlign => Channels * BitsPerSample / 8;

    public int BytesPerSecond => SampleRate * BlockAlign;
}

/// <summary>
/// 一次音频回调的数据块。<see cref="Buffer"/> 由采集回调持有并会被复用，
/// 订阅方必须在回调内消费完（<see cref="AudioMixerPipeline"/> 就是同步拷进环形缓冲）。
/// </summary>
public sealed class AudioBlock : EventArgs
{
    public AudioBlock(byte[] buffer, int bytesRecorded, AudioFormatInfo format)
    {
        Buffer = buffer;
        BytesRecorded = bytesRecorded;
        Format = format;
    }

    public byte[] Buffer { get; }
    public int BytesRecorded { get; }
    public AudioFormatInfo Format { get; }
}

/// <summary>
/// 单路音频源。<see cref="Format"/> 是设备原生格式；<c>DataAvailable</c> 推送原生格式的原始字节，
/// 重采样/混音一律在 <see cref="AudioMixerPipeline"/> 里做。
/// </summary>
public interface IAudioSource : IDisposable
{
    AudioFormatInfo Format { get; }

    /// <summary>失败返回 false 并给出 CAPY-AUD-001（系统声）/ CAPY-AUD-002（麦克风），不抛异常。</summary>
    bool TryStart(out string errorCode);

    void Stop();

    event EventHandler<AudioBlock> DataAvailable;

    /// <summary>
    /// 采集端异常停止（设备被独占/拔出，CAPY-AUD-003）。追加成员：
    /// 混音管线据此记一次 warning 并继续补静音，录制不中断。
    /// </summary>
    event EventHandler StoppedUnexpectedly;
}
