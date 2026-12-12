using System;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Input;
using CapyRecorder.App.Infrastructure;
using CapyRecorder.App.Services;

namespace CapyRecorder.App.ViewModels
{
    public sealed class PurchaseViewModel : ObservableObject
    {
        private readonly INavigationHost _host;
        private readonly ILicenseGateway _license;

        private string _planKey = "lifetime";
        private string _payAmountText = "25.00";
        private string _payTransactionNo = string.Empty;
        private string _contact = string.Empty;
        private string _errorMessage = string.Empty;
        private string _okMessage = string.Empty;
        private bool _qrZoom;
        private EntitlementInfo _entitlement = EntitlementInfo.Unlicensed();

        public PurchaseViewModel(INavigationHost host)
        {
            _host = host;
            _license = ServiceHub.Services.License;
            OrderId = "CR-" + DateTime.Now.ToString("yyyyMMdd") + "-" + RandomHex4();

            CopyOrderCommand = new RelayCommand(CopyOrderInfo);
            OpenPurchasePageCommand = new RelayCommand(OpenPurchasePage);
            CopyDeviceCodeCommand = new RelayCommand(CopyDeviceCode);
            ZoomQrCommand = new RelayCommand(() => QrZoom = true);
            CloseZoomCommand = new RelayCommand(() => QrZoom = false);
            GoSupportCommand = new RelayCommand(() => _host.Navigate("support"));
            GoActivationCommand = new RelayCommand(() => _host.Navigate("activate"));

            OnEntitlementChanged();
        }

        public ICommand CopyOrderCommand { get; }
        public ICommand OpenPurchasePageCommand { get; }
        public ICommand CopyDeviceCodeCommand { get; }
        public ICommand ZoomQrCommand { get; }
        public ICommand CloseZoomCommand { get; }
        public ICommand GoSupportCommand { get; }
        public ICommand GoActivationCommand { get; }

        public string OrderId { get; }

        public string PlanKey
        {
            get => _planKey;
            set
            {
                if (_planKey == value) return;
                _planKey = value;
                PayAmountText = value == "monthly" ? "10.00" : "25.00";
                Raise(nameof(PlanKey), nameof(PlanName), nameof(AmountHint));
            }
        }

        public string PlanName => PlanKey == "monthly" ? "10 元一个月（30 天）" : "25 元永久";
        public string AmountHint => PlanKey == "monthly" ? "应付 ¥10.00" : "应付 ¥25.00";

        public string PayAmountText
        {
            get => _payAmountText;
            set => SetProperty(ref _payAmountText, value);
        }

        public string PayTransactionNo
        {
            get => _payTransactionNo;
            set => SetProperty(ref _payTransactionNo, value);
        }

        public string Contact
        {
            get => _contact;
            set => SetProperty(ref _contact, value);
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

        public bool QrZoom
        {
            get => _qrZoom;
            set => SetProperty(ref _qrZoom, value);
        }

        public string DeviceCode => SafeDeviceCode();
        public string DisplayName => _host is MainViewModel m ? m.DisplayName : "—";

        public string CurrentPlanText => _entitlement.Status == EntState.Active
            ? $"当前：{_entitlement.PlanName} · {_entitlement.ExpiryText}"
            : (_entitlement.Status == EntState.Expired ? "当前：已过期（续费后恢复录制）" : "当前：未激活");

        public string RenewalRuleText => "续费说明：未过期时从原到期日顺延；已过期或首次激活从激活日起算（永久套餐直接置为永久）。";

        public string PurchaseChannelText => "唯一收款码：微信赞赏码（全软件仅此一张）。付款后请填写单号并复制订购信息发给客服。";

        public string OrderPreview => BuildOrderText();

        public void OnEntitlementChanged()
        {
            try { _entitlement = _license.Current; }
            catch (Exception ex)
            {
                UiLog.Error("Purchase.Current", ex);
                _entitlement = EntitlementInfo.Unlicensed();
            }
            Raise(nameof(CurrentPlanText), nameof(DisplayName), nameof(DeviceCode));
        }

        private void CopyOrderInfo()
        {
            ErrorMessage = string.Empty;
            OkMessage = string.Empty;

            if (!TryParseAmount(out var amount, out var error))
            {
                ErrorMessage = error;
                return;
            }
            if (string.IsNullOrWhiteSpace(PayTransactionNo))
            {
                ErrorMessage = "请填写微信支付单号（微信 → 我 → 服务 → 钱包 → 账单 里可查看）";
                return;
            }

            try
            {
                var text = BuildOrderText(amount);
                System.Windows.Clipboard.SetText(text);
                OkMessage = "订购信息已复制，请通过微信/邮箱发给客服。管理员核对到账后回传激活码。";
            }
            catch (Exception ex)
            {
                UiLog.Error("Purchase.CopyOrder", ex);
                ErrorMessage = "复制失败：" + ex.Message;
            }
        }

        private void CopyDeviceCode()
        {
            try
            {
                System.Windows.Clipboard.SetText(DeviceCode);
                OkMessage = "完整设备码已复制（签发激活码需要它）";
                ErrorMessage = string.Empty;
            }
            catch (Exception ex)
            {
                UiLog.Error("Purchase.CopyDevice", ex);
                ErrorMessage = "复制失败：" + ex.Message;
            }
        }

        private void OpenPurchasePage()
        {
            try
            {
                var url = AppInfo.PurchaseUrl(DeviceCode);
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                OkMessage = "已在默认浏览器打开购买页（带设备码参数）";
                ErrorMessage = string.Empty;
            }
            catch (Exception ex)
            {
                UiLog.Error("Purchase.OpenPage", ex);
                ErrorMessage = "无法打开浏览器：" + ex.Message;
            }
        }

        private bool TryParseAmount(out decimal amount, out string error)
        {
            amount = 0;
            error = null;
            var raw = (PayAmountText ?? string.Empty).Trim().TrimStart('¥', '￥').Trim();
            if (raw.Length == 0)
            {
                error = "请填写实付金额";
                return false;
            }
            if (!decimal.TryParse(raw, NumberStyles.Number, CultureInfo.CurrentCulture, out amount) &&
                !decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out amount))
            {
                error = "实付金额格式不正确，请填数字（例如 25 或 25.00）";
                return false;
            }
            if (amount <= 0)
            {
                error = "实付金额必须大于 0";
                return false;
            }
            return true;
        }

        private string BuildOrderText(decimal? amount = null)
        {
            var amt = amount ?? (decimal.TryParse((PayAmountText ?? string.Empty).Trim().TrimStart('¥', '￥'),
                NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0);
            var sb = new StringBuilder();
            sb.AppendLine("[CapyRecorder 订购信息]");
            sb.AppendLine("显示名称：" + DisplayName);
            sb.AppendLine("完整设备码：" + DeviceCode);
            sb.AppendLine("套餐：" + PlanName);
            sb.AppendLine("实付金额：¥" + amt.ToString("0.00", CultureInfo.InvariantCulture));
            sb.AppendLine("微信支付单号：" + (string.IsNullOrWhiteSpace(PayTransactionNo) ? "（未填写）" : PayTransactionNo.Trim()));
            sb.AppendLine("联系方式：" + (string.IsNullOrWhiteSpace(Contact) ? "（未填写）" : Contact.Trim()));
            sb.AppendLine("订单号：" + OrderId);
            sb.Append("下单时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
            return sb.ToString();
        }

        private string SafeDeviceCode()
        {
            try { return _license.Device?.DeviceCode ?? string.Empty; }
            catch { return string.Empty; }
        }

        private static string RandomHex4()
        {
            var bytes = RandomNumberGenerator.GetBytes(2);
            return Convert.ToHexString(bytes);
        }
    }
}
