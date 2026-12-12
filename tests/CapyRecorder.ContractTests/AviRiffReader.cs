using System.IO;
using System.Text;

namespace CapyRecorder.ContractTests;

/// <summary>单条流的头信息，从 AVI 的 strh/strf 解析。</summary>
public sealed class AviStreamInfo
{
    public string ListType = "";      // strl
    public string FccType = "";       // vids / auds
    public string FccHandler = "";    // MJPG / (音频为 1)
    public int Scale;
    public int Rate;
    public int Length;
    public int SampleSize;

    // 视频 strf（BITMAPINFOHEADER）
    public string BiCompression = "";
    public int BiWidth;
    public int BiHeight;
    public short BiBitCount;

    // 音频 strf（WAVEFORMATEX）
    public int FormatTag = -1;
    public int Channels = -1;
    public int SamplesPerSec = -1;
    public int AvgBytesPerSec = -1;
    public int BlockAlign = -1;
    public int BitsPerSample = -1;
}

public sealed class AviFileInfo
{
    public string RiffId = "";
    public long RiffSize;
    public string FormType = "";

    public int MicroSecPerFrame;
    public int Flags;
    public int TotalFrames;
    public int Streams;
    public int SuggestedBufferSize;
    public int Width;
    public int Height;

    public List<AviStreamInfo> StreamInfos { get; } = new();
    public List<string> MoviChunkIds { get; } = new();
    public long MoviSize;
    public int Idx1Entries = -1;
    public bool HasIdx1;
    public long FileSize;
    public List<string> TopLevelChunks { get; } = new();

    public bool HasVideo => StreamInfos.Exists(s => s.FccType == "vids");
    public bool HasAudio => StreamInfos.Exists(s => s.FccType == "auds");
}

/// <summary>
/// 自写 RIFF/AVI 解析器（architecture.md §6.5 要求"用自写解析器读回并断言"，不复用 SharpAvi 的读端）。
/// 只读必要结构：RIFF/AVI 头、avih、strl（strh+strf）、movi 子块顺序、idx1 项数。
/// </summary>
public static class AviRiffReader
{
    public static AviFileInfo ParseFile(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        var info = new AviFileInfo { FileSize = data.Length };
        ParseInto(data, info);
        return info;
    }

    private static void ParseInto(byte[] data, AviFileInfo info)
    {
        if (data.Length < 12) throw new InvalidDataException("文件小于 RIFF 头");

        info.RiffId = Ascii(data, 0, 4);
        info.RiffSize = Le32(data, 4);
        info.FormType = Ascii(data, 8, 4);

        int pos = 12;
        while (pos + 8 <= data.Length)
        {
            string id = Ascii(data, pos, 4);
            int size = Le32(data, pos + 4);
            int body = pos + 8;
            if (size < 0 || body + size > data.Length) size = Math.Max(0, data.Length - body);

            info.TopLevelChunks.Add(id);

            switch (id)
            {
                case "LIST":
                {
                    string listType = Ascii(data, body, 4);
                    if (listType == "hdrl") ParseHdrl(data, body + 4, size - 4, info);
                    else if (listType == "movi") ParseMovi(data, body + 4, size - 4, info);
                    break;
                }
                case "idx1":
                    info.HasIdx1 = true;
                    info.Idx1Entries = size / 16;
                    break;
                case "avih":
                    ParseAvih(data, body, info);
                    break;
            }

            pos = body + size + (size & 1);
        }
    }

    private static void ParseHdrl(byte[] data, int start, int length, AviFileInfo info)
    {
        int pos = start;
        int end = Math.Min(data.Length, start + length);
        while (pos + 8 <= end)
        {
            string id = Ascii(data, pos, 4);
            int size = Le32(data, pos + 4);
            int body = pos + 8;

            if (id == "avih") ParseAvih(data, body, info);
            else if (id == "LIST" && Ascii(data, body, 4) == "strl")
            {
                var stream = new AviStreamInfo { ListType = "strl" };
                ParseStrl(data, body + 4, size - 4, stream);
                info.StreamInfos.Add(stream);
            }

            pos = body + size + (size & 1);
        }
    }

    private static void ParseStrl(byte[] data, int start, int length, AviStreamInfo stream)
    {
        int pos = start;
        int end = Math.Min(data.Length, start + length);
        while (pos + 8 <= end)
        {
            string id = Ascii(data, pos, 4);
            int size = Le32(data, pos + 4);
            int body = pos + 8;

            if (id == "strh")
            {
                stream.FccType = Ascii(data, body, 4);
                stream.FccHandler = Ascii(data, body + 4, 4);
                stream.Scale = Le32(data, body + 20);
                stream.Rate = Le32(data, body + 24);
                stream.Length = Le32(data, body + 32);
                stream.SampleSize = Le32(data, body + 44);
            }
            else if (id == "strf")
            {
                if (stream.FccType == "vids")
                {
                    stream.BiWidth = Le32(data, body + 4);
                    stream.BiHeight = Le32(data, body + 8);
                    stream.BiBitCount = Le16(data, body + 14);
                    stream.BiCompression = Ascii(data, body + 16, 4);
                }
                else if (stream.FccType == "auds")
                {
                    stream.FormatTag = Le16(data, body);
                    stream.Channels = Le16(data, body + 2);
                    stream.SamplesPerSec = Le32(data, body + 4);
                    stream.AvgBytesPerSec = Le32(data, body + 8);
                    stream.BlockAlign = Le16(data, body + 12);
                    stream.BitsPerSample = Le16(data, body + 14);
                }
            }

            pos = body + size + (size & 1);
        }
    }

    private static void ParseMovi(byte[] data, int start, int length, AviFileInfo info)
    {
        int pos = start;
        int end = Math.Min(data.Length, start + length);
        info.MoviSize = length;
        while (pos + 8 <= end)
        {
            string id = Ascii(data, pos, 4);
            int size = Le32(data, pos + 4);
            int body = pos + 8;
            info.MoviChunkIds.Add(id);
            pos = body + size + (size & 1);
        }
    }

    private static void ParseAvih(byte[] data, int body, AviFileInfo info)
    {
        info.MicroSecPerFrame = Le32(data, body);
        info.Flags = Le32(data, body + 12);
        info.TotalFrames = Le32(data, body + 16);
        info.Streams = Le32(data, body + 24);
        info.SuggestedBufferSize = Le32(data, body + 28);
        info.Width = Le32(data, body + 32);
        info.Height = Le32(data, body + 36);
    }

    private static string Ascii(byte[] data, int offset, int count)
    {
        if (offset + count > data.Length) return "";
        return Encoding.ASCII.GetString(data, offset, count);
    }

    private static int Le32(byte[] data, int offset)
    {
        if (offset + 4 > data.Length) return 0;
        return data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24);
    }

    private static short Le16(byte[] data, int offset)
    {
        if (offset + 2 > data.Length) return 0;
        return (short)(data[offset] | (data[offset + 1] << 8));
    }
}
