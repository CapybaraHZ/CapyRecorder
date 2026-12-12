using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CapyRecorder.App.Infrastructure;
using CapyRecorder.App.Services;
using CapyRecorder.App.ViewModels;
using CapyRecorder.App.Views;
using CapyRecorder.App.Views.Dialogs;

namespace CapyRecorder.App
{
    public partial class App : Application
    {
        private Mutex _singleInstanceMutex;
        private bool _ownsMutex;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            AppPaths.EnsureDirectories();

            if (!TryAcquireSingleInstance())
            {
                MessageBox.Show("CapyRecorder 已在运行。", "CapyRecorder", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }

            HookGlobalExceptionHandlers();

            try
            {
                ServiceHub.LoadSettings();
                var settings = ServiceHub.Settings ??= new AppSettings().Normalize();
                if (settings.FirstUseLocal == default)
                {
                    settings.FirstUseLocal = DateTime.Now;
                    ServiceHub.SaveSettings();
                }
                _ = SiteConfig.Current;   // 先加载配置，日志里才能写出真实来源
                UiLog.Info($"启动 v{AppInfo.Version} · 配置来源：{SiteConfig.SourceDescription}");
            }
            catch (Exception ex)
            {
                UiLog.Error("Startup.LoadSettings", ex);
            }

            if (!ShowLogin()) { Shutdown(); return; }
            OpenMain();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                if (_ownsMutex)
                {
                    _singleInstanceMutex?.ReleaseMutex();
                }
                _singleInstanceMutex?.Dispose();
            }
            catch
            {
                // 退出阶段忽略
            }
            base.OnExit(e);
        }

        private bool TryAcquireSingleInstance()
        {
            try
            {
                _singleInstanceMutex = new Mutex(true, @"Local\CapyRecorder.SingleInstance", out var createdNew);
                _ownsMutex = createdNew;
                return createdNew;
            }
            catch (Exception ex)
            {
                UiLog.Error("SingleInstance", ex);
                return true;   // 无法判定时不阻断用户
            }
        }

        private bool ShowLogin()
        {
            var vm = new LoginViewModel();
            var win = new LoginWindow { DataContext = vm };
            vm.LoginSucceeded += (_, _) =>
            {
                try { win.DialogResult = true; }
                catch { win.Close(); }
            };
            return win.ShowDialog() == true;
        }

        private void OpenMain()
        {
            MainViewModel vm;
            try
            {
                vm = new MainViewModel();
            }
            catch (Exception ex)
            {
                UiLog.Error("OpenMain.CreateViewModel", ex);
                Dialogs.Info("启动失败", "主界面初始化失败：" + ex.Message + "\n\n请查看日志目录：" + AppPaths.LogDirectory);
                Shutdown();
                return;
            }

            var win = new MainWindow { DataContext = vm };
            win.LogoutRequested += OnLogoutRequested;
            MainWindow = win;
            win.Show();
        }

        private void OnLogoutRequested(object sender, EventArgs e)
        {
            if (sender is MainWindow main)
            {
                main.LogoutRequested -= OnLogoutRequested;
                main.Close();
            }
            MainWindow = null;

            if (!ShowLogin())
            {
                Shutdown();
                return;
            }
            OpenMain();
        }

        private void HookGlobalExceptionHandlers()
        {
            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            {
                if (args.ExceptionObject is Exception ex) UiLog.Error("AppDomain.UnhandledException", ex);
            };
            TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                UiLog.Error("TaskScheduler.UnobservedTaskException", args.Exception);
                args.SetObserved();
            };
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            UiLog.Error("DispatcherUnhandledException", e.Exception);
            e.Handled = true;
            try
            {
                Dialogs.Info("出现了未处理的错误",
                    "程序已拦截该错误，没有退出。\n\n" + e.Exception.Message +
                    "\n\n日志目录：" + AppPaths.LogDirectory,
                    "继续使用");
            }
            catch
            {
                MessageBox.Show(e.Exception.Message, "CapyRecorder", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
