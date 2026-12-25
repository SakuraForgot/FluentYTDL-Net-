using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;

namespace FluentYTDL.Core.Planning;

public sealed record AudioScoringContext(
    string? PreferredContainerExt,
    IReadOnlyList<string> PreferredLangs,
    AudioSelectionStrategy Strategy,
    bool AllowDescriptive);

public sealed record RankedAudioStream(
    AudioStreamFact Stream,
    long Score);

public static class AudioFormatScorer
{
    private const long PrimaryUnit = 100_000_000L;
    private const long SecondaryUnit = 1_000_000L;
    private const long OriginalOnlyWinBonus = 1_000_000_000_000L;
    private const long DescriptiveFloor = -1_000_000_000_000L;
    private const long MaybeDrmPenalty = -50_000_000_000L;
    private const long MissingPotPenalty = -5_000_000_000_000L;
    private const long DamagedOrBrokenPenalty = -10_000_000_000_000L;
    private const int LangScriptSpan = 2;

    public static long ScoreAudioFormat(AudioStreamFact audio, AudioScoringContext ctx)
    {
        long abr = (long)Math.Round(audio.AudioBitrateKbps ?? 0);
        long streamPenalty = 0;
        if (audio.IsDamagedOrBroken)
        {
            streamPenalty += DamagedOrBrokenPenalty;
        }
        else if (audio.IsMissingPot)
        {
            streamPenalty += MissingPotPenalty;
        }

        if (audio.HasMaybeDrm)
        {
            streamPenalty += MaybeDrmPenalty;
        }

        long affinityBonus = 0;
        if (string.Equals(ctx.PreferredContainerExt, "mp4", StringComparison.OrdinalIgnoreCase))
        {
            if (audio.CodecFamily == AudioCodecFamily.Aac || audio.Ext is "m4a" or "aac")
            {
                affinityBonus = 2000L;
            }
        }

        if (audio.Role == AudioTrackRole.Descriptive && !ctx.AllowDescriptive)
        {
            return DescriptiveFloor + streamPenalty + abr;
        }

        int roleTier = audio.Role switch
        {
            AudioTrackRole.Original => 3,
            AudioTrackRole.Default => 2,
            AudioTrackRole.Dub => 1,
            AudioTrackRole.Unknown => 1,
            _ => 0,
        };

        int langRank = ComputeLanguagePreferenceRank(audio.LanguageCode, audio.Role, ctx.PreferredLangs);

        long primary;
        long secondary;
        if (ctx.Strategy == AudioSelectionStrategy.OriginalFirst)
        {
            primary = roleTier;
            secondary = langRank;
        }
        else
        {
            primary = langRank;
            secondary = roleTier;
        }

        long score = (primary * PrimaryUnit) + (secondary * SecondaryUnit) + streamPenalty + affinityBonus + abr;
        if (ctx.Strategy == AudioSelectionStrategy.OriginalOnly && audio.Role == AudioTrackRole.Original)
        {
            score += OriginalOnlyWinBonus;
        }

        return score;
    }

    public static IReadOnlyList<RankedAudioStream> Rank(
        IReadOnlyList<AudioStreamFact> streams,
        AudioScoringContext ctx) =>
        streams
            .Select(s => new RankedAudioStream(s, ScoreAudioFormat(s, ctx)))
            .OrderByDescending(pair => pair.Score)
            .ToList();

    private static int ComputeLanguagePreferenceRank(
        string? langCode,
        AudioTrackRole role,
        IReadOnlyList<string> prefs)
    {
        for (int i = 0; i < prefs.Count; i++)
        {
            string p = Bcp47.Normalize(prefs[i]);
            if (p is "orig" or "original")
            {
                if (role == AudioTrackRole.Original)
                {
                    return (prefs.Count - i) * LangScriptSpan;
                }

                continue;
            }

            int? tier = Bcp47.MatchTier(p, langCode, maxTier: Bcp47.TierMacro);
            if (tier is not null)
            {
                int macroPenalty = tier.Value == Bcp47.TierMacro ? 1 : 0;
                return ((prefs.Count - i) * LangScriptSpan) - macroPenalty;
            }
        }

        return 0;
    }
}
