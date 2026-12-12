using System.IO;
using System.Text;

namespace CapyRecorder.Core.Data;

/// <summary>
/// 原子写：先写 <c>.tmp</c>，再 <see cref="File.Replace(string,string,string)"/>（保留 <c>.bak</c>），
/// 禁止直接覆盖目标文件——否则进程被强杀时 JSON 会半截（architecture.md §4.9）。
/// </summary>
public static class AtomicFile
{
    public static void WriteAllBytes(string path, byte[] data)
    {
        string dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        string tmp = path + ".tmp";
        string bak = path + ".bak";

        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(data, 0, data.Length);
            fs.Flush(true);   // 落盘到设备，避免"断电后 0 字节"
        }

        if (File.Exists(path))
        {
            try
            {
                File.Replace(tmp, path, bak, ignoreMetadataErrors: true);
                return;
            }
            catch (IOException)
            {
                // 某些网络盘/FAT 不支持 Replace：退化为"备份 + 覆盖"
            }
            catch (PlatformNotSupportedException)
            {
                // 同上
            }

            try { File.Copy(path, bak, overwrite: true); } catch { }
            File.Delete(path);
        }

        File.Move(tmp, path);
    }

    public static void WriteAllText(string path, string text) => WriteAllBytes(path, Encoding.UTF8.GetBytes(text));

    /// <summary>读取文本；不存在或读失败返回 null（不抛）。</summary>
    public static string TryReadAllText(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
        }
        catch
        {
            return null;
        }
    }
}
