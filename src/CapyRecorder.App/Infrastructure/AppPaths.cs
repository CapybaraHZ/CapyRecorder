using System;
using System.IO;

namespace CapyRecorder.App.Infrastructure
{
    /// <summary>本地数据目录与路径约定（与 contracts/data-model.md §3 一致）。</summary>
    public static class AppPaths
    {
        public static string DataDirectory { get; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CapyRecorder");

        public static string LogDirectory => Path.Combine(DataDirectory, "logs");
        public static string ConfigFile => Path.Combine(DataDirectory, "config.json");
        public static string LicenseFile => Path.Combine(DataDirectory, "license.json");
        public static string SessionsFile => Path.Combine(DataDirectory, "sessions.json");
        public static string TicketsFile => Path.Combine(DataDirectory, "tickets.json");
        public static string SettingsFile => Path.Combine(DataDirectory, "ui-settings.json");
        public static string DefaultOutputDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "CapyRecorder");

        public static string BaseDirectory => AppContext.BaseDirectory;
        public static string BundledSiteConfig => Path.Combine(BaseDirectory, "Assets", "site.json");

        public static void EnsureDirectories()
        {
            try
            {
                Directory.CreateDirectory(DataDirectory);
                Directory.CreateDirectory(LogDirectory);
                Directory.CreateDirectory(DefaultOutputDirectory);
            }
            catch (Exception ex)
            {
                UiLog.Error("EnsureDirectories", ex);
            }
        }
    }

    public static class AppInfo
    {
        public const string ProductName = "CapyRecorder";
        public const string ProductNameZh = "卡皮录屏";
        public const string Version = "1.0.0";

        /// <summary>
        /// 管理端静态站地址占位。发布前必须替换为真实 GitHub Pages 地址（web 由开发者 B 部署）。
        /// </summary>
        public const string PagesBaseUrl = "https://capybara.github.io/CapyRecorder/";

        public static string PurchaseUrl(string deviceCode)
            => PagesBaseUrl + "#/buy?device=" + Uri.EscapeDataString(deviceCode ?? string.Empty);
    }

    /// <summary>极简滚动日志：单文件 2 MB，保留 5 个；任何写日志失败都不得影响主流程。</summary>
    public static class UiLog
    {
        private const long MaxBytes = 2 * 1024 * 1024;
        private const int KeepFiles = 5;
        private static readonly object Gate = new();

        public static void Info(string message) => Write("INFO", message, null);
        public static void Warn(string message) => Write("WARN", message, null);
        public static void Error(string context, Exception ex) => Write("ERROR", context, ex);

        private static void Write(string level, string message, Exception ex)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(AppPaths.LogDirectory);
                    var path = Path.Combine(AppPaths.LogDirectory, $"capyrecorder-{DateTime.Now:yyyyMMdd}.log");
                    var fi = new FileInfo(path);
                    if (fi.Exists && fi.Length > MaxBytes) Roll(path);
                    var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}"
                               + (ex == null ? string.Empty : $" :: {ex.GetType().Name}: {ex.Message}{Environment.NewLine}{ex.StackTrace}");
                    File.AppendAllText(path, line + Environment.NewLine);
                }
            }
            catch
            {
                // 日志失败不抛
            }
        }

        private static void Roll(string path)
        {
            for (int i = KeepFiles - 1; i >= 1; i--)
            {
                var src = Path.Combine(AppPaths.LogDirectory, $"capyrecorder-{DateTime.Now:yyyyMMdd}.{i}.log");
                var dst = Path.Combine(AppPaths.LogDirectory, $"capyrecorder-{DateTime.Now:yyyyMMdd}.{i + 1}.log");
                if (File.Exists(src)) { if (File.Exists(dst)) File.Delete(dst); File.Move(src, dst); }
            }
            File.Move(path, Path.Combine(AppPaths.LogDirectory, $"capyrecorder-{DateTime.Now:yyyyMMdd}.1.log"));
        }
    }
}
