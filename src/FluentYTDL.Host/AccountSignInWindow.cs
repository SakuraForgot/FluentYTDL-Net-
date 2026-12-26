using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using FluentYTDL.Contracts.Tasks;
using Microsoft.Web.WebView2.WinForms;

namespace FluentYTDL.Host;

/// <summary>Everything the sign-in window says, in one language.</summary>
internal sealed record SignInTexts(
    string TitleAdd,
    string TitleAgain,
    string Preparing,
    string Privacy,
    string XHint,
    string ImportLink,
    string Reading,
    string Added,
    string SignedInPlain,
    string FailedTitle,
    string FailedMessage,
    string Retry,
    string ProxySettings,
    string OtherTitle,
    string OtherMessage,
    string OtherAccept,
    string OtherReject)
{
    public static SignInTexts For(string language) => language == "zh-CN" ? Chinese : English;

    private static readonly SignInTexts Chinese = new(
        TitleAdd: "登录 {0}",
        TitleAgain: "重新登录 {0}",
        Preparing: "正在打开登录页面…",
        Privacy: "登录信息只保存在这台电脑",
        XHint: "请用账号密码登录，不支持 Google / Apple 快捷登录",
        ImportLink: "改用 Cookie 导入",
        Reading: "登录成功，正在读取账号信息…",
        Added: "已登录，可以开始使用了",
        SignedInPlain: "登录成功",
        FailedTitle: "无法打开登录页面",
        FailedMessage: "请检查网络连接。需要代理才能访问时，请确认代理已开启且设置正确。",
        Retry: "重试",
        ProxySettings: "代理设置",
        OtherTitle: "这是另一个账号",
        OtherMessage: "你要重新登录的是“{0}”，刚才登录的是“{1}”。",
        OtherAccept: "添加为新账号",
        OtherReject: "换个账号登录");

    private static readonly SignInTexts English = new(
        TitleAdd: "Sign in to {0}",
        TitleAgain: "Sign in to {0} again",
        Preparing: "Opening the sign-in page…",
        Privacy: "Your sign-in stays on this computer",
        XHint: "Use your password. Google and Apple sign-in do not work here",
        ImportLink: "Import cookies instead",
        Reading: "Signed in. Reading account details…",
        Added: "Signed in and ready to use",
        SignedInPlain: "Signed in",
        FailedTitle: "The sign-in page did not open",
        FailedMessage: "Check your connection. If you need a proxy to reach this site, make sure it is running and set up correctly.",
        Retry: "Try again",
        ProxySettings: "Proxy settings",
        OtherTitle: "This is a different account",
        OtherMessage: "You wanted to sign in to “{0}” again, but signed in as “{1}”.",
        OtherAccept: "Add as new account",
        OtherReject: "Use another account");
}

internal sealed record SignInPalette(
    bool Dark, Color Surface, Color Field, Color Line, Color Text, Color Muted, Color Accent, Color OnAccent, Color Critical, bool Round)
{
    /// <summary>Keep in step with the --accent values in styles.css.</summary>
    public static SignInPalette For(bool dark, bool glass) => dark
        ? new(true, Color.FromArgb(28, 28, 31), Color.FromArgb(44, 44, 48), Color.FromArgb(54, 54, 58), Color.FromArgb(243, 243, 243), Color.FromArgb(165, 165, 172),
            glass ? Color.FromArgb(10, 132, 255) : Color.FromArgb(63, 203, 214), glass ? Color.White : Color.Black, Color.FromArgb(255, 122, 112), glass)
        : new(false, Color.FromArgb(249, 249, 251), Color.White, Color.FromArgb(226, 226, 230), Color.FromArgb(27, 27, 30), Color.FromArgb(98, 98, 105),
            glass ? Color.FromArgb(0, 122, 255) : Color.FromArgb(0, 131, 143), Color.White, Color.FromArgb(196, 43, 28), glass);
}

/// <summary>
/// The sign-in window around the real Google or X page: an address the user can check, a progress line,
/// and the app's own pages for loading, success and failure. It never touches the site's page.
/// </summary>
internal sealed class AccountSignInWindow : ModernChromeForm
{
    private readonly AddressBar _address;
    private readonly ProgressLine _progress;
    private readonly StatusPage _status;
    private readonly Footer _footer;
    private bool _sizing;

    public AccountSignInWindow(Form owner, AccountPlatformKind platform, bool again, SignInTexts texts, SignInPalette palette, bool glass)
    {
        string site = platform == AccountPlatformKind.X ? "X" : "YouTube";
        Text = string.Format(System.Globalization.CultureInfo.CurrentCulture, again ? texts.TitleAgain : texts.TitleAdd, site);
        Icon = owner.Icon;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        SetThemeAndBackdrop(palette.Dark, "mica");

        WebView = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = palette.Surface };
        _status = new StatusPage(palette) { Dock = DockStyle.Fill };
        var body = new Panel { Dock = DockStyle.Fill, BackColor = palette.Surface };
        body.Controls.Add(_status);
        body.Controls.Add(WebView);
        _progress = new ProgressLine(palette) { Dock = DockStyle.Top };
        _address = new AddressBar(palette) { Dock = DockStyle.Top };
        _footer = new Footer(palette, platform == AccountPlatformKind.X ? texts.XHint : texts.Privacy, texts.ImportLink) { Dock = DockStyle.Bottom };
        _footer.LinkClicked += () => ImportRequested?.Invoke();
        Controls.Add(body);
        Controls.Add(_progress);
        Controls.Add(_address);
        Controls.Add(_footer);

        float scale = owner.DeviceDpi / 96f;
        Rectangle area = Screen.FromControl(owner).WorkingArea;
        Size = new Size(
            Math.Min((int)(520 * scale), area.Width),
            Math.Min((int)(720 * scale), area.Height));
        MinimumSize = new Size((int)(420 * scale), (int)(480 * scale));
        Location = new Point(
            Math.Clamp(owner.Left + (owner.Width - Width) / 2, area.Left, Math.Max(area.Left, area.Right - Width)),
            Math.Clamp(owner.Top + (owner.Height - Height) / 2, area.Top, Math.Max(area.Top, area.Bottom - Height)));
        ApplyMetrics();
        ShowStatus(texts.Preparing);
        SetLoading(true);
    }

    public WebView2 WebView { get; }

    public event Action? ImportRequested;

    public void SetAddress(string url) => _address.SetUrl(url);

    public void SetLoading(bool loading) => _progress.Running = loading;

    /// <summary>Uncovers the site's page.</summary>
    public void ShowPage()
    {
        _status.Visible = false;
        WebView.Focus();
    }

    public void ShowStatus(string title, string? message = null, Image? avatar = null, string? initial = null)
    {
        _status.Set(title, message, avatar, initial, null, null, null);
        Cover();
    }

    /// <returns>True for the first button, false for the second, null when the window closes first.</returns>
    public async Task<bool?> AskAsync(string title, string message, string accept, string reject, bool isError = false)
    {
        var answer = new TaskCompletionSource<bool?>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnClosed(object? sender, FormClosedEventArgs e) => answer.TrySetResult(null);
        FormClosed += OnClosed;
        _status.Set(title, message, null, isError ? "!" : null, accept, reject, accepted => answer.TrySetResult(accepted));
        Cover();
        bool? result = await answer.Task;
        FormClosed -= OnClosed;
        return result;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        ApplyMetrics();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ApplyMetrics();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        ApplyMetrics();
    }

    private void Cover()
    {
        _status.Visible = true;
        _status.BringToFront();
    }

    private void ApplyMetrics()
    {
        if (_sizing || _footer is null)
        {
            return;
        }

        _sizing = true;
        float scale = DeviceDpi / 96f;
        Padding = new Padding(0, GetCaptionStripRect().Height + 1, 0, 0);
        _address.Height = (int)(44 * scale);
        _progress.Height = Math.Max(2, (int)(2 * scale));
        _footer.Height = (int)(40 * scale);
        _sizing = false;
    }

    /// <summary>
    /// The DWM frame reaches under the whole client area, so whatever plain GDI paints comes out see-through.
    /// Everything is drawn into an opaque picture instead, text included (no TextRenderer here).
    /// </summary>
    private abstract class Painted : Control
    {
        protected Painted(SignInPalette palette)
        {
            Palette = palette;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = palette.Surface;
        }

        protected SignInPalette Palette { get; }

        protected abstract void Draw(Graphics g);

        protected sealed override void OnPaintBackground(PaintEventArgs e)
        {
        }

        protected sealed override void OnPaint(PaintEventArgs e)
        {
            if (Width <= 0 || Height <= 0)
            {
                return;
            }

            using var picture = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(picture))
            {
                g.Clear(Palette.Surface);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                Draw(g);
            }

            BlitPremultipliedBitmap(e.Graphics, picture, 0, 0);
        }

        protected static void DrawText(Graphics g, string? text, Font font, RectangleF box, Color color, StringAlignment align = StringAlignment.Near, bool wrap = false)
        {
            using var format = new StringFormat(StringFormat.GenericTypographic)
            {
                Alignment = align,
                LineAlignment = wrap ? StringAlignment.Near : StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter,
            };
            if (!wrap)
            {
                format.FormatFlags |= StringFormatFlags.NoWrap;
            }

            using var brush = new SolidBrush(color);
            g.DrawString(text, font, brush, box, format);
        }

        protected static float TextWidth(Graphics g, string text, Font font) =>
            g.MeasureString(text, font, PointF.Empty, StringFormat.GenericTypographic).Width;

        protected float Dip(float value) => value * DeviceDpi / 96f;

        protected Font FontOf(float size, FontStyle style = FontStyle.Regular) => new("Microsoft YaHei UI", Dip(size), style, GraphicsUnit.Pixel);

        protected static GraphicsPath Rounded(RectangleF r, float radius)
        {
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            var path = new GraphicsPath();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    /// <summary>Shows where the page really comes from. Read-only.</summary>
    private sealed class AddressBar(SignInPalette palette) : Painted(palette)
    {
        private Uri? _url;

        public void SetUrl(string url)
        {
            _url = Uri.TryCreate(url, UriKind.Absolute, out Uri? parsed) && parsed.Host.Length > 0 ? parsed : null;
            AccessibleName = _url?.IdnHost;
            Invalidate();
        }

        protected override void Draw(Graphics g)
        {
            var field = new RectangleF(Dip(12), Dip(7), Width - Dip(24), Height - Dip(14));
            using (GraphicsPath path = Rounded(field, Palette.Round ? field.Height / 2 : Dip(4)))
            using (var fill = new SolidBrush(Palette.Field))
            using (var line = new Pen(Palette.Line))
            {
                g.FillPath(fill, path);
                g.DrawPath(line, path);
            }

            if (_url is null)
            {
                return;
            }

            float x = field.X + Dip(12);
            if (_url.Scheme == Uri.UriSchemeHttps)
            {
                using var icons = new Font("Segoe MDL2 Assets", Dip(12), GraphicsUnit.Pixel);
                DrawText(g, "\uE72E", icons, new RectangleF(x, field.Y, Dip(16), field.Height), Palette.Muted);
                x += Dip(20);
            }

            // The host as the network sees it, so look-alike letters show up as xn--.
            using Font font = FontOf(12.5f);
            string host = _url.IdnHost;
            float hostWidth = TextWidth(g, host, font);
            float right = field.Right - Dip(12);
            DrawText(g, host, font, new RectangleF(x, field.Y, Math.Min(hostWidth + 1, right - x), field.Height), Palette.Text);
            x += hostWidth + 1;
            if (x < right && _url.AbsolutePath != "/")
            {
                DrawText(g, _url.AbsolutePath, font, new RectangleF(x, field.Y, right - x, field.Height), Palette.Muted);
            }
        }
    }

    private sealed class ProgressLine : Painted
    {
        private readonly System.Windows.Forms.Timer _timer = new() { Interval = 16 };

        public ProgressLine(SignInPalette palette) : base(palette) => _timer.Tick += (_, _) => Invalidate();

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool Running
        {
            get => _timer.Enabled;
            set
            {
                _timer.Enabled = value;
                Invalidate();
            }
        }

        protected override void Draw(Graphics g)
        {
            using (var line = new SolidBrush(Palette.Line))
            {
                g.FillRectangle(line, 0, Height - 1, Width, 1);
            }

            if (Running)
            {
                float t = Environment.TickCount64 % 1400 / 1400f;
                float length = Width * 0.35f;
                using var accent = new SolidBrush(Palette.Accent);
                g.FillRectangle(accent, -length + (Width + length) * t, 0, length, Height);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class Footer : Painted
    {
        private readonly string _note;
        private readonly LinkText _link;

        public Footer(SignInPalette palette, string note, string link) : base(palette)
        {
            _note = note;
            _link = new LinkText(palette) { Text = link };
            _link.Click += (_, _) => LinkClicked?.Invoke();
            Controls.Add(_link);
        }

        public event Action? LinkClicked;

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (_link is not null)
            {
                _link.Size = _link.FitSize();
                _link.Location = new Point(Width - _link.Width - (int)Dip(8), (Height - _link.Height) / 2);
            }
        }

        protected override void Draw(Graphics g)
        {
            using var line = new Pen(Palette.Line);
            g.DrawLine(line, 0, 0, Width, 0);
            using Font font = FontOf(12);
            float left = Dip(14);
            DrawText(g, _note, font, new RectangleF(left, 0, _link.Left - left - Dip(4), Height), Palette.Muted);
        }
    }

    private sealed class StatusPage : Painted
    {
        private readonly PillButton _accept;
        private readonly PillButton _reject;
        private string _title = string.Empty;
        private string? _message;
        private string? _initial;
        private Image? _avatar;
        private Action<bool>? _onAnswer;

        public StatusPage(SignInPalette palette) : base(palette)
        {
            _accept = new PillButton(palette, primary: true);
            _reject = new PillButton(palette, primary: false);
            _accept.Click += (_, _) => _onAnswer?.Invoke(true);
            _reject.Click += (_, _) => _onAnswer?.Invoke(false);
            Controls.Add(_accept);
            Controls.Add(_reject);
        }

        public void Set(string title, string? message, Image? avatar, string? initial, string? accept, string? reject, Action<bool>? onAnswer)
        {
            (_title, _message, _initial, _onAnswer) = (title, message, initial, onAnswer);
            if (!ReferenceEquals(_avatar, avatar))
            {
                _avatar?.Dispose();
                _avatar = avatar;
            }

            AccessibleName = title;
            _accept.Text = accept ?? string.Empty;
            _reject.Text = reject ?? string.Empty;
            _accept.Visible = accept is not null;
            _reject.Visible = reject is not null;
            PerformLayout();
            Invalidate();
            if (accept is not null)
            {
                _accept.Select();
            }
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (_reject is null)
            {
                return;
            }

            int gap = (int)Dip(8);
            _accept.Size = _accept.FitSize();
            _reject.Size = _reject.FitSize();
            int left = (Width - _accept.Width - gap - _reject.Width) / 2;
            int top = Height / 2 + (int)Dip(64);
            _reject.Location = new Point(left, top);
            _accept.Location = new Point(left + _reject.Width + gap, top);
        }

        protected override void Draw(Graphics g)
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            float size = Dip(76);
            var circle = new RectangleF((Width - size) / 2, Height / 2f - Dip(120), size, size);
            if (_avatar is not null || _initial is not null)
            {
                using GraphicsPath path = new();
                path.AddEllipse(circle);
                if (_avatar is not null)
                {
                    // A textured fill keeps the edge smooth; a clip would leave it jagged.
                    using var picture = new TextureBrush(_avatar, WrapMode.Clamp);
                    picture.TranslateTransform(circle.X, circle.Y);
                    picture.ScaleTransform(size / _avatar.Width, size / _avatar.Height);
                    g.FillPath(picture, path);
                }
                else
                {
                    using var fill = new SolidBrush(_initial == "!" ? Palette.Critical : Palette.Accent);
                    g.FillPath(fill, path);
                    using Font letter = FontOf(32, FontStyle.Bold);
                    DrawText(g, _initial, letter, circle, _initial == "!" ? Color.White : Palette.OnAccent, StringAlignment.Center);
                }
            }

            float margin = Dip(40);
            var titleBox = new RectangleF(margin, Height / 2f - Dip(28), Width - margin * 2, Dip(30));
            using (Font title = FontOf(18, FontStyle.Bold))
            {
                DrawText(g, _title, title, titleBox, Palette.Text, StringAlignment.Center);
            }

            if (_message is not null)
            {
                using Font text = FontOf(13);
                DrawText(g, _message, text, new RectangleF(margin, titleBox.Bottom + Dip(4), titleBox.Width, Dip(56)), Palette.Muted, StringAlignment.Center, wrap: true);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _avatar?.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class PillButton(SignInPalette palette, bool primary) : ButtonBase(palette)
    {
        public Size FitSize() => new(Math.Max((int)Dip(96), MeasureLabel(13) + (int)Dip(28)), (int)Dip(34));

        protected override void Draw(Graphics g)
        {
            var box = new RectangleF(1.5f, 1.5f, Width - 4, Height - 4);
            Color fill = primary ? Palette.Accent : Palette.Field;
            if (Hovered)
            {
                fill = primary ? ControlPaint.Light(fill, 0.1f) : Palette.Line;
            }

            bool marked = Focused && ShowFocusCues;
            using (GraphicsPath path = Rounded(box, Palette.Round ? box.Height / 2 : Dip(4)))
            using (var brush = new SolidBrush(fill))
            using (var line = new Pen(marked ? Palette.Text : primary ? fill : Palette.Line, marked ? 2 : 1))
            {
                g.FillPath(brush, path);
                g.DrawPath(line, path);
            }

            using Font font = FontOf(13);
            DrawText(g, Text, font, ClientRectangle, primary ? Palette.OnAccent : Palette.Text, StringAlignment.Center);
        }
    }

    private sealed class LinkText(SignInPalette palette) : ButtonBase(palette)
    {
        public Size FitSize() => new(MeasureLabel(12) + (int)Dip(12), (int)Dip(26));

        protected override void Draw(Graphics g)
        {
            using Font font = FontOf(12, Hovered || (Focused && ShowFocusCues) ? FontStyle.Underline : FontStyle.Regular);
            DrawText(g, Text, font, ClientRectangle, Palette.Accent, StringAlignment.Center);
        }
    }

    private abstract class ButtonBase : Painted, IButtonControl
    {
        protected ButtonBase(SignInPalette palette) : base(palette)
        {
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.PushButton;
        }

        protected bool Hovered { get; private set; }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public DialogResult DialogResult { get; set; }

        protected int MeasureLabel(float size)
        {
            using Font font = FontOf(size);
            using var picture = new Bitmap(1, 1);
            using Graphics g = Graphics.FromImage(picture);
            return (int)Math.Ceiling(TextWidth(g, Text, font));
        }

        public void NotifyDefault(bool value) => Invalidate();

        public void PerformClick() => OnClick(EventArgs.Empty);

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            Hovered = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            Hovered = false;
            Invalidate();
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            Invalidate();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            Invalidate();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode is Keys.Enter or Keys.Space)
            {
                e.Handled = true;
                PerformClick();
            }
        }

        protected override bool IsInputKey(Keys keyData) => keyData == Keys.Enter || base.IsInputKey(keyData);
    }
}
