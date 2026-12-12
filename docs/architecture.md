# CapyRecorder 架构说明

版本 v1.0 · 目标运行时 .NET 10 (10.0.402) · 产品名 CapyRecorder
配套契约：[../contracts/activation.md](../contracts/activation.md)、[../contracts/data-model.md](../contracts/data-model.md)

本文所有结论按以下等级标注，全文遵守同一分类，不混用：

| 等级 | 含义 | 本文中的例子 |
|---|---|---|
| 实测 | 本机已运行并核对输出 | .NET SDK 10.0.402；NAudio 2.2.1 还原并可抓 loopback；OpenCvSharp4 4.10.0.20240616 打开摄像头 idx0；SharpAvi 2.0.1 spike 产出 833 038 字节 AVI |
| 决定 | 本轮确定、可直接实现 | AVI（MJPG+PCM）用 SharpAvi 封装为基线；48000 Hz 输出；每视频帧固定样本数（48k/30fps = 1600 样本 = 6400 字节） |
| 建议 | 有替代方案，非硬约束 | 水印 1 Hz 缓存、自动降档规则 |
| 未知 | 本轮材料未提供，需实测确认 | 1280×720/30 在最低配机器上的持续 CPU 占用（1080p/30 已有实测：单帧合成+编码 ≈199 ms）；Pages 自定义域名是否启用 |

---

## 1. 结论摘要

| # | 决策 | 内容 | 主要理由 | 失效条件 / 退路 |
|---|---|---|---|---|
| D1 | 抓屏 | GDI `BitBlt` + `CreateDIBSection`，贯穿 32bpp `BI_RGB`、`biHeight` 取负 | 参考实现已验证、零依赖、无需 DWM/WinRT 授权 | DXGI 抓屏可降至 0 CPU 拷贝，但引入设备/适配器枚举与独占全屏处理；本项目帧率不高，不需要 |
| D2 | 缩放/合成 | 自写软件合成（`WriteableBitmap` 直接字节运算 + 水印层 1 Hz 缓存） | 避免 `RenderTargetBitmap` 每帧 GPU 回读 | 若合成预算超 8 ms/帧（720p 输出），把水印层刷新间隔从 1 s 放宽到 5 s（只影响时间戳显示的实时性，不影响录制正确性） |
| D3 | 编码 | WIC `JpegBitmapEncoder`（`BitmapFrame.Create` + `QualityLevel`）；**默认档位 1280×720 / 30 fps / 质量 75**，1080p/30 为可选手动档 | 复用 ScreenCast `JpegEncoder.cs`；无第三方编解码器；本机实测 1080p 单帧合成+编码 ≈199 ms（30 fps 预算 33 ms，折算 ≈5 fps），故默认不押 1080p | 默认值**只来自** `config.json` 的 `quality`（首启写入 `width=1280,height=720,fps=30,jpegQuality=75`），代码里不硬编码档位；复测达标后把首启默认值改回 1080p 即可，不动代码与契约；单帧编码 > 20 ms 时降质量或降 fps（仅分段边界生效） |
| D4 | 容器 | **AVI（MJPG 视频 + PCM 音频），用 SharpAvi 2.0.1 封装**（`FramesPerSecond` + `EmitIndex1` + `AddVideoStream(Bpp24).Codec = MotionJpeg` + `AddAudioStream`） | 主理人已实测该组合可写出带音轨 AVI（3 秒 640×360@25 + 44.1k → 833 KB，RIFF/AVI 头正确），WMP/PotPlayer/VLC 可直接播放；**不依赖 FFmpeg**；索引由库负责，免去自写 `idx1` 风险 | 若需要 >4 GB 单文件或非 4:4:4/非整数帧率等特殊控制 → 自写 RIFF muxer（本文件 §6.1–§6.5 保留了完整结构定义，可随时接管）；SharpAvi 是 net45 程序集，需 `NoWarn NU1701` |
| D5 | 音频 | NAudio 2.2.1：`WasapiLoopbackCapture`（系统声）+ `WasapiCapture`（麦克风，失败回落 `WaveInEvent`）→ 混音 → 统一 48000 Hz / 2ch / 16-bit | 实测本机 loopback 为 44100 Hz/2ch/float32；统一到 48000 使 15/20/24/25/30 fps 每帧样本数均为整数 | 若某设备不支持 48k 输出 → 允许"原生 44100 直通"策略（30/25/20/15 fps 时 44100 同样整除，见 §7.2） |
| D6 | 摄像头 | OpenCvSharp4 4.10.0.20240616 + `runtime.win`，后端顺序 DSHOW → MSMF → 默认 | 实测 idx0 打开成功并读出 640×480 帧；DSHOW 对 USB 摄像头兼容最好 | 打开失败/无设备 → `NullCameraSource`，录制继续、不画中画（§7.1） |
| D7 | 同步 | 固定帧率 30/24/15 + 音频按帧对齐切块整字节写入 | AVI 时间轴由 `dwRate/dwScale` 决定；每帧固定音频字节数即可零漂移 | 切块余数非零时（如 44100@24fps）用余数结转（§5.3） |
| D8 | 激活 | HMAC-SHA256 载荷式激活码，25 字符 Crockford Base32（5×5），载荷 = `version|planId` + **绝对到期日**（`2000-01-01` 起的天数，永久写 `0xFFFF`）+ 设备标签 4 字节 + 期次；**到期日写在码里，客户端只读不推算** | 离线可验、一机一码、套餐与到期日被 MAC 覆盖、同参数同输出（AC-20）；续费顺延在**管理端生成时**算（`max(已有到期日, 今天) + 30`） | 密钥泄露 → 用载荷 `version` 位升版并双密钥并存过渡（`contracts/activation.md` §7）；"码生成后 N 天作废"本格式不支持，需升 version |
| D9 | 本地数据 | `%LOCALAPPDATA%\CapyRecorder\` 下 4 个 JSON，原子写 + HMAC 防篡改（license.json） | 无服务端条件下最小可行 | 用户删目录 → 授权需重激活（设计如此） |
| D10 | Web 通道 | 静态站 + localStorage + 可选 GitHub REST(PAT) + JSON 导入导出；客户端只生成带参 URL/二维码，不写 GitHub | 无服务端事实，必须诚实 | PAT 过期/权限不足 → 导入导出兜底 |
| D11 | 密钥位置 | 客户端内置 MAC 密钥；明示为"防误用/防搬运"，非强 DRM | 无服务端即无法做真授权 | 需要强 DRM 时改为在线校验 + 名单文件（`contracts/activation.md` §7 迁移路径） |
| D12 | 登录门控 | 启动进登录页，默认口令 `Capybara`；校验 = `HEXUPPER(SHA256(UTF8(salt + password)))`（`sha256-salt-prefix`），配置读 `web/data/site.json` 的 `admin` 对象（`passwordVersion/passwordAlgo/passwordSalt/passwordHash`），失败回退内置值并提示离线；管理端共用同一口令、会话 8 小时 | PM F-01/F-21/F-29/AC-03/AC-34 的基线形态，无需服务端 | 拉取与缓存都留退路（`data-model.md` §3.7/§8.1）；纯前端校验可被绕过（PM R-2 已承认） |
| D13 | 按键限制 | 用户态 `WH_KEYBOARD_LL` 低级键盘钩子，逐项开关，紧急恢复 `Ctrl+Alt+Shift+F12` 固定开启 | PM F-12 要求"逐项屏蔽 + 紧急恢复"，用户态钩子即可覆盖所列按键 | Ctrl+Alt+Del 走安全桌面无法拦截（PM R-8）；钩子安装失败 → 提示并继续录制，不阻断 |
| D14 | 抓取模式 | `fullscreen`/`monitor`/`window`/`region` 四模式；`window` 用 `GetWindowDC + PrintWindow(PW_RENDERFULLCONTENT)`，失败自动降级为"该窗口所在显示器整屏" | PM F-05 要求全屏/窗口/区域 | 独占全屏/DirectX 游戏窗口可能抓到黑帧 → 检测到全黑帧后提示用户改用整屏模式 |
| D15 | 授权包 | 每条录像目录内写 `auth.{sessionId前6位}.json`（设备后四位/文件名/大小/授权时间），用户手动发给客服 | PM F-16/F-17：默认看不到用户视频，必须由用户显式生成文件 | 撤销只删本机文件，副本不可召回（PM R-6），已在 UI 文案写明 |
| D16 | 显示名称 | `yyyy-MM-dd-XXXX` = 使用日期 + 设备码后四位；工单/台账/授权包/列表一律只用它 | PM F-19/AC-25：避免完整设备码外泄 | 未激活时使用日期取首次启动日，激活后自动变为首次激活日（口径见 `data-model.md` §3.6） |

---

## 2. 约束与实测环境

**实测（本机）**
- `dotnet --version` → `10.0.402`；NuGet 还原正常。
- 本机存在 `HTTP_PROXY`：**所有 `HttpClient` 必须 `UseProxy = false`**（本项目客户端只在"打开浏览器"和"可选检查更新"时联网，统一封装在 `HttpClientFactory` 中）。
- `~/.nuget/packages` 已缓存：`naudio{,.core,.wasapi,.winmm} 2.2.1`、`opencvsharp4 4.10.0.20240616`、`opencvsharp4.runtime.win 4.10.0.20240616`、`system.management 10.0.0`、`microsoft.web.webview2 1.0.3179.45`、`sharpavi 2.0.1`。
- `_spike/MediaSpike` 运行结果：`loop.wav` 头部 `fmtTag=3( float) ch=2 rate=44100 bits=32`，2 秒 → 695 074 字节；`cam0.jpg` 640×480，19 426 字节（DSHOW idx0 成功出帧）。
- `_spike/AviSpike`（SharpAvi 2.0.1）写出 `spike.avi` 833 038 字节（MJPG + PCM 交错，RIFF/AVI 头正确）。**本轮定为生产主封装**（D4），API 见 §6.0。

**不假设**
- 无 FFmpeg 可执行文件；不调用外部进程转码。
- 无云数据库、无自建后端；GitHub Pages 仅静态托管。
- 不假设摄像头/麦克风存在；不假设显示器数量为 1。

**输入材料**：`docs/requirements.md`（PM 基线 v1.0，含 §8 待确认项，本节与本文件的冲突处置见 §14）。

---

## 3. 项目结构与文件所有权

```
CapyRecorder/
├─ CapyRecorder.slnx
├─ Directory.Build.props
├─ docs/architecture.md              # 本文件（架构师）
├─ contracts/activation.md           # 共享契约（架构师，双方只读）
├─ contracts/data-model.md           # 共享契约（架构师，双方只读）
├─ src/
│  ├─ CapyRecorder.Core/             # net10.0-windows, UseWPF=true
│  │  ├─ Capture/  Camera/  Compose/  Audio/  Encode/  Mux/  Session/
│  │  ├─ Licensing/  Data/  Auth/  Input/  Export/  Interop/  Diagnostics/
│  └─ CapyRecorder.App/              # WPF 壳：MainWindow、设置、录像库、激活对话框
├─ tests/CapyRecorder.ContractTests/ # 控制台工程，退出码即结果
├─ web/                              # GitHub Pages 站点（含 data/*.json 配置）
├─ tools/                            # 发布/打包/站点校验脚本
└─ packaging/                        # 便携包与安装脚本配置
```

| 路径 | 所有者 | 说明 |
|---|---|---|
| `src/**`、`tests/**`、`CapyRecorder.slnx`、`Directory.Build.props` | **开发者 A** | 唯一可写者 |
| `web/**`、`tools/**`、`packaging/**`、`.github/**`、`README.md` | **开发者 B** | 唯一可写者 |
| `docs/**`、`contracts/**` | 架构师 | A/B 只读；要改契约走 pull request 给架构师 |
| `assets/` | 共享 | 现有 `assets/pay-qr.jpg` 由 B 引入到 `web/assets/` |

**硬规则**：A 不得为了让站点能跑而改 `web/`；B 不得为了让页面显示正确而改 `src/`。跨边界需求写进 `contracts/` 后再实现。

**共同编译设置（`Directory.Build.props`）**

```xml
<Project>
  <PropertyGroup>
    <LangVersion>latest</LangVersion>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>false</TreatWarningsAsErrors>
    <InvariantGlobalization>false</InvariantGlobalization>
    <Deterministic>true</Deterministic>
  </PropertyGroup>
</Project>
```

**TFM 决定**：Core 与 App 均为 `net10.0-windows`（**不**升到 `net10.0-windows10.0.19041.0`）。理由：WIC、GDI、WPF 均已在桌面框架内；摄像头走 OpenCvSharp 不依赖 WinRT 投影，避免引入 `Microsoft.Windows.SDK.NET.Ref` 还原与 TFM 分裂。`CapyRecorder.Core.csproj` 需 `<UseWPF>true</UseWPF>` 以获得 `BitmapSource`/`JpegBitmapEncoder`（测试工程同样在 net10.0-windows 下引用 Core，因而会加载 WPF 程序集，但只调用 `Licensing`/`Data` 的纯计算类型，不建 UI 线程，见 §13）。

**NuGet 清单（版本为已缓存/已验证版本，不得浮动）**

| 包 | 版本 | 用在哪 | 备注 |
|---|---|---|---|
| `NAudio` | 2.2.1 | Core/Audio | 已实测；不要升 3.x（命名空间拆分到 `NAudio.Wasapi`/`NAudio.WinMM`，API 变动） |
| `OpenCvSharp4` | 4.10.0.20240616 | Core/Camera | 已实测打开 idx0 |
| `OpenCvSharp4.runtime.win` | 4.10.0.20240616 | Core/Camera | 必须与上面**完全同版本**，否则 `OpenCvSharpExtern.dll` 加载失败 |
| `System.Management` | 10.0.0 | Core/Licensing | WMI 读主板/CPU 序列号 |
| `SharpAvi` | 2.0.1 | Core/Mux（**生产依赖**） | net45 程序集，.NET 10 可引用；`csproj` 需 `<NoWarn>$(NoWarn);NU1701</NoWarn>`（否则还原告警/警告即错误构建会挂） |
| `System.Drawing.Common` | 9.0.0 | Core/Mux | SharpAvi 的 `Bpp24` 路径依赖 `System.Drawing`；仅在 Windows 使用，可接受 |

`System.Text.Json` 为框架内置，不列包。测试工程不引入 xunit（走控制台退出码，零包风险）。

---

## 4. 模块职责与接口

命名空间根 `CapyRecorder.Core`，子命名空间与目录一一对应。

### 4.1 抓屏 `CapyRecorder.Core.Capture`

```csharp
public sealed record MonitorInfo(int Index, string DeviceName, bool IsPrimary, int X, int Y, int Width, int Height);

/// 所有帧统一 BGRA32、自上而下、Stride = Width*4
public readonly struct FrameBuffer
{
    public int Width { get; init; }
    public int Height { get; init; }
    public int Stride { get; init; }
    public byte[] Bgra { get; init; }
    public long TimestampTicks { get; init; }   // Stopwatch.GetTimestamp()
}

public interface IScreenCapture : IDisposable
{
    IReadOnlyList<MonitorInfo> GetMonitors();
    /// 失败返回 false 并给出错误码（不抛异常，录制循环不允许因抓屏失败而终止）
    bool TryCapture(int monitorIndex, out FrameBuffer frame, out string? errorCode);
    /// 按 PM F-05 的四模式抓取；window/region 失败时按 §4.1 降级并给 CAPY-CAP-003
    bool TryCapture(in CaptureTarget target, out FrameBuffer frame, out string? errorCode);
}
public sealed record CaptureTarget(CaptureMode Mode, int MonitorIndex, string WindowTitle, PixelRect Region);
public enum CaptureMode { Fullscreen, Monitor, Window, Region }
public sealed record PixelRect(int X, int Y, int Width, int Height);
public sealed class GdiScreenCapture : IScreenCapture;
```

降级规则：`window` 模式用 `GetWindowDC(hWnd)` + `PrintWindow(hWnd, hdc, PW_RENDERFULLCONTENT=2)`；取不到窗口文本/句柄时降级为"该窗口所在显示器的整屏"并报 `CAPY-CAP-003`。`region` 与窗口矩形都先做偶数化、虚拟屏裁剪；`Region` 全黑（连续 10 帧方差为 0，典型于独占全屏游戏）→ 提示切整屏模式。

约定：`monitorIndex = 0` 表示整个虚拟桌面（多屏拼接），`1..n` 为 `GetMonitors()` 的 `Index`。失败码：`CAPY-CAP-001`（`GetDC`/`BitBlt` 失败，锁屏或安全桌面）、`CAPY-CAP-002`（显示器拓扑变化后区域越界）。

### 4.2 摄像头 `CapyRecorder.Core.Camera`

```csharp
public interface ICameraSource : IDisposable
{
    bool TryOpen(int deviceIndex, out string? errorCode);   // CAPY-CAM-001
    bool TryGetLatest(out FrameBuffer frame);               // 非阻塞，只返回最新帧（引擎用）
    IReadOnlyList<string> EnumerateDeviceNames();
    /// UI 预览通道（设置页/画中画预览）；为 true 时才开始出帧，避免无谓拷贝
    bool PreviewEnabled { get; set; }
    event EventHandler<FrameBuffer>? PreviewFrame;          // 仅在 PreviewEnabled 时触发（跨线程，UI 需自行 Dispatcher）
}
public sealed class OpenCvCameraSource : ICameraSource;   // 独立线程 Read()
public sealed class NullCameraSource : ICameraSource;     // TryOpen→false, TryGetLatest→false
public static class CameraFactory
{
    /// enabled=false 或打开失败时返回 NullCameraSource，绝不向上抛
    public static ICameraSource Create(bool enabled, int deviceIndex, out string? errorCode);
}
```

### 4.3 合成 `CapyRecorder.Core.Compose`

```csharp
/// text 支持变量 {date} → yyyy-MM-dd、{time} → HH:mm:ss、{device4} → 设备码后四位（PM F-10）
public sealed record WatermarkOptions(bool Enabled, string Text, string FontFamily, int FontSize,
                                      int Margin, OverlayCorner Position, int CustomX, int CustomY, double Opacity);
public sealed record CameraOverlayOptions(bool Enabled, int BoxWidth, int BoxHeight,
                                          OverlayCorner Corner, int CustomX, int CustomY, bool MirrorHorizontal);

public interface IFrameComposer
{
    void Configure(int targetWidth, int targetHeight, WatermarkOptions watermark, CameraOverlayOptions overlay,
                   string deviceLast4);
    /// screen 必须非空；camera 为 null 时跳过画中画。返回的 buffer 可复用（调用方不得跨帧持有）
    FrameBuffer Compose(in FrameBuffer screen, FrameBuffer? camera, DateTime utcNow);
    void InvalidateOverlay();   // 水印文案/设备码变化时调用
}
public sealed class SoftwareFrameComposer : IFrameComposer;
```

实现要点：先按 `targetWidth/Height` 做整数比最近邻+双线性混合缩放（缩放系数固定，可预计算索引表）；画中画按 `BoxWidth/BoxHeight` 覆盖到指定角；水印层渲染成一张同尺寸的 `byte[]` 覆盖层，**仅在文案变化或每秒首帧重绘**，其余帧直接按 alpha 混合。

### 4.4 音频 `CapyRecorder.Core.Audio`

```csharp
public sealed record AudioFormatInfo(int SampleRate, int Channels, int BitsPerSample)
{
    public int BlockAlign => Channels * BitsPerSample / 8;
    public int BytesPerSecond => SampleRate * BlockAlign;
}

public interface IAudioSource : IDisposable
{
    AudioFormatInfo Format { get; }
    bool TryStart(out string? errorCode);   // CAPY-AUD-001 / CAPY-AUD-002
    void Stop();
    event EventHandler<AudioBlock>? DataAvailable;   // 32-bit float 交错，设备原生采样率
}

public sealed class SystemAudioSource : IAudioSource;   // WasapiLoopbackCapture
public sealed class MicrophoneSource : IAudioSource;    // WasapiCapture，失败回落 WaveInEvent

public sealed class AudioMixerPipeline : IDisposable
{
    /// 决定输出格式；至少一路成功才返回 true
    bool TryInitialize(int fps, bool wantSystemAudio, bool wantMicrophone,
                       out AudioFormatInfo outputFormat, out string? warningCode);
    int BytesPerVideoFrame { get; }        // 输出格式下每视频帧应写字节数
    /// 取出恰好一帧的 PCM16（不足时补静音并计入 underrun 计数）
    void PumpFrame(Span<byte> destination);
    long UnderrunFrames { get; }
    long OverrunDrops { get; }
}
```

### 4.5 编码 `CapyRecorder.Core.Encode`

```csharp
public interface IVideoEncoder { byte[] Encode(FrameBuffer frame, int quality); }
public sealed class WicMjpegEncoder : IVideoEncoder;   // 内部 BitmapSource.Create + JpegBitmapEncoder
```

`Encode` 内做 §6.4 的 `AVI1` 标记改写，返回已可直接进 muxer 的 JPEG 字节。

### 4.6 容器 `CapyRecorder.Core.Mux`

```csharp
public sealed record AviMuxOptions(
    int Width, int Height, int Fps, AudioFormatInfo? Audio,
    long MaxSegmentBytes = 1_800_000_000);

public sealed class AviMuxer : IDisposable          // 内部封装 SharpAvi 的 AviWriter（§6.0）
{
    public AviMuxer(string path, AviMuxOptions options);   // 路径必须可 seek，否则 CAPY-MUX-002
    public void WriteVideoFrame(ReadOnlySpan<byte> jpeg);   // → video.WriteFrame(true, ...)
    public void WriteAudioBlock(ReadOnlySpan<byte> pcm16);  // → audio.WriteBlock(...)；长度见上
    public bool NeedsRollover { get; }                      // FilePosition >= MaxSegmentBytes
    public AviMuxStats Complete();                          // Close() 一次：库回填 RIFF/avih/strh/idx1
}
public sealed record AviMuxStats(long TotalVideoFrames, long TotalAudioBytes, long FileBytes, int IndexEntries);
```

`Complete()` 幂等保护：第二次调用返回同一 `AviMuxStats` 而不重复 `Close()`；内部用 `_closed` 标记（对应 §12 幂等 4）。
```

### 4.7 会话 `CapyRecorder.Core.Session`

```csharp
public sealed record RecordingRequest(
    CaptureTarget Target, int TargetWidth, int TargetHeight, int Fps, int JpegQuality,
    string OutputDirectory, bool WantSystemAudio, bool WantMicrophone, int CameraDeviceIndex,
    WatermarkOptions Watermark, CameraOverlayOptions Overlay, Entitlement Entitlement);

public sealed record RecordingResult(
    string SessionId, IReadOnlyList<string> Files, TimeSpan Duration,
    long TotalBytes, StopReason Reason, RecordingStats Stats, string? ErrorCode);

public enum StopReason { UserStop, LicenseRequired, SegmentRollover, CaptureFatal, AudioFatal, DiskFull, AppExit }

public sealed class RecordingEngine : IAsyncDisposable
{
    RecordingState State { get; }                                  // Idle/Starting/Recording/Paused/Stopping
    Task<RecordingResult> StartAsync(RecordingRequest request, CancellationToken ct);
    Task PauseAsync();                                             // 暂停：停止写帧并冻结 frameIndex（PM F-24）
    Task ResumeAsync();                                            // 恢复：把计时起点后移暂停时长
    Task<RecordingResult> StopAsync(StopReason reason);
    event EventHandler<RecordingStats>? StatsChanged;              // 1 Hz
    event EventHandler<EngineError>? Error;
    event EventHandler<RecordingState>? StateChanged;
}
public sealed record RecordingStats(int Fps, double CpuPercent, long DroppedFrames, long WrittenBytes, TimeSpan Elapsed);
```

### 4.8 授权 `CapyRecorder.Core.Licensing`

```csharp
public enum LicenseStatus { Unlicensed, Active, Expired, Tampered, InvalidCode }

/// PM §2：未激活（S1）/ 已过期（S3）一律禁止开始录制；无试用、无降规格录制
public sealed record Entitlement(
    LicenseStatus Status, int PlanId, DateOnly? Expiry, bool IsPerpetual,
    bool CanRecord, int? DaysRemaining, string DisplayName, string? ReasonCode);

public interface ILicenseService
{
    Entitlement Current { get; }
    LicenseActivationResult Activate(string inputCode);   // 幂等，见 §12
    bool Reload();                                        // 启动与每次开始录制前调用
    event EventHandler<Entitlement>? EntitlementChanged;   // 激活成功/到期/篡改被发现时触发，UI 直接刷状态
}
public static class DeviceCodeComputer
{
    public static string Compute();                                        // 读注册表 + WMI
    public static string ComputeFrom(string machineGuid, string boardSerial, string cpuId); // 测试用
    public static string NormalizeComponent(string? raw);
}
public static class ActivationCodec   // 细节见 contracts/activation.md
{
    /// expiry = null 表示永久（载荷写 0xFFFF）；planId 生成端只允许 1/2
    public static string Create(ReadOnlySpan<byte> key, string deviceCode, byte planId,
                                DateOnly? expiry, byte seq = 0);
    /// today 由调用方传入（UTC 日期，便于测试）；lastSeq = 本机已存同套餐期次，无则 -1
    public static ActivationVerifyResult Verify(string code, string deviceCode, DateOnly today,
                                                int lastSeq, ReadOnlySpan<byte> key);
}
public sealed record ActivationVerifyResult(
    LicenseStatus Status, string? ErrorCode, byte PlanId, DateOnly? Expiry, bool IsPerpetual, byte Seq, uint DeviceTag);
public sealed record LicenseActivationResult(LicenseStatus Status, string? ErrorCode, bool AlreadyActive, DateOnly? Expiry);
```

### 4.9 数据 `CapyRecorder.Core.Data`

```csharp
public interface IJsonStore<T> where T : class
{
    T LoadOrDefault();          // 文件缺失/损坏 → 返回默认值并置 LastErrorCode
    void Save(T value);         // 原子写：临时文件 + File.Replace
    string? LastErrorCode { get; }
}
public sealed class ConfigStore : IJsonStore<AppConfig>;
public sealed class SessionStore : IJsonStore<SessionIndex>;
public sealed class TicketStore : IJsonStore<TicketFile>;
public sealed class LicenseStore;   // 额外做 HMAC 校验，见 data-model.md §3.2 与 §5
public static class AtomicFile   // WriteAllBytes(temp) → File.Replace(temp, target, backup)
```

字段与示例见 `contracts/data-model.md`；本文只约定**写盘规则**：所有 `Save` 走「写 `.tmp` → `File.Replace`，保留 `.bak` 一份」，禁止直接覆盖目标文件（避免半截 JSON）。

### 4.10 登录 `CapyRecorder.Core.Auth`（PM F-01 / F-21）

```csharp
public sealed record PasswordConfig(int SchemaVersion, int PasswordVersion, string PasswordAlgo,
                                    string PasswordSalt, string PasswordHash, string UpdatedAt);

public interface IAuthService
{
    bool IsAuthenticated { get; }
    event EventHandler<bool>? AuthStateChanged;         // 登录/登出，UI 切换 S0 ↔ S1
    /// 校验密码；成功记入内存态，不落盘明文
    Task<AuthResult> SignInAsync(string password, CancellationToken ct);
    void SignOut();
    /// 拉取远端配置（失败返回 false 并保持现用配置），见 data-model §8.1
    Task<ConfigRefreshResult> RefreshConfigAsync(CancellationToken ct);
    int AppliedConfigVersion { get; }
}
public sealed class AuthService : IAuthService;
public sealed record AuthResult(bool Success, string? ErrorCode, int AppliedConfigVersion);
public sealed record ConfigRefreshResult(bool Updated, string? ErrorCode, int Version);
```

实现约定：
- 校验 = `HEXUPPER(SHA256(UTF8(passwordSalt + password)))` 与 `passwordHash` 做**定长**十六进制比较（`CryptographicOperations.FixedTimeEquals`）。算法只支持 `sha256-salt-prefix`，`passwordAlgo` 取其它值视为配置无效。
- 内置默认（`appliedConfigVersion = 0`）：口令 `Capybara` / `passwordSalt = "c1a9f0d34b7e5628"` / `passwordHash = 3160A4B5D2C8B5A89476AF7EF30FD40EDE3D47A64DB1DC735A16DDA8BAA53CBD`（已核对命中，见 `data-model.md` §8.1；两端同一常量，测试项目直接断言）。
- 远端用 `HttpClient`（**`UseProxy = false`**、5 秒超时、ETag 缓存到 `auth-cache.json`）；`passwordHash` 不是 64 hex 或 `passwordSalt` 为空 → 拒绝该配置，继续用现用值。失败 → 内置版本，UI 明示"离线，使用内置口令"（AC-03）。
- 慢哈希（更抗暴力破解的 KDF）本期**不实现、不保留任何常量**；将来要换必须同时改两端并升 `passwordVersion`（`data-model.md` §8.1 备注）。
- `SignOut` 只清内存态并回登录页；**不**删除授权文件（PM S4 禁止录制中退出登录）。
- 不设失败次数锁定（PM Q-08 基线）。

### 4.11 按键限制 `CapyRecorder.Core.Input`（PM F-12）

```csharp
public sealed record KeyboardGuardOptions(bool Enabled, bool BlockWinKey, bool BlockWinCombos,
    bool BlockCtrlEsc, bool BlockAltTab, bool BlockAltF4, bool BlockTaskManager);

public interface IKeyboardGuard : IDisposable
{
    bool TryInstall(KeyboardGuardOptions options, out string? errorCode);  // CAPY-KBD-001
    void Suspend();      // 紧急恢复快捷键触发后解除全部屏蔽
    void Resume();
    bool IsInstalled { get; }
}
public sealed class LowLevelKeyboardGuard : IKeyboardGuard;   // WH_KEYBOARD_LL + 专用消息循环线程
```

- 钩子必须在**自带消息循环**的线程上（`GetMessage/DispatchMessage`），不能挂在 WPF UI 线程以免被 UI 阻塞。
- 紧急恢复 `Ctrl+Alt+Shift+F12` 是钩子内的**最高优先级判断**，命中即 `Suspend()` 并弹提示；该组合**不可关闭**。
- 钩子安装失败 / 被安全软件拦 → 报 `CAPY-KBD-001`，录制继续（不阻断），UI 提示"按键限制未生效"。
- 明确能力边界（PM R-8）：`Ctrl+Alt+Del`、UAC 安全桌面、切换用户界面无法拦截。

### 4.12 授权包 `CapyRecorder.Core.Export`（PM F-16）

```csharp
public sealed record AuthBundle(string SchemaVersion, string DeviceLast4, string DisplayName,
    string SessionId, string FileName, long FileSizeBytes, string AuthorizedAt, string AppVersion, string Note);

public interface IAuthBundleService
{
    /// 在录像所在目录写 auth.{sessionId前6位}.json；未授权时绝不生成任何文件
    Task<AuthBundleResult> GrantAsync(string sessionId, CancellationToken ct);
    void Revoke(string sessionId);          // 删除本机文件并写 authRevokedAt
    IReadOnlyList<string> ListGranted();
}
```

- 目录不可写 → `CAPY-EXP-001`，提示用户把录像移到可写目录后重试。
- 文件名带 `sessionId` 前 6 位，避免同目录多段录像互相覆盖。
- 只写本地文件，**不上传**（PM F-18/AC-24）。


---

## 5. 录制管线

### 5.1 数据流

```
       ┌────────────── 线程 A：抓屏（30 Hz 定时器） ──────────────┐
       │ GdiScreenCapture.TryCapture → FrameBuffer(BGRA)          │
       │                        ↓ LatestSlot<FrameBuffer>          │
       │                                              （单槽覆盖）│
       └──────────────────────────────────────────────────────────┘
                       ↓ 取最新帧
       ┌────────────── 线程 B：合成 → 编码 → 封装 ────────────────┐
       │ SoftwareFrameComposer.Compose(screen, camera)            │
       │        ↑ LatestSlot<FrameBuffer>（线程 C 摄像头）        │
       │ WicMjpegEncoder.Encode → byte[] jpeg                     │
       │ AviMuxer.WriteVideoFrame(jpeg)                           │
       │ AudioMixerPipeline.PumpFrame(span[BytesPerVideoFrame])   │
       │ AviMuxer.WriteAudioBlock(pcm)                            │
       └──────────────────────────────────────────────────────────┘
                       ↑ 环形缓冲（线程 D：NAudio 回调 ×2 路 → 混音）
```

- 线程 A 与 B 之间是**单槽覆盖**：编码慢就丢**最新**帧而不是排队，永远不积压（`DroppedFrames++`）。
- 线程 D 的音频**不丢**：环形缓冲 2 秒；超过则丢最旧块并计 `OverrunDrops`（音画宁可轻微断音，也不让时间轴错位）。
- 音频永不阻塞视频写入：`PumpFrame` 不足时补静音（`UnderrunFrames++`），保证每帧字节数恒定。

### 5.2 定时与补帧

调度用 `Stopwatch` + 目标 tick 号（不是 `Thread.Sleep(33)` 累加，避免漂移）：

```csharp
long start = Stopwatch.GetTimestamp();
long frameIndex = 0;
byte[]? lastJpeg = null;
byte[] audioFrame = new byte[audio.BytesPerVideoFrame];

long FramesElapsed(long t) => (long)((t - start) * (double)fps / Stopwatch.Frequency);

void Emit(byte[] jpeg)              // 一帧视频 + 该帧时间片对应的音频，永远成对写入
{
    muxer.WriteVideoFrame(jpeg);
    audio.PumpFrame(audioFrame);    // 恰好一帧 PCM，不足补静音
    muxer.WriteAudioBlock(audioFrame);
    frameIndex++;
}

while (running)
{
    // 1) 先补齐：编码落后墙钟时用"重复上一帧"填满时间轴，音频照常推进
    long expected = FramesElapsed(Stopwatch.GetTimestamp());
    while (frameIndex < expected && lastJpeg is not null) Emit(lastJpeg);

    // 2) 等到本帧的应到时刻（绝对时刻，不累加 sleep）
    WaitUntil(start + (long)(frameIndex * Stopwatch.Frequency / (double)fps));

    // 3) 正常采一帧
    if (!capture.TryCapture(monitorIndex, out var screen, out var err))
    { HandleCaptureFailure(err); continue; }

    var composed = composer.Compose(screen, cameraOk ? camera : null, DateTime.UtcNow);
    lastJpeg = encoder.Encode(composed, quality);
    Emit(lastJpeg);

    if (muxer.NeedsRollover) RolloverSegment();
}
```

**重要**：`frameIndex` 是 AVI 的真实帧序号，`dwRate/dwScale` 固定，所以帧数与墙钟时间一一对应；落后的帧用**重复上一帧的同一 JPEG 字节**补齐（同一 `byte[]` 复用，代价几乎为 0），保证播放时长 = 实际时长。

### 5.3 音视频同步策略（结论）

1. 时间轴基准 = **视频帧序号**。`t = frameIndex / fps`；容器只存 `dwRate/dwScale`，不存每帧 PTS。
2. 音频进度 = `frameIndex` 对应的样本数：`samplesPerFrame = outRate / fps`，**必须整除**；本项目通过 D5 的输出格式选择保证整除（48000 Hz：15→3200、20→2400、24→2000、25→1920、30→1600）。每视频帧写 `samplesPerFrame * BlockAlign` 字节 PCM（48 kHz/2ch/16bit、30 fps → **6 400 字节/帧**）。
3. 若用户强制 44100 Hz 输出且 `44100 % fps != 0`（仅 24 fps 会触发：44100/24 = 1837.5），按样本累加余数：第 k 帧写 `floor((k+1)*44100/fps) - floor(k*44100/fps)` 个样本，长期零漂移、单帧最多差 1 样本（<0.023 ms）。muxer 允许音频块长度变化，但**同一次会话内**只允许 ±1 样本波动。
4. 不采用"音频时钟驱动视频"方案：AVI 没有 PTS 表，音频驱动会迫使动态改帧率，破坏 `dwRate` 常量语义。

### 5.4 授权门控（PM §2：未激活不得录制）

`RecordingEngine.StartAsync` 先读 `ILicenseService.Current`，`CanRecord == false` 直接返回 `RecordingResult`（`stopReason = "licenseRequired"`）**不创建任何输出文件**（AC-32），UI 跳激活页。状态映射：

| 状态 | 条件 | 允许 | 禁止 |
|---|---|---|---|
| S0 未登录 | 启动 | 登录、看隐私说明 | 一切录制与媒体库 |
| S1 已登录·未激活 | 无 `license.json` 或 `Tampered` | 看/复制设备码、跳激活/购买/客服 | 开始录制 |
| S2 已激活·有效 | `expiry >= today` 且设备码匹配 | 录制全流程、媒体库、授权视频、续费 | 改设备码、跨机使用 |
| S3 已过期 | `today > expiry` | 播放已有录像、续费、客服 | 开始新录制 |
| S5 永久 | `planId = 2` | 同 S2，无到期判定 | — |

**没有试用时长、没有降分辨率/试用水印**（PM §3.2 明确）。水印是本地可配项，与套餐无关；分辨率/帧率只由本地设置与 Q-13 决定，不作售卖维度。

到期提醒：`DaysRemaining <= 7` 时启动与录制前提示续费（F-28）；时间回拨按 `data-model.md` §5.3 折算。

---

## 6. AVI 容器设计

### 6.0 封装实现：SharpAvi 2.0.1（已实测的 API 用法）

主理人实测通过的调用顺序（**照此实现，不要自创**）：

```csharp
using SharpAvi;
using SharpAvi.Codecs;
using SharpAvi.Output;

var writer = new AviWriter(path) { FramesPerSecond = fps, EmitIndex1 = true };
var video  = writer.AddVideoStream(width, height, BitsPerPixel.Bpp24);
video.Codec = KnownFourCCs.Codecs.MotionJpeg;          // 关键：MJPG
var audio  = writer.AddAudioStream(channelCount: 2, samplesPerSecond: 48000, bitsPerSample: 16);

// 每帧：先 JPEG，再该帧时间片的 PCM（保证交错与同步）
video.WriteFrame(true, jpegBytes, 0, jpegBytes.Length);
audio.WriteBlock(pcm16, 0, pcm16.Length);

writer.Close();     // 必须调用，否则索引与长度不回填
```

| 项 | 取值 | 依据 |
|---|---|---|
| `FramesPerSecond` | 15/20/24/25/30（与 `quality.fps` 一致，**整个文件不允许变**） | AVI 时间轴由固定 rate 决定 |
| `EmitIndex1` | `true` | 让库写标准 `idx1`，替代自写索引（消除 D4 的原风险） |
| 视频流 | `Bpp24` + `KnownFourCCs.Codecs.MotionJpeg` | 实测组合；`Bpp32` 不支持 MJPG |
| 音频流 | `AddAudioStream(2, 48000, 16)`；无音轨时不调用 | 每帧 `48000/fps*4` 字节 = 30fps 时 6400 |
| 帧写入 | `WriteFrame(true, bytes, 0, len)`，首参数 `isKeyFrame` 恒 `true` | MJPG 每帧都是关键帧 |
| 关闭 | `Close()` 一次；之后再写抛异常 | 索引/长度只在 Close 时落盘 |

**SharpAvi 的能力边界（必须自己兜住）**
- 单文件仍是 RIFF `uint32` 长度 → **> 4 GB 不可用**：本项目在 1.8 GB 主动 `Close()` 并开下一段（§6.6）。
- 不支持动态改帧率/分辨率：分段边界才能换参数。
- `System.Drawing` 依赖（`Bpp24`）→ Windows-only，正好符合本项目。
- 库不校验音频块长度：**每帧写多少字节由我们保证**（§5.3），写错就音画不同步。

### 6.1 文件布局（单段）

```
'RIFF' size 'AVI '
  'LIST' size 'hdrl'
     'avih' 56  <MainAVIHeader>
     'LIST' size 'strl'            // 流 0：视频
        'strh' 56 <AVIStreamHeader fccType='vids' fccHandler='MJPG'>
        'strf' 40 <BITMAPINFOHEADER biCompression='MJPG' biBitCount=24>
        'strn' ... (可选，流名，UTF-8)
     'LIST' size 'strl'            // 流 1：音频（可选）
        'strh' 56 <AVIStreamHeader fccType='auds' fccHandler=1>
        'strf' 18 <WAVEFORMATEX fFormatTag=1 nChannels=2 nSamplesPerSec=48000 wBitsPerSample=16 cbSize=0>
  'LIST' size 'movi'
     '00dc' n  <JPEG 帧 0>
     '01wb' m  <PCM 帧 0>          // m = 6400（48k/2ch/16bit @30fps）
     '00dc' ... '01wb' ... （严格交错）
  'idx1' size  <16 字节/项>
```

每个 chunk 的 `size` 为**数据长度**，长度奇数时末尾补 1 字节 0（补位不计入 size）。`movi` 内偏移全部在 4 GB 内，超过即分段（§6.5）。

### 6.2 `avih` 关键字段取值

| 字段 | 值 |
|---|---|
| `dwMicroSecPerFrame` | `1_000_000 / fps`（30→33333） |
| `dwMaxBytesPerSec` | 实测均值 × 1.3，收尾回填 |
| `dwPaddingGranularity` | 0 |
| `dwFlags` | `AVIF_HASINDEX (0x10) \| AVIF_ISINTERLEAVED (0x100)` |
| `dwTotalFrames` | 视频帧数（收尾回填） |
| `dwStreams` | 有音轨 2，否则 1 |
| `dwSuggestedBufferSize` | 最大 chunk 字节数 |
| `dwWidth` / `dwHeight` | 输出分辨率（必须偶数） |

### 6.3 流头取值

- 视频 `strh`：`dwScale=1`、`dwRate=fps`、`dwLength=帧数`、`dwSampleSize=0`、`dwQuality=0xFFFFFFFF`（默认质量）。
- 音频 `strh`：`dwScale=nBlockAlign(4)`、`dwRate=nAvgBytesPerSec(192000)`、`dwSampleSize=nBlockAlign`、`dwLength=总PCM字节/4`。（AVI 规范中音频 `dwLength` 以 `dwScale` 为单位，因此是"块数"而非样本数。）
- 无音轨时不写音频 `strl`，`dwStreams=1`，`movi` 内只有 `00dc`。

### 6.4 帧负载（`AVI1` 标记：可选开关，默认关）

**团队实测结论**：SharpAvi + OpenCV 产出的 JFIF（`FF D8 FF E0 … 'JFIF'`）JPEG 直接封装后，Windows Media Player / PotPlayer / VLC 均可播放。因此 `AVI1` 标记改写**不再作为必需步骤**，实现为一个 `appCompat.avi1Marker` 开关（默认 `false`），仅当遇到老播放器/采集卡工具链不识别的个案时才打开。开启时是原地改写 4 字节、chunk 长度不变（`jpeg[6..10] = "AVI1"u8`），并在首帧不是 `FFD8 FFE0 … 'JFIF'` 时**跳过改写**并记 `CAPY-ENC-002` 日志。

### 6.5 索引与收尾（由 SharpAvi 负责）

`EmitIndex1 = true` 时，`Close()` 会回填 `RIFF`/`movi` 长度、`avih.dwTotalFrames`、两路 `strh.dwLength` 并追加 `idx1`。我们**不再自写**索引，只做两件事：
1. `Close()` 只在正常停止/分段/异常收尾时调用一次（用 `try/finally`，保证崩溃/断电尽量留下可播文件）。
2. 自检：`tests` 里的 RIFF 解析器读回 `avih.dwTotalFrames` 与 `strh(vids).dwLength`，断言等于实际写入帧数（防止"忘了 Close"导致的帧数=0）。

若未来必须自写 muxer（D4 退路），本文件 §6.1–§6.3 的字段取值与"`dwOffset` 相对 `movi` 四字符码"的约定即为实现规格；退路 A/B（改偏移基准 / 去掉 `idx1`）仍适用。

### 6.6 4 GB 与分段

`RIFF` 长度为 `uint32`，单文件上限 4 GiB。策略：`MaxSegmentBytes = 1.8 GB`（MJPG q75 经验值：1080p 约 1.5–3 MB/s、720p 约 0.7–1.4 MB/s，1.8 GB ≈ 10–40 分钟），到阈值即 `Complete()` 当前文件、以 `xxx.part2.avi` 开新段。`sessions.json` 的 `files` 数组记录本会话所有段（见 data-model）。磁盘写失败（`IOException`）→ `StopReason.DiskFull`，并保留已完成的段。

---

## 7. 摄像头与音频：选型、降级、实测

### 7.1 摄像头

**选型**：OpenCvSharp4（`VideoCapture` + `Mat`），后端顺序 `DSHOW → MSMF → 默认`（与 `ClassroomDocCam/CameraService.cs` 已验证的顺序一致；`_spike` 实测 DSHOW idx0 成功）。

实现要点：
- 独立后台线程 `Read()`，`LatestSlot` 只存最新一帧（`Mat` → 复用 BGRA byte[]，注意 `Mat` 内存归 OpenCvSharp 管，转出时整块拷到托管数组）。
- 请求 `CAP_PROP_FRAME_WIDTH/HEIGHT = 1280×720`，**不校验**是否生效（本机实测只给 640×480；合成层按实际尺寸缩放到画中画框）。
- 打开失败 / 无设备 / 运行时 `Read()` 连续 30 次失败 → 置为 `NullCameraSource` 语义：`TryGetLatest` 返回 false，合成层跳过画中画，**不影响录制**（约束 A 硬要求）。UI 只提示一次 `CAPY-CAM-001`。
- **单独摄像头录制**（PM F-06，P1）：同一管线把 `capture` 置为 `cameraOnly`，合成层只输出摄像头帧（保持其原始分辨率，必要时缩放到设置值），音频与封装逻辑不变。
- **镜像与位置**（PM F-07）：`CameraOverlayOptions.MirrorHorizontal` 在合成时对画中画做水平翻转；`Corner` 支持四角，`CustomX/CustomY` 覆盖为自定义坐标（越界自动夹到画面内）。
- 解锁后重试：设备被其它程序占用 → 录制继续，UI 提供"重试摄像头"，成功则从下一帧开始叠加（不追溯已有帧）。

**降级矩阵**

| 情况 | 行为 |
|---|---|
| 用户未开启摄像头 | 不开设备，零开销 |
| 设备打开失败/不存在 | 无画中画，录制继续，`CAPY-CAM-001` 提示一次 |
| 打开成功但 `Read` 恒失败 | 同上，并在 30 帧后释放句柄 |
| 运行中 FPS 过低（< 5） | 画中画按"最近一帧"重复（时间上允许滑） |

### 7.2 音频

**实测事实**：本机 `WasapiLoopbackCapture` 默认格式 `44100 Hz / 2ch / 32-bit float`（`fmtTag=3`）；2 秒录制得到 695 074 字节，按 352 800 B/s 折算约 1.97 秒（启停不是整周期），与公式吻合。

**输出格式策略（决定）**

| 优先级 | 条件 | 输出 | 每帧样本（30 fps） |
|---|---|---|---|
| 1 | 始终可行 | 48000 Hz / 2ch / 16-bit（`WdlResamplingSampleProvider` 重采样 + `SampleToWaveProvider16`） | 1600 → 6400 B |
| 2 | 用户选"原生采样率"且 `deviceRate % fps == 0` | 保持设备采样率（如 44100） | 1470 → 5880 B |
| 3 | `deviceRate % fps != 0`（44100@24） | 强制 48000 | 2000 → 8000 B |

48 kHz 优先的理由：15/20/24/25/30 fps 全部整除，最省心；代价是一次高质量重采样（`WdlResamplingSampleProvider`，CPU 可忽略）。

**双路混音**：`WasapiLoopbackCapture`（系统声）+ `WasapiCapture`（麦克风）→ 各自 `ToSampleProvider()` → 统一重采样到输出采样率 → `MixingSampleProvider`（两路都按增益 1.0 加和，溢出用 `SoftClip` 到 ±32767 而不是硬截断）→ `SampleToWaveProvider16` → 环形缓冲。

**降级矩阵**

| 情况 | 行为 |
|---|---|
| 无系统声（无声卡/被独占） | 仅麦克风；AVI 音轨正常 |
| 麦克风被占用 | 仅系统声；提示 `CAPY-AUD-002` |
| 两者都失败 | 无音轨（`dwStreams=1`），录制继续，UI 常驻提示"本次无音频" |
| 设备中途拔出 | 该路静音（补 0），不停止录制，`CAPY-AUD-003` 记一次 |
| 用户选择"只麦克风"/"只系统声" | `AudioMixerPipeline` 单路，`BytesPerVideoFrame` 不变 |

---

## 8. 激活与授权（细节见 `contracts/activation.md`）

- 设备码：`SHA256("CRFP1|" + 规范化(MachineGuid) + "|" + 规范化(主板序列号) + "|" + 规范化(CPUID))` 前 8 字节 → 16 位大写 hex → `XXXX-XXXX-XXXX-XXXX`；后四位用于显示名称。
- 激活码：8 字节载荷（`version|planId`、**绝对到期日** = `expiry - 2000-01-01` 的天数（大端 16 bit，`0xFFFF` = 永久）、设备标签 4 字节、期次）+ 7 字节 `HMAC-SHA256` 截断 = 15 字节 = 120 bit → 24 个 Crockford Base32 字符 + 1 个 5 bit 校验字符 = 25 字符（5×5）。
- 套餐：`planId 1 = monthly（30 天）`、`2 = lifetime（永久）`，没有第三档。
- **到期日只由管理端决定**：生成当天 + 30 天（隔日激活不后推）；续费默认 `max(已有到期日, 今天) + 30`，管理员可手改；永久写 `0xFFFF`，`license.expiry = null`、展示"永久"。客户端**不**按激活日/套餐时长推算，也不做任何"生成后 N 天作废"的时限检查。
- 校验顺序（与 `contracts/activation.md` §3.7 一字不差）：归一化 → 长度 25 → 校验字符 → 解码 → 重算 MAC → version/planId 合法（`planId == 0` 拒绝）→ 设备标签 → 到期日 → `seq` 单调 → 写 `license.json`。
- 状态：`Unlicensed / Active / Expired / Tampered / InvalidCode`；`Tampered` 视为未授权但保留 `license.bad-*.json` 供诊断。
- 幂等：同码重复激活返回 `AlreadyActive`，不动 `activatedAt`/`expiry`；期次更小的码返回 `CAPY-LIC-006`。
- 确定性：同参数（设备码 + 套餐 + 到期日 + `seq`）必得同码（PM AC-20），故重发要 `seq+1` 才得到新串。

**密钥**：与 Web 端同一常量字符串的 UTF-8 字节（定义见 `contracts/activation.md` §3.5），两端启动时用 `SHA256(key)` 自检。客户端内置 → 可被逆向，因此仅"防误用/防搬运"。

---

## 9. 本地数据层

目录 `%LOCALAPPDATA%\CapyRecorder\`：

| 文件 | 作用 | 防篡改 |
|---|---|---|
| `config.json` | 用户设置 + `firstRunAt` + `quality` 默认档 + 已应用口令配置版本 | 否（改坏只回默认值） |
| `license.json` | 已激活记录（planId/到期日/是否永久/激活码）+ `check` HMAC | **是**：`HMAC-SHA256(licKey, 字段拼接 material)`（`data-model.md` §5.2） |
| `sessions.json` | 媒体库索引（`sessionId`/文件名/时间/录制参数/**durationMs/bitrateKbps/totalBytes**/授权标记） | 否（仅展示用） |
| `tickets.json` | 工单与聊天草稿 | 否 |
| `auth-cache.json` | 远端 `site.json` 的 `admin` 对象缓存（ETag + 配置体） | 否（非权威） |
| `<录像目录>\auth.{id}.json` | 单条录像的授权包（PM F-16） | 否（用户自己发出去） |
| `logs\` | 滚动日志，单文件 2 MB × 5 | — |

`licKey = SHA256(UTF8("CapyRecorder/License/File/v1|" + deviceCode))`（32 字节，含设备码因而**拷到另一台机器直接失效**）；`check` 的字段拼接定义见 `contracts/data-model.md` §5。`sessionId` 用 `Guid.NewGuid().ToString("n")`；文件名 `CapyRecorder_yyyyMMdd_HHmmss_{sessionId前6位}.avi`，同一会话加段后缀 `.part2`。

**时长/码率的落盘边界**（PM F-18/AC-24 修订后口径）：`sessions.json` **可以**存 `durationMs` / `bitrateKbps` / `totalBytes`，供媒体库直接展示；但**绝不外传**——不上传、不写进授权包 `auth.<id>.json`、HTTP 请求不携带、管理端未导入时不显示。读 AVI 头（`avih.dwTotalFrames / dwRate`）只在 `sessions.json` 缺失/损坏时兜底（`AviProbe.TryGetDuration`），因为文件截断时该字段可能不准。

字段与 JSON 示例全部在 `contracts/data-model.md`，本文不重复。

---

## 10. Web 侧（GitHub Pages）

站点结构（B 负责实现）：

```
web/
├─ index.html            # 购买/续费页（10 元一个月 / 25 元永久 + 唯一赞赏码）
├─ admin.html            # 管理端壳（hash 路由）
├─ 404.html
├─ .nojekyll
├─ assets/app.css  app.js  admin.js  activation.js  pay-qr.jpg
└─ data/plans.json  data/site.json（admin 口令对象 + 可选站点文案）
```

`admin.html` 首屏是**登录页**（未通过不进任何管理页，F-29/AC-34），登录后四个页签（对应 PM F-15/F-17/F-20/F-21/F-22）：**生成激活码**、**用户问题**（粘贴工单文本 → 列表 → 状态 → 复制回复）、**查看授权视频**（导入 `auth.json` + 视频 → 播放）、**安全设置**（生成口令配置片段）+ **台账**（CSV 导出）。

**纯静态的根本限制（写进 UI，不美化）**

| 限制 | 用户可见文案要求 |
|---|---|
| 管理端只能读浏览器存储与用户手动粘贴/导入的内容 | "本页不会收到任何自动通知；工单/授权包需由用户发给你后再粘贴或导入" |
| 管理端口令只是前端校验 | "口令只能挡住误入者：验证在浏览器里完成，改本地存储或读 JS 即可绕过；真正的写操作保护靠 GitHub PAT 权限"（团队拍板：必须有口令，但**不得**宣传为鉴权） |
| 表格数据只在当前浏览器 | "换浏览器/清缓存即丢失，请定期导出 CSV" |

数据通道：

| 通道 | 能力 | 限制（必须写进 UI） |
|---|---|---|
| **工单文本粘贴**（基线，PM B5/AC-27） | 客服面板一键复制 7 行结构化工单 → 管理端粘贴解析 | 格式固定（`data-model.md` §6.1），改一个字就解析失败 |
| **授权包文件导入**（基线，PM F-17） | 管理员选择 `auth.json` + 视频文件 → 页面内播放 | 未导入即看不见；导入后仅存在于当前标签页内存 |
| `localStorage` | 订单、台账、工单、计划覆盖、PAT | 换浏览器/清缓存即丢；不跨设备 |
| GitHub REST API（fine-grained PAT，可选、非基线） | 仅用于台账备份（`web/data/{activations,orders}.json` 走 contents API）与 Release 资产放安装包；**工单不写 Issue**（团队拍板：客户端无 token，工单只走文本粘贴） | PAT 泄露 = 写权限泄露；只在 `admin.html` 用；仅 `private` 仓库可写含个人信息文件；409 冲突需重取重试 |
| JSON `ExportBundle` 导入导出 | 全量搬运订单/台账/工单 | 需人工点按；含个人信息，提示自行保管 |
| URL 载荷 + 二维码（**可选增强**） | 客户端生成带设备码/工单的链接或二维码，管理端直接读参数 | 需要用户用手机扫或点链接；`p` ≤ 600 字符，超长分片 |

**客户端绝不写 GitHub**：客户端只会 ① 用默认浏览器打开带 payload 的 https 链接，② 显示二维码。反向（Web → 客户端）靠用户把 25 字符码复制粘贴进客户端（增强：客户端用 `Cv2.QRCodeDetector` 扫屏幕上的 `issued` 载荷，仍需用户点"扫码"，且扫到后照样走完整校验）。

**URL 约定**（可选增强）：`?p=<base64url(UTF-8 minified JSON)>`，路由 `#/buy`、`#/activate`、`#/tickets`、`#/issued`；载荷类型与示例见 `contracts/data-model.md` §6.2。`p` 超 600 字符时拆 `p1..pn`（带 `crc` 校验）。

**部署路径约定（供 PM 回填 AC-30）**

以仓库 `CapyRecorder`、账号 `<user>` 为例：

| 项 | 值 |
|---|---|
| Pages 站点根 | `https://<user>.github.io/CapyRecorder/` |
| 购买页 | `https://<user>.github.io/CapyRecorder/index.html` |
| 管理端 | `https://<user>.github.io/CapyRecorder/admin.html` |
| 套餐配置 | `…/CapyRecorder/data/plans.json` |
| 口令配置 | `…/CapyRecorder/data/site.json`（`admin` 对象：`passwordVersion/passwordAlgo/passwordSalt/passwordHash`） |
| 客户端常量 | `PagesBaseUrl = "https://<user>.github.io/CapyRecorder"`（构建期注入 `Directory.Build.props` 的 `PagesBaseUrl`，改域名要重发客户端） |

Actions 发布源为 `web/`，因此站点根**就是** `web/` 的内容（不是 `/web/` 子路径）；若走 `Deploy from a branch → /docs` 兜底，则由 `tools/sync-web-to-docs.ps1` 把 `web/` 镜像到 `docs/`，**此时命令行路径不变**（URL 仍是站点根）。所有页面内引用用**相对路径**（`./data/site.json`、`./assets/app.js`），禁止以 `/` 开头的绝对路径，避免 Pages 子路径部署 404。

---

## 11. 部署（B 负责）

1. `web/.nojekyll` 必须提交（否则 `_` 开头文件与目录被 Jekyll 忽略；本项目虽无 `_` 目录，但有助于避免 Jekyll 构建延迟与意外）。
2. `Settings → Pages → Source: GitHub Actions`，workflow 位于 `.github/workflows/pages.yml`：`checkout` → `setup-node` → `node tools/check-web.mjs`（校验 `web/data/plans.json` 可解析、`web/data/site.json` 的 `admin.passwordHash` 为 64 hex 且 `admin.passwordAlgo === "sha256-salt-prefix"`、`admin.html` 存在、`.nojekyll` 存在、页面引用无 `/` 开头的绝对路径）→ `actions/upload-pages-artifact{path: web}` → `actions/deploy-pages`。
3. 兜底（无需 Actions）：`Deploy from a branch → main → /web`。若 GitHub 只允许根目录/`docs`，则把 `web/` 内容同步到 `docs/`（由 `tools/sync-web-to-docs.ps1` 完成，B 实现）。
4. 自定义域名：提交 `web/CNAME`（单行域名），DNS 加 `CNAME → <user>.github.io`，Pages 勾选 `Enforce HTTPS`。不启用域名就不要提交 `CNAME` 文件（否则 404）。
5. README 写清：Edge 已登录 GitHub 时用网页"上传文件"或 `git push`；首次发布等待 Actions 绿勾；用无痕窗口验证 `index.html` 与 `admin.html`（localStorage 隔离）。

---

## 12. 错误码、幂等与权限契约

| 错误码 | 触发 | 用户可见 | 恢复 |
|---|---|---|---|
| `CAPY-CAP-001` | BitBlt/GetDC 失败（锁屏、安全桌面） | "当前无法抓屏（可能已锁屏）" | 解锁后自动继续，连续 3 次暂停录制 |
| `CAPY-CAP-002` | 显示器拓扑变化致区域越界 | "显示器布局已改变" | 重新枚举并沿用首个显示器 |
| `CAPY-CAP-003` | 窗口句柄/标题匹配失败或抓到全黑帧 | "该窗口无法单独录制，已改成整屏" | 自动降级到所在显示器整屏（D14） |
| `CAPY-AUTH-001` | 密码错误 | "密码错误" | 重输（不锁定，PM Q-08） |
| `CAPY-AUTH-002` | 远端密码配置拉取失败/格式非法 | "离线，使用内置密码" | 用内置版本 0 继续（AC-03） |
| `CAPY-KBD-001` | 低级键盘钩子安装失败 | "按键限制未生效" | 录制继续，UI 常驻提示（PM R-8 边界） |
| `CAPY-EXP-001` | 授权包写入失败（目录只读/被占用） | "无法写入授权文件，请换目录" | 不标记已授权，可重试 |
| `CAPY-ADMIN-001` | 管理端口令错误 | "口令错误" | 重输（前端校验，仅防误入，见 §10 限制表） |
| `CAPY-CAM-001` | 摄像头打开失败 | "摄像头不可用，已跳过画中画" | 手动重试 |
| `CAPY-AUD-001/002/003` | 无系统声 / 麦克风占用 / 中途拔出 | "音频部分可用/无音频" | 录制不中断 |
| `CAPY-ENC-001` | JPEG 编码异常 | "画面编码失败，已跳过一帧" | 计丢帧 |
| `CAPY-ENC-002` | JPEG 头部非 `JFIF`，跳过 `AVI1` 改写 | 无（内部日志） | 继续录制，M1 期人工核对播放兼容 |
| `CAPY-MUX-001` | 磁盘写失败 | "写入失败，可能磁盘已满" | 停止并保留已完成文件 |
| `CAPY-MUX-002` | 输出路径不可 seek | "输出路径不支持" | 提示改到本地磁盘 |
| `CAPY-LIC-001` | 激活码字符集/长度非法 | "激活码格式不正确" | 重新输入 |
| `CAPY-LIC-002` | 校验字符不符 | "激活码有误，请核对" | 重新输入 |
| `CAPY-LIC-003` | MAC 校验失败 | "激活码无效" | 联系管理员 |
| `CAPY-LIC-004` | 设备标签不匹配 | "此激活码不属于本机" | 提供本机设备码 |
| `CAPY-LIC-005` | 已过期 | "授权已到期" | 续期 |
| `CAPY-LIC-006` | 同期次或更低期次（防回滚） | "已有更新的激活码" | 提示用最新码 |
| `CAPY-DATA-001` | JSON 损坏 | "配置已重置" | 用 `.bak` 或默认值 |

> 激活失败**只有** `CAPY-LIC-001`…`006` 六个分支，与 `contracts/activation.md` §3.7 的 11 步一一对应；本期不存在"码生成后超过 N 天即失效"这类状态。

**幂等契约**

1. `ILicenseService.Activate(code)`：同一激活码重复调用**不产生第二次业务效果**——第一次写 `license.json`；后续返回 `AlreadyActive`，`activatedAt`/`expiry` 均不变。单调键 `(deviceCode, planId, seq)`：更小 → `CAPY-LIC-006`；更大 → 正常写入（到期日取自码，客户端不推算）。
2. 录像文件唯一性：`sessionId` 为 GUID；文件名含前 6 位 + 时间戳；目标已存在则追加 `_2`，不覆盖（防同秒连点两次）。
3. `TicketStore` 追加消息按 `messageId` 去重：重复导入同一 `messageId` 只保留一条；工单文本重复粘贴 → 生成**新** `ticketId`（因为文本里没有 ID），UI 需显示"最近一条相同内容"以免重复处理。
4. 分段：`NeedsRollover` 只在 `Complete()` 成功后置位；重复 `Complete()` 抛 `InvalidOperationException`（不静默）。
5. 授权包：同 `sessionId` 重复 `GrantAsync` 覆盖同名文件、`authExportedAt` 更新；`Revoke` 后再次 `Grant` 允许（用户可反悔），但会写新的 `authExportedAt`。

**权限契约**

- 未登录（S0）不显示主界面，也没有任何后台录制线程（PM AC-01）。
- 客户端**不存**管理员口令、PAT、GitHub token 任何形式；只缓存 `site.json` 的 `admin` 对象（`passwordSalt/passwordHash` 本身是随站点发布的公开值，读走没有额外价值）。
- `admin.html` 的 PAT 只存 `localStorage["crfp.v1.gh.pat"]`，提供"一键清除"；页面带 `noindex`、无第三方脚本、建议 CSP。
- 客户端读设备指纹**只读不写**（不改注册表、不装服务、不提权）；无管理员权限时主板/CPU 序列号可能取不到 → 按占位规则归零（`contracts/activation.md` §2.2），设备码仍可用，UI 提示"硬件信息受限"。
- 客户端网络请求只有两类：拉 `data/site.json`、打开外部链接；全部 `UseProxy=false`，且**不携带**视频内容、时长、码率（PM AC-24）。

---

## 13. 实施顺序与验收

| 里程碑 | 内容 | 可验证验收（括号内为 PM 编号） |
|---|---|---|
| M0 | 解决方案骨架（`slnx`、两个工程、`Directory.Build.props`）、`contracts/` 落地 | `dotnet build CapyRecorder.slnx` 零错误 |
| M1 | 抓屏（四模式）+ WIC 编码（默认档 1280×720/30/q75，`quality.preset`/`quality.width` 可切 1080p）+ **SharpAvi 封装 AVI（仅视频流）** | 10 秒 AVI 可播（WMP/PotPlayer/VLC 任一）；`tests` 解析器读回 `avih.dwTotalFrames` 等于实际帧数（AC-10/AC-11 录制侧） |
| M2 | 音频（loopback + 麦克风 + 混音 + 每帧定长写入） | 30 秒 720p@30 有音轨 AVI；仅麦克风可听到人声（AC-13）；音画偏差 < 40 ms |
| M3 | 摄像头画中画 + 水印变量 + 分段 + 暂停/恢复 | 拔掉摄像头仍能录（AC-12）；水印 `{date}` 正确（AC-14） |
| M4 | 登录 + 激活 + 门控 + `license.json` | 3 组向量通过；未激活点录制不产生文件（AC-32）；A 机码在 B 机失败（AC-07）；月度到期 = 管理端生成日 + 30（AC-33 绝对到期日版） |
| M5 | 按键限制 + 授权包 + 媒体库（含删除二次确认） | AC-15/16/17（按键）、AC-21/22/23（授权包）、AC-29（删除） |
| M6 | WPF 壳完整流程 + 工单文本 + 购买页跳转 | AC-01/02（登录）、AC-26（工单复制）、AC-19（订购信息） |
| M7 | Web 站点 + Actions + 打包 | AC-30（Pages 可访问无 404）、AC-20（同输入同码）、AC-03（改密生效/离线回退） |

契约一致性测试（`tests/CapyRecorder.ContractTests`，控制台，退出码 0/1）：

```csharp
// 必须覆盖的最小集合
// 1. 三组向量：ComputeFrom(...) == 期望设备码；TryParseLast4 正确
// 2. 生成：ActivationCodec.Create(...) == 文档 25 字符码（逐字符），含幂等（同输入同输出，AC-20）
// 3. 校验：Verify(...) 的 Status/PlanId/Expiry/IsPerpetual/Seq 全部匹配
// 4. 负向：N1..N9（activation.md §4.4）错误码一致
// 5. 到期日：码内 expiryDays 解出的日期 == 文档值；永久解出 isPerpetual=true 且 expiry=null；管理端续费预填 = max(已有到期日, 今天) + 30（activation.md §3.9）
// 6. 内置口令：SHA256(UTF8("c1a9f0d34b7e5628" + "Capybara")) == data-model §8.1 的 passwordHash
// 7. data-model 的每个 JSON 示例可被对应 DTO 反序列化且必填约束成立
// 8. AVI 冒烟：写 30 帧 → 解析器断言 RIFF/avih/帧数/idx1 项数
// 9. 工单文本：用 data-model §6.1 原文解析出 7 个字段；首行不符 → 拒绝
```

---

## 14. 风险与未验证项

| 项 | 性质 | 处置 |
|---|---|---|
| 1080p/30 的合成 + 编码耗时 | **已实测**：本机 1080p 单帧合成+编码 ≈199 ms（30 fps 预算 33 ms，折算 ≈5 fps） | 因此首启默认档写 1280×720/30/q75（`config.json` 的 `quality`），1080p 保留为可选手动档；720p/30 在最低配机器上的持续占用仍属未测项，M1/M2 用 `RecordingStats.CpuPercent` 实测 |
| SharpAvi 的播放兼容（WMP/PotPlayer/VLC） | 已由主理人实测（spike 833 KB，RIFF/AVI 头正确、三播放器可播） | M1 再用本项目产出的 10 秒样片回归一次（不是"待验证"，是回归） |
| 44100 Hz 设备上 24 fps 的余数切块 | 已设计未实测 | M2 用 24 fps 独跑 5 分钟，比对音频总样本数 |
| 摄像头 1280×720 是否可协商 | **实测已否定**（本机只给 640×480） | 合成层按实际尺寸缩放 |
| Pages 自定义域名 | **未知**（未提供域名） | 不提交 `CNAME` 即无影响 |
| GitHub PAT 并发写冲突 | 已知限制 | 单管理员场景，409 时重取重试 |
| 客户端密钥可被逆向 / 登录与管理端口令均前端校验可绕过 | 已知限制（PM R-2） | 明示"防误用"；口令只挡误入，不宣传为鉴权 |
| SharpAvi 为 net45 程序集 | 已知限制 | `NoWarn NU1701`；已实测在 .NET 10 下可用 |
| AVI 单文件 4 GiB 上限 | 已知限制（RIFF uint32） | 1.8 GB 主动分段（§6.6） |
| **容器口径** | 已拍板：**AVI（MJPG + PCM）**，JPEG 质量 75；默认档 1280×720/30，1080p/30 可选；MP4/H.264 不进 P0（无 FFmpeg 依赖） | 已在 §1 D3/D4、§6.0 写明；桌面低配机器不承诺 4K/60fps（PM R-11/R-12） |
| **PM F-09 要求"码率/关键帧间隔/编码器/容器格式"可调** | 与 AVI-MJPG 路线不兼容 | 这些参数在 MJPG 全关键帧容器无对应实现；UI 置灰并说明，`jpegQuality` 作为码率的近似控制（`data-model.md` §3.1 已注明） |
| **F-18/AC-24 与"sessions.json 是否存时长/码率"** | 已确认（PM 修订后口径） | 本机可存 `durationMs`/`bitrateKbps`/`totalBytes` 供媒体库；不上传、不写授权包、管理端未导入不显示（§9） |
| **PM Q-10 管理端口令** | 已定案：必须有，`site.json` 的 `admin` 对象（`sha256-salt-prefix`）+ 8 小时 localStorage 会话，纯前端校验 | 已写入 §1 D12、§10 与 `data-model.md` §7/§8.1；页面必须明示"非鉴权" |
| **PM Q-01 只有 25 元赞赏码** | 已确认：10 元档也用同一张码，付款人自填金额，管理员只登记实付金额 + 微信单号，无支付回调 | 购买页只展示一张码 + 套餐选择；台账人工核对 |
| 授权视频整段播放的内存占用 | 未知（大文件） | 管理端用 `URL.createObjectURL` 流式播放，不整体读入内存；超 2 GB 提示先截取 |

---

## 15. `CapyRecorder.Core` 公开 API 清单（UI 只依赖本节）

**契约**：UI 工程只允许 `using` 下列类型与成员；Core 内部实现（`GdiScreenCapture`、`SoftwareFrameComposer`、`WicMjpegEncoder`、`AviMuxer`、`LowLevelKeyboardGuard` 等具体类）**不得**被 UI 直接 `new`，一律经 `CoreServices` 组合根获取。这样引擎换实现不影响 UI。

```csharp
namespace CapyRecorder.Core;   // 组合根（唯一允许 UI 直接调用的工厂）

public static class CoreServices
{
    public static IAuthService CreateAuth(string pagesBaseUrl, string dataDirectory);
    public static ILicenseService CreateLicense(string dataDirectory);
    public static RecordingEngine CreateEngine(string dataDirectory, ILicenseService license);
    public static ICameraSource CreateCamera(int deviceIndex);
    public static IKeyboardGuard CreateKeyboardGuard();
    public static IAuthBundleService CreateAuthBundles(string dataDirectory);
    public static SessionStore CreateSessionStore(string dataDirectory);
    public static TicketStore CreateTicketStore(string dataDirectory);
    public static ConfigStore CreateConfigStore(string dataDirectory);
    public static DeviceInfoSnapshot GetDeviceInfo();       // 设备码/后四位/硬件受限标记/显示器列表
}
```

| 命名空间 | 公开类型（UI 可直接用） | 关键成员 |
|---|---|---|
| `Core.Auth` | `IAuthService`、`AuthResult`、`ConfigRefreshResult`、`PasswordConfig` | `SignInAsync`、`SignOut`、`RefreshConfigAsync`、`IsAuthenticated`、`AuthStateChanged` |
| `Core.Licensing` | `ILicenseService`、`Entitlement`、`LicenseStatus`、`LicenseActivationResult`、`DeviceCodeComputer`、`DeviceCodeResult` | `Current`、`Activate`、`Reload`、`EntitlementChanged`、`DeviceCodeComputer.Compute`、`TryParseLast4` |
| `Core.Session` | `RecordingEngine`、`RecordingRequest`、`RecordingResult`、`RecordingStats`、`RecordingState`、`StopReason`、`EngineError`、`AviProbe` | `StartAsync`、`PauseAsync`、`ResumeAsync`、`StopAsync`、`State`、`StatsChanged`、`Error`、`StateChanged`；`AviProbe.TryGetDuration(string path, out TimeSpan duration, out int width, out int height, out double fps)`（**仅兜底**：`sessions.json` 缺失/损坏时读 `avih` 恢复显示，不写回文件） |
| `Core.Capture` | `MonitorInfo`、`CaptureTarget`、`CaptureMode`、`PixelRect`、`DisplayInfoSnapshot` | 只读枚举，供设置页下拉框 |
| `Core.Camera` | `ICameraSource` | `EnumerateDeviceNames`、`TryOpen`、`PreviewEnabled`、`PreviewFrame` |
| `Core.Compose` | `WatermarkOptions`、`CameraOverlayOptions`、`OverlayCorner` | 纯数据（配置 DTO） |
| `Core.Audio` | `AudioFormatInfo` | 纯数据（设置页只读展示"48kHz/2ch/16bit"） |
| `Core.Input` | `IKeyboardGuard`、`KeyboardGuardOptions` | `TryInstall`、`Suspend`、`Resume`、`IsInstalled` |
| `Core.Export` | `IAuthBundleService`、`AuthBundle`、`AuthBundleResult` | `GrantAsync`、`Revoke`、`ListGranted` |
| `Core.Data` | `ConfigStore`、`SessionStore`、`TicketStore`、`AppConfig`、`SessionRecord`、`SessionIndex`、`TicketRecord`、`TicketFile` | `LoadOrDefault`、`Save`、`LastErrorCode` |
| `Core.Diagnostics` | `CapyLog`、`RecordingStats`（同一类型） | `CapyLog.Write(level, code, message)` |

**线程与生命周期约定（UI 必须遵守）**

1. 所有 `event` 都在**后台线程**触发（抓屏/编码/音频回调线程），UI 必须 `Dispatcher.Invoke/BeginInvoke` 再碰控件。Core 不提供 SynchronizationContext 适配。
2. `RecordingEngine` 的方法**不是**线程安全的：UI 用单一线程（或 `SemaphoreSlim(1)`）串行调用 `Start/Pause/Resume/Stop`，避免并发状态迁移。
3. `StartAsync` 返回后才进入 `Recording`；`StopAsync` 返回值的 `Files` 是**最终**落盘列表（分段已合并列出）。
4. 除 `ArgumentException`/`ArgumentOutOfRangeException`（编程错误）外，任何失败都通过返回值 + `ErrorCode` 表达，**不向 UI 抛异常**。
5. `RecordingEngine`/`ICameraSource`/`IKeyboardGuard` 都是 `IDisposable`，由 UI 在窗口关闭时按创建逆序释放；`CoreServices` 不持有任何单例状态。

