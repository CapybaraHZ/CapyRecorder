using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CapyRecorder.App.Infrastructure;
using CapyRecorder.App.Services;
using CapyRecorder.App.Views.Dialogs;

namespace CapyRecorder.App.ViewModels
{
    public sealed class ResolutionOption
    {
        public ResolutionOption(int width, int height)
        {
            Width = width;
            Height = height;
            Label = $"{width} × {height}";
        }

        public int Width { get; }
        public int Height { get; }
        public string Label { get; }
    }

    public sealed class RecordViewModel : ObservableObject
    {
        private readonly INavigationHost _host;
        private readonly IRecordingGateway _gateway;
        private readonly ILicenseGateway _license;
        private readonly AppSettings _settings;

        private readonly DispatcherTimer _tickTimer;
        private readonly DispatcherTimer _levelTimer;
        private readonly Stopwatch _stopwatch = new();
        private readonly Stopwatch _previewThrottle = Stopwatch.StartNew();

        private EntitlementInfo _entitlement = EntitlementInfo.Unlicensed();
        private bool _isRecording;
        private bool _isPaused;
        private bool _isStarting;
        private TimeSpan _elapsed;
        private int _statFps;
        private double _statCpu;
        private long _droppedFrames;
        private long _writtenBytes;
        private string _errorMessage = string.Empty;
        private string _infoMessage = string.Empty;
        private string _countdownText = string.Empty;
        private double _systemLevel;
        private double _micLevel;
        private bool _levelsAvailable;
        private bool _isMicMuted;
        private string _diskFreeText = "—";
        private bool _diskLow;
        private string _previewPlaceholder = "未开始录制";
        private System.Windows.Media.ImageSource _previewImage;
        private WriteableBitmap _rawBitmap;
        private bool _hasPreview;

        private MonitorChoice _selectedMonitor;
        private CameraChoice _selectedCamera;
        private ResolutionOption _selectedResolution;
        private int _selectedFps;

        public RecordViewModel(INavigationHost host)
        {
            _host = host;
            _settings = ServiceHub.Settings ?? new AppSettings().Normalize();
            var services = ServiceHub.Services;
            _gateway = services.Recording;
            _license = services.License;

            _gateway.PreviewReady += OnPreviewReady;
            _gateway.StatsChanged += OnStatsChanged;
            _gateway.ErrorRaised += OnEngineError;
            _gateway.StoppedNaturally += OnStoppedNaturally;

            Monitors = new ObservableCollection<MonitorChoice>();
            Cameras = new ObservableCollection<CameraChoice>();
            Resolutions = new ObservableCollection<ResolutionOption>
            {
                new(1280, 720), new(1920, 1080)
            };
            FpsOptions = new ObservableCollection<int> { 15, 20, 24, 25, 30, 60 };

            _selectedResolution = new ResolutionOption(_settings.Width, _settings.Height);
            _selectedFps = _settings.Fps;

            LoadDevices();
            _ = LoadCamerasAsync();

            StartCommand = new AsyncRelayCommand(StartAsync, () => !IsRecording && !_isStarting, ex => SetError("开始录制", ex));
            StopCommand = new AsyncRelayCommand(StopAsync, () => IsRecording, ex => SetError("停止录制", ex));
            PauseCommand = new AsyncRelayCommand(TogglePauseAsync, () => IsRecording, ex => SetError("暂停/继续", ex));
            ToggleMicMuteCommand = new RelayCommand(() => IsMicMuted = !IsMicMuted);
            BrowseImageCommand = new RelayCommand(BrowseWatermarkImage);
            CopyDeviceCodeCommand = new RelayCommand(CopyDeviceCode);

            _tickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _tickTimer.Tick += (_, _) => OnTick();
            _levelTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _levelTimer.Tick += (_, _) => PollLevels();
            _levelTimer.Start();

            UpdateDiskFree();
        }

        public event EventHandler RecordingCompleted;

        // ===== 设备与录制参数 =====
        public ObservableCollection<MonitorChoice> Monitors { get; }
        public ObservableCollection<CameraChoice> Cameras { get; }
        public ObservableCollection<ResolutionOption> Resolutions { get; }
        public ObservableCollection<int> FpsOptions { get; }

        public ICommand StartCommand { get; }
        public ICommand StopCommand { get; }
        public ICommand PauseCommand { get; }
        public ICommand ToggleMicMuteCommand { get; }
        public ICommand BrowseImageCommand { get; }
        public ICommand CopyDeviceCodeCommand { get; }

        public string SourceKind
        {
            get => _settings.RecordSource;
            set
            {
                if (_settings.RecordSource == value) return;
                _settings.RecordSource = value;
                SaveSettings();
                Raise(nameof(SourceKind), nameof(SourceLabel), nameof(IsMonitorSource), nameof(IsCameraSource), nameof(PreviewPlaceholder));
            }
        }

        public string SourceLabel => SourceKind switch
        {
            "monitor" => "指定显示器",
            "camera" => "摄像头",
            "camera+screen" => "摄像头 + 屏幕",
            _ => "全屏"
        };

        public bool IsMonitorSource => SourceKind == "monitor";
        public bool IsCameraSource => SourceKind is "camera" or "camera+screen";

        public MonitorChoice SelectedMonitor
        {
            get => _selectedMonitor;
            set
            {
                if (SetProperty(ref _selectedMonitor, value) && value != null)
                {
                    _settings.MonitorIndex = value.Index;
                    SaveSettings();
                }
            }
        }

        public CameraChoice SelectedCamera
        {
            get => _selectedCamera;
            set
            {
                if (SetProperty(ref _selectedCamera, value) && value != null)
                {
                    _settings.Camera.DeviceIndex = value.Index;
                    SaveSettings();
                }
            }
        }

        /// <summary>画质预设：流畅 720p30 / 均衡 1080p30 / 高清 1080p60（不提供 4K）。</summary>
        public string PresetKey
        {
            get => _settings.QualityPreset;
            set
            {
                if (_settings.QualityPreset == value) return;
                _settings.QualityPreset = value;
                switch (value)
                {
                    case "smooth": SetResolution(1280, 720); SetFps(30); break;
                    case "hd": SetResolution(1920, 1080); SetFps(60); break;
                    default: SetResolution(1920, 1080); SetFps(30); break;
                }
                SaveSettings();
                Raise(nameof(PresetKey), nameof(PresetSummary));
            }
        }

        public string PresetSummary => PresetKey switch
        {
            "smooth" => "1280 × 720 · 30 fps",
            "hd" => "1920 × 1080 · 60 fps",
            _ => "1920 × 1080 · 30 fps"
        };

        public ResolutionOption SelectedResolution
        {
            get => _selectedResolution;
            set
            {
                if (value == null) return;
                SetResolution(value.Width, value.Height);
                SaveSettings();
                Raise(nameof(SelectedResolution), nameof(PresetSummary));
            }
        }

        public int SelectedFps
        {
            get => _selectedFps;
            set
            {
                if (value <= 0) return;
                SetFps(value);
                SaveSettings();
                Raise(nameof(SelectedFps), nameof(PresetSummary));
            }
        }

        public int JpegQuality
        {
            get => _settings.JpegQuality;
            set
            {
                if (_settings.JpegQuality == value) return;
                _settings.JpegQuality = value;
                OnPropertyChanged();
                SaveSettings();
            }
        }

        public string QualityPresetHint => "预设只影响分辨率与帧率；高级参数在下面单独调整。";

        // ===== 音频 =====
        public bool IsSystemAudio
        {
            get => _settings.Audio.SystemAudio;
            set
            {
                if (_settings.Audio.SystemAudio == value) return;
                _settings.Audio.SystemAudio = value;
                OnPropertyChanged();
                SaveSettings();
            }
        }

        public bool IsMicrophone
        {
            get => _settings.Audio.Microphone;
            set
            {
                if (_settings.Audio.Microphone == value) return;
                _settings.Audio.Microphone = value;
                OnPropertyChanged();
                SaveSettings();
            }
        }

        public double SystemLevel { get => _systemLevel; private set => SetProperty(ref _systemLevel, value); }
        public double MicLevel { get => _micLevel; private set => SetProperty(ref _micLevel, value); }
        public bool LevelsAvailable { get => _levelsAvailable; private set => SetProperty(ref _levelsAvailable, value); }
        public string LevelHint => LevelsAvailable ? "实时电平" : "电平未接入（Core 未提供音频电平数据）";

        public bool MuteSupported => _gateway.SupportsMicrophoneMute;

        public string MuteHint => MuteSupported
            ? "录制中可随时静音麦克风（系统声音不受影响）"
            : "Core 未提供运行中静音接口，本次录制期间无法动态静音；如需静音请在开始前关闭麦克风。";

        public bool IsMicMuted
        {
            get => _isMicMuted;
            set
            {
                if (!SetProperty(ref _isMicMuted, value)) return;
                if (!MuteSupported)
                {
                    ErrorMessage = "麦克风静音未接入：Core 未提供运行中静音接口";
                    return;
                }
                try { _gateway.SetMicrophoneMuted(value); }
                catch (Exception ex) { SetError("麦克风静音", ex); }
            }
        }

        // ===== 水印 =====
        public bool WatermarkEnabled
        {
            get => _settings.Watermark.Enabled;
            set
            {
                if (_settings.Watermark.Enabled == value) return;
                _settings.Watermark.Enabled = value;
                OnPropertyChanged();
                SaveSettings();
            }
        }

        public string WatermarkText
        {
            get => _settings.Watermark.Text;
            set
            {
                if (_settings.Watermark.Text == value) return;
                _settings.Watermark.Text = value ?? string.Empty;
                OnPropertyChanged();
                SaveSettings();
            }
        }

        public int WatermarkFontSize
        {
            get => _settings.Watermark.FontSize;
            set
            {
                var v = Math.Clamp(value, 10, 64);
                if (_settings.Watermark.FontSize == v) return;
                _settings.Watermark.FontSize = v;
                OnPropertyChanged();
                SaveSettings();
            }
        }

        public string WatermarkCorner
        {
            get => _settings.Watermark.Corner;
            set
            {
                if (_settings.Watermark.Corner == value) return;
                _settings.Watermark.Corner = value;
                OnPropertyChanged();
                SaveSettings();
            }
        }

        public int WatermarkOpacity
        {
            get => _settings.Watermark.OpacityPercent;
            set
            {
                var v = Math.Clamp(value, 10, 100);
                if (_settings.Watermark.OpacityPercent == v) return;
                _settings.Watermark.OpacityPercent = v;
                OnPropertyChanged();
                SaveSettings();
            }
        }

        public bool UseImageWatermark
        {
            get => _settings.Watermark.UseImage;
            set
            {
                if (_settings.Watermark.UseImage == value) return;
                _settings.Watermark.UseImage = value;
                OnPropertyChanged();
                SaveSettings();
            }
        }

        public string WatermarkImagePath
        {
            get => _settings.Watermark.ImagePath;
            private set
            {
                _settings.Watermark.ImagePath = value ?? string.Empty;
                OnPropertyChanged();
                SaveSettings();
            }
        }

        public string WatermarkImageLabel => string.IsNullOrWhiteSpace(WatermarkImagePath) ? "未选择图片" : Path.GetFileName(WatermarkImagePath);

        // ===== 按键限制 =====
        public bool BlockWinKey
        {
            get => _settings.Hotkeys.WinKey;
            set { if (_settings.Hotkeys.WinKey == value) return; _settings.Hotkeys.WinKey = value; OnPropertyChanged(); SaveSettings(); }
        }

        public bool BlockWinCombos
        {
            get => _settings.Hotkeys.WinCombos;
            set { if (_settings.Hotkeys.WinCombos == value) return; _settings.Hotkeys.WinCombos = value; OnPropertyChanged(); SaveSettings(); }
        }

        public bool BlockCtrlEsc
        {
            get => _settings.Hotkeys.CtrlEsc;
            set { if (_settings.Hotkeys.CtrlEsc == value) return; _settings.Hotkeys.CtrlEsc = value; OnPropertyChanged(); SaveSettings(); }
        }

        public bool BlockAltTab
        {
            get => _settings.Hotkeys.AltTab;
            set { if (_settings.Hotkeys.AltTab == value) return; _settings.Hotkeys.AltTab = value; OnPropertyChanged(); SaveSettings(); }
        }

        public bool BlockAltF4
        {
            get => _settings.Hotkeys.AltF4;
            set { if (_settings.Hotkeys.AltF4 == value) return; _settings.Hotkeys.AltF4 = value; OnPropertyChanged(); SaveSettings(); }
        }

        public bool BlockTaskManager
        {
            get => _settings.Hotkeys.TaskManager;
            set
            {
                if (_settings.Hotkeys.TaskManager == value) return;
                if (value && !Dialogs.Confirm("开启任务管理器屏蔽",
                        "屏蔽 Ctrl+Shift+Esc 会影响你关闭无响应程序的能力。\n建议只在演示/考试等受控场景开启。\n\n确定要开启吗？"))
                {
                    // 绑定已翻转，需要显式通知回退
                    OnPropertyChanged();
                    return;
                }
                _settings.Hotkeys.TaskManager = value;
                OnPropertyChanged();
                SaveSettings();
            }
        }

        public string HotkeyFixedHint => "紧急恢复：Ctrl + Alt + Shift + F12（固定开启，不可关闭）";

        // ===== 状态 =====
        public bool CountdownEnabled
        {
            get => _settings.CountdownEnabled;
            set { if (_settings.CountdownEnabled == value) return; _settings.CountdownEnabled = value; OnPropertyChanged(); SaveSettings(); }
        }

        public bool IsRecording
        {
            get => _isRecording;
            private set
            {
                if (!SetProperty(ref _isRecording, value)) return;
                Raise(nameof(IsIdle), nameof(IsConfigEnabled), nameof(RecordButtonText));
                RelayCommand.Refresh();
            }
        }

        public bool IsPaused
        {
            get => _isPaused;
            private set
            {
                if (!SetProperty(ref _isPaused, value)) return;
                Raise(nameof(PauseButtonText));
            }
        }

        public bool IsIdle => !IsRecording;
        public bool IsConfigEnabled => !IsRecording;
        public string RecordButtonText => IsRecording ? "停止录制" : "开始录制";
        public string PauseButtonText => IsPaused ? "继续" : "暂停";

        public string ElapsedText
        {
            get
            {
                var t = _elapsed;
                return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss");
            }
        }

        public string StatsText
        {
            get
            {
                var parts = new List<string>();
                if (_statFps > 0) parts.Add($"{_statFps} fps");
                if (_statCpu > 0) parts.Add($"CPU {_statCpu:0}%");
                parts.Add($"丢帧 {_droppedFrames}");
                return string.Join(" · ", parts);
            }
        }

        public string WrittenText => FormatBytes(_writtenBytes);
        public string CountdownText { get => _countdownText; private set => SetProperty(ref _countdownText, value); }
        public bool HasCountdown => !string.IsNullOrEmpty(CountdownText);

        public string ErrorMessage
        {
            get => _errorMessage;
            private set { if (SetProperty(ref _errorMessage, value)) OnPropertyChanged(nameof(HasError)); }
        }

        public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

        public string InfoMessage
        {
            get => _infoMessage;
            private set { if (SetProperty(ref _infoMessage, value)) OnPropertyChanged(nameof(HasInfo)); }
        }

        public bool HasInfo => !string.IsNullOrEmpty(InfoMessage);

        public string PreviewPlaceholder
        {
            get => IsRecording ? "等待画面…" : (IsCameraSource ? "未开始录制 · 摄像头预览将在录制时显示" : "未开始录制");
        }

        public System.Windows.Media.ImageSource PreviewImage { get => _previewImage; private set => SetProperty(ref _previewImage, value); }
        public bool HasPreview { get => _hasPreview; private set => SetProperty(ref _hasPreview, value); }

        public string DiskFreeText { get => _diskFreeText; private set => SetProperty(ref _diskFreeText, value); }
        public bool DiskLow { get => _diskLow; private set => SetProperty(ref _diskLow, value); }

        public string EntitlementNote => _entitlement.Status == EntState.Active
            ? $"已授权：{_entitlement.PlanName} · {_entitlement.ExpiryText}"
            : (_entitlement.Status == EntState.Expired
                ? "授权已到期：请续费后再录制"
                : "未激活：点击开始录制会跳到激活页");

        public bool CanRecordNow => _entitlement.CanRecord;
        public string DeviceCodeTail => _host is MainViewModel m ? m.DeviceCode : string.Empty;

        // ===== 生命周期 =====
        public void OnEntitlementChanged(EntitlementInfo ent)
        {
            _entitlement = ent;
            Raise(nameof(EntitlementNote), nameof(CanRecordNow), nameof(PreviewPlaceholder));
        }

        public void LoadDevices()
        {            try
            {
                Monitors.Clear();
                foreach (var m in _gateway.GetMonitors()) Monitors.Add(m);
                if (Monitors.Count == 0) Monitors.Add(new MonitorChoice(1, "未检测到显示器（占位）"));
                _selectedMonitor = Monitors[0];
                foreach (var m in Monitors)
                {
                    if (m.Index == _settings.MonitorIndex) { _selectedMonitor = m; break; }
                }
                OnPropertyChanged(nameof(SelectedMonitor));
            }
            catch (Exception ex)
            {
                SetError("枚举显示器", ex);
            }

            try
            {
                Cameras.Clear();
                foreach (var c in _gateway.GetCameras()) Cameras.Add(c);
                if (Cameras.Count == 0) Cameras.Add(new CameraChoice(0, "未检测到摄像头"));
                _selectedCamera = Cameras[0];
                foreach (var c in Cameras)
                {
                    if (c.Index == _settings.Camera.DeviceIndex) { _selectedCamera = c; break; }
                }
                OnPropertyChanged(nameof(SelectedCamera));
            }
            catch (Exception ex)
            {
                SetError("枚举摄像头", ex);
            }
        }

        /// <summary>摄像头枚举要逐个试开设备（1–3 秒），放后台线程做，避免主界面卡住。</summary>
        private async Task LoadCamerasAsync()
        {
            try
            {
                var list = await Task.Run(() => _gateway.GetCameras()).ConfigureAwait(true);
                if (list == null || list.Count == 0) return;
                var app = System.Windows.Application.Current;
                if (app?.Dispatcher == null) return;
                app.Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        var previous = _selectedCamera?.Index ?? _settings.Camera.DeviceIndex;
                        Cameras.Clear();
                        foreach (var c in list) Cameras.Add(c);
                        _selectedCamera = Cameras.FirstOrDefault(c => c.Index == previous) ?? Cameras[0];
                        OnPropertyChanged(nameof(SelectedCamera));
                    }
                    catch (Exception ex)
                    {
                        UiLog.Error("Record.LoadCameras", ex);
                    }
                }));
            }
            catch (Exception ex)
            {
                UiLog.Warn("摄像头枚举失败：" + ex.Message);
            }
        }

        /// <summary>设置页修改默认值后调用：重新读取共享配置并刷新全部绑定。</summary>
        public void ReloadFromSettings()
        {
            _selectedResolution = new ResolutionOption(_settings.Width, _settings.Height);
            _selectedFps = _settings.Fps;
            Raise(nameof(SourceKind), nameof(PresetKey), nameof(PresetSummary), nameof(SelectedResolution),
                nameof(SelectedFps), nameof(JpegQuality), nameof(IsSystemAudio), nameof(IsMicrophone),
                nameof(WatermarkEnabled), nameof(WatermarkText), nameof(WatermarkFontSize), nameof(WatermarkCorner),
                nameof(WatermarkOpacity), nameof(UseImageWatermark), nameof(WatermarkImageLabel),
                nameof(BlockWinKey), nameof(BlockWinCombos), nameof(BlockCtrlEsc), nameof(BlockAltTab),
                nameof(BlockAltF4), nameof(BlockTaskManager), nameof(CountdownEnabled), nameof(IsMonitorSource),
                nameof(IsCameraSource), nameof(PreviewPlaceholder));
            UpdateDiskFree();
        }

        // ===== 命令实现 =====
        private async Task StartAsync()
        {
            ErrorMessage = string.Empty;
            InfoMessage = string.Empty;

            EntitlementInfo ent;
            try { ent = _license.Reload(); }
            catch (Exception ex) { SetError("读取授权", ex); return; }
            OnEntitlementChanged(ent);

            if (!ent.CanRecord)
            {
                var message = ent.Status == EntState.Expired
                    ? "授权已到期，续费后才能开始录制。"
                    : "当前未激活，无法开始录制。请先在激活页输入激活码。";
                Dialogs.Info("需要激活", message + "\n\n（本次点击不会创建任何录像文件）");
                _host.Navigate("activate");
                return;
            }

            var outputDir = _settings.OutputDirectory;
            try
            {
                if (string.IsNullOrWhiteSpace(outputDir)) outputDir = AppPaths.DefaultOutputDirectory;
                Directory.CreateDirectory(outputDir);
                _settings.OutputDirectory = outputDir;
            }
            catch (Exception ex)
            {
                SetError("输出目录不可用", ex);
                return;
            }

            if (_settings.CountdownEnabled)
            {
                _isStarting = true;
                RelayCommand.Refresh();
                for (int i = 3; i >= 1; i--)
                {
                    CountdownText = i.ToString();
                    await Task.Delay(1000);
                }
                CountdownText = string.Empty;
                _isStarting = false;
            }

            var options = BuildOptions(outputDir);
            try
            {
                await _gateway.StartAsync(options);
                _stopwatch.Restart();
                _elapsed = TimeSpan.Zero;
                _tickTimer.Start();
                IsRecording = true;
                IsPaused = false;
                HasPreview = false;
                PreviewImage = null;
                InfoMessage = $"正在录制 · {options.TargetWidth}×{options.TargetHeight} · {options.Fps} fps";
                Raise(nameof(ElapsedText), nameof(WrittenText), nameof(PreviewPlaceholder));
            }
            catch (NotReadyException ex)
            {
                SetError("开始录制", ex.Message + (string.IsNullOrEmpty(ex.Detail) ? string.Empty : "：" + ex.Detail));
            }
            catch (Exception ex)
            {
                SetError("开始录制", ex);
            }
            finally
            {
                _isStarting = false;
                RelayCommand.Refresh();
            }
        }

        private async Task StopAsync()
        {
            try
            {
                var result = await _gateway.StopAsync();
                _tickTimer.Stop();
                _stopwatch.Stop();
                IsRecording = false;
                IsPaused = false;
                CountdownText = string.Empty;

                var count = result?.Files?.Count ?? 0;
                var size = result?.TotalBytes ?? 0;
                InfoMessage = count == 0
                    ? "录制已停止，但没有产生文件（请查看日志）"
                    : $"已保存 {count} 个文件 · {FormatBytes(size)} · 时长 {FormatDuration(result.Duration)}";

                if (!string.IsNullOrEmpty(result?.ErrorCode))
                    ErrorMessage = $"录制结束时报告：{result.ErrorCode}";

                RecordingCompleted?.Invoke(this, EventArgs.Empty);
                UpdateDiskFree();
            }
            catch (NotReadyException ex)
            {
                SetError("停止录制", ex.Message);
            }
            catch (Exception ex)
            {
                SetError("停止录制", ex);
                IsRecording = false;
            }
        }

        private async Task TogglePauseAsync()
        {
            try
            {
                if (IsPaused)
                {
                    await _gateway.ResumeAsync();
                    IsPaused = false;
                    _stopwatch.Start();
                    InfoMessage = "已继续录制";
                }
                else
                {
                    await _gateway.PauseAsync();
                    IsPaused = true;
                    _stopwatch.Stop();
                    InfoMessage = "已暂停（计时停止，画面不再写入）";
                }
            }
            catch (NotReadyException ex)
            {
                SetError("暂停/继续", ex.Message);
            }
            catch (Exception ex)
            {
                SetError("暂停/继续", ex);
            }
        }

        private StartRecordingOptions BuildOptions(string outputDir)
        {
            var cameraEnabled = SourceKind is "camera" or "camera+screen";
            var width = _settings.Width;
            var height = _settings.Height;
            if (SourceKind == "camera")
            {
                width = Math.Max(2, width);
            }

            return new StartRecordingOptions(
                MonitorIndex: SourceKind == "monitor" ? (_selectedMonitor?.Index ?? _settings.MonitorIndex) : 0,
                TargetWidth: width,
                TargetHeight: height,
                Fps: _settings.Fps,
                JpegQuality: _settings.JpegQuality,
                OutputDirectory: outputDir,
                WantSystemAudio: _settings.Audio.SystemAudio,
                WantMicrophone: _settings.Audio.Microphone,
                CameraDeviceIndex: _settings.Camera.DeviceIndex,
                CameraEnabled: cameraEnabled,
                WatermarkText: _settings.Watermark.Enabled ? _settings.Watermark.Text : string.Empty,
                WatermarkFontSize: _settings.Watermark.FontSize,
                WatermarkMargin: _settings.Watermark.Margin,
                WatermarkCorner: _settings.Watermark.Corner,
                CameraCorner: _settings.Camera.Corner,
                CameraBoxWidth: _settings.Camera.BoxWidth,
                CameraBoxHeight: _settings.Camera.BoxHeight);
        }

        private void BrowseWatermarkImage()
        {
            try
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "选择水印图片",
                    Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp|所有文件|*.*",
                    CheckFileExists = true
                };
                if (dlg.ShowDialog() == true)
                {
                    WatermarkImagePath = dlg.FileName;
                    UseImageWatermark = true;
                    Raise(nameof(WatermarkImageLabel));
                }
            }
            catch (Exception ex)
            {
                SetError("选择水印图片", ex);
            }
        }

        private void CopyDeviceCode()
        {
            try
            {
                if (string.IsNullOrEmpty(DeviceCodeTail)) return;
                System.Windows.Clipboard.SetText(DeviceCodeTail);
                InfoMessage = "设备码已复制";
            }
            catch (Exception ex)
            {
                SetError("复制设备码", ex);
            }
        }

        // ===== 事件回调（Core 在后台线程触发） =====
        /// <summary>
        /// Core 在后台线程回调；这里 Dispatcher.Invoke 且 ≥100ms 节流（4–8 fps 足够）。
        /// Core 默认推 JPEG 缩略图（PreviewFrame.IsJpeg=true），用 BitmapImage 解码；
        /// 若未来 Core 改为推 BGRA 原始帧，则复用同一个 WriteableBitmap 写像素（不每帧 new）。
        /// </summary>
        private void OnPreviewReady(object sender, PreviewFrame frame)
        {
            if (frame?.Bgra == null || frame.Width <= 0 || frame.Height <= 0) return;
            if (_previewThrottle.ElapsedMilliseconds < 100) return;
            _previewThrottle.Restart();

            var app = System.Windows.Application.Current;
            if (app?.Dispatcher == null) return;
            app.Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (frame.IsJpeg)
                    {
                        using var ms = new MemoryStream(frame.Bgra, 0, frame.Bgra.Length, writable: false);
                        var image = new BitmapImage();
                        image.BeginInit();
                        image.CacheOption = BitmapCacheOption.OnLoad;
                        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                        image.StreamSource = ms;
                        image.EndInit();
                        image.Freeze();
                        PreviewImage = image;
                    }
                    else
                    {
                        var stride = frame.Stride > 0 ? frame.Stride : frame.Width * 4;
                        if (_rawBitmap == null || _rawBitmap.PixelWidth != frame.Width || _rawBitmap.PixelHeight != frame.Height)
                        {
                            _rawBitmap = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null);
                        }
                        _rawBitmap.WritePixels(new System.Windows.Int32Rect(0, 0, frame.Width, frame.Height), frame.Bgra, stride, 0);
                        PreviewImage = _rawBitmap;
                    }
                    HasPreview = true;
                }
                catch (Exception ex)
                {
                    UiLog.Error("Preview.Decode", ex);
                }
            }), DispatcherPriority.Background);
        }

        private void OnStatsChanged(object sender, RecordingStatusInfo stats)
        {
            if (stats == null) return;
            var app = System.Windows.Application.Current;
            app?.Dispatcher.BeginInvoke(new Action(() =>
            {
                _statFps = stats.Fps;
                _statCpu = stats.CpuPercent;
                _droppedFrames = stats.DroppedFrames;
                _writtenBytes = stats.WrittenBytes;
                if (stats.Elapsed > TimeSpan.Zero) _elapsed = stats.Elapsed;
                Raise(nameof(StatsText), nameof(WrittenText), nameof(ElapsedText));
            }));
        }

        private void OnEngineError(object sender, EngineErrorInfo error)
        {
            if (error == null) return;
            var app = System.Windows.Application.Current;
            app?.Dispatcher.BeginInvoke(new Action(() =>
            {
                ErrorMessage = $"{error.ErrorCode} · {error.Message}";
            }));
        }

        private void OnTick()
        {
            if (!IsRecording) return;
            _elapsed = _stopwatch.Elapsed;
            OnPropertyChanged(nameof(ElapsedText));
            UpdateDiskFree();
        }

        private void OnStoppedNaturally(object sender, StopInfo info)
        {
            var app = System.Windows.Application.Current;
            app?.Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    _tickTimer.Stop();
                    _stopwatch.Stop();
                    IsRecording = false;
                    IsPaused = false;
                    if (!string.IsNullOrEmpty(info?.ErrorCode)) ErrorMessage = $"录制已结束：{info.ErrorCode}";
                    InfoMessage = info == null
                        ? "录制已结束"
                        : $"录制已结束 · {info.StopReason} · {FormatBytes(info.TotalBytes)} · {FormatDuration(info.Duration)}";
                    RecordingCompleted?.Invoke(this, EventArgs.Empty);
                    UpdateDiskFree();
                }
                catch (Exception ex)
                {
                    UiLog.Error("Record.NaturalStop", ex);
                }
            }));
        }

        private void PollLevels()
        {
            try
            {
                var levels = _gateway.GetAudioLevels();
                LevelsAvailable = levels != null && levels.Available;
                SystemLevel = levels?.SystemLevel ?? 0;
                MicLevel = levels?.MicLevel ?? 0;
                OnPropertyChanged(nameof(LevelHint));
            }
            catch
            {
                LevelsAvailable = false;
            }
        }

        private void UpdateDiskFree()
        {
            try
            {
                var dir = string.IsNullOrWhiteSpace(_settings.OutputDirectory) ? AppPaths.DefaultOutputDirectory : _settings.OutputDirectory;
                var root = Path.GetPathRoot(dir);
                if (string.IsNullOrEmpty(root)) return;
                var drive = new DriveInfo(root);
                var free = drive.AvailableFreeSpace;
                DiskFreeText = FormatBytes(free) + " 可用";
                DiskLow = free < 2L * 1024 * 1024 * 1024;
            }
            catch (Exception ex)
            {
                DiskFreeText = "无法读取磁盘空间";
                UiLog.Warn("UpdateDiskFree: " + ex.Message);
            }
        }

        private void SetResolution(int width, int height)
        {
            _settings.Width = width;
            _settings.Height = height;
            _selectedResolution = Resolutions.FirstOrDefault(r => r.Width == width && r.Height == height)
                                  ?? new ResolutionOption(width, height);
            OnPropertyChanged(nameof(SelectedResolution));
        }

        private void SetFps(int fps)
        {
            _settings.Fps = fps;
            _selectedFps = fps;
            OnPropertyChanged(nameof(SelectedFps));
        }

        private void SaveSettings()
        {
            try { ServiceHub.SaveSettings(); }
            catch (Exception ex) { UiLog.Error("Record.SaveSettings", ex); }
        }

        private void SetError(string context, Exception ex)
        {
            UiLog.Error("Record." + context, ex);
            ErrorMessage = (ex as NotReadyException)?.Message ?? (context + "失败：" + ex.Message);
        }

        private void SetError(string context, string message)
        {
            ErrorMessage = $"{context}：{message}";
        }

        private static string FormatBytes(long bytes)
        {
            double b = bytes;
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            int i = 0;
            while (b >= 1024 && i < units.Length - 1) { b /= 1024; i++; }
            return i == 0 ? $"{b:0} {units[0]}" : $"{b:0.#} {units[i]}";
        }

        private static string FormatDuration(TimeSpan t)
            => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss");
    }
}
