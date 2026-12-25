using System.Text.RegularExpressions;

namespace FluentYTDL.Core.Observability;

/// <summary>
/// Scrubs secrets (Google/YouTube/X cookies, POT/integrity tokens, proxy passwords, and OS user profile names)
/// before writing logs, CLI previews, diagnosis tails, or bug-report bundles.
/// </summary>
public static partial class SensitiveDataRedactor
{
    private static readonly string CurrentUserName = Environment.UserName;

    public static string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        string result = ProxyCredentialsRegex().Replace(text, "$1***:***@$2");
        result = JsonTokenFieldRegex().Replace(result, "\"$1\": \"<REDACTED>\"");
        result = QueryTokenParamRegex().Replace(result, "$1<REDACTED>");
        result = CookieHeaderRegex().Replace(result, "$1<REDACTED>");
        result = NetscapeCookieLineRegex().Replace(result, "$1\t$2\t<REDACTED>");

        if (!string.IsNullOrWhiteSpace(CurrentUserName) && CurrentUserName.Length >= 2)
        {
            string escaped = Regex.Escape(CurrentUserName);
            result = Regex.Replace(
                result,
                $@"(?i)([A-Za-z]:[\\/]Users[\\/]){escaped}([\\/]|$)",
                "$1<USER>$2");
        }

        return result;
    }

    public static IReadOnlyList<string> RedactArguments(IReadOnlyList<string> args)
    {
        if (args.Count == 0)
        {
            return args;
        }

        var redacted = new string[args.Count];
        bool redactNextPath = false;
        for (int i = 0; i < args.Count; i++)
        {
            string current = args[i];
            if (redactNextPath)
            {
                redacted[i] = "<REDACTED_PATH>";
                redactNextPath = false;
                continue;
            }

            if (string.Equals(current, "--cookies", StringComparison.OrdinalIgnoreCase))
            {
                redacted[i] = current;
                redactNextPath = true;
                continue;
            }

            if (current.StartsWith("--cookies=", StringComparison.OrdinalIgnoreCase))
            {
                redacted[i] = "--cookies=<REDACTED_PATH>";
                continue;
            }

            redacted[i] = Redact(current);
        }

        return redacted;
    }

    [GeneratedRegex(@"(?i)\b([a-z][a-z0-9+.-]*://)[^:/\s@]+:[^@\s]+@([^\s/]+)")]
    private static partial Regex ProxyCredentialsRegex();

    [GeneratedRegex(@"(?i)""(poToken|po_token|integrityToken|integrity_token|access_token|refresh_token|authorization|cookie)""\s*:\s*""[^""]*""")]
    private static partial Regex JsonTokenFieldRegex();

    [GeneratedRegex(@"(?i)([?&](?:po_?token|pot|sap?isid|sid|auth_token|ct0|key)=)[^&\s""']+")]
    private static partial Regex QueryTokenParamRegex();

    [GeneratedRegex(@"(?i)\b((?:__Secure-[13]P(?:APISID|SID|SIDCC)|(?:HS|SS|APIS|SAPIS)ID|LOGIN_INFO|YTSESSION-[^=;\s]+|auth_token|ct0|Cookie\s*:)\s*=?\s*)[^\s;""']+")]
    private static partial Regex CookieHeaderRegex();

    [GeneratedRegex(@"(?m)^([^\t#\r\n]+\t(?:TRUE|FALSE)\t[^\t]+\t(?:TRUE|FALSE)\t\d+\t(?:__Secure-[^\t]+|(?:HS|SS|APIS|SAPIS)?ID|LOGIN_INFO|YTSESSION-[^\t]+|auth_token|ct0)\t).+$")]
    private static partial Regex NetscapeCookieLineRegex();
}
