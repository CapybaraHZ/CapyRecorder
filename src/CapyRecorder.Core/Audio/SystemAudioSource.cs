using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace CapyRecorder.Core.Audio;

/// <summary>
/// 系统声（WASAPI loopback）。本机实测默认格式 44100 Hz / 2ch / 32-bit float（architecture.md §7.2 实测事实），
/// 重采样到 48000 的工作交给 <see cref="AudioMixerPipeline"/>。
/// </summary>
public sealed class SystemAudioSource : IAudioSource
{
    public const string ErrorLoopbackUnavailable = "CAPY-AUD-001";

    private readonly object _gate = new();
    private WasapiLoopbackCapture _capture;
    private bool _started;
    private bool _disposed;

    public AudioFormatInfo Format { get; private set; } = new AudioFormatInfo(48000, 2, 16);

    public bool IsAvailable => _capture != null;

    /// <summary>采集设备已停止时的原因（如设备被独占/拔出），CAPY-AUD-003。</summary>
    public string StopReason { get; private set; }

    public event EventHandler<AudioBlock> DataAvailable;
    public event EventHandler StoppedUnexpectedly;

    public bool TryStart(out string errorCode)
    {
        errorCode = null;
        lock (_gate)
        {
            if (_disposed)
            {
                errorCode = ErrorLoopbackUnavailable;
                return false;
            }

            if (_started) return true;

            try
            {
                _capture = new WasapiLoopbackCapture();
                Format = ToFormatInfo(_capture.WaveFormat);
                _capture.DataAvailable += OnDataAvailable;
                _capture.RecordingStopped += OnRecordingStopped;
                _capture.StartRecording();
                _started = true;
                return true;
            }
            catch (Exception ex)
            {
                StopReason = ex.Message;
                errorCode = ErrorLoopbackUnavailable;
                Cleanup();
                return false;
            }
        }
    }

    internal static AudioFormatInfo ToFormatInfo(WaveFormat wf) =>
        new AudioFormatInfo(wf.SampleRate, wf.Channels, wf.BitsPerSample)
        {
            IsFloat = wf.Encoding == WaveFormatEncoding.IeeeFloat
        };

    private void OnDataAvailable(object sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0) return;
        try
        {
            DataAvailable?.Invoke(this, new AudioBlock(e.Buffer, e.BytesRecorded, Format));
        }
        catch
        {
            // 混音端异常不得回灌到采集回调线程（会让 NAudio 内部线程崩溃）
        }
    }

    private void OnRecordingStopped(object sender, StoppedEventArgs e)
    {
        if (e.Exception != null)
        {
            // 中途拔出/被独占：不抛、不停录制，交给混音端补静音并记 CAPY-AUD-003
            StopReason = e.Exception.Message;
            try { StoppedUnexpectedly?.Invoke(this, EventArgs.Empty); } catch { }
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (!_started) return;
            _started = false;
            try { _capture?.StopRecording(); } catch { }
            Cleanup();
        }
    }

    private void Cleanup()
    {
        if (_capture == null) return;
        try { _capture.DataAvailable -= OnDataAvailable; } catch { }
        try { _capture.RecordingStopped -= OnRecordingStopped; } catch { }
        try { _capture.Dispose(); } catch { }
        _capture = null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _started = false;
            try { _capture?.StopRecording(); } catch { }
            Cleanup();
        }
    }
}
