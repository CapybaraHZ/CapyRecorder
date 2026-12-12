namespace CapyRecorder.ContractTests;

/// <summary>极简测试框架：控制台输出 + 退出码，不引入 xunit（architecture.md §3 的约定）。</summary>
public sealed class TestRun
{
    private readonly List<string> _failures = new();

    public int Passed { get; private set; }

    public int Failed { get; private set; }

    public int Warned { get; private set; }

    public IReadOnlyList<string> Failures => _failures;

    public void Section(string title)
    {
        Console.WriteLine();
        Console.WriteLine($"==== {title} ====");
    }

    public void Check(bool ok, string name, string detail = null)
    {
        if (ok)
        {
            Passed++;
            Console.WriteLine($"  PASS  {name}{(string.IsNullOrEmpty(detail) ? "" : "  · " + detail)}");
        }
        else
        {
            Failed++;
            string message = $"  FAIL  {name}{(string.IsNullOrEmpty(detail) ? "" : "  · " + detail)}";
            Console.WriteLine(message);
            _failures.Add(name + (string.IsNullOrEmpty(detail) ? "" : " | " + detail));
        }
    }

    public void Warn(string name, string detail = null)
    {
        Warned++;
        Console.WriteLine($"  WARN  {name}{(string.IsNullOrEmpty(detail) ? "" : "  · " + detail)}");
    }

    public void Info(string text) => Console.WriteLine("        " + text);

    /// <summary>逐字符比对，失败时打印第一个不同的下标（激活码测试的硬要求）。</summary>
    public void CheckCharByChar(bool ok, string name, string expected, string actual)
    {
        Check(ok, name, ok ? $"逐字符一致（{expected.Length} 字符）: {actual}" : $"期望 {expected} 实得 {actual}");

        if (ok) return;

        int len = Math.Min(expected.Length, actual.Length);
        for (int i = 0; i < len; i++)
        {
            if (expected[i] != actual[i])
            {
                Info($"第 {i} 位不同：期望 '{expected[i]}'，实得 '{actual[i]}'");
                return;
            }
        }

        Info($"长度不同：期望 {expected.Length}，实得 {actual.Length}");
    }

    public void Summary()
    {
        Console.WriteLine();
        Console.WriteLine($"==== 汇总 ====  PASS {Passed} / FAIL {Failed} / WARN {Warned}");
        if (Failed > 0)
        {
            Console.WriteLine("失败项：");
            foreach (var f in _failures) Console.WriteLine("  - " + f);
        }
    }
}
