using System.Windows;
using System.Windows.Media;

namespace CapyRecorder.App.Views.Dialogs
{
    public partial class AppDialog : Window
    {
        public enum Kind { Info, Confirm, Danger }

        public AppDialog(Kind kind, string title, string message, string okText, string cancelText)
        {
            InitializeComponent();
            Title = string.IsNullOrWhiteSpace(title) ? "CapyRecorder" : title;
            TitleText.Text = Title;
            MessageText.Text = message ?? string.Empty;
            OkButton.Content = string.IsNullOrWhiteSpace(okText) ? "确定" : okText;

            if (string.IsNullOrWhiteSpace(cancelText))
                CancelButton.Visibility = Visibility.Collapsed;
            else
                CancelButton.Content = cancelText;

            if (kind == Kind.Danger)
            {
                IconBadge.Background = (Brush)FindResource("DangerSoftBrush");
                IconPath.Stroke = (Brush)FindResource("DangerBrush");
                IconPath.Data = Geometry.Parse("M12 3.6 L21 19.6 H3 Z M12 9 V13.4 M12 16 V17");
            }
        }

        private void OnOk(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
            Close();
        }

        private void OnCancel(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        protected override void OnSourceInitialized(System.EventArgs e)
        {
            base.OnSourceInitialized(e);
            // 无边框对话框也支持拖动
            MouseLeftButtonDown += OnMouseDown;
        }

        private void OnMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.LeftButton == System.Windows.Input.MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { /* 拖动失败忽略 */ }
            }
        }
    }

    public static class Dialogs
    {
        public static void Info(string title, string message, string okText = "知道了")
            => Show(AppDialog.Kind.Info, title, message, okText, null);

        public static bool Confirm(string title, string message, string okText = "确定", string cancelText = "取消")
            => Show(AppDialog.Kind.Confirm, title, message, okText, cancelText);

        public static bool Danger(string title, string message, string okText = "删除", string cancelText = "取消")
            => Show(AppDialog.Kind.Danger, title, message, okText, cancelText);

        private static bool Show(AppDialog.Kind kind, string title, string message, string okText, string cancelText)
        {
            var owner = System.Windows.Application.Current?.MainWindow;
            var dlg = new AppDialog(kind, title, message, okText, cancelText);
            if (owner != null && owner.IsLoaded && !ReferenceEquals(owner, dlg) && owner.IsVisible)
            {
                dlg.Owner = owner;
                dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
            return dlg.ShowDialog() == true;
        }
    }
}
