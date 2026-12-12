using System.Security.Cryptography;
using System.Text;

namespace CapyRecorder.Core.Licensing;

/// <summary>设备码计算结果（contracts/activation.md §2.5）。</summary>
public sealed record DeviceCodeResult(string DeviceCode, uint Tag, bool HardwareRestricted, string[] Components);

/// <summary>
/// 设备码：<c>SHA256("CRFP1|" + norm(guid) + "|" + norm(board) + "|" + norm(cpu))</c>，
/// 取前 8 字节转 16 位大写 hex，按 4 字符分组显示。
///
/// 规则全部照抄 contracts/activation.md §2（该文件是唯一事实来源，不许"优化"）：
/// - 只保留 A-Z / 0-9（ToUpperInvariant，避免土耳其语 i 问题）
/// - 空串与 7 个占位串统一成 "0"
/// - 前缀 "CRFP1|" 一旦发布不得修改
/// </summary>
public static class DeviceCodeComputer
{
    /// <summary>域分隔前缀，改它等于让所有已发激活码失效。</summary>
    public const string DomainPrefix = "CRFP1|";

    /// <summary>生产路径的硬上限：WMI 慢机器上也不能让启动卡超过 800 ms。</summary>
    public const int WmiTimeoutMs = 800;

    private const string RegistryPath = @"SOFTWARE\Microsoft\Cryptography";
    private const string RegistryValue = "MachineGuid";

    private static readonly HashSet<string> Placeholders = new(StringComparer.Ordinal)
    {
        "", "0", "TOBEFILLEDBYOEM", "DEFAULTSTRING", "NONE", "NOTSPECIFIED", "SYSTEMSERIALNUMBER"
    };

    /// <summary>生产路径：注册表 + WMI，永不超过约 800 ms，超时按占位处理。</summary>
    public static DeviceCodeResult Compute()
    {
        string guid = null;
        bool restricted = false;

        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(RegistryPath, false);
            guid = key?.GetValue(RegistryValue) as string;
        }
        catch
        {
            guid = null;
        }

        string board = null;
        string cpu = null;

        // WMI 首次查询可能 1–3 秒；用后台任务 + 超时保证不改写"启动不卡"的体验
        var wmi = Task.Run(() =>
        {
            string b = null;
            string c = null;
            try { b = QueryWmiFirstValue("Win32_BaseBoard", "SerialNumber"); } catch { }
            try
            {
                if (NormalizeComponent(b) == "0") b = QueryWmiFirstValue("Win32_BIOS", "SerialNumber");
            }
            catch { }

            try { c = QueryWmiFirstValue("Win32_Processor", "ProcessorId"); } catch { }
            return (b, c);
        });

        if (wmi.Wait(WmiTimeoutMs - 100))
        {
            (board, cpu) = wmi.Result;
        }
        else
        {
            // 超时：组件按占位 "0" 处理，设备码仍可用，但 UI 提示"硬件信息受限"
            restricted = true;
        }

        string nGuid = NormalizeComponent(guid);
        string nBoard = NormalizeComponent(board);
        string nCpu = NormalizeComponent(cpu);

        if (nGuid == "0" || nBoard == "0" || nCpu == "0") restricted = true;

        return ComputeFromNormalized(nGuid, nBoard, nCpu, restricted);
    }

    /// <summary>测试路径：直接给三个组件，内部走同一套规范化。</summary>
    public static string ComputeFrom(string machineGuid, string boardSerial, string cpuId)
    {
        string nGuid = NormalizeComponent(machineGuid);
        string nBoard = NormalizeComponent(boardSerial);
        string nCpu = NormalizeComponent(cpuId);
        return ComputeFromNormalized(nGuid, nBoard, nCpu, false).DeviceCode;
    }

    /// <summary>只取设备码字符串（方便 UI 调用，等价于 Compute().DeviceCode）。</summary>
    public static string ComputeCode() => Compute().DeviceCode;

    private static DeviceCodeResult ComputeFromNormalized(string nGuid, string nBoard, string nCpu, bool restricted)
    {
        string raw = DomainPrefix + nGuid + "|" + nBoard + "|" + nCpu;
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));

        uint tag = ((uint)hash[0] << 24) | ((uint)hash[1] << 16) | ((uint)hash[2] << 8) | hash[3];
        var sb = new StringBuilder(16);
        for (int i = 0; i < 8; i++) sb.Append(hash[i].ToString("X2"));
        string hex = sb.ToString();
        string display = $"{hex[..4]}-{hex[4..8]}-{hex[8..12]}-{hex[12..16]}";

        return new DeviceCodeResult(display, tag, restricted, new[] { nGuid, nBoard, nCpu });
    }

    /// <summary>组件规范化（contracts/activation.md §2.2）。</summary>
    public static string NormalizeComponent(string raw)
    {
        if (raw == null) return "0";

        Span<char> buf = stackalloc char[raw.Length];
        int n = 0;
        foreach (char c0 in raw)
        {
            char c = char.ToUpperInvariant(c0);
            if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) buf[n++] = c;
        }

        var s = new string(buf[..n]);
        return Placeholders.Contains(s) ? "0" : s;
    }

    /// <summary>从 16 字符（可带连字符/空格）的设备码还原 4 字节设备标签。</summary>
    public static bool TryParseTag(string deviceCode, out uint tag)
    {
        tag = 0;
        if (string.IsNullOrWhiteSpace(deviceCode)) return false;

        Span<char> hex = stackalloc char[16];
        int n = 0;
        foreach (char c0 in deviceCode)
        {
            char c = char.ToUpperInvariant(c0);
            if ((c >= 'A' && c <= 'F') || (c >= '0' && c <= '9'))
            {
                if (n >= 16) return false;
                hex[n++] = c;
            }
            else if (c == '-' || c == ' ' || c == '_')
            {
                // 分隔符忽略
            }
            else
            {
                return false;
            }
        }

        if (n != 16) return false;
        if (!uint.TryParse(new string(hex[..8]), System.Globalization.NumberStyles.HexNumber, null, out tag)) return false;
        return true;
    }

    /// <summary>规范化设备码为显示形式（XXXX-XXXX-XXXX-XXXX）。</summary>
    public static bool TryFormat(string deviceCode, out string formatted)
    {
        formatted = null;
        if (!TryParseTag(deviceCode, out _)) return false;

        Span<char> hex = stackalloc char[16];
        int n = 0;
        foreach (char c0 in deviceCode)
        {
            char c = char.ToUpperInvariant(c0);
            if ((c >= 'A' && c <= 'F') || (c >= '0' && c <= '9')) hex[n++] = c;
        }

        string h = new string(hex);
        formatted = $"{h[..4]}-{h[4..8]}-{h[8..12]}-{h[12..16]}";
        return true;
    }

    private static string QueryWmiFirstValue(string className, string property)
    {
        using var searcher = new System.Management.ManagementObjectSearcher(
            $"SELECT {property} FROM {className}");
        foreach (System.Management.ManagementObject obj in searcher.Get())
        {
            using (obj)
            {
                object value = obj[property];
                string text = value?.ToString();
                if (!string.IsNullOrWhiteSpace(text)) return text;
            }

            break;
        }

        return null;
    }
}
