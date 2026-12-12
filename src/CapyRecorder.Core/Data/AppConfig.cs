using CapyRecorder.Core.Compose;

namespace CapyRecorder.Core.Data;

/// <summary>
/// <c>config.json</c>（contracts/data-model.md §3.1）。字段名与文档一字不差；
/// 文档允许"只加字段"，因此本类在末尾追加了水印/摄像头的扩展项、按键限制开关与首次启动/激活日期。
/// </summary>
public sealed class AppConfig
{
    public int SchemaVersion { get; set; } = 1;

    /// <summary>0 = 全部显示器拼接，1..n = 指定显示器。</summary>
    public int MonitorIndex { get; set; } = 1;

    public int Width { get; set; } = 1280;

    public int Height { get; set; } = 720;

    /// <summary>允许 15/20/24/25/30（决定每帧音频字节数）。</summary>
    public int Fps { get; set; } = 30;

    public int JpegQuality { get; set; } = 75;

    public AudioConfig Audio { get; set; } = new();

    public CameraConfig Camera { get; set; } = new();

    public WatermarkConfig Watermark { get; set; } = new();

    public string OutputDirectory { get; set; } = "";

    public long MaxSegmentBytes { get; set; } = 1_800_000_000;

    public string UiLanguage { get; set; } = "zh-CN";

    public string LastOpenTab { get; set; } = "record";

    // ---- 追加字段（data-model.md §1 允许加字段，客户端只写自己认识的字段）----

    /// <summary>按键限制（录制中屏蔽 Win 键/Alt+Tab 等）。</summary>
    public HotkeyGuardConfig Hotkey { get; set; } = new();

    /// <summary>首次启动时间（UTC ISO-8601，带 Z）；为空表示还没写过。</summary>
    public string FirstLaunchAt { get; set; } = "";

    /// <summary>首次激活时间（UTC ISO-8601，带 Z）；授权成功后由 UI 调 ConfigStore.RecordFirstActivation 写入。</summary>
    public string FirstActivatedAt { get; set; } = "";

    /// <summary>把配置投影成录制参数（UI 用它拼 RecordingRequest，避免各处重复读字段）。</summary>
    public RecordingSettings ToRecordingSettings() => new(
        MonitorIndex, Width, Height, Fps, JpegQuality, OutputDirectory,
        Audio.SystemAudio, Audio.Microphone, Audio.MicrophoneDeviceIndex,
        Camera.Enabled, Camera.DeviceIndex, Camera.BoxWidth, Camera.BoxHeight, Camera.Corner,
        Camera.MirrorHorizontal, MaxSegmentBytes, Hotkey.Enabled);

    public WatermarkOptions ToWatermarkOptions() => new(Watermark.Enabled, Watermark.Text, Watermark.FontSize, Watermark.Margin)
    {
        ImagePath = Watermark.ImagePath,
        Opacity = Watermark.Opacity,
        Position = Watermark.PositionValue,
        OffsetX = Watermark.OffsetX,
        OffsetY = Watermark.OffsetY,
        Tiled = Watermark.Tiled,
        TileAngle = Watermark.TileAngle,
        FontFamily = Watermark.FontFamily,
        TextColorArgb = Watermark.TextColorArgb,
        DeviceCode = Watermark.DeviceCode
    };

    public CameraOverlayOptions ToCameraOverlayOptions() => new(Camera.Enabled, Camera.BoxWidth, Camera.BoxHeight, Camera.CornerValue)
    {
        UseCustomPosition = Camera.UseCustomPosition,
        CustomX = Camera.CustomX,
        CustomY = Camera.CustomY,
        MirrorHorizontal = Camera.MirrorHorizontal,
        Margin = Camera.Margin
    };

    public static AppConfig CreateDefault()
    {
        var cfg = new AppConfig
        {
            OutputDirectory = AppPaths.DefaultOutputDirectory
        };
        return cfg;
    }
}

/// <summary>音频设置（data-model.md §3.1）。</summary>
public sealed class AudioConfig
{
    public bool SystemAudio { get; set; } = true;
    public bool Microphone { get; set; } = true;
    public int MicrophoneDeviceIndex { get; set; }
    public int SampleRate { get; set; } = 48000;
    public bool PreferNativeRate { get; set; }
}

/// <summary>摄像头设置（data-model.md §3.1 + 追加项）。</summary>
public sealed class CameraConfig
{
    public bool Enabled { get; set; }
    public int DeviceIndex { get; set; }
    public int BoxWidth { get; set; } = 320;
    public int BoxHeight { get; set; } = 180;

    /// <summary>topLeft / topRight / bottomLeft / bottomRight。</summary>
    public string Corner { get; set; } = "bottomRight";

    public bool MirrorHorizontal { get; set; } = true;
    public bool UseCustomPosition { get; set; }
    public int CustomX { get; set; }
    public int CustomY { get; set; }
    public int Margin { get; set; } = 16;

    public OverlayCorner CornerValue => Corner?.ToLowerInvariant() switch
    {
        "topleft" => OverlayCorner.TopLeft,
        "topright" => OverlayCorner.TopRight,
        "bottomleft" => OverlayCorner.BottomLeft,
        _ => OverlayCorner.BottomRight
    };
}

/// <summary>水印设置（data-model.md §3.1 + 追加项）。</summary>
public sealed class WatermarkConfig
{
    public bool Enabled { get; set; } = true;
    public string Text { get; set; } = "CapyRecorder {yyyy-MM-dd HH:mm}";
    public int FontSize { get; set; } = 18;
    public int Margin { get; set; } = 16;

    // ---- 追加项 ----
    public string ImagePath { get; set; } = "";
    public int Opacity { get; set; } = 200;

    /// <summary>topLeft/topRight/bottomLeft/bottomRight/custom。</summary>
    public string Position { get; set; } = "bottomRight";

    public int OffsetX { get; set; }
    public int OffsetY { get; set; }
    public bool Tiled { get; set; }
    public float TileAngle { get; set; } = -25f;
    public string FontFamily { get; set; } = "Microsoft YaHei UI";
    public uint TextColorArgb { get; set; } = 0xFFFFFFFF;
    public string DeviceCode { get; set; } = "";

    public WatermarkPosition PositionValue => Position?.ToLowerInvariant() switch
    {
        "topleft" => WatermarkPosition.TopLeft,
        "topright" => WatermarkPosition.TopRight,
        "bottomleft" => WatermarkPosition.BottomLeft,
        "custom" => WatermarkPosition.Custom,
        _ => WatermarkPosition.BottomRight
    };
}

/// <summary>按键限制开关（lead 追加需求；对应 Core.Interop.HotkeyGuard）。</summary>
public sealed class HotkeyGuardConfig
{
    public bool Enabled { get; set; }

    public bool BlockWinKey { get; set; } = true;

    /// <summary>Win+D/E/R 等由"屏蔽 Win 键本身"实现；该项可单独关掉屏蔽。</summary>
    public bool BlockWinShortcuts { get; set; } = true;

    public bool BlockCtrlEsc { get; set; } = true;
    public bool BlockAltTab { get; set; } = true;
    public bool BlockAltF4 { get; set; } = true;
    public bool BlockCtrlShiftEsc { get; set; } = true;
}

/// <summary>
/// 录制参数投影（由 <see cref="AppConfig.ToRecordingSettings"/> 生成）。
/// UI 把它映射成 <c>RecordingRequest</c>；放在 Data 里是为了让"读配置"与"开录"之间只有一次转换。
/// </summary>
public sealed record RecordingSettings(
    int MonitorIndex, int Width, int Height, int Fps, int JpegQuality, string OutputDirectory,
    bool WantSystemAudio, bool WantMicrophone, int MicrophoneDeviceIndex,
    bool CameraEnabled, int CameraDeviceIndex, int CameraBoxWidth, int CameraBoxHeight, string CameraCorner,
    bool CameraMirror, long MaxSegmentBytes, bool HotkeyGuardEnabled);
