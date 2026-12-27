using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace FluentYTDL.Host;

/// <summary>
/// Provides Windows 11 DWM Mica/Tabbed/Acrylic backdrops, ghost-free custom non-client chrome,
/// DPI-scaled Segoe Fluent Icons caption controls, and HTMAXBUTTON Snap Layouts integration.
/// Before changing message handling, window styles or DWM attributes here, read
/// docs/正式/host-window-chrome.md (never swallow WM_NCPAINT; never add WS_SYSMENU).
/// </summary>
internal class ModernChromeForm : Form
{
    private static readonly Lazy<string?> CaptionIconFontFamily = new(ResolveCaptionGlyphFontName);

    private string _backdrop = "mica";
    private bool _isDark = true;
    private bool _isLiquidGlass;
    private bool _flatAmbient;
    private bool _hasExternalHeader;
    private Rectangle _captionStripRect;
    private int _hoverHitCode;
    private int _pressedHitCode;
    private bool _trackingNcLeave;
    private bool _isWindowActive = true;
    /// <summary>Same length and delay as ::view-transition in styles.css, which fades the page.</summary>
    private const float AppearanceFadeMs = 260f;
    private const float AppearanceFadeDelayMs = 80f;
    /// <summary>How long to hold the old look for a page that does not say it has started to fade.</summary>
    private const long PageFadeWaitMs = 150;
    private long _pageFadeAt = long.MinValue / 2;
    private Bitmap? _oldCaption;
    private Bitmap? _oldTopBand;
    private long _fadeStartedAt;
    private System.Windows.Forms.Timer? _fadeTimer;

    private const float DimDurationMs = 200f;
    private float _dim;
    private float _dimFrom;
    private float _dimTo;
    private long _dimStartedAt;
    private System.Windows.Forms.Timer? _dimTimer;

    protected ModernChromeForm()
    {
        MinimumSize = new Size(480, 360);
        BackColor = Color.Black;
    }

    public void SetThemeAndBackdrop(bool dark, string backdrop, bool isLiquidGlass = false, bool flatAmbient = false)
    {
        string normalized = backdrop switch
        {
            "mica" or "tabbed" or "acrylic" or "solid" => backdrop,
            _ => "mica"
        };
        if (_isDark == dark
            && string.Equals(_backdrop, normalized, StringComparison.Ordinal)
            && _isLiquidGlass == isLiquidGlass
            && _flatAmbient == flatAmbient)
        {
            return;
        }

        if (IsHandleCreated && Visible && _hasExternalHeader && SystemInformation.UIEffectsEnabled)
        {
            BeginAppearanceFade();
        }

        _isDark = dark;
        _backdrop = normalized;
        _isLiquidGlass = isLiquidGlass;
        _flatAmbient = flatAmbient;
        if (IsHandleCreated)
        {
            ApplyDwmAttributes(Handle, _backdrop, _isDark);
            Invalidate();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _dimTimer?.Dispose();
            _dimTimer = null;
            _fadeTimer?.Dispose();
            _fadeTimer = null;
            DropOldAppearance();
        }

        base.Dispose(disposing);
    }

    /// <summary>
    /// Darkens what the host itself paints (caption buttons, top resize band) by the amount the page is
    /// darkened behind a modal dialog, at the same pace, so that the buttons do not stay behind as a bright block.
    /// </summary>
    public void SetPageDim(double amount)
    {
        float target = double.IsFinite(amount) ? (float)Math.Clamp(amount, 0d, 0.9d) : 0f;
        if (Math.Abs(target - _dimTo) < 0.001f)
        {
            return;
        }

        _dimFrom = _dim;
        _dimTo = target;
        _dimStartedAt = Environment.TickCount64;
        if (_dimTimer is null)
        {
            _dimTimer = new System.Windows.Forms.Timer { Interval = 15 };
            _dimTimer.Tick += (_, _) => StepDim();
        }

        _dimTimer.Start();
    }

    private void StepDim()
    {
        float t = Math.Clamp((Environment.TickCount64 - _dimStartedAt) / DimDurationMs, 0f, 1f);
        float eased = 1f - (1f - t) * (1f - t);
        _dim = _dimFrom + (_dimTo - _dimFrom) * eased;
        if (t >= 1f)
        {
            _dim = _dimTo;
            _dimTimer?.Stop();
        }

        InvalidatePaintedParts();
    }

    /// <summary>Pictures the host-painted parts as they are, to fade from them while the page fades too.</summary>
    private void BeginAppearanceFade()
    {
        Rectangle cap = GetCaptionStripRect();
        Size band = GetTopBandSize(cap);
        DropOldAppearance();
        _oldCaption = cap.Width > 0 && cap.Height > 0 ? RenderCaption(cap) : null;
        _oldTopBand = band.Width > 0 && band.Height > 0 ? RenderTopBand(band) : null;
        // The page may start before the new setting gets here (skin) or after (theme).
        long now = Environment.TickCount64;
        _fadeStartedAt = now - _pageFadeAt < PageFadeWaitMs ? _pageFadeAt : now + PageFadeWaitMs;
        if (_fadeTimer is null)
        {
            _fadeTimer = new System.Windows.Forms.Timer { Interval = 15 };
            _fadeTimer.Tick += (_, _) =>
            {
                if (Environment.TickCount64 - _fadeStartedAt >= AppearanceFadeDelayMs + AppearanceFadeMs)
                {
                    _fadeTimer?.Stop();
                    DropOldAppearance();
                }

                InvalidatePaintedParts();
            };
        }

        _fadeTimer.Start();
    }

    /// <summary>The page has started to fade; the host-painted parts follow from the same moment.</summary>
    protected void OnPageFadeStarted()
    {
        _pageFadeAt = Environment.TickCount64;
        if (_fadeStartedAt > _pageFadeAt)
        {
            _fadeStartedAt = _pageFadeAt;
        }
    }

    private void DropOldAppearance()
    {
        _oldCaption?.Dispose();
        _oldCaption = null;
        _oldTopBand?.Dispose();
        _oldTopBand = null;
    }

    private void InvalidatePaintedParts()
    {
        Invalidate(new Rectangle(0, 0, ClientSize.Width, GetTopResizeHeight()), false);
        Invalidate(GetCaptionStripRect(), false);
    }

    /// <summary>Mixes the old picture, aligned to the top right, into the new one. Both are premultiplied.</summary>
    private void MixOldAppearance(Bitmap next, Bitmap? old)
    {
        if (old is null)
        {
            return;
        }

        float t = Math.Clamp((Environment.TickCount64 - _fadeStartedAt - AppearanceFadeDelayMs) / AppearanceFadeMs, 0f, 1f);
        int keep = 256 - (int)MathF.Round(t * 256f);
        int width = Math.Min(next.Width, old.Width);
        int height = Math.Min(next.Height, old.Height);
        BitmapData to = next.LockBits(new Rectangle(next.Width - width, 0, width, height), ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
        BitmapData from = old.LockBits(new Rectangle(old.Width - width, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        try
        {
            byte[] a = new byte[width * 4];
            byte[] b = new byte[width * 4];
            for (int y = 0; y < height; y++)
            {
                IntPtr row = IntPtr.Add(to.Scan0, y * to.Stride);
                Marshal.Copy(row, a, 0, a.Length);
                Marshal.Copy(IntPtr.Add(from.Scan0, y * from.Stride), b, 0, b.Length);
                for (int i = 0; i < a.Length; i++)
                {
                    a[i] = (byte)((a[i] * (256 - keep) + b[i] * keep) >> 8);
                }

                Marshal.Copy(a, 0, row, a.Length);
            }
        }
        finally
        {
            old.UnlockBits(from);
            next.UnlockBits(to);
        }
    }

    private void PaintDim(Graphics g, int width, int height)
    {
        if (_dim <= 0.001f)
        {
            return;
        }

        using var brush = new SolidBrush(Color.FromArgb((int)Math.Round(255 * _dim), 0, 0, 0));
        g.FillRectangle(brush, 0, 0, width, height);
    }

    public void SetCaptionSlotRect(Rectangle clientSlotRect)
    {
        _hasExternalHeader = !clientSlotRect.IsEmpty;
        _captionStripRect = clientSlotRect;
        Invalidate();
    }

    protected int GetTopResizeHeight() =>
        WindowState == FormWindowState.Maximized
            ? 0
            : Math.Max(4, (int)Math.Round(4 * (DeviceDpi / 96.0f)));

    protected Rectangle GetCaptionStripRect()
    {
        if (!_captionStripRect.IsEmpty && _captionStripRect.Right <= ClientSize.Width + 2)
        {
            return _captionStripRect;
        }

        float scale = DeviceDpi / 96.0f;
        int w = (int)Math.Round(138 * scale);
        int h = (int)Math.Round(37 * scale);
        return new Rectangle(Math.Max(0, ClientSize.Width - w), 0, w, h);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            // With DWM non-client rendering on and the frame extended into the client area, DWM draws
            // its own min/max/close glyphs under our translucent caption strip (doubled buttons).
            // Dropping WS_SYSMENU suppresses those native glyphs while keeping WS_CAPTION/WS_THICKFRAME
            // for snapping, resize and shadows — the same style frameless Electron windows use.
            CreateParams cp = base.CreateParams;
            cp.Style &= ~WS_SYSMENU;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyDwmAttributes(Handle, _backdrop, _isDark);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (_backdrop == "solid")
        {
            e.Graphics.Clear(_isDark ? Color.FromArgb(255, 28, 28, 32) : Color.FromArgb(255, 245, 246, 250));
            return;
        }

        // Fill with GDI BLACK_BRUSH (alpha=0) so DWM system backdrop (Mica/Tabbed/Acrylic) shows cleanly.
        IntPtr hdc = e.Graphics.GetHdc();
        try
        {
            var rc = new RECT
            {
                Left = 0,
                Top = 0,
                Right = ClientSize.Width,
                Bottom = ClientSize.Height
            };
            // OnPaint covers the buttons and the top band whole. Clearing them first would show for a frame.
            if (_hasExternalHeader)
            {
                Rectangle cap = GetCaptionStripRect();
                Size band = GetTopBandSize(cap);
                _ = ExcludeClipRect(hdc, cap.Left, cap.Top, cap.Right, cap.Bottom);
                _ = ExcludeClipRect(hdc, 0, 0, band.Width, band.Height);
            }

            _ = FillRect(hdc, ref rc, GetStockObject(BLACK_BRUSH));
        }
        finally
        {
            _ = SelectClipRgn(hdc, IntPtr.Zero);
            e.Graphics.ReleaseHdc(hdc);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Rectangle cap = GetCaptionStripRect();

        if (!_hasExternalHeader)
        {
            int headerH = cap.Height > 0 ? cap.Height + 1 : Math.Max(38, (int)Math.Round(38 * (DeviceDpi / 96.0f)));
            if (ClientSize.Width > 0 && headerH > 0)
            {
                using Bitmap headerBmp = RenderBareHeaderTintBitmap(ClientSize.Width, headerH, _isDark, _backdrop);
                BlitPremultipliedBitmap(e.Graphics, headerBmp, 0, 0);
            }
        }
        else
        {
            Size band = GetTopBandSize(cap);
            if (band.Width > 0 && band.Height > 0)
            {
                using Bitmap topBmp = RenderTopBand(band);
                MixOldAppearance(topBmp, _oldTopBand);
                BlitPremultipliedBitmap(e.Graphics, topBmp, 0, 0);
            }
        }

        if (cap.Width <= 0 || cap.Height <= 0)
        {
            return;
        }

        using Bitmap bmp = RenderCaption(cap);
        MixOldAppearance(bmp, _oldCaption);
        BlitPremultipliedBitmap(e.Graphics, bmp, cap.X, cap.Y);
    }

    private Size GetTopBandSize(Rectangle cap) =>
        new(cap.Width > 0 && cap.Y == 0 ? Math.Max(0, cap.X) : ClientSize.Width, GetTopResizeHeight());

    /// <summary>The band above the page that resizes the window. Transparent over a system backdrop.</summary>
    private Bitmap RenderTopBand(Size size)
    {
        Bitmap bmp = _isLiquidGlass
            ? RenderLiquidBackdropBitmap(size.Width, size.Height, 0)
            : string.Equals(_backdrop, "solid", StringComparison.OrdinalIgnoreCase)
                ? RenderHeaderTintBitmap(size.Width, size.Height, _isDark, _backdrop)
                : new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
        using Graphics g = Graphics.FromImage(bmp);
        PaintDim(g, size.Width, size.Height);
        return bmp;
    }

    private Bitmap RenderCaption(Rectangle cap)
    {
        Bitmap bmp = _isLiquidGlass
            ? RenderLiquidCaptionStripBitmap(cap, _isDark)
            : RenderCaptionStripBitmap(cap.Width, cap.Height, _isDark, _backdrop);
        using Graphics g = Graphics.FromImage(bmp);
        PaintDim(g, cap.Width, cap.Height);
        return bmp;
    }

    private static string? ResolveCaptionGlyphFontName()
    {
        using var collection = new InstalledFontCollection();
        foreach (string candidate in (string[])["Segoe Fluent Icons", "Segoe MDL2 Assets"])
        {
            if (collection.Families.Any(f => string.Equals(f.Name, candidate, StringComparison.OrdinalIgnoreCase)))
            {
                return candidate;
            }
        }

        return null;
    }

    private static void PaintHeaderSurfaceTint(Graphics g, int width, int height, bool dark, string backdrop)
    {
        if (backdrop == "solid")
        {
            g.Clear(dark ? Color.FromArgb(255, 28, 28, 32) : Color.FromArgb(255, 245, 246, 250));
        }
        else
        {
            g.Clear(Color.Transparent);
        }

        Color tint = dark
            ? Color.FromArgb(107, 24, 24, 28)
            : Color.FromArgb(133, 246, 247, 250);
        using var tintBr = new SolidBrush(tint);
        g.FillRectangle(tintBr, 0, 0, width, height);
    }

    /// <summary>
    /// The Liquid Glass page background, for the parts of the window the page does not cover.
    /// Keep in step with StudioBackdrop.tsx (gradient) and --stage in styles.css (flat).
    /// </summary>
    private Bitmap RenderLiquidBackdropBitmap(int width, int height, int offsetY)
    {
        var bmp = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using Graphics g = Graphics.FromImage(bmp);
        if (_flatAmbient)
        {
            g.Clear(_isDark ? Color.FromArgb(255, 12, 12, 14) : Color.FromArgb(255, 242, 242, 247));
            return bmp;
        }

        Color top = _isDark ? Color.FromArgb(255, 25, 25, 28) : Color.FromArgb(255, 251, 251, 253);
        Color middle = _isDark ? Color.FromArgb(255, 15, 15, 17) : Color.FromArgb(255, 242, 242, 247);
        Color bottom = _isDark ? Color.FromArgb(255, 10, 10, 11) : Color.FromArgb(255, 236, 236, 241);
        for (int y = 0; y < height; y++)
        {
            float v = Math.Clamp((offsetY + y + 0.5f) / Math.Max(1, ClientSize.Height), 0f, 1f);
            Color c = v < 0.46f ? Mix(top, middle, v / 0.46f) : Mix(middle, bottom, (v - 0.46f) / 0.54f);
            using var brush = new SolidBrush(c);
            g.FillRectangle(brush, 0, y, width, 1);
        }

        return bmp;

        static Color Mix(Color a, Color b, float k) => Color.FromArgb(
            255,
            (int)MathF.Round(a.R + (b.R - a.R) * k),
            (int)MathF.Round(a.G + (b.G - a.G) * k),
            (int)MathF.Round(a.B + (b.B - a.B) * k));
    }

    private static GraphicsPath CreateRoundedRectPath(RectangleF bounds, float radius)
    {
        float d = Math.Min(Math.Min(bounds.Width, bounds.Height), Math.Max(0.5f, radius * 2f));
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private Bitmap RenderLiquidCaptionStripBitmap(Rectangle cap, bool dark)
    {
        int width = cap.Width;
        int height = cap.Height;
        Bitmap bmp = RenderLiquidBackdropBitmap(width, height, cap.Y);

        using Graphics g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        // No plate behind the buttons at rest: like the page's own title bar, only the hovered one gets a pill.
        float scale = DeviceDpi / 96.0f;
        float padX = 9f * scale;
        float pillW = Math.Max(48f * scale, width - padX * 2f);
        float pillH = Math.Clamp(34f * scale, 24f * scale, Math.Max(24f * scale, height - 8f * scale));
        float pillX = padX;
        float pillY = (height - pillH) * 0.5f;
        float slotW = pillW / 3f;

        var slots = new[]
        {
            (Hit: HTMINBUTTON, Rect: new RectangleF(pillX, pillY, slotW, pillH)),
            (Hit: HTMAXBUTTON, Rect: new RectangleF(pillX + slotW, pillY, slotW, pillH)),
            (Hit: HTCLOSE, Rect: new RectangleF(pillX + slotW * 2f, pillY, pillW - slotW * 2f, pillH))
        };

        Color fgActive = dark ? Color.FromArgb(238, 244, 246, 251) : Color.FromArgb(230, 15, 23, 42);
        Color fgInactive = dark ? Color.FromArgb(120, 244, 246, 251) : Color.FromArgb(110, 15, 23, 42);
        string? iconFontName = CaptionIconFontFamily.Value;

        foreach (var (hit, slotRc) in slots)
        {
            bool isPressed = _pressedHitCode == hit;
            bool isHover = _hoverHitCode == hit;

            if (isHover || isPressed)
            {
                var itemPill = RectangleF.Inflate(slotRc, -2.5f * scale, -2.5f * scale);
                using GraphicsPath itemPath = CreateRoundedRectPath(itemPill, itemPill.Height * 0.5f);
                if (hit == HTCLOSE)
                {
                    using var closeBr = new SolidBrush(isPressed ? Color.FromArgb(245, 215, 42, 33) : Color.FromArgb(235, 255, 59, 48));
                    g.FillPath(closeBr, itemPath);
                }
                else
                {
                    using var bgBr = new SolidBrush(dark
                        ? Color.FromArgb(isPressed ? 54 : 34, 255, 255, 255)
                        : Color.FromArgb(isPressed ? 28 : 16, 15, 23, 42));
                    g.FillPath(bgBr, itemPath);
                }
            }

            Color fg = (hit == HTCLOSE && (isHover || isPressed))
                ? Color.White
                : (_isWindowActive || isHover || isPressed ? fgActive : fgInactive);

            DrawCaptionSlotGlyph(g, hit, slotRc, fg, scale, iconFontName);
        }

        return bmp;
    }

    private void DrawCaptionSlotGlyph(Graphics g, int hit, RectangleF rc, Color fg, float scale, string? iconFontName)
    {
        if (iconFontName is not null)
        {
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var font = new Font(iconFontName, 9.5f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            using var brush = new SolidBrush(fg);
            using var sf = (StringFormat)StringFormat.GenericTypographic.Clone();
            sf.Alignment = StringAlignment.Center;
            sf.LineAlignment = StringAlignment.Center;

            string glyph = hit switch
            {
                HTMINBUTTON => "\uE921",
                HTMAXBUTTON => IsZoomed(Handle) ? "\uE923" : "\uE922",
                _ => "\uE8BB"
            };
            g.DrawString(glyph, font, brush, rc, sf);
            return;
        }

        using var pen = new Pen(fg, Math.Max(1f, 1.0f * scale));
        float cx = rc.Left + rc.Width / 2f;
        float cy = rc.Top + rc.Height / 2f;
        float half = 4.5f * scale;

        if (hit == HTMINBUTTON)
        {
            g.DrawLine(pen, cx - half, cy, cx + half, cy);
        }
        else if (hit == HTMAXBUTTON)
        {
            if (IsZoomed(Handle))
            {
                float box = 7.5f * scale;
                float off = 2f * scale;
                g.DrawRectangle(pen, cx - half, cy - half + off, box, box);
                g.DrawLines(pen,
                [
                    new PointF(cx - half + off, cy - half),
                    new PointF(cx + half, cy - half),
                    new PointF(cx + half, cy + half - off)
                ]);
            }
            else
            {
                g.DrawRectangle(pen, cx - half, cy - half, half * 2f, half * 2f);
            }
        }
        else if (hit == HTCLOSE)
        {
            g.DrawLine(pen, cx - half, cy - half, cx + half, cy + half);
            g.DrawLine(pen, cx + half, cy - half, cx - half, cy + half);
        }
    }

    private static Bitmap RenderHeaderTintBitmap(int width, int height, bool dark, string backdrop)
    {
        var bmp = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using Graphics g = Graphics.FromImage(bmp);
        PaintHeaderSurfaceTint(g, width, height, dark, backdrop);
        return bmp;
    }

    private Bitmap RenderBareHeaderTintBitmap(int width, int height, bool dark, string backdrop)
    {
        var bmp = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using Graphics g = Graphics.FromImage(bmp);
        PaintHeaderSurfaceTint(g, width, height, dark, backdrop);

        Color borderColor = dark
            ? Color.FromArgb(20, 255, 255, 255)
            : Color.FromArgb(18, 0, 0, 0);
        using (var pen = new Pen(borderColor, 1f))
        {
            g.DrawLine(pen, 0, height - 1, width, height - 1);
        }

        float scale = DeviceDpi / 96.0f;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        using var font = new Font("Segoe UI", 12f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(_isWindowActive
            ? (dark ? Color.FromArgb(230, 243, 243, 243) : Color.FromArgb(230, 24, 24, 27))
            : (dark ? Color.FromArgb(130, 243, 243, 243) : Color.FromArgb(130, 24, 24, 27)));
        using var sf = new StringFormat { LineAlignment = StringAlignment.Center };
        g.DrawString(Text, font, brush, new RectangleF(14f * scale, 0, Math.Max(0, width - 160f * scale), height), sf);
        return bmp;
    }

    private Bitmap RenderCaptionStripBitmap(int width, int height, bool dark, string backdrop)
    {
        var bmp = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        using Graphics g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (!_hasExternalHeader || string.Equals(backdrop, "solid", StringComparison.OrdinalIgnoreCase))
        {
            PaintHeaderSurfaceTint(g, width, height, dark, backdrop);
        }

        int btnW = width / 3;
        var rects = new[]
        {
            (Hit: HTMINBUTTON, Rect: new Rectangle(0, 0, btnW, height)),
            (Hit: HTMAXBUTTON, Rect: new Rectangle(btnW, 0, btnW, height)),
            (Hit: HTCLOSE, Rect: new Rectangle(btnW * 2, 0, width - btnW * 2, height))
        };

        Color fgActive = dark ? Color.FromArgb(240, 255, 255, 255) : Color.FromArgb(235, 24, 24, 27);
        Color fgInactive = dark ? Color.FromArgb(115, 255, 255, 255) : Color.FromArgb(110, 24, 24, 27);
        Color hoverBg = dark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(15, 0, 0, 0);
        Color pressedBg = dark ? Color.FromArgb(42, 255, 255, 255) : Color.FromArgb(28, 0, 0, 0);
        float scale = DeviceDpi / 96.0f;
        string? iconFontName = CaptionIconFontFamily.Value;

        foreach (var (hit, rc) in rects)
        {
            bool isPressed = _pressedHitCode == hit;
            bool isHover = _hoverHitCode == hit;

            if (hit == HTCLOSE && (isHover || isPressed))
            {
                using var closeBr = new SolidBrush(isPressed ? Color.FromArgb(255, 178, 38, 25) : Color.FromArgb(255, 196, 43, 28));
                g.FillRectangle(closeBr, rc);
            }
            else if (isPressed || isHover)
            {
                using var bgBr = new SolidBrush(isPressed ? pressedBg : hoverBg);
                g.FillRectangle(bgBr, rc);
            }

            Color fg = (hit == HTCLOSE && (isHover || isPressed))
                ? Color.White
                : (_isWindowActive || isHover || isPressed ? fgActive : fgInactive);

            if (iconFontName is not null)
            {
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                using var font = new Font(iconFontName, 10f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
                using var brush = new SolidBrush(fg);
                using var sf = (StringFormat)StringFormat.GenericTypographic.Clone();
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;

                string glyph = hit switch
                {
                    HTMINBUTTON => "\uE921",
                    HTMAXBUTTON => IsZoomed(Handle) ? "\uE923" : "\uE922",
                    _ => "\uE8BB"
                };
                g.DrawString(glyph, font, brush, new RectangleF(rc.X, rc.Y, rc.Width, rc.Height), sf);
            }
            else
            {
                using var pen = new Pen(fg, Math.Max(1f, 1.0f * scale));
                float cx = rc.Left + rc.Width / 2f;
                float cy = rc.Top + rc.Height / 2f;
                float half = 5f * scale;

                if (hit == HTMINBUTTON)
                {
                    g.DrawLine(pen, cx - half, cy, cx + half, cy);
                }
                else if (hit == HTMAXBUTTON)
                {
                    if (IsZoomed(Handle))
                    {
                        float box = 8f * scale;
                        float off = 2f * scale;
                        g.DrawRectangle(pen, cx - half, cy - half + off, box, box);
                        g.DrawLines(pen,
                        [
                            new PointF(cx - half + off, cy - half),
                            new PointF(cx + half, cy - half),
                            new PointF(cx + half, cy + half - off)
                        ]);
                    }
                    else
                    {
                        g.DrawRectangle(pen, cx - half, cy - half, half * 2f, half * 2f);
                    }
                }
                else if (hit == HTCLOSE)
                {
                    g.DrawLine(pen, cx - half, cy - half, cx + half, cy + half);
                    g.DrawLine(pen, cx + half, cy - half, cx - half, cy + half);
                }
            }
        }

        return bmp;
    }

    protected static void BlitPremultipliedBitmap(Graphics target, Bitmap pargbBmp, int dstX, int dstY) =>
        BlitPremultipliedSubBitmap(target, pargbBmp, 0, 0, dstX, dstY, pargbBmp.Width, pargbBmp.Height);

    private static void BlitPremultipliedSubBitmap(
        Graphics target,
        Bitmap pargbBmp,
        int srcX,
        int srcY,
        int dstX,
        int dstY,
        int w,
        int h)
    {
        if (w <= 0 || h <= 0 || srcX >= pargbBmp.Width || srcY >= pargbBmp.Height)
        {
            return;
        }

        int copyW = Math.Min(w, pargbBmp.Width - srcX);
        int copyH = Math.Min(h, pargbBmp.Height - srcY);
        BitmapData data = pargbBmp.LockBits(
            new Rectangle(srcX, srcY, copyW, copyH),
            ImageLockMode.ReadOnly,
            PixelFormat.Format32bppPArgb);
        try
        {
            IntPtr hdcDst = target.GetHdc();
            try
            {
                var bmi = new BITMAPINFO
                {
                    bmiHeader = new BITMAPINFOHEADER
                    {
                        biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                        biWidth = copyW,
                        biHeight = -copyH,
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = 0
                    }
                };
                IntPtr hdcMem = CreateCompatibleDC(hdcDst);
                IntPtr hBmp = CreateDIBSection(hdcMem, ref bmi, DIB_RGB_COLORS, out IntPtr pvBits, IntPtr.Zero, 0);
                IntPtr oldBmp = SelectObject(hdcMem, hBmp);
                try
                {
                    int rowBytes = copyW * 4;
                    byte[] raw = new byte[rowBytes];
                    for (int row = 0; row < copyH; row++)
                    {
                        Marshal.Copy(IntPtr.Add(data.Scan0, row * data.Stride), raw, 0, rowBytes);
                        Marshal.Copy(raw, 0, IntPtr.Add(pvBits, row * rowBytes), rowBytes);
                    }

                    _ = BitBlt(hdcDst, dstX, dstY, copyW, copyH, hdcMem, 0, 0, SRCCOPY);
                }
                finally
                {
                    _ = SelectObject(hdcMem, oldBmp);
                    _ = DeleteObject(hBmp);
                    _ = DeleteDC(hdcMem);
                }
            }
            finally
            {
                target.ReleaseHdc(hdcDst);
            }
        }
        finally
        {
            pargbBmp.UnlockBits(data);
        }
    }

    private void ToggleMaximize()
    {
        WindowState = WindowState == FormWindowState.Maximized
            ? FormWindowState.Normal
            : FormWindowState.Maximized;
    }

    private int HitTestCaptionStrip(Point clientPt)
    {
        Rectangle cap = GetCaptionStripRect();
        if (!cap.Contains(clientPt))
        {
            return 0;
        }

        int relX = clientPt.X - cap.Left;
        if (_isLiquidGlass)
        {
            float scale = DeviceDpi / 96.0f;
            float padX = 9f * scale;
            float pillW = Math.Max(48f * scale, cap.Width - padX * 2f);
            float slotW = pillW / 3f;
            int split1 = (int)Math.Round(padX + slotW);
            int split2 = (int)Math.Round(padX + slotW * 2f);
            if (relX < split1)
            {
                return HTMINBUTTON;
            }

            if (relX < split2)
            {
                return HTMAXBUTTON;
            }

            return HTCLOSE;
        }

        int btnW = cap.Width / 3;
        if (relX < btnW)
        {
            return HTMINBUTTON;
        }

        if (relX < btnW * 2)
        {
            return HTMAXBUTTON;
        }

        return HTCLOSE;
    }

    private void UpdateCaptionVisualState(int hover, int pressed)
    {
        if (_hoverHitCode == hover && _pressedHitCode == pressed)
        {
            return;
        }

        _hoverHitCode = hover;
        _pressedHitCode = pressed;
        Invalidate(GetCaptionStripRect(), false);
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            // WM_NCPAINT must reach DefWindowProc. Swallowing it makes DWM turn off non-client
            // rendering for this window (DWMWA_NCRENDERING_ENABLED flips to 0 right after first show),
            // so the invisible resize borders become a visible classic frame and the native caption
            // icon/title ghost through behind the WebView header. WM_NCCALCSIZE already removes the
            // caption band, so there is no native caption left for DefWindowProc to paint.
            case WM_NCACTIVATE:
            {
                _isWindowActive = m.WParam != IntPtr.Zero;
                m.LParam = new IntPtr(-1);
                base.WndProc(ref m);
                Invalidate(GetCaptionStripRect(), false);
                return;
            }
            case WM_NCUAHDRAWCAPTION:
            case WM_NCUAHDRAWFRAME:
            {
                m.Result = IntPtr.Zero;
                return;
            }
            case WM_SETTEXT:
            case WM_SETICON:
            {
                nint style = GetWindowLongPtrCompat(Handle, GWL_STYLE);
                bool visible = (style & WS_VISIBLE) != 0;
                if (visible)
                {
                    _ = SetWindowLongPtrCompat(Handle, GWL_STYLE, (IntPtr)(style & ~WS_VISIBLE));
                }

                base.WndProc(ref m);

                if (visible)
                {
                    _ = SetWindowLongPtrCompat(Handle, GWL_STYLE, (IntPtr)style);
                }

                Invalidate(GetCaptionStripRect(), false);
                return;
            }
            case WM_NCCALCSIZE when m.WParam != IntPtr.Zero:
            {
                var nc = Marshal.PtrToStructure<NCCALCSIZE_PARAMS>(m.LParam);
                int origTop = nc.rgrc0.Top;
                base.WndProc(ref m);

                nc = Marshal.PtrToStructure<NCCALCSIZE_PARAMS>(m.LParam);
                if (IsZoomed(Handle))
                {
                    uint dpi = GetDpiForWindow(Handle);
                    int frameY = GetSystemMetricsForDpi(SM_CYSIZEFRAME, dpi)
                               + GetSystemMetricsForDpi(SM_CXPADDEDBORDER, dpi);
                    nc.rgrc0.Top = origTop + frameY;
                }
                else
                {
                    nc.rgrc0.Top = origTop;
                }

                Marshal.StructureToPtr(nc, m.LParam, false);
                m.Result = IntPtr.Zero;
                return;
            }
            case WM_NCHITTEST:
            {
                int screenX = unchecked((short)((long)m.LParam & 0xFFFF));
                int screenY = unchecked((short)(((long)m.LParam >> 16) & 0xFFFF));
                Point clientPt = PointToClient(new Point(screenX, screenY));
                int topBandH = GetTopResizeHeight();

                if (topBandH > 0 && clientPt.Y >= 0 && clientPt.Y < topBandH)
                {
                    int cornerMargin = Math.Max(10, topBandH * 2);
                    if (clientPt.X < cornerMargin)
                    {
                        m.Result = (IntPtr)HTTOPLEFT;
                    }
                    else if (clientPt.X >= ClientSize.Width - cornerMargin)
                    {
                        m.Result = (IntPtr)HTTOPRIGHT;
                    }
                    else
                    {
                        m.Result = (IntPtr)HTTOP;
                    }

                    return;
                }

                int capHit = HitTestCaptionStrip(clientPt);
                if (capHit != 0)
                {
                    m.Result = (IntPtr)capHit;
                    return;
                }

                if (!_hasExternalHeader)
                {
                    int headerH = (int)Math.Round(38 * (DeviceDpi / 96.0f));
                    if (clientPt.Y >= 0 && clientPt.Y < headerH)
                    {
                        m.Result = (IntPtr)HTCAPTION;
                        return;
                    }
                }

                base.WndProc(ref m);
                return;
            }
            case WM_NCMOUSEMOVE:
            {
                int hit = (int)m.WParam;
                if (hit is HTMINBUTTON or HTMAXBUTTON or HTCLOSE)
                {
                    UpdateCaptionVisualState(hit, _pressedHitCode);
                    if (!_trackingNcLeave)
                    {
                        var tme = new TRACKMOUSEEVENT
                        {
                            cbSize = Marshal.SizeOf<TRACKMOUSEEVENT>(),
                            dwFlags = TME_LEAVE | TME_NONCLIENT,
                            hwndTrack = Handle
                        };
                        _ = TrackMouseEvent(ref tme);
                        _trackingNcLeave = true;
                    }

                    m.Result = IntPtr.Zero;
                    return;
                }

                UpdateCaptionVisualState(0, _pressedHitCode);
                m.Result = IntPtr.Zero;
                return;
            }
            case WM_NCMOUSELEAVE:
            {
                _trackingNcLeave = false;
                UpdateCaptionVisualState(0, 0);
                m.Result = IntPtr.Zero;
                return;
            }
            case WM_NCLBUTTONDOWN:
            {
                int hit = (int)m.WParam;
                if (hit is HTMINBUTTON or HTMAXBUTTON or HTCLOSE)
                {
                    UpdateCaptionVisualState(_hoverHitCode, hit);
                    m.Result = IntPtr.Zero;
                    return;
                }

                break;
            }
            case WM_NCLBUTTONUP:
            {
                int hit = (int)m.WParam;
                if (hit is HTMINBUTTON or HTMAXBUTTON or HTCLOSE)
                {
                    int wasPressed = _pressedHitCode;
                    UpdateCaptionVisualState(_hoverHitCode, 0);
                    if (wasPressed == hit)
                    {
                        if (hit == HTMINBUTTON)
                        {
                            WindowState = FormWindowState.Minimized;
                        }
                        else if (hit == HTMAXBUTTON)
                        {
                            ToggleMaximize();
                        }
                        else if (hit == HTCLOSE)
                        {
                            Close();
                        }
                    }

                    m.Result = IntPtr.Zero;
                    return;
                }
                else if (_pressedHitCode != 0)
                {
                    UpdateCaptionVisualState(_hoverHitCode, 0);
                }

                break;
            }
            case WM_SIZE:
            {
                base.WndProc(ref m);
                int topH = GetTopResizeHeight();
                if (_isLiquidGlass && topH > 0 && ClientSize.Width > 0)
                {
                    Invalidate(new Rectangle(0, 0, ClientSize.Width, topH), false);
                }

                Invalidate(GetCaptionStripRect(), false);
                return;
            }
        }

        base.WndProc(ref m);
    }

    private static void ApplyDwmAttributes(IntPtr hwnd, string backdrop, bool dark)
    {
        int darkVal = dark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkVal, sizeof(int));

        int corner = DWMWCP_ROUND;
        _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

        int type = backdrop switch
        {
            "mica" => DWMSBT_MAINWINDOW,
            "tabbed" => DWMSBT_TABBEDWINDOW,
            "acrylic" => DWMSBT_TRANSIENTWINDOW,
            _ => DWMSBT_NONE
        };
        _ = DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref type, sizeof(int));

        MARGINS margins = backdrop == "solid"
            ? new MARGINS { cxLeftWidth = 0, cxRightWidth = 0, cyTopHeight = 0, cyBottomHeight = 0 }
            : new MARGINS { cxLeftWidth = -1, cxRightWidth = -1, cyTopHeight = -1, cyBottomHeight = -1 };
        _ = DwmExtendFrameIntoClientArea(hwnd, ref margins);
    }

    private const int WM_SIZE = 0x0005;
    private const int WM_SETTEXT = 0x000C;
    private const int WM_SETICON = 0x0080;
    private const int WM_NCCALCSIZE = 0x0083;
    private const int WM_NCHITTEST = 0x0084;
    private const int WM_NCACTIVATE = 0x0086;
    private const int WM_NCUAHDRAWCAPTION = 0x00AE;
    private const int WM_NCUAHDRAWFRAME = 0x00AF;
    private const int WM_NCMOUSEMOVE = 0x00A0;
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int WM_NCLBUTTONUP = 0x00A2;
    private const int WM_NCMOUSELEAVE = 0x02A2;

    private const int GWL_STYLE = -16;
    private const nint WS_VISIBLE = 0x10000000;
    private const int WS_SYSMENU = 0x00080000;

    private const int HTCAPTION = 2;
    private const int HTMINBUTTON = 8;
    private const int HTMAXBUTTON = 9;
    private const int HTTOP = 12;
    private const int HTTOPLEFT = 13;
    private const int HTTOPRIGHT = 14;
    private const int HTCLOSE = 20;

    private const int SM_CYSIZEFRAME = 33;
    private const int SM_CXPADDEDBORDER = 92;

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMWCP_ROUND = 2;
    private const int DWMSBT_NONE = 1;
    private const int DWMSBT_MAINWINDOW = 2;
    private const int DWMSBT_TRANSIENTWINDOW = 3;
    private const int DWMSBT_TABBEDWINDOW = 4;

    private const int BLACK_BRUSH = 4;
    private const uint SRCCOPY = 0x00CC0020;
    private const uint DIB_RGB_COLORS = 0;
    private const uint TME_LEAVE = 0x00000002;
    private const uint TME_NONCLIENT = 0x00000010;

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS
    {
        public int cxLeftWidth;
        public int cxRightWidth;
        public int cyTopHeight;
        public int cyBottomHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NCCALCSIZE_PARAMS
    {
        public RECT rgrc0;
        public RECT rgrc1;
        public RECT rgrc2;
        public IntPtr lppos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TRACKMOUSEEVENT
    {
        public int cbSize;
        public uint dwFlags;
        public IntPtr hwndTrack;
        public uint dwHoverTime;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("gdi32.dll")]
    private static extern int ExcludeClipRect(IntPtr hdc, int left, int top, int right, int bottom);

    [DllImport("gdi32.dll")]
    private static extern int SelectClipRgn(IntPtr hdc, IntPtr region);

    [DllImport("user32.dll")]
    private static extern int FillRect(IntPtr hDC, ref RECT lprc, IntPtr hbr);

    [DllImport("gdi32.dll")]
    private static extern IntPtr GetStockObject(int fnObject);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr ho);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(
        IntPtr hdc,
        ref BITMAPINFO pbmi,
        uint usage,
        out IntPtr ppvBits,
        IntPtr hSection,
        uint offset);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(
        IntPtr hdc,
        int x,
        int y,
        int cx,
        int cy,
        IntPtr hdcSrc,
        int x1,
        int y1,
        uint rop);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TrackMouseEvent(ref TRACKMOUSEEVENT lpEventTrack);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern IntPtr GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern IntPtr SetWindowLong32(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    private static IntPtr GetWindowLongPtrCompat(IntPtr hWnd, int nIndex) =>
        IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : GetWindowLong32(hWnd, nIndex);

    private static IntPtr SetWindowLongPtrCompat(IntPtr hWnd, int nIndex, IntPtr dwNewLong) =>
        IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong) : SetWindowLong32(hWnd, nIndex, dwNewLong);
}
