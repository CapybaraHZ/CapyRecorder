using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace CapyRecorder.Core.Audio;

/// <summary>
/// 麦克风：优先 WASAPI（<see cref="WasapiCapture"/>），失败回落 <see cref="WaveInEvent"/>（architecture.md D5 / §7.2）。
/// 两条路径都以"原生格式"推送字节，重采样由 <see cref="AudioMixerPipeline"/> 统一做。
/// </summary>
public sealed class MicrophoneSource : IAudioSource
{
    public const string ErrorMicrophoneUnavailable = "CAPY-AUD-002";

    private readonly int _deviceIndex;
    private readonly object _gate = new();

    private WasapiCapture _wasapi;
    private WaveInEvent _waveIn;
    private bool _started;
    private bool _disposed;

    public MicrophoneSource(int deviceIndex = 0)
    {
        _deviceIndex = Math.Max(0, deviceIndex);
    }

    public AudioFormatInfo Format { get; private set; } = new AudioFormatInfo(48000, 2, 16);

    /// <summary>实际使用的后端：wasapi / wavein / none。方便 UI 显示与诊断。</summary>
    public string Backend { get; private set; } = "none";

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
                errorCode = ErrorMicrophoneUnavailable;
                return false;
            }

            if (_started) return true;

            if (TryStartWasapi())
            {
                _started = true;
                Backend = "wasapi";
                return true;
            }

            if (TryStartWaveIn())
            {
                _started = true;
                Backend = "wavein";
                return true;
            }

            errorCode = ErrorMicrophoneUnavailable;
            return false;
        }
    }

    private bool TryStartWasapi()
    {
        try
        {
            var device = ResolveDevice();
            // 共享模式：格式由设备决定（本机多为 48000/2ch/float32），重采样交给混音管线
            var capture = device != null ? new WasapiCapture(device) : new WasapiCapture();
            Format = SystemAudioSource.ToFormatInfo(capture.WaveFormat);
            capture.DataAvailable += OnDataAvailable;
            capture.RecordingStopped += OnRecordingStopped;
            capture.StartRecording();
            _wasapi = capture;
            return true;
        }
        catch (Exception ex)
        {
            StopReason = ex.Message;
            try
            {
                if (_wasapi != null)
                {
                    _wasapi.DataAvailable -= OnDataAvailable;
                    _wasapi.RecordingStopped -= OnRecordingStopped;
                    _wasapi.Dispose();
                }
            }
            catch { }

            _wasapi = null;
            return false;
        }
    }

    private MMDevice ResolveDevice()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active);
            if (devices.Count == 0) return null;
            int idx = Math.Min(_deviceIndex, devices.Count - 1);
            return devices[idx];
        }
        catch
        {
            // 设备枚举失败时用系统默认设备
            return null;
        }
    }

    private bool TryStartWaveIn()
    {
        try
        {
            if (WaveInEvent.DeviceCount <= 0) return false;
            int idx = Math.Min(_deviceIndex, WaveInEvent.DeviceCount - 1);

            // WaveInEvent 走 16-bit PCM；采样率取设备默认（不支持时从中位数回落）
            var waveIn = new WaveInEvent
            {
                DeviceNumber = idx,
                WaveFormat = new WaveFormat(44100, 16, Math.Min(2, Math.Max(1, WaveInEvent.GetCapabilities(idx).Channels))),
                BufferMilliseconds = 100,
                NumberOfBuffers = 3
            };
            waveIn.DataAvailable += OnWaveInData;
            waveIn.RecordingStopped += OnWaveInStopped;
            waveIn.StartRecording();
            _waveIn = waveIn;
            Format = new AudioFormatInfo(waveIn.WaveFormat.SampleRate, waveIn.WaveFormat.Channels, waveIn.WaveFormat.BitsPerSample);
            return true;
        }
        catch (Exception ex)
        {
            StopReason = ex.Message;
            try
            {
                if (_waveIn != null)
                {
                    _waveIn.DataAvailable -= OnWaveInData;
                    _waveIn.RecordingStopped -= OnWaveInStopped;
                    _waveIn.Dispose();
                }
            }
            catch { }

            _waveIn = null;
            return false;
        }
    }

    private void OnDataAvailable(object sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0) return;
        Raise(e.Buffer, e.BytesRecorded);
    }

    private void OnWaveInData(object sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0) return;
        Raise(e.Buffer, e.BytesRecorded);
    }

    private void Raise(byte[] buffer, int bytesRecorded)
    {
        try
        {
            DataAvailable?.Invoke(this, new AudioBlock(buffer, bytesRecorded, Format));
        }
        catch
        {
            // 不透传到采集线程
        }
    }

    private void OnRecordingStopped(object sender, StoppedEventArgs e) => HandleStopped(e);

    private void OnWaveInStopped(object sender, StoppedEventArgs e) => HandleStopped(e);

    private void HandleStopped(StoppedEventArgs e)
    {
        if (e.Exception == null) return;
        StopReason = e.Exception.Message;   // CAPY-AUD-003：中途拔出，补静音继续录
        try { StoppedUnexpectedly?.Invoke(this, EventArgs.Empty); } catch { }
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (!_started) return;
            _started = false;
            try { _wasapi?.StopRecording(); } catch { }
            try { _waveIn?.StopRecording(); } catch { }
            Cleanup();
        }
    }

    private void Cleanup()
    {
        if (_wasapi != null)
        {
            try { _wasapi.DataAvailable -= OnDataAvailable; } catch { }
            try { _wasapi.RecordingStopped -= OnRecordingStopped; } catch { }
            try { _wasapi.Dispose(); } catch { }
            _wasapi = null;
        }

        if (_waveIn != null)
        {
            try { _waveIn.DataAvailable -= OnWaveInData; } catch { }
            try { _waveIn.RecordingStopped -= OnWaveInStopped; } catch { }
            try { _waveIn.Dispose(); } catch { }
            _waveIn = null;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _started = false;
            try { _wasapi?.StopRecording(); } catch { }
            try { _waveIn?.StopRecording(); } catch { }
            Cleanup();
            Backend = "none";
        }
    }
}
