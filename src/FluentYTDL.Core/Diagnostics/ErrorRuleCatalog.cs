using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Core.Runtime;

namespace FluentYTDL.Core.Diagnostics;

public sealed record LoadedPattern(string Kind, string Needle, Regex? Regex)
{
    public bool Matches(string line, string lineLower) =>
        Regex is not null ? Regex.IsMatch(line) : lineLower.Contains(Needle, StringComparison.Ordinal);
}

public sealed record LoadedRule(
    string Code,
    string Category,
    DiagnosticSeverityKind Severity,
    string AppliesTo,
    int Priority,
    RetryPolicyInfo Retry,
    string? FixAction,
    string Component,
    IReadOnlyList<LoadedPattern> Patterns,
    bool BareLine,
    bool DemoteToWarning)
{
    public bool AppliesToLevel(DiagnosticLevelKind level) =>
        AppliesTo == "both"
        || (AppliesTo == "error" && level == DiagnosticLevelKind.Error)
        || (AppliesTo == "warning" && level == DiagnosticLevelKind.Warning);

    public bool MatchesComponent(string component) =>
        string.IsNullOrEmpty(Component) || string.Equals(Component, component, StringComparison.OrdinalIgnoreCase);

    public bool FindMatch(string line, string lineLower) =>
        Patterns.Any(p => p.Matches(line, lineLower));
}

public sealed class ErrorRuleSet
{
    private readonly Dictionary<string, LoadedRule> _byCode;

    public ErrorRuleSet(IReadOnlyList<LoadedRule> rules, string fallbackCode, int version)
    {
        Rules = rules;
        FallbackCode = fallbackCode;
        Version = version;
        _byCode = rules.ToDictionary(r => r.Code, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<LoadedRule> Rules { get; }
    public string FallbackCode { get; }
    public int Version { get; }

    public LoadedRule? ByCode(string code) =>
        _byCode.TryGetValue(code, out LoadedRule? rule) ? rule : null;
}

public static class ErrorRuleCatalog
{
    private static readonly HashSet<string> ValidCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "auth", "network", "media", "filesystem", "toolchain", "unknown"
    };

    public static ErrorRuleSet LoadDefault(AppPaths? paths = null)
    {
        string? overridePath = paths?.ErrorRulesOverridePath;
        using Stream? embeddedStream = typeof(ErrorRuleCatalog).Assembly
            .GetManifestResourceStream("FluentYTDL.Core.Diagnostics.Resources.error_rules.json");

        string? baseJson = null;
        if (embeddedStream is not null)
        {
            using var reader = new StreamReader(embeddedStream, Encoding.UTF8);
            baseJson = reader.ReadToEnd();
        }

        return LoadFromJson(baseJson, overridePath is not null && File.Exists(overridePath)
            ? SafeReadText(overridePath)
            : null);
    }

    public static ErrorRuleSet LoadFromJson(string? baseJson, string? overrideJson = null)
    {
        List<LoadedRule> rules = [];
        string fallbackCode = "unknown";
        int version = 0;

        if (!string.IsNullOrWhiteSpace(baseJson))
        {
            ParsePayload(baseJson, rules, ref fallbackCode, ref version, mergeByCode: false);
        }

        if (!string.IsNullOrWhiteSpace(overrideJson))
        {
            int ignoredVer = version;
            ParsePayload(overrideJson, rules, ref fallbackCode, ref ignoredVer, mergeByCode: true);
        }

        rules.Sort((a, b) => b.Priority.CompareTo(a.Priority));
        return new ErrorRuleSet(rules, fallbackCode, version);
    }

    private static void ParsePayload(
        string jsonText,
        List<LoadedRule> targetRules,
        ref string fallbackCode,
        ref int version,
        bool mergeByCode)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(jsonText);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (doc.RootElement.TryGetProperty("fallbackCode", out JsonElement fb) && fb.ValueKind == JsonValueKind.String)
            {
                string? fbVal = fb.GetString();
                if (!string.IsNullOrWhiteSpace(fbVal))
                {
                    fallbackCode = fbVal;
                }
            }

            if (doc.RootElement.TryGetProperty("version", out JsonElement verEl) && verEl.TryGetInt32(out int parsedVer))
            {
                version = parsedVer;
            }

            if (!doc.RootElement.TryGetProperty("rules", out JsonElement arr) || arr.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            Dictionary<string, int> indexMap = new(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < targetRules.Count; i++)
            {
                indexMap[targetRules[i].Code] = i;
            }

            foreach (JsonElement rawRule in arr.EnumerateArray())
            {
                LoadedRule? parsed = ParseRule(rawRule);
                if (parsed is null)
                {
                    continue;
                }

                if (mergeByCode && indexMap.TryGetValue(parsed.Code, out int existingIdx))
                {
                    targetRules[existingIdx] = parsed;
                }
                else
                {
                    indexMap[parsed.Code] = targetRules.Count;
                    targetRules.Add(parsed);
                }
            }
        }
        catch
        {
            // Diagnostics rule parsing failure never crashes the app.
        }
    }

    private static LoadedRule? ParseRule(JsonElement raw)
    {
        if (raw.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? code = raw.TryGetProperty("code", out JsonElement codeEl) && codeEl.ValueKind == JsonValueKind.String
            ? codeEl.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        List<LoadedPattern> patterns = [];
        if (raw.TryGetProperty("patterns", out JsonElement pats) && pats.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement p in pats.EnumerateArray())
            {
                LoadedPattern? lp = ParsePattern(p);
                if (lp is not null)
                {
                    patterns.Add(lp);
                }
            }
        }

        if (patterns.Count == 0)
        {
            return null;
        }

        string category = raw.TryGetProperty("category", out JsonElement catEl) && catEl.ValueKind == JsonValueKind.String
            ? catEl.GetString() ?? "unknown"
            : "unknown";
        if (!ValidCategories.Contains(category))
        {
            category = "unknown";
        }

        string sevStr = raw.TryGetProperty("severity", out JsonElement sevEl) && sevEl.ValueKind == JsonValueKind.String
            ? sevEl.GetString() ?? "fatal"
            : "fatal";
        DiagnosticSeverityKind severity = sevStr.ToLowerInvariant() switch
        {
            "recoverable" => DiagnosticSeverityKind.Recoverable,
            "warning" => DiagnosticSeverityKind.Warning,
            _ => DiagnosticSeverityKind.Fatal,
        };

        string appliesTo = raw.TryGetProperty("appliesTo", out JsonElement appEl) && appEl.ValueKind == JsonValueKind.String
            ? (appEl.GetString() ?? "both").ToLowerInvariant()
            : "both";
        if (appliesTo is not ("error" or "warning" or "both"))
        {
            appliesTo = "both";
        }

        int priority = raw.TryGetProperty("priority", out JsonElement prioEl) && prioEl.TryGetInt32(out int pVal)
            ? pVal
            : 0;

        string? fix = raw.TryGetProperty("fix", out JsonElement fixEl) && fixEl.ValueKind == JsonValueKind.String
            ? fixEl.GetString()
            : null;
        if (string.IsNullOrWhiteSpace(fix))
        {
            fix = null;
        }

        string component = raw.TryGetProperty("component", out JsonElement compEl) && compEl.ValueKind == JsonValueKind.String
            ? (compEl.GetString() ?? string.Empty).ToLowerInvariant()
            : string.Empty;

        bool bareLine = raw.TryGetProperty("bareLine", out JsonElement bareEl) && bareEl.ValueKind == JsonValueKind.True;
        bool demoteToWarning = raw.TryGetProperty("demoteToWarning", out JsonElement demEl) && demEl.ValueKind == JsonValueKind.True;

        RetryPolicyInfo retry = ParseRetry(raw.TryGetProperty("retry", out JsonElement retryEl) ? retryEl : default);

        return new LoadedRule(
            code,
            category.ToLowerInvariant(),
            severity,
            appliesTo,
            priority,
            retry,
            fix,
            component,
            patterns,
            bareLine,
            demoteToWarning);
    }

    private static LoadedPattern? ParsePattern(JsonElement raw)
    {
        if (raw.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string kind = raw.TryGetProperty("kind", out JsonElement kindEl) && kindEl.ValueKind == JsonValueKind.String
            ? (kindEl.GetString() ?? "substr").ToLowerInvariant()
            : "substr";
        string? value = raw.TryGetProperty("value", out JsonElement valEl) && valEl.ValueKind == JsonValueKind.String
            ? valEl.GetString()
            : null;

        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        if (kind == "regex")
        {
            try
            {
                var compiled = new Regex(value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                return new LoadedPattern("regex", value, compiled);
            }
            catch
            {
                return null;
            }
        }

        return kind == "substr"
            ? new LoadedPattern("substr", value.ToLowerInvariant(), null)
            : null;
    }

    private static RetryPolicyInfo ParseRetry(JsonElement raw)
    {
        if (raw.ValueKind != JsonValueKind.Object)
        {
            return new RetryPolicyInfo(RetryPolicyKind.AfterFix, 0, 0);
        }

        string policyStr = raw.TryGetProperty("policy", out JsonElement pEl) && pEl.ValueKind == JsonValueKind.String
            ? (pEl.GetString() ?? "after_fix").ToLowerInvariant()
            : "after_fix";
        RetryPolicyKind kind = policyStr switch
        {
            "never" => RetryPolicyKind.Never,
            "immediate" => RetryPolicyKind.Immediate,
            "backoff" => RetryPolicyKind.Backoff,
            _ => RetryPolicyKind.AfterFix,
        };
        int maxAttempts = raw.TryGetProperty("maxAttempts", out JsonElement mEl) && mEl.TryGetInt32(out int m) ? m : 0;
        int baseSec = raw.TryGetProperty("baseSec", out JsonElement bEl) && bEl.TryGetInt32(out int b) ? b : 0;
        return new RetryPolicyInfo(kind, maxAttempts, baseSec);
    }

    private static string? SafeReadText(string path)
    {
        try
        {
            return File.ReadAllText(path, Encoding.UTF8);
        }
        catch
        {
            return null;
        }
    }
}
