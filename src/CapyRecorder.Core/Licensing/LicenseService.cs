using CapyRecorder.Core.Data;

namespace CapyRecorder.Core.Licensing;

/// <summary>
/// 授权服务：设备码 + 激活码校验 + <c>license.json</c>（HMAC 防篡改）+ 额度投影。
///
/// 契约顺序（contracts/activation.md §3.7 + §3.9）：
/// 归一化 → 长度 → 校验字符 → 解码 → MAC → 版本 → 设备标签 → 到期 → seq 单调。
/// 幂等：同一码重复激活返回 <see cref="LicenseActivationResult.AlreadyActive"/> 且不改写 <c>activatedAt</c>。
/// </summary>
public sealed class LicenseService : ILicenseService
{
    private readonly LicenseStore _store;
    private readonly object _gate = new();

    public LicenseService(string licensePath = null, string deviceCodeOverride = null, bool? hardwareRestrictedOverride = null)
    {
        _store = new LicenseStore(licensePath);

        if (deviceCodeOverride != null)
        {
            if (!DeviceCodeComputer.TryFormat(deviceCodeOverride, out string formatted))
                throw new ArgumentException("deviceCodeOverride 不是合法设备码", nameof(deviceCodeOverride));

            DeviceCode = formatted;
            DeviceCodeComputer.TryParseTag(formatted, out uint tag);
            DeviceTag = tag;
            HardwareRestricted = hardwareRestrictedOverride ?? false;
        }
        else
        {
            var result = DeviceCodeComputer.Compute();
            DeviceCode = result.DeviceCode;
            DeviceTag = result.Tag;
            HardwareRestricted = result.HardwareRestricted;
        }

        Reload();
    }

    /// <summary>当前机器设备码（XXXX-XXXX-XXXX-XXXX）。</summary>
    public string DeviceCode { get; }

    public uint DeviceTag { get; }

    /// <summary>至少一项硬件指纹落到占位 "0"（如无管理员权限读不到主板序列号）。</summary>
    public bool HardwareRestricted { get; }

    public LicenseStore Store => _store;

    public Entitlement Current { get; private set; } = Entitlement.UnlicensedDefault();

    /// <summary>测试可注入"今天"，默认 UTC 当天（activation.md §3.7 明确用 UTC 日期）。</summary>
    public Func<DateTime> UtcNowProvider { get; set; } = () => DateTime.UtcNow;

    /// <summary>最近一次读取到的激活文件（无则 null）。</summary>
    public LicenseFile CurrentFile { get; private set; }

    private DateOnly Today => DateOnly.FromDateTime(UtcNowProvider());

    public LicenseActivationResult Activate(string inputCode)
    {
        lock (_gate)
        {
            if (!ActivationCodec.SelfCheck())
            {
                return new LicenseActivationResult(false, false, LicenseStatus.InvalidCode,
                    Current, ActivationCodec.ErrMac, "内置密钥自检失败，请联系客服");
            }

            var verify = ActivationCodec.Verify(inputCode, DeviceCode, Today);
            if (!verify.Ok)
            {
                return new LicenseActivationResult(false, false, verify.Status, Current, verify.ErrorCode, verify.Message);
            }

            // seq 单调：只与"同一设备的同一套餐"比较（不同套餐各自独立计数，§3.9）
            var existing = _store.Load(DeviceCode);
            if (existing != null && existing.PlanId == verify.PlanId)
            {
                if (existing.Seq == verify.Seq)
                {
                    // 幂等命中：不写文件、不改 activatedAt（§12 幂等 1 / 用例 N7、N8）
                    CurrentFile = existing;
                    Current = BuildEntitlement(existing);
                    return new LicenseActivationResult(true, true, Current.Status, Current, null, "该激活码已在本机生效");
                }

                if (existing.Seq > verify.Seq)
                {
                    return new LicenseActivationResult(false, false, LicenseStatus.InvalidCode, Current,
                        ActivationCodec.ErrRollback, "激活码已过期（本机已有更新的码）");
                }
            }

            string now = JsonTime.ToUtc(UtcNowProvider());
            var file = new LicenseFile
            {
                SchemaVersion = 1,
                DeviceCode = DeviceCode,
                PlanId = verify.PlanId,
                Expiry = verify.IsPerpetual ? "9999-12-31" : JsonTime.FormatDate(verify.Expiry!.Value),
                IsPerpetual = verify.IsPerpetual,
                Seq = verify.Seq,
                ActivationCode = ActivationCodec.NormalizeToDisplay(inputCode),
                // 首次激活时间不得被重复激活改写：同套餐沿用旧值
                ActivatedAt = existing != null && existing.PlanId == verify.PlanId && !string.IsNullOrEmpty(existing.ActivatedAt)
                    ? existing.ActivatedAt
                    : now,
                LastVerifiedAt = now
            };

            try
            {
                _store.Save(file);
            }
            catch (Exception ex)
            {
                return new LicenseActivationResult(false, false, LicenseStatus.InvalidCode, Current,
                    LicenseStore.ErrorCorrupted, "写入授权文件失败：" + ex.Message);
            }

            CurrentFile = file;
            Current = BuildEntitlement(file);
            return new LicenseActivationResult(true, false, Current.Status, Current, null, "激活成功");
        }
    }

    public bool Reload()
    {
        lock (_gate)
        {
            var file = _store.Load(DeviceCode);
            if (file == null)
            {
                CurrentFile = null;
                string code = _store.LastErrorCode;
                Current = code == LicenseStore.ErrorTampered
                    ? new Entitlement(LicenseStatus.Tampered, 0, null, false, 1280, 180, true, LicenseStore.ErrorTampered)
                    : Entitlement.UnlicensedDefault(code);
                return false;
            }

            CurrentFile = file;
            Current = BuildEntitlement(file);
            return Current.Status == LicenseStatus.Active;
        }
    }

    /// <summary>写入 lastVerifiedAt（用于时钟回拨检测）；失败静默，不影响本次启动。</summary>
    public void MarkVerified()
    {
        lock (_gate)
        {
            var file = CurrentFile;
            if (file == null) return;
            file.LastVerifiedAt = JsonTime.ToUtc(UtcNowProvider());
            try
            {
                _store.Save(file);
            }
            catch
            {
                // 只读目录/磁盘满：不影响授权判定
            }
        }
    }

    private Entitlement BuildEntitlement(LicenseFile file)
    {
        if (!JsonTime.TryParseDate(file.Expiry, out var expiry) && !file.IsPerpetual)
        {
            return new Entitlement(LicenseStatus.Tampered, 0, null, false, 1280, 180, true, LicenseStore.ErrorCorrupted);
        }

        if (!file.IsPerpetual && Today > expiry)
        {
            var expired = Entitlement.ForPlan(file.PlanId, expiry, false, ActivationCodec.ErrExpired);
            // 到期后仍展示套餐额度，但状态是 Expired、不可录制（ReasonCode = CAPY-LIC-005）
            return expired with { Status = LicenseStatus.Expired };
        }

        return Entitlement.ForPlan(file.PlanId, file.IsPerpetual ? null : expiry, file.IsPerpetual);
    }
}
