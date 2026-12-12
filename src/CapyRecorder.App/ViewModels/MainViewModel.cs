using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows.Input;
using CapyRecorder.App.Infrastructure;
using CapyRecorder.App.Services;

namespace CapyRecorder.App.ViewModels
{
    public interface INavigationHost
    {
        void Navigate(string key);
        void RefreshLicense();
    }

    public sealed class NavItem
    {
        public NavItem(string key, string label, string icon)
        {
            Key = key;
            Label = label;
            Icon = icon;
        }

        public string Key { get; }
        public string Label { get; }
        public string Icon { get; }
    }

    public sealed class MainViewModel : ObservableObject, INavigationHost
    {
        private readonly IAppServices _services;
        // 初始必须为空：构造函数 Navigate("record") 依赖 SetProperty 返回 true 才会调用 ApplyPage，
        // 若初值就是 "record"，CurrentPage 永远为 null，主内容区会空白。
        private string _currentKey = string.Empty;
        private object _currentPage;
        private string _pageTitle = "录制";
        private EntitlementInfo _entitlement = EntitlementInfo.Unlicensed();

        public MainViewModel()
        {
            _services = ServiceHub.Services;

            Record = new RecordViewModel(this);
            Library = new LibraryViewModel(this);
            Activation = new ActivationViewModel(this);
            Purchase = new PurchaseViewModel(this);
            Support = new SupportViewModel(this);
            Settings = new SettingsViewModel(this);

            Record.RecordingCompleted += (_, _) => Library.Refresh();

            NavItems = new ObservableCollection<NavItem>
            {
                new("record", "录制", "record"),
                new("library", "媒体库", "library"),
                new("support", "客服", "support"),
                new("activate", "激活", "activate"),
                new("settings", "设置", "settings")
            };

            OpenSupportCommand = new RelayCommand(() => Navigate("support"));
            GoPurchaseCommand = new RelayCommand(() => Navigate("purchase"));
            LogoutCommand = new RelayCommand(() => LogoutRequested?.Invoke(this, EventArgs.Empty));

            var last = ServiceHub.Settings?.LastOpenTab;
            Navigate(IsNavKey(last) ? last : "record", persist: false);
            RefreshLicense();
        }

        public event EventHandler LogoutRequested;

        public RecordViewModel Record { get; }
        public LibraryViewModel Library { get; }
        public ActivationViewModel Activation { get; }
        public PurchaseViewModel Purchase { get; }
        public SupportViewModel Support { get; }
        public SettingsViewModel Settings { get; }

        public ObservableCollection<NavItem> NavItems { get; }

        public ICommand OpenSupportCommand { get; }
        public ICommand GoPurchaseCommand { get; }
        public ICommand LogoutCommand { get; }

        public string CurrentKey
        {
            get => _currentKey;
            set
            {
                if (value == null) return;
                if (SetProperty(ref _currentKey, value)) ApplyPage();
            }
        }

        public object CurrentPage
        {
            get => _currentPage;
            private set => SetProperty(ref _currentPage, value);
        }

        public string PageTitle
        {
            get => _pageTitle;
            private set => SetProperty(ref _pageTitle, value);
        }

        public string DisplayName { get; private set; } = "————";
        public string DeviceCode { get; private set; } = string.Empty;
        public string PlanBadgeText => _entitlement.BadgeText;
        public bool IsBadgeGold => _entitlement.Status == EntState.Active;
        public bool IsBadgeExpired => _entitlement.Status == EntState.Expired;
        public bool IsBadgeUnlicensed => _entitlement.Status == EntState.Unlicensed || _entitlement.Status == EntState.Invalid;
        public string PlanDetailText => _entitlement.Status == EntState.Active
            ? _entitlement.ExpiryText
            : (_entitlement.Status == EntState.Expired ? "授权已到期，续费后可继续录制" : "未激活：无法开始录制");
        public string RenewalHint
        {
            get
            {
                var days = _entitlement.DaysLeft;
                return days is > 0 and <= 7 ? $"授权将在 {days} 天后到期，可提前续费。" : string.Empty;
            }
        }

        public string SupportButtonHint => "打开人工客服（微信/邮箱）";

        public void Navigate(string key) => Navigate(key, persist: true);

        private void Navigate(string key, bool persist)
        {
            key = NormalizeKey(key);
            CurrentKey = key;
            if (persist) ServiceHub.Settings.LastOpenTab = key;
        }

        private void ApplyPage()
        {
            switch (_currentKey)
            {
                case "library":
                    CurrentPage = Library;
                    PageTitle = "媒体库";
                    Library.Refresh();
                    break;
                case "support":
                    CurrentPage = Support;
                    PageTitle = "人工客服";
                    break;
                case "activate":
                    CurrentPage = Activation;
                    PageTitle = "激活";
                    Activation.Refresh();
                    break;
                case "purchase":
                    CurrentPage = Purchase;
                    PageTitle = "购买 / 续费";
                    break;
                case "settings":
                    CurrentPage = Settings;
                    PageTitle = "设置";
                    break;
                default:
                    CurrentPage = Record;
                    PageTitle = "录制";
                    break;
            }
        }

        public void RefreshLicense()
        {
            try
            {
                _entitlement = _services.License.Current;
            }
            catch (Exception ex)
            {
                UiLog.Error("Main.RefreshLicense", ex);
                _entitlement = EntitlementInfo.Unlicensed("CAPY-LIC-000");
            }

            DeviceIdentity device;
            try { device = _services.License.Device; }
            catch (Exception ex) { UiLog.Error("Main.Device", ex); device = new DeviceIdentity(string.Empty, true, "设备码不可用"); }

            DeviceCode = device.DeviceCode;
            var firstUse = ServiceHub.Settings?.FirstUseLocal ?? DateTime.Now;
            DisplayName = device.DisplayName(firstUse);

            Raise(nameof(DisplayName), nameof(DeviceCode), nameof(PlanBadgeText), nameof(PlanDetailText),
                nameof(IsBadgeGold), nameof(IsBadgeExpired), nameof(IsBadgeUnlicensed), nameof(RenewalHint));

            Record?.OnEntitlementChanged(_entitlement);
            Activation?.OnEntitlementChanged(_entitlement);
            Purchase?.OnEntitlementChanged();
        }

        public EntitlementInfo Entitlement => _entitlement;

        private static string NormalizeKey(string key) => key switch
        {
            "library" => "library",
            "support" => "support",
            "activate" => "activate",
            "purchase" => "purchase",
            "settings" => "settings",
            _ => "record"
        };

        private static bool IsNavKey(string key) => key is "record" or "library" or "support" or "activate" or "settings";

        public IReadOnlyList<NavItem> Nav => NavItems;
    }
}
