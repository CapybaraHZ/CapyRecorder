using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CapyRecorder.App.Services
{
    internal static class JsonIo
    {
        public static readonly JsonSerializerOptions Options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };

        public static T Read<T>(string path, out string errorCode) where T : class
        {
            errorCode = null;
            try
            {
                if (!File.Exists(path)) return null;
                var json = File.ReadAllText(path, Encoding.UTF8);
                return JsonSerializer.Deserialize<T>(json, Options);
            }
            catch (Exception ex)
            {
                errorCode = "CAPY-DATA-001";
                Infrastructure.UiLog.Warn($"读取 {Path.GetFileName(path)} 失败，按默认值处理：{ex.Message}");
                return null;
            }
        }

        /// <summary>原子写：临时文件 + File.Replace（保留 .bak），避免半截 JSON。</summary>
        public static bool Write<T>(string path, T value, out string errorCode)
        {
            errorCode = null;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
                var json = JsonSerializer.Serialize(value, Options);
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(tmp, path, path + ".bak", true);
                else File.Move(tmp, path);
                return true;
            }
            catch (Exception ex)
            {
                errorCode = "CAPY-DATA-002";
                Infrastructure.UiLog.Error($"写入 {Path.GetFileName(path)}", ex);
                return false;
            }
        }
    }

    public sealed class JsonSettingsGateway : ISettingsGateway
    {
        public string LastErrorCode { get; private set; }

        public AppSettings Load()
        {
            var loaded = JsonIo.Read<AppSettings>(Infrastructure.AppPaths.ConfigFile, out var code);
            LastErrorCode = code;
            return (loaded ?? new AppSettings()).Normalize();
        }

        public void Save(AppSettings settings)
        {
            if (!JsonIo.Write(Infrastructure.AppPaths.ConfigFile, settings, out var code))
                LastErrorCode = code;
        }
    }

    internal sealed class SessionIndexDto
    {
        public int SchemaVersion { get; set; } = 1;
        public List<SessionDto> Sessions { get; set; } = new();
    }

    internal sealed class SessionDto
    {
        public string SessionId { get; set; }
        public string Title { get; set; }
        public List<string> Files { get; set; } = new();
        public DateTime StartedAt { get; set; }
        public DateTime? EndedAt { get; set; }
        public double DurationSeconds { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public int Fps { get; set; }
        public int VideoBitrateKbps { get; set; }
        public long TotalBytes { get; set; }
        public bool HasAudio { get; set; }
        public bool Authorized { get; set; }
        public int PlanId { get; set; }
        public string StopReason { get; set; }
        public int DroppedFrames { get; set; }
    }

    /// <summary>
    /// 媒体库：读 sessions.json（字段与 contracts/data-model.md §3.3 一致）。
    /// 授权（auth.json / 授权包）依赖 Core 的授权 API，本类默认明确回答"未就绪"，绝不伪造授权文件。
    /// </summary>
    public class JsonLibraryGateway : ILibraryGateway
    {
        private readonly Func<string> _outputDirectoryProvider;
        public string LastErrorCode { get; protected set; }

        public JsonLibraryGateway(Func<string> outputDirectoryProvider)
        {
            _outputDirectoryProvider = outputDirectoryProvider;
        }

        protected string SessionsPath => Infrastructure.AppPaths.SessionsFile;

        public virtual IReadOnlyList<VideoItem> Load()
        {
            var index = JsonIo.Read<SessionIndexDto>(SessionsPath, out var code);
            LastErrorCode = code;
            var dir = SafeOutputDirectory();
            if (index?.Sessions == null) return Array.Empty<VideoItem>();

            var list = new List<VideoItem>();
            foreach (var s in index.Sessions)
            {
                if (s == null) continue;
                list.Add(new VideoItem
                {
                    SessionId = s.SessionId,
                    Title = string.IsNullOrWhiteSpace(s.Title) ? "未命名录像" : s.Title,
                    Files = s.Files ?? new List<string>(),
                    StartedAtLocal = s.StartedAt.Kind == DateTimeKind.Utc ? s.StartedAt.ToLocalTime() : s.StartedAt,
                    DurationSeconds = s.DurationSeconds,
                    Width = s.Width,
                    Height = s.Height,
                    Fps = s.Fps,
                    TotalBytes = s.TotalBytes,
                    HasAudio = s.HasAudio,
                    Authorized = s.Authorized,
                    PlanId = s.PlanId,
                    StopReason = s.StopReason,
                    DroppedFrames = s.DroppedFrames,
                    OutputDirectory = dir
                });
            }
            return list.OrderByDescending(v => v.StartedAtLocal).ToList();
        }

        protected string SafeOutputDirectory()
        {
            try
            {
                var d = _outputDirectoryProvider?.Invoke();
                return string.IsNullOrWhiteSpace(d) ? Infrastructure.AppPaths.DefaultOutputDirectory : d;
            }
            catch
            {
                return Infrastructure.AppPaths.DefaultOutputDirectory;
            }
        }

        public virtual LibraryActionResult Delete(VideoItem item)
        {
            if (item == null) return LibraryActionResult.Fail("没有选中录像");
            try
            {
                var dir = item.OutputDirectory ?? SafeOutputDirectory();
                var removed = 0;
                foreach (var f in item.Files ?? new List<string>())
                {
                    var full = Path.Combine(dir, f);
                    if (File.Exists(full)) { File.Delete(full); removed++; }
                }

                var index = JsonIo.Read<SessionIndexDto>(SessionsPath, out _) ?? new SessionIndexDto();
                index.Sessions.RemoveAll(s => string.Equals(s.SessionId, item.SessionId, StringComparison.Ordinal));
                if (!JsonIo.Write(SessionsPath, index, out var code)) LastErrorCode = code;

                return LibraryActionResult.Success(removed == 0 ? "记录已从列表移除（磁盘文件已不存在）" : $"已删除 {removed} 个文件");
            }
            catch (Exception ex)
            {
                Infrastructure.UiLog.Error("Library.Delete", ex);
                return LibraryActionResult.Fail("删除失败：文件可能被占用", ex.Message);
            }
        }

        public virtual LibraryActionResult SetAuthorized(VideoItem item, bool authorize)
            => LibraryActionResult.Fail(
                "授权功能未就绪",
                "Core 尚未提供生成/撤销 auth.json 授权包的接口，本机未写入任何授权文件。");

        public virtual LibraryActionResult OpenFolder(VideoItem item)
        {
            try
            {
                var dir = item?.OutputDirectory ?? SafeOutputDirectory();
                if (!Directory.Exists(dir)) return LibraryActionResult.Fail("目录不存在", dir);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
                return LibraryActionResult.Success();
            }
            catch (Exception ex)
            {
                Infrastructure.UiLog.Error("Library.OpenFolder", ex);
                return LibraryActionResult.Fail("打开目录失败", ex.Message);
            }
        }

        public virtual LibraryActionResult Play(VideoItem item)
        {
            try
            {
                var path = item?.FullPath;
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return LibraryActionResult.Fail("文件不存在", path);
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                return LibraryActionResult.Success();
            }
            catch (Exception ex)
            {
                Infrastructure.UiLog.Error("Library.Play", ex);
                return LibraryActionResult.Fail("无法用默认播放器打开", ex.Message);
            }
        }
    }

    internal sealed class TicketFileDto
    {
        public int SchemaVersion { get; set; } = 1;
        public DateTime? LastSyncAt { get; set; }
        public List<TicketDto> Tickets { get; set; } = new();
    }

    internal sealed class TicketDto
    {
        public string TicketId { get; set; } = Guid.NewGuid().ToString("n");
        public string Subject { get; set; } = "本机咨询";
        public string Category { get; set; } = "other";
        public string Status { get; set; } = "open";
        public string OrderId { get; set; }
        public string DeviceCode { get; set; }
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
        public int? GhIssueNumber { get; set; }
        public List<MessageDto> Messages { get; set; } = new();
    }

    internal sealed class MessageDto
    {
        public string MessageId { get; set; } = Guid.NewGuid().ToString("n");
        public string Role { get; set; } = "user";
        public string Text { get; set; } = string.Empty;
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>工单/聊天草稿：本地 tickets.json（不自动上传）。</summary>
    public sealed class JsonSupportGateway : ISupportGateway
    {
        public string LastErrorCode { get; private set; }

        public IReadOnlyList<ChatMessage> LoadMessages()
        {
            var file = JsonIo.Read<TicketFileDto>(Infrastructure.AppPaths.TicketsFile, out var code);
            LastErrorCode = code;
            if (file?.Tickets == null) return Array.Empty<ChatMessage>();
            return file.Tickets
                .Where(t => t?.Messages != null)
                .SelectMany(t => t.Messages)
                .Where(m => m != null)
                .OrderBy(m => m.CreatedAt)
                .Select(m => new ChatMessage
                {
                    MessageId = m.MessageId,
                    Role = string.IsNullOrWhiteSpace(m.Role) ? "user" : m.Role,
                    Text = m.Text ?? string.Empty,
                    CreatedAtLocal = m.CreatedAt.Kind == DateTimeKind.Utc ? m.CreatedAt.ToLocalTime() : m.CreatedAt
                })
                .ToList();
        }

        public void AppendUserMessage(ChatMessage message)
        {
            if (message == null) return;
            try
            {
                var file = JsonIo.Read<TicketFileDto>(Infrastructure.AppPaths.TicketsFile, out _) ?? new TicketFileDto();
                var ticket = file.Tickets.FirstOrDefault(t => string.Equals(t.Status, "open", StringComparison.OrdinalIgnoreCase))
                             ?? new TicketDto { Subject = "本机咨询", Category = "other" };
                if (!file.Tickets.Contains(ticket)) file.Tickets.Add(ticket);
                ticket.Messages.Add(new MessageDto
                {
                    MessageId = message.MessageId,
                    Role = message.IsUser ? "user" : "admin",
                    Text = message.Text,
                    CreatedAt = message.CreatedAtLocal.ToUniversalTime()
                });
                ticket.UpdatedAt = DateTime.UtcNow;
                file.LastSyncAt = DateTime.UtcNow;
                if (!JsonIo.Write(Infrastructure.AppPaths.TicketsFile, file, out var code)) LastErrorCode = code;
            }
            catch (Exception ex)
            {
                Infrastructure.UiLog.Error("Support.Append", ex);
                LastErrorCode = "CAPY-DATA-002";
            }
        }
    }
}
