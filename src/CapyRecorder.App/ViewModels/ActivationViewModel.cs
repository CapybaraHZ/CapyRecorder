using System;
using System.Text;
using System.Windows.Input;
using CapyRecorder.App.Infrastructure;
using CapyRecorder.App.Services;

namespace CapyRecorder.App.ViewModels
{
    public sealed class ActivationViewModel : ObservableObject
    {
        private readonly INavigationHost _host;
        private readonly ILicenseGateway _license;

        private EntitlementInfo _entitlement = EntitlementInfo.Unlicensed();
        private DeviceIdentity _device = new(string.Empty, true, null);
        private LicenseDetails _details = new(null, null, 0);
        private string _codeInput = string.Empty;
        private string _errorMessage = string.Empty;
        private string _okMessage = string.Empty;
        private bool _isBusy;

        public ActivationViewModel(INavigationHost host)
        {
            _host = host;
            _license = ServiceHub.Services.License;

            ActivateCommand = new AsyncRelayCommand(ActivateAsync, () => !IsBusy, ex => SetError("激活", ex));
            CopyDeviceCodeCommand = new RelayCommand(CopyDeviceCode);
            RefreshCommand = new RelayCommand(Refresh);
            GoPurchaseCommand = new RelayCommand(() => _host.Navigate("purchase"));
            GoSupportCommand = new RelayCommand(() => _host.Navigate("support"));

            Refresh();
        }

        public ICommand ActivateCommand { get; }
        public ICommand CopyDeviceCodeCommand { get; }
        public ICommand RefreshCommand { get; }
        public ICommand GoPurchaseCommand { get; }
        public ICommand GoSupportCommand { get; }

        public string DeviceCode => string.IsNullOrEmpty(_device.DeviceCode) ? "————-————-————-————" : _device.DeviceCode;
        public string DeviceNote => string.IsNullOrEmpty(_device.Note) ? "设备码由本机硬件指纹生成；换主板/换机后需重新签发。" : _device.Note;
        public bool ShowDeviceNote => !string.IsNullOrEmpty(_device.Note);
        public bool HardwareRestricted => _device.HardwareRestricted;
        public string HardwareNote => HardwareRestricted ? "硬件信息受限（可能读不到主板序列号），仍可激活；更换硬件后可能需要重新激活。" : string.Empty;

        public string CodeInput
        {
            get => _codeInput;
            set
            {
                var formatted = FormatCode(value);
                if (SetProperty(ref _codeInput, formatted))
                {
                    ErrorMessage = string.Empty;
                    OkMessage = string.Empty;
                }
            }
        }

        public bool IsBusy
        {
            get => _isBusy;
            private set => SetProperty(ref _isBusy, value);
        }

        public string ErrorMessage
        {
            get => _errorMessage;
            private set { if (SetProperty(ref _errorMessage, value)) OnPropertyChanged(nameof(HasError)); }
        }

        public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

        public string OkMessage
        {
            get => _okMessage;
            private set { if (SetProperty(ref _okMessage, value)) OnPropertyChanged(nameof(HasOk)); }
        }

        public bool HasOk => !string.IsNullOrEmpty(OkMessage);

        // ===== 状态卡 =====
        public bool IsActive => _entitlement.Status == EntState.Active;
        public bool IsExpired => _entitlement.Status == EntState.Expired;
        public bool IsUnlicensed => !IsActive && !IsExpired;

        public string StatusTitle => _entitlement.Status switch
        {
            EntState.Active => "已激活",
            EntState.Expired => "已过期",
            _ => "未激活"
        };

        public string StatusDetail => _entitlement.Status switch
        {
            EntState.Active when _entitlement.IsPerpetual => "永久授权 · 无到期日",
            EntState.Active => $"{_entitlement.PlanName} · {_entitlement.ExpiryText}",
            EntState.Expired => $"授权已于 {_entitlement.Expiry:yyyy-MM-dd} 到期，续费后恢复录制",
            _ => "输入激活码后即可开始录制"
        };

        public string PlanText => _entitlement.Status == EntState.Active || _entitlement.Status == EntState.Expired
            ? _entitlement.PlanName
            : "—";

        public string ExpiryText => _entitlement.Status == EntState.Active
            ? _entitlement.ExpiryText
            : (_entitlement.Expiry.HasValue ? _entitlement.Expiry.Value.ToString("yyyy-MM-dd") : "—");

        public string ActivatedAtText => _details?.ActivatedAtLocal is DateTime t ? t.ToString("yyyy-MM-dd HH:mm") : "—";
        public string SeqText => _details != null && _details.Seq > 0 ? _details.Seq.ToString() : "—";
        public string StoredCodeText => string.IsNullOrWhiteSpace(_details?.ActivationCode) ? "—" : _details.ActivationCode;

        public string DaysLeftText
        {
            get
            {
                var days = _entitlement.DaysLeft;
                if (_entitlement.IsPerpetual) return "永久";
                return days.HasValue ? $"还剩 {days} 天" : "—";
            }
        }

        public string QrHint => "二维码尚未提供：请把上面的设备码复制后发给客服，管理员核对到账后回传激活码。";

        public void Refresh()
        {
            try
            {
                _device = _license.Device ?? new DeviceIdentity(string.Empty, true, "设备码不可用");
            }
            catch (Exception ex)
            {
                UiLog.Error("Activation.Device", ex);
                _device = new DeviceIdentity(string.Empty, true, "设备码读取失败");
            }

            try
            {
                _entitlement = _license.Reload();
            }
            catch (Exception ex)
            {
                UiLog.Error("Activation.Reload", ex);
                _entitlement = EntitlementInfo.Unlicensed();
            }

            try
            {
                _details = _license.Details ?? new LicenseDetails(null, null, 0);
            }
            catch
            {
                _details = new LicenseDetails(null, null, 0);
            }

            Raise(nameof(DeviceCode), nameof(DeviceNote), nameof(ShowDeviceNote), nameof(HardwareRestricted),
                nameof(HardwareNote), nameof(IsActive), nameof(IsExpired), nameof(IsUnlicensed), nameof(StatusTitle),
                nameof(StatusDetail), nameof(PlanText), nameof(ExpiryText), nameof(ActivatedAtText), nameof(SeqText),
                nameof(StoredCodeText), nameof(DaysLeftText));
        }

        public void OnEntitlementChanged(EntitlementInfo ent)
        {
            _entitlement = ent;
            Raise(nameof(IsActive), nameof(IsExpired), nameof(IsUnlicensed), nameof(StatusTitle), nameof(StatusDetail),
                nameof(PlanText), nameof(ExpiryText), nameof(DaysLeftText));
        }

        private async System.Threading.Tasks.Task ActivateAsync()
        {
            ErrorMessage = string.Empty;
            OkMessage = string.Empty;

            var normalized = Normalize(CodeInput);
            if (normalized.Length == 0)
            {
                ErrorMessage = "请先粘贴或输入激活码";
                return;
            }

            IsBusy = true;
            try
            {
                await System.Threading.Tasks.Task.Yield();
                var outcome = _license.Activate(normalized);
                if (outcome.Success)
                {
                    OkMessage = outcome.Message;
                    Refresh();
                    _host.RefreshLicense();
                }
                else
                {
                    ErrorMessage = DescribeError(outcome.ErrorCode, outcome.Message);
                }
            }
            catch (NotReadyException ex)
            {
                ErrorMessage = ex.Message + (string.IsNullOrEmpty(ex.Detail) ? string.Empty : "：" + ex.Detail);
            }
            catch (Exception ex)
            {
                SetError("激活", ex);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void CopyDeviceCode()
        {
            try
            {
                System.Windows.Clipboard.SetText(DeviceCode);
                OkMessage = "设备码已复制，可发给客服";
            }
            catch (Exception ex)
            {
                SetError("复制设备码", ex);
            }
        }

        /// <summary>自动 5 位分组；归一化规则与 contracts/activation.md §3.1 一致（O→0、I/L→1、去分隔符）。</summary>
        private static string Normalize(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            var sb = new StringBuilder(raw.Length);
            foreach (var c0 in raw)
            {
                var c = char.ToUpperInvariant(c0);
                if (c == 'O') c = '0';
                if (c == 'I' || c == 'L') c = '1';
                if ((c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z' && c is not ('U' or 'I' or 'L' or 'O'))) sb.Append(c);
            }
            return sb.ToString();
        }

        private static string FormatCode(string raw)
        {
            var body = Normalize(raw);
            if (body.Length > 25) body = body[..25];
            var sb = new StringBuilder(29);
            for (int i = 0; i < body.Length; i++)
            {
                if (i > 0 && i % 5 == 0) sb.Append('-');
                sb.Append(body[i]);
            }
            return sb.ToString();
        }

        private static string DescribeError(string code, string fallback)
        {
            return code switch
            {
                "CAPY-LIC-001" => "CAPY-LIC-001 · 激活码格式不正确（应为 25 个字符，5 位一组）",
                "CAPY-LIC-002" => "CAPY-LIC-002 · 激活码有误，请核对后重新输入",
                "CAPY-LIC-003" => "CAPY-LIC-003 · 激活码无效",
                "CAPY-LIC-004" => "CAPY-LIC-004 · 此激活码不属于本机，请用本机设备码签发的激活码",
                "CAPY-LIC-005" => "CAPY-LIC-005 · 授权已到期，请续费",
                "CAPY-LIC-006" => "CAPY-LIC-006 · 已有更新的激活码，请使用最新的码",
                _ => string.IsNullOrEmpty(fallback) ? "激活失败" : fallback
            };
        }

        private void SetError(string context, Exception ex)
        {
            UiLog.Error("Activation." + context, ex);
            ErrorMessage = context + "失败：" + ex.Message;
        }
    }
}
