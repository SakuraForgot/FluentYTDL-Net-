using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Ipc;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Serialization;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Toolchain;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Routing;
using FluentYTDL.Core.Runtime;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace FluentYTDL.Host;

internal sealed class MainForm : ModernChromeForm
{
    private const int WmClipboardUpdate = 0x031D;
    private const uint PwRenderFullContent = 0x00000002;
    private const uint MonitorDefaultToNearest = 2;
    private const int MdtEffectiveDpi = 0;
    private const string VirtualHostName = "app.fluentytdl.example";

    private readonly AppHostController _controller;
    private readonly bool _isPrimary;
    private readonly WebView2 _webView;
    private readonly TaskCompletionSource _readyTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly System.Windows.Forms.Timer _clipboardDebounceTimer;

    private Rectangle _captionStripRect;
    private NotifyIcon? _trayIcon;
    private ToolStripMenuItem? _clipboardMenuItem;
    private bool _forceExit;
    private bool _clipboardListenerActive;
    private string _pendingClipboardText = string.Empty;
    private string _lastBroadcastClipboardText = string.Empty;
    private double? _lastNormalLogicalWidth;
    private double? _lastNormalLogicalHeight;
    private FormWindowState _lastRecordedWindowState = FormWindowState.Normal;
    private bool _initialSizingApplied;

    public MainForm(AppHostController controller, string route = "main")
    {
        _controller = controller;
        Route = route;

        bool isPrimary = string.Equals(route, "main", StringComparison.OrdinalIgnoreCase);
        _isPrimary = isPrimary;
        AppSettings initialSettings = _controller.Settings.GetSnapshot();
        bool isDark = SystemAppearance.ResolveIsDark(initialSettings.Theme);
        string backdrop = MapBackdropName(initialSettings.Backdrop);
        SetThemeAndBackdrop(
            isDark,
            backdrop,
            isLiquidGlass: initialSettings.UiMaterial == UiMaterialKind.LiquidGlass,
            flatAmbient: initialSettings.AmbientMode != AmbientModeKind.Aurora);

        Text = route switch
        {
            "notifications" => "FluentYTDL · 通知中心",
            "inspector" => "FluentYTDL · 媒体结构检查器",
            _ => "FluentYTDL",
        };
        Point cursorPt = Cursor.Position;
        Rectangle workArea = Screen.FromPoint(cursorPt).WorkingArea;
        if (workArea.Width <= 0 || workArea.Height <= 0)
        {
            workArea = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        }

        int targetDpi = QueryMonitorDpi(cursorPt);

        WindowSizingResult metrics;
        bool savedMaximized = false;
        if (isPrimary)
        {
            double? savedLogicalW = null;
            double? savedLogicalH = null;
            if (!_controller.HeadlessMode)
            {
                (savedLogicalW, savedLogicalH, savedMaximized) = LoadSavedWindowState();
            }

            metrics = WindowSizingCalculator.ComputePrimaryWindow(
                workArea.Left,
                workArea.Top,
                workArea.Width,
                workArea.Height,
                targetDpi,
                savedLogicalW,
                savedLogicalH);
        }
        else
        {
            metrics = WindowSizingCalculator.ComputeDetachedWindow(
                workArea.Left,
                workArea.Top,
                workArea.Width,
                workArea.Height,
                targetDpi);
        }

        StartPosition = FormStartPosition.Manual;
        MinimumSize = new Size(metrics.MinWidth, metrics.MinHeight);
        Bounds = new Rectangle(metrics.Left, metrics.Top, metrics.Width, metrics.Height);
        _lastNormalLogicalWidth = metrics.Width / metrics.Scale;
        _lastNormalLogicalHeight = metrics.Height / metrics.Scale;
        if (isPrimary && savedMaximized && !_controller.HeadlessMode)
        {
            WindowState = FormWindowState.Maximized;
            _lastRecordedWindowState = FormWindowState.Maximized;
        }
        _initialSizingApplied = true;

        try
        {
            string? exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
            {
                Icon = Icon.ExtractAssociatedIcon(exePath);
            }
        }
        catch
        {
            // Keep default icon if extraction fails.
        }

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.Transparent,
        };
        Controls.Add(_webView);

        _clipboardDebounceTimer = new System.Windows.Forms.Timer { Interval = 350 };
        _clipboardDebounceTimer.Tick += OnClipboardDebounceTick;

        ResizeEnd += (_, _) => PersistWindowState();
        SizeChanged += OnFormSizeChanged;
        Activated += (_, _) => PostWindowState(isActive: true);
        Deactivate += (_, _) => PostWindowState(isActive: false);

        if (isPrimary && !_controller.HeadlessMode)
        {
            InitializeTrayIcon();
        }

        _controller.RegisterWindow(this, isPrimary);
    }

    public string Route { get; }

    public Task WaitReadyAsync() => _readyTcs.Task;

    public CoreWebView2? CoreWebView => _webView.CoreWebView2;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (string.Equals(Route, "main", StringComparison.OrdinalIgnoreCase) && !_controller.HeadlessMode)
        {
            _clipboardListenerActive = AddClipboardFormatListener(Handle);
        }
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try
        {
            await InitializeWebViewAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            if (!_controller.HeadlessMode)
            {
                MessageBox.Show(
                    this,
                    $"WebView2 初始化失败: {ex.Message}",
                    "FluentYTDL",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }

            _readyTcs.TrySetException(ex);
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        PersistWindowState();

        if (!_forceExit
            && e.CloseReason == CloseReason.UserClosing
            && string.Equals(Route, "main", StringComparison.OrdinalIgnoreCase)
            && !_controller.HeadlessMode
            && _controller.Settings.GetSnapshot().CloseBehavior == WindowCloseBehavior.MinimizeToTray)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        if (_clipboardListenerActive && IsHandleCreated)
        {
            _ = RemoveClipboardFormatListener(Handle);
            _clipboardListenerActive = false;
        }

        _clipboardDebounceTimer.Dispose();
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }

        _controller.UnregisterWindow(this);
        base.OnFormClosed(e);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmClipboardUpdate && _clipboardListenerActive)
        {
            OnRawClipboardUpdated();
            m.Result = IntPtr.Zero;
            return;
        }

        if (SystemAppearance.IsAppearanceMessage(ref m))
        {
            _controller.NotifySystemAppearanceMaybeChanged();
        }

        base.WndProc(ref m);
    }

    public void RestoreFromTrayAndFocus()
    {
        if (!Visible)
        {
            Show();
        }

        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }

        Activate();
        BringToFront();
    }

    public void ForceExitApplication()
    {
        _forceExit = true;
        Close();
    }

    public void PostWireMessage(string wireType, JsonElement payloadElement)
    {
        if (IsDisposed || _webView.IsDisposed)
        {
            return;
        }

        void PostCore()
        {
            if (IsDisposed || _webView.IsDisposed || _webView.CoreWebView2 is null)
            {
                return;
            }

            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms))
            {
                writer.WriteStartObject();
                writer.WriteString("type", wireType);
                writer.WritePropertyName("payload");
                payloadElement.WriteTo(writer);
                writer.WriteEndObject();
            }

            string json = Encoding.UTF8.GetString(ms.ToArray());
            _webView.CoreWebView2.PostWebMessageAsJson(json);
        }

        if (InvokeRequired)
        {
            BeginInvoke(PostCore);
        }
        else
        {
            PostCore();
        }
    }

    public bool CaptureWindowPng(string outputPath)
    {
        if (IsDisposed || !IsHandleCreated || ClientSize.Width <= 0 || ClientSize.Height <= 0)
        {
            return false;
        }

        string? dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        using var bmp = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            IntPtr hdc = g.GetHdc();
            try
            {
                bool captured = PrintWindow(Handle, hdc, PwRenderFullContent);
                if (!captured)
                {
                    captured = PrintWindow(Handle, hdc, 0);
                }

                if (!captured)
                {
                    return false;
                }
            }
            finally
            {
                g.ReleaseHdc(hdc);
            }
        }

        bmp.Save(outputPath, ImageFormat.Png);
        return true;
    }

    private async Task InitializeWebViewAsync()
    {
        CoreWebView2Environment env = await _controller.GetUiEnvironmentAsync().ConfigureAwait(true);
        CoreWebView2ControllerOptions controllerOpts = env.CreateCoreWebView2ControllerOptions();
        await _webView.EnsureCoreWebView2Async(env, controllerOpts).ConfigureAwait(true);

        CoreWebView2 core = _webView.CoreWebView2;
        core.Settings.IsNonClientRegionSupportEnabled = true;
        core.Settings.AreDefaultContextMenusEnabled = true;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = true;
        core.Settings.AreDevToolsEnabled = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FLUENTYTDL_DEVTOOLS"));

        string? devServerUrl = Environment.GetEnvironmentVariable("FLUENTYTDL_DEV_SERVER_URL");
        string entryUrl;
        if (!string.IsNullOrWhiteSpace(devServerUrl))
        {
            string baseUri = devServerUrl.TrimEnd('/');
            entryUrl = Route == "main" ? baseUri : $"{baseUri}/#/detached/{Route}";
        }
        else
        {
            Directory.CreateDirectory(_controller.Paths.WwwRoot);
            core.SetVirtualHostNameToFolderMapping(
                VirtualHostName,
                _controller.Paths.WwwRoot,
                CoreWebView2HostResourceAccessKind.DenyCors);

            entryUrl = Route == "main"
                ? $"https://{VirtualHostName}/index.html"
                : $"https://{VirtualHostName}/index.html#/detached/{Route}";
        }

        core.WebMessageReceived += OnWebMessageReceived;
        core.ContentLoading += (_, _) => SetPageDim(0); // A new page starts without a dialog.
        core.NewWindowRequested += OnNewWindowRequested;
        core.PermissionRequested += OnPermissionRequested;
        UpdateWebViewRegion();
        core.Navigate(entryUrl);
    }

    private void OnPermissionRequested(object? sender, CoreWebView2PermissionRequestedEventArgs e)
    {
        if (e.PermissionKind == CoreWebView2PermissionKind.ClipboardRead && IsTrustedUiOrigin(e.Uri))
        {
            e.State = CoreWebView2PermissionState.Allow;
            e.Handled = true;
        }
    }

    private static bool IsTrustedUiOrigin(string? uriString)
    {
        if (!Uri.TryCreate(uriString, UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        if (uri.Scheme == Uri.UriSchemeHttps
            && string.Equals(uri.Host, VirtualHostName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string? devServerUrl = Environment.GetEnvironmentVariable("FLUENTYTDL_DEV_SERVER_URL");
        return !string.IsNullOrWhiteSpace(devServerUrl)
            && Uri.TryCreate(devServerUrl, UriKind.Absolute, out Uri? devUri)
            && Uri.Compare(uri, devUri, UriComponents.SchemeAndServer, UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) == 0;
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        args.Handled = true;
        if (Uri.TryCreate(args.Uri, UriKind.Absolute, out Uri? uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && !string.Equals(uri.Host, VirtualHostName, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = uri.ToString(), UseShellExecute = true });
            }
            catch
            {
                // Ignore blocked external browser launches.
            }
        }
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using JsonDocument outerDoc = JsonDocument.Parse(e.WebMessageAsJson);
            using JsonDocument? innerDoc = outerDoc.RootElement.ValueKind == JsonValueKind.String
                ? JsonDocument.Parse(string.IsNullOrWhiteSpace(outerDoc.RootElement.GetString()) ? "{}" : outerDoc.RootElement.GetString()!)
                : null;
            JsonElement root = innerDoc?.RootElement ?? outerDoc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out JsonElement typeEl))
            {
                return;
            }

            string msgType = typeEl.GetString() ?? string.Empty;
            root.TryGetProperty("payload", out JsonElement payload);

            switch (msgType)
            {
                case "chrome:ready":
                {
                    UpdateWebViewRegion();
                    WriteUpdateReadySentinel();
                    PostWindowState(isActive: Form.ActiveForm == this);
                    _readyTcs.TrySetResult();
                    break;
                }
                case "chrome:titlebarRects":
                {
                    TitlebarRectsPayload? rects = payload.Deserialize(AppJsonContext.Default.TitlebarRectsPayload);
                    if (rects?.CaptionSlot is { } slot)
                    {
                        double dpr = rects.Dpr > 0.1 ? rects.Dpr : DeviceDpi / 96.0;
                        int x = (int)Math.Round(slot.X * dpr);
                        int y = (int)Math.Round(slot.Y * dpr);
                        int w = Math.Max(0, ClientSize.Width - x);
                        int h = (int)Math.Round(slot.Height * dpr);
                        _captionStripRect = new Rectangle(x, y, w, h);
                        SetCaptionSlotRect(_captionStripRect);
                        UpdateWebViewRegion();
                    }

                    break;
                }
                case "chrome:appearanceFade":
                    OnPageFadeStarted();
                    break;
                case "chrome:pageDim":
                {
                    if (payload.Deserialize(AppJsonContext.Default.PageDimPayload) is { } dim)
                    {
                        SetPageDim(dim.Amount);
                    }

                    break;
                }
                case "chrome:windowAction":
                {
                    WindowActionPayload? act = payload.Deserialize(AppJsonContext.Default.WindowActionPayload);
                    switch (act?.Action)
                    {
                        case "minimize":
                            WindowState = FormWindowState.Minimized;
                            break;
                        case "toggleMaximize":
                            WindowState = WindowState == FormWindowState.Maximized
                                ? FormWindowState.Normal
                                : FormWindowState.Maximized;
                            break;
                        case "close":
                            Close();
                            break;
                    }

                    break;
                }
                case "ipc:cancel":
                {
                    IpcCancelEnvelope? cancel = payload.Deserialize(AppJsonContext.Default.IpcCancelEnvelope);
                    if (cancel is not null && !string.IsNullOrWhiteSpace(cancel.CancelRequestId))
                    {
                        _controller.CancelInFlightRequest(cancel.CancelRequestId);
                    }

                    break;
                }
                case "ipc:request":
                {
                    IpcRequestEnvelope? request = payload.Deserialize(AppJsonContext.Default.IpcRequestEnvelope);
                    if (request is null)
                    {
                        return;
                    }

                    if (request.Command == DroppedFile.Command)
                    {
                        IpcResponseEnvelope dropped = DroppedFile.Answer(request, e.AdditionalObjects);
                        PostWireMessage("ipc:response", JsonSerializer.SerializeToElement(dropped, AppJsonContext.Default.IpcResponseEnvelope));
                        return;
                    }

                    _ = Task.Run(async () =>
                    {
                        IpcResponseEnvelope resp = await _controller.HandleIpcRequestAsync(request, this).ConfigureAwait(false);
                        JsonElement respEl = JsonSerializer.SerializeToElement(resp, AppJsonContext.Default.IpcResponseEnvelope);
                        PostWireMessage("ipc:response", respEl);
                    });
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"MainForm.OnWebMessageReceived error: {ex}");
            _controller.Observability.Log(TraceLogLevel.Error, "ipc.wire", $"WebMessage handling failed: {ex.Message}");
        }
    }

    private void OnFormSizeChanged(object? sender, EventArgs e)
    {
        UpdateWebViewRegion();
        PostWindowState(isActive: Form.ActiveForm == this);

        if (!_initialSizingApplied || !_isPrimary || _controller.HeadlessMode)
        {
            return;
        }

        if (WindowState == FormWindowState.Normal && Width > 0 && Height > 0)
        {
            double scale = Math.Clamp((DeviceDpi > 0 ? DeviceDpi : WindowSizingCalculator.StandardDpi) / (double)WindowSizingCalculator.StandardDpi, 1.0, 4.0);
            _lastNormalLogicalWidth = Math.Round(Width / scale, 2);
            _lastNormalLogicalHeight = Math.Round(Height / scale, 2);
        }

        if (Visible && WindowState != FormWindowState.Minimized && WindowState != _lastRecordedWindowState)
        {
            _lastRecordedWindowState = WindowState;
            PersistWindowState();
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);

        Screen screen = Screen.FromHandle(Handle);
        Rectangle workArea = screen.WorkingArea;
        if (workArea.Width <= 0 || workArea.Height <= 0)
        {
            workArea = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        }

        WindowSizingResult metrics = _isPrimary
            ? WindowSizingCalculator.ComputePrimaryWindow(workArea.Left, workArea.Top, workArea.Width, workArea.Height, e.DeviceDpiNew)
            : WindowSizingCalculator.ComputeDetachedWindow(workArea.Left, workArea.Top, workArea.Width, workArea.Height, e.DeviceDpiNew);

        MinimumSize = new Size(metrics.MinWidth, metrics.MinHeight);
        Rectangle suggested = e.SuggestedRectangle;
        int newW = Math.Max(metrics.MinWidth, suggested.Width);
        int newH = Math.Max(metrics.MinHeight, suggested.Height);
        if (WindowState == FormWindowState.Normal && (newW != suggested.Width || newH != suggested.Height))
        {
            Bounds = new Rectangle(suggested.X, suggested.Y, newW, newH);
        }
    }

    private void PostWindowState(bool isActive)
    {
        if (IsDisposed || _webView.IsDisposed || _webView.CoreWebView2 is null)
        {
            return;
        }

        WindowStatePayload state = new(WindowState == FormWindowState.Maximized, isActive);
        PostWireMessage("window.state", JsonSerializer.SerializeToElement(state, AppJsonContext.Default.WindowStatePayload));
    }

    private void UpdateWebViewRegion()
    {
        if (!_webView.IsHandleCreated || ClientSize.Width <= 0 || ClientSize.Height <= 0)
        {
            return;
        }

        var region = new Region(new Rectangle(0, 0, ClientSize.Width, ClientSize.Height));
        int topBandH = GetTopResizeHeight();
        if (topBandH > 0)
        {
            region.Exclude(new Rectangle(0, 0, ClientSize.Width, topBandH));
        }

        Rectangle cap = (!_captionStripRect.IsEmpty && _captionStripRect.Right <= ClientSize.Width + 2)
            ? _captionStripRect
            : GetCaptionStripRect();
        if (cap.Width > 0 && cap.Height > 0)
        {
            region.Exclude(cap);
        }

        Region? prev = _webView.Region;
        _webView.Region = region;
        prev?.Dispose();

        if (topBandH > 0)
        {
            Invalidate(new Rectangle(0, 0, ClientSize.Width, topBandH), false);
        }

        Invalidate(cap, false);
    }

    private void InitializeTrayIcon()
    {
        var menu = new ContextMenuStrip();
        var openItem = new ToolStripMenuItem("显示主窗口 / Show FluentYTDL");
        openItem.Click += (_, _) => RestoreFromTrayAndFocus();

        _clipboardMenuItem = new ToolStripMenuItem("剪贴板监听 / Clipboard Monitor")
        {
            CheckOnClick = true,
            Checked = _controller.Settings.GetSnapshot().ClipboardMonitorEnabled,
        };
        _clipboardMenuItem.Click += (_, _) =>
        {
            bool next = _clipboardMenuItem.Checked;
            AppSettings saved = _controller.Settings.Update(s => s with { ClipboardMonitorEnabled = next });
            JsonElement savedEl = JsonSerializer.SerializeToElement(saved, AppJsonContext.Default.AppSettings);
            var push = new HostPushEnvelope("settings.updated", 0, savedEl);
            PostWireMessage("ipc:push", JsonSerializer.SerializeToElement(push, AppJsonContext.Default.HostPushEnvelope));
        };

        var exitItem = new ToolStripMenuItem("退出 / Exit");
        exitItem.Click += (_, _) => ForceExitApplication();

        menu.Items.Add(openItem);
        menu.Items.Add(_clipboardMenuItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        _trayIcon = new NotifyIcon
        {
            Icon = Icon ?? SystemIcons.Application,
            Text = "FluentYTDL",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _trayIcon.DoubleClick += (_, _) => RestoreFromTrayAndFocus();
        _trayIcon.MouseClick += (_, me) =>
        {
            if (me.Button == MouseButtons.Left)
            {
                RestoreFromTrayAndFocus();
            }
        };
    }

    private void OnRawClipboardUpdated()
    {
        if (!_controller.Settings.GetSnapshot().ClipboardMonitorEnabled)
        {
            return;
        }

        try
        {
            if (!Clipboard.ContainsText())
            {
                return;
            }

            string text = Clipboard.GetText();
            if (string.IsNullOrWhiteSpace(text) || string.Equals(text, _lastBroadcastClipboardText, StringComparison.Ordinal))
            {
                return;
            }

            _pendingClipboardText = text;
            _clipboardDebounceTimer.Stop();
            _clipboardDebounceTimer.Start();
        }
        catch
        {
            // Clipboard locked by another process; ignore safely.
        }
    }

    private void OnClipboardDebounceTick(object? sender, EventArgs e)
    {
        _clipboardDebounceTimer.Stop();
        if (!_controller.Settings.GetSnapshot().ClipboardMonitorEnabled || string.IsNullOrWhiteSpace(_pendingClipboardText))
        {
            return;
        }

        BatchParseResult parsed = UrlTargetParser.ParseBatch(_pendingClipboardText);
        List<string> accepted = parsed.Targets
            .Where(t => t.Accepted)
            .Select(t => t.OriginalInput)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (accepted.Count == 0)
        {
            return;
        }

        _lastBroadcastClipboardText = _pendingClipboardText;
        _controller.NotifyClipboardUrlsDetected(accepted);
    }

    private void WriteUpdateReadySentinel()
    {
        if (!string.Equals(Route, "main", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            string sentinel = Path.Combine(_controller.Paths.DataRoot, ".update_ready");
            string content = $"{{\"pid\":{Environment.ProcessId},\"readyUtc\":\"{DateTimeOffset.UtcNow:O}\"}}";
            File.WriteAllText(sentinel, content, Encoding.UTF8);
            UnfinishedUpdate.Settle(_controller.Paths);
        }
        catch
        {
            // Sentinel write best-effort.
        }
    }

    private (double? LogicalWidth, double? LogicalHeight, bool Maximized) LoadSavedWindowState()
    {
        try
        {
            string path = _controller.Paths.WindowStateFilePath;
            if (!File.Exists(path))
            {
                return (null, null, false);
            }

            string json = File.ReadAllText(path, Encoding.UTF8);
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return (null, null, false);
            }

            double? w = doc.RootElement.TryGetProperty("logicalWidth", out JsonElement wEl) && wEl.TryGetDouble(out double wVal) && double.IsFinite(wVal)
                ? wVal
                : null;
            double? h = doc.RootElement.TryGetProperty("logicalHeight", out JsonElement hEl) && hEl.TryGetDouble(out double hVal) && double.IsFinite(hVal)
                ? hVal
                : null;
            bool max = doc.RootElement.TryGetProperty("maximized", out JsonElement mEl) && mEl.ValueKind == JsonValueKind.True;
            return (w, h, max);
        }
        catch
        {
            return (null, null, false);
        }
    }

    private void PersistWindowState()
    {
        if (!_initialSizingApplied || !_isPrimary || _controller.HeadlessMode)
        {
            return;
        }

        try
        {
            double scale = Math.Clamp((DeviceDpi > 0 ? DeviceDpi : WindowSizingCalculator.StandardDpi) / (double)WindowSizingCalculator.StandardDpi, 1.0, 4.0);
            if (WindowState == FormWindowState.Normal && Width > 0 && Height > 0)
            {
                _lastNormalLogicalWidth = Math.Round(Width / scale, 2);
                _lastNormalLogicalHeight = Math.Round(Height / scale, 2);
            }
            else if ((_lastNormalLogicalWidth is null || _lastNormalLogicalHeight is null) && RestoreBounds.Width > 0 && RestoreBounds.Height > 0)
            {
                _lastNormalLogicalWidth = Math.Round(RestoreBounds.Width / scale, 2);
                _lastNormalLogicalHeight = Math.Round(RestoreBounds.Height / scale, 2);
            }

            if (_lastNormalLogicalWidth is null || _lastNormalLogicalHeight is null)
            {
                return;
            }

            bool isMaximized = WindowState == FormWindowState.Maximized;
            _controller.Paths.EnsureCreated();
            string path = _controller.Paths.WindowStateFilePath;
            string tmpPath = path + ".tmp";
            using (var ms = new MemoryStream())
            {
                using (var writer = new Utf8JsonWriter(ms))
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("logicalWidth", _lastNormalLogicalWidth.Value);
                    writer.WriteNumber("logicalHeight", _lastNormalLogicalHeight.Value);
                    writer.WriteBoolean("maximized", isMaximized);
                    writer.WriteEndObject();
                }

                File.WriteAllBytes(tmpPath, ms.ToArray());
            }

            File.Move(tmpPath, path, overwrite: true);
        }
        catch
        {
            // Window geometry persistence is best-effort.
        }
    }

    private int QueryMonitorDpi(Point point)
    {
        try
        {
            IntPtr hMon = MonitorFromPoint(new NativePoint { X = point.X, Y = point.Y }, MonitorDefaultToNearest);
            if (hMon != IntPtr.Zero && GetDpiForMonitor(hMon, MdtEffectiveDpi, out uint dpiX, out _) == 0 && dpiX >= 72 && dpiX <= 480)
            {
                return (int)dpiX;
            }
        }
        catch
        {
            // Fall back to DeviceDpi when shcore is unavailable.
        }

        return DeviceDpi > 0 ? DeviceDpi : WindowSizingCalculator.StandardDpi;
    }

    private static string MapBackdropName(AppBackdropKind _) => "mica";

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint pt, uint dwFlags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
}
