using System;
using System.Collections.ObjectModel;
using System.Text;
using System.Windows.Input;
using CapyRecorder.App.Infrastructure;
using CapyRecorder.App.Services;

namespace CapyRecorder.App.ViewModels
{
    public sealed class SupportViewModel : ObservableObject
    {
        private readonly ISupportGateway _support;
        private readonly ILicenseGateway _license;
        private readonly INavigationHost _host;

        private string _inputText = string.Empty;
        private string _errorMessage = string.Empty;
        private string _okMessage = string.Empty;

        public SupportViewModel() : this(null) { }

        public SupportViewModel(INavigationHost host)
        {
            _host = host;
            _support = ServiceHub.Services.Support;
            _license = ServiceHub.Services.License;

            Messages = new ObservableCollection<ChatMessage>();
            SendCommand = new RelayCommand(Send);
            SubmitTicketCommand = new RelayCommand(SubmitTicket);
            CopyContactCommand = new RelayCommand(CopyContact);
            ClearDraftCommand = new RelayCommand(() => InputText = string.Empty);
            GoActivationCommand = new RelayCommand(() => _host?.Navigate("activate"));
            GoPurchaseCommand = new RelayCommand(() => _host?.Navigate("purchase"));

            Refresh();
        }

        public ICommand SendCommand { get; }
        public ICommand SubmitTicketCommand { get; }
        public ICommand CopyContactCommand { get; }
        public ICommand ClearDraftCommand { get; }
        public ICommand GoActivationCommand { get; }
        public ICommand GoPurchaseCommand { get; }

        public ObservableCollection<ChatMessage> Messages { get; }

        public string Wechat => string.IsNullOrWhiteSpace(SiteConfig.Current.Contact?.Wechat)
            ? "请向管理员索取客服微信"
            : SiteConfig.Current.Contact.Wechat;

        public string Email => string.IsNullOrWhiteSpace(SiteConfig.Current.Contact?.Email)
            ? "请向管理员索取客服邮箱"
            : SiteConfig.Current.Contact.Email;

        public string Hours => SiteConfig.Current.Contact?.Hours ?? "工作日 10:00–20:00（人工回复，非即时）";

        public string InputText
        {
            get => _inputText;
            set
            {
                if (SetProperty(ref _inputText, value))
                    OnPropertyChanged(nameof(CanSend));
            }
        }

        public bool CanSend => !string.IsNullOrWhiteSpace(InputText);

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

        public bool HasMessages => Messages.Count > 0;

        public string UploadNotice => "本软件不会自动上传工单，需要你复制后发给客服（微信/邮箱）。";

        public string DisplayName => _host is MainViewModel m ? m.DisplayName : "—";
        public string PlanText => _host is MainViewModel m ? (m.Entitlement.Status == EntState.Active ? m.Entitlement.PlanName : "未激活") : "—";
        public string VersionText => "v" + AppInfo.Version;

        public void Refresh()
        {
            ErrorMessage = string.Empty;
            try
            {
                Messages.Clear();
                foreach (var m in _support.LoadMessages()) Messages.Add(m);
                if (!string.IsNullOrEmpty(_support.LastErrorCode))
                    ErrorMessage = $"本地工单读取异常（{_support.LastErrorCode}）";
                OnPropertyChanged(nameof(HasMessages));
                AppendSystemHintIfEmpty();
            }
            catch (Exception ex)
            {
                UiLog.Error("Support.Refresh", ex);
                ErrorMessage = "读取本地工单失败：" + ex.Message;
            }
        }

        private void AppendSystemHintIfEmpty()
        {
            if (Messages.Count > 0) return;
            Messages.Add(new ChatMessage
            {
                Role = "admin",
                Text = "这里是人工客服留言板。写好问题后点「提交工单」复制结构化文本，再发到下面的微信/邮箱；" +
                       "回复不会自动推送，请留意客服消息。",
                CreatedAtLocal = DateTime.Now
            });
        }

        private void Send()
        {
            if (string.IsNullOrWhiteSpace(InputText)) return;
            var text = InputText.Trim();
            if (text.Length > 500)
            {
                ErrorMessage = "单条消息不要超过 500 字，已截断";
                text = text[..500];
            }

            var message = new ChatMessage { Role = "user", Text = text, CreatedAtLocal = DateTime.Now };
            try
            {
                Messages.Add(message);
                _support.AppendUserMessage(message);
                OnPropertyChanged(nameof(HasMessages));
                InputText = string.Empty;
                ErrorMessage = string.Empty;
                OkMessage = "已记录到本机留言（未上传）。请点「提交工单」复制后发给客服。";
                if (!string.IsNullOrEmpty(_support.LastErrorCode))
                    ErrorMessage = $"本地保存失败（{_support.LastErrorCode}），请直接复制工单文本发客服。";
            }
            catch (Exception ex)
            {
                UiLog.Error("Support.Send", ex);
                ErrorMessage = "保存留言失败：" + ex.Message;
            }
        }

        private void SubmitTicket()
        {
            ErrorMessage = string.Empty;
            OkMessage = string.Empty;

            var description = string.IsNullOrWhiteSpace(InputText)
                ? (Messages.Count > 0 ? Messages[^1].Text : "（请在此填写问题描述）")
                : InputText.Trim();
            if (string.IsNullOrWhiteSpace(description))
            {
                ErrorMessage = "请先填写问题描述";
                return;
            }

            var sb = new StringBuilder();
            sb.AppendLine("[CapyRecorder 工单]");
            sb.AppendLine("显示名称：" + DisplayName);
            sb.AppendLine("设备码后四位：" + Tail4());
            sb.AppendLine("套餐：" + PlanText);
            sb.AppendLine("客户端版本：" + VersionText);
            sb.AppendLine("类型：other");
            sb.AppendLine("问题描述：");
            sb.AppendLine(description);
            sb.Append("提交时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));

            try
            {
                System.Windows.Clipboard.SetText(sb.ToString());
                OkMessage = "已复制，请发送给客服（微信/邮箱）。本软件不会自动上传。";
                var message = new ChatMessage { Role = "user", Text = description, CreatedAtLocal = DateTime.Now };
                Messages.Add(message);
                _support.AppendUserMessage(message);
                OnPropertyChanged(nameof(HasMessages));
                InputText = string.Empty;
            }
            catch (Exception ex)
            {
                UiLog.Error("Support.SubmitTicket", ex);
                ErrorMessage = "复制失败：" + ex.Message;
            }
        }

        private string Tail4()
        {
            try
            {
                var code = _license.Device?.DeviceCode;
                if (string.IsNullOrEmpty(code)) return "----";
                var hex = code.Replace("-", string.Empty);
                return hex.Length >= 4 ? hex[^4..] : hex;
            }
            catch
            {
                return "----";
            }
        }

        private void CopyContact()
        {
            try
            {
                System.Windows.Clipboard.SetText($"客服微信：{Wechat}\n客服邮箱：{Email}\n服务时间：{Hours}");
                OkMessage = "联系方式已复制";
                ErrorMessage = string.Empty;
            }
            catch (Exception ex)
            {
                UiLog.Error("Support.CopyContact", ex);
                ErrorMessage = "复制失败：" + ex.Message;
            }
        }
    }
}
