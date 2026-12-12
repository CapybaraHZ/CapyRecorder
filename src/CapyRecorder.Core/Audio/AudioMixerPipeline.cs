using System.Runtime.InteropServices;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace CapyRecorder.Core.Audio;

/// <summary>
/// 把"推送式"的 <see cref="IWaveProvider"/> 字节流包装成"拉取式"的 <see cref="ISampleProvider"/>（float 交错）。
/// 自己转换而不用 NAudio 的 ToSampleProvider，是因为 IeeeFloat / PCM32 在不同版本里行为不一致，
/// 而这里 8/16/24/32 位整型与 float32 都必须能确定地处理。
/// 输出声道数被压到 1 或 2（多声道设备只取前两路，屏幕录制不需要环绕声）。
/// </summary>
internal sealed class WaveBytesToSampleProvider : ISampleProvider
{
    private readonly IWaveProvider _source;
    private readonly AudioFormatInfo _format;
    private readonly int _outChannels;
    private byte[] _bytes = new byte[8192];

    public WaveBytesToSampleProvider(IWaveProvider source, AudioFormatInfo format)
    {
        _source = source;
        _format = format;
        _outChannels = Math.Clamp(format.Channels, 1, 2);
        WaveFormat = format.IsFloat
            ? WaveFormat.CreateIeeeFloatWaveFormat(format.SampleRate, _outChannels)
            : new WaveFormat(format.SampleRate, format.BitsPerSample, _outChannels);
    }

    public WaveFormat WaveFormat { get; }

    public int Read(float[] buffer, int offset, int count)
    {
        int inChannels = Math.Max(1, _format.Channels);
        int outChannels = _outChannels;
        int inBlockAlign = Math.Max(1, _format.BlockAlign);
        int outBlockAlign = inChannels == outChannels ? inBlockAlign : outChannels * (_format.BitsPerSample / 8);

        int maxFrames = count / outChannels;
        if (maxFrames <= 0) return 0;

        int bytesNeeded = maxFrames * inBlockAlign;
        if (_bytes.Length < bytesNeeded) _bytes = new byte[bytesNeeded];

        int read = _source.Read(_bytes, 0, bytesNeeded);
        if (read <= 0) return 0;

        int frames = read / inBlockAlign;
        if (frames <= 0) return 0;

        int samples = frames * outChannels;
        int bps = Math.Max(1, _format.BitsPerSample / 8);

        if (_format.IsFloat && bps == 4)
        {
            if (inChannels == outChannels)
            {
                Buffer.BlockCopy(_bytes, 0, buffer, offset * sizeof(float), samples * sizeof(float));
            }
            else
            {
                for (int f = 0; f < frames; f++)
                {
                    for (int c = 0; c < outChannels; c++)
                    {
                        int idx = (f * inChannels + c) * 4;
                        buffer[offset + f * outChannels + c] = MemoryMarshal.Read<float>(_bytes.AsSpan(idx, 4));
                    }
                }
            }

            return samples;
        }

        for (int f = 0; f < frames; f++)
        {
            for (int c = 0; c < outChannels; c++)
            {
                int srcChannel = inChannels == 1 ? 0 : c;
                int idx = (f * inChannels + srcChannel) * bps;
                float value;
                switch (bps)
                {
                    case 2:
                        value = (short)(_bytes[idx] | (_bytes[idx + 1] << 8)) / 32768f;
                        break;
                    case 3:
                    {
                        int b0 = _bytes[idx];
                        int b1 = _bytes[idx + 1];
                        int b2 = (sbyte)_bytes[idx + 2];
                        int v = (b2 << 16) | (b1 << 8) | b0;
                        value = v / 8388608f;
                        break;
                    }
                    case 4:
                        value = (float)(MemoryMarshal.Read<int>(_bytes.AsSpan(idx, 4)) / 2147483648.0);
                        break;
                    case 1:
                        value = (_bytes[idx] - 128) / 128f;
                        break;
                    default:
                        value = 0f;
                        break;
                }

                buffer[offset + f * outChannels + c] = value;
            }
        }

        _ = outBlockAlign;
        return samples;
    }
}

/// <summary>
/// 音频混音管线：WASAPI loopback（系统声）+ WASAPI/WaveIn 麦克风 → 统一 48000 Hz / 2ch / 16-bit PCM
/// → 环形缓冲 → 每视频帧取定长字节（不足补静音）。
///
/// 设计要点（architecture.md §5.1 / §7.2）：
/// - 音频永不阻塞视频写入：<see cref="PumpFrame"/> 不足时补静音并计 <see cref="UnderrunFrames"/>。
/// - 环形缓冲 2 秒，溢出丢最旧并计 <see cref="OverrunDrops"/>（宁断音不错轴）。
/// - 任一路失败不抛异常：返回 warning 码，另一路继续；两路都失败则返回无音轨（dwStreams=1）。
/// </summary>
public sealed class AudioMixerPipeline : IDisposable
{
    public const int OutputSampleRate = 48000;
    public const int OutputChannels = 2;
    public const int OutputBitsPerSample = 16;

    /// <summary>设备中途拔出/被独占：该路静音，录制继续（architecture.md §7.2）。</summary>
    public const string WarnSourceLost = "CAPY-AUD-003";

    /// <summary>非常规 fps 导致每帧样本数不是整数（仅提示，不致命）。</summary>
    public const string WarnNonDivisibleFps = "CAPY-AUD-004";

    private readonly object _gate = new();
    private readonly List<string> _warnings = new();
    private readonly List<SourceChain> _chains = new();

    private float[] _mixBuffer;
    private float[] _scratch;   // 混音时单路的临时缓冲：避免后一路把前一路覆盖
    private int _samplesPerFrame;
    private long _underrunFrames;
    private long _overrunDrops;
    private bool _initialized;
    private bool _disposed;

    /// <summary>输出格式（始终 48000 / 2ch / 16-bit PCM）。</summary>
    public AudioFormatInfo OutputFormat { get; } = new AudioFormatInfo(OutputSampleRate, OutputChannels, OutputBitsPerSample);

    /// <summary>每视频帧应写字节数 = SamplesPerFrame × 4（48kHz/2ch/16bit、30fps → 6400）。</summary>
    public int BytesPerVideoFrame { get; private set; }

    public int SamplesPerFrame => _samplesPerFrame;

    public long UnderrunFrames => Interlocked.Read(ref _underrunFrames);

    public long OverrunDrops => Interlocked.Read(ref _overrunDrops);

    public bool HasAudio => _chains.Count > 0;

    public IReadOnlyList<string> Warnings
    {
        get { lock (_gate) return _warnings.ToArray(); }
    }

    /// <summary>
    /// 初始化。至少一路成功才返回 true；两路都关或都失败返回 false（调用方据此生成无音轨 AVI）。
    /// </summary>
    public bool TryInitialize(int fps, bool wantSystemAudio, bool wantMicrophone,
        out AudioFormatInfo outputFormat, out string warningCode)
    {
        outputFormat = OutputFormat;
        warningCode = null;

        if (_initialized) throw new InvalidOperationException("AudioMixerPipeline 已初始化");
        _initialized = true;

        if (fps <= 0) fps = 30;
        _samplesPerFrame = Math.Max(1, OutputSampleRate / fps);
        if (OutputSampleRate % fps != 0) AddWarning(WarnNonDivisibleFps);

        BytesPerVideoFrame = _samplesPerFrame * OutputChannels * (OutputBitsPerSample / 8);
        _mixBuffer = new float[_samplesPerFrame * OutputChannels];
        _scratch = new float[_samplesPerFrame * OutputChannels];

        if (!wantSystemAudio && !wantMicrophone) return false;   // 用户选择"无音频"：不建音轨

        if (wantSystemAudio)
        {
            var sys = new SystemAudioSource();
            if (sys.TryStart(out string sysError))
            {
                Attach(sys);
            }
            else
            {
                warningCode ??= sysError ?? SystemAudioSource.ErrorLoopbackUnavailable;
                AddWarning(warningCode);
                try { sys.Dispose(); } catch { }
            }
        }

        if (wantMicrophone)
        {
            var mic = new MicrophoneSource();
            if (mic.TryStart(out string micError))
            {
                Attach(mic);
            }
            else
            {
                warningCode ??= micError ?? MicrophoneSource.ErrorMicrophoneUnavailable;
                AddWarning(micError ?? MicrophoneSource.ErrorMicrophoneUnavailable);
                try { mic.Dispose(); } catch { }
            }
        }

        if (_chains.Count == 0)
        {
            // 两路都失败：无音轨，录制继续（§7.2 降级矩阵最后一行）
            warningCode ??= SystemAudioSource.ErrorLoopbackUnavailable;
            return false;
        }

        return true;
    }

    private void Attach(IAudioSource source)
    {
        var chain = new SourceChain(source, OutputSampleRate);
        chain.DataArrived += OnChainData;
        chain.SourceLost += (_, _) => AddWarning(WarnSourceLost);
        lock (_gate) _chains.Add(chain);
    }

    private void OnChainData(object sender, AudioBlock block)
    {
        if (sender is not SourceChain chain) return;
        // 环形缓冲溢出 → 丢的是最旧音频块，计一次 OverrunDrops
        if (!chain.Push(block.Buffer, block.BytesRecorded))
        {
            Interlocked.Increment(ref _overrunDrops);
        }
    }

    private void AddWarning(string code)
    {
        if (string.IsNullOrEmpty(code)) return;
        lock (_gate)
        {
            if (!_warnings.Contains(code)) _warnings.Add(code);
        }
    }

    /// <summary>
    /// 取恰好一帧的 PCM16 数据。不足补静音并计 underrun；混合用饱和加法（防削波爆音）。
    /// <paramref name="destination"/> 长度必须 ≥ <see cref="BytesPerVideoFrame"/>。
    /// </summary>
    public void PumpFrame(Span<byte> destination)
    {
        if (!_initialized) throw new InvalidOperationException("AudioMixerPipeline 未初始化");

        int neededBytes = BytesPerVideoFrame;
        if (destination.Length < neededBytes) throw new ArgumentException("目标缓冲小于一帧字节数", nameof(destination));

        int neededFloats = _samplesPerFrame * OutputChannels;
        Array.Clear(_mixBuffer, 0, neededFloats);

        int maxAvailable = 0;
        SourceChain[] chains;
        lock (_gate) chains = _chains.ToArray();

        foreach (var chain in chains)
        {
            Array.Clear(_scratch, 0, neededFloats);
            int got = chain.Read(_scratch, neededFloats);
            if (got > maxAvailable) maxAvailable = got;
            // 真正的混音：累加各路，而不是让后一路覆盖前一路。
            // 这里先夹到 ±2 防浮点溢出，写入 PCM16 前会再限幅到 ±1。
            for (int i = 0; i < neededFloats; i++)
                _mixBuffer[i] = Math.Clamp(_mixBuffer[i] + _scratch[i], -2f, 2f);
        }

        if (maxAvailable < neededFloats) Interlocked.Increment(ref _underrunFrames);

        Span<byte> outSpan = destination[..neededBytes];
        for (int i = 0; i < neededFloats; i++)
        {
            float f = _mixBuffer[i];
            if (float.IsNaN(f)) f = 0f;
            // 饱和加法后做限幅：|f| > 1 时压到 ±1，避免整数回绕产生的爆音
            if (f > 1f) f = 1f;
            else if (f < -1f) f = -1f;
            int v = (int)MathF.Round(f * 32767f, MidpointRounding.AwayFromZero);
            if (v > 32767) v = 32767;
            else if (v < -32768) v = -32768;
            outSpan[i * 2] = (byte)(v & 0xFF);
            outSpan[i * 2 + 1] = (byte)((v >> 8) & 0xFF);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var chain in _chains) chain.Dispose();
            _chains.Clear();
        }
    }

    /// <summary>
    /// 单路处理链：环形缓冲（BufferedWaveProvider）→ 字节转 float → 单声道复制成立体声
    /// → 重采样到 48000 → 可拉取。
    /// </summary>
    private sealed class SourceChain : IDisposable
    {
        private readonly IAudioSource _source;
        private readonly BufferedWaveProvider _buffer;
        private readonly ISampleProvider _output;

        public SourceChain(IAudioSource source, int outputRate)
        {
            _source = source;
            var fmt = source.Format;
            var waveFormat = fmt.IsFloat
                ? WaveFormat.CreateIeeeFloatWaveFormat(fmt.SampleRate, fmt.Channels)
                : new WaveFormat(fmt.SampleRate, fmt.BitsPerSample, fmt.Channels);

            _buffer = new BufferedWaveProvider(waveFormat)
            {
                BufferDuration = TimeSpan.FromSeconds(2),
                DiscardOnBufferOverflow = true,
                ReadFully = false
            };

            ISampleProvider sp = new WaveBytesToSampleProvider(_buffer, fmt);
            if (fmt.Channels == 1) sp = new MonoToStereoSampleProvider(sp);

            // WdlResamplingSampleProvider 只支持 1/2 声道，所以先做声道对齐再重采样
            if (fmt.SampleRate != outputRate) sp = new WdlResamplingSampleProvider(sp, outputRate);

            _output = sp;

            source.DataAvailable += OnData;
            source.StoppedUnexpectedly += OnStopped;
        }

        public event EventHandler<AudioBlock> DataArrived;
        public event EventHandler SourceLost;

        private void OnData(object sender, AudioBlock block) => DataArrived?.Invoke(this, block);

        private void OnStopped(object sender, EventArgs e) => SourceLost?.Invoke(this, EventArgs.Empty);

        /// <summary>写入环形缓冲。返回 false 表示缓冲区已满、有音频被丢弃（计入 overrun）。</summary>
        public bool Push(byte[] data, int count)
        {
            int before = _buffer.BufferedBytes;
            try
            {
                _buffer.AddSamples(data, 0, count);
            }
            catch
            {
                return true;   // 格式不匹配时忽略该块，不算溢出
            }

            return _buffer.BufferedBytes >= before + count;
        }

        /// <summary>尽量读满 neededFloats，返回实际写入的 float 个数（可能 0）。</summary>
        public int Read(float[] accumulator, int neededFloats)
        {
            int read = 0;
            int guard = 0;
            while (read < neededFloats && guard++ < 64)
            {
                int n = _output.Read(accumulator, read, neededFloats - read);
                if (n <= 0) break;
                read += n;
            }

            return read;
        }

        public void Dispose()
        {
            try { _source.DataAvailable -= OnData; } catch { }
            try { _source.StoppedUnexpectedly -= OnStopped; } catch { }
            try { _source.Stop(); } catch { }
            try { _source.Dispose(); } catch { }
        }
    }
}
