using System.Text.RegularExpressions;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Core.Diagnostics;

namespace FluentYTDL.Core.Sabr;

/// <summary>
/// Configuration switchboard for all experimental YouTube SABR workaround mechanisms.
/// Upstream yt-dlp SABR support is still under review; centralizing these flags lets us
/// disable or remove temporary fork/client/heuristic workarounds cleanly without affecting
/// permanent guest mode, PO Token checks, or core extraction/download pipelines.
/// </summary>
public sealed record YouTubeSabrPolicy(
    bool Enabled = true,
    bool UseForkRepositoryForSabrChannel = true,
    bool StripPrefixedOutputLines = true,
    bool EnableWebSafariClientFallback = true,
    bool EnableAutoHealRetry = true,
    bool PreferNonSabrProtocolOnClips = true,
    bool PromoteSabrDiagnosticSymptom = true,
    string ForkOwner = "SakuraForgot",
    string ForkRepository = "yt-dlp-sabr-fix",
    string SabrFallbackClients = "default,web_safari",
    string SabrWarningNeedle = "forcing SABR streaming",
    string SabrProtocolName = "sabr")
{
    public static YouTubeSabrPolicy ExperimentalDefault { get; } = new();

    public static YouTubeSabrPolicy Disabled { get; } = new(
        Enabled: false,
        UseForkRepositoryForSabrChannel: false,
        StripPrefixedOutputLines: false,
        EnableWebSafariClientFallback: false,
        EnableAutoHealRetry: false,
        PreferNonSabrProtocolOnClips: false,
        PromoteSabrDiagnosticSymptom: false);
}

/// <summary>
/// Pure helper operations encapsulating all temporary YouTube SABR behaviors.
/// </summary>
public static partial class YouTubeSabrModule
{
    private static readonly string[] SabrSymptomCodes = ["format_unavailable", "no_formats_found"];

    /// <summary>
    /// Resolves the GitHub repository for the selected yt-dlp channel, redirecting
    /// <see cref="YtDlpChannelKind.Sabr"/> to official stable when the experimental fork
    /// workaround is disabled.
    /// </summary>
    public static (string Owner, string Repo) ResolveYtDlpRepository(
        YtDlpChannelKind channel,
        YouTubeSabrPolicy? policy = null)
    {
        YouTubeSabrPolicy effective = policy ?? YouTubeSabrPolicy.ExperimentalDefault;
        bool useFork = effective.Enabled && effective.UseForkRepositoryForSabrChannel;

        return channel switch
        {
            YtDlpChannelKind.Sabr => useFork ? (effective.ForkOwner, effective.ForkRepository) : ("yt-dlp", "yt-dlp"),
            YtDlpChannelKind.Stable => ("yt-dlp", "yt-dlp"),
            YtDlpChannelKind.Nightly => ("yt-dlp", "yt-dlp-nightly-builds"),
            YtDlpChannelKind.Master => ("yt-dlp", "yt-dlp-master-builds"),
            _ => useFork ? (effective.ForkOwner, effective.ForkRepository) : ("yt-dlp", "yt-dlp"),
        };
    }

    /// <summary>
    /// Removes the <c>"1: "</c> / <c>"2: "</c> multi-stream prefix emitted by the experimental
    /// SABR yt-dlp fork from stdout lines when enabled.
    /// </summary>
    public static string StripOutputLinePrefix(string line, YouTubeSabrPolicy? policy = null)
    {
        YouTubeSabrPolicy effective = policy ?? YouTubeSabrPolicy.ExperimentalDefault;
        if (!effective.Enabled || !effective.StripPrefixedOutputLines || string.IsNullOrEmpty(line))
        {
            return line;
        }

        return SabrLinePrefixRegex().Replace(line, string.Empty);
    }

    /// <summary>
    /// Appends the temporary <c>youtube:player_client=default,web_safari</c> fallback argument
    /// when the execution identity is flagged for SABR client fallback and the policy allows it.
    /// </summary>
    public static void ApplyClientFallbackArgs(
        ICollection<string> args,
        bool accountSabrOnly,
        YouTubeSabrPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        YouTubeSabrPolicy effective = policy ?? YouTubeSabrPolicy.ExperimentalDefault;
        if (!accountSabrOnly || !effective.Enabled || !effective.EnableWebSafariClientFallback)
        {
            return;
        }

        args.Add("--extractor-args");
        args.Add($"youtube:player_client={effective.SabrFallbackClients}");
    }

    /// <summary>
    /// Detects whether yt-dlp stderr/stdout contained the SABR forced streaming warning.
    /// </summary>
    public static bool DetectSabrForceWarning(string combinedOutput, YouTubeSabrPolicy? policy = null)
    {
        YouTubeSabrPolicy effective = policy ?? YouTubeSabrPolicy.ExperimentalDefault;
        return effective.Enabled
            && !string.IsNullOrEmpty(combinedOutput)
            && combinedOutput.Contains(effective.SabrWarningNeedle, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Returns whether a media stream protocol matches the temporary SABR protocol identifier.
    /// </summary>
    public static bool IsSabrProtocol(string? protocol, YouTubeSabrPolicy? policy = null)
    {
        YouTubeSabrPolicy effective = policy ?? YouTubeSabrPolicy.ExperimentalDefault;
        return effective.Enabled
            && !string.IsNullOrWhiteSpace(protocol)
            && string.Equals(protocol, effective.SabrProtocolName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Determines whether extraction should retry once using <c>web_safari</c> client fallback
    /// after encountering a SABR warning with missing or <=360p non-SABR streams.
    /// </summary>
    public static bool ShouldAttemptFallbackRetry(
        PlatformKind platform,
        bool sabrWarningSeen,
        bool alreadyUsingSabrFallback,
        CanonicalMedia? initialMedia,
        YouTubeSabrPolicy? policy = null)
    {
        YouTubeSabrPolicy effective = policy ?? YouTubeSabrPolicy.ExperimentalDefault;
        if (!effective.Enabled
            || !effective.EnableAutoHealRetry
            || !effective.EnableWebSafariClientFallback)
        {
            return false;
        }

        return platform == PlatformKind.Youtube
            && sabrWarningSeen
            && !alreadyUsingSabrFallback
            && (initialMedia is null
                || (initialMedia.MaxNominalVideoTier <= 360
                    && !initialMedia.VideoStreams.Any(v => IsSabrProtocol(v.Protocol, effective))));
    }

    /// <summary>
    /// Verifies that the SABR fallback retry produced either newly usable streams or a strictly
    /// higher maximum nominal video tier before persisting the SABR flag.
    /// </summary>
    public static bool DidRetryImproveQuality(CanonicalMedia? initialMedia, CanonicalMedia? retriedMedia)
    {
        if (retriedMedia is null)
        {
            return false;
        }

        if (initialMedia is null)
        {
            return retriedMedia.VideoStreams.Count > 0 || retriedMedia.AudioStreams.Count > 0;
        }

        return retriedMedia.MaxNominalVideoTier > initialMedia.MaxNominalVideoTier;
    }

    /// <summary>
    /// Tie-breaker score preferring non-<c>sabr</c> streams during seekable clip downloads when
    /// the experimental SABR workaround is active.
    /// </summary>
    public static int GetClipProtocolSortBonus(
        bool preferSeekableProtocol,
        string? protocol,
        YouTubeSabrPolicy? policy = null)
    {
        YouTubeSabrPolicy effective = policy ?? YouTubeSabrPolicy.ExperimentalDefault;
        if (!effective.Enabled || !effective.PreferNonSabrProtocolOnClips || !preferSeekableProtocol)
        {
            return 0;
        }

        return !IsSabrProtocol(protocol, effective) ? 1 : 0;
    }

    /// <summary>
    /// Returns whether active experimental SABR signals (<=360p SABR suspicion or account SABR flag)
    /// contribute to the quality-restriction warning.
    /// </summary>
    public static bool HasSabrRestrictionSignal(
        CanonicalMedia media,
        RuntimeCapabilities env,
        YouTubeSabrPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(env);

        YouTubeSabrPolicy effective = policy ?? YouTubeSabrPolicy.ExperimentalDefault;
        return effective.Enabled && (media.SabrRestrictedSuspected || env.AccountSabrRestricted);
    }

    /// <summary>
    /// Returns whether the primary quality-restriction cause should be attributed to missing
    /// account credentials interacting with SABR suspicion rather than an unready PO Token provider.
    /// </summary>
    public static bool IsPrimaryRestrictionFromAccountlessSabr(
        CanonicalMedia media,
        YouTubeSabrPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(media);

        YouTubeSabrPolicy effective = policy ?? YouTubeSabrPolicy.ExperimentalDefault;
        return effective.Enabled && media.SabrRestrictedSuspected;
    }

    /// <summary>
    /// Promotes secondary <c>format_unavailable</c> / <c>no_formats_found</c> / fallback errors
    /// to <c>sabr_formats_skipped</c> when companion events indicate SABR skipped all formats.
    /// </summary>
    public static bool TryPromoteSabrSymptom(
        IReadOnlyList<DiagnosticEventRecord> events,
        ErrorRuleSet ruleSet,
        ref string code,
        ref string category,
        ref DiagnosticSeverityKind severity,
        ref string? fixAction,
        ref RetryPolicyInfo retry,
        ref string? overrideTitle,
        ref string? overrideMessage,
        YouTubeSabrPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(ruleSet);

        YouTubeSabrPolicy effective = policy ?? YouTubeSabrPolicy.ExperimentalDefault;
        if (!effective.Enabled || !effective.PromoteSabrDiagnosticSymptom)
        {
            return false;
        }

        if (!events.Any(e => e.Code == "sabr_formats_skipped"))
        {
            return false;
        }

        bool isPromotableSymptom = SabrSymptomCodes.Contains(code, StringComparer.OrdinalIgnoreCase)
            || (string.Equals(code, ruleSet.FallbackCode, StringComparison.OrdinalIgnoreCase)
                && string.IsNullOrEmpty(overrideTitle)
                && events.Any(e => e.Level == DiagnosticLevelKind.Error));
        if (!isPromotableSymptom)
        {
            return false;
        }

        LoadedRule? sabrRule = ruleSet.ByCode("sabr_formats_skipped");
        code = "sabr_formats_skipped";
        category = sabrRule?.Category ?? "toolchain";
        severity = DiagnosticSeverityKind.Recoverable;
        fixAction = sabrRule?.FixAction ?? "enable_pot_provider";
        if (sabrRule is not null)
        {
            retry = sabrRule.Retry;
        }

        overrideTitle = null;
        overrideMessage = null;
        return true;
    }

    [GeneratedRegex(@"^[1-9][0-9]*:\s")]
    private static partial Regex SabrLinePrefixRegex();
}
