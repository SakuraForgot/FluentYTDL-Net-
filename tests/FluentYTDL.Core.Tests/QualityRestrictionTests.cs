using System.Text.Json;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Serialization;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Auth;
using FluentYTDL.Core.Download;
using FluentYTDL.Core.Media;
using FluentYTDL.Core.Extraction;
using FluentYTDL.Core.Planning;
using FluentYTDL.Core.Routing;
using FluentYTDL.Core.Sabr;

namespace FluentYTDL.Core.Tests;

public sealed class QualityRestrictionTests
{
    private const string SabrWarning = "WARNING: [youtube] Some tv client https formats have been skipped as they are missing a URL. "
        + "YouTube may have enabled the SABR-only streaming experiment for your account.";

    private static readonly RuntimeCapabilities NoPot = new(
        PotEnabled: false, IsAnonymousMode: true, AccountSabrRestricted: false, HasAccountCredential: false, PotReady: false);

    private static readonly string[] Ids = ["WhWc3b3KhnY", "aqz-KE-bpKQ", "jNQXAC9IVRw", "dQw4w9WgXcQ", "9bZkp7q19f0"];

    private static ParsedUrlTarget Video(int index = 0) => UrlTargetParser.ParseSingle($"https://www.youtube.com/watch?v={Ids[index]}");

    /// <param name="hidden">A tier that is listed, but needs a token.</param>
    private static string Json(int tier, int? hidden = null)
    {
        string formats = Format("ok", tier, "https") + (hidden is { } h ? "," + Format("hidden", h, $"{h}p, MISSING POT") : "");
        return $$"""{"id":"WhWc3b3KhnY","title":"Video","formats":[{{formats}}]}""";

        static string Format(string id, int height, string note) =>
            $$"""{"format_id":"{{id}}","ext":"mp4","vcodec":"avc1","acodec":"mp4a.40.2","width":{{height * 16 / 9}},"height":{{height}},"protocol":"https","format_note":"{{note}}"}""";
    }

    private static CanonicalMedia Media(string json, bool sabr = false)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        return MissingPotStreams.SetAside(CanonicalMediaMapper.MapCanonicalMedia(
            doc.RootElement, "anon", DateTimeOffset.UtcNow, PlatformKind.Youtube, sabr, resolvedAsGuest: true))!;
    }

    private static ExecutionPlan Plan(CanonicalMedia media, int? cap)
    {
        EffectiveIntent intent = IntentCascade.Collapse(GlobalDefaultsConfig.CreateDefault("C:\\dl"));
        return PlanResolver.ResolvePlan(media, intent with { Video = new VideoSelectionAuto(cap, null, false) }, NoPot);
    }

    [Fact]
    public void FormatsWithoutToken_AreProof_ButNeverPicked()
    {
        CanonicalMedia media = Media(Json(1080, hidden: 2160));
        Assert.Equal(2160, media.MissingPotVideoTier);
        Assert.Equal(["ok"], media.VideoStreams.Select(v => v.FormatId));

        ExecutionPlan plan = Plan(media, cap: null);
        Assert.Equal(QualityRestrictionKind.MissingPot, plan.QualityCheck.Restriction);
        Assert.Equal("ok", plan.Video.SelectedFormatId);
        Assert.Contains(plan.Diagnostics, d => d.Code == "quality_restricted_hint" && d.Parameters["maxTier"] == "1080");

        // Nothing is missing for someone who wants 1080p.
        Assert.Null(Plan(media, cap: 1080).QualityCheck.Restriction);
        Assert.Null(Plan(Media(Json(1080, hidden: 1080)), cap: null).QualityCheck.Restriction);
        Assert.Null(MissingPotStreams.SetAside(CanonicalOnlyHidden()));

        static CanonicalMedia CanonicalOnlyHidden()
        {
            using JsonDocument doc = JsonDocument.Parse(Json(1080).Replace("\"https\"}", "\"1080p, MISSING POT\"}", StringComparison.Ordinal));
            return CanonicalMediaMapper.MapCanonicalMedia(doc.RootElement, "anon");
        }
    }

    [Fact]
    public void LowQualityWithoutProof_IsOnlyNoted()
    {
        ExecutionPlan plan = Plan(Media(Json(480)), cap: 2160);
        Assert.Null(plan.QualityCheck.Restriction);
        Assert.True(plan.IsExecutable);
        PlanDiagnostic note = Assert.Single(plan.Diagnostics, d => d.Code == "quality_best_obtainable");
        Assert.Equal(PlanDiagnosticSeverity.Info, note.Severity);
        Assert.Equal(("480", "2160"), (note.Parameters["maxTier"], note.Parameters["wantedTier"]));

        Assert.DoesNotContain(Plan(Media(Json(480)), cap: null).Diagnostics, d => d.Code == "quality_best_obtainable");
    }

    [Fact]
    public void SabrWarning_CountsOnlyForALowPicture()
    {
        Assert.True(YouTubeSabrModule.DetectSabrForceWarning(SabrWarning));
        Assert.Equal(QualityRestrictionKind.SabrForced, Plan(Media(Json(360), sabr: true), cap: null).QualityCheck.Restriction);
        Assert.Null(Plan(Media(Json(2160), sabr: true), cap: null).QualityCheck.Restriction);
    }

    [Fact]
    public async Task Restricted_TriesTheOtherIdentity_AndTakesTheBetterPicture()
    {
        await using RouteRig rig = await RouteRig.CreateAsync();
        rig.Reply = r => r.Guest ? Json(720, hidden: 2160) : Json(2160);

        TaskRecord task = await rig.DownloadAsync(Video());

        Assert.Equal(["guest:stable", "account:stable", "load account:stable"], rig.Runs);
        Assert.NotEqual(ContractCodeCatalog.QualityRestricted, task.StatusDetailCode);
        ExecutionPlan plan = JsonSerializer.Deserialize(task.ExecutionPlanJson!, AppJsonContext.Default.ExecutionPlan)!;
        Assert.Equal(2160, plan.QualityCheck.MaxAvailableNominalTier);
        Assert.False(JsonSerializer.Deserialize(task.EffectiveIntentJson, AppJsonContext.Default.EffectiveIntent)!.ForceGuestMode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NoRouteDoesBetter_DownloadsWithTheFirstOne_WhenSetSo(bool accountFails)
    {
        await using RouteRig rig = await RouteRig.CreateAsync();
        rig.Settings.Update(s => s with { RestrictedQuality = RestrictedQualityAction.Download });
        rig.Reply = r => r.Guest ? Json(1080, hidden: 2160) : Json(720);
        rig.Read = r => accountFails && !r.Guest ? "ERROR: [youtube] x: Join this channel to get access to members-only content" : null;

        TaskRecord task = await rig.DownloadAsync(Video());

        Assert.Equal(["guest:stable", "account:stable", "load guest:stable"], rig.Runs);
        ExecutionPlan plan = JsonSerializer.Deserialize(task.ExecutionPlanJson!, AppJsonContext.Default.ExecutionPlan)!;
        Assert.Equal(QualityRestrictionKind.MissingPot, plan.QualityCheck.Restriction);
        Assert.Equal(1080, plan.Video.SelectedNominalTier);
    }

    [Fact]
    public async Task SabrWarning_IsDroppedWhenTheOtherIdentityFindsNothingMore()
    {
        await using RouteRig rig = await RouteRig.CreateAsync();
        rig.Reply = r => r.Guest ? SabrWarning + "\n" + Json(720) : Json(720);

        await rig.DownloadAsync(Video());

        Assert.Contains("load account:stable", rig.Runs);
    }

    [Fact]
    public async Task Shelved_ByDefault_WithOneSummary_ThenDownloadedAnywayOnRequest()
    {
        await using RouteRig rig = await RouteRig.CreateAsync();
        List<int> summaries = [];
        rig.Engine.TasksShelved += summaries.Add;
        rig.Reply = _ => Json(1080, hidden: 2160);

        TaskRecord task = await rig.DownloadAsync(Video());
        await WaitAsync(() => summaries.Count > 0);

        Assert.Equal((TaskStatusKind.AttentionNeeded, ContractCodeCatalog.QualityRestricted), (task.Status, task.StatusDetailCode));
        Assert.DoesNotContain(rig.Runs, r => r.StartsWith("load", StringComparison.Ordinal));
        Assert.Equal([1], summaries);

        await rig.Engine.RetryTaskAsync(task.Id, acceptRestrictedQuality: true);
        await WaitAsync(() => rig.Runs.Contains("load guest:stable"));
    }

    [Fact]
    public async Task SeveralInARow_PauseTheQueue_AndSigningInTriesThemAllAgain()
    {
        await using RouteRig rig = await RouteRig.CreateAsync();
        rig.Settings.Update(s => s with { SwitchRouteOnFailure = false });
        rig.Engine.SetMaxConcurrency(1);
        rig.Reply = _ => Json(1080, hidden: 2160);
        List<int> summaries = [];
        rig.Engine.TasksShelved += summaries.Add;

        // Hold the queue until everything is in it.
        rig.Gate.TripRateLimitPause();
        List<string> ids = [];
        for (int i = 0; i < Ids.Length; i++)
        {
            ids.Add((await rig.Engine.EnqueueAsync(Video(i), rig.Intent, null, null)).Id);
        }

        rig.Gate.Resume();
        await WaitAsync(() => rig.Gate.PausedByQuality);
        Assert.Empty(summaries);

        // The next one was already waiting for its turn when the pause began. It must not start either.
        await Task.Delay(300);
        Assert.Equal(QualityShelf.PauseAfter, rig.Snapshot().Count);

        // Reading a video still works while downloads are held back.
        await rig.ExtractAsync(Video());

        rig.Reply = _ => Json(2160);
        rig.Runs.Clear();
        long future = DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds();
        CookieEntryData[] cookies = [.. new[] { "LOGIN_INFO", "SAPISID", "SID" }.Select(n => new CookieEntryData(".youtube.com", true, "/", true, future, n, "v2"))];
        await rig.Auth.ImportCookieTextAsync(AccountPlatformKind.YouTube, "Me", AuthService.FormatNetscapeCookies(cookies), rig.AccountId);

        await WaitAsync(() => rig.Snapshot().Count(r => r.StartsWith("load", StringComparison.Ordinal)) == Ids.Length);
        Assert.False(rig.Gate.CurrentStatus.PausedByRateLimit);
        foreach (string id in ids)
        {
            Assert.NotEqual(ContractCodeCatalog.QualityRestricted, (await rig.Db.GetTaskAsync(id))!.StatusDetailCode);
        }
    }

    [Fact]
    public async Task ReadingAVideo_AsksForFormatsWithoutToken_InOneArgument()
    {
        await using RouteRig rig = await RouteRig.CreateAsync();
        await rig.ExtractAsync(Video());
        string youtube = Assert.Single(rig.LastArgs, a => a.StartsWith("youtube:", StringComparison.Ordinal));
        Assert.Equal("youtube:fetch_pot=never;formats=missing_pot", youtube);
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (int i = 0; i < 400 && !condition(); i++)
        {
            await Task.Delay(25);
        }

        Assert.True(condition());
    }
}
