using System.Text.Json;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Serialization;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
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
using FluentYTDL.Core.Settings;
using FluentYTDL.Core.Storage;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Tests;

public sealed class RouteSwitchTests
{
    private const string Bot = "ERROR: [youtube] x: Sign in to confirm you're not a bot";
    private const string Members = "ERROR: [youtube] x: Join this channel to get access to members-only content";
    private const string SlowDown = "ERROR: unable to download: HTTP Error 429: Too Many Requests";
    private const string Sabr = "WARNING: [youtube] YouTube is forcing SABR streaming for this client.\nERROR: [youtube] x: Requested format is not available";
    private const string Removed = "ERROR: [youtube] x: This video has been removed";
    private const string Forbidden = "ERROR: unable to download video data: HTTP Error 403: Forbidden";

    private static ParsedUrlTarget Video(string id = "WhWc3b3KhnY") => UrlTargetParser.ParseSingle($"https://www.youtube.com/watch?v={id}");

    [Fact]
    public async Task VisitorBlocked_SwitchesToTheAccount_AndTheNextVideoStartsThere()
    {
        await using Rig rig = await Rig.CreateAsync();
        rig.Read = r => r.Guest ? Bot : null;

        CanonicalMedia first = await rig.ExtractAsync(Video());
        CanonicalMedia second = await rig.ExtractAsync(Video("aqz-KE-bpKQ"));

        Assert.False(first.ResolvedAsGuest);
        Assert.False(second.ResolvedAsGuest);
        Assert.Equal(["guest:stable", "account:stable", "account:stable"], rig.Runs);

        rig.Engine.Routes.ForgetWhatWorked();
        await rig.ExtractAsync(Video("jNQXAC9IVRw"));
        Assert.Equal("guest:stable", rig.Runs[3]);
    }

    [Fact]
    public async Task MembersVideo_GoesToTheAccount_ButOtherVideosStillStartAsVisitor()
    {
        await using Rig rig = await Rig.CreateAsync();
        rig.Read = r => r.Guest && rig.Runs.Count == 1 ? Members : null;

        await rig.ExtractAsync(Video());
        await rig.ExtractAsync(Video("aqz-KE-bpKQ"));

        Assert.Equal(["guest:stable", "account:stable", "guest:stable"], rig.Runs);
    }

    [Theory]
    [InlineData(SlowDown, "rate_limited_429")]
    [InlineData(Removed, "video_removed")]
    public async Task TooManyRequests_AndRemovedVideos_AreNotTriedWithTheOtherIdentity(string error, string code)
    {
        await using Rig rig = await Rig.CreateAsync();
        rig.Read = _ => error;

        ExtractionException ex = await Assert.ThrowsAsync<ExtractionException>(() => rig.ExtractAsync(Video()));

        Assert.Equal(code, ex.Diagnosis.Code);
        Assert.Null(ex.Diagnosis.RouteFailures);
        Assert.Single(rig.Runs);
    }

    [Theory]
    [InlineData(RouteIdentityKind.Guest, "guest:stable")]
    [InlineData(RouteIdentityKind.Account, "account:stable")]
    public async Task WithoutSwitching_OnlyTheChosenIdentityIsUsed(RouteIdentityKind only, string expected)
    {
        await using Rig rig = await Rig.CreateAsync();
        rig.Settings.Update(s => s with { FirstRoute = only, SwitchRouteOnFailure = false });
        rig.Read = _ => Bot;

        await Assert.ThrowsAsync<ExtractionException>(() => rig.ExtractAsync(Video()));
        TaskRecord task = await rig.DownloadAsync(Video());

        Assert.Equal("bot_check_sign_in", task.StatusDetailCode);
        Assert.Equal([expected, expected], rig.Runs);
    }

    [Fact]
    public async Task BothFailed_ExplainsEach()
    {
        await using Rig rig = await Rig.CreateAsync();
        rig.Read = r => r.Guest ? Bot : Members;

        TaskRecord task = await rig.DownloadAsync(Video());

        DiagnosisResult diagnosis = JsonSerializer.Deserialize(task.DiagnosisJson!, AppJsonContext.Default.DiagnosisResult)!;
        Assert.Equal("members_only", diagnosis.Code);
        Assert.Equal(
            [
                new RouteFailure(RouteIdentityKind.Guest, YtDlpChannelKind.Stable, "bot_check_sign_in"),
                new RouteFailure(RouteIdentityKind.Account, YtDlpChannelKind.Stable, "members_only"),
            ],
            diagnosis.RouteFailures);
    }

    [Fact]
    public async Task SabrCore_IsTheLastResort_OnlyForAnAccountLimitedToSabr_AndOnlyOnAutomatic()
    {
        await using Rig rig = await Rig.CreateAsync();
        rig.Read = r => r.Guest ? Bot : r.Core == "sabr" ? null : Sabr;

        CanonicalMedia media = await rig.ExtractAsync(Video());
        Assert.Equal(YtDlpChannelKind.Sabr, media.YtDlpCore);
        Assert.Equal(["guest:stable", "account:stable", "account:sabr"], rig.Runs.Distinct());

        rig.Runs.Clear();
        rig.Settings.Update(s => s with { AccountCore = YtDlpChannelKind.Nightly });
        await Assert.ThrowsAsync<ExtractionException>(() => rig.ExtractAsync(Video("aqz-KE-bpKQ")));
        Assert.Equal(["guest:stable", "account:nightly"], rig.Runs.Distinct());
    }

    [Fact]
    public async Task DownloadRefused_StartsOverWithTheOtherIdentity_FromReadingTheVideo()
    {
        await using Rig rig = await Rig.CreateAsync();
        rig.Load = r => r.Guest ? Forbidden : Removed;

        TaskRecord task = await rig.DownloadAsync(Video());

        Assert.Equal(["guest:stable", "load guest:stable", "account:stable", "load account:stable"], rig.Runs);
        Assert.Equal("video_removed", task.StatusDetailCode);
        EffectiveIntent saved = JsonSerializer.Deserialize(task.EffectiveIntentJson, AppJsonContext.Default.EffectiveIntent)!;
        Assert.False(saved.ForceGuestMode);
        Assert.DoesNotContain(rig.Seen, t => t.StatusDetailCode == "http_403_forbidden");
        Assert.Contains(rig.Seen, t => t.StatusDetailCode == "switching_route");
    }

    [Fact]
    public async Task TaskMadeWhileAccountsAreOff_NeverUsesOne_EvenAfterTheyAreOnAgain()
    {
        await using Rig rig = await Rig.CreateAsync();
        rig.Settings.Update(s => s with { TemporaryAnonymousMode = true });
        var binder = new TaskRouteBinder(rig.Settings, rig.Auth, rig.Extractor);
        (EffectiveIntent intent, _) = await binder.BindAsync(PlatformKind.Youtube, rig.Intent, null, default);
        rig.Settings.Update(s => s with { TemporaryAnonymousMode = false });
        rig.Read = _ => Bot;

        await rig.DownloadAsync(Video(), intent);
        Assert.Equal(["guest:stable"], rig.Runs);

        (EffectiveIntent normal, _) = await binder.BindAsync(PlatformKind.Youtube, rig.Intent, null, default);
        Assert.Null(normal.ForceGuestMode);
        Assert.Equal(rig.AccountId, normal.AccountProfileId);
    }

    [Fact]
    public async Task Lists_SwitchWhenNothingWasRead_AndPersonalOnesStartWithTheAccount()
    {
        await using Rig rig = await Rig.CreateAsync();
        rig.Read = r => r.Guest ? "ERROR: [youtube:tab] PLx: The playlist does not exist." : null;
        rig.Json = """{"_type":"url","id":"WhWc3b3KhnY","title":"One","url":"https://www.youtube.com/watch?v=WhWc3b3KhnY"}""";

        int count = await rig.Engine.Routes.StreamListAsync(
            UrlTargetParser.ParseSingle("https://www.youtube.com/playlist?list=PLrAXtmErZgOeiKm4sgNOknGvNjby9efdf"), _ => Task.CompletedTask);
        Assert.Equal(1, count);
        Assert.Equal(["guest:stable", "account:stable"], rig.Runs);

        rig.Runs.Clear();
        await rig.Engine.Routes.StreamListAsync(UrlTargetParser.ParseSingle("https://www.youtube.com/playlist?list=WL"), _ => Task.CompletedTask);
        Assert.Equal(["account:stable"], rig.Runs);
    }

    [Fact]
    public void WhatWorked_IsForgottenAfterAWhile_AndWhenThingsChange()
    {
        var clock = new Clock();
        var memory = new RouteMemory(clock);
        var step = new RouteStep(false, new YtDlpCoreChoice(YtDlpChannelKind.Stable, false));
        memory.Remember(step, "home");
        Assert.Equal(step, memory.Recall("home"));
        Assert.Null(memory.Recall("proxy"));
        clock.Now += RouteMemory.KeptFor;
        Assert.Null(memory.Recall("home"));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed record Run(bool Guest, string Core);

    private sealed class Rig : IAsyncDisposable
    {
        public required TestSandbox Sandbox { get; init; }
        public required SettingsService Settings { get; init; }
        public required AuthService Auth { get; init; }
        public ExtractionCoordinator Extractor { get; private set; } = null!;
        public DownloadEngine Engine { get; private set; } = null!;
        public string AccountId { get; private set; } = "";
        public List<string> Runs { get; } = [];
        public List<TaskRecord> Seen { get; } = [];
        public Func<Run, string?> Read { get; set; } = _ => null;
        public Func<Run, string> Load { get; set; } = _ => Removed;
        public string Json { get; set; } = """
            {"id":"WhWc3b3KhnY","title":"Video","formats":[{"format_id":"18","ext":"mp4","vcodec":"avc1","acodec":"mp4a.40.2","width":1920,"height":1080,"protocol":"https"}]}
            """;

        public EffectiveIntent Intent => IntentCascade.Collapse(GlobalDefaultsConfig.CreateDefault(Path.Combine(Sandbox.RootDir, "dl")));

        public static async Task<Rig> CreateAsync()
        {
            var sb = new TestSandbox();
            var settings = new SettingsService(sb.Paths);
            settings.Update(s => s with { PotEnabled = false });
            var db = new SqliteDatabase(sb.Paths);
            await db.InitializeAsync();
            var auth = new AuthService(sb.Paths, settings, db);
            var obs = new ObservabilityService(sb.Paths);
            var toolchain = new ToolchainManager(sb.Paths, settings: settings, observability: obs);
            var pot = new PotSupervisor(sb.Paths, toolchain, obs, settings);
            var diagnostics = new DiagnosticsEngine(ErrorRuleCatalog.LoadDefault());
            var gate = new NetworkGatekeeper(settings);
            var rig = new Rig { Sandbox = sb, Settings = settings, Auth = auth };
            rig.Extractor = new ExtractionCoordinator(sb.Paths, settings, auth, toolchain, pot, diagnostics, obs, gate)
            {
                ProcessRunnerOverride = (exe, args, _, _, onLine, _) =>
                {
                    Run run = Describe(exe, args);
                    rig.Runs.Add($"{(run.Guest ? "guest" : "account")}:{run.Core}");
                    string? error = rig.Read(run);
                    string line = error ?? rig.Json;
                    onLine?.Invoke(line);
                    return Task.FromResult(new ProcessRunResult(error is null ? 0 : 1, false, line.Split('\n')));
                },
            };
            rig.Engine = new DownloadEngine(
                sb.Paths, settings, db, auth, toolchain, pot, rig.Extractor, new PostProcessor(sb.Paths, toolchain, new MediaInspector(sb.Paths, toolchain)), diagnostics, obs, gate)
            {
                DownloadRunnerOverride = (exe, args, _, _, _, _) =>
                {
                    Run run = Describe(exe, args);
                    rig.Runs.Add($"load {(run.Guest ? "guest" : "account")}:{run.Core}");
                    return Task.FromResult(new ProcessRunResult(1, false, [rig.Load(run)]));
                },
            };
            long future = DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds();
            CookieEntryData[] cookies =
            [
                .. new[] { "LOGIN_INFO", "SAPISID", "SID" }.Select(n => new CookieEntryData(".youtube.com", true, "/", true, future, n, "v")),
            ];
            rig.AccountId = (await auth.ImportCookieTextAsync(AccountPlatformKind.YouTube, "Me", AuthService.FormatNetscapeCookies(cookies))).ProfileId!;
            return rig;
        }

        public async Task<CanonicalMedia> ExtractAsync(ParsedUrlTarget target) =>
            await Engine.Routes.ExtractAsync(target, await Engine.Routes.PlanAsync(target, default));

        public async Task<TaskRecord> DownloadAsync(ParsedUrlTarget target, EffectiveIntent? intent = null)
        {
            var done = new TaskCompletionSource<TaskRecord>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnUpdate(TaskRecord rec)
            {
                lock (Seen)
                {
                    Seen.Add(rec);
                }

                if (rec.Status is TaskStatusKind.AttentionNeeded or TaskStatusKind.Failed or TaskStatusKind.Completed)
                {
                    done.TrySetResult(rec);
                }
            }

            Engine.TaskUpdated += OnUpdate;
            await Engine.EnqueueAsync(target, intent ?? Intent, null, null);
            TaskRecord final = await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Engine.TaskUpdated -= OnUpdate;
            return final;
        }

        public async ValueTask DisposeAsync()
        {
            await Engine.DisposeAsync();
            Sandbox.Dispose();
        }

        private static Run Describe(string exe, IReadOnlyList<string> args) =>
            new(!args.Contains("--cookies"), Path.GetFileName(Path.GetDirectoryName(exe)!));
    }
}
