using System.IO;
using SharpAvi;
using SharpAvi.Output;

namespace CapyRecorder.Core.Mux;

/// <summary>
/// AVI 容器（MJPG 视频 + PCM 音频，严格按视频帧交错）。
///
/// 由主理人拍板（覆盖 architecture.md D4 的自写 muxer）：直接用 <b>SharpAvi 2.0.1</b>，
/// 它已自动写 odml/idx1/ix00，单文件可超 2 GB，本机 spike 已产出可播放样片。
/// 契约形状保持 architecture.md §4.6 不变（AviMuxOptions / AviMuxStats / 四个成员），
/// 仅把内部实现换成 SharpAvi，并补一个 <see cref="EstimatedBytes"/> 供分段判断。
///
/// 使用约定：单线程写（录制线程），<see cref="Complete"/> 只能调用一次。
/// </summary>
public sealed class AviMuxer : IDisposable
{
    public const string ErrorWriteFailed = "CAPY-MUX-001";
    public const string ErrorNotSeekable = "CAPY-MUX-002";

    private readonly AviMuxOptions _options;
    private readonly string _path;

    private AviWriter _writer;
    private IAviVideoStream _video;
    private IAviAudioStream _audio;
    private byte[] _scratch = new byte[256 * 1024];

    private long _videoBytes;
    private long _audioBytes;
    private long _videoFrames;
    private long _audioBlocks;
    private bool _completed;
    private bool _disposed;

    public AviMuxer(string path, AviMuxOptions options)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("路径为空", nameof(path));
        if (options == null) throw new ArgumentNullException(nameof(options));
        if (options.Width < 2 || options.Height < 2) throw new ArgumentException("宽高必须是偶数且大于 1", nameof(options));
        if (options.Fps <= 0) throw new ArgumentException("fps 必须大于 0", nameof(options));

        _options = options;
        _path = path;

        EnsureSeekableTarget(path);

        try
        {
            _writer = new AviWriter(path) { FramesPerSecond = options.Fps, EmitIndex1 = true };
            _video = _writer.AddVideoStream(options.Width, options.Height, BitsPerPixel.Bpp24);
            _video.Codec = KnownFourCCs.Codecs.MotionJpeg;
            if (options.Audio != null)
            {
                _audio = _writer.AddAudioStream(options.Audio.Channels, options.Audio.SampleRate, options.Audio.BitsPerSample);
            }
        }
        catch (AviMuxException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new AviMuxException(ErrorWriteFailed, "创建 AVI 文件失败：" + ex.Message, ex);
        }
    }

    public string Path => _path;

    public AviMuxOptions Options => _options;

    public bool HasAudio => _audio != null;

    public long VideoFrames => _videoFrames;

    /// <summary>估算的落盘字节数（用于 1.8 GB 分段判断；收尾后以 <see cref="AviMuxStats.FileBytes"/> 为准）。</summary>
    public long EstimatedBytes => 16 * 1024 + _videoBytes + _audioBytes + (_videoFrames + _audioBlocks) * 16;

    /// <summary>达到分段阈值。只在当前 writer 仍可用时有意义。</summary>
    public bool NeedsRollover => !_completed && _options.MaxSegmentBytes > 0 && EstimatedBytes >= _options.MaxSegmentBytes;

    /// <summary>写一帧 JPEG（已含 AVI1 标记，见 <see cref="Encode.JpegMarkers"/>）。</summary>
    public void WriteVideoFrame(ReadOnlySpan<byte> jpeg)
    {
        if (_completed) throw new InvalidOperationException("该段已 Complete，不能再写");
        if (jpeg.Length == 0) throw new ArgumentException("JPEG 为空", nameof(jpeg));

        EnsureScratch(jpeg.Length);
        jpeg.CopyTo(_scratch);
        try
        {
            _video.WriteFrame(true, _scratch, 0, jpeg.Length);
        }
        catch (Exception ex)
        {
            throw new AviMuxException(ErrorWriteFailed, "写入视频帧失败：" + ex.Message, ex);
        }

        _videoBytes += jpeg.Length;
        _videoFrames++;
    }

    /// <summary>写一块 PCM16。长度必须是音频 BlockAlign 的整数倍（通常等于每视频帧字节数）。</summary>
    public void WriteAudioBlock(ReadOnlySpan<byte> pcm16)
    {
        if (_audio == null) return;                     // 无音轨：静默忽略，调用方不必分支
        if (_completed) throw new InvalidOperationException("该段已 Complete，不能再写");
        if (pcm16.Length == 0) return;

        int blockAlign = Math.Max(1, _options.Audio?.BlockAlign ?? 1);
        if (pcm16.Length % blockAlign != 0)
            throw new ArgumentException($"音频块长度 {pcm16.Length} 不是 BlockAlign({blockAlign}) 的整数倍", nameof(pcm16));

        EnsureScratch(pcm16.Length);
        pcm16.CopyTo(_scratch);
        try
        {
            _audio.WriteBlock(_scratch, 0, pcm16.Length);
        }
        catch (Exception ex)
        {
            throw new AviMuxException(ErrorWriteFailed, "写入音频块失败：" + ex.Message, ex);
        }

        _audioBytes += pcm16.Length;
        _audioBlocks++;
    }

    /// <summary>
    /// 收尾：关闭 writer（SharpAvi 内部回填 RIFF/movi/avih/strh 并写 idx1），返回真实文件大小。
    /// 重复调用抛 <see cref="InvalidOperationException"/>（architecture.md §12.4，不静默）。
    /// </summary>
    public AviMuxStats Complete()
    {
        if (_completed) throw new InvalidOperationException("Complete 只能调用一次");
        _completed = true;

        try
        {
            _writer?.Close();
        }
        catch (Exception ex)
        {
            throw new AviMuxException(ErrorWriteFailed, "关闭 AVI 文件失败：" + ex.Message, ex);
        }
        finally
        {
            _writer = null;
            _video = null;
            _audio = null;
        }

        long fileBytes = 0;
        try
        {
            var fi = new FileInfo(_path);
            if (fi.Exists) fileBytes = fi.Length;
        }
        catch
        {
            // 取不到大小不影响录制结果
        }

        return new AviMuxStats(_videoFrames, _audioBytes, fileBytes, (int)(_videoFrames + _audioBlocks));
    }

    private void EnsureScratch(int length)
    {
        if (_scratch.Length < length) _scratch = new byte[length];
    }

    private static void EnsureSeekableTarget(string path)
    {
        FileStream probe = null;
        try
        {
            string dir = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            probe = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
            if (!probe.CanSeek)
            {
                throw new AviMuxException(ErrorNotSeekable, "输出路径不支持随机写（AVI 需要可 seek 的目标）");
            }
        }
        catch (AviMuxException)
        {
            throw;
        }
        catch (IOException ex)
        {
            throw new AviMuxException(ErrorWriteFailed, "输出路径不可写：" + ex.Message, ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new AviMuxException(ErrorWriteFailed, "输出路径无权限：" + ex.Message, ex);
        }
        finally
        {
            probe?.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (!_completed)
        {
            // 异常/提前退出：尽力把已写内容收尾成可播放文件，绝不丢已录部分
            try { Complete(); } catch { }
        }
    }
}
