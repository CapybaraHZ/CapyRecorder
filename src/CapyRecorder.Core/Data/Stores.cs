namespace CapyRecorder.Core.Data;

/// <summary>
/// <c>config.json</c> 存储。坏文件回默认值并把 <see cref="JsonStoreBase{T}.LastErrorCode"/> 置 CAPY-DATA-001。
/// </summary>
public sealed class ConfigStore : JsonStoreBase<AppConfig>
{
    public ConfigStore(string path = null) : base(path ?? AppPaths.ConfigPath)
    {
    }

    protected override AppConfig CreateDefault() => AppConfig.CreateDefault();

    /// <summary>加载并对可能为 null 的嵌套对象补默认值（手工编辑过 JSON 时不至于 NRE）。</summary>
    public AppConfig LoadNormalized()
    {
        var cfg = LoadOrDefault();
        cfg.Audio ??= new AudioConfig();
        cfg.Camera ??= new CameraConfig();
        cfg.Watermark ??= new WatermarkConfig();
        cfg.Hotkey ??= new HotkeyGuardConfig();
        if (string.IsNullOrWhiteSpace(cfg.OutputDirectory)) cfg.OutputDirectory = AppPaths.DefaultOutputDirectory;
        if (cfg.Width < 2 || cfg.Height < 2)
        {
            cfg.Width = 1280;
            cfg.Height = 720;
        }

        if (cfg.JpegQuality is < 1 or > 100) cfg.JpegQuality = 75;
        if (cfg.Fps <= 0) cfg.Fps = 30;
        if (cfg.MaxSegmentBytes <= 0) cfg.MaxSegmentBytes = 1_800_000_000;
        return cfg;
    }

    /// <summary>首次启动时写入 <c>firstLaunchAt</c>（只写一次，重复调用无副作用）。</summary>
    public AppConfig TouchFirstLaunch(DateTime utcNow)
    {
        var cfg = LoadNormalized();
        if (string.IsNullOrEmpty(cfg.FirstLaunchAt))
        {
            cfg.FirstLaunchAt = JsonTime.ToUtc(utcNow);
            Save(cfg);
        }

        return cfg;
    }

    /// <summary>首次激活成功后写入 <c>firstActivatedAt</c>（只写一次）。</summary>
    public AppConfig RecordFirstActivation(DateTime utcNow)
    {
        var cfg = LoadNormalized();
        if (string.IsNullOrEmpty(cfg.FirstActivatedAt))
        {
            cfg.FirstActivatedAt = JsonTime.ToUtc(utcNow);
            Save(cfg);
        }

        return cfg;
    }
}

/// <summary><c>sessions.json</c> 存储。</summary>
public sealed class SessionStore : JsonStoreBase<SessionIndex>
{
    public SessionStore(string path = null) : base(path ?? AppPaths.SessionsPath)
    {
    }

    protected override SessionIndex CreateDefault() => new();

    /// <summary>按 sessionId upsert（同一会话只保留一条，files 覆盖为最新）。</summary>
    public void Upsert(SessionRecord record)
    {
        if (record == null || string.IsNullOrEmpty(record.SessionId)) throw new ArgumentException("sessionId 不能为空", nameof(record));

        var index = LoadOrDefault();
        var existing = index.Sessions.Find(s => s.SessionId == record.SessionId);
        if (existing == null) index.Sessions.Add(record);
        else index.Sessions[index.Sessions.IndexOf(existing)] = record;

        Save(index);
    }

    /// <summary>最新的在前（按 startedAt 逆序）。</summary>
    public IReadOnlyList<SessionRecord> ListRecent(int max = 200)
    {
        var index = LoadOrDefault();
        return index.Sessions
            .OrderByDescending(s => s.StartedAt, StringComparer.Ordinal)
            .Take(Math.Max(1, max))
            .ToArray();
    }

    public bool Remove(string sessionId)
    {
        var index = LoadOrDefault();
        int removed = index.Sessions.RemoveAll(s => s.SessionId == sessionId);
        if (removed > 0) Save(index);
        return removed > 0;
    }
}

/// <summary><c>tickets.json</c> 存储，消息按 messageId 去重（architecture.md §12 幂等 3）。</summary>
public sealed class TicketStore : JsonStoreBase<TicketFile>
{
    public TicketStore(string path = null) : base(path ?? AppPaths.TicketsPath)
    {
    }

    protected override TicketFile CreateDefault() => new();

    /// <summary>按 ticketId upsert；<see cref="TicketRecord.Messages"/> 会与已有消息合并去重。</summary>
    public void Upsert(TicketRecord record)
    {
        if (record == null || string.IsNullOrEmpty(record.TicketId)) throw new ArgumentException("ticketId 不能为空", nameof(record));

        var file = LoadOrDefault();
        var existing = file.Tickets.Find(t => t.TicketId == record.TicketId);
        if (existing == null)
        {
            file.Tickets.Add(record);
        }
        else
        {
            // 保留已有消息，只追加新的 messageId（导入旧包不回滚聊天记录）
            foreach (var message in record.Messages)
            {
                if (existing.Messages.Exists(m => m.MessageId == message.MessageId)) continue;
                existing.Messages.Add(message);
            }

            existing.Subject = record.Subject ?? existing.Subject;
            existing.Category = record.Category ?? existing.Category;
            existing.Status = record.Status ?? existing.Status;
            existing.UpdatedAt = record.UpdatedAt ?? existing.UpdatedAt;
            existing.OrderId = record.OrderId ?? existing.OrderId;
            existing.DeviceCode = record.DeviceCode ?? existing.DeviceCode;
            if (record.GhIssueNumber.HasValue) existing.GhIssueNumber = record.GhIssueNumber;
        }

        Save(file);
    }

    /// <summary>追加一条消息；<paramref name="message"/> 的 messageId 已存在则忽略（返回 false）。</summary>
    public bool AppendMessage(string ticketId, TicketMessage message)
    {
        if (string.IsNullOrEmpty(ticketId) || message == null || string.IsNullOrEmpty(message.MessageId)) return false;

        var file = LoadOrDefault();
        var ticket = file.Tickets.Find(t => t.TicketId == ticketId);
        if (ticket == null) return false;
        if (ticket.Messages.Exists(m => m.MessageId == message.MessageId)) return false;

        ticket.Messages.Add(message);
        ticket.UpdatedAt = message.CreatedAt;
        Save(file);
        return true;
    }
}
