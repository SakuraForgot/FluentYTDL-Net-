using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using FluentYTDL.Contracts.AppUpdate;
using FluentYTDL.Contracts.Auth;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Ipc;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Serialization;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Contracts.Toolchain;
using FluentYTDL.Core.AppUpdate;
using FluentYTDL.Core.Auth;
using FluentYTDL.Core.Diagnostics;
using FluentYTDL.Core.Download;
using FluentYTDL.Core.Extraction;
using FluentYTDL.Core.Media;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Planning;
using FluentYTDL.Core.Processing;
using FluentYTDL.Core.Routes;
using FluentYTDL.Core.Routing;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Sabr;
using FluentYTDL.Core.Settings;
using FluentYTDL.Core.Storage;
using FluentYTDL.Core.Toolchain;
using Microsoft.Web.WebView2.Core;

namespace FluentYTDL.Host;

internal sealed class AppHostController : IAsyncDisposable
{
    private readonly SemaphoreSlim _uiEnvLock = new(1, 1);
    private CoreWebView2Environment? _uiEnv;

    private readonly List<MainForm> _windows = [];
    private readonly object _windowsLock = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _inflightRequests = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> _lastTaskPushMs = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TaskStatusKind> _lastPushedStatuses = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> _lastPushedHadLiveRate = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<TraceLogEntry> _pendingLogBatch = new();
    private readonly System.Threading.Timer _logFlushTimer;
    private readonly CancellationTokenSource _disposeCts = new();

    private long _pushSeq;
    private int _logTimerScheduled;
    private IReadOnlyList<ToolStatusRecord> _cachedTools = [];
    private PotDiagnosticStatus? _cachedPotStatus;
    private readonly Lock _appearanceLock = new();
    private SystemAppearancePayload? _lastAppearance;

    public AppHostController(AppPaths paths, bool headlessMode = false, YouTubeSabrPolicy? sabrPolicy = null)
    {
        Paths = paths;
        HeadlessMode = headlessMode;
        SabrPolicy = sabrPolicy ?? YouTubeSabrPolicy.ExperimentalDefault;
        Paths.EnsureCreated();

        Settings = new SettingsService(Paths);
        Database = new SqliteDatabase(Paths);
        Notifications = new NotificationStore(Database);
        Observability = new ObservabilityService(Paths);
        RuleSet = ErrorRuleCatalog.LoadDefault(Paths);
        Diagnostics = new DiagnosticsEngine(RuleSet, SabrPolicy);
        Activity = new ComponentActivityCoordinator();
        Toolchain = new ToolchainManager(Paths, settings: Settings, observability: Observability, sabrPolicy: SabrPolicy);
        Pot = new PotSupervisor(Paths, Toolchain, Observability, Settings);
        Toolchain.AttachPotRuntime(Pot, Activity, OnDeferredPotCommitCompletedAsync);
        Auth = new AuthService(Paths, Settings, Database, Pot, SabrPolicy);
        Gatekeeper = new NetworkGatekeeper(Settings);
        Sessions = new AccountSessionManager(
            Auth,
            Settings,
            Observability,
            new BrowserAccountRenewer(Paths, Settings.GetSnapshot, RunOnPrimaryWindowAsync));
        Extractor = new ExtractionCoordinator(Paths, Settings, Auth, Toolchain, Pot, Diagnostics, Observability, Gatekeeper, Activity) { Sessions = Sessions };
        RouteBinder = new TaskRouteBinder(Settings, Auth, Extractor);
        Inspector = new MediaInspector(Paths, Toolchain);
        CoverProber = new ThumbnailProber(Settings);
        PostProcessor = new PostProcessor(Paths, Toolchain, Inspector, settings: Settings);
        Downloads = new DownloadEngine(Paths, Settings, Database, Auth, Toolchain, Pot, Extractor, PostProcessor, Diagnostics, Observability, Gatekeeper, Activity) { Sessions = Sessions };

        Sessions.Changed += platform => _ = PushAccountsAsync(platform);
        ToolUpdates = new ToolUpdateCenter(Toolchain, target => RefreshAndBroadcastToolchainAsync(NeedsPotCheck(target.Kind), _disposeCts.Token), Observability);
        ToolUpdates.Changed += OnToolUpdatesChanged;
        AppUpdates = new AppUpdateCenter(
            Paths,
            Settings,
            new AppUpdateHooks(
                AppVersion,
                UpdaterProgram.CanInstall(Paths),
                FirstCheckAfter: TimeSpan.FromSeconds(30),
                IsBusy: () => Downloads.ActiveCount > 0 || Activity.ActiveWorkCount > 0 || ToolUpdates.IsRunning,
                stageDir => UpdaterProgram.Install(Paths, stageDir),
                (severity, code, parameters) => _ = AddNotificationAsync(severity, code, parameters)),
            Observability);
        AppUpdates.Changed += OnAppUpdateChanged;
        Downloads.TaskUpdated += OnDownloadTaskUpdated;
        Downloads.TasksShelved += OnTasksShelved;
        Observability.EntryLogged += OnObservabilityEntryLogged;
        Gatekeeper.StatusChanged += OnGatekeeperStatusChanged;

        _logFlushTimer = new System.Threading.Timer(_ => FlushPendingLogBatch(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public AppPaths Paths { get; }
    public bool HeadlessMode { get; }
    public YouTubeSabrPolicy SabrPolicy { get; }
    public SettingsService Settings { get; }
    public SqliteDatabase Database { get; }

    private NotificationStore Notifications { get; }
    public ObservabilityService Observability { get; }
    public ErrorRuleSet RuleSet { get; }
    public DiagnosticsEngine Diagnostics { get; }
    public ComponentActivityCoordinator Activity { get; }
    public ToolchainManager Toolchain { get; }
    private ToolUpdateCenter ToolUpdates { get; }
    private AppUpdateCenter AppUpdates { get; }
    public PotSupervisor Pot { get; }
    public AuthService Auth { get; }
    public AccountSessionManager Sessions { get; }
    public NetworkGatekeeper Gatekeeper { get; }
    public ExtractionCoordinator Extractor { get; }
    public TaskRouteBinder RouteBinder { get; }
    public MediaInspector Inspector { get; }
    public ThumbnailProber CoverProber { get; }
    public PostProcessor PostProcessor { get; }
    public DownloadEngine Downloads { get; }
    public MainForm? PrimaryWindow { get; private set; }

    public string AppVersion => AppVersionInfo.Current;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        try
        {
            TempCleanupReport cleanup = TempOrphanCleaner.CleanOrphans(Paths, TimeSpan.FromHours(12));
            Observability.Log(
                TraceLogLevel.Info,
                "host.startup",
                $"Temp cleanup: removedDirs={cleanup.RemovedDirectories}, removedFiles={cleanup.RemovedFiles}, skipped={cleanup.SkippedLockedEntries}");
        }
        catch (Exception ex)
        {
            Observability.Log(TraceLogLevel.Warning, "host.startup", $"Temp cleanup skipped: {ex.Message}");
        }

        Observability.CleanupOldLogs();
        await Database.InitializeAsync(ct).ConfigureAwait(false);
        int recovered = await Database.RecoverInterruptedTasksAsync(ct).ConfigureAwait(false);
        AppSettings cfg = Settings.GetSnapshot();
        int purged = await Database.PurgeExpiredFailedTasksAsync(cfg.FailedTaskRetentionDays, ct).ConfigureAwait(false);

        Observability.Log(
            TraceLogLevel.Info,
            "host.startup",
            $"Initialized SQLite (recovered={recovered}, purgedExpired={purged}, appRoot={Paths.AppRoot})");

        _cachedTools = await Toolchain.InspectAllToolsAsync(ct).ConfigureAwait(false);
        KeepUserPathCurrent();
        if (!HeadlessMode)
        {
            AppUpdates.Start();
        }

        if (cfg.PotEnabled && !HeadlessMode)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    if (await Pot.EnsureStartedAsync(ct: _disposeCts.Token).ConfigureAwait(false))
                    {
                        _ = new PotWarmer(Settings, Observability).WarmAsync(Pot.BaseUrl, _disposeCts.Token);
                    }

                    _cachedPotStatus = await Pot.RunDiagnosticProbeAsync(_disposeCts.Token).ConfigureAwait(false);
                    BroadcastPush("pot.updated", _cachedPotStatus, AppJsonContext.Default.PotDiagnosticStatus);
                }
                catch (Exception ex)
                {
                    Observability.Log(TraceLogLevel.Warning, "pot.startup", $"POT background start failed: {ex.Message}");
                }
            }, _disposeCts.Token);
        }
    }

    public async Task<CoreWebView2Environment> GetUiEnvironmentAsync()
    {
        if (_uiEnv is not null)
        {
            return _uiEnv;
        }

        await _uiEnvLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_uiEnv is null)
            {
                Directory.CreateDirectory(Paths.WebView2UiDir);
                var opts = new CoreWebView2EnvironmentOptions("--disable-features=msWebOOUI");
                _uiEnv = await CoreWebView2Environment.CreateAsync(
                    browserExecutableFolder: null,
                    userDataFolder: Paths.WebView2UiDir,
                    options: opts).ConfigureAwait(false);
            }

            return _uiEnv;
        }
        finally
        {
            _uiEnvLock.Release();
        }
    }

    public void RegisterWindow(MainForm form, bool isPrimary)
    {
        lock (_windowsLock)
        {
            if (!_windows.Contains(form))
            {
                _windows.Add(form);
            }

            if (isPrimary)
            {
                PrimaryWindow = form;
            }
        }

        if (isPrimary && !HeadlessMode)
        {
            form.Shown += (_, _) =>
            {
                _ = SweepBrowserProfilesAsync(form);
                Sessions.Start();
            };
        }
    }

    /// <summary>WebView2 needs the UI thread. The primary window keeps its handle while it sits in the tray.</summary>
    private Task<RenewalCapture> RunOnPrimaryWindowAsync(Func<Task<RenewalCapture>> work) =>
        PrimaryWindow is { IsDisposed: false, IsHandleCreated: true } window
            ? RunOnUiAsync(window, work)
            : Task.FromResult(new RenewalCapture(RenewalOutcome.Busy, [], null));

    private async Task PushAccountsAsync(AccountPlatformKind platform)
    {
        try
        {
            AccountAuthStatus status = await Auth.GetAuthStatusAsync(platform, _disposeCts.Token).ConfigureAwait(false);
            BroadcastPush(ContractCodeCatalog.PushTopics.AccountsChanged, status, AppJsonContext.Default.AccountAuthStatus);
        }
        catch (Exception ex)
        {
            Observability.Log(TraceLogLevel.Warning, "auth", $"Could not publish the account state: {ex.Message}");
        }
    }

    /// <summary>Removes browser profiles left by a cancelled sign-in or a deletion that did not finish.</summary>
    private async Task SweepBrowserProfilesAsync(Form uiOwner)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(15), _disposeCts.Token).ConfigureAwait(false);
            int removed = await RunOnUiAsync(
                uiOwner,
                () => AccountBrowser.DeleteUnusedProfilesAsync(
                    Paths,
                    Settings.GetSnapshot(),
                    () => Database.ListAccountProfilesAsync(null, _disposeCts.Token))).ConfigureAwait(false);
            if (removed > 0)
            {
                Observability.Log(TraceLogLevel.Info, "auth", $"Deleted {removed} unused browser profile(s).");
            }
        }
        catch (OperationCanceledException)
        {
            // The app is closing.
        }
        catch (Exception ex)
        {
            Observability.Log(TraceLogLevel.Warning, "auth", $"Browser profile sweep skipped: {ex.Message}");
        }
    }

    public void UnregisterWindow(MainForm form)
    {
        lock (_windowsLock)
        {
            _windows.Remove(form);
            if (ReferenceEquals(PrimaryWindow, form))
            {
                PrimaryWindow = null;
            }
        }
    }

    public void HandleSecondaryActivation(string[] args)
    {
        MainForm? primary = PrimaryWindow;
        if (primary is null || primary.IsDisposed)
        {
            return;
        }

        primary.BeginInvoke(() =>
        {
            primary.RestoreFromTrayAndFocus();

            List<string> urls = [];
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (string.Equals(arg, "--app-root", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "--data-root", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(arg, "--headless-selfcheck", StringComparison.OrdinalIgnoreCase))
                {
                    i++;
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(arg) && !arg.StartsWith("--", StringComparison.Ordinal))
                {
                    ParsedUrlTarget parsed = UrlTargetParser.ParseSingle(arg);
                    if (parsed.Accepted)
                    {
                        urls.Add(arg.Trim());
                    }
                }
            }

            if (urls.Count > 0)
            {
                BroadcastPush("external.url", new ExternalUrlNotificationPayload(urls, "cli"), AppJsonContext.Default.ExternalUrlNotificationPayload);
            }
        });
    }

    public void NotifyClipboardUrlsDetected(IReadOnlyList<string> urls)
    {
        if (urls.Count == 0)
        {
            return;
        }

        BroadcastPush("clipboard.detected", new ExternalUrlNotificationPayload(urls, "clipboard"), AppJsonContext.Default.ExternalUrlNotificationPayload);
    }

    public void OpenOrFocusDetachedWindow(string route)
    {
        MainForm? owner = PrimaryWindow;
        if (owner is null || owner.IsDisposed)
        {
            return;
        }

        owner.BeginInvoke(() =>
        {
            MainForm? existing;
            lock (_windowsLock)
            {
                existing = _windows.FirstOrDefault(w => !w.IsDisposed && string.Equals(w.Route, route, StringComparison.OrdinalIgnoreCase));
            }

            if (existing is not null)
            {
                if (existing.WindowState == FormWindowState.Minimized)
                {
                    existing.WindowState = FormWindowState.Normal;
                }

                existing.Show();
                existing.Activate();
                return;
            }

            var detached = new MainForm(this, route);
            detached.Show();
            detached.Activate();
        });
    }

    public void CancelInFlightRequest(string requestId)
    {
        if (_inflightRequests.TryRemove(requestId, out CancellationTokenSource? cts))
        {
            try
            {
                cts.Cancel();
            }
            catch
            {
                // Ignore race on already-disposed CTS.
            }
        }
    }

    public async Task<IpcResponseEnvelope> HandleIpcRequestAsync(IpcRequestEnvelope req, MainForm callerForm)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
        _inflightRequests[req.RequestId] = linkedCts;
        CancellationToken ct = linkedCts.Token;

        try
        {
            return req.Command switch
            {
                "app.bootstrap" => await HandleBootstrapAsync(req, callerForm, ct).ConfigureAwait(false),
                "url.parse" => HandleParseInput(req),
                "extract.single" => await HandleExtractSingleAsync(req, ct).ConfigureAwait(false),
                "extract.preview" => await HandleVideoPreviewAsync(req, ct).ConfigureAwait(false),
                "extract.playlist_stream" => await HandlePlaylistStreamAsync(req, ct).ConfigureAwait(false),
                "tasks.find_known" => await HandleFindKnownVideosAsync(req, ct).ConfigureAwait(false),
                "extract.expand_for_download" => await HandleExpandForDownloadAsync(req, ct).ConfigureAwait(false),
                "cover.probe" => await HandleProbeThumbnailsAsync(req, ct).ConfigureAwait(false),
                "plan.resolve" => await HandleResolvePlanAsync(req, ct).ConfigureAwait(false),
                "tasks.enqueue_single" => await HandleEnqueueSingleAsync(req, ct).ConfigureAwait(false),
                "tasks.enqueue_batch" => await HandleEnqueueBatchAsync(req, ct).ConfigureAwait(false),
                "tasks.query" => await HandleQueryTasksAsync(req, ct).ConfigureAwait(false),
                "tasks.control" => await HandleTaskControlAsync(req, ct).ConfigureAwait(false),
                "settings.update" => HandleUpdateSettings(req),
                "settings.change_preset" => HandleChangePreset(req),
                "settings.backup" => HandleBackupSettings(req),
                "settings.restore" => HandleRestoreSettings(req),
                "settings.validate_custom_args" => HandleValidateCustomArgs(req),
                "auth.open_interactive" => await HandleOpenInteractiveAuthAsync(req, callerForm, ct).ConfigureAwait(false),
                "auth.import_cookies" => await HandleImportCookiesAsync(req, ct).ConfigureAwait(false),
                "auth.switch_profile" => await HandleSwitchProfileAsync(req, ct).ConfigureAwait(false),
                "auth.renew_profile" => await HandleRenewProfileAsync(req, ct).ConfigureAwait(false),
                "auth.delete_profile" => await HandleDeleteProfileAsync(req, callerForm, ct).ConfigureAwait(false),
                "auth.rename_profile" => await HandleRenameProfileAsync(req, ct).ConfigureAwait(false),
                "auth.set_sabr" => await HandleToggleSabrAsync(req, ct).ConfigureAwait(false),
                "gatekeeper.resume" => HandleGatekeeperResume(req),
                "toolchain.inspect" => await HandleInspectToolchainAsync(req, ct).ConfigureAwait(false),
                "toolchain.check_updates" or "toolchain.start_updates" or "toolchain.cancel_update" =>
                    Ok(req.RequestId, await ToolUpdateCommands.RunAsync(ToolUpdates, req, ct).ConfigureAwait(false), AppJsonContext.Default.ToolUpdatesSnapshot),
                "app_update.check" or "app_update.prepare" or "app_update.cancel" or "app_update.restart" =>
                    Ok(req.RequestId, await AppUpdateCommands.RunAsync(AppUpdates, req, ct).ConfigureAwait(false), AppJsonContext.Default.AppUpdateState),
                "toolchain.import_local" => await HandleImportLocalToolAsync(req, ct).ConfigureAwait(false),
                "pot.probe" => await HandlePotProbeAsync(req, ct).ConfigureAwait(false),
                "pot.invalidate_cache" => await HandlePotInvalidateCacheAsync(req, ct).ConfigureAwait(false),
                "pot.restart" => await HandlePotRestartAsync(req, ct).ConfigureAwait(false),
                "pot.repair" => await HandlePotRepairAsync(req, ct).ConfigureAwait(false),
                "media.inspect" => await HandleMediaInspectAsync(req, ct).ConfigureAwait(false),
                "media.export_report" => await HandleMediaExportReportAsync(req, ct).ConfigureAwait(false),
                "diagnostics.export_bug_bundle" => await HandleExportBugBundleAsync(req, ct).ConfigureAwait(false),
                "diagnostics.open_logs_dir" => HandleOpenLogsDir(req),
                "notifications.mark_all_read" => await HandleNotificationsChangeAsync(req, Notifications.MarkAllReadAsync(ct), ct).ConfigureAwait(false),
                "notifications.delete" => await HandleNotificationsChangeAsync(
                    req, Notifications.DeleteAsync(DeserializePayload(req, AppJsonContext.Default.DeleteNotificationsRequest).Id, ct), ct).ConfigureAwait(false),
                "legacy.import" => await HandleLegacyImportAsync(req, ct).ConfigureAwait(false),
                "dialog.pick_fs" => await HandlePickFileSystemAsync(req, callerForm).ConfigureAwait(false),
                "window.open_detached" => HandleOpenDetachedWindow(req),
                _ => Fail(req.RequestId, ContractCodeCatalog.IpcErrors.UnknownCommand, new Dictionary<string, string> { ["command"] = req.Command }),
            };
        }
        catch (OperationCanceledException)
        {
            return Fail(req.RequestId, ContractCodeCatalog.IpcErrors.RequestCancelled);
        }
        catch (ExtractionException ex)
        {
            return Fail(
                req.RequestId,
                ex.Diagnosis.Code,
                new Dictionary<string, string>
                {
                    ["message"] = ex.Message,
                    ["category"] = ex.Diagnosis.Category,
                    ["fixAction"] = ex.Diagnosis.FixActionCode ?? string.Empty,
                    ["extraNotes"] = string.Join(",", ex.Diagnosis.ExtraNoteCodes),
                    ["routeFailures"] = JsonSerializer.Serialize(ex.Diagnosis.RouteFailures ?? [], AppJsonContext.Default.IReadOnlyListRouteFailure),
                });
        }
        catch (ToolchainException ex)
        {
            Observability.Log(TraceLogLevel.Warning, "ipc.toolchain", $"Toolchain error ({ex.Code}) on '{req.Command}': {ex.Message}");
            return Fail(
                req.RequestId,
                ex.Code,
                new Dictionary<string, string>
                {
                    ["message"] = ex.Message,
                });
        }
        catch (Exception ex)
        {
            Observability.Log(TraceLogLevel.Error, "ipc.dispatch", $"Command '{req.Command}' failed: {ex.Message}");
            return Fail(req.RequestId, ContractCodeCatalog.IpcErrors.CommandFailed, new Dictionary<string, string> { ["message"] = ex.Message });
        }
        finally
        {
            _inflightRequests.TryRemove(req.RequestId, out _);
        }
    }

    public static string ResolveEffectiveLanguage(AppLanguageMode mode) =>
        mode switch
        {
            AppLanguageMode.ZhCn => "zh-CN",
            AppLanguageMode.EnUs => "en-US",
            _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase)
                ? "zh-CN"
                : "en-US",
        };

    private async Task<IpcResponseEnvelope> HandleBootstrapAsync(IpcRequestEnvelope req, MainForm callerForm, CancellationToken ct)
    {
        AppSettings settings = Settings.GetSnapshot();
        CustomArgsValidationResult customArgs = CustomArgsSanitizer.ValidateAll(settings);
        AccountAuthStatus ytAuth = await Auth.GetAuthStatusAsync(AccountPlatformKind.YouTube, ct).ConfigureAwait(false);
        AccountAuthStatus xAuth = await Auth.GetAuthStatusAsync(AccountPlatformKind.X, ct).ConfigureAwait(false);

        if (_cachedTools.Count == 0)
        {
            _cachedTools = await Toolchain.InspectAllToolsAsync(ct).ConfigureAwait(false);
        }

        TaskPageResult tasks = Downloads.OverlayActiveTaskSnapshots(
            await Database.QueryTasksPageAsync(limit: 500, ct: ct).ConfigureAwait(false));
        IReadOnlyList<NotificationRecord> notifications = await Notifications.ListAsync(ct: ct).ConfigureAwait(false);
        IReadOnlyList<TraceLogEntry> logs = Observability.GetRecentEntries(300);

        bool maximized = await RunOnUiAsync(callerForm, () => Task.FromResult(callerForm.WindowState == FormWindowState.Maximized)).ConfigureAwait(false);
        SystemAppearancePayload appearance = SystemAppearance.Read();
        lock (_appearanceLock)
        {
            _lastAppearance = appearance;
        }

        var snapshot = new AppBootstrapSnapshot(
            AppVersion: AppVersion,
            AppRoot: Paths.AppRoot,
            DataRoot: Paths.DataRoot,
            DefaultDownloadDir: Paths.ResolveDefaultDownloadDirectory(),
            EffectiveLanguage: ResolveEffectiveLanguage(settings.Language),
            IsWindowMaximized: maximized,
            WindowRoute: callerForm.Route,
            Settings: settings,
            CustomArgsValidation: customArgs,
            YoutubeAuth: ytAuth,
            XAuth: xAuth,
            Gatekeeper: ToGatekeeperDto(Gatekeeper.CurrentStatus),
            Tools: _cachedTools,
            PotStatus: _cachedPotStatus,
            InitialTasks: tasks,
            Notifications: notifications,
            RecentLogs: logs,
            DesktopShortcutExists: File.Exists(ShellIntegrationService.GetDesktopShortcutPath()),
            StartMenuShortcutExists: File.Exists(ShellIntegrationService.GetStartMenuShortcutPath()),
            ToolsInUserPath: ShellIntegrationService.AreToolsInUserPath(Paths),
            SystemAccentColor: appearance.AccentColor,
            SystemPrefersDark: appearance.PrefersDark);

        return Ok(req.RequestId, snapshot, AppJsonContext.Default.AppBootstrapSnapshot);
    }

    private IpcResponseEnvelope HandleParseInput(IpcRequestEnvelope req)
    {
        ParseInputRequest body = DeserializePayload(req, AppJsonContext.Default.ParseInputRequest);
        BatchParseResult result = UrlTargetParser.ParseBatch(body.RawInput);
        return Ok(req.RequestId, result, AppJsonContext.Default.BatchParseResult);
    }

    private async Task<IpcResponseEnvelope> HandleExtractSingleAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        ExtractSingleRequest body = DeserializePayload(req, AppJsonContext.Default.ExtractSingleRequest);
        ParsedUrlTarget target = UrlTargetParser.ParseSingle(body.Url);
        if (!target.Accepted)
        {
            return Fail(req.RequestId, target.RejectionCode ?? ContractCodeCatalog.IpcErrors.InvalidUrl);
        }

        RouteAttempts attempts = await Downloads.Routes.PlanAsync(target, ct).ConfigureAwait(false);
        CanonicalMedia media = await Downloads.Routes.ExtractAsync(
                target,
                attempts,
                body.BypassCache,
                req.RequestId[..Math.Min(8, req.RequestId.Length)],
                ct: ct)
            .ConfigureAwait(false);

        AppSettings settings = Settings.GetSnapshot();
        EffectiveIntent intent = IntentCascade.Collapse(settings.DefaultPreset, body.PresetOverride, null, body.ItemOverride);
        RuntimeCapabilities caps = await BuildRuntimeCapabilitiesAsync(
            target.Platform,
            settings,
            ct,
            forceGuestMode: media.ResolvedAsGuest).ConfigureAwait(false);
        ExecutionPlan plan = PlanResolver.ResolvePlan(media, intent, caps, SabrPolicy);

        return Ok(req.RequestId, new ExtractSingleResponse(target, media, intent, plan), AppJsonContext.Default.ExtractSingleResponse);
    }

    private async Task<IpcResponseEnvelope> HandleVideoPreviewAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        VideoPreviewRequest body = DeserializePayload(req, AppJsonContext.Default.VideoPreviewRequest);
        VideoPreviewResponse preview = await new VideoPreviewReader(Settings)
            .ReadAsync(UrlTargetParser.ParseSingle(body.Url), ct).ConfigureAwait(false);
        return Ok(req.RequestId, preview, AppJsonContext.Default.VideoPreviewResponse);
    }

    private async Task<IpcResponseEnvelope> HandlePlaylistStreamAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        StartPlaylistStreamRequest body = DeserializePayload(req, AppJsonContext.Default.StartPlaylistStreamRequest);
        ParsedUrlTarget target = UrlTargetParser.ParseSingle(body.Url);
        if (!target.Accepted)
        {
            return Fail(req.RequestId, target.RejectionCode ?? ContractCodeCatalog.IpcErrors.InvalidUrl);
        }

        List<MediaSummary> buffer = new(100);
        int totalCount = 0;
        string? playlistTitle = null;
        string? playlistUploader = null;
        bool flushedFirstBatch = false;
        long lastFlushTicks = Stopwatch.GetTimestamp();

        try
        {
            await Downloads.Routes.StreamListAsync(
                target,
                summary =>
                {
                    buffer.Add(summary);
                    totalCount++;
                    double elapsedMs = (Stopwatch.GetTimestamp() - lastFlushTicks) * 1000.0 / Stopwatch.Frequency;
                    int batchTarget = !flushedFirstBatch
                        ? 5
                        : (totalCount < 120 ? 25 : (totalCount < 600 ? 50 : 100));
                    bool shouldFlush = buffer.Count >= batchTarget || (buffer.Count > 0 && elapsedMs >= 250.0);
                    if (shouldFlush)
                    {
                        var chunk = buffer.ToArray();
                        buffer.Clear();
                        flushedFirstBatch = true;
                        lastFlushTicks = Stopwatch.GetTimestamp();
                        BroadcastPush(
                            "playlist.batch",
                            new PlaylistStreamBatchPayload(
                                body.StreamId,
                                chunk,
                                IsComplete: false,
                                TotalSoFar: totalCount,
                                null,
                                null,
                                playlistTitle,
                                playlistUploader),
                            AppJsonContext.Default.PlaylistStreamBatchPayload);
                    }

                    return Task.CompletedTask;
                },
                req.RequestId[..Math.Min(8, req.RequestId.Length)],
                ct: ct,
                onPlaylistMeta: (title, uploader) =>
                {
                    playlistTitle ??= title;
                    playlistUploader ??= uploader;
                },
                bypassCache: body.BypassCache).ConfigureAwait(false);

            var tail = buffer.ToArray();
            BroadcastPush(
                "playlist.batch",
                new PlaylistStreamBatchPayload(
                    body.StreamId,
                    tail,
                    IsComplete: true,
                    TotalSoFar: totalCount,
                    null,
                    null,
                    playlistTitle,
                    playlistUploader),
                AppJsonContext.Default.PlaylistStreamBatchPayload);

            return Ok(req.RequestId, new PlaylistStreamSummary(body.StreamId, totalCount, Cancelled: false), AppJsonContext.Default.PlaylistStreamSummary);
        }
        catch (OperationCanceledException)
        {
            var tail = buffer.ToArray();
            BroadcastPush(
                "playlist.batch",
                new PlaylistStreamBatchPayload(
                    body.StreamId,
                    tail,
                    IsComplete: true,
                    TotalSoFar: totalCount,
                    "cancelled",
                    "Playlist enumeration cancelled",
                    playlistTitle,
                    playlistUploader),
                AppJsonContext.Default.PlaylistStreamBatchPayload);
            return Ok(req.RequestId, new PlaylistStreamSummary(body.StreamId, totalCount, Cancelled: true), AppJsonContext.Default.PlaylistStreamSummary);
        }
        catch (ExtractionException ex)
        {
            BroadcastPush(
                "playlist.batch",
                new PlaylistStreamBatchPayload(
                    body.StreamId,
                    buffer.ToArray(),
                    IsComplete: true,
                    TotalSoFar: totalCount,
                    ex.Diagnosis.Code,
                    ex.Message,
                    playlistTitle,
                    playlistUploader,
                    ex.Diagnosis.RouteFailures),
                AppJsonContext.Default.PlaylistStreamBatchPayload);
            throw;
        }
    }

    private async Task<IpcResponseEnvelope> HandleExpandForDownloadAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        ExpandForDownloadRequest body = DeserializePayload(req, AppJsonContext.Default.ExpandForDownloadRequest);
        string flowId = req.RequestId[..Math.Min(8, req.RequestId.Length)];
        ExpandForDownloadResponse result = await DownloadListExpander.ExpandAsync(
            body,
            Settings.GetSnapshot().DefaultPreset.BlindPlaylistExpand,
            (target, maxEntries, onEntry, token) =>
                Downloads.Routes.StreamListAsync(target, onEntry, flowId, maxEntries: maxEntries, ct: token),
            Settings.GetSnapshot().SkipKnownVideos ? (videos, token) => new KnownVideos(Database).FindAsync(videos, body.DeliveryMode, token) : null,
            ct).ConfigureAwait(false);
        return Ok(req.RequestId, result, AppJsonContext.Default.ExpandForDownloadResponse);
    }

    private async Task<IpcResponseEnvelope> HandleFindKnownVideosAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        FindKnownVideosRequest body = DeserializePayload(req, AppJsonContext.Default.FindKnownVideosRequest);
        ILookup<string, string> asked = body.Urls.ToLookup(url => UrlTargetParser.ParseSingle(url).NormalizedUrl);
        IReadOnlySet<string> known = await new KnownVideos(Database)
            .FindAsync([.. body.Urls.Select(UrlTargetParser.ParseSingle)], body.DeliveryMode, ct).ConfigureAwait(false);
        var response = new FindKnownVideosResponse([.. known.SelectMany(url => asked[url])], Settings.GetSnapshot().SkipKnownVideos);
        return Ok(req.RequestId, response, AppJsonContext.Default.FindKnownVideosResponse);
    }

    private async Task<IpcResponseEnvelope> HandleProbeThumbnailsAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        ProbeThumbnailsRequest body = DeserializePayload(req, AppJsonContext.Default.ProbeThumbnailsRequest);
        IReadOnlyList<ThumbnailCandidate> probed = await CoverProber.ProbeCandidatesAsync(body.Candidates, ct).ConfigureAwait(false);
        Extractor.UpdateCachedThumbnails(body.MediaId, probed);
        return Ok(req.RequestId, new ProbeThumbnailsResponse(probed), AppJsonContext.Default.ProbeThumbnailsResponse);
    }

    private async Task<IpcResponseEnvelope> HandleResolvePlanAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        ResolvePlanRequest body = DeserializePayload(req, AppJsonContext.Default.ResolvePlanRequest);
        AppSettings settings = Settings.GetSnapshot();
        GlobalDefaultsConfig defaults = body.BaseConfig ?? settings.DefaultPreset;
        EffectiveIntent intent = IntentCascade.Collapse(defaults, body.PresetOverride, body.BatchOverride, body.ItemOverride);
        PlatformKind platform = body.Media?.Summary.Platform ?? PlatformKind.Youtube;
        RuntimeCapabilities caps = await BuildRuntimeCapabilitiesAsync(
            platform,
            settings,
            ct,
            forceGuestMode: body.Media?.ResolvedAsGuest).ConfigureAwait(false);
        ExecutionPlan plan = PlanResolver.ResolvePlan(body.Media, intent, caps, SabrPolicy);
        return Ok(req.RequestId, new ResolvePlanResponse(intent, plan), AppJsonContext.Default.ResolvePlanResponse);
    }

    private async Task<IpcResponseEnvelope> HandleEnqueueSingleAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        EnqueueSingleRequest body = DeserializePayload(req, AppJsonContext.Default.EnqueueSingleRequest);
        AppSettings settings = Settings.GetSnapshot();
        EffectiveIntent rawIntent = IntentCascade.Collapse(settings.DefaultPreset, body.PresetOverride, body.BatchOverride, body.ItemOverride);
        (EffectiveIntent intent, CanonicalMedia? media, ExecutionPlan plan) = await PrepareEnqueueAsync(
            body.Target,
            rawIntent,
            body.Media,
            settings,
            ct).ConfigureAwait(false);

        TaskRecord task = await Downloads.EnqueueAsync(body.Target, intent, media, plan, ct).ConfigureAwait(false);
        return Ok(req.RequestId, task, AppJsonContext.Default.TaskRecord);
    }

    private async Task<IpcResponseEnvelope> HandleEnqueueBatchAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        EnqueueBatchRequest body = DeserializePayload(req, AppJsonContext.Default.EnqueueBatchRequest);
        AppSettings settings = Settings.GetSnapshot();
        List<DownloadEngine.BatchEnqueueSpec> specs = new(body.Items.Count);
        int lastPosition = body.Items.Max(i => i.Summary?.PlaylistIndex) ?? 0;

        Dictionary<(PlatformKind Platform, bool ForceGuest, string? AccountId), RuntimeCapabilities> capsCache = [];

        foreach (EnqueueBatchItem item in body.Items)
        {
            ct.ThrowIfCancellationRequested();
            EffectiveIntent intent = IntentCascade.Collapse(settings.DefaultPreset, preset: null, batch: body.BatchOverride, item: item.ItemOverride);
            if (settings.NumberListItems)
            {
                intent = intent with { FilenameTemplate = ListNumbering.Apply(intent.FilenameTemplate, item.Summary?.PlaylistIndex, lastPosition) };
            }

            (intent, CanonicalMedia? effectiveMedia) = await RouteBinder.BindAsync(item.Target.Platform, intent, item.Media, ct).ConfigureAwait(false);
            var capKey = (item.Target.Platform, intent.ForceGuestMode == true, intent.AccountProfileId);
            if (!capsCache.TryGetValue(capKey, out RuntimeCapabilities? caps))
            {
                caps = await BuildRuntimeCapabilitiesAsync(
                    item.Target.Platform,
                    settings,
                    ct,
                    forceGuestMode: intent.ForceGuestMode,
                    accountProfileId: intent.AccountProfileId).ConfigureAwait(false);
                capsCache[capKey] = caps;
            }

            ExecutionPlan plan = PlanResolver.ResolvePlan(effectiveMedia, intent, caps, SabrPolicy);
            specs.Add(new DownloadEngine.BatchEnqueueSpec(item.Target, intent, effectiveMedia, plan, item.Summary));
        }

        IReadOnlyList<TaskRecord> created = await Downloads.EnqueueBatchAsync(specs, ct).ConfigureAwait(false);

        int openWindowCount;
        lock (_windowsLock)
        {
            openWindowCount = _windows.Count;
        }

        if (openWindowCount > 1)
        {
            TaskPageResult refreshed = Downloads.OverlayActiveTaskSnapshots(
                await Database.QueryTasksPageAsync(limit: 500, ct: ct).ConfigureAwait(false));
            BroadcastPush("tasks.reloaded", refreshed, AppJsonContext.Default.TaskPageResult);
        }

        return Ok(req.RequestId, new EnqueueBatchResponse(created), AppJsonContext.Default.EnqueueBatchResponse);
    }

    private async Task<(EffectiveIntent Intent, CanonicalMedia? Media, ExecutionPlan Plan)> PrepareEnqueueAsync(
        ParsedUrlTarget target,
        EffectiveIntent intent,
        CanonicalMedia? media,
        AppSettings settings,
        CancellationToken ct)
    {
        (intent, CanonicalMedia? effectiveMedia) = await RouteBinder.BindAsync(target.Platform, intent, media, ct).ConfigureAwait(false);
        RuntimeCapabilities caps = await BuildRuntimeCapabilitiesAsync(
            target.Platform,
            settings,
            ct,
            forceGuestMode: intent.ForceGuestMode,
            accountProfileId: intent.AccountProfileId).ConfigureAwait(false);
        ExecutionPlan plan = PlanResolver.ResolvePlan(effectiveMedia, intent, caps, SabrPolicy);
        return (intent, effectiveMedia, plan);
    }

    private async Task<IpcResponseEnvelope> HandleQueryTasksAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        QueryTasksRequest body = req.Payload.HasValue
            ? DeserializePayload(req, AppJsonContext.Default.QueryTasksRequest)
            : new QueryTasksRequest();

        TaskPageResult page = Downloads.OverlayActiveTaskSnapshots(
            await Database.QueryTasksPageAsync(
                limit: body.Limit,
                statusFilter: body.StatusFilter,
                searchQuery: body.SearchQuery,
                ct: ct).ConfigureAwait(false));
        return Ok(req.RequestId, page, AppJsonContext.Default.TaskPageResult);
    }

    private async Task<IpcResponseEnvelope> HandleTaskControlAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        TaskControlRequest body = DeserializePayload(req, AppJsonContext.Default.TaskControlRequest);
        TaskRecord? task = await Database.GetTaskAsync(body.TaskId, ct).ConfigureAwait(false);
        if (task is null)
        {
            return Ok(req.RequestId, new TaskControlResponse(false, ErrorMessage: "Task not found"), AppJsonContext.Default.TaskControlResponse);
        }

        switch (body.Action)
        {
            case "pause":
            {
                (bool ok, TaskRecord? latest) = await Downloads.PauseTaskAsync(body.TaskId, ct).ConfigureAwait(false);
                latest ??= await Database.GetTaskAsync(body.TaskId, ct).ConfigureAwait(false);
                return Ok(req.RequestId, new TaskControlResponse(ok, latest), AppJsonContext.Default.TaskControlResponse);
            }
            case "cancel":
            {
                (bool ok, TaskRecord? latest) = await Downloads.CancelTaskAsync(body.TaskId, ct).ConfigureAwait(false);
                latest ??= await Database.GetTaskAsync(body.TaskId, ct).ConfigureAwait(false);
                return Ok(req.RequestId, new TaskControlResponse(ok, latest), AppJsonContext.Default.TaskControlResponse);
            }
            case "resume":
            {
                (bool ok, TaskRecord? latest, string? error) = await Downloads.ResumeTaskAsync(body.TaskId, ct).ConfigureAwait(false);
                latest ??= await Database.GetTaskAsync(body.TaskId, ct).ConfigureAwait(false);
                return Ok(req.RequestId, new TaskControlResponse(ok, latest, ErrorMessage: error), AppJsonContext.Default.TaskControlResponse);
            }
            case "retry":
            case "accept_quality":
            {
                (bool ok, TaskRecord? latest, string? error) = await Downloads.RetryTaskAsync(
                    body.TaskId, ct, acceptRestrictedQuality: body.Action == "accept_quality").ConfigureAwait(false);
                latest ??= await Database.GetTaskAsync(body.TaskId, ct).ConfigureAwait(false);
                return Ok(req.RequestId, new TaskControlResponse(ok, latest, ErrorMessage: error), AppJsonContext.Default.TaskControlResponse);
            }
            case "remove":
            {
                string? outputDirHint = null;
                try
                {
                    EffectiveIntent? intent = JsonSerializer.Deserialize(task.EffectiveIntentJson, AppJsonContext.Default.EffectiveIntent);
                    outputDirHint = intent?.OutputDirectory;
                }
                catch
                {
                    // Best-effort sandbox hint.
                }

                await Downloads.AbortForRemovalAsync(body.TaskId, outputDirHint, ct).ConfigureAwait(false);
                (bool removed, int deleted, int _) = await Database.RemoveTaskAsync(body.TaskId, body.DeleteFiles, ct).ConfigureAwait(false);
                TaskPageResult reloaded = Downloads.OverlayActiveTaskSnapshots(
                    await Database.QueryTasksPageAsync(100, ct: ct).ConfigureAwait(false));
                BroadcastPush("tasks.reloaded", reloaded, AppJsonContext.Default.TaskPageResult);
                return Ok(req.RequestId, new TaskControlResponse(removed, DeletedFiles: deleted), AppJsonContext.Default.TaskControlResponse);
            }
            case "open_file":
            {
                string? targetFile = task.Artifacts.FirstOrDefault(a => a.Kind == ArtifactKind.PrimaryMedia && File.Exists(a.FullPath))?.FullPath
                                     ?? task.Artifacts.FirstOrDefault(a => File.Exists(a.FullPath))?.FullPath;
                if (targetFile is null)
                {
                    return Ok(req.RequestId, new TaskControlResponse(false, task, ErrorMessage: "Output file not found on disk."), AppJsonContext.Default.TaskControlResponse);
                }

                Process.Start(new ProcessStartInfo { FileName = targetFile, UseShellExecute = true });
                return Ok(req.RequestId, new TaskControlResponse(true, task), AppJsonContext.Default.TaskControlResponse);
            }
            case "open_folder":
            {
                string? targetFile = task.Artifacts.FirstOrDefault(a => File.Exists(a.FullPath))?.FullPath;
                if (targetFile is not null)
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"/select,\"{targetFile}\"",
                        UseShellExecute = true,
                    });
                    return Ok(req.RequestId, new TaskControlResponse(true, task), AppJsonContext.Default.TaskControlResponse);
                }

                string dir = Settings.GetSnapshot().DefaultPreset.OutputDirectory;
                if (Directory.Exists(dir))
                {
                    Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
                    return Ok(req.RequestId, new TaskControlResponse(true, task), AppJsonContext.Default.TaskControlResponse);
                }

                return Ok(req.RequestId, new TaskControlResponse(false, task, ErrorMessage: "Folder does not exist."), AppJsonContext.Default.TaskControlResponse);
            }
            default:
                return Ok(req.RequestId, new TaskControlResponse(false, task, ErrorMessage: $"Unknown action: {body.Action}"), AppJsonContext.Default.TaskControlResponse);
        }
    }

    private IpcResponseEnvelope HandleUpdateSettings(IpcRequestEnvelope req)
    {
        UpdateSettingsRequest body = DeserializePayload(req, AppJsonContext.Default.UpdateSettingsRequest);
        string exePath = Environment.ProcessPath ?? Path.Combine(Paths.AppRoot, "FluentYTDL.exe");
        string icoPath = exePath;

        AppSettings incoming = body.Settings;

        if (body.DesktopShortcutEnabled.HasValue)
        {
            ShellIntegrationService.SetShortcutEnabled(
                ShellIntegrationService.GetDesktopShortcutPath(),
                body.DesktopShortcutEnabled.Value,
                exePath,
                Paths.AppRoot,
                icoPath);
            incoming = incoming with { DesktopShortcutEnabled = body.DesktopShortcutEnabled.Value };
        }

        if (body.StartMenuShortcutEnabled.HasValue)
        {
            ShellIntegrationService.SetShortcutEnabled(
                ShellIntegrationService.GetStartMenuShortcutPath(),
                body.StartMenuShortcutEnabled.Value,
                exePath,
                Paths.AppRoot,
                icoPath);
            incoming = incoming with { StartMenuShortcutEnabled = body.StartMenuShortcutEnabled.Value };
        }

        if (body.ToolsInUserPath.HasValue)
        {
            ShellIntegrationService.SetToolsInUserPath(Paths, body.ToolsInUserPath.Value);
            incoming = incoming with { AddToolsToUserPath = body.ToolsInUserPath.Value };
        }

        return SaveSettings(req, _ => incoming);
    }

    private IpcResponseEnvelope HandleChangePreset(IpcRequestEnvelope req)
    {
        ChangeDownloadPresetRequest body = DeserializePayload(req, AppJsonContext.Default.ChangeDownloadPresetRequest);
        return SaveSettings(req, s => DownloadPresets.Change(s, body));
    }

    private IpcResponseEnvelope HandleBackupSettings(IpcRequestEnvelope req)
    {
        SettingsBackupRequest body = DeserializePayload(req, AppJsonContext.Default.SettingsBackupRequest);
        File.WriteAllText(body.Path, SettingsBackup.Write(Settings.GetSnapshot()));
        return Ok(req.RequestId, new ExportPathResponse(body.Path), AppJsonContext.Default.ExportPathResponse);
    }

    private IpcResponseEnvelope HandleRestoreSettings(IpcRequestEnvelope req)
    {
        SettingsBackupRequest body = DeserializePayload(req, AppJsonContext.Default.SettingsBackupRequest);
        return SettingsBackup.Read(File.ReadAllText(body.Path), Settings.GetSnapshot()) is { } restored
            ? SaveSettings(req, _ => restored)
            : Fail(req.RequestId, ContractCodeCatalog.IpcErrors.SettingsBackupInvalid);
    }

    /// <summary>Saves changed settings and puts them into effect everywhere.</summary>
    private IpcResponseEnvelope SaveSettings(IpcRequestEnvelope req, Func<AppSettings, AppSettings> change)
    {
        AppSettings prev = Settings.GetSnapshot();
        AppSettings saved = Settings.Update(change);
        Downloads.SetMaxConcurrency(saved.MaxConcurrentDownloads);
        if (prev.ProxyMode != saved.ProxyMode
            || !string.Equals(prev.ProxyAddress?.Trim(), saved.ProxyAddress?.Trim(), StringComparison.Ordinal))
        {
            Auth.ResetGuestSessionSabrOnly();
            _ = Pot.InvalidateCachesAsync(_disposeCts.Token);
        }

        ApplyThemeToAllWindows(saved);
        BroadcastPush("settings.updated", saved, AppJsonContext.Default.AppSettings);

        var resp = new UpdateSettingsResponse(
            saved,
            CustomArgsSanitizer.ValidateAll(saved),
            File.Exists(ShellIntegrationService.GetDesktopShortcutPath()),
            File.Exists(ShellIntegrationService.GetStartMenuShortcutPath()),
            ShellIntegrationService.AreToolsInUserPath(Paths));

        return Ok(req.RequestId, resp, AppJsonContext.Default.UpdateSettingsResponse);
    }

    private IpcResponseEnvelope HandleValidateCustomArgs(IpcRequestEnvelope req)
    {
        ValidateCustomArgsRequest body = DeserializePayload(req, AppJsonContext.Default.ValidateCustomArgsRequest);
        AppSettings candidate = Settings.GetSnapshot() with
        {
            CustomDiscoveryArgs = body.DiscoveryArgs ?? string.Empty,
            CustomDownloadArgs = body.DownloadArgs ?? string.Empty,
        };
        CustomArgsValidationResult result = CustomArgsSanitizer.ValidateAll(candidate);
        return Ok(req.RequestId, result, AppJsonContext.Default.CustomArgsValidationResult);
    }

    private async Task<IpcResponseEnvelope> HandleOpenInteractiveAuthAsync(IpcRequestEnvelope req, MainForm callerForm, CancellationToken ct)
    {
        OpenInteractiveAuthRequest body = DeserializePayload(req, AppJsonContext.Default.OpenInteractiveAuthRequest);
        AppSettings settings = Settings.GetSnapshot();
        SignInOutcome outcome = await RunOnUiAsync(
            callerForm,
            () => WebView2AuthDialog.ShowAndCaptureAsync(callerForm, body.Platform, body.ProfileId, Paths, settings, ResolveEffectiveLanguage(settings.Language), Auth, Observability)).ConfigureAwait(false);

        AccountAuthStatus status = await Auth.GetAuthStatusAsync(body.Platform, ct).ConfigureAwait(false);
        return Ok(req.RequestId, new AuthOperationResponse(status, outcome.Import, outcome.NextStep), AppJsonContext.Default.AuthOperationResponse);
    }

    private async Task<IpcResponseEnvelope> HandleImportCookiesAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        ImportCookieTextRequest body = DeserializePayload(req, AppJsonContext.Default.ImportCookieTextRequest);
        string label = string.IsNullOrWhiteSpace(body.AccountLabel) ? "Imported Cookies" : body.AccountLabel.Trim();
        CookieImportResult result = await Auth.ImportCookieTextAsync(body.Platform, label, body.CookieText, body.ProfileId, ct).ConfigureAwait(false);
        AccountAuthStatus status = await Auth.GetAuthStatusAsync(body.Platform, ct).ConfigureAwait(false);
        return Ok(req.RequestId, new AuthOperationResponse(status, result), AppJsonContext.Default.AuthOperationResponse);
    }

    private async Task<IpcResponseEnvelope> HandleSwitchProfileAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        SwitchAccountProfileRequest body = DeserializePayload(req, AppJsonContext.Default.SwitchAccountProfileRequest);
        await Auth.SwitchActiveProfileAsync(body.Platform, body.ProfileId, ct).ConfigureAwait(false);
        Sessions.CheckSoon();
        AccountAuthStatus status = await Auth.GetAuthStatusAsync(body.Platform, ct).ConfigureAwait(false);
        return Ok(req.RequestId, new AuthOperationResponse(status), AppJsonContext.Default.AuthOperationResponse);
    }

    /// <summary>"Renew now". The result is the account's new state, which the push also carries to other windows.</summary>
    private async Task<IpcResponseEnvelope> HandleRenewProfileAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        RenewAccountProfileRequest body = DeserializePayload(req, AppJsonContext.Default.RenewAccountProfileRequest);
        await Sessions.RenewAsync(body.ProfileId, evenIfInUse: false, ct).ConfigureAwait(false);
        AccountAuthStatus status = await Auth.GetAuthStatusAsync(body.Platform, ct).ConfigureAwait(false);
        return Ok(req.RequestId, new AuthOperationResponse(status), AppJsonContext.Default.AuthOperationResponse);
    }

    private async Task<IpcResponseEnvelope> HandleDeleteProfileAsync(IpcRequestEnvelope req, MainForm callerForm, CancellationToken ct)
    {
        DeleteAccountProfileRequest body = DeserializePayload(req, AppJsonContext.Default.DeleteAccountProfileRequest);
        string? browserProfile = await Auth.DeleteProfileAsync(body.ProfileId, ct).ConfigureAwait(false);
        if (browserProfile is not null)
        {
            _ = DeleteBrowserProfilesAsync(callerForm, [browserProfile]);
        }

        AccountAuthStatus status = await Auth.GetAuthStatusAsync(body.Platform, ct).ConfigureAwait(false);
        return Ok(req.RequestId, new AuthOperationResponse(status), AppJsonContext.Default.AuthOperationResponse);
    }

    private async Task<IpcResponseEnvelope> HandleRenameProfileAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        RenameAccountProfileRequest body = DeserializePayload(req, AppJsonContext.Default.RenameAccountProfileRequest);
        await Auth.RenameProfileAsync(body.ProfileId, body.Label, ct).ConfigureAwait(false);
        AccountAuthStatus status = await Auth.GetAuthStatusAsync(body.Platform, ct).ConfigureAwait(false);
        return Ok(req.RequestId, new AuthOperationResponse(status), AppJsonContext.Default.AuthOperationResponse);
    }

    /// <summary>Failures are only logged: the sweep at the next start tries again.</summary>
    private async Task DeleteBrowserProfilesAsync(Form uiOwner, IReadOnlyCollection<string> names)
    {
        try
        {
            await RunOnUiAsync(uiOwner, async () =>
            {
                await AccountBrowser.DeleteProfilesAsync(Paths, Settings.GetSnapshot(), names);
                return true;
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Observability.Log(TraceLogLevel.Warning, "auth", $"Could not delete {names.Count} browser profile(s): {ex.Message}");
        }
    }

    private async Task<IpcResponseEnvelope> HandleToggleSabrAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        ToggleSabrFlagRequest body = DeserializePayload(req, AppJsonContext.Default.ToggleSabrFlagRequest);
        await Auth.MarkProfileSabrOnlyAsync(body.ProfileId, body.SabrOnly, ct).ConfigureAwait(false);
        AccountAuthStatus status = await Auth.GetAuthStatusAsync(body.Platform, ct).ConfigureAwait(false);
        return Ok(req.RequestId, new AuthOperationResponse(status), AppJsonContext.Default.AuthOperationResponse);
    }

    private IpcResponseEnvelope HandleGatekeeperResume(IpcRequestEnvelope req)
    {
        Gatekeeper.Resume();
        return Ok(req.RequestId, ToGatekeeperDto(Gatekeeper.CurrentStatus), AppJsonContext.Default.GatekeeperStatusDto);
    }

    private async Task<IpcResponseEnvelope> HandleInspectToolchainAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        _cachedTools = await Toolchain.InspectAllToolsAsync(ct).ConfigureAwait(false);
        return Ok(req.RequestId, _cachedTools, AppJsonContext.Default.IReadOnlyListToolStatusRecord);
    }

    private async Task<IpcResponseEnvelope> HandleImportLocalToolAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        ImportLocalToolRequest body = DeserializePayload(req, AppJsonContext.Default.ImportLocalToolRequest);
        try
        {
            ToolStatusRecord updated = await Toolchain.ImportLocalToolAsync(body.ToolKind, body.FilePath, ct: ct, core: body.Channel).ConfigureAwait(false);
            await RefreshAndBroadcastToolchainAsync(NeedsPotCheck(body.ToolKind), ct).ConfigureAwait(false);
            return Ok(req.RequestId, updated, AppJsonContext.Default.ToolStatusRecord);
        }
        finally
        {
            _ = ToolUpdates.RecheckAsync(_disposeCts.Token);
        }
    }

    private async Task<IpcResponseEnvelope> HandlePotProbeAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        _cachedPotStatus = await Pot.RunDiagnosticProbeAsync(ct).ConfigureAwait(false);
        return Ok(req.RequestId, _cachedPotStatus, AppJsonContext.Default.PotDiagnosticStatus);
    }

    private async Task<IpcResponseEnvelope> HandlePotInvalidateCacheAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        _ = await Pot.InvalidateCachesAsync(ct).ConfigureAwait(false);
        _cachedPotStatus = await Pot.RunDiagnosticProbeAsync(ct).ConfigureAwait(false);
        return Ok(req.RequestId, _cachedPotStatus, AppJsonContext.Default.PotDiagnosticStatus);
    }

    private async Task<IpcResponseEnvelope> HandlePotRestartAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        Pot.Stop();
        await Pot.EnsureStartedAsync(ct: ct).ConfigureAwait(false);
        _cachedPotStatus = await Pot.RunDiagnosticProbeAsync(ct).ConfigureAwait(false);
        return Ok(req.RequestId, _cachedPotStatus, AppJsonContext.Default.PotDiagnosticStatus);
    }

    private async Task<IpcResponseEnvelope> HandlePotRepairAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        try
        {
            await Toolchain.RepairPotAsync(ct).ConfigureAwait(false);
            await RefreshAndBroadcastToolchainAsync(refreshPot: true, ct).ConfigureAwait(false);
            return Ok(req.RequestId, _cachedPotStatus!, AppJsonContext.Default.PotDiagnosticStatus);
        }
        finally
        {
            _ = ToolUpdates.RecheckAsync(_disposeCts.Token);
        }
    }

    /// <summary>The verification component runs on Deno and plugs into yt-dlp.</summary>
    private static bool NeedsPotCheck(ExternalToolKind changed) =>
        changed is ExternalToolKind.PotProvider or ExternalToolKind.Deno or ExternalToolKind.YtDlp;

    private async Task RefreshAndBroadcastToolchainAsync(bool refreshPot, CancellationToken ct)
    {
        _cachedTools = await Toolchain.InspectAllToolsAsync(ct).ConfigureAwait(false);
        KeepUserPathCurrent();
        BroadcastPush("toolchain.updated", _cachedTools, AppJsonContext.Default.IReadOnlyListToolStatusRecord);
        if (refreshPot)
        {
            _cachedPotStatus = await Pot.RunDiagnosticProbeAsync(ct).ConfigureAwait(false);
            BroadcastPush("pot.updated", _cachedPotStatus, AppJsonContext.Default.PotDiagnosticStatus);
        }
    }

    /// <summary>The folder of the yt-dlp core on the user's PATH changes when a preferred core is installed.</summary>
    private void KeepUserPathCurrent()
    {
        if (Settings.GetSnapshot().AddToolsToUserPath)
        {
            ShellIntegrationService.SetToolsInUserPath(Paths, enabled: true);
        }
    }

    private async Task OnDeferredPotCommitCompletedAsync()
    {
        await RefreshAndBroadcastToolchainAsync(refreshPot: true, _disposeCts.Token).ConfigureAwait(false);
        await ToolUpdates.RecheckAsync(_disposeCts.Token).ConfigureAwait(false);
    }

    private async Task<IpcResponseEnvelope> HandleMediaInspectAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        InspectMediaFileRequest body = DeserializePayload(req, AppJsonContext.Default.InspectMediaFileRequest);
        MediaInspectionReport report = await Inspector.InspectAsync(body.FilePath, ct).ConfigureAwait(false);
        return Ok(req.RequestId, report, AppJsonContext.Default.MediaInspectionReport);
    }

    private async Task<IpcResponseEnvelope> HandleMediaExportReportAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        ExportMediaReportRequest body = DeserializePayload(req, AppJsonContext.Default.ExportMediaReportRequest);
        MediaInspectionReport report = await Inspector.InspectAsync(body.MediaFilePath, ct).ConfigureAwait(false);
        await MediaInspector.ExportRedactedReportAsync(report, body.OutputJsonPath, ct).ConfigureAwait(false);
        return Ok(req.RequestId, new ExportPathResponse(body.OutputJsonPath), AppJsonContext.Default.ExportPathResponse);
    }

    private async Task<IpcResponseEnvelope> HandleExportBugBundleAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        ExportBugBundleRequest body = DeserializePayload(req, AppJsonContext.Default.ExportBugBundleRequest);
        TaskRecord? focusTask = !string.IsNullOrWhiteSpace(body.FocusTaskId)
            ? await Database.GetTaskAsync(body.FocusTaskId, ct).ConfigureAwait(false)
            : null;
        IReadOnlyList<ToolStatusRecord> tools = _cachedTools.Count > 0
            ? _cachedTools
            : await Toolchain.InspectAllToolsAsync(ct).ConfigureAwait(false);

        string exportedPath = await BugBundleExporter.ExportAsync(
            Paths,
            Settings.GetSnapshot(),
            Observability,
            tools,
            focusTask,
            body.OutputZipPath,
            ct).ConfigureAwait(false);

        return Ok(req.RequestId, new ExportPathResponse(exportedPath), AppJsonContext.Default.ExportPathResponse);
    }

    private async Task<IpcResponseEnvelope> HandleNotificationsChangeAsync(IpcRequestEnvelope req, Task change, CancellationToken ct)
    {
        await change.ConfigureAwait(false);
        IReadOnlyList<NotificationRecord> list = await Notifications.ListAsync(ct: ct).ConfigureAwait(false);
        BroadcastPush("notifications.updated", list, AppJsonContext.Default.IReadOnlyListNotificationRecord);
        return Ok(req.RequestId, list, AppJsonContext.Default.IReadOnlyListNotificationRecord);
    }

    private async Task<IpcResponseEnvelope> HandleLegacyImportAsync(IpcRequestEnvelope req, CancellationToken ct)
    {
        ImportLegacyDataRequest body = DeserializePayload(req, AppJsonContext.Default.ImportLegacyDataRequest);
        LegacyImportResult result = await LegacyMigrationService.ImportAsync(
            Settings,
            Database,
            body.ConfigJsonPath,
            body.LegacyDbPath,
            ct).ConfigureAwait(false);

        ApplyThemeToAllWindows(result.Settings);
        BroadcastPush("settings.updated", result.Settings, AppJsonContext.Default.AppSettings);
        TaskPageResult importedPage = Downloads.OverlayActiveTaskSnapshots(
            await Database.QueryTasksPageAsync(100, ct: ct).ConfigureAwait(false));
        BroadcastPush("tasks.reloaded", importedPage, AppJsonContext.Default.TaskPageResult);
        return Ok(req.RequestId, result, AppJsonContext.Default.LegacyImportResult);
    }

    private async Task<IpcResponseEnvelope> HandlePickFileSystemAsync(IpcRequestEnvelope req, MainForm callerForm)
    {
        PickFileSystemRequest body = DeserializePayload(req, AppJsonContext.Default.PickFileSystemRequest);
        PickFileSystemResponse result = await RunOnUiAsync(callerForm, () =>
        {
            switch (body.Mode)
            {
                case "folder":
                {
                    using var dlg = new FolderBrowserDialog
                    {
                        Description = body.Title ?? "Select Folder",
                        UseDescriptionForTitle = true,
                        SelectedPath = !string.IsNullOrWhiteSpace(body.InitialDirectory) && Directory.Exists(body.InitialDirectory)
                            ? body.InitialDirectory
                            : Paths.ResolveDefaultDownloadDirectory(),
                    };
                    return Task.FromResult(dlg.ShowDialog(callerForm) == DialogResult.OK
                        ? new PickFileSystemResponse(false, dlg.SelectedPath)
                        : new PickFileSystemResponse(true, null));
                }
                case "save_file":
                {
                    using var dlg = new SaveFileDialog
                    {
                        Title = body.Title ?? "Save File",
                        Filter = body.Filter ?? "All files (*.*)|*.*",
                        FileName = body.DefaultFileName ?? string.Empty,
                        InitialDirectory = !string.IsNullOrWhiteSpace(body.InitialDirectory) && Directory.Exists(body.InitialDirectory)
                            ? body.InitialDirectory
                            : Paths.ResolveDefaultDownloadDirectory(),
                    };
                    return Task.FromResult(dlg.ShowDialog(callerForm) == DialogResult.OK
                        ? new PickFileSystemResponse(false, dlg.FileName)
                        : new PickFileSystemResponse(true, null));
                }
                default:
                {
                    using var dlg = new OpenFileDialog
                    {
                        Title = body.Title ?? "Open File",
                        Filter = body.Filter ?? "All files (*.*)|*.*",
                        InitialDirectory = !string.IsNullOrWhiteSpace(body.InitialDirectory) && Directory.Exists(body.InitialDirectory)
                            ? body.InitialDirectory
                            : Paths.AppRoot,
                    };
                    return Task.FromResult(dlg.ShowDialog(callerForm) == DialogResult.OK
                        ? new PickFileSystemResponse(false, dlg.FileName)
                        : new PickFileSystemResponse(true, null));
                }
            }
        }).ConfigureAwait(false);

        return Ok(req.RequestId, result, AppJsonContext.Default.PickFileSystemResponse);
    }

    private IpcResponseEnvelope HandleOpenLogsDir(IpcRequestEnvelope req)
    {
        Directory.CreateDirectory(Paths.LogsDir);
        Process.Start(new ProcessStartInfo { FileName = Paths.LogsDir, UseShellExecute = true });
        return Ok(req.RequestId, new ExportPathResponse(Paths.LogsDir), AppJsonContext.Default.ExportPathResponse);
    }

    private IpcResponseEnvelope HandleOpenDetachedWindow(IpcRequestEnvelope req)
    {
        OpenDetachedWindowRequest body = DeserializePayload(req, AppJsonContext.Default.OpenDetachedWindowRequest);
        if (body.Route == "tasks")
        {
            PrimaryWindow?.BeginInvoke(PrimaryWindow.RestoreFromTrayAndFocus);
            BroadcastPush("window.show_tasks", body, AppJsonContext.Default.OpenDetachedWindowRequest);
        }
        else
        {
            OpenOrFocusDetachedWindow(body.Route);
        }

        return Ok(req.RequestId, new ExportPathResponse(body.Route), AppJsonContext.Default.ExportPathResponse);
    }

    private async Task<RuntimeCapabilities> BuildRuntimeCapabilitiesAsync(
        PlatformKind platform,
        AppSettings settings,
        CancellationToken ct,
        bool? forceGuestMode = null,
        string? accountProfileId = null)
    {
        AccountPlatformKind acctPlatform = platform == PlatformKind.Twitter ? AccountPlatformKind.X : AccountPlatformKind.YouTube;
        ResolvedExecutionAuth auth = await Auth.ResolveExecutionAuthAsync(acctPlatform, forceGuestMode, ct, accountProfileId).ConfigureAwait(false);
        bool potReady = platform != PlatformKind.Youtube || (settings.PotEnabled && Pot.IsReadyAndUsable);
        return new RuntimeCapabilities(
            PotEnabled: settings.PotEnabled,
            IsAnonymousMode: acctPlatform == AccountPlatformKind.YouTube && auth.IsEffectiveGuest,
            AccountSabrRestricted: auth.EffectiveSabrOnly,
            HasAccountCredential: auth.SavedProfile is not null,
            ConcurrentFragments: settings.ConcurrentFragments,
            Retries: settings.RetryBudget,
            PotReady: potReady);
    }

    private void OnDownloadTaskUpdated(TaskRecord task)
    {
        long now = Environment.TickCount64;
        bool statusChanged = !_lastPushedStatuses.TryGetValue(task.Id, out TaskStatusKind prevStatus) || prevStatus != task.Status;
        _lastPushedStatuses[task.Id] = task.Status;

        bool hasLiveRate = task.Status == TaskStatusKind.Downloading && task.SpeedBytesPerSec is > 0;
        bool hadLiveRate = _lastPushedHadLiveRate.TryGetValue(task.Id, out bool prevHasRate) && prevHasRate;
        bool telemetryRecovered = hasLiveRate && !hadLiveRate;

        if (!statusChanged && !telemetryRecovered && task.Status == TaskStatusKind.Downloading)
        {
            long prevTick = _lastTaskPushMs.GetOrAdd(task.Id, 0);
            if (now - prevTick < 150)
            {
                return;
            }
        }

        if (task.Status == TaskStatusKind.Downloading)
        {
            _lastPushedHadLiveRate[task.Id] = hasLiveRate;
        }
        else
        {
            _lastPushedHadLiveRate.TryRemove(task.Id, out _);
        }

        _lastTaskPushMs[task.Id] = now;
        BroadcastTaskSnapshot(task, forceImmediate: statusChanged || telemetryRecovered);

        // Tasks put aside for their quality are reported once, when the queue is done.
        if (statusChanged
            && task.StatusDetailCode != ContractCodeCatalog.QualityRestricted
            && task.Status is TaskStatusKind.Completed or TaskStatusKind.Failed or TaskStatusKind.AttentionNeeded)
        {
            string severity = task.Status == TaskStatusKind.Completed ? "info" : "warning";
            string code = task.Status switch
            {
                TaskStatusKind.Completed => ContractCodeCatalog.Notifications.TaskCompleted,
                TaskStatusKind.AttentionNeeded => ContractCodeCatalog.Notifications.TaskAttentionNeeded,
                _ => ContractCodeCatalog.Notifications.TaskFailed,
            };
            var parms = new Dictionary<string, string>
            {
                [ContractCodeCatalog.Notifications.ParamTitle] = task.Title,
                [ContractCodeCatalog.Notifications.ParamTaskId] = task.Id,
                [ContractCodeCatalog.Notifications.ParamDetail] = task.StatusDetailCode ?? string.Empty,
            };

            _ = AddNotificationAsync(severity, code, parms);
        }
    }

    private void OnTasksShelved(int count) => _ = AddNotificationAsync(
        "warning",
        ContractCodeCatalog.Notifications.QualityShelved,
        new Dictionary<string, string> { [ContractCodeCatalog.Notifications.ParamCount] = count.ToString(CultureInfo.InvariantCulture) });

    private async Task AddNotificationAsync(string severity, string code, Dictionary<string, string> parameters)
    {
        try
        {
            await Notifications.AddAsync(severity, code, parameters, _disposeCts.Token).ConfigureAwait(false);
            IReadOnlyList<NotificationRecord> list = await Notifications.ListAsync(ct: _disposeCts.Token).ConfigureAwait(false);
            BroadcastPush("notifications.updated", list, AppJsonContext.Default.IReadOnlyListNotificationRecord);
        }
        catch
        {
            // Non-critical notification failure.
        }
    }

    private void BroadcastTaskSnapshot(TaskRecord task, bool forceImmediate)
    {
        if (forceImmediate)
        {
            _lastTaskPushMs[task.Id] = Environment.TickCount64;
        }

        BroadcastPush("task.updated", task, AppJsonContext.Default.TaskRecord);
    }

    private void OnObservabilityEntryLogged(TraceLogEntry entry)
    {
        _pendingLogBatch.Enqueue(entry);
        if (Interlocked.Exchange(ref _logTimerScheduled, 1) == 0)
        {
            try
            {
                _logFlushTimer.Change(200, Timeout.Infinite);
            }
            catch
            {
                Interlocked.Exchange(ref _logTimerScheduled, 0);
            }
        }
    }

    private void FlushPendingLogBatch()
    {
        Interlocked.Exchange(ref _logTimerScheduled, 0);
        if (_pendingLogBatch.IsEmpty)
        {
            return;
        }

        List<TraceLogEntry> batch = [];
        while (batch.Count < 100 && _pendingLogBatch.TryDequeue(out TraceLogEntry? item))
        {
            batch.Add(item);
        }

        if (batch.Count > 0)
        {
            BroadcastPush("logs.batch", batch, AppJsonContext.Default.ListTraceLogEntry);
        }

        if (!_pendingLogBatch.IsEmpty && Interlocked.Exchange(ref _logTimerScheduled, 1) == 0)
        {
            try
            {
                _logFlushTimer.Change(200, Timeout.Infinite);
            }
            catch
            {
                Interlocked.Exchange(ref _logTimerScheduled, 0);
            }
        }
    }

    private void OnGatekeeperStatusChanged(GatekeeperStatus status) =>
        BroadcastPush("gatekeeper.changed", ToGatekeeperDto(status), AppJsonContext.Default.GatekeeperStatusDto);

    private void OnToolUpdatesChanged(ToolUpdatesSnapshot updates) =>
        BroadcastPush(ContractCodeCatalog.PushTopics.ToolUpdatesChanged, updates, AppJsonContext.Default.ToolUpdatesSnapshot);

    private void OnAppUpdateChanged(AppUpdateState state)
    {
        BroadcastPush(ContractCodeCatalog.PushTopics.AppUpdateChanged, state, AppJsonContext.Default.AppUpdateState);
        if (state.Phase == AppUpdatePhase.Restarting)
        {
            PrimaryWindow?.BeginInvoke(PrimaryWindow.ForceExitApplication);
        }
    }

    private static GatekeeperStatusDto ToGatekeeperDto(GatekeeperStatus s) =>
        new(s.PausedByRateLimit, s.ReasonCode, s.TrippedAtUtc);

    /// <summary>
    /// Called by windows on WM_SETTINGCHANGE / WM_DWMCOLORIZATIONCOLORCHANGED / WM_THEMECHANGED. Every top-level
    /// window receives the broadcast, so changes are de-duplicated against the last pushed value.
    /// </summary>
    public void NotifySystemAppearanceMaybeChanged()
    {
        SystemAppearancePayload current = SystemAppearance.Read();
        lock (_appearanceLock)
        {
            if (_lastAppearance == current)
            {
                return;
            }

            _lastAppearance = current;
        }

        AppSettings settings = Settings.GetSnapshot();
        if (settings.Theme == AppThemeMode.System)
        {
            ApplyThemeToAllWindows(settings);
        }

        BroadcastPush(ContractCodeCatalog.PushTopics.SystemAccent, current, AppJsonContext.Default.SystemAppearancePayload);
    }

    public void ApplyThemeToAllWindows(AppSettings settings)
    {
        bool dark = SystemAppearance.ResolveIsDark(settings.Theme);
        bool isLiquidGlass = settings.UiMaterial == UiMaterialKind.LiquidGlass;
        bool flatAmbient = settings.AmbientMode != AmbientModeKind.Aurora;
        const string backdrop = "mica";

        List<MainForm> snapshot;
        lock (_windowsLock)
        {
            snapshot = _windows.Where(w => !w.IsDisposed && w.IsHandleCreated).ToList();
        }

        foreach (MainForm form in snapshot)
        {
            form.BeginInvoke(() => form.SetThemeAndBackdrop(dark, backdrop, isLiquidGlass, flatAmbient));
        }
    }

    private void BroadcastPush<T>(string topic, T payload, JsonTypeInfo<T> typeInfo)
    {
        JsonElement dataEl = JsonSerializer.SerializeToElement(payload, typeInfo);
        long seq = Interlocked.Increment(ref _pushSeq);
        HostPushEnvelope envelope = new(topic, seq, dataEl);
        JsonElement envelopeEl = JsonSerializer.SerializeToElement(envelope, AppJsonContext.Default.HostPushEnvelope);

        List<MainForm> targets;
        lock (_windowsLock)
        {
            targets = _windows.Where(w => !w.IsDisposed && w.IsHandleCreated).ToList();
        }

        foreach (MainForm form in targets)
        {
            form.PostWireMessage("ipc:push", envelopeEl);
        }
    }

    private static T DeserializePayload<T>(IpcRequestEnvelope req, JsonTypeInfo<T> typeInfo)
    {
        if (!req.Payload.HasValue)
        {
            throw new InvalidDataException($"Missing IPC payload for '{req.Command}'.");
        }

        return req.Payload.Value.Deserialize(typeInfo)
               ?? throw new InvalidDataException($"Invalid IPC payload for '{req.Command}'.");
    }

    private IpcResponseEnvelope Ok<T>(string requestId, T data, JsonTypeInfo<T> typeInfo) =>
        new(
            requestId,
            Ok: true,
            Data: JsonSerializer.SerializeToElement(data, typeInfo),
            ErrorCode: null,
            ErrorParameters: null,
            StateSeq: Interlocked.Increment(ref _pushSeq));

    private IpcResponseEnvelope Fail(string requestId, string errorCode, IReadOnlyDictionary<string, string>? parameters = null) =>
        new(
            requestId,
            Ok: false,
            Data: null,
            ErrorCode: errorCode,
            ErrorParameters: parameters,
            StateSeq: Interlocked.Increment(ref _pushSeq));

    private static Task<T> RunOnUiAsync<T>(Form owner, Func<Task<T>> work)
    {
        if (!owner.InvokeRequired)
        {
            return work();
        }

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        owner.BeginInvoke(async () =>
        {
            try
            {
                T res = await work().ConfigureAwait(true);
                tcs.TrySetResult(res);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }

    private int _disposed;

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _disposeCts.Cancel();
        _logFlushTimer.Dispose();
        Sessions.Dispose();

        Downloads.TaskUpdated -= OnDownloadTaskUpdated;
        Downloads.TasksShelved -= OnTasksShelved;
        Observability.EntryLogged -= OnObservabilityEntryLogged;
        Gatekeeper.StatusChanged -= OnGatekeeperStatusChanged;

        foreach (CancellationTokenSource cts in _inflightRequests.Values)
        {
            try { cts.Cancel(); cts.Dispose(); } catch { /* best effort */ }
        }
        _inflightRequests.Clear();

        await AppUpdates.DisposeAsync().ConfigureAwait(false);
        await ToolUpdates.DisposeAsync().ConfigureAwait(false);
        await Downloads.DisposeAsync().ConfigureAwait(false);
        Gatekeeper.Dispose();
        Pot.Dispose();
        Observability.Dispose();
        _uiEnvLock.Dispose();
        _disposeCts.Dispose();
    }
}
