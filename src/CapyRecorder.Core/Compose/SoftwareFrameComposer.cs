using System.IO;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using CapyRecorder.Core.Capture;

namespace CapyRecorder.Core.Compose;

/// <summary>
/// 软件帧合成（GDI+）：缩放 → 摄像头画中画 → 水印层 alpha 混合。
///
/// 实现选择（对应 architecture.md D2 的建议落法）：
/// - 缩放/画中画用 <see cref="Graphics.DrawImage(Image, Rectangle, Rectangle, GraphicsUnit)"/> 的双线性，
///   GDI+ 内部是 SIMD 优化过的，1080p→720p 约 2–3 ms（实测见 tests 的 --perf）。
/// - 输出缓冲 <c>byte[]</c> 用 <see cref="GCHandle"/> 钉住，直接作为 <see cref="Bitmap"/> 的像素内存，
///   因此"合成结果"和"交给编码器的 BGRA"是同一块内存，零拷贝。
/// - 水印层单独一张 ARGB Bitmap，**每秒重绘一次**（含 {time} 变量），逐帧只混合脏矩形。
/// </summary>
public sealed class SoftwareFrameComposer : IFrameComposer, IDisposable
{
    private readonly object _gate = new();

    private int _tw;
    private int _th;
    private int _stride;

    private byte[] _outBytes;
    private GCHandle _outHandle;
    private Bitmap _outBmp;
    private Graphics _g;

    // 水印层
    private byte[] _ovBytes;
    private GCHandle _ovHandle;
    private Bitmap _ovBmp;
    private Graphics _ovG;
    private bool _overlayValid;
    private long _overlayTicks;
    private Rectangle _overlayPaintRect = Rectangle.Empty;
    private Rectangle _overlayBlendRect = Rectangle.Empty;
    private Image _watermarkImage;
    private string _watermarkImagePath;

    // 屏幕源缓存（同一 byte[] 复用时不重建 Bitmap 包装）
    private byte[] _srcArray;
    private int _srcW;
    private int _srcH;
    private int _srcStride;
    private GCHandle _srcHandle;
    private Bitmap _srcBmp;
    private Rectangle _fitRect = Rectangle.Empty;
    private int _fitForW;
    private int _fitForH;

    // 画中画镜像用的临时扫描线缓冲
    private byte[] _mirrorBytes;
    private GCHandle _mirrorHandle;
    private Bitmap _mirrorBmp;
    private int _mirrorW;
    private int _mirrorH;

    private WatermarkOptions _wm = new WatermarkOptions(false, "", 18, 16);
    private CameraOverlayOptions _cam = new CameraOverlayOptions(false, 320, 180, OverlayCorner.BottomRight);
    private bool _disposed;

    public int TargetWidth => _tw;
    public int TargetHeight => _th;

    /// <summary>水印层最近一次重绘耗时（诊断用）。</summary>
    public double LastOverlayRenderMs { get; private set; }

    /// <summary>水印层重绘间隔，默认 1 秒（§4.3 建议）。</summary>
    public TimeSpan OverlayRefreshInterval { get; set; } = TimeSpan.FromSeconds(1);

    public void Configure(int targetWidth, int targetHeight, WatermarkOptions watermark, CameraOverlayOptions overlay)
    {
        if (targetWidth < 2 || targetHeight < 2) throw new ArgumentOutOfRangeException(nameof(targetWidth));
        lock (_gate)
        {
            ThrowIfDisposed();

            _wm = watermark ?? new WatermarkOptions(false, "", 18, 16);
            _cam = overlay ?? new CameraOverlayOptions(false, 320, 180, OverlayCorner.BottomRight);

            if (_outBytes != null && _tw == targetWidth && _th == targetHeight)
            {
                // 尺寸不变：只换配置，缓冲与 Graphics 复用
                _overlayValid = false;
                ReleaseWatermarkImage();
                return;
            }

            ReleaseSurface();

            _tw = targetWidth;
            _th = targetHeight;
            _stride = targetWidth * 4;

            _outBytes = new byte[(long)_stride * _th];
            _outHandle = GCHandle.Alloc(_outBytes, GCHandleType.Pinned);
            _outBmp = new Bitmap(_tw, _th, _stride, PixelFormat.Format32bppRgb, _outHandle.AddrOfPinnedObject());
            _g = Graphics.FromImage(_outBmp);
            _g.CompositingMode = CompositingMode.SourceCopy;
            _g.InterpolationMode = InterpolationMode.Bilinear;
            _g.PixelOffsetMode = PixelOffsetMode.Half;
            _g.SmoothingMode = SmoothingMode.None;
            _g.CompositingQuality = CompositingQuality.HighSpeed;
            _g.Clear(Color.Black);

            _ovBytes = new byte[(long)_stride * _th];
            _ovHandle = GCHandle.Alloc(_ovBytes, GCHandleType.Pinned);
            _ovBmp = new Bitmap(_tw, _th, _stride, PixelFormat.Format32bppArgb, _ovHandle.AddrOfPinnedObject());
            _ovG = Graphics.FromImage(_ovBmp);
            _ovG.SmoothingMode = SmoothingMode.AntiAlias;
            _ovG.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

            _fitRect = Rectangle.Empty;
            _fitForW = 0;
            _fitForH = 0;
            _overlayValid = false;
            _overlayPaintRect = Rectangle.Empty;
            _overlayBlendRect = Rectangle.Empty;
        }
    }

    public FrameBuffer Compose(in FrameBuffer screen, FrameBuffer camera, DateTime utcNow)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_g == null) throw new InvalidOperationException("必须先调用 Configure");
            if (!screen.IsValid) throw new ArgumentException("screen 帧无效", nameof(screen));

            DrawScreen(screen);

            if (_cam.Enabled && camera.IsValid) DrawCamera(camera);

            if (_wm.Enabled)
            {
                EnsureOverlay(utcNow);
                if (_overlayValid && _overlayBlendRect.Width > 0)
                {
                    _g.CompositingMode = CompositingMode.SourceOver;
                    _g.InterpolationMode = InterpolationMode.NearestNeighbor;
                    _g.DrawImage(_ovBmp, _overlayBlendRect, _overlayBlendRect, GraphicsUnit.Pixel);
                    _g.CompositingMode = CompositingMode.SourceCopy;
                }
            }

            return new FrameBuffer(_tw, _th, _stride, _outBytes, Stopwatch.GetTimestamp());
        }
    }

    public void InvalidateOverlay()
    {
        lock (_gate) _overlayValid = false;
    }

    // ---------------- 屏幕缩放 ----------------

    private void DrawScreen(in FrameBuffer screen)
    {
        if (_srcArray != screen.Bgra || _srcW != screen.Width || _srcH != screen.Height || _srcStride != screen.Stride)
        {
            ReleaseSource();
            _srcArray = screen.Bgra;
            _srcW = screen.Width;
            _srcH = screen.Height;
            _srcStride = screen.Stride;
            _srcHandle = GCHandle.Alloc(_srcArray, GCHandleType.Pinned);
            _srcBmp = new Bitmap(_srcW, _srcH, _srcStride, PixelFormat.Format32bppRgb, _srcHandle.AddrOfPinnedObject());
        }

        if (_fitForW != _srcW || _fitForH != _srcH)
        {
            // 等比缩放 + 居中；宽高比不同时用黑边补齐（不拉伸变形）
            double scale = Math.Min(_tw / (double)_srcW, _th / (double)_srcH);
            int fitW = Math.Max(1, (int)Math.Round(_srcW * scale));
            int fitH = Math.Max(1, (int)Math.Round(_srcH * scale));
            fitW = Math.Min(fitW, _tw);
            fitH = Math.Min(fitH, _th);
            _fitRect = new Rectangle((_tw - fitW) / 2, (_th - fitH) / 2, fitW, fitH);
            _fitForW = _srcW;
            _fitForH = _srcH;

            // 只有出现黑边时才需要整帧清黑
            if (_fitRect.Width != _tw || _fitRect.Height != _th) _g.Clear(Color.Black);
        }

        _g.CompositingMode = CompositingMode.SourceCopy;
        if (_fitRect.Width == _srcW && _fitRect.Height == _srcH)
        {
            // 输出分辨率与显示器一致（1280×720 屏录 1280×720 是最常见情形）：
            // DrawImageUnscaled 走整块拷贝，不做逐像素重采样，实测比 DrawImage 快一个数量级
            _g.InterpolationMode = InterpolationMode.NearestNeighbor;
            _g.DrawImageUnscaled(_srcBmp, _fitRect.X, _fitRect.Y);
        }
        else
        {
            _g.InterpolationMode = InterpolationMode.Bilinear;
            _g.DrawImage(_srcBmp, _fitRect, new Rectangle(0, 0, _srcW, _srcH), GraphicsUnit.Pixel);
        }
    }

    // ---------------- 画中画 ----------------

    private void DrawCamera(FrameBuffer camera)
    {
        int boxW = _cam.BoxWidth > 0 ? _cam.BoxWidth : 320;
        int boxH = _cam.BoxHeight > 0 ? _cam.BoxHeight : 180;

        // 在框内等比适配，居中；避免摄像头 4:3 被拉成 16:9
        double scale = Math.Min(boxW / (double)camera.Width, boxH / (double)camera.Height);
        int drawW = Math.Max(1, (int)Math.Round(camera.Width * scale));
        int drawH = Math.Max(1, (int)Math.Round(camera.Height * scale));

        int x, y;
        if (_cam.UseCustomPosition)
        {
            x = _cam.CustomX;
            y = _cam.CustomY;
        }
        else
        {
            int margin = Math.Max(0, _cam.Margin);
            switch (_cam.Corner)
            {
                case OverlayCorner.TopLeft:
                    x = margin;
                    y = margin;
                    break;
                case OverlayCorner.TopRight:
                    x = _tw - drawW - margin;
                    y = margin;
                    break;
                case OverlayCorner.BottomLeft:
                    x = margin;
                    y = _th - drawH - margin;
                    break;
                default:
                    x = _tw - drawW - margin;
                    y = _th - drawH - margin;
                    break;
            }
        }

        x = Math.Clamp(x, 0, Math.Max(0, _tw - drawW));
        y = Math.Clamp(y, 0, Math.Max(0, _th - drawH));

        Bitmap src = _cam.MirrorHorizontal ? MirrorCamera(camera) : WrapCamera(camera);
        _g.CompositingMode = CompositingMode.SourceCopy;
        _g.InterpolationMode = InterpolationMode.Bilinear;
        _g.DrawImage(src, new Rectangle(x, y, drawW, drawH), new Rectangle(0, 0, camera.Width, camera.Height), GraphicsUnit.Pixel);

        // 画中画描边，避免浅色画面里边界看不清
        using var pen = new Pen(Color.FromArgb(120, 255, 255, 255), 1f);
        _g.DrawRectangle(pen, x, y, drawW - 1, drawH - 1);
    }

    /// <summary>把摄像头帧包装成 Bitmap（不镜像）；数组/尺寸变化时重建包装。</summary>
    private Bitmap WrapCamera(FrameBuffer camera)
    {
        if (camera.Bgra != _camWrapArray || _camWrapBmp == null ||
            _camWrapBmp.Width != camera.Width || _camWrapBmp.Height != camera.Height)
        {
            ReleaseCameraWrap();
            _camWrapArray = camera.Bgra;
            _camWrapHandle = GCHandle.Alloc(_camWrapArray, GCHandleType.Pinned);
            _camWrapBmp = new Bitmap(camera.Width, camera.Height, camera.Stride, PixelFormat.Format32bppRgb,
                _camWrapHandle.AddrOfPinnedObject());
        }

        return _camWrapBmp;
    }

    /// <summary>水平镜像：整块翻转到一个临时缓冲，再包装成 Bitmap（画中画尺寸小，代价可忽略）。</summary>
    private Bitmap MirrorCamera(FrameBuffer camera)
    {
        int stride = camera.Width * 4;
        long need = (long)stride * camera.Height;
        if (_mirrorBytes == null || _mirrorBytes.LongLength != need || _mirrorW != camera.Width || _mirrorH != camera.Height)
        {
            ReleaseMirror();
            _mirrorBytes = new byte[need];
            _mirrorW = camera.Width;
            _mirrorH = camera.Height;
            _mirrorHandle = GCHandle.Alloc(_mirrorBytes, GCHandleType.Pinned);
            _mirrorBmp = new Bitmap(_mirrorW, _mirrorH, stride, PixelFormat.Format32bppRgb, _mirrorHandle.AddrOfPinnedObject());
        }

        var src = camera.Bgra;
        var dst = _mirrorBytes;
        for (int row = 0; row < camera.Height; row++)
        {
            int srcOff = row * camera.Stride;
            int dstRow = row * stride;
            for (int px = 0; px < camera.Width; px++)
            {
                int s = srcOff + px * 4;
                int d = dstRow + (camera.Width - 1 - px) * 4;
                dst[d] = src[s];
                dst[d + 1] = src[s + 1];
                dst[d + 2] = src[s + 2];
                dst[d + 3] = src[s + 3];
            }
        }

        return _mirrorBmp;
    }

    private GCHandle _camWrapHandle;
    private byte[] _camWrapArray;
    private Bitmap _camWrapBmp;

    // ---------------- 水印 ----------------

    private void EnsureOverlay(DateTime utcNow)
    {
        long now = Stopwatch.GetTimestamp();
        bool stale = !_overlayValid;
        if (!stale)
        {
            long interval = (long)(OverlayRefreshInterval.TotalSeconds * Stopwatch.Frequency);
            stale = now - _overlayTicks >= interval;
        }

        if (!stale) return;

        var sw = Stopwatch.StartNew();
        RenderOverlay(utcNow);
        sw.Stop();
        LastOverlayRenderMs = sw.Elapsed.TotalMilliseconds;
        _overlayTicks = Stopwatch.GetTimestamp();
        _overlayValid = true;
    }

    private void RenderOverlay(DateTime utcNow)
    {
        Rectangle previous = _overlayPaintRect;

        _ovG.CompositingMode = CompositingMode.SourceCopy;
        _ovG.Clear(Color.Transparent);
        _ovG.CompositingMode = CompositingMode.SourceOver;

        var painted = Rectangle.Empty;
        var localNow = utcNow.ToLocalTime();
        string text = WatermarkText.Expand(_wm.Text, localNow, _wm.DeviceCode);

        using var font = CreateFont();
        int opacity = Math.Clamp(_wm.Opacity, 0, 255);
        using var brush = new SolidBrush(FromArgb(opacity, _wm.TextColorArgb));
        using var shadow = new SolidBrush(Color.FromArgb(Math.Min(opacity, 160), 0, 0, 0));

        var img = LoadWatermarkImage();

        if (_wm.Tiled && !string.IsNullOrEmpty(text))
        {
            DrawTiledText(text, font, brush, shadow);
            painted = new Rectangle(0, 0, _tw, _th);
        }
        else
        {
            SizeF textSize = string.IsNullOrEmpty(text)
                ? SizeF.Empty
                : _ovG.MeasureString(text, font, _tw, StringFormat.GenericTypographic);

            int textW = (int)Math.Ceiling(textSize.Width);
            int textH = (int)Math.Ceiling(textSize.Height);

            int imgW = 0, imgH = 0;
            if (img != null)
            {
                imgW = _wm.ImageWidth > 0 ? Math.Min(_wm.ImageWidth, img.Width) : img.Width;
                imgH = (int)Math.Round(img.Height * (imgW / (double)img.Width));
            }

            int blockW = Math.Max(textW, imgW);
            int blockH = textH + (imgW > 0 && textH > 0 ? 8 : 0) + imgH;

            int margin = Math.Max(0, _wm.Margin);
            int x, y;
            if (_wm.Position == WatermarkPosition.Custom)
            {
                x = _wm.OffsetX;
                y = _wm.OffsetY;
            }
            else
            {
                switch (_wm.Position)
                {
                    case WatermarkPosition.TopLeft:
                        x = margin;
                        y = margin;
                        break;
                    case WatermarkPosition.TopRight:
                        x = _tw - blockW - margin;
                        y = margin;
                        break;
                    case WatermarkPosition.BottomLeft:
                        x = margin;
                        y = _th - blockH - margin;
                        break;
                    default:
                        x = _tw - blockW - margin;
                        y = _th - blockH - margin;
                        break;
                }
            }

            x = Math.Clamp(x, 0, Math.Max(0, _tw - blockW));
            y = Math.Clamp(y, 0, Math.Max(0, _th - blockH));

            if (!string.IsNullOrEmpty(text))
            {
                _ovG.DrawString(text, font, shadow, new PointF(x + 1, y + 1), StringFormat.GenericTypographic);
                _ovG.DrawString(text, font, brush, new PointF(x, y), StringFormat.GenericTypographic);
            }

            if (img != null)
            {
                var dest = new Rectangle(x + (blockW - imgW) / 2, y + textH + (textH > 0 ? 8 : 0), imgW, imgH);
                DrawImageWithOpacity(_ovG, img, dest, opacity);
                painted = Rectangle.Union(painted, dest);
            }

            if (textW > 0 && textH > 0)
            {
                painted = Rectangle.Union(painted, new Rectangle(x - 1, y - 1, textW + 3, textH + 3));
            }
        }

        painted.Intersect(new Rectangle(0, 0, _tw, _th));
        _overlayPaintRect = painted;

        // 上一帧的旧水印还"烧"在输出帧里：混合矩形必须覆盖新旧两块，才能擦掉旧文案
        _overlayBlendRect = Rectangle.Union(previous, painted);
        _overlayBlendRect.Intersect(new Rectangle(0, 0, _tw, _th));
    }

    private void DrawTiledText(string text, Font font, Brush brush, Brush shadow)
    {
        var state = _ovG.Save();
        try
        {
            // 绕画面中心旋转，然后从左上角外开始铺，保证四角都盖住
            _ovG.TranslateTransform(_tw / 2f, _th / 2f);
            _ovG.RotateTransform(_wm.TileAngle);
            _ovG.TranslateTransform(-_tw / 2f, -_th / 2f);

            SizeF size = _ovG.MeasureString(text, font, int.MaxValue, StringFormat.GenericTypographic);
            int stepX = Math.Max(40, (int)Math.Ceiling(size.Width) + 120);
            int stepY = Math.Max(24, (int)Math.Ceiling(size.Height) + 80);

            for (int y = -_th; y < _th * 2; y += stepY)
            {
                for (int x = -_tw; x < _tw * 2; x += stepX)
                {
                    _ovG.DrawString(text, font, shadow, new PointF(x + 1, y + 1), StringFormat.GenericTypographic);
                    _ovG.DrawString(text, font, brush, new PointF(x, y), StringFormat.GenericTypographic);
                }
            }
        }
        finally
        {
            _ovG.Restore(state);
        }
    }

    private Font CreateFont()
    {
        float size = Math.Max(8, _wm.FontSize);
        foreach (string family in new[] { _wm.FontFamily, "Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI" })
        {
            try
            {
                if (string.IsNullOrWhiteSpace(family)) continue;
                var f = new Font(family, size, FontStyle.Bold, GraphicsUnit.Pixel);
                if (f.Name.Length > 0) return f;
                f.Dispose();
            }
            catch
            {
                // 字体不存在：试下一个
            }
        }

        return new Font(FontFamily.GenericSansSerif, size, FontStyle.Bold, GraphicsUnit.Pixel);
    }

    private Image LoadWatermarkImage()
    {
        if (string.IsNullOrWhiteSpace(_wm.ImagePath)) return null;
        if (_watermarkImage != null && _watermarkImagePath == _wm.ImagePath) return _watermarkImage;

        ReleaseWatermarkImage();
        try
        {
            if (!File.Exists(_wm.ImagePath)) return null;
            // 立刻从文件读入内存再构造 Image，避免长期占用文件句柄（用户可能想换图）
            byte[] raw = File.ReadAllBytes(_wm.ImagePath);
            using var ms = new MemoryStream(raw);
            _watermarkImage = Image.FromStream(ms);
            _watermarkImagePath = _wm.ImagePath;
            return _watermarkImage;
        }
        catch
        {
            return null;   // 图片坏了就当没有，不影响文字水印
        }
    }

    private static void DrawImageWithOpacity(Graphics g, Image image, Rectangle dest, int opacity)
    {
        if (opacity >= 255)
        {
            g.DrawImage(image, dest);
            return;
        }

        using var attr = new ImageAttributes();
        var matrix = new ColorMatrix { Matrix33 = Math.Clamp(opacity, 0, 255) / 255f };
        attr.SetColorMatrix(matrix, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
        g.DrawImage(image, dest, 0, 0, image.Width, image.Height, GraphicsUnit.Pixel, attr);
    }

    private static Color FromArgb(int alpha, uint argb)
    {
        return Color.FromArgb(
            Math.Clamp(alpha, 0, 255),
            (int)((argb >> 16) & 0xFF),
            (int)((argb >> 8) & 0xFF),
            (int)(argb & 0xFF));
    }

    // ---------------- 生命周期 ----------------

    private void ReleaseSource()
    {
        if (_srcBmp != null)
        {
            _srcBmp.Dispose();
            _srcBmp = null;
        }

        if (_srcHandle.IsAllocated) _srcHandle.Free();
        _srcArray = null;
        _srcW = _srcH = _srcStride = 0;
    }

    private void ReleaseMirror()
    {
        if (_mirrorBmp != null)
        {
            _mirrorBmp.Dispose();
            _mirrorBmp = null;
        }

        if (_mirrorHandle.IsAllocated) _mirrorHandle.Free();
        _mirrorBytes = null;
        _mirrorW = _mirrorH = 0;
    }

    private void ReleaseCameraWrap()
    {
        if (_camWrapBmp != null)
        {
            _camWrapBmp.Dispose();
            _camWrapBmp = null;
        }

        if (_camWrapHandle.IsAllocated) _camWrapHandle.Free();
        _camWrapArray = null;
    }

    private void ReleaseWatermarkImage()
    {
        _watermarkImage?.Dispose();
        _watermarkImage = null;
        _watermarkImagePath = null;
    }

    private void ReleaseSurface()
    {
        _g?.Dispose();
        _g = null;
        _outBmp?.Dispose();
        _outBmp = null;
        if (_outHandle.IsAllocated) _outHandle.Free();
        _outBytes = null;

        _ovG?.Dispose();
        _ovG = null;
        _ovBmp?.Dispose();
        _ovBmp = null;
        if (_ovHandle.IsAllocated) _ovHandle.Free();
        _ovBytes = null;

        ReleaseSource();
        ReleaseMirror();
        ReleaseCameraWrap();
        ReleaseWatermarkImage();
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(SoftwareFrameComposer));
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseSurface();
        }
    }
}
