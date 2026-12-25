using System.Text.Json;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Serialization;
using FluentYTDL.Core.Media;
using FluentYTDL.Core.Planning;

namespace FluentYTDL.Core.Tests;

public sealed class AudioQualityPreferenceTests
{
    private static readonly RuntimeCapabilities Env = new(PotEnabled: true, IsAnonymousMode: false, AccountSabrRestricted: false, HasAccountCredential: true);

    private static CanonicalMedia LoadMedia(string fixtureName)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", fixtureName);
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        return CanonicalMediaMapper.MapCanonicalMedia(doc.RootElement, "yt:test", sabrDetectedInStderr: false);
    }

    private static EffectiveIntent AudioOnlyIntent(
        AudioQualityPreference quality,
        AudioSelectionStrategy strategy = AudioSelectionStrategy.OriginalFirst,
        IReadOnlyList<string>? langs = null,
        DeliveryMode mode = DeliveryMode.AudioOnly)
    {
        GlobalDefaultsConfig global = GlobalDefaultsConfig.CreateDefault(@"C:\Downloads\FluentYTDL");
        return IntentCascade.Collapse(
            global,
            item: IntentLayer.Empty with
            {
                DeliveryMode = new DeliveryModeExplicit(mode),
                AudioExtract = new AudioExtractExplicit(AudioExtractPreset.BestOriginal),
                Audio = new AudioSelectionAuto(strategy, langs ?? ["zh-Hans", "en"], Quality: quality),
            });
    }

    [Theory]
    [InlineData(AudioQualityPreference.Best, "251-orig-ja")]
    [InlineData(AudioQualityPreference.Standard, "140-orig-ja")]
    [InlineData(AudioQualityPreference.Compact, "249-orig-ja")]
    public void CanonicalPlan_PicksBitrateByPreference_WithinOriginalLanguagePool(AudioQualityPreference quality, string expectedFormatId)
    {
        CanonicalMedia media = LoadMedia("yt_audio_bitrate_ladder.json");

        ExecutionPlan plan = PlanResolver.ResolvePlan(media, AudioOnlyIntent(quality), Env);

        Assert.True(plan.IsExecutable);
        Assert.Equal([expectedFormatId], plan.Audio.SelectedFormatIds);
        Assert.Equal(expectedFormatId, plan.CliSpec.FormatExpression);
    }

    [Fact]
    public void CanonicalPlan_Standard_FallsBackToLowestWhenNothingIsAtOrBelow128()
    {
        CanonicalMedia media = LoadMedia("yt_audio_bitrate_ladder.json");

        ExecutionPlan plan = PlanResolver.ResolvePlan(
            media,
            AudioOnlyIntent(AudioQualityPreference.Standard, AudioSelectionStrategy.LanguageFirst, ["ko"]),
            Env);

        // Korean dub only has 160/192 kbps: Standard must stay in the ko pool and take the lowest.
        Assert.Equal(["251-dub-ko"], plan.Audio.SelectedFormatIds);
    }

    [Fact]
    public void CanonicalPlan_MultistreamAppliesPreferencePerLanguage()
    {
        CanonicalMedia media = LoadMedia("yt_audio_bitrate_ladder.json");
        GlobalDefaultsConfig global = GlobalDefaultsConfig.CreateDefault(@"C:\Downloads\FluentYTDL");
        EffectiveIntent intent = IntentCascade.Collapse(
            global,
            item: IntentLayer.Empty with
            {
                Audio = new AudioSelectionAuto(AudioSelectionStrategy.OriginalFirst, ["ja", "en"], EnableMultistreams: true, Quality: AudioQualityPreference.Compact),
            });

        ExecutionPlan plan = PlanResolver.ResolvePlan(media, intent, Env);

        Assert.Equal(["249-orig-ja", "249-dub-en"], plan.Audio.SelectedFormatIds);
    }

    [Fact]
    public void BlindPlan_TranslatesPreferenceIntoAudioSelectors_WithoutAbrSortKeys()
    {
        ExecutionPlan best = PlanResolver.ResolvePlan(null, AudioOnlyIntent(AudioQualityPreference.Best, langs: ["en"], mode: DeliveryMode.VideoWithAudio), Env);
        ExecutionPlan standard = PlanResolver.ResolvePlan(null, AudioOnlyIntent(AudioQualityPreference.Standard, langs: ["en"], mode: DeliveryMode.VideoWithAudio), Env);
        ExecutionPlan compact = PlanResolver.ResolvePlan(null, AudioOnlyIntent(AudioQualityPreference.Compact, langs: ["en"], mode: DeliveryMode.VideoWithAudio), Env);
        ExecutionPlan compactAudioOnly = PlanResolver.ResolvePlan(null, AudioOnlyIntent(AudioQualityPreference.Compact, langs: ["en"]), Env);

        Assert.Equal(PlanFactsState.DeferredBlindPreset, standard.FactsState);

        // Best keeps yt-dlp's "best audio" selectors untouched.
        Assert.DoesNotContain("wa", best.CliSpec.FormatExpression);
        Assert.DoesNotContain("abr", best.CliSpec.FormatExpression);
        Assert.EndsWith("/bv*+ba/b", best.CliSpec.FormatExpression);

        // Standard: each language alternative first tries <=~128 kbps, then the lowest bitrate of that language.
        string std = standard.CliSpec.FormatExpression!;
        Assert.StartsWith("bv*+ba[language_preference>=?10][abr<=132]/bv*+wa[language_preference>=?10]/b[language_preference>=?10]/", std);
        Assert.Contains("bv*+ba[abr<=132]/bv*+wa/b", std);

        // Compact: worst audio everywhere, muxed "b" fallback untouched.
        Assert.DoesNotContain("+ba", compact.CliSpec.FormatExpression);
        Assert.EndsWith("/bv*+wa/b", compact.CliSpec.FormatExpression);
        Assert.StartsWith("wa", compactAudioOnly.CliSpec.FormatExpression);
        Assert.EndsWith("/wa/b", compactAudioOnly.CliSpec.FormatExpression);

        // No abr sort keys: they would outrank resolution for bv* (see PlanResolver.ApplyAudioQualityToFormat).
        foreach (ExecutionPlan p in (ExecutionPlan[])[best, standard, compact, compactAudioOnly])
        {
            Assert.DoesNotContain(p.CliSpec.FormatSortArgs, a => a.Contains("abr", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void AudioSelectionAuto_WithoutQualityField_DeserializesAsBest()
    {
        const string json = """{"state":"auto","strategy":"original_first","preferredLangs":["en"],"allowDescriptive":false,"enableMultistreams":false}""";

        AudioSelectionOverride? parsed = JsonSerializer.Deserialize(json, AppJsonContext.Default.AudioSelectionOverride);

        AudioSelectionAuto auto = Assert.IsType<AudioSelectionAuto>(parsed);
        Assert.Equal(AudioQualityPreference.Best, auto.Quality);
        string roundtrip = JsonSerializer.Serialize<AudioSelectionOverride>(auto with { Quality = AudioQualityPreference.Compact }, AppJsonContext.Default.AudioSelectionOverride);
        Assert.Contains("\"quality\":\"compact\"", roundtrip);
    }
}
