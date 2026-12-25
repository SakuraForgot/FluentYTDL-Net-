using System.Text.RegularExpressions;
using FluentYTDL.Contracts.Planning;

namespace FluentYTDL.Core.Planning;

/// <summary>
/// Single authoritative BCP-47 language matching & yt-dlp format/subtitle filter compiler.
/// Faithful port of the proven FluentYTDL rules without lossy prefix confusion (e.g. zh-Hans != zh-Hant for subtitles).
/// </summary>
public static partial class Bcp47
{
    public const int TierExact = 0;
    public const int TierPrefix = 1;
    public const int TierAlias = 2;
    public const int TierMacro = 3;

    public const string OriginalAudioFilter = "[language_preference>=?10]";

    public static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> Aliases =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["zh-hans"] = new HashSet<string>(["zh-cn", "zh-sg", "zh-simplified", "zh"], StringComparer.Ordinal),
            ["zh-hant"] = new HashSet<string>(["zh-tw", "zh-hk", "zh-mo", "zh-traditional"], StringComparer.Ordinal),
            ["zh"] = new HashSet<string>(["zh-hans", "zh-hant", "zh-cn", "zh-tw", "zh-sg", "zh-hk"], StringComparer.Ordinal),
            ["en"] = new HashSet<string>(["en-us", "en-gb", "en-au", "en-ca"], StringComparer.Ordinal),
        };

    public static string Normalize(string? tag) => (tag ?? string.Empty).Trim().ToLowerInvariant();

    public static string Canonicalize(string? tag)
    {
        string stripped = (tag ?? string.Empty).Trim();
        if (stripped.Length == 0)
        {
            return string.Empty;
        }

        string[] parts = stripped.Split('-');
        if (parts.Length is < 1 or > 3)
        {
            return stripped;
        }

        string lang = parts[0];
        if (lang.Length is < 2 or > 3 || !lang.All(char.IsAsciiLetter))
        {
            return stripped;
        }

        if (parts.Length == 1)
        {
            return lang.ToLowerInvariant();
        }

        string second = parts[1];
        if (second.Length == 4 && second.All(char.IsAsciiLetter))
        {
            string script = char.ToUpperInvariant(second[0]) + second[1..].ToLowerInvariant();
            if (parts.Length == 2)
            {
                return $"{lang.ToLowerInvariant()}-{script}";
            }

            if (!IsRegionSubtag(parts[2]))
            {
                return stripped;
            }

            return $"{lang.ToLowerInvariant()}-{script}-{parts[2].ToUpperInvariant()}";
        }

        if (parts.Length == 2 && IsRegionSubtag(second))
        {
            return $"{lang.ToLowerInvariant()}-{second.ToUpperInvariant()}";
        }

        return stripped;
    }

    public static bool IsSafeTag(string? tag) =>
        !string.IsNullOrEmpty(tag) && SafeTagRegex().IsMatch(tag);

    public static string PrimarySubtag(string? tag)
    {
        string norm = Normalize(tag);
        int dash = norm.IndexOf('-');
        return dash < 0 ? norm : norm[..dash];
    }

    public static (string TargetLanguage, string? SourceLanguage) SplitTranslatedKey(string? key)
    {
        string stripped = (key ?? string.Empty).Trim();
        string[] parts = stripped.Split('-');
        if (parts.Length < 2 || parts[0].Length is < 2 or > 3 || !parts[0].All(char.IsAsciiLetter))
        {
            return (stripped, null);
        }

        for (int i = 1; i < parts.Length; i++)
        {
            if (IsLowercaseLanguageSubtag(parts[i]))
            {
                return (string.Join('-', parts[..i]), string.Join('-', parts[i..]));
            }
        }

        return (stripped, null);
    }

    public static int? MatchTier(string? pref, string? lang, int maxTier = TierAlias)
    {
        if (string.IsNullOrWhiteSpace(pref) || string.IsNullOrWhiteSpace(lang))
        {
            return null;
        }

        string prefLower = Normalize(pref);
        string langLower = Normalize(lang);

        int? tier = null;
        if (string.Equals(prefLower, langLower, StringComparison.Ordinal))
        {
            tier = TierExact;
        }
        else if (langLower.StartsWith(prefLower + "-", StringComparison.Ordinal))
        {
            tier = TierPrefix;
        }
        else if (Aliases.TryGetValue(prefLower, out IReadOnlySet<string>? aliasSet) && aliasSet.Contains(langLower))
        {
            tier = TierAlias;
        }
        else
        {
            string primary = PrimarySubtag(prefLower);
            if (!string.IsNullOrEmpty(primary) && string.Equals(primary, PrimarySubtag(langLower), StringComparison.Ordinal))
            {
                tier = TierMacro;
            }
        }

        return tier is not null && tier.Value <= maxTier ? tier : null;
    }

    public static bool Matches(string? pref, string? lang, int maxTier = TierAlias) =>
        MatchTier(pref, lang, maxTier) is not null;

    public static string ToSubLangsPattern(string pref)
    {
        string canon = Canonicalize(pref);
        string safe = IsSafeTag(canon) ? canon : Regex.Escape(canon);
        return $"{safe}(-.+)?";
    }

    public static (IReadOnlyList<string> Matched, IReadOnlyList<string> Missed) ResolveRequested(
        IReadOnlyList<string> prefs,
        IReadOnlyList<string> availablePreOrdered,
        int perPrefLimit = 1)
    {
        List<string> matched = [];
        List<string> missed = [];
        HashSet<string> taken = new(StringComparer.Ordinal);

        foreach (string pref in prefs)
        {
            List<(int Tier, int Index, string Lang)> candidates = [];
            for (int idx = 0; idx < availablePreOrdered.Count; idx++)
            {
                string lang = availablePreOrdered[idx];
                if (taken.Contains(lang))
                {
                    continue;
                }

                int? tier = MatchTier(pref, lang, TierAlias);
                if (tier is not null)
                {
                    candidates.Add((tier.Value, idx, lang));
                }
            }

            if (candidates.Count == 0)
            {
                missed.Add(pref);
                continue;
            }

            foreach (var item in candidates.OrderBy(c => c.Tier).ThenBy(c => c.Index).Take(perPrefLimit))
            {
                matched.Add(item.Lang);
                taken.Add(item.Lang);
            }
        }

        return (matched, missed);
    }

    public static IReadOnlyList<string> BuildAudioLanguageFilterExpressions(IReadOnlyList<string> langs)
    {
        List<string> exprs = [];
        HashSet<string> seen = new(StringComparer.Ordinal);

        foreach (string lang in langs)
        {
            string canon = Canonicalize(lang);
            if (!IsSafeTag(canon))
            {
                continue;
            }

            List<string> candidates = [$"[language^={canon}]"];
            string norm = Normalize(canon);
            if (Aliases.TryGetValue(norm, out IReadOnlySet<string>? aliasSet))
            {
                foreach (string alias in aliasSet.OrderBy(a => a, StringComparer.Ordinal))
                {
                    candidates.Add($"[language={Canonicalize(alias)}]");
                }
            }

            if (norm.Contains('-'))
            {
                string primary = PrimarySubtag(canon);
                candidates.Add($"[language={primary}]");
                candidates.Add($"[language^={primary}-]");
            }

            foreach (string expr in candidates)
            {
                if (seen.Add(expr))
                {
                    exprs.Add(expr);
                }
            }
        }

        return exprs;
    }

    public static string InjectAudioPreferencesIntoFormat(
        string baseFormat,
        IReadOnlyList<string> preferredLangs,
        AudioSelectionStrategy strategy,
        bool multistreams)
    {
        if (string.IsNullOrWhiteSpace(baseFormat) || multistreams)
        {
            return baseFormat;
        }

        List<string> deduped = [];
        foreach (string item in preferredLangs)
        {
            string trimmed = item.Trim();
            if (trimmed.Length > 0 && !deduped.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
            {
                deduped.Add(trimmed);
            }
        }

        bool wantOriginal = strategy != AudioSelectionStrategy.LanguageFirst;
        if (deduped.Count == 0 && !wantOriginal)
        {
            return baseFormat;
        }

        string[] alternatives = baseFormat.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (alternatives.Length == 0)
        {
            return baseFormat;
        }

        List<string> orderedFilters = [];
        if (wantOriginal)
        {
            orderedFilters.Add(OriginalAudioFilter);
        }

        orderedFilters.AddRange(BuildAudioLanguageFilterExpressions(deduped));

        List<string> groups = [];
        foreach (string expr in orderedFilters)
        {
            string applied = ApplyAudioFilterToAlternatives(alternatives, expr);
            if (applied.Length > 0)
            {
                groups.Add(applied);
            }
        }

        if (groups.Count == 0)
        {
            return baseFormat;
        }

        return string.Join('/', groups) + "/" + baseFormat;
    }

    private static string ApplyAudioFilterToAlternatives(string[] alternatives, string expr)
    {
        List<string> outAlts = new(alternatives.Length);
        foreach (string alt in alternatives)
        {
            int plusIdx = alt.IndexOf('+');
            if (plusIdx >= 0)
            {
                string head = alt[..plusIdx];
                string tail = alt[(plusIdx + 1)..];
                outAlts.Add($"{head}+{tail}{expr}");
            }
            else
            {
                outAlts.Add($"{alt}{expr}");
            }
        }

        return string.Join('/', outAlts);
    }

    private static bool IsRegionSubtag(string part) =>
        (part.Length == 2 && part.All(char.IsAsciiLetter))
        || (part.Length == 3 && part.All(char.IsAsciiDigit));

    private static bool IsLowercaseLanguageSubtag(string part) =>
        part.Length is >= 2 and <= 3 && part.All(static c => c is >= 'a' and <= 'z');

    [GeneratedRegex(@"^[A-Za-z0-9-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeTagRegex();
}
