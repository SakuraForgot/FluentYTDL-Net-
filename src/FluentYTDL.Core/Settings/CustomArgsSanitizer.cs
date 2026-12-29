using System.Text;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Core.Observability;

namespace FluentYTDL.Core.Settings;

/// <summary>
/// Parses user-supplied custom yt-dlp CLI arguments cleanly (respecting quotes) and enforces
/// <c>&lt;AppRoot&gt;\data</c> zero-leakage and command-injection guardrails.
/// </summary>
public static class CustomArgsSanitizer
{
    private static readonly HashSet<string> IsolatedDirectoryFlagsWithValue = new(StringComparer.OrdinalIgnoreCase)
    {
        "--cache-dir",
        "--plugin-dirs",
        "--plugin-dir",
        "--config-locations",
        "--config-location",
        "--cookies-from-browser",
        "--cookies",
        "--ffmpeg-location",
        "--js-runtimes",
        "--paths",
        "-P",
    };

    private static readonly HashSet<string> IsolatedBooleanFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "--no-cache-dir",
        "--no-plugin-dirs",
        "--ignore-config",
    };

    private static readonly HashSet<string> ShellExecutionFlagsWithValue = new(StringComparer.OrdinalIgnoreCase)
    {
        "--exec",
        "--exec-before-download",
        "--use-postprocessor",
    };

    private static readonly HashSet<string> CoreManagedValueFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "-f",
        "--format",
        "--merge-output-format",
        "-o",
        "--output",
        "--proxy",
    };

    public static IReadOnlyList<string> SplitCommandLine(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return [];
        }

        List<string> tokens = [];
        StringBuilder current = new();
        bool inDoubleQuotes = false;
        bool inSingleQuotes = false;
        bool hasContent = false;

        for (int i = 0; i < commandLine.Length; i++)
        {
            char c = commandLine[i];

            if (c == '\\' && i + 1 < commandLine.Length && (commandLine[i + 1] == '"' || commandLine[i + 1] == '\\') && !inSingleQuotes)
            {
                current.Append(commandLine[++i]);
                hasContent = true;
                continue;
            }

            if (c == '"' && !inSingleQuotes)
            {
                inDoubleQuotes = !inDoubleQuotes;
                hasContent = true;
                continue;
            }

            if (c == '\'' && !inDoubleQuotes)
            {
                inSingleQuotes = !inSingleQuotes;
                hasContent = true;
                continue;
            }

            if (!inDoubleQuotes && !inSingleQuotes && char.IsWhiteSpace(c))
            {
                if (hasContent)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    hasContent = false;
                }

                continue;
            }

            current.Append(c);
            hasContent = true;
        }

        if (hasContent)
        {
            tokens.Add(current.ToString());
        }

        return tokens;
    }

    public static (IReadOnlyList<string> AcceptedTokens, IReadOnlyList<string> Warnings) ValidateTokens(
        string? rawArgs)
    {
        IReadOnlyList<string> rawTokens = SplitCommandLine(rawArgs);
        if (rawTokens.Count == 0)
        {
            return ([], []);
        }

        List<string> accepted = [];
        List<string> warnings = [];

        for (int i = 0; i < rawTokens.Count; i++)
        {
            string token = rawTokens[i];
            int eqIdx = token.IndexOf('=');
            string flagName = eqIdx > 0 ? token[..eqIdx] : token;
            bool hasInlineValue = eqIdx > 0;

            if (IsolatedDirectoryFlagsWithValue.Contains(flagName))
            {
                warnings.Add($"blocked_isolation_flag:{flagName}");
                if (!hasInlineValue && i + 1 < rawTokens.Count && !rawTokens[i + 1].StartsWith('-'))
                {
                    i++;
                }

                continue;
            }

            if (IsolatedBooleanFlags.Contains(flagName))
            {
                warnings.Add($"blocked_isolation_flag:{flagName}");
                continue;
            }

            if (ShellExecutionFlagsWithValue.Contains(flagName))
            {
                warnings.Add($"blocked_unsafe_flag:{flagName}");
                if (!hasInlineValue && i + 1 < rawTokens.Count && !rawTokens[i + 1].StartsWith('-'))
                {
                    i++;
                }

                continue;
            }

            if (CoreManagedValueFlags.Contains(flagName))
            {
                warnings.Add($"managed_flag_warning:{flagName}");
            }

            accepted.Add(token);
        }

        return (accepted, warnings);
    }

    public static CustomArgsValidationResult ValidateAll(AppSettings settings)
    {
        (_, IReadOnlyList<string> discWarn) =
            ValidateTokens(settings.CustomDiscoveryArgs);
        (_, IReadOnlyList<string> dlWarn) =
            ValidateTokens(settings.CustomDownloadArgs);

        return new CustomArgsValidationResult(discWarn, dlWarn);
    }

    public static string FormatRedactedCommandPreview(string exeName, IReadOnlyList<string> args)
    {
        IReadOnlyList<string> safeArgs = SensitiveDataRedactor.RedactArguments(args);
        IEnumerable<string> quoted = safeArgs.Select(a =>
            a.Length == 0 || a.Any(char.IsWhiteSpace)
                ? $"\"{a.Replace("\"", "\\\"")}\""
                : a);
        return $"{exeName} {string.Join(' ', quoted)}";
    }

}
