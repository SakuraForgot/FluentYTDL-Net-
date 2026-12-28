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

internal sealed record RouteRun(bool Guest, string Core);

/// <summary>The download engine with one imported account and a fake yt-dlp. Records which identity and core each run used.</summary>
internal sealed class RouteRig : IAsyncDisposable
{
    public required TestSandbox Sandbox { get; init; }
    public required SettingsService Settings { get; init; }
    public required AuthService Auth { get; init; }
    public ExtractionCoordinator Extractor { get; private set; } = null!;
    public DownloadEngine Engine { get; private set; } = null!;
    public required NetworkGatekeeper Gate { get; init; }
    public required SqliteDatabase Db { get; init; }
    public string AccountId { get; private set; } = "";
    public List<string> Runs { get; } = [];
    public List<TaskRecord> Seen { get; } = [];
    public Func<RouteRun, string?> Read { get; set; } = _ => null;
    public Func<RouteRun, string> Load { get; set; } = _ => "ERROR: [youtube] x: This video has been removed";
    public Func<RouteRun, string>? Reply { get; set; }
    public IReadOnlyList<string> LastArgs { get; private set; } = [];
    public IReadOnlyList<string> LoadArgs { get; private set; } = [];
    public string Json { get; set; } = """
        {"id":"WhWc3b3KhnY","title":"Video","formats":[{"format_id":"18","ext":"mp4","vcodec":"avc1","acodec":"mp4a.40.2","width":1920,"height":1080,"protocol":"https"}]}
        """;

    public EffectiveIntent Intent => IntentCascade.Collapse(GlobalDefaultsConfig.CreateDefault(Path.Combine(Sandbox.RootDir, "dl")));

    public static async Task<RouteRig> CreateAsync()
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
        var rig = new RouteRig { Sandbox = sb, Settings = settings, Auth = auth, Gate = gate, Db = db };
        rig.Extractor = new ExtractionCoordinator(sb.Paths, settings, auth, toolchain, pot, diagnostics, obs, gate)
        {
            ProcessRunnerOverride = (exe, args, _, _, onLine, _) =>
            {
                RouteRun run = Describe(exe, args);
                rig.Note($"{(run.Guest ? "guest" : "account")}:{run.Core}");
                rig.LastArgs = args;
                string? error = rig.Read(run);
                string line = error ?? rig.Reply?.Invoke(run) ?? rig.Json;
                onLine?.Invoke(line);
                return Task.FromResult(new ProcessRunResult(error is null ? 0 : 1, false, line.Split('\n')));
            },
        };
        rig.Engine = new DownloadEngine(
            sb.Paths, settings, db, auth, toolchain, pot, rig.Extractor, new PostProcessor(sb.Paths, toolchain, new MediaInspector(sb.Paths, toolchain)), diagnostics, obs, gate)
        {
            Retry = { Delay = (_, _) => Task.CompletedTask },
            DownloadRunnerOverride = (exe, args, _, _, _, _) =>
            {
                RouteRun run = Describe(exe, args);
                rig.LoadArgs = args;
                rig.Note($"load {(run.Guest ? "guest" : "account")}:{run.Core}");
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

    public List<string> Snapshot()
    {
        lock (Runs)
        {
            return [.. Runs];
        }
    }

    private void Note(string run)
    {
        lock (Runs)
        {
            Runs.Add(run);
        }
    }

    private static RouteRun Describe(string exe, IReadOnlyList<string> args) =>
        new(!args.Contains("--cookies"), Path.GetFileName(Path.GetDirectoryName(exe)!));
}
