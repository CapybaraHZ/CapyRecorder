using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using CapyRecorder.App.Infrastructure;
using CapyRecorder.App.ViewModels;
using Dlg = CapyRecorder.App.Views.Dialogs.Dialogs;

namespace CapyRecorder.App.Views
{
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();
            StateChanged += (_, _) => UpdateMaximizeIcon();
            DataContextChanged += (_, _) => HookLogout();
        }

        public event EventHandler LogoutRequested;

        private MainViewModel ViewModel => DataContext as MainViewModel;

        private void HookLogout()
        {
            var vm = ViewModel;
            if (vm == null) return;
            vm.LogoutRequested -= OnVmLogoutRequested;
            vm.LogoutRequested += OnVmLogoutRequested;
        }

        private void OnVmLogoutRequested(object sender, EventArgs e)
        {
            try
            {
                var vm = ViewModel;
                if (vm?.Record?.IsRecording == true)
                {
                    Dlg.Confirm("正在录制", "当前正在录制，退出登录会先停止录制，已录部分会保留。\n\n确定退出吗？", "退出");
                }
            }
            catch (Exception ex)
            {
                UiLog.Error("Main.Logout", ex);
            }
            LogoutRequested?.Invoke(this, EventArgs.Empty);
        }

        private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            if (FindAncestor<ButtonBase>(e.OriginalSource as DependencyObject) != null) return;
            if (e.ClickCount == 2)
            {
                ToggleMaximize();
                return;
            }
            try { DragMove(); } catch { /* 忽略 */ }
        }

        private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void OnMaximizeRestore(object sender, RoutedEventArgs e) => ToggleMaximize();

        private void OnClose(object sender, RoutedEventArgs e) => Close();

        private void ToggleMaximize()
            => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

        private void UpdateMaximizeIcon()
        {
            if (MaximizeIcon == null) return;
            var maximized = WindowState == WindowState.Maximized;
            MaximizeIcon.Data = (Geometry)FindResource(maximized ? "IconMinimize" : "IconMaximize");
            MaximizeIcon.ToolTip = maximized ? "还原" : "最大化";
        }

        private static T FindAncestor<T>(DependencyObject node) where T : DependencyObject
        {
            while (node != null)
            {
                if (node is T t) return t;
                node = node is Visual or System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(node)
                    : LogicalTreeHelper.GetParent(node);
            }
            return null;
        }
    }
}
