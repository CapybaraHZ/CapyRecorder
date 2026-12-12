using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace CapyRecorder.Core.Data;

/// <summary>
/// <c>license.json</c> 读写 + 文件级 HMAC 防篡改（contracts/data-model.md §5）。
///
/// 与其它 Store 的区别：本类不做"坏文件回默认值"这种宽容处理，而是把被篡改的文件
/// 改名成 <c>license.bad-{yyyyMMddHHmmss}.json</c> 保留现场（不删除），再按未授权处理。
/// </summary>
public sealed class LicenseStore
{
    /// <summary>派生文件密钥的盐（§5.1）。</summary>
    public const string KeySalt = "CapyRecorder/License/File/v1";

    public const string ErrorTampered = "CAPY-LIC-003";
    public const string ErrorCorrupted = "CAPY-DATA-001";

    private readonly string _path;

    public LicenseStore(string path = null)
    {
        _path = path ?? AppPaths.LicensePath;
    }

    public string FilePath => _path;

    public string LastErrorCode { get; private set; }

    /// <summary>
    /// 读取并校验。返回 null 表示：文件不存在 / JSON 损坏 / HMAC 不符 / 设备码与当前机器不符。
    /// <see cref="LastErrorCode"/> 给出诊断码（不存在时为 null）。
    /// </summary>
    public LicenseFile Load(string currentDeviceCode)
    {
        LastErrorCode = null;

        string text = AtomicFile.TryReadAllText(_path);
        if (text == null) return null;   // 未激活：正常路径

        LicenseFile file;
        try
        {
            file = System.Text.Json.JsonSerializer.Deserialize<LicenseFile>(text, JsonStoreBase<LicenseFile>.JsonOptions);
        }
        catch (System.Text.Json.JsonException)
        {
            LastErrorCode = ErrorCorrupted;
            Quarantine();
            return null;
        }

        if (file == null || string.IsNullOrEmpty(file.DeviceCode) || string.IsNullOrEmpty(file.Check))
        {
            LastErrorCode = ErrorCorrupted;
            Quarantine();
            return null;
        }

        if (!string.Equals(file.DeviceCode, currentDeviceCode, StringComparison.OrdinalIgnoreCase))
        {
            // 整目录被拷到另一台机器：licKey 含 deviceCode，check 必然不成立；这里先给更明确的信号
            LastErrorCode = ErrorTampered;
            return null;
        }

        string expected = ComputeCheck(file);
        if (!FixedTimeEqualsHex(expected, file.Check))
        {
            LastErrorCode = ErrorTampered;
            Quarantine();
            return null;
        }

        return file;
    }

    /// <summary>写盘前重算 check（字段拼接顺序见 §5.2），原子写 + 保留 .bak。</summary>
    public void Save(LicenseFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        file.SchemaVersion = 1;
        file.Check = ComputeCheck(file);

        string json = System.Text.Json.JsonSerializer.Serialize(file, JsonStoreBase<LicenseFile>.JsonOptions);
        AtomicFile.WriteAllText(_path, json);
    }

    /// <summary>
    /// check = HEXUPPER(HMAC-SHA256(licKey, material))，material =
    /// deviceCode|planId|expiry|seq|activationCode|activatedAt（§5.2，禁止依赖 JSON 键序）。
    /// </summary>
    public string ComputeCheck(LicenseFile file)
    {
        ArgumentNullException.ThrowIfNull(file);

        string material = file.DeviceCode + "|" + file.PlanId + "|" + file.Expiry + "|" + file.Seq + "|"
                          + file.ActivationCode + "|" + file.ActivatedAt;

        byte[] key = DeriveFileKey(file.DeviceCode);
        byte[] mac = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(material));
        return Convert.ToHexString(mac);
    }

    /// <summary>licKey = SHA256(UTF8("CapyRecorder/License/File/v1" + "|" + deviceCode))。</summary>
    public static byte[] DeriveFileKey(string deviceCode)
    {
        return SHA256.HashData(Encoding.UTF8.GetBytes(KeySalt + "|" + (deviceCode ?? "")));
    }

    /// <summary>把被篡改/损坏的文件改名保留现场，返回新路径（无文件时返回 null）。</summary>
    public string Quarantine()
    {
        try
        {
            if (!File.Exists(_path)) return null;
            string stamp = DateTime.Now.ToString("yyyyMMddHHmmss");
            string bad = Path.Combine(Path.GetDirectoryName(_path) ?? ".",
                $"license.bad-{stamp}.json");
            int n = 1;
            while (File.Exists(bad)) bad = bad.Replace(".json", $"_{n++}.json");
            File.Move(_path, bad);
            return bad;
        }
        catch
        {
            return null;
        }
    }

    private static bool FixedTimeEqualsHex(string expected, string actual)
    {
        if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(actual)) return false;
        byte[] a = Encoding.UTF8.GetBytes(expected.ToUpperInvariant());
        byte[] b = Encoding.UTF8.GetBytes(actual.ToUpperInvariant());
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }
}
