using System.Text.Json;
using System.Text.Json.Serialization;

namespace CapyRecorder.Core.Data;

/// <summary>JSON 存储。损坏文件回默认值并置 <see cref="LastErrorCode"/>（CAPY-DATA-001），不抛异常。</summary>
public interface IJsonStore<T> where T : class
{
    T LoadOrDefault();

    void Save(T value);

    string LastErrorCode { get; }
}

/// <summary>
/// JSON 存储基类：统一序列化选项（camelCase、忽略未知字段、缩进）与"坏文件回默认值"。
/// </summary>
public abstract class JsonStoreBase<T> : IJsonStore<T> where T : class
{
    public const string ErrorJsonCorrupted = "CAPY-DATA-001";

    protected JsonStoreBase(string path)
    {
        Path0 = path;
    }

    protected string Path0 { get; }

    public string LastErrorCode { get; protected set; }

    /// <summary>序列化选项（data-model.md §1：camelCase、忽略未知字段）。</summary>
    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    protected abstract T CreateDefault();

    public T LoadOrDefault()
    {
        LastErrorCode = null;

        string text = AtomicFile.TryReadAllText(Path0);
        if (text == null) return CreateDefault();   // 首次运行：正常路径，不算错误

        if (TryParse(text, out T value)) return value;

        // 主文件坏了：先试 .bak，仍失败再回默认值（并保留现场供诊断）
        string backup = AtomicFile.TryReadAllText(Path0 + ".bak");
        if (backup != null && TryParse(backup, out T fromBackup))
        {
            LastErrorCode = ErrorJsonCorrupted;
            return fromBackup;
        }

        LastErrorCode = ErrorJsonCorrupted;
        return CreateDefault();
    }

    private bool TryParse(string text, out T value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        try
        {
            value = JsonSerializer.Deserialize<T>(text, JsonOptions);
            return value != null;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }

    public void Save(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        string json = JsonSerializer.Serialize(value, JsonOptions);
        AtomicFile.WriteAllText(Path0, json);
    }
}
