using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CapyRecorder.App.ViewModels;

namespace CapyRecorder.App.Views
{
    public partial class LoginWindow : Window
    {
        public LoginWindow()
        {
            InitializeComponent();
            Loaded += (_, _) => PasswordBoxControl.Focus();
        }

        private LoginViewModel ViewModel => DataContext as LoginViewModel;

        private void OnPasswordChanged(object sender, RoutedEventArgs e)
        {
            if (ViewModel != null) ViewModel.Password = PasswordBoxControl.Password;
            UpdatePlaceholder();
        }

        private void UpdatePlaceholder()
            => PasswordPlaceholder.Visibility = string.IsNullOrEmpty(PasswordBoxControl.Password)
                ? Visibility.Visible
                : Visibility.Collapsed;

        private void OnPasswordKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                var vm = ViewModel;
                if (vm != null && vm.LoginCommand.CanExecute(null))
                {
                    vm.LoginCommand.Execute(null);
                    if (!string.IsNullOrEmpty(vm.ErrorMessage))
                    {
                        PasswordBoxControl.SelectAll();
                        PasswordBoxControl.Focus();
                    }
                }
            }
        }

        private void OnClose(object sender, RoutedEventArgs e)
        {
            try { DialogResult = false; }
            catch { Close(); }
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { /* 忽略拖动异常 */ }
            }
        }
    }
}
