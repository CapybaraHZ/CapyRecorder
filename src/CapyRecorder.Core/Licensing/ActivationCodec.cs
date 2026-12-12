using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace CapyRecorder.Core.Licensing;

/// <summary>
/// 激活码载荷（8 字节，contracts/activation.md §3.2）：
/// b0 = version(高 4 bit) | planId(低 4 bit)；b1..b2 = 到期天数（自 2000-01-01，大端）；
/// b3..b6 = deviceTag（大端）；b7 = seq。
/// </summary>
public readonly record struct ActivationPayload(byte Version, byte PlanId, DateOnly Expiry, bool IsPerpetual, uint DeviceTag, byte Seq)
{
    public static readonly DateOnly Epoch = new DateOnly(2000, 1, 1);

    /// <summary>到期日上限：2000-01-01 + 65534 天 = 2179-05-10。</summary>
    public static readonly DateOnly MaxExpiry = Epoch.AddDays(0xFFFE);

    public const int PerpetualDays = 0xFFFF;

    public int ExpiryDays => IsPerpetual ? PerpetualDays : Expiry.DayNumber - Epoch.DayNumber;
}

/// <summary>校验结果。失败时 <see cref="ErrorCode"/> 为 CAPY-LIC-00x。</summary>
public sealed record ActivationVerifyResult(
    bool Ok, LicenseStatus Status, byte Version, int PlanId, DateOnly? Expiry, bool IsPerpetual,
    byte Seq, uint DeviceTag, string ErrorCode, string Message)
{
    public static ActivationVerifyResult Fail(LicenseStatus status, string code, string message) =>
        new(false, status, 0, 0, null, false, 0, 0, code, message);
}

/// <summary>
/// 激活码编解码：25 字符 Crockford Base32（24 字符体 + 1 个校验字符），载荷 8 字节 + MAC 7 字节。
///
/// 严格按 contracts/activation.md §3 实现，<b>不做任何"优化"</b>：
/// 字母表无 I/L/O/U、check = Σ(idx) % 32、MAC 取前 7 字节、大端、epoch = 2000-01-01。
/// </summary>
public static class ActivationCodec
{
    /// <summary>Crockford Base32（32 字符，无 I/L/O/U）。复制时逐字核对，见 activation.md §3.1。</summary>
    public const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <summary>内置密钥文本（activation.md §3.5）。客户端与管理端必须完全相同。</summary>
    public const string KeyText = "CapyRecorder-Activation-Key-v1-DoNotShip";

    /// <summary>SHA256(KeyText) 的期望值，用于启动自检（多一个换行/全角字符就会不匹配）。</summary>
    public const string KeySha256Hex = "B679E79D8097E8280A32DA4C233DD407B1A7F96C5AA2B88E6E409B9B90CEE9DD";

    public const byte CurrentVersion = 1;
    public const int CodeLength = 25;
    public const int BodyLength = 24;
    public const int PayloadBytes = 8;
    public const int CodewordBytes = 15;

    public const string ErrFormat = "CAPY-LIC-001";
    public const string ErrCheckChar = "CAPY-LIC-002";
    public const string ErrMac = "CAPY-LIC-003";
    public const string ErrDevice = "CAPY-LIC-004";
    public const string ErrExpired = "CAPY-LIC-005";
    public const string ErrRollback = "CAPY-LIC-006";

    /// <summary>内置密钥字节（40 字节 ASCII）。</summary>
    public static byte[] BuiltInKey { get; } = Encoding.UTF8.GetBytes(KeyText);

    private static bool _selfChecked;

    /// <summary>
    /// 启动自检：SHA256(内置密钥) 必须等于文档摘要。返回 false 说明代码里的密钥文本被改坏了。
    /// <see cref="Create(ReadOnlySpan{byte}, in ActivationPayload)"/> / <see cref="Verify(string, string, DateOnly, ReadOnlySpan{byte})"/>
    /// 首次调用时会自动执行一次，不一致抛 <see cref="InvalidOperationException"/>（宁可启动即错，也不要"激活码无效"这种最贵的暴露方式）。
    /// </summary>
    public static bool SelfCheck()
    {
        byte[] digest = SHA256.HashData(BuiltInKey);
        string hex = Convert.ToHexString(digest);
        return string.Equals(hex, KeySha256Hex, StringComparison.Ordinal);
    }

    private static void EnsureSelfChecked()
    {
        if (_selfChecked) return;
        if (!SelfCheck()) throw new InvalidOperationException("激活密钥自检失败：内置密钥文本与契约不符");
        _selfChecked = true;
    }

    // ---------------- 生成 ----------------

    /// <summary>用内置密钥按载荷生成 25 字符激活码（客户端自测/管理端逻辑同构）。</summary>
    public static string Create(in ActivationPayload payload) => Create(BuiltInKey, payload);

    /// <summary>用内置密钥生成（deviceCode 形式，activation.md §3.6 的签名）。</summary>
    public static string Create(string deviceCode, byte planId, DateOnly expiry, byte seq)
    {
        if (!DeviceCodeComputer.TryParseTag(deviceCode, out uint tag)) throw new FormatException("device code 非法");
        bool perpetual = expiry == DateOnly.MaxValue;
        var payload = new ActivationPayload(CurrentVersion, planId, perpetual ? ActivationPayload.MaxExpiry : expiry, perpetual, tag, seq);
        return Create(BuiltInKey, payload);
    }

    /// <summary>核心生成（activation.md §3.6）。</summary>
    public static string Create(ReadOnlySpan<byte> key, in ActivationPayload payload)
    {
        EnsureSelfChecked();

        if (payload.PlanId is 0 or > 15) throw new ArgumentOutOfRangeException(nameof(payload), "planId 必须 1–15");
        if (payload.Version != CurrentVersion) throw new ArgumentOutOfRangeException(nameof(payload), "只支持 version=1");

        int days = payload.IsPerpetual ? ActivationPayload.PerpetualDays : payload.Expiry.DayNumber - ActivationPayload.Epoch.DayNumber;
        // 0xFFFF 是"永久"保留值，0..0xFFFE 才是日期（上限 2179-05-10）
        if (!payload.IsPerpetual && days is < 0 or > 0xFFFE)
            throw new ArgumentOutOfRangeException(nameof(payload), "到期日超出 2000-01-01..2179-05-10");

        Span<byte> payloadBytes = stackalloc byte[PayloadBytes];
        payloadBytes[0] = (byte)((CurrentVersion << 4) | payload.PlanId);
        payloadBytes[1] = (byte)(days >> 8);
        payloadBytes[2] = (byte)days;
        BinaryPrimitives.WriteUInt32BigEndian(payloadBytes[3..], payload.DeviceTag);
        payloadBytes[7] = payload.Seq;

        Span<byte> mac = stackalloc byte[32];
        HMACSHA256.HashData(key, payloadBytes, mac);

        Span<byte> codeword = stackalloc byte[CodewordBytes];
        payloadBytes.CopyTo(codeword);
        mac[..7].CopyTo(codeword[PayloadBytes..]);

        Span<char> body = stackalloc char[BodyLength];
        int acc = 0, bits = 0, wi = 0;
        for (int i = 0; i < BodyLength; i++)
        {
            while (bits < 5)
            {
                acc = (acc << 8) | codeword[wi++];
                bits += 8;
            }

            bits -= 5;
            body[i] = Alphabet[(acc >> bits) & 31];
            acc &= (1 << bits) - 1;
        }

        int sum = 0;
        foreach (char c in body) sum += Alphabet.IndexOf(c);
        char check = Alphabet[sum % 32];

        Span<char> all = stackalloc char[CodeLength];
        body.CopyTo(all);
        all[BodyLength] = check;

        return FormatDisplay(new string(all));
    }

    /// <summary>25 字符 → 5 组 × 5 位显示形式。</summary>
    public static string FormatDisplay(string code25)
    {
        if (string.IsNullOrEmpty(code25) || code25.Length != CodeLength) return code25;
        return string.Join('-', Enumerable.Range(0, 5).Select(i => code25.Substring(i * 5, 5)));
    }

    // ---------------- 校验 ----------------

    /// <summary>用内置密钥校验（UI 直接调用这个重载）。</summary>
    public static ActivationVerifyResult Verify(string code, string deviceCode, DateOnly today) =>
        Verify(code, deviceCode, today, BuiltInKey);

    /// <summary>严格按 activation.md §3.7 的顺序校验。</summary>
    public static ActivationVerifyResult Verify(string code, string deviceCode, DateOnly today, ReadOnlySpan<byte> key)
    {
        EnsureSelfChecked();

        // 1) 归一化 + 长度
        string normalized = Normalize(code);
        if (normalized.Length != CodeLength)
        {
            return ActivationVerifyResult.Fail(LicenseStatus.InvalidCode, ErrFormat, "激活码格式不正确");
        }

        // 3) 校验字符
        string body = normalized[..BodyLength];
        int sum = 0;
        foreach (char c in body) sum += Alphabet.IndexOf(c);
        char expectedCheck = Alphabet[sum % 32];
        if (normalized[BodyLength] != expectedCheck)
        {
            return ActivationVerifyResult.Fail(LicenseStatus.InvalidCode, ErrCheckChar, "激活码有误，请核对");
        }

        // 4) 解码 24 字符 → 15 字节（MSB-first）
        Span<byte> codeword = stackalloc byte[CodewordBytes];
        int acc = 0, bits = 0, wi = 0;
        for (int i = 0; i < BodyLength; i++)
        {
            acc = (acc << 5) | Alphabet.IndexOf(body[i]);
            bits += 5;
            if (bits >= 8)
            {
                bits -= 8;
                codeword[wi++] = (byte)((acc >> bits) & 0xFF);
                acc &= (1 << bits) - 1;
            }
        }

        // 5) 重算 MAC（常量时间比较）
        Span<byte> payloadBytes = stackalloc byte[PayloadBytes];
        codeword[..PayloadBytes].CopyTo(payloadBytes);
        Span<byte> mac = stackalloc byte[32];
        HMACSHA256.HashData(key, payloadBytes, mac);

        if (!CryptographicOperations.FixedTimeEquals(codeword[PayloadBytes..], mac[..7]))
        {
            return ActivationVerifyResult.Fail(LicenseStatus.InvalidCode, ErrMac, "激活码无效");
        }

        // 6) 版本
        byte version = (byte)(payloadBytes[0] >> 4);
        if (version != CurrentVersion)
        {
            return ActivationVerifyResult.Fail(LicenseStatus.InvalidCode, ErrMac, "激活码版本不受支持");
        }

        int planId = payloadBytes[0] & 0x0F;
        int days = (payloadBytes[1] << 8) | payloadBytes[2];
        uint tag = BinaryPrimitives.ReadUInt32BigEndian(payloadBytes[3..]);
        byte seq = payloadBytes[7];

        bool perpetual = days == ActivationPayload.PerpetualDays;
        DateOnly expiry = perpetual ? ActivationPayload.MaxExpiry : ActivationPayload.Epoch.AddDays(days);

        // 7) 设备标签
        if (!DeviceCodeComputer.TryParseTag(deviceCode, out uint localTag))
        {
            return ActivationVerifyResult.Fail(LicenseStatus.InvalidCode, ErrFormat, "本机设备码非法");
        }

        if (tag != localTag)
        {
            return ActivationVerifyResult.Fail(LicenseStatus.DeviceMismatch, ErrDevice, "此激活码不属于本机");
        }

        // 8) 到期（UTC 日期比较；到期日当天仍可用）
        if (!perpetual && today > expiry)
        {
            return new ActivationVerifyResult(false, LicenseStatus.Expired, version, planId, expiry, false,
                seq, tag, ErrExpired, "授权已到期");
        }

        // 9) seq 回滚由 LicenseService 结合已存记录判断（需要文件状态）
        return new ActivationVerifyResult(true, LicenseStatus.Active, version, planId, perpetual ? null : expiry,
            perpetual, seq, tag, null, "ok");
    }

    /// <summary>
    /// 输入归一化（activation.md §3.1）：ToUpperInvariant → O→0、I→1、L→1
    /// → 删除所有不在字母表中的字符（空格、连字符、以及 U）。
    /// </summary>
    public static string Normalize(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;

        var sb = new StringBuilder(raw.Length);
        foreach (char c0 in raw)
        {
            char c = char.ToUpperInvariant(c0);
            switch (c)
            {
                case 'O':
                    c = '0';
                    break;
                case 'I':
                case 'L':
                    c = '1';
                    break;
            }

            if (Alphabet.IndexOf(c) >= 0) sb.Append(c);
        }

        return sb.ToString();
    }

    /// <summary>解码为显示用的 25 字符（含连字符）；供 UI 展示"规范化后的码"。</summary>
    public static string NormalizeToDisplay(string raw)
    {
        string n = Normalize(raw);
        return n.Length == CodeLength ? FormatDisplay(n) : n;
    }
}
