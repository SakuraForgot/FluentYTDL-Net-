using System.Globalization;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Core.Sabr;

namespace FluentYTDL.Core.Planning;

/// <summary>
/// Decides whether YouTube holds back a better picture than the one that can be downloaded. That needs proof:
/// a low quality alone may simply be all the uploader provided.
/// </summary>
public static class QualityRestriction
{
    /// <summary>An account or session limited to SABR streams keeps at most this. Above it the warning is about formats nobody misses.</summary>
    private const int SabrLimitedTier = 720;

    /// <returns>The restriction, when the task would download less than it asks for. Also adds the note for the user.</returns>
    public static QualityRestrictionKind? Check(
        CanonicalMedia media,
        VideoSelectionOverride wanted,
        RuntimeCapabilities env,
        YouTubeSabrPolicy? sabrPolicy,
        List<PlanDiagnostic> diagnostics)
    {
        int best = media.MaxNominalVideoTier;
        int? cap = wanted is VideoSelectionAuto auto ? auto.MaxNominalTier : null;
        if (best <= 0 || best >= cap)
        {
            return null;
        }

        QualityRestrictionKind? restriction = Find(media, sabrPolicy);
        if (restriction is null)
        {
            if (cap is int wantedTier)
            {
                diagnostics.Add(new PlanDiagnostic(
                    Code: "quality_best_obtainable",
                    Severity: PlanDiagnosticSeverity.Info,
                    Parameters: new Dictionary<string, string>
                    {
                        ["maxTier"] = best.ToString(CultureInfo.InvariantCulture),
                        ["wantedTier"] = wantedTier.ToString(CultureInfo.InvariantCulture),
                    }));
            }

            return null;
        }

        diagnostics.Add(new PlanDiagnostic(
            Code: "quality_restricted_hint",
            Severity: PlanDiagnosticSeverity.Restricted,
            Parameters: new Dictionary<string, string> { ["maxTier"] = best.ToString(CultureInfo.InvariantCulture) },
            SuggestedActionCode: SuggestAction(restriction.Value, env)));

        // Who picks a stream by hand has seen the list and gets exactly that stream.
        return wanted is VideoSelectionExplicit ? null : restriction;
    }

    private static QualityRestrictionKind? Find(CanonicalMedia media, YouTubeSabrPolicy? sabrPolicy)
    {
        if (media.Summary.Platform != PlatformKind.Youtube)
        {
            return null;
        }

        return media.MissingPotVideoTier > media.MaxNominalVideoTier
            ? QualityRestrictionKind.MissingPot
            : media.MaxNominalVideoTier <= SabrLimitedTier && YouTubeSabrModule.WasForcedToSabr(media, sabrPolicy)
                ? QualityRestrictionKind.SabrForced
                : null;
    }

    private static string? SuggestAction(QualityRestrictionKind restriction, RuntimeCapabilities env)
    {
        string? suggested = restriction == QualityRestrictionKind.MissingPot && !(env.PotEnabled && env.PotReady)
            ? "enable_pot"
            : !env.HasAccountCredential
                ? "login_youtube"
                : env.IsAnonymousMode ? "exit_guest_mode" : null;
        return suggested;
    }
}
