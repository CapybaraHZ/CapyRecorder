using System;
using System.Collections.Generic;
using System.IO;

namespace CapyRecorder.App.Services
{
    /// <summary>Core 能力缺失时的明确失败（绝不静默成功、绝不伪造文件）。</summary>
    public sealed class NotReadyException : Exception
    {
        public NotReadyException(string message, string detail = null) : base(message) => Detail = detail;
        public string Detail { get; }
    }

    // ===== 数据模型（字段与 contracts/data-model.md §3 对齐） =====

    public sealed class AppSettings
    {
        public int SchemaVersion { get; set; } = 1;
        public int MonitorIndex { get; set; } = 1;
        public int Width { get; set; } = 1280;
        public int Height { get; set; } = 720;
        public int Fps { get; set; } = 30;
        public int JpegQuality { get; set; } = 75;
        public AudioSettings Audio { get; set; } = new();
        public CameraSettings Camera { get; set; } = new();
        public WatermarkSettings Watermark { get; set; } = new();
        public HotkeySettings Hotkeys { get; set; } = new();
        public string OutputDirectory { get; set; }
        public long MaxSegmentBytes { get; set; } = 1_800_000_000;
        public string UiLanguage { get; set; } = "zh-CN";
        public string LastOpenTab { get; set; } = "record";
        public bool CountdownEnabled { get; set; } = true;
        public string QualityPreset { get; set; } = "balanced";
        public string RecordSource { get; set; } = "fullscreen";

        /// <summary>首次使用时间（F-19 显示名称里的"使用时间"；未激活时取首次启动日期）。</summary>
        public DateTime FirstUseLocal { get; set; }

        public AppSettings Normalize()
        {
            Audio ??= new AudioSettings();
            Camera ??= new CameraSettings();
            Watermark ??= new WatermarkSettings();
            Hotkeys ??= new HotkeySettings();
            if (string.IsNullOrWhiteSpace(OutputDirectory))
                OutputDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "CapyRecorder");
            if (Fps <= 0) Fps = 30;
            if (JpegQuality <= 0) JpegQuality = 75;
            Width = Math.Max(2, Width - Width % 2);
            Height = Math.Max(2, Height - Height % 2);
            return this;
        }
    }

    public sealed class AudioSettings
    {
        public bool SystemAudio { get; set; } = true;
        public bool Microphone { get; set; } = true;
        public int MicrophoneDeviceIndex { get; set; }
        public int SampleRate { get; set; } = 48000;
        public bool PreferNativeRate { get; set; }
    }

    public sealed class CameraSettings
    {
        public bool Enabled { get; set; }
        public int DeviceIndex { get; set; }
        public int BoxWidth { get; set; } = 320;
        public int BoxHeight { get; set; } = 180;
        public string Corner { get; set; } = "bottomRight";
        public bool Mirror { get; set; }
    }

    public sealed class WatermarkSettings
    {
        public bool Enabled { get; set; } = true;
        public string Text { get; set; } = "CapyRecorder {yyyy-MM-dd HH:mm}";
        public int FontSize { get; set; } = 18;
        public int Margin { get; set; } = 16;
        public string Corner { get; set; } = "bottomRight";

        /// <summary>以下两项 Core 的 WatermarkOptions 暂未包含，UI 保留控件但当前不参与烧录。</summary>
        public int OpacityPercent { get; set; } = 80;
        public string ImagePath { get; set; } = string.Empty;
        public bool UseImage { get; set; }
    }

    public sealed class HotkeySettings
    {
        public bool WinKey { get; set; } = true;
        public bool WinCombos { get; set; } = true;
        public bool CtrlEsc { get; set; } = true;
        public bool AltTab { get; set; }
        public bool AltF4 { get; set; }
        public bool TaskManager { get; set; }
    }

    public sealed class VideoItem
    {
        public string SessionId { get; set; }
        public string Title { get; set; }
        public List<string> Files { get; set; } = new();
        public DateTime StartedAtLocal { get; set; }
        public double DurationSeconds { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public int Fps { get; set; }
        public long TotalBytes { get; set; }
        public bool HasAudio { get; set; }
        public bool Authorized { get; set; }
        public int PlanId { get; set; }
        public string StopReason { get; set; }
        public int DroppedFrames { get; set; }
        public string OutputDirectory { get; set; }

        public string PrimaryFile => Files != null && Files.Count > 0 ? Files[0] : null;
        public string FullPath => string.IsNullOrEmpty(PrimaryFile) || string.IsNullOrEmpty(OutputDirectory)
            ? null
            : Path.Combine(OutputDirectory, PrimaryFile);
        public string StartedText => StartedAtLocal.ToString("yyyy-MM-dd HH:mm");
        public string DurationText
        {
            get
            {
                var t = TimeSpan.FromSeconds(Math.Max(0, DurationSeconds));
                return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss");
            }
        }
        public string SizeText
        {
            get
            {
                double b = TotalBytes;
                string[] units = { "B", "KB", "MB", "GB", "TB" };
                int i = 0;
                while (b >= 1024 && i < units.Length - 1) { b /= 1024; i++; }
                return i == 0 ? $"{b:0} {units[0]}" : $"{b:0.#} {units[i]}";
            }
        }
        public string ResolutionText => Width > 0 && Height > 0 ? $"{Width}×{Height}" : "—";
        public string FpsText => Fps > 0 ? $"{Fps} fps" : "—";
        public int FileCount => Files?.Count ?? 0;
        public bool IsMultiSegment => FileCount > 1;
        public string SegmentText => IsMultiSegment ? $"{FileCount} 段" : string.Empty;
    }

    public sealed class ChatMessage
    {
        public string MessageId { get; set; } = Guid.NewGuid().ToString("n");
        public string Role { get; set; } = "user";
        public string Text { get; set; } = string.Empty;
        public DateTime CreatedAtLocal { get; set; } = DateTime.Now;
        public bool IsUser => string.Equals(Role, "user", StringComparison.OrdinalIgnoreCase);
        public string TimeText => CreatedAtLocal.ToString("MM-dd HH:mm");
    }

    // ===== 授权 =====

    public enum EntState { Unlicensed, Active, Expired, Invalid }

    public sealed record EntitlementInfo(
        EntState Status,
        int PlanId,
        DateOnly? Expiry,
        bool IsPerpetual,
        string ReasonCode)
    {
        public static EntitlementInfo Unlicensed(string reason = "CAPY-LIC-000") => new(EntState.Unlicensed, 0, null, false, reason);

        public bool CanRecord => Status == EntState.Active;

        public string PlanName => PlanId switch
        {
            1 => "月度",
            2 => "永久",
            _ => Status == EntState.Expired ? "已过期" : "未激活"
        };

        public string BadgeText => Status switch
        {
            EntState.Active when IsPerpetual => "永久",
            EntState.Active => "月度",
            EntState.Expired => "已过期",
            _ => "未激活"
        };

        public string ExpiryText => IsPerpetual
            ? "永久有效"
            : Expiry.HasValue ? $"{Expiry.Value:yyyy-MM-dd} 到期" : "无到期日";

        public int? DaysLeft => IsPerpetual || !Expiry.HasValue
            ? null
            : Math.Max(0, Expiry.Value.DayNumber - DateOnly.FromDateTime(DateTime.Now).DayNumber);
    }

    public sealed record DeviceIdentity(string DeviceCode, bool HardwareRestricted, string Note)
    {
        public string Tail4 => string.IsNullOrEmpty(DeviceCode) ? "----" : DeviceCode.Replace("-", "")[^4..];

        /// <summary>显示名称 = 使用时间 + 识别码后四位，格式 yyyy-MM-dd-XXXX（F-19）。</summary>
        public string DisplayName(DateTime? firstUseLocal = null)
            => $"{(firstUseLocal ?? DateTime.Now):yyyy-MM-dd}-{Tail4}";
    }

    public sealed record ActivateOutcome(bool Success, bool AlreadyActive, string ErrorCode, string Message)
    {
        public static ActivateOutcome Ok(bool already = false) => new(true, already, null,
            already ? "本机已激活（激活码已存在，未改变激活时间）" : "激活成功");
        public static ActivateOutcome Fail(string code, string message) => new(false, false, code, message);
    }

    public sealed record LicenseDetails(string ActivationCode, DateTime? ActivatedAtLocal, int Seq);

    public interface ILicenseGateway
    {
        EntitlementInfo Current { get; }
        EntitlementInfo Reload();
        DeviceIdentity Device { get; }
        LicenseDetails Details { get; }
        ActivateOutcome Activate(string code);
    }

    // ===== 录制 =====

    public sealed record MonitorChoice(int Index, string Display);
    public sealed record CameraChoice(int Index, string Display);

    public sealed record PreviewFrame(byte[] Bgra, int Width, int Height, int Stride, DateTime Utc)
    {
        /// <summary>true = Data 是 JPEG 字节流（Core 的默认预览格式）；false = BGRA32 原始像素。</summary>
        public bool IsJpeg { get; init; }
    }

    public sealed record RecordingStatusInfo(int Fps, double CpuPercent, long DroppedFrames, long WrittenBytes, TimeSpan Elapsed);

    public sealed record EngineErrorInfo(string ErrorCode, string Message);

    public sealed record StopInfo(
        string SessionId,
        IReadOnlyList<string> Files,
        TimeSpan Duration,
        long TotalBytes,
        string StopReason,
        string ErrorCode);

    public sealed record StartRecordingOptions(
        int MonitorIndex, int TargetWidth, int TargetHeight, int Fps, int JpegQuality,
        string OutputDirectory, bool WantSystemAudio, bool WantMicrophone, int CameraDeviceIndex,
        bool CameraEnabled, string WatermarkText, int WatermarkFontSize, int WatermarkMargin,
        string WatermarkCorner, string CameraCorner, int CameraBoxWidth, int CameraBoxHeight);

    public sealed record AudioLevels(double SystemLevel, double MicLevel, bool Available);

    public interface IRecordingGateway : IAsyncDisposable
    {
        /// <summary>后台线程回调；订阅者必须自行 Dispatcher.Invoke。</summary>
        event EventHandler<PreviewFrame> PreviewReady;
        event EventHandler<RecordingStatusInfo> StatsChanged;
        event EventHandler<EngineErrorInfo> ErrorRaised;

        /// <summary>录制因授权超时/磁盘满/致命错误自然结束时触发（用户主动停止走 StopAsync 返回值）。</summary>
        event EventHandler<StopInfo> StoppedNaturally;

        bool IsRecording { get; }
        bool IsPaused { get; }

        /// <summary>Core 是否提供运行中麦克风静音；false 时 UI 禁用该开关并说明。</summary>
        bool SupportsMicrophoneMute { get; }

        IReadOnlyList<MonitorChoice> GetMonitors();
        IReadOnlyList<CameraChoice> GetCameras();

        Task StartAsync(StartRecordingOptions options);
        Task PauseAsync();
        Task ResumeAsync();
        Task<StopInfo> StopAsync();
        void SetMicrophoneMuted(bool muted);
        AudioLevels GetAudioLevels();
    }

    // ===== 媒体库 =====

    public sealed record LibraryActionResult(bool Ok, string Message, string Detail = null)
    {
        public static LibraryActionResult Success(string message = null) => new(true, message ?? string.Empty);
        public static LibraryActionResult Fail(string message, string detail = null) => new(false, message, detail);
    }

    public interface ILibraryGateway
    {
        IReadOnlyList<VideoItem> Load();
        LibraryActionResult Delete(VideoItem item);
        LibraryActionResult SetAuthorized(VideoItem item, bool authorize);
        LibraryActionResult OpenFolder(VideoItem item);
        LibraryActionResult Play(VideoItem item);
        string LastErrorCode { get; }
    }

    // ===== 客服工单 =====

    public interface ISupportGateway
    {
        IReadOnlyList<ChatMessage> LoadMessages();
        void AppendUserMessage(ChatMessage message);
        string LastErrorCode { get; }
    }

    // ===== 设置 =====

    public interface ISettingsGateway
    {
        AppSettings Load();
        void Save(AppSettings settings);
        string LastErrorCode { get; }
    }

    public interface IAppServices
    {
        ILicenseGateway License { get; }
        IRecordingGateway Recording { get; }
        ILibraryGateway Library { get; }
        ISupportGateway Support { get; }
        ISettingsGateway Settings { get; }

        /// <summary>运行时说明（例如 Core 未就绪时的占位状态），会展示在设置页与交接记录中。</summary>
        string RuntimeNote { get; }
    }
}
