using System.Reflection;
using System.Text.RegularExpressions;
using FluentYTDL.Contracts.CodeGen;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Core.Diagnostics;

namespace FluentYTDL.Core.Tests;

/// <summary>
/// Guards <see cref="ContractCodeCatalog"/>: every code the backend can send to the UI must be catalogued
/// (the frontend lints UI copy against the exported constants). Source-scan tests read <c>src/**/*.cs</c>.
/// </summary>
public sealed partial class ContractCodeCatalogTests
{
    private static readonly string RepoRoot = FindRepoRoot();

    [Fact]
    public void Catalog_GroupsAreSortedDistinctSnakeCase_AndTsNamesUnique()
    {
        foreach (ContractCodeGroup group in ContractCodeCatalog.Groups)
        {
            Assert.NotEmpty(group.Codes);
            Assert.Equal(group.Codes.OrderBy(c => c, StringComparer.Ordinal), group.Codes);
            Assert.Equal(group.Codes.Count, group.Codes.Distinct(StringComparer.Ordinal).Count());
            Assert.All(group.Codes, c => Assert.Matches(SnakeCodeRegex(), c));
        }

        Assert.Equal(ContractCodeCatalog.Groups.Count, ContractCodeCatalog.Groups.Select(g => g.TsConstName).Distinct().Count());
        Assert.Equal(ContractCodeCatalog.Groups.Count, ContractCodeCatalog.Groups.Select(g => g.TsTypeName).Distinct().Count());

        Assert.Equal(ContractCodeCatalog.PlanDiagnosticCodes, ContractCodeCatalog.PlanDiagnosticParameters.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(ContractCodeCatalog.NotificationCodes, ContractCodeCatalog.NotificationParameters.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(ContractCodeCatalog.IpcErrorCodes, ContractCodeCatalog.IpcErrorParameters.Keys.Order(StringComparer.Ordinal));
        Assert.Subset(ContractCodeCatalog.PlanDiagnosticCodes.ToHashSet(), ContractCodeCatalog.PlanBlockedReasonCodes.ToHashSet());
        Assert.All(ContractCodeCatalog.ContainerReasonCodes, r =>
            Assert.Equal(["from", "to"], ContractCodeCatalog.PlanDiagnosticParameters[ContractCodeCatalog.ContainerUpgradedDiagnosticPrefix + r]));

        Assert.Subset(ContractCodeCatalog.IpcErrorCodes.ToHashSet(), ConstValues(typeof(ContractCodeCatalog.IpcErrors)));
        Assert.Subset(ContractCodeCatalog.NotificationCodes.ToHashSet(),
            ConstValues(typeof(ContractCodeCatalog.Notifications), f => !f.Name.StartsWith("Param", StringComparison.Ordinal)));
    }

    [Fact]
    public void ErrorRuleCatalog_RuleCodesFallbackAndFixActions_MatchCatalog()
    {
        ErrorRuleSet rules = ErrorRuleCatalog.LoadDefault();
        Assert.NotEmpty(rules.Rules);

        Assert.Equal(ContractCodeCatalog.DiagnosisFallbackCode, rules.FallbackCode);
        HashSet<string> expected = rules.Rules.Select(r => r.Code).Append(rules.FallbackCode).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(expected.Order(StringComparer.Ordinal), ContractCodeCatalog.DiagnosisCodes);

        foreach (LoadedRule rule in rules.Rules.Where(r => r.FixAction is not null))
        {
            Assert.Contains(rule.FixAction!, ContractCodeCatalog.FixActionCodes);
        }
    }

    [Fact]
    public void DiagnosticsEngine_LiteralCodes_AreCatalogued()
    {
        string src = ReadSource("FluentYTDL.Core", "Diagnostics", "DiagnosticsEngine.cs")
            + "\n"
            + ReadSource("FluentYTDL.Core", "Sabr", "YouTubeSabrPolicy.cs");

        HashSet<string> notes = Literals(MatchSegments(src, @"extraNoteCodes\.Add\(", ";"));
        Assert.Equal(ContractCodeCatalog.DiagnosisNoteCodes.ToHashSet(), notes);

        HashSet<string> fixes = Captures(src, @"fixAction\s*=\s*""([^""]+)""", @"FixAction\s*\?\?\s*""([^""]+)""");
        Assert.NotEmpty(fixes);
        Assert.Subset(ContractCodeCatalog.FixActionCodes.ToHashSet(), fixes);

        HashSet<string> codes = Captures(src, @"\bCode:\s*""([^""]+)""", @"\bcode\s*=\s*""([^""]+)""", @"ByCode\(""([^""]+)""\)");
        Assert.NotEmpty(codes);
        Assert.Subset(ContractCodeCatalog.DiagnosisCodes.ToHashSet(), codes);
    }

    [Fact]
    public void PlanDiagnostics_EveryEmittedCodeAndParameter_IsCatalogued()
    {
        int total = 0;
        int interpolated = 0;
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (string file in AllSourceFiles())
        {
            string src = File.ReadAllText(file);
            total += Regex.Matches(src, @"new PlanDiagnostic\(").Count;
            interpolated += Regex.Matches(src, @"new PlanDiagnostic\(\s*Code:\s*\$""container_upgraded_\{container\.ReasonCode\}""").Count;

            foreach (string segment in MatchSegments(src, @"new PlanDiagnostic\(", "));"))
            {
                Match m = Regex.Match(segment, @"^\s*Code:\s*""([^""]+)""");
                if (!m.Success)
                {
                    continue;
                }

                string code = m.Groups[1].Value;
                seen.Add(code);
                Assert.True(ContractCodeCatalog.PlanDiagnosticParameters.TryGetValue(code, out string[]? expectedParams), $"PlanDiagnostic code '{code}' ({Path.GetFileName(file)}) missing from ContractCodeCatalog.");
                string[] actualParams = [.. Regex.Matches(segment, @"\[""([A-Za-z]+)""\]\s*=").Select(x => x.Groups[1].Value).Distinct().Order(StringComparer.Ordinal)];
                Assert.True(expectedParams!.SequenceEqual(actualParams), $"Parameters of '{code}': catalog [{string.Join(",", expectedParams!)}] vs source [{string.Join(",", actualParams)}].");
            }
        }

        Assert.Equal(1, interpolated);
        Assert.Equal(total - interpolated, CountLiteralDiagnostics());

        // Every catalogued non-container diagnostic is actually emitted somewhere (keeps the catalog tight).
        HashSet<string> catalogDiagnostics = ContractCodeCatalog.PlanDiagnosticCodes
            .Where(c => !c.StartsWith(ContractCodeCatalog.ContainerUpgradedDiagnosticPrefix, StringComparison.Ordinal))
            .Except(ContractCodeCatalog.PlanBlockedReasonCodes.Except(seen))
            .ToHashSet(StringComparer.Ordinal);
        Assert.Equal(catalogDiagnostics.Order(StringComparer.Ordinal), seen.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void PlanResolver_BlockedReasonsAndSuggestedActions_AreCatalogued()
    {
        string resolver = ReadSource("FluentYTDL.Core", "Planning", "PlanResolver.cs");
        HashSet<string> blocked = Captures(resolver, @"CreateBlockedPlan\(factsState,\s*intent,\s*""([^""]+)""", @"blockedReason\s*=\s*""([^""]+)""");
        Assert.Equal(ContractCodeCatalog.PlanBlockedReasonCodes.ToHashSet(), blocked);

        HashSet<string> actions = [];
        foreach (string file in AllSourceFiles())
        {
            string src = File.ReadAllText(file);
            actions.UnionWith(Captures(src, @"SuggestedActionCode:\s*""([^""]+)"""));
            actions.UnionWith(Literals(MatchSegments(src, @"string\? suggested\s*=", ";")));
        }

        Assert.Equal(ContractCodeCatalog.SuggestedActionCodes.ToHashSet(), actions);

        string container = ReadSource("FluentYTDL.Core", "Planning", "ContainerResolver.cs");
        Assert.Equal(ContractCodeCatalog.ContainerReasonCodes.ToHashSet(), Captures(container, @"return \(""mkv"",\s*""([^""]+)""\)"));
    }

    [Fact]
    public void UrlTargetParser_RejectionCodes_MatchCatalog()
    {
        string src = ReadSource("FluentYTDL.Core", "Routing", "UrlTargetParser.cs");
        HashSet<string> codes = Literals(MatchSegments(src, @"return CreateRejected\(", ";"));
        codes.UnionWith(Captures(src, @"\(X\w+Regex\(\),\s*""([^""]+)""\)", @"RejectionCode:\s*\w+\s*\?\s*""([^""]+)""\s*:\s*""([^""]+)"""));

        Assert.Equal(ContractCodeCatalog.UrlRejectionCodes.ToHashSet(), codes);
    }

    [Fact]
    public void TaskStatusDetailsAndPostProcessWarnings_MatchCatalog()
    {
        string engine = string.Join('\n', Directory.EnumerateFiles(Path.Combine(RepoRoot, "src", "FluentYTDL.Core", "Download"), "*.cs").Select(File.ReadAllText));
        HashSet<string> details = Literals(MatchSegments(engine, @"PersistAsync\(", ";"));
        details.UnionWith(Captures(engine, @"BlockedReasonCode\s*\?\?\s*""([^""]+)"""));
        Assert.Contains("$\"degraded:{", engine);
        details.Add(ContractCodeCatalog.DegradedStatusDetailPrefix);
        Assert.Contains("ContractCodeCatalog.QualityRestricted)", engine);
        details.Add(ContractCodeCatalog.QualityRestricted);
        Assert.Contains("ContractCodeCatalog.ClipNotSupported,", ReadSource("FluentYTDL.Core", "Storage", "OldClipTask.cs"));
        details.Add(ContractCodeCatalog.ClipNotSupported);
        details.UnionWith(Captures(ReadSource("FluentYTDL.Core", "Storage", "SqliteDatabase.cs"), @"THEN '([a-z_]+)'"));
        details.UnionWith(Captures(ReadSource("FluentYTDL.Core", "Storage", "LegacyMigrationService.cs"), @"StatusDetailCode:\s*""([^""]+)"""));
        Assert.Equal(ContractCodeCatalog.TaskStatusDetailCodes.ToHashSet(), details);

        string post = string.Join('\n', Directory.EnumerateFiles(Path.Combine(RepoRoot, "src", "FluentYTDL.Core", "Processing"), "*.cs").Select(File.ReadAllText));
        Assert.Equal(ContractCodeCatalog.PostProcessWarningCodes.ToHashSet(), Captures(post, @"warnings\.Add\(\$?""([a-z0-9_]+)"));
    }

    [Fact]
    public void CustomArgsWarnings_MatchCatalog()
    {
        string src = ReadSource("FluentYTDL.Core", "Settings", "CustomArgsSanitizer.cs");
        Assert.Equal(ContractCodeCatalog.CustomArgsWarningCodes.ToHashSet(), Captures(src, @"warnings\.Add\(\$""([a-z_]+):"));
    }

    [Fact]
    public void HostAndAuth_IpcNotificationPlaylistCookieGatekeeperCodes_AreCatalogued()
    {
        string host = ReadSource("FluentYTDL.Host", "AppHostController.cs");
        Assert.DoesNotMatch(@"Fail\(\s*req\.RequestId,\s*""", host);
        Assert.DoesNotMatch(@"RejectionCode\s*\?\?\s*""", host);
        Assert.Contains("ContractCodeCatalog.IpcErrors.", host);
        Assert.Contains("ContractCodeCatalog.Notifications.", host);
        Assert.Contains("ContractCodeCatalog.PushTopics.SystemAccent", host);

        foreach (string file in AllSourceFiles())
        {
            string src = File.ReadAllText(file);
            Assert.DoesNotMatch(@"AddNotificationAsync\(\s*[^,()]+,\s*""", src);
        }

        Assert.Subset(ContractCodeCatalog.PlaylistStreamErrorCodes.ToHashSet(), Captures(host, @"TotalSoFar:\s*totalCount,\s*""([a-z_]+)"""));

        string auth = ReadSource("FluentYTDL.Core", "Auth", "AuthService.cs");
        HashSet<string> cookie = Captures(auth, @"CookieImportResult\(false,\s*null,\s*0,\s*""([^""]+)""", @"return \(\[\],\s*""([^""]+)""\)");
        Assert.Equal(ContractCodeCatalog.CookieImportErrorCodes.ToHashSet(), cookie);

        string gate = ReadSource("FluentYTDL.Core", "Extraction", "NetworkGatekeeper.cs");
        Assert.Subset(ContractCodeCatalog.GatekeeperReasonCodes.ToHashSet(), Captures(gate, @"reasonCode\s*=\s*""([^""]+)"""));
    }

    [Fact]
    public void TypeScriptEmitter_ExportsEveryCatalogGroupDeterministically_WithoutNameCollisions()
    {
        string ts = TypeScriptContractEmitter.EmitTypeScript();
        Assert.Equal(ts, TypeScriptContractEmitter.EmitTypeScript());

        foreach (ContractCodeGroup group in ContractCodeCatalog.Groups)
        {
            Assert.Contains($"export const {group.TsConstName} = [", ts);
            Assert.Contains($"export type {group.TsTypeName} = (typeof {group.TsConstName})[number];", ts);
            foreach (string code in group.Codes)
            {
                Assert.Contains($"  '{code}',", ts);
            }
        }

        Assert.Contains("export const NOTIFICATION_PARAMETERS: Readonly<Record<string, readonly string[]>> = {", ts);
        Assert.Contains("  'task_failed': ['detail', 'taskId', 'title'],", ts);
        Assert.Contains("  'quality_below_floor_blocked': ['floorTier', 'maxAvailableTier'],", ts);
        Assert.Contains("export const SYSTEM_ACCENT_PUSH_TOPIC = 'system.accent';", ts);
        Assert.Contains("export interface SystemAppearancePayload {", ts);

        List<string> names = [.. Regex.Matches(ts, @"^export (?:type|interface|const) (\w+)", RegexOptions.Multiline).Select(m => m.Groups[1].Value)];
        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
    }

    private static int CountLiteralDiagnostics() =>
        AllSourceFiles().Sum(f => Regex.Matches(File.ReadAllText(f), @"new PlanDiagnostic\(\s*Code:\s*""[^""]+""").Count);

    private static HashSet<string> ConstValues(Type type, Func<FieldInfo, bool>? filter = null) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && (filter?.Invoke(f) ?? true))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToHashSet(StringComparer.Ordinal);

    private static IEnumerable<string> AllSourceFiles() =>
        Directory.EnumerateFiles(Path.Combine(RepoRoot, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                && !p.Contains("node_modules", StringComparison.OrdinalIgnoreCase));

    private static string ReadSource(params string[] relative) =>
        File.ReadAllText(Path.Combine([RepoRoot, "src", .. relative]));

    /// <summary>Substrings from each match of <paramref name="startPattern"/> up to the next <paramref name="terminator"/>.</summary>
    private static List<string> MatchSegments(string src, string startPattern, string terminator)
    {
        List<string> segments = [];
        foreach (Match m in Regex.Matches(src, startPattern))
        {
            int start = m.Index + m.Length;
            int end = src.IndexOf(terminator, start, StringComparison.Ordinal);
            segments.Add(end < 0 ? src[start..] : src[start..end]);
        }

        return segments;
    }

    private static HashSet<string> Literals(IEnumerable<string> segments) =>
        segments.SelectMany(s => Regex.Matches(s, @"(?<!\$)""([a-z0-9_]+)""").Select(m => m.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);

    private static HashSet<string> Captures(string src, params string[] patterns)
    {
        HashSet<string> result = new(StringComparer.Ordinal);
        foreach (string pattern in patterns)
        {
            foreach (Match m in Regex.Matches(src, pattern))
            {
                for (int g = 1; g < m.Groups.Count; g++)
                {
                    if (m.Groups[g].Success)
                    {
                        result.Add(m.Groups[g].Value);
                    }
                }
            }
        }

        return result;
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "FluentYTDL.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate FluentYTDL.slnx upward from AppContext.BaseDirectory.");
    }

    [GeneratedRegex("^[a-z0-9_]+$")]
    private static partial Regex SnakeCodeRegex();
}
