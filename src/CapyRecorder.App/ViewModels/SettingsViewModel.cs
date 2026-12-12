using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using CapyRecorder.App.Infrastructure;
using CapyRecorder.App.Services;
using CapyRecorder.App.Views.Dialogs;

namespace CapyRecorder.App.ViewModels
{
    public sealed class SettingsViewModel : ObservableObject
    {
        private readonly INavigationHost _host;
        private readonly AppSettings _settings;
        private readonly ILicenseGateway _license;

        private string _statusMessage = string.Empty;
        private string _errorMessage = string.Empty;

        public SettingsViewModel(INavigationHost host)
        {
            _host = host;
            _settings = ServiceHub.Settings ?? new AppSettings().Normalize();
            _license = ServiceHub.Services.License;

            BrowseOutputCommand = new RelayCommand(BrowseOutput);
            SaveCommand = new RelayCommand(Save);
            OpenDataFolderCommand = new RelayCommand(OpenDataFolder);
            LogoutCommand = new RelayCommand(Logout);
            GoSupportCommand = new RelayCommand(() => _host.Navigate("support"));
            GoPurchaseCommand = new RelayCommand(() => _host.Navigate("purchase"));

            Resolutions = new[] { new ResolutionOption(1280, 720), new ResolutionOption(1920, 1080) };
            FpsOptions = new[] { 15, 20, 24, 25, 30 };
            CameraSizes = new[] { "小（240×135）", "中（320×180）", "大（480×270）" };
        }

        public ICommand BrowseOutputCommand { get; }
        public ICommand SaveCommand { get; }
        public ICommand OpenDataFolderCommand { get; }
        public ICommand LogoutCommand { get; }
        public ICommand GoSupportCommand { get; }
        public ICommand GoPurchaseCommand { get; }

        public ResolutionOption[] Resolutions { get; }
        public int[] FpsOptions { get; }
        public string[] CameraSizes { get; }

        // ===== 输出 =====
        public string OutputDirectory
        {
            get => _settings.OutputDirectory;
            set
            {
                if (_settings.OutputDirectory == value) return;
                _settings.OutputDirectory = value;
                OnPropertyChanged();
            }
        }

        // ===== 默认录制参数 =====
        public ResolutionOption SelectedResolution
        {
            get => Array.Find(Resolutions, r => r.Width == _settings.Width && r.Height == _settings.Height) ?? Resolutions[0];
            set
            {
                if (value == null) return;
                _settings.Width = value.Width;
                _settings.Height = value.Height;
                Raise(nameof(SelectedResolution));
            }
        }

        public int SelectedFps
        {
            get => _settings.Fps;
            set
            {
                if (value <= 0) return;
                _settings.Fps = value;
                OnPropertyChanged();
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
            }
        }

        public bool DefaultSystemAudio
        {
            get => _settings.Audio.SystemAudio;
            set { if (_settings.Audio.SystemAudio == value) return; _settings.Audio.SystemAudio = value; OnPropertyChanged(); }
        }

        public bool DefaultMicrophone
        {
            get => _settings.Audio.Microphone;
            set { if (_settings.Audio.Microphone == value) return; _settings.Audio.Microphone = value; OnPropertyChanged(); }
        }

        public bool CountdownEnabled
        {
            get => _settings.CountdownEnabled;
            set { if (_settings.CountdownEnabled == value) return; _settings.CountdownEnabled = value; OnPropertyChanged(); }
        }

        // ===== 水印默认值 =====
        public bool WatermarkEnabled
        {
            get => _settings.Watermark.Enabled;
            set { if (_settings.Watermark.Enabled == value) return; _settings.Watermark.Enabled = value; OnPropertyChanged(); }
        }

        public string WatermarkText
        {
            get => _settings.Watermark.Text;
            set { _settings.Watermark.Text = value ?? string.Empty; OnPropertyChanged(); }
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
            }
        }

        public string WatermarkCorner
        {
            get => _settings.Watermark.Corner;
            set { if (_settings.Watermark.Corner == value) return; _settings.Watermark.Corner = value; OnPropertyChanged(); }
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
            }
        }

        public int WatermarkMargin
        {
            get => _settings.Watermark.Margin;
            set
            {
                var v = Math.Clamp(value, 0, 200);
                if (_settings.Watermark.Margin == v) return;
                _settings.Watermark.Margin = v;
                OnPropertyChanged();
            }
        }

        public string WatermarkVariablesHint => "可用变量：{yyyy-MM-dd HH:mm}、{device4}（识别码后四位）。";

        // ===== 摄像头画中画 =====
        public bool CameraEnabled
        {
            get => _settings.Camera.Enabled;
            set { if (_settings.Camera.Enabled == value) return; _settings.Camera.Enabled = value; OnPropertyChanged(); }
        }

        public string CameraCorner
        {
            get => _settings.Camera.Corner;
            set { if (_settings.Camera.Corner == value) return; _settings.Camera.Corner = value; OnPropertyChanged(); }
        }

        public string CameraSizeKey
        {
            get => _settings.Camera.BoxWidth >= 480 ? CameraSizes[2] : _settings.Camera.BoxWidth >= 320 ? CameraSizes[1] : CameraSizes[0];
            set
            {
                if (value == null) return;
                if (value.StartsWith("大")) { _settings.Camera.BoxWidth = 480; _settings.Camera.BoxHeight = 270; }
                else if (value.StartsWith("中")) { _settings.Camera.BoxWidth = 320; _settings.Camera.BoxHeight = 180; }
                else { _settings.Camera.BoxWidth = 240; _settings.Camera.BoxHeight = 135; }
                OnPropertyChanged();
            }
        }

        public bool CameraMirror
        {
            get => _settings.Camera.Mirror;
            set { if (_settings.Camera.Mirror == value) return; _settings.Camera.Mirror = value; OnPropertyChanged(); }
        }

        // ===== 按键限制默认值 =====
        public bool BlockWinKey
        {
            get => _settings.Hotkeys.WinKey;
            set { if (_settings.Hotkeys.WinKey == value) return; _settings.Hotkeys.WinKey = value; OnPropertyChanged(); }
        }

        public bool BlockWinCombos
        {
            get => _settings.Hotkeys.WinCombos;
            set { if (_settings.Hotkeys.WinCombos == value) return; _settings.Hotkeys.WinCombos = value; OnPropertyChanged(); }
        }

        public bool BlockCtrlEsc
        {
            get => _settings.Hotkeys.CtrlEsc;
            set { if (_settings.Hotkeys.CtrlEsc == value) return; _settings.Hotkeys.CtrlEsc = value; OnPropertyChanged(); }
        }

        public bool BlockAltTab
        {
            get => _settings.Hotkeys.AltTab;
            set { if (_settings.Hotkeys.AltTab == value) return; _settings.Hotkeys.AltTab = value; OnPropertyChanged(); }
        }

        public bool BlockAltF4
        {
            get => _settings.Hotkeys.AltF4;
            set { if (_settings.Hotkeys.AltF4 == value) return; _settings.Hotkeys.AltF4 = value; OnPropertyChanged(); }
        }

        public bool BlockTaskManager
        {
            get => _settings.Hotkeys.TaskManager;
            set
            {
                if (_settings.Hotkeys.TaskManager == value) return;
                if (value && !Dialogs.Confirm("开启任务管理器屏蔽",
                        "屏蔽 Ctrl+Shift+Esc 会削弱你关闭无响应程序的能力，建议只在受控场景开启。\n\n确定开启吗？"))
                {
                    OnPropertyChanged();
                    return;
                }
                _settings.Hotkeys.TaskManager = value;
                OnPropertyChanged();
            }
        }

        public string HotkeyFixedHint => "紧急恢复：Ctrl + Alt + Shift + F12（固定开启，不可关闭）";

        // ===== 关于 / 隐私 =====
        public string VersionText => $"CapyRecorder 卡皮录屏 v{AppInfo.Version}";
        public string DataDirectory => AppPaths.DataDirectory;
        public string ConfigurationSource => SiteConfig.SourceDescription;
        public string RuntimeNote => ServiceHub.Services.RuntimeNote;
        public string DeviceCode => SafeDevice();
        public string PlanSummary => _license.Current.Status == EntState.Active
            ? $"{_license.Current.PlanName} · {_license.Current.ExpiryText}"
            : (_license.Current.Status == EntState.Expired ? "已过期" : "未激活");

        public string PrivacyText =>
            "默认不采集视频内容、时长与码率，也不上传任何文件。\n" +
            "本地只保存技术元数据：设备码、套餐与激活状态、录制设置、录像清单（文件名/大小/时长）、工单草稿。\n" +
            "只有你主动对某条录像点「授权此视频给管理员查看」，才会在该录像目录生成授权包；是否发送由你决定。\n" +
            "撤销授权只对本机生效，已发送出去的副本无法召回。";

        public string StatusMessage
        {
            get => _statusMessage;
            private set { if (SetProperty(ref _statusMessage, value)) OnPropertyChanged(nameof(HasStatus)); }
        }

        public bool HasStatus => !string.IsNullOrEmpty(StatusMessage);

        public string ErrorMessage
        {
            get => _errorMessage;
            private set { if (SetProperty(ref _errorMessage, value)) OnPropertyChanged(nameof(HasError)); }
        }

        public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

        private void BrowseOutput()
        {
            try
            {
                var dlg = new Microsoft.Win32.OpenFolderDialog
                {
                    Title = "选择录像输出目录",
                    InitialDirectory = Directory.Exists(OutputDirectory) ? OutputDirectory : AppPaths.DefaultOutputDirectory
                };
                if (dlg.ShowDialog() == true) OutputDirectory = dlg.FolderName;
            }
            catch (Exception ex)
            {
                UiLog.Error("Settings.BrowseOutput", ex);
                ErrorMessage = "选择目录失败：" + ex.Message;
            }
        }

        private void Save()
        {
            ErrorMessage = string.Empty;
            StatusMessage = string.Empty;
            try
            {
                if (string.IsNullOrWhiteSpace(OutputDirectory))
                    OutputDirectory = AppPaths.DefaultOutputDirectory;
                Directory.CreateDirectory(OutputDirectory);
                var ok = ServiceHub.SaveSettings();
                if (!ok)
                {
                    ErrorMessage = "保存失败：" + (ServiceHub.Services.Settings.LastErrorCode ?? "未知错误");
                    return;
                }
                StatusMessage = "设置已保存到 " + AppPaths.ConfigFile;
                if (_host is MainViewModel main)
                {
                    main.Record.ReloadFromSettings();
                    main.RefreshLicense();
                }
            }
            catch (Exception ex)
            {
                UiLog.Error("Settings.Save", ex);
                ErrorMessage = "保存失败：" + ex.Message;
            }
        }

        private void OpenDataFolder()
        {
            try
            {
                Directory.CreateDirectory(AppPaths.DataDirectory);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{AppPaths.DataDirectory}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                UiLog.Error("Settings.OpenDataFolder", ex);
                ErrorMessage = "打开目录失败：" + ex.Message;
            }
        }

        private void Logout()
        {
            if (!Dialogs.Confirm("退出登录", "退出后需要重新输入密码才能进入主界面。\n录制中的任务会先停止。\n\n确定退出登录吗？", "退出"))
                return;
            if (_host is MainViewModel main) main.LogoutCommand.Execute(null);
        }

        private string SafeDevice()
        {
            try { return _license.Device?.DeviceCode ?? "—"; }
            catch { return "—"; }
        }
    }
}
