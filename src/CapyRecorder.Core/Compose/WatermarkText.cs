using System.Text;
using System.Text.RegularExpressions;

namespace CapyRecorder.Core.Compose;

/// <summary>
/// 水印文案变量展开。支持：
/// <list type="bullet">
/// <item><c>{date}</c> → yyyy-MM-dd</item>
/// <item><c>{time}</c> → HH:mm:ss</item>
/// <item><c>{device4}</c> → 设备码前 4 个十六进制字符（如 B4BE）</item>
/// <item>其余 <c>{...}</c> 若内容是按 .NET DateTime 格式（如 <c>{yyyy-MM-dd HH:mm}</c>）则按本地时间格式化</item>
/// </list>
/// 后一条是为了兼容 data-model.md 的默认配置值 <c>"CapyRecorder {yyyy-MM-dd HH:mm}"</c>。
/// 格式串非法时原样保留，绝不抛异常（水印失败不能影响录制）。
/// </summary>
public static class WatermarkText
{
    private static readonly Regex Token = new(@"\{([^{}]+)\}", RegexOptions.Compiled);

    public static string Expand(string template, DateTime localNow, string deviceCode)
    {
        if (string.IsNullOrEmpty(template)) return string.Empty;

        return Token.Replace(template, m =>
        {
            string inner = m.Groups[1].Value;
            switch (inner.ToLowerInvariant())
            {
                case "date":
                    return localNow.ToString("yyyy-MM-dd");
                case "time":
                    return localNow.ToString("HH:mm:ss");
                case "device4":
                    return Device4(deviceCode);
                default:
                    try
                    {
                        return localNow.ToString(inner);
                    }
                    catch (FormatException)
                    {
                        return m.Value;   // 不是日期格式串：原样保留
                    }
            }
        });
    }

    /// <summary>取设备码前 4 个十六进制字符（去掉连字符与大小写差异）。</summary>
    public static string Device4(string deviceCode)
    {
        if (string.IsNullOrEmpty(deviceCode)) return string.Empty;
        var sb = new StringBuilder(4);
        foreach (char c in deviceCode)
        {
            if (sb.Length == 4) break;
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToUpperInvariant(c));
        }

        return sb.ToString();
    }
}
