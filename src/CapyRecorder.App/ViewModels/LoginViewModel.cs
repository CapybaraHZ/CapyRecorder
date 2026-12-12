using System;
using System.Windows.Input;
using CapyRecorder.App.Infrastructure;
using CapyRecorder.App.Services;

namespace CapyRecorder.App.ViewModels
{
    public sealed class LoginViewModel : ObservableObject
    {
        private string _password = string.Empty;
        private string _errorMessage = string.Empty;
        private bool _isBusy;

        public LoginViewModel()
        {
            LoginCommand = new RelayCommand(TryLogin, () => !IsBusy);
            SiteSourceText = "配置来源：" + SiteConfig.SourceDescription;
        }

        public event EventHandler LoginSucceeded;

        public string Password
        {
            get => _password;
            set => SetProperty(ref _password, value);
        }

        public string ErrorMessage
        {
            get => _errorMessage;
            private set
            {
                if (SetProperty(ref _errorMessage, value))
                    OnPropertyChanged(nameof(HasError));
            }
        }

        public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

        public bool IsBusy
        {
            get => _isBusy;
            private set => SetProperty(ref _isBusy, value);
        }

        public string SiteSourceText { get; }

        public string ProductName => AppInfo.ProductName;
        public string ProductNameZh => AppInfo.ProductNameZh;
        public string VersionText => "v" + AppInfo.Version;

        public ICommand LoginCommand { get; }

        private void TryLogin()
        {
            ErrorMessage = string.Empty;
            IsBusy = true;
            try
            {
                if (PasswordGate.Verify(Password, out var error))
                {
                    LoginSucceeded?.Invoke(this, EventArgs.Empty);
                    return;
                }
                ErrorMessage = error ?? "密码错误";
            }
            catch (Exception ex)
            {
                UiLog.Error("Login.TryLogin", ex);
                ErrorMessage = "登录异常，请查看日志";
            }
            finally
            {
                IsBusy = false;
            }
        }
    }
}
