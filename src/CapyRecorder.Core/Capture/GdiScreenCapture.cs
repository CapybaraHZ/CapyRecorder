using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CapyRecorder.Core.Capture;

/// <summary>
/// GDI 抓屏：GetDC → CreateDIBSection(32bpp, BI_RGB, 负 biHeight) → BitBlt(SRCCOPY|CAPTUREBLT)。
/// 决策（D1）：零依赖、无需 DWM/WinRT 授权；DIB 复用，避免每帧分配 8 MB。
/// 注意：本类不是线程安全的，约定只由录制的抓屏线程调用。
/// </summary>
public sealed class GdiScreenCapture : IScreenCapture
{
    public const string ErrorCaptureFailed = "CAPY-CAP-001";
    public const string ErrorRegionInvalid = "CAPY-CAP-002";

    private readonly object _gate = new();
    private List<MonitorInfo> _monitors = new();
    private long _monitorsTicks;
    private bool _disposed;

    // 复用的 DIB 表面
    private IntPtr _memDc;
    private IntPtr _hBitmap;
    private IntPtr _bits;
    private int _surfaceW;
    private int _surfaceH;
    private byte[] _buffer;

    // 当前选择的区域：避免每帧重新解析显示器/虚拟桌面
    private int _regionX, _regionY, _regionW, _regionH;
    private int _regionKey = int.MinValue;
    private long _regionTicks;

    public GdiScreenCapture()
    {
        Gdi32.EnsureDpiAwareness();
    }

    /// <summary>显示器枚举结果的缓存时长（显示器插拔/分辨率变化后 2 秒内自动重新枚举）。</summary>
    public TimeSpan MonitorCacheDuration { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// 是否把 <c>CAPTUREBLT</c> 加进 BitBlt 的 ROP。默认 true（与 architecture.md D1 的参考实现一致），
    /// 这样分层窗口/叠加层也能录进去。本机实测 CAPTUREBLT 与 SRCCOPY 的耗时没有可测差异（均 ~52 ms @1080p，
    /// 瓶颈在桌面画面回读本身），所以默认保留；若某些机器上 CAPTUREBLT 明显更慢，可关掉换取帧率。
    /// </summary>
    public bool IncludeLayeredWindows { get; set; } = true;

    public IReadOnlyList<MonitorInfo> GetMonitors()
    {
        lock (_gate)
        {
            RefreshMonitorsIfStale();
            return _monitors.ToArray();
        }
    }

    public bool TryCapture(int monitorIndex, out FrameBuffer frame, out string errorCode)
    {
        frame = default;
        errorCode = null;

        if (_disposed)
        {
            errorCode = ErrorCaptureFailed;
            return false;
        }

        IntPtr screenDc = IntPtr.Zero;
        try
        {
            lock (_gate)
            {
                if (!ResolveRegion(monitorIndex, out errorCode)) return false;

                screenDc = Gdi32.GetDC(IntPtr.Zero);
                if (screenDc == IntPtr.Zero)
                {
                    errorCode = ErrorCaptureFailed;
                    return false;
                }

                if (!EnsureSurface(screenDc, _regionW, _regionH, out errorCode)) return false;

                uint rop = IncludeLayeredWindows ? Gdi32.SRCCOPY | Gdi32.CAPTUREBLT : Gdi32.SRCCOPY;
                if (!Gdi32.BitBlt(_memDc, 0, 0, _regionW, _regionH, screenDc, _regionX, _regionY, rop))
                {
                    // 锁屏、UAC 安全桌面、受保护内容播放时会出现；录制循环据此跳过该帧
                    errorCode = ErrorCaptureFailed;
                    return false;
                }

                int bytes = _regionW * 4 * _regionH;
                if (_buffer == null || _buffer.Length < bytes) _buffer = new byte[bytes];
                Marshal.Copy(_bits, _buffer, 0, bytes);

                frame = new FrameBuffer(_regionW, _regionH, _regionW * 4, _buffer, Stopwatch.GetTimestamp());
                return true;
            }
        }
        catch (Exception)
        {
            // 抓屏路径上的任何异常都转成错误码，绝不向上抛（录制不能被打断）
            frame = default;
            errorCode = ErrorCaptureFailed;
            return false;
        }
        finally
        {
            if (screenDc != IntPtr.Zero) Gdi32.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private bool ResolveRegion(int monitorIndex, out string errorCode)
    {
        errorCode = null;

        if (monitorIndex <= 0)
        {
            // 0 = 整个虚拟桌面（多屏拼接），每帧重取系统度量（用户可能随时改布局）
            int x = Gdi32.GetSystemMetrics(Gdi32.SM_XVIRTUALSCREEN);
            int y = Gdi32.GetSystemMetrics(Gdi32.SM_YVIRTUALSCREEN);
            int w = Math.Max(1, Gdi32.GetSystemMetrics(Gdi32.SM_CXVIRTUALSCREEN));
            int h = Math.Max(1, Gdi32.GetSystemMetrics(Gdi32.SM_CYVIRTUALSCREEN));
            SetRegion(0, x, y, w, h);
            return true;
        }

        RefreshMonitorsIfStale();
        var match = _monitors.Find(m => m.Index == monitorIndex);
        if (match == null)
        {
            // 拓扑变了：强制重新枚举一次再找
            _monitorsTicks = 0;
            RefreshMonitorsIfStale();
            match = _monitors.Find(m => m.Index == monitorIndex);
        }

        if (match == null)
        {
            errorCode = ErrorRegionInvalid;
            return false;
        }

        SetRegion(monitorIndex, match.X, match.Y, Math.Max(1, match.Width), Math.Max(1, match.Height));
        return true;
    }

    private void SetRegion(int key, int x, int y, int w, int h)
    {
        _regionKey = key;
        _regionX = x;
        _regionY = y;
        _regionW = w;
        _regionH = h;
        _regionTicks = Stopwatch.GetTimestamp();
    }

    private void RefreshMonitorsIfStale()
    {
        long now = Stopwatch.GetTimestamp();
        if (_monitors.Count > 0 && _monitorsTicks != 0 &&
            now - _monitorsTicks < (long)(MonitorCacheDuration.TotalSeconds * Stopwatch.Frequency))
        {
            return;
        }

        _monitorsTicks = now;
        _monitors = EnumerateMonitorsCore();
    }

    private static List<MonitorInfo> EnumerateMonitorsCore()
    {
        var list = new List<MonitorInfo>();
        try
        {
            Gdi32.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMon, IntPtr hdc, ref Gdi32.RECT rect, IntPtr data) =>
            {
                var info = new Gdi32.MONITORINFOEX { cbSize = Marshal.SizeOf<Gdi32.MONITORINFOEX>() };
                bool hasInfo = Gdi32.GetMonitorInfo(hMon, ref info);
                var r = hasInfo ? info.rcMonitor : rect;
                list.Add(new MonitorInfo(
                    list.Count + 1,
                    hasInfo ? info.szDevice : $"DISPLAY{list.Count + 1}",
                    hasInfo && (info.dwFlags & Gdi32.MONITORINFOF_PRIMARY) != 0,
                    r.Left, r.Top, r.Width, r.Height));
                return true;
            }, IntPtr.Zero);
        }
        catch
        {
            // 枚举失败退回虚拟屏幕（下面兜底）
        }

        if (list.Count == 0)
        {
            int w = Math.Max(1, Gdi32.GetSystemMetrics(Gdi32.SM_CXVIRTUALSCREEN));
            int h = Math.Max(1, Gdi32.GetSystemMetrics(Gdi32.SM_CYVIRTUALSCREEN));
            int x = Gdi32.GetSystemMetrics(Gdi32.SM_XVIRTUALSCREEN);
            int y = Gdi32.GetSystemMetrics(Gdi32.SM_YVIRTUALSCREEN);
            list.Add(new MonitorInfo(1, "PRIMARY", true, x, y, w, h));
        }

        return list;
    }

    private bool EnsureSurface(IntPtr screenDc, int width, int height, out string errorCode)
    {
        errorCode = null;
        if (_memDc != IntPtr.Zero && _surfaceW == width && _surfaceH == height && _bits != IntPtr.Zero)
            return true;

        ReleaseSurface();

        _memDc = Gdi32.CreateCompatibleDC(screenDc);
        if (_memDc == IntPtr.Zero)
        {
            errorCode = ErrorCaptureFailed;
            return false;
        }

        var bmi = new Gdi32.BITMAPINFO
        {
            bmiHeader = new Gdi32.BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf<Gdi32.BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height,          // 负值 = 自上而下，省一次翻转
                biPlanes = 1,
                biBitCount = 32,
                biCompression = Gdi32.BI_RGB,
                biSizeImage = width * 4 * height
            }
        };

        _hBitmap = Gdi32.CreateDIBSection(_memDc, ref bmi, Gdi32.DIB_RGB_COLORS, out _bits, IntPtr.Zero, 0);
        if (_hBitmap == IntPtr.Zero || _bits == IntPtr.Zero)
        {
            ReleaseSurface();
            errorCode = ErrorCaptureFailed;
            return false;
        }

        Gdi32.SelectObject(_memDc, _hBitmap);
        _surfaceW = width;
        _surfaceH = height;
        return true;
    }

    private void ReleaseSurface()
    {
        if (_memDc != IntPtr.Zero && _hBitmap != IntPtr.Zero) Gdi32.SelectObject(_memDc, IntPtr.Zero);
        if (_hBitmap != IntPtr.Zero)
        {
            Gdi32.DeleteObject(_hBitmap);
            _hBitmap = IntPtr.Zero;
        }

        if (_memDc != IntPtr.Zero)
        {
            Gdi32.DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
        }

        _bits = IntPtr.Zero;
        _surfaceW = 0;
        _surfaceH = 0;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseSurface();
            _buffer = null;
        }
    }
}
