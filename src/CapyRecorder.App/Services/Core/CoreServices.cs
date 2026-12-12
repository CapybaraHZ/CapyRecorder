using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CapyRecorder.App.Infrastructure;
using CapyRecorder.Core.Camera;
using CapyRecorder.Core.Capture;
using CapyRecorder.Core.Compose;
using CapyRecorder.Core.Data;
using CapyRecorder.Core.Interop;
using CapyRecorder.Core.Licensing;
using CapyRecorder.Core.Session;
using CoreSession = CapyRecorder.Core.Session;

namespace CapyRecorder.App.Services.Core
{
    /// <summary>
    /// Core 已就绪时的真实接入层：只在这里引用 CapyRecorder.Core 的类型。
    /// 所有异常向上抛给 ViewModel 的 try/catch 转成界面提示，UI 其余部分不感知 Core。
    /// </summary>
    internal sealed class CoreServices : IAppServices
    {
        public CoreServices()
        {
            var configStore = new ConfigStore();
            var licenseService = new LicenseService();

            Settings = new CoreSettingsGateway(configStore);
            License = new CoreLicenseGateway(licenseService, configStore);
            Library = new CoreLibraryGateway();
            Support = new CoreSupportGateway();
            Recording = new CoreRecordingGateway(licenseService);
        }

        public ILicenseGateway License { get; }
        public IRecordingGateway Recording { get; }
        public ILibraryGateway Library { get; }
        public ISupportGateway Support { get; }
        public ISettingsGateway Settings { get; }

        public string RuntimeNote =>
            "Core 已接入：录制引擎、授权校验、设备码、config.json / sessions.json / tickets.json 均走 CapyRecorder.Core。";
    }

    // ===================== 授权 =====================

    internal sealed class CoreLicenseGateway : ILicenseGateway
    {
        private readonly LicenseService _license;
        private readonly ConfigStore _configStore;

        public CoreLicenseGateway(LicenseService license, ConfigStore configStore)
        {
            _license = license;
            _configStore = configStore;
        }

        public EntitlementInfo Current => Map(_license.Current);

        public EntitlementInfo Reload()
        {
            _license.Reload();
            return Map(_license.Current);
        }

        public DeviceIdentity Device
        {
            get
            {
                var note = _license.HardwareRestricted
                    ? "硬件信息受限（部分指纹读不到），仍可激活；换硬件后可能需要重新激活。"
                    : "设备码由本机硬件指纹生成；换主板或换机后需要重新签发。";
                return new DeviceIdentity(_license.DeviceCode, _license.HardwareRestricted, note);
            }
        }

        public LicenseDetails Details
        {
            get
            {
                var file = _license.CurrentFile;
                if (file == null) return new LicenseDetails(null, null, 0);
                DateTime? activated = null;
                if (DateTime.TryParse(file.ActivatedAt, CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc))
                {
                    activated = utc.ToLocalTime();
                }
                return new LicenseDetails(file.ActivationCode, activated, file.Seq);
            }
        }

        public ActivateOutcome Activate(string code)
        {
            var result = _license.Activate(code);
            if (result.Success && !result.AlreadyActive)
            {
                try { _configStore.RecordFirstActivation(DateTime.UtcNow); }
                catch (Exception ex) { UiLog.Warn("记录首次激活时间失败：" + ex.Message); }
            }

            return new ActivateOutcome(result.Success, result.AlreadyActive, result.ErrorCode, result.Message);
        }

        private static EntitlementInfo Map(Entitlement ent)
        {
            if (ent == null) return EntitlementInfo.Unlicensed();
            var state = ent.Status switch
            {
                LicenseStatus.Active => EntState.Active,
                LicenseStatus.Expired => EntState.Expired,
                _ => EntState.Unlicensed
            };
            return new EntitlementInfo(state, ent.PlanId, ent.Expiry, ent.IsPerpetual, ent.ReasonCode);
        }
    }

    // ===================== 设置（config.json） =====================

    /// <summary>
    /// AppSettings ↔ Core AppConfig 的映射：
    /// 读取时保留 Core 的扩展字段（水印平铺/坐标/颜色等），保存时只覆盖 UI 认得的字段，
    /// 避免"UI 保存一次把 Core 的新功能配置抹掉"。
    /// </summary>
    internal sealed class CoreSettingsGateway : ISettingsGateway
    {
        private readonly ConfigStore _store;
        private AppConfig _config;

        public CoreSettingsGateway(ConfigStore store)
        {
            _store = store;
        }

        public string LastErrorCode { get; private set; }

        public AppSettings Load()
        {
            var existed = File.Exists(CapyRecorder.Core.Data.AppPaths.ConfigPath);
            _config = _store.LoadNormalized();
            LastErrorCode = _store.LastErrorCode;

            var s = new AppSettings().Normalize();
            s.MonitorIndex = _config.MonitorIndex;
            s.Width = _config.Width;
            s.Height = _config.Height;
            s.Fps = _config.Fps;
            s.JpegQuality = _config.JpegQuality;
            s.Audio.SystemAudio = _config.Audio.SystemAudio;
            s.Audio.Microphone = _config.Audio.Microphone;
            s.Audio.MicrophoneDeviceIndex = _config.Audio.MicrophoneDeviceIndex;
            s.Audio.SampleRate = _config.Audio.SampleRate;
            s.Audio.PreferNativeRate = _config.Audio.PreferNativeRate;
            s.Camera.Enabled = _config.Camera.Enabled;
            s.Camera.DeviceIndex = _config.Camera.DeviceIndex;
            s.Camera.BoxWidth = _config.Camera.BoxWidth;
            s.Camera.BoxHeight = _config.Camera.BoxHeight;
            s.Camera.Corner = _config.Camera.Corner;
            s.Camera.Mirror = _config.Camera.MirrorHorizontal;
            s.Watermark.Enabled = _config.Watermark.Enabled;
            s.Watermark.Text = _config.Watermark.Text;
            s.Watermark.FontSize = _config.Watermark.FontSize;
            s.Watermark.Margin = _config.Watermark.Margin;
            s.Watermark.Corner = _config.Watermark.Position;
            s.Watermark.OpacityPercent = Math.Clamp((int)Math.Round(_config.Watermark.Opacity * 100.0 / 255.0), 10, 100);
            s.Watermark.ImagePath = _config.Watermark.ImagePath ?? string.Empty;
            s.Watermark.UseImage = !string.IsNullOrWhiteSpace(_config.Watermark.ImagePath);
            s.OutputDirectory = _config.OutputDirectory;
            s.MaxSegmentBytes = _config.MaxSegmentBytes;
            s.UiLanguage = _config.UiLanguage;
            s.LastOpenTab = _config.LastOpenTab;
            s.FirstUseLocal = ParseLocal(_config.FirstActivatedAt) ?? ParseLocal(_config.FirstLaunchAt) ?? default;

            if (existed)
            {
                s.Hotkeys.WinKey = _config.Hotkey.BlockWinKey;
                s.Hotkeys.WinCombos = _config.Hotkey.BlockWinShortcuts;
                s.Hotkeys.CtrlEsc = _config.Hotkey.BlockCtrlEsc;
                s.Hotkeys.AltTab = _config.Hotkey.BlockAltTab;
                s.Hotkeys.AltF4 = _config.Hotkey.BlockAltF4;
                s.Hotkeys.TaskManager = _config.Hotkey.BlockCtrlShiftEsc;
            }
            else
            {
                // 首次运行：按需求 F-12 / AC-15 的默认值（Core 默认全开，产品要求后三项默认关）
                s.Hotkeys.WinKey = true;
                s.Hotkeys.WinCombos = true;
                s.Hotkeys.CtrlEsc = true;
                s.Hotkeys.AltTab = false;
                s.Hotkeys.AltF4 = false;
                s.Hotkeys.TaskManager = false;
            }

            return s;
        }

        public void Save(AppSettings s)
        {
            var cfg = _config ??= _store.LoadNormalized();
            cfg.MonitorIndex = s.MonitorIndex;
            cfg.Width = s.Width;
            cfg.Height = s.Height;
            cfg.Fps = s.Fps;
            cfg.JpegQuality = s.JpegQuality;
            cfg.Audio.SystemAudio = s.Audio.SystemAudio;
            cfg.Audio.Microphone = s.Audio.Microphone;
            cfg.Audio.MicrophoneDeviceIndex = s.Audio.MicrophoneDeviceIndex;
            cfg.Audio.SampleRate = s.Audio.SampleRate;
            cfg.Audio.PreferNativeRate = s.Audio.PreferNativeRate;
            cfg.Camera.Enabled = s.Camera.Enabled;
            cfg.Camera.DeviceIndex = s.Camera.DeviceIndex;
            cfg.Camera.BoxWidth = s.Camera.BoxWidth;
            cfg.Camera.BoxHeight = s.Camera.BoxHeight;
            cfg.Camera.Corner = s.Camera.Corner;
            cfg.Camera.MirrorHorizontal = s.Camera.Mirror;
            cfg.Watermark.Enabled = s.Watermark.Enabled;
            cfg.Watermark.Text = s.Watermark.Text;
            cfg.Watermark.FontSize = s.Watermark.FontSize;
            cfg.Watermark.Margin = s.Watermark.Margin;
            cfg.Watermark.Position = s.Watermark.Corner;
            cfg.Watermark.Opacity = (int)Math.Round(Math.Clamp(s.Watermark.OpacityPercent, 0, 100) * 255.0 / 100.0);
            cfg.Watermark.ImagePath = s.Watermark.UseImage ? (s.Watermark.ImagePath ?? string.Empty) : string.Empty;
            cfg.OutputDirectory = string.IsNullOrWhiteSpace(s.OutputDirectory)
                ? CapyRecorder.Core.Data.AppPaths.DefaultOutputDirectory
                : s.OutputDirectory;
            cfg.MaxSegmentBytes = s.MaxSegmentBytes;
            cfg.UiLanguage = s.UiLanguage;
            cfg.LastOpenTab = s.LastOpenTab;

            cfg.Hotkey.Enabled = s.Hotkeys.WinKey || s.Hotkeys.WinCombos || s.Hotkeys.CtrlEsc
                                 || s.Hotkeys.AltTab || s.Hotkeys.AltF4 || s.Hotkeys.TaskManager;
            cfg.Hotkey.BlockWinKey = s.Hotkeys.WinKey;
            cfg.Hotkey.BlockWinShortcuts = s.Hotkeys.WinCombos;
            cfg.Hotkey.BlockCtrlEsc = s.Hotkeys.CtrlEsc;
            cfg.Hotkey.BlockAltTab = s.Hotkeys.AltTab;
            cfg.Hotkey.BlockAltF4 = s.Hotkeys.AltF4;
            cfg.Hotkey.BlockCtrlShiftEsc = s.Hotkeys.TaskManager;

            if (string.IsNullOrEmpty(cfg.FirstLaunchAt) && s.FirstUseLocal != default)
                cfg.FirstLaunchAt = ToUtcString(s.FirstUseLocal);

            _store.Save(cfg);
            LastErrorCode = _store.LastErrorCode;
        }

        private static DateTime? ParseLocal(string utcText)
        {
            if (string.IsNullOrWhiteSpace(utcText)) return null;
            return DateTime.TryParse(utcText, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc)
                ? utc.ToLocalTime()
                : null;
        }

        private static string ToUtcString(DateTime local)
            => local.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    }

    // ===================== 录制 =====================

    internal sealed class CoreRecordingGateway : IRecordingGateway
    {
        private readonly RecordingEngine _engine = new();
        private readonly ILicenseService _license;
        private readonly SessionStore _sessionStore = new();
        private RecordingRequest _lastRequest;
        private DateTime _startedLocal;
        private int _stopHandled;

        public CoreRecordingGateway(ILicenseService license)
        {
            _license = license;
            _engine.PreviewReady += (s, e) => PreviewReady?.Invoke(this, MapPreview(e));
            _engine.StatsChanged += (s, e) => StatsChanged?.Invoke(this, new RecordingStatusInfo(
                e.Fps, e.CpuPercent, e.DroppedFrames, e.WrittenBytes, e.Elapsed));
            _engine.Error += (s, e) => ErrorRaised?.Invoke(this, new EngineErrorInfo(e.Code, e.Message));
        }

        public event EventHandler<Services.PreviewFrame> PreviewReady;
        public event EventHandler<RecordingStatusInfo> StatsChanged;
        public event EventHandler<EngineErrorInfo> ErrorRaised;
        public event EventHandler<StopInfo> StoppedNaturally;

        public bool IsRecording => _engine.IsRecording;
        public bool IsPaused => _engine.IsPaused;
        public bool SupportsMicrophoneMute => false;

        public IReadOnlyList<MonitorChoice> GetMonitors()
        {
            var list = new List<MonitorChoice> { new(0, "全部显示器（虚拟桌面拼接）") };
            try
            {
                using var capture = new GdiScreenCapture();
                foreach (var m in capture.GetMonitors())
                    list.Add(new MonitorChoice(m.Index, m.Label + " · " + m.DeviceName));
            }
            catch (Exception ex)
            {
                UiLog.Error("CoreRecording.GetMonitors", ex);
            }
            return list;
        }

        public IReadOnlyList<CameraChoice> GetCameras()
        {
            var list = new List<CameraChoice>();
            try
            {
                // EnumerateDeviceNames 会逐个试开设备，耗时 1–3 秒：在 UI 线程之外调用（VM 用 Task.Run）
                using var probe = new OpenCvCameraSource();
                var names = probe.EnumerateDeviceNames();
                for (int i = 0; i < names.Count; i++)
                {
                    var text = names[i];
                    var index = i;
                    var digits = new string(text.Where(char.IsDigit).ToArray());
                    if (int.TryParse(digits, out var parsed)) index = parsed;
                    list.Add(new CameraChoice(index, text));
                }
            }
            catch (Exception ex)
            {
                UiLog.Error("CoreRecording.GetCameras", ex);
            }

            if (list.Count == 0) list.Add(new CameraChoice(0, "未检测到摄像头"));
            return list;
        }

        public async Task StartAsync(StartRecordingOptions options)
        {
            var settings = ServiceHub.Settings ?? new AppSettings().Normalize();
            var ent = _license.Current;

            var watermark = new WatermarkOptions(
                !string.IsNullOrWhiteSpace(options.WatermarkText),
                options.WatermarkText ?? string.Empty,
                options.WatermarkFontSize,
                options.WatermarkMargin)
            {
                Opacity = (int)Math.Round(Math.Clamp(settings.Watermark.OpacityPercent, 0, 100) * 255.0 / 100.0),
                Position = MapWatermarkPosition(options.WatermarkCorner),
                OffsetX = settings.Watermark.Margin,
                OffsetY = settings.Watermark.Margin,
                ImagePath = settings.Watermark.UseImage ? (settings.Watermark.ImagePath ?? string.Empty) : string.Empty,
                DeviceCode = _license.Current != null ? (ServiceHub.Services.License.Device?.DeviceCode ?? string.Empty) : string.Empty
            };

            var overlay = new CameraOverlayOptions(
                options.CameraEnabled,
                Math.Max(64, options.CameraBoxWidth),
                Math.Max(36, options.CameraBoxHeight),
                MapOverlayCorner(options.CameraCorner))
            {
                MirrorHorizontal = settings.Camera.Mirror,
                Margin = 16
            };

            var hotkey = new HotkeyGuardOptions(
                settings.Hotkeys.WinKey,
                settings.Hotkeys.WinCombos,
                settings.Hotkeys.CtrlEsc,
                settings.Hotkeys.AltTab,
                settings.Hotkeys.AltF4,
                settings.Hotkeys.TaskManager);

            var request = new RecordingRequest(
                options.MonitorIndex, options.TargetWidth, options.TargetHeight, options.Fps, options.JpegQuality,
                options.OutputDirectory, options.WantSystemAudio, options.WantMicrophone, options.CameraDeviceIndex,
                watermark, overlay, ent)
            {
                MaxSegmentBytes = settings.MaxSegmentBytes,
                EnableHotkeyGuard = settings.Hotkeys.WinKey || settings.Hotkeys.WinCombos || settings.Hotkeys.CtrlEsc
                                    || settings.Hotkeys.AltTab || settings.Hotkeys.AltF4 || settings.Hotkeys.TaskManager,
                HotkeyOptions = hotkey,
                EnablePreview = true,
                PreviewWidth = 480,
                PreviewFps = 5
            };

            _lastRequest = request;
            _startedLocal = DateTime.Now;
            Interlocked.Exchange(ref _stopHandled, 0);

            var task = _engine.StartAsync(request, CancellationToken.None);

            if (!_engine.IsRecording)
            {
                // 开始前失败（未激活 / 磁盘不足 / 路径不可写）：立即返回错误，且不创建文件
                var failed = await task.ConfigureAwait(false);
                throw new RecordingStartException(failed.ErrorCode, DescribeStartError(failed.ErrorCode));
            }

            // 录制自然结束（授权超时 / 磁盘满 / 致命错误）时通知 UI
            _ = task.ContinueWith(t =>
            {
                if (t.Status != TaskStatus.RanToCompletion) return;
                var result = t.Result;
                try
                {
                    SaveSession(result);
                    StoppedNaturally?.Invoke(this, MapStop(result));
                }
                catch (Exception ex)
                {
                    UiLog.Error("CoreRecording.NaturalStop", ex);
                }
            }, TaskScheduler.Default);
        }

        public Task PauseAsync()
        {
            _engine.Pause();
            return Task.CompletedTask;
        }

        public Task ResumeAsync()
        {
            _engine.Resume();
            return Task.CompletedTask;
        }

        public async Task<StopInfo> StopAsync()
        {
            var result = await _engine.StopAsync(StopReason.UserStop).ConfigureAwait(false);
            if (Interlocked.Exchange(ref _stopHandled, 1) == 0)
            {
                SaveSession(result);
            }
            return MapStop(result);
        }

        public void SetMicrophoneMuted(bool muted)
        {
            // Core 目前没有运行中静音接口（见交接缺口清单），这里明确不做假的“已静音”
        }

        public AudioLevels GetAudioLevels() => new(0, 0, false);

        public ValueTask DisposeAsync()
        {
            try { _engine.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3)); }
            catch (Exception ex) { UiLog.Warn("CoreRecording.Dispose: " + ex.Message); }
            return ValueTask.CompletedTask;
        }

        private void SaveSession(RecordingResult result)
        {
            if (result == null || string.IsNullOrEmpty(result.SessionId)) return;
            try
            {
                var outputDir = _lastRequest?.OutputDirectory
                                ?? ServiceHub.Settings?.OutputDirectory
                                ?? Infrastructure.AppPaths.DefaultOutputDirectory;

                var existing = _sessionStore.LoadOrDefault();
                var title = "未命名录像 " + ((existing?.Sessions?.Count ?? 0) + 1);

                var files = (result.Files ?? Array.Empty<string>())
                    .Select(p =>
                    {
                        try
                        {
                            var rel = Path.GetRelativePath(outputDir, p);
                            return rel.StartsWith("..", StringComparison.Ordinal) ? Path.GetFileName(p) : rel;
                        }
                        catch
                        {
                            return Path.GetFileName(p);
                        }
                    })
                    .ToList();

                var duration = Math.Round(result.Duration.TotalSeconds, 1);
                var record = new SessionRecord
                {
                    SessionId = result.SessionId,
                    Title = title,
                    Files = files,
                    StartedAt = ToUtcString(_startedLocal),
                    EndedAt = ToUtcString(DateTime.Now),
                    DurationSeconds = duration,
                    Width = _lastRequest?.TargetWidth ?? 0,
                    Height = _lastRequest?.TargetHeight ?? 0,
                    Fps = _lastRequest?.Fps ?? 30,
                    VideoBitrateKbps = SessionRecord.ComputeBitrateKbps(result.TotalBytes, duration),
                    TotalBytes = result.TotalBytes,
                    HasAudio = (_lastRequest?.WantSystemAudio ?? false) || (_lastRequest?.WantMicrophone ?? false),
                    Authorized = _license.Current?.Status == LicenseStatus.Active,
                    PlanId = _license.Current?.PlanId ?? 0,
                    StopReason = SessionRecord.StopReasonText(result.Reason.ToString()),
                    DroppedFrames = (int)Math.Min(int.MaxValue, result.Stats?.DroppedFrames ?? 0)
                };
                _sessionStore.Upsert(record);
            }
            catch (Exception ex)
            {
                UiLog.Error("CoreRecording.SaveSession", ex);
            }
        }

        private static StopInfo MapStop(RecordingResult result)
        {
            if (result == null) return new StopInfo(null, Array.Empty<string>(), TimeSpan.Zero, 0, "userStop", null);
            return new StopInfo(result.SessionId, result.Files ?? Array.Empty<string>(), result.Duration,
                result.TotalBytes, SessionRecord.StopReasonText(result.Reason.ToString()), result.ErrorCode);
        }

        private static PreviewFrame MapPreview(CoreSession.PreviewFrame frame)
        {
            if (frame == null) return null;
            return new Services.PreviewFrame(frame.Data, frame.Width, frame.Height, frame.Stride, DateTime.UtcNow)
            {
                IsJpeg = frame.IsJpeg
            };
        }

        private static WatermarkPosition MapWatermarkPosition(string corner) => corner?.ToLowerInvariant() switch
        {
            "topleft" => WatermarkPosition.TopLeft,
            "topright" => WatermarkPosition.TopRight,
            "bottomleft" => WatermarkPosition.BottomLeft,
            "custom" => WatermarkPosition.Custom,
            _ => WatermarkPosition.BottomRight
        };

        private static OverlayCorner MapOverlayCorner(string corner) => corner?.ToLowerInvariant() switch
        {
            "topleft" => OverlayCorner.TopLeft,
            "topright" => OverlayCorner.TopRight,
            "bottomleft" => OverlayCorner.BottomLeft,
            _ => OverlayCorner.BottomRight
        };

        private static string DescribeStartError(string code) => code switch
        {
            RecordingEngine.ErrorNotActivated => "未激活或授权无效，无法开始录制（CAPY-LIC-000）",
            RecordingEngine.ErrorExpired => "授权已过期，请续费后重试（CAPY-LIC-005）",
            RecordingEngine.ErrorDeviceMismatch => "授权与当前设备不匹配（CAPY-LIC-004）",
            RecordingEngine.ErrorTampered => "授权文件校验失败（CAPY-LIC-003）",
            RecordingEngine.ErrorDiskFull => "磁盘空间不足或输出路径不可写（CAPY-MUX-001）",
            RecordingEngine.ErrorCaptureFailed => "当前无法抓屏（可能已锁屏）（CAPY-CAP-001）",
            _ => string.IsNullOrEmpty(code) ? "录制启动失败" : "录制启动失败（" + code + "）"
        };

        private static string ToUtcString(DateTime local)
            => local.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    }

    /// <summary>录制启动失败（Core 返回了明确的错误码）。</summary>
    public sealed class RecordingStartException : Exception
    {
        public RecordingStartException(string errorCode, string message) : base(message) => ErrorCode = errorCode;
        public string ErrorCode { get; }
    }

    // ===================== 媒体库 =====================

    internal sealed class CoreLibraryGateway : ILibraryGateway
    {
        private readonly SessionStore _store = new();

        public string LastErrorCode => _store.LastErrorCode;

        public IReadOnlyList<VideoItem> Load()
        {
            var dir = SafeOutputDirectory();
            var list = new List<VideoItem>();
            foreach (var record in _store.ListRecent(500))
            {
                if (record == null) continue;
                var vi = new VideoItem
                {
                    SessionId = record.SessionId,
                    Title = string.IsNullOrWhiteSpace(record.Title) ? "未命名录像" : record.Title,
                    Files = record.Files ?? new List<string>(),
                    StartedAtLocal = ParseLocal(record.StartedAt),
                    DurationSeconds = record.DurationSeconds,
                    Width = record.Width,
                    Height = record.Height,
                    Fps = record.Fps,
                    TotalBytes = record.TotalBytes,
                    HasAudio = record.HasAudio,
                    // 注意：sessions.json 的 record.Authorized 表示"录制时是否处于有效授权"，
                    // 不是"是否已授权给管理员查看"。后者以本机是否存在 auth.json 授权包为准（AC-21/AC-22）。
                    Authorized = false,
                    PlanId = record.PlanId,
                    StopReason = record.StopReason,
                    DroppedFrames = record.DroppedFrames,
                    OutputDirectory = dir
                };
                vi.Authorized = HasAuthFile(vi);
                list.Add(vi);
            }
            return list;
        }

        public LibraryActionResult Delete(VideoItem item)
        {
            if (item == null) return LibraryActionResult.Fail("没有选中录像");
            try
            {
                var dir = item.OutputDirectory ?? SafeOutputDirectory();
                var removed = 0;
                foreach (var f in item.Files ?? new List<string>())
                {
                    var full = Path.Combine(dir, f);
                    if (File.Exists(full)) { File.Delete(full); removed++; }
                }
                _store.Remove(item.SessionId);
                return LibraryActionResult.Success(removed == 0 ? "记录已从列表移除（文件已不存在）" : $"已删除 {removed} 个文件");
            }
            catch (Exception ex)
            {
                UiLog.Error("CoreLibrary.Delete", ex);
                return LibraryActionResult.Fail("删除失败：文件可能被占用", ex.Message);
            }
        }

        /// <summary>授权包文件名：单段用 auth.json，多段用 auth.{sessionId前6位}.json（data-model §3.5）。</summary>
        private static string AuthFileName(VideoItem item)
        {
            var multi = item?.Files != null && item.Files.Count > 1;
            var sid = item?.SessionId ?? string.Empty;
            return multi ? $"auth.{(sid.Length >= 6 ? sid[..6] : sid)}.json" : "auth.json";
        }

        private static string AuthPath(VideoItem item)
            => Path.Combine(item?.OutputDirectory ?? string.Empty, AuthFileName(item));

        private static bool HasAuthFile(VideoItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.OutputDirectory)) return false;
            try { return File.Exists(AuthPath(item)); } catch { return false; }
        }

        /// <summary>
        /// 用户主动点"授权此视频给管理员查看"时，才在录像目录写 auth.json；
        /// 默认不写任何授权文件（AC-21）。不上传、不联网，只生成本地授权包，由用户自行发给客服。
        /// </summary>
        public LibraryActionResult SetAuthorized(VideoItem item, bool authorize)
        {
            if (item == null) return LibraryActionResult.Fail("没有选中录像");
            var dir = item.OutputDirectory;
            if (string.IsNullOrEmpty(dir)) dir = SafeOutputDirectory();
            var path = AuthPath(new VideoItem { SessionId = item.SessionId, Files = item.Files, OutputDirectory = dir });

            try
            {
                if (!authorize)
                {
                    if (File.Exists(path)) File.Delete(path);
                    return LibraryActionResult.Success("已删除本机授权包");
                }

                var full = item.FullPath;
                if (string.IsNullOrEmpty(full) || !File.Exists(full))
                    return LibraryActionResult.Fail("找不到录像文件，无法生成授权包", full ?? "(空)");

                var size = new FileInfo(full).Length;
                string last4 = "----", display = string.Empty;
                try
                {
                    last4 = ServiceHub.Services.License.Device?.Tail4 ?? "----";
                    display = DateTime.UtcNow.ToString("yyyy-MM-dd") + "-" + last4;
                }
                catch (Exception ex) { UiLog.Error("Auth.Device", ex); }

                var now = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
                // 字段同时满足管理端 admin.js 的导入校验（deviceCodeLast4/size）与 data-model §3.5（deviceLast4/fileSizeBytes）。
                var meta = new Dictionary<string, object>
                {
                    ["schemaVersion"] = 1,
                    ["deviceCodeLast4"] = last4,
                    ["deviceLast4"] = last4,
                    ["displayName"] = display,
                    ["sessionId"] = item.SessionId ?? string.Empty,
                    ["fileName"] = item.PrimaryFile ?? string.Empty,
                    ["size"] = size,
                    ["fileSizeBytes"] = size,
                    ["authorizedAt"] = now,
                    ["appVersion"] = "1.0.0",
                    ["note"] = ""
                };
                var json = System.Text.Json.JsonSerializer.Serialize(meta,
                    new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(path, json, new System.Text.UTF8Encoding(false));
                return new LibraryActionResult(true, "授权包已生成", path);
            }
            catch (Exception ex)
            {
                UiLog.Error("CoreLibrary.SetAuthorized", ex);
                return LibraryActionResult.Fail(authorize ? "生成授权包失败" : "撤销授权失败", ex.Message);
            }
        }

        public LibraryActionResult OpenFolder(VideoItem item)
        {
            try
            {
                var dir = item?.OutputDirectory ?? SafeOutputDirectory();
                if (!Directory.Exists(dir)) return LibraryActionResult.Fail("目录不存在", dir);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
                return LibraryActionResult.Success();
            }
            catch (Exception ex)
            {
                UiLog.Error("CoreLibrary.OpenFolder", ex);
                return LibraryActionResult.Fail("打开目录失败", ex.Message);
            }
        }

        public LibraryActionResult Play(VideoItem item)
        {
            try
            {
                var path = item?.FullPath;
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return LibraryActionResult.Fail("文件不存在", path);
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                return LibraryActionResult.Success();
            }
            catch (Exception ex)
            {
                UiLog.Error("CoreLibrary.Play", ex);
                return LibraryActionResult.Fail("无法用默认播放器打开", ex.Message);
            }
        }

        private static string SafeOutputDirectory()
        {
            var dir = ServiceHub.Settings?.OutputDirectory;
            return string.IsNullOrWhiteSpace(dir) ? Infrastructure.AppPaths.DefaultOutputDirectory : dir;
        }

        private static DateTime ParseLocal(string utcText)
        {
            if (DateTime.TryParse(utcText, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc))
                return utc.ToLocalTime();
            return DateTime.Now;
        }
    }

    // ===================== 工单 =====================

    internal sealed class CoreSupportGateway : ISupportGateway
    {
        private readonly TicketStore _store = new();

        public string LastErrorCode => _store.LastErrorCode;

        public IReadOnlyList<ChatMessage> LoadMessages()
        {
            var file = _store.LoadOrDefault();
            var messages = new List<ChatMessage>();
            foreach (var ticket in file?.Tickets ?? new List<TicketRecord>())
            {
                foreach (var m in ticket?.Messages ?? new List<TicketMessage>())
                {
                    if (m == null) continue;
                    messages.Add(new ChatMessage
                    {
                        MessageId = string.IsNullOrEmpty(m.MessageId) ? Guid.NewGuid().ToString("n") : m.MessageId,
                        Role = string.IsNullOrWhiteSpace(m.Role) ? "user" : m.Role,
                        Text = m.Text ?? string.Empty,
                        CreatedAtLocal = ParseLocal(m.CreatedAt)
                    });
                }
            }
            return messages.OrderBy(m => m.CreatedAtLocal).ToList();
        }

        public void AppendUserMessage(ChatMessage message)
        {
            if (message == null) return;
            try
            {
                var file = _store.LoadOrDefault() ?? new TicketFile();
                var ticket = file.Tickets.FirstOrDefault(t =>
                    string.Equals(t.Status, "open", StringComparison.OrdinalIgnoreCase));
                if (ticket == null)
                {
                    ticket = new TicketRecord
                    {
                        TicketId = Guid.NewGuid().ToString("n"),
                        Subject = "本机咨询",
                        Category = "other",
                        Status = "open",
                        DeviceCode = SafeDeviceCode(),
                        CreatedAt = UtcNowText(),
                        UpdatedAt = UtcNowText()
                    };
                }

                ticket.Messages.Add(new TicketMessage
                {
                    MessageId = message.MessageId,
                    Role = message.IsUser ? "user" : "admin",
                    Text = message.Text,
                    CreatedAt = message.CreatedAtLocal.ToUniversalTime()
                        .ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
                });
                ticket.UpdatedAt = UtcNowText();
                file.LastSyncAt = UtcNowText();
                _store.Upsert(ticket);
            }
            catch (Exception ex)
            {
                UiLog.Error("CoreSupport.Append", ex);
            }
        }

        private static string UtcNowText()
            => DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

        private static string SafeDeviceCode()
        {
            try { return ServiceHub.Services.License?.Device?.DeviceCode ?? string.Empty; }
            catch { return string.Empty; }
        }

        private static DateTime ParseLocal(string utcText)
        {
            if (DateTime.TryParse(utcText, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc))
                return utc.ToLocalTime();
            return DateTime.Now;
        }
    }
}
