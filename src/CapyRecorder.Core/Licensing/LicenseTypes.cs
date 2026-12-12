namespace CapyRecorder.Core.Licensing;

/// <summary>授权状态（architecture.md §4.8）。</summary>
public enum LicenseStatus
{
    Unlicensed = 0,
    Active = 1,
    Expired = 2,
    DeviceMismatch = 3,
    Tampered = 4,
    InvalidCode = 5
}

/// <summary>
/// 授权投影：录制引擎只读这个对象来决定裁剪参数（architecture.md §5.4）。
/// <see cref="MaxDurationSeconds"/> = 0 表示不限。
/// </summary>
public sealed record Entitlement(
    LicenseStatus Status, int PlanId, DateOnly? Expiry, bool IsPerpetual,
    int MaxWidth, int MaxDurationSeconds, bool WatermarkForced, string ReasonCode)
{
    /// <summary>是否处于有效授权（<see cref="LicenseStatus.Active"/>）。录制开始前必须为 true。</summary>
    public bool CanRecord => Status == LicenseStatus.Active;

    public string PlanName => PlanId switch
    {
        1 => "基础版",
        2 => "专业版",
        3 => "团队版",
        _ => "未授权"
    };

    /// <summary>未授权默认档（architecture.md §5.4 表第一行）。</summary>
    public static Entitlement UnlicensedDefault(string reasonCode = null) =>
        new Entitlement(LicenseStatus.Unlicensed, 0, null, false, 1280, 180, true, reasonCode);

    /// <summary>按 planId 取套餐额度；数值来自 architecture.md §5.4（产品数值以 PRD 为准）。</summary>
    public static Entitlement ForPlan(int planId, DateOnly? expiry, bool isPerpetual, string reasonCode = null)
    {
        // PlanId 0 = 未授权：1280×720 / 单段 180 秒 / 强制水印
        return planId switch
        {
            1 => new Entitlement(LicenseStatus.Active, 1, expiry, isPerpetual, 1280, 0, true, reasonCode),
            2 => new Entitlement(LicenseStatus.Active, 2, expiry, isPerpetual, 1920, 0, false, reasonCode),
            3 => new Entitlement(LicenseStatus.Active, 3, expiry, isPerpetual, 1920, 0, false, reasonCode),
            _ => new Entitlement(LicenseStatus.Active, planId, expiry, isPerpetual, 1280, 0, true, reasonCode)
        };
    }
}

/// <summary>激活结果。<see cref="AlreadyActive"/> 为 true 表示幂等命中（architecture.md §12 幂等 1）。</summary>
public sealed record LicenseActivationResult(
    bool Success, bool AlreadyActive, LicenseStatus Status, Entitlement Entitlement,
    string ErrorCode, string Message);

/// <summary>授权服务。实现需保证 <see cref="Activate"/> 幂等（同一码不产生第二次业务效果）。</summary>
public interface ILicenseService
{
    Entitlement Current { get; }

    LicenseActivationResult Activate(string inputCode);

    /// <summary>从 license.json 重新读取并校验；返回是否仍处于有效授权。</summary>
    bool Reload();
}
