namespace CapyRecorder.Core.Data;

/// <summary><c>sessions.json</c>（contracts/data-model.md §3.3）。</summary>
public sealed class SessionIndex
{
    public int SchemaVersion { get; set; } = 1;

    public List<SessionRecord> Sessions { get; set; } = new();
}

/// <summary>一条录像记录。多段录像的 <see cref="Files"/> 按顺序保存全部段文件。</summary>
public sealed class SessionRecord
{
    public string SessionId { get; set; } = "";
    public string Title { get; set; } = "";
    public List<string> Files { get; set; } = new();
    public string StartedAt { get; set; } = "";
    public string EndedAt { get; set; } = "";
    public double DurationSeconds { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public int Fps { get; set; }
    public int VideoBitrateKbps { get; set; }
    public long TotalBytes { get; set; }
    public bool HasAudio { get; set; }
    public bool Authorized { get; set; }
    public int PlanId { get; set; }
    public string StopReason { get; set; } = "userStop";
    public int DroppedFrames { get; set; }

    /// <summary>data-model.md 的 stopReason 枚举（camelCase）。</summary>
    public static string StopReasonText(string reason) => reason switch
    {
        "UserStop" => "userStop",
        "LicenseLimit" => "licenseLimit",
        "SegmentRollover" => "segmentRollover",
        "CaptureFatal" => "captureFatal",
        "AudioFatal" => "audioFatal",
        "DiskFull" => "diskFull",
        "AppExit" => "appExit",
        _ => reason
    };

    /// <summary>按 <c>totalBytes*8/durationSeconds/1000</c> 计算码率（四舍五入）。</summary>
    public static int ComputeBitrateKbps(long totalBytes, double durationSeconds)
    {
        if (durationSeconds <= 0.001) return 0;
        return (int)Math.Round(totalBytes * 8 / durationSeconds / 1000, MidpointRounding.AwayFromZero);
    }
}

/// <summary><c>tickets.json</c>（contracts/data-model.md §3.4）。</summary>
public sealed class TicketFile
{
    public int SchemaVersion { get; set; } = 1;

    public string LastSyncAt { get; set; } = "";

    public List<TicketRecord> Tickets { get; set; } = new();
}

public sealed class TicketRecord
{
    public string TicketId { get; set; } = "";
    public string Subject { get; set; } = "";

    /// <summary>activation / payment / bug / other。</summary>
    public string Category { get; set; } = "other";

    /// <summary>open / answered / closed。</summary>
    public string Status { get; set; } = "open";

    public string OrderId { get; set; } = "";
    public string DeviceCode { get; set; } = "";
    public string CreatedAt { get; set; } = "";
    public string UpdatedAt { get; set; } = "";

    /// <summary>同步到 GitHub Issue 后的编号；null = 未同步。</summary>
    public int? GhIssueNumber { get; set; }

    public List<TicketMessage> Messages { get; set; } = new();
}

public sealed class TicketMessage
{
    /// <summary>去重键：同一 messageId 重复导入只保留一条（architecture.md §12 幂等 3）。</summary>
    public string MessageId { get; set; } = "";

    /// <summary>user / admin。</summary>
    public string Role { get; set; } = "user";

    public string Text { get; set; } = "";
    public string CreatedAt { get; set; } = "";
}

/// <summary>
/// <c>license.json</c>（contracts/data-model.md §3.2）。<see cref="Check"/> 是文件级 HMAC，见 §5。
/// </summary>
public sealed class LicenseFile
{
    public int SchemaVersion { get; set; } = 1;
    public string DeviceCode { get; set; } = "";
    public int PlanId { get; set; }

    /// <summary>yyyy-MM-dd；<see cref="IsPerpetual"/> 为 true 时写 "9999-12-31"。</summary>
    public string Expiry { get; set; } = "";

    public bool IsPerpetual { get; set; }
    public int Seq { get; set; }
    public string ActivationCode { get; set; } = "";

    /// <summary>首次激活时间，重复激活不得改写。</summary>
    public string ActivatedAt { get; set; } = "";

    /// <summary>最近一次成功校验时间（用于时钟回拨检测）。</summary>
    public string LastVerifiedAt { get; set; } = "";

    /// <summary>64 位大写 hex 的 HMAC-SHA256。</summary>
    public string Check { get; set; } = "";
}
