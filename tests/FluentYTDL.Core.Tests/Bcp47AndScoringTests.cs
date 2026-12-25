using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Core.Planning;

namespace FluentYTDL.Core.Tests;

public sealed class Bcp47AndScoringTests
{
    [Fact]
    public void SubtitleBcp47Matching_DistinguishesSimplifiedAndTraditionalChinese()
    {
        Assert.Null(Bcp47.MatchTier("zh-Hans", "zh-Hant", Bcp47.TierAlias));
        Assert.NotNull(Bcp47.MatchTier("zh-Hans", "zh-CN", Bcp47.TierAlias));
        Assert.NotNull(Bcp47.MatchTier("zh-Hans", "zh-Hans-en-GB", Bcp47.TierAlias));
        // Unidirectional: specific zh-Hans pref must not accept generic zh
        Assert.Null(Bcp47.MatchTier("en-GB", "en", Bcp47.TierAlias));
    }

    [Fact]
    public void SplitTranslatedKey_HandlesRegionVsTranslatedCompositeKeys()
    {
        Assert.Equal(("en-GB", null), Bcp47.SplitTranslatedKey("en-GB"));
        Assert.Equal(("en", "en-GB"), Bcp47.SplitTranslatedKey("en-en-GB"));
        Assert.Equal(("zh-Hans", "en-GB"), Bcp47.SplitTranslatedKey("zh-Hans-en-GB"));
        Assert.Equal(("es-419", null), Bcp47.SplitTranslatedKey("es-419"));
        Assert.Equal(("en-orig", null), Bcp47.SplitTranslatedKey("en-orig"));
    }

    [Fact]
    public void InjectAudioPreferencesIntoFormat_UsesNoneInclusiveSyntaxAndSkipsMultistreams()
    {
        string single = Bcp47.InjectAudioPreferencesIntoFormat(
            "bv*+ba/b",
            ["zh-Hans", "en"],
            AudioSelectionStrategy.OriginalFirst,
            multistreams: false);

        Assert.Contains("[language_preference>=?10]", single, StringComparison.Ordinal);
        Assert.DoesNotContain(">=10?", single, StringComparison.Ordinal);
        Assert.Contains("[language^=zh-Hans]", single, StringComparison.Ordinal);
        Assert.EndsWith("/bv*+ba/b", single, StringComparison.Ordinal);

        string multi = Bcp47.InjectAudioPreferencesIntoFormat(
            "137+140+251",
            ["zh-Hans"],
            AudioSelectionStrategy.LanguageFirst,
            multistreams: true);
        Assert.Equal("137+140+251", multi);
    }

    [Fact]
    public void AudioFormatScorer_RespectsStrategyAffinityAndDescriptiveFloor()
    {
        AudioStreamFact origOpus = new("251", "webm", AudioCodecFamily.Opus, "opus", "ja", "Japanese", AudioTrackRole.Original, 10, 155, 48000, 2, null, FileSizeKind.Unknown, null);
        AudioStreamFact origAac = new("140", "m4a", AudioCodecFamily.Aac, "mp4a.40.2", "ja", "Japanese", AudioTrackRole.Original, 10, 128, 44100, 2, null, FileSizeKind.Unknown, null);
        AudioStreamFact dubZh = new("251-zh", "webm", AudioCodecFamily.Opus, "opus", "zh-Hans", "Chinese", AudioTrackRole.Dub, -1, 160, 48000, 2, null, FileSizeKind.Unknown, null);
        AudioStreamFact descOnly = new("233", "m4a", AudioCodecFamily.Aac, "mp4a.40.2", "en-desc", "Descriptive", AudioTrackRole.Descriptive, -10, 128, 44100, 2, null, FileSizeKind.Unknown, null);

        // With mp4 container + original_first: origAac wins via +2000 affinity over origOpus
        AudioScoringContext mp4OrigCtx = new("mp4", ["zh-Hans"], AudioSelectionStrategy.OriginalFirst, AllowDescriptive: false);
        IReadOnlyList<RankedAudioStream> mp4Ranked = AudioFormatScorer.Rank([origOpus, origAac, dubZh, descOnly], mp4OrigCtx);
        Assert.Equal("140", mp4Ranked[0].Stream.FormatId);
        Assert.Equal("233", mp4Ranked[^1].Stream.FormatId);

        // With language_first + zh-Hans: dubZh wins over origAac
        AudioScoringContext langFirstCtx = new("mp4", ["zh-Hans"], AudioSelectionStrategy.LanguageFirst, AllowDescriptive: false);
        IReadOnlyList<RankedAudioStream> langRanked = AudioFormatScorer.Rank([origOpus, origAac, dubZh, descOnly], langFirstCtx);
        Assert.Equal("251-zh", langRanked[0].Stream.FormatId);

        // Only descriptive track exists -> still selectable as last resort rather than throwing/empty
        IReadOnlyList<RankedAudioStream> descOnlyRanked = AudioFormatScorer.Rank([descOnly], mp4OrigCtx);
        Assert.Single(descOnlyRanked);
        Assert.Equal("233", descOnlyRanked[0].Stream.FormatId);
    }
}
