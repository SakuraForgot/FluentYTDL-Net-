using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Sabr;

namespace FluentYTDL.Core.Diagnostics;

public sealed record DiagnosticRuntimeContext(
    bool IsEffectiveGuest = false,
    bool IsTemporaryGuestMode = false,
    bool HasSavedAccount = false,
    bool HasEffectiveProxy = false);

/// <summary>
/// 3-level diagnostic arbiter (<c>error > warning -> priority DESC -> later line DESC</c>)
/// ported directly from FluentYTDL's <c>diagnostics/engine.py</c>, including <c>demoteToWarning</c>,
/// <c>bareLine</c>, <c>youtubetab:skip=authcheck</c> hidden network-cause promotion, SABR override,
/// and companion signal notes (<c>js_runtime_missing</c> prioritized before <c>stale_toolchain</c>).
/// </summary>
public sealed partial class DiagnosticsEngine
{
    private static readonly string[] StaleToolchainCodes = ["nsig_extraction_failed", "signature_extraction_failed", "ytdlp_outdated"];

    private readonly ErrorRuleSet _ruleSet;
    private readonly YouTubeSabrPolicy _sabrPolicy;

    public DiagnosticsEngine(ErrorRuleSet ruleSet, YouTubeSabrPolicy? sabrPolicy = null)
    {
        _ruleSet = ruleSet;
        _sabrPolicy = sabrPolicy ?? YouTubeSabrPolicy.ExperimentalDefault;
    }

    public static string StripAnsi(string? text) =>
        string.IsNullOrEmpty(text) ? string.Empty : AnsiEscapeRegex().Replace(text, string.Empty);

    public IReadOnlyList<DiagnosticEventRecord> ParseEvents(string stderr)
    {
        List<DiagnosticEventRecord> events = [];
        string cleaned = StripAnsi(stderr);
        string[] lines = cleaned.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);

        for (int idx = 0; idx < lines.Length; idx++)
        {
            string line = lines[idx].TrimEnd();
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            (DiagnosticLevelKind? level, string body) = ParseLevel(line);
            if (!level.HasValue)
            {
                LoadedRule? bareRule = MatchBareLine(line) ?? MatchSkipLine(line);
                if (bareRule is not null)
                {
                    events.Add(new DiagnosticEventRecord(
                        bareRule.Code,
                        DiagnosticLevelKind.Warning,
                        "download",
                        line,
                        idx,
                        bareRule.Priority));
                }

                continue;
            }

            (string component, string rest) = SplitComponent(body);
            (_, string message) = SplitVideoId(rest);
            string targetText = string.IsNullOrEmpty(message) ? rest : message;

            LoadedRule? rule = MatchRule(level.Value, component, targetText);
            DiagnosticLevelKind finalLevel = level.Value;
            if (rule is not null && rule.DemoteToWarning && finalLevel == DiagnosticLevelKind.Error)
            {
                finalLevel = DiagnosticLevelKind.Warning;
            }

            events.Add(new DiagnosticEventRecord(
                rule?.Code ?? _ruleSet.FallbackCode,
                finalLevel,
                component,
                line,
                idx,
                rule?.Priority ?? -1));
        }

        return events;
    }

    /// <summary>
    /// yt-dlp only warns that the account session is dead, then fails with "sign in to confirm you're not a bot".
    /// Names the real cause; failures that a dead session does not explain stay as they are.
    /// </summary>
    public DiagnosisResult DiagnoseDeadSession(DiagnosisResult original, DiagnosticRuntimeContext? runtimeContext = null) =>
        original.Code is "bot_check_sign_in" or "login_required"
            ? Diagnose(original.ExitCode, "ERROR: account cookies are no longer valid", phase: original.Phase, runtimeContext: runtimeContext)
                with { RawTail = original.RawTail }
            : original;

    public DiagnosisResult Diagnose(
        int exitCode,
        string? rawOutput,
        JsonElement? parsedJson = null,
        string phase = "",
        DiagnosticRuntimeContext? runtimeContext = null)
    {
        string rawTail = string.IsNullOrWhiteSpace(rawOutput) ? "Unknown error (no output)" : rawOutput;
        string cleanMsg = StripAnsi(rawTail);
        string redactedTail = SensitiveDataRedactor.Redact(TruncateTail(cleanMsg, 8192));

        // 1. Structured yt-dlp JSON error object (e.g., premium_only).
        if (parsedJson is { ValueKind: JsonValueKind.Object } root &&
            root.TryGetProperty("error", out JsonElement errObj) &&
            errObj.ValueKind == JsonValueKind.Object &&
            errObj.TryGetProperty("_type", out JsonElement errTypeEl) &&
            string.Equals(errTypeEl.GetString(), "premium_only", StringComparison.OrdinalIgnoreCase))
        {
            LoadedRule? membersRule = _ruleSet.ByCode("members_only");
            DiagnosticSeverityKind mSeverity = DiagnosticSeverityKind.Fatal;
            string? mFixAction = membersRule?.FixAction ?? "extract_cookie";
            List<string> mNotes = [];
            ApplyGuestContextNotes("members_only", runtimeContext, ref mSeverity, ref mFixAction, mNotes);
            return new DiagnosisResult(
                Code: "members_only",
                Category: "auth",
                Severity: mSeverity,
                Component: "youtube",
                FixActionCode: mFixAction,
                Retry: membersRule?.Retry ?? new RetryPolicyInfo(RetryPolicyKind.Never, 0, 0),
                ExitCode: exitCode,
                Phase: phase,
                RulesVersion: _ruleSet.Version,
                OverrideTitle: null,
                OverrideMessage: null,
                ExtraNoteCodes: mNotes,
                Events: [],
                RawTail: redactedTail);
        }

        // 2. Event stream + 3-level arbitration.
        IReadOnlyList<DiagnosticEventRecord> events = ParseEvents(cleanMsg);
        DiagnosticEventRecord? primary = PickPrimary(events);
        if (exitCode != 0)
        {
            primary = PromotePlaylistAuthcheckNetworkCause(primary, events);
        }

        string code = _ruleSet.FallbackCode;
        string category = "unknown";
        DiagnosticSeverityKind severity = DiagnosticSeverityKind.Fatal;
        string component = string.Empty;
        string? fixAction = null;
        RetryPolicyInfo retry = new(RetryPolicyKind.AfterFix, 0, 0);
        string? overrideTitle = null;
        string? overrideMessage = null;
        List<string> extraNoteCodes = [];

        if (primary is not null && !string.Equals(primary.Code, _ruleSet.FallbackCode, StringComparison.OrdinalIgnoreCase))
        {
            LoadedRule? rule = _ruleSet.ByCode(primary.Code);
            if (!IsWarningOnlyPrimary(exitCode, primary, rule))
            {
                code = primary.Code;
                component = primary.Component;
                if (rule is not null)
                {
                    category = rule.Category;
                    severity = rule.Severity;
                    fixAction = rule.FixAction;
                    retry = rule.Retry;
                }

                ApplyCompanionSignals(
                    events,
                    ref code,
                    ref category,
                    ref severity,
                    ref fixAction,
                    ref retry,
                    ref overrideTitle,
                    ref overrideMessage,
                    extraNoteCodes);
                ApplyGuestContextNotes(code, runtimeContext, ref severity, ref fixAction, extraNoteCodes);

                return new DiagnosisResult(
                    code,
                    category,
                    severity,
                    component,
                    fixAction,
                    retry,
                    exitCode,
                    phase,
                    _ruleSet.Version,
                    overrideTitle,
                    overrideMessage,
                    extraNoteCodes,
                    events,
                    redactedTail);
            }
        }

        // 3. Fallback HTTP status or [extractor] parsing.
        if (primary is not null)
        {
            component = primary.Component;
        }

        BuildFallback(cleanMsg, ref category, ref component, ref overrideTitle, ref overrideMessage);
        ApplyCompanionSignals(
            events,
            ref code,
            ref category,
            ref severity,
            ref fixAction,
            ref retry,
            ref overrideTitle,
            ref overrideMessage,
            extraNoteCodes);
        ApplyGuestContextNotes(code, runtimeContext, ref severity, ref fixAction, extraNoteCodes);

        return new DiagnosisResult(
            code,
            category,
            severity,
            component,
            fixAction,
            retry,
            exitCode,
            phase,
            _ruleSet.Version,
            overrideTitle,
            overrideMessage,
            extraNoteCodes,
            events,
            redactedTail);
    }

    private static void ApplyGuestContextNotes(
        string code,
        DiagnosticRuntimeContext? runtimeContext,
        ref DiagnosticSeverityKind severity,
        ref string? fixAction,
        List<string> extraNoteCodes)
    {
        if (runtimeContext is null)
        {
            return;
        }

        if (runtimeContext is { IsTemporaryGuestMode: true, HasSavedAccount: true }
            && code is "bot_check_sign_in" or "login_required" or "age_restricted" or "members_only" or "private_video")
        {
            extraNoteCodes.Add("guest_temp_mode_active");
            fixAction = "exit_guest_mode";
            if (severity == DiagnosticSeverityKind.Fatal)
            {
                severity = DiagnosticSeverityKind.Recoverable;
            }
        }

        if (runtimeContext is { IsEffectiveGuest: true, HasEffectiveProxy: true }
            && string.Equals(code, "bot_check_sign_in", StringComparison.Ordinal))
        {
            extraNoteCodes.Add("guest_proxy_bot_wall");
        }
    }

    public static DiagnosticEventRecord? PickPrimary(IReadOnlyList<DiagnosticEventRecord> events)
    {
        if (events.Count == 0)
        {
            return null;
        }

        DiagnosticEventRecord best = events[0];
        for (int i = 1; i < events.Count; i++)
        {
            DiagnosticEventRecord cand = events[i];
            if (CompareEvents(cand, best) > 0)
            {
                best = cand;
            }
        }

        return best;
    }

    private static int CompareEvents(DiagnosticEventRecord a, DiagnosticEventRecord b)
    {
        int aErr = a.Level == DiagnosticLevelKind.Error ? 1 : 0;
        int bErr = b.Level == DiagnosticLevelKind.Error ? 1 : 0;
        if (aErr != bErr)
        {
            return aErr.CompareTo(bErr);
        }

        int prioCmp = a.Priority.CompareTo(b.Priority);
        return prioCmp != 0 ? prioCmp : a.LineNumber.CompareTo(b.LineNumber);
    }

    private static bool IsWarningOnlyPrimary(int exitCode, DiagnosticEventRecord primary, LoadedRule? rule)
    {
        if (exitCode == 0)
        {
            return false;
        }

        if (primary.Level != DiagnosticLevelKind.Warning)
        {
            return false;
        }

        return rule is not null && rule.Severity == DiagnosticSeverityKind.Warning;
    }

    private DiagnosticEventRecord? PromotePlaylistAuthcheckNetworkCause(
        DiagnosticEventRecord? primary,
        IReadOnlyList<DiagnosticEventRecord> events)
    {
        const string marker = "youtubetab:skip=authcheck";
        if (primary is null
            || primary.Level != DiagnosticLevelKind.Error
            || !string.Equals(primary.Component, "youtube:tab", StringComparison.OrdinalIgnoreCase)
            || (!string.Equals(primary.Code, _ruleSet.FallbackCode, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(primary.Code, "login_required", StringComparison.OrdinalIgnoreCase))
            || !primary.RawLine.Contains(marker, StringComparison.OrdinalIgnoreCase)
            || events.Any(e => e.Level == DiagnosticLevelKind.Error && !e.RawLine.Contains(marker, StringComparison.OrdinalIgnoreCase)))
        {
            return primary;
        }

        for (int i = events.Count - 1; i >= 0; i--)
        {
            DiagnosticEventRecord ev = events[i];
            if (ev.LineNumber < primary.LineNumber
                && string.Equals(ev.Component, "youtube:tab", StringComparison.OrdinalIgnoreCase)
                && ev.RawLine.Contains("unable to download webpage", StringComparison.OrdinalIgnoreCase)
                && _ruleSet.ByCode(ev.Code) is { Category: "network" })
            {
                return ev;
            }
        }

        return primary;
    }

    private void ApplyCompanionSignals(
        IReadOnlyList<DiagnosticEventRecord> events,
        ref string code,
        ref string category,
        ref DiagnosticSeverityKind severity,
        ref string? fixAction,
        ref RetryPolicyInfo retry,
        ref string? overrideTitle,
        ref string? overrideMessage,
        List<string> extraNoteCodes)
    {
        bool hasJsMissing = events.Any(e => e.Code == "js_runtime_missing");
        if (hasJsMissing && code != "js_runtime_missing")
        {
            extraNoteCodes.Add("companion_js_runtime_missing");
            fixAction = "install_js_runtime";
            return;
        }

        YouTubeSabrModule.TryPromoteSabrSymptom(
            events,
            _ruleSet,
            ref code,
            ref category,
            ref severity,
            ref fixAction,
            ref retry,
            ref overrideTitle,
            ref overrideMessage,
            _sabrPolicy);

        bool hasOutdated = events.Any(e => e.Code == "ytdlp_outdated");
        bool hasStale = events.Any(e => StaleToolchainCodes.Contains(e.Code, StringComparer.OrdinalIgnoreCase));
        if (hasStale && !StaleToolchainCodes.Contains(code, StringComparer.OrdinalIgnoreCase))
        {
            extraNoteCodes.Add(hasOutdated ? "companion_ytdlp_outdated" : "companion_stale_toolchain");
            fixAction = "update_component";
        }
    }

    private static void BuildFallback(
        string cleanMsg,
        ref string category,
        ref string component,
        ref string? overrideTitle,
        ref string? overrideMessage)
    {
        Match httpMatch = HttpStatusRegex().Match(cleanMsg);
        if (httpMatch.Success && int.TryParse(httpMatch.Groups[1].Value, CultureInfo.InvariantCulture, out int httpCode))
        {
            overrideTitle = $"HTTP {httpCode}";
            overrideMessage = SensitiveDataRedactor.Redact(TruncateTail(cleanMsg, 300));
            category = "network";
            return;
        }

        Match extMatch = ExtractorRegex().Match(cleanMsg);
        if (extMatch.Success)
        {
            string extRaw = extMatch.Groups[1].Value.Trim();
            string detail = extMatch.Groups[2].Value.Trim();
            overrideTitle = $"{extRaw} error";
            overrideMessage = SensitiveDataRedactor.Redact(detail.Length > 300 ? detail[..297] + "..." : detail);
            if (string.IsNullOrEmpty(component))
            {
                component = extRaw;
            }
        }
    }

    private LoadedRule? MatchRule(DiagnosticLevelKind level, string component, string message)
    {
        string lower = message.ToLowerInvariant();
        foreach (LoadedRule rule in _ruleSet.Rules)
        {
            if (rule.AppliesToLevel(level) && rule.MatchesComponent(component) && rule.FindMatch(message, lower))
            {
                return rule;
            }
        }

        return null;
    }

    private LoadedRule? MatchBareLine(string line)
    {
        string lower = line.ToLowerInvariant();
        foreach (LoadedRule rule in _ruleSet.Rules)
        {
            if (rule.BareLine && rule.FindMatch(line, lower))
            {
                return rule;
            }
        }

        return null;
    }

    private LoadedRule? MatchSkipLine(string line)
    {
        string lower = line.ToLowerInvariant();
        if (!lower.Contains("skipping", StringComparison.Ordinal) &&
            !lower.Contains("not in range", StringComparison.Ordinal))
        {
            return null;
        }

        LoadedRule? rule = _ruleSet.ByCode("input_filter_skipped");
        return rule is not null && rule.FindMatch(line, lower) ? rule : null;
    }

    private static (DiagnosticLevelKind? Level, string Body) ParseLevel(string line)
    {
        string trimmed = line.Trim();
        if (trimmed.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase))
        {
            return (DiagnosticLevelKind.Error, trimmed[6..].Trim());
        }

        if (trimmed.StartsWith("WARNING:", StringComparison.OrdinalIgnoreCase))
        {
            return (DiagnosticLevelKind.Warning, trimmed[8..].Trim());
        }

        return (null, trimmed);
    }

    private static (string Component, string Remainder) SplitComponent(string text)
    {
        Match m = ComponentRegex().Match(text);
        if (!m.Success)
        {
            return (string.Empty, text);
        }

        return (m.Groups[1].Value.Trim(), text[m.Length..].Trim());
    }

    private static (string VideoId, string Message) SplitVideoId(string text)
    {
        int sep = text.IndexOf(':');
        if (sep > 0)
        {
            string head = text[..sep].Trim();
            if (IsProbableVideoId(head))
            {
                return (head, text[(sep + 1)..].Trim());
            }
        }

        return (string.Empty, text.Trim());
    }

    private static bool IsProbableVideoId(string token) =>
        token.Length is >= 10 and <= 15 && token.All(c => char.IsLetterOrDigit(c) || c is '-' or '_');

    private static string TruncateTail(string text, int maxChars) =>
        text.Length <= maxChars ? text : text[^maxChars..];

    [GeneratedRegex(@"\x1B(?:[@-Z\\-_]|\[[0-?]*[ -/]*[@-~])")]
    private static partial Regex AnsiEscapeRegex();

    [GeneratedRegex(@"^\[([^\]]+)\]\s*")]
    private static partial Regex ComponentRegex();

    [GeneratedRegex(@"HTTP Error (\d{3})", RegexOptions.IgnoreCase)]
    private static partial Regex HttpStatusRegex();

    [GeneratedRegex(@"ERROR:\s*\[([^\]]+)\]\s*(.*)", RegexOptions.IgnoreCase)]
    private static partial Regex ExtractorRegex();
}
