using System.IO;
using System.Globalization;

namespace CapyRecorder.Core.Data;

/// <summary>
/// 本地数据目录约定（contracts/data-model.md §3）：<c>%LOCALAPPDATA%\CapyRecorder\</c>。
/// </summary>
public static class AppPaths
{
    public const string AppFolderName = "CapyRecorder";

    public const string ConfigFileName = "config.json";
    public const string LicenseFileName = "license.json";
    public const string SessionsFileName = "sessions.json";
    public const string TicketsFileName = "tickets.json";

    /// <summary>可被测试覆盖（指向临时目录，避免污染真实用户配置）。</summary>
    public static string RootDirectory { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppFolderName);

    public static string ConfigPath => Path.Combine(RootDirectory, ConfigFileName);
    public static string LicensePath => Path.Combine(RootDirectory, LicenseFileName);
    public static string SessionsPath => Path.Combine(RootDirectory, SessionsFileName);
    public static string TicketsPath => Path.Combine(RootDirectory, TicketsFileName);

    public static string LogsDirectory => Path.Combine(RootDirectory, "logs");

    /// <summary>视频默认输出目录：<c>%USERPROFILE%\Videos\CapyRecorder</c>。</summary>
    public static string DefaultOutputDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), AppFolderName);

    public static void EnsureRoot() => Directory.CreateDirectory(RootDirectory);

    public static void EnsureLogs() => Directory.CreateDirectory(LogsDirectory);
}

/// <summary>
/// 时间字段统一为 UTC ISO-8601 且带 <c>Z</c>（data-model.md §1）。
/// 用 string 存取而不是 DateTimeOffset，避免序列化精度/时区标记的歧义。
/// </summary>
public static class JsonTime
{
    public const string Format = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    public static string NowUtc() => ToUtc(DateTime.UtcNow);

    public static string ToUtc(DateTime value)
    {
        var utc = value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };
        return utc.ToString(Format, CultureInfo.InvariantCulture);
    }

    public static DateTime ParseUtc(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return DateTime.MinValue;
        if (DateTime.TryParse(text, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var dt))
        {
            return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
        }

        return DateTime.MinValue;
    }

    /// <summary>日期字符串（yyyy-MM-dd），用于授权到期日。</summary>
    public static string FormatDate(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static bool TryParseDate(string text, out DateOnly date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }
}
