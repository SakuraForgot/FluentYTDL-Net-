using System.Text.RegularExpressions;

namespace FluentYTDL.Core.Observability;

/// <summary>
/// Scrubs secrets (Google/YouTube/X cookies, POT/integrity tokens, passwords) and personal data
/// (user profile names, email addresses, the public IP inside video links)
/// before writing logs, CLI previews, diagnosis tails, or bug-report bundles.
/// </summary>
public static partial class SensitiveDataRedactor
{
    private const string SecretFieldNames =
        "poToken|po_token|integrityToken|integrity_token|access_token|refresh_token|authorization|cookie";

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

        result = AuthorizationHeaderRegex().Replace(result, "$1<REDACTED>");
        result = CredentialFlagRegex().Replace(result, "$1<REDACTED>");
        result = IpParamRegex().Replace(result, "$1<IP>");
        result = EmailRegex().Replace(result, "<EMAIL>");
        result = UserFolderRegex().Replace(result, "$1<USER>");

        return result;
    }

    public static bool IsSecretField(string name) => SecretFieldNameRegex().IsMatch(name);

    public static IReadOnlyList<string> RedactArguments(IReadOnlyList<string> args)
    {
        if (args.Count == 0)
        {
            return args;
        }

        var redacted = new string[args.Count];
        string? nextValue = null;
        for (int i = 0; i < args.Count; i++)
        {
            string current = args[i];
            if (nextValue is not null)
            {
                redacted[i] = nextValue;
                nextValue = null;
                continue;
            }

            if (string.Equals(current, "--cookies", StringComparison.OrdinalIgnoreCase))
            {
                redacted[i] = current;
                nextValue = "<REDACTED_PATH>";
                continue;
            }

            if (CredentialFlagNameRegex().IsMatch(current))
            {
                redacted[i] = current;
                nextValue = "<REDACTED>";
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

    private const string CredentialFlags =
        "(?:--(?:username|password|video-password|ap-username|ap-password|twofactor|client-certificate-password)|-[up])";

    /// <summary>Any profile name, not only the signed-in one: the folder often differs from the account name.</summary>
    [GeneratedRegex(@"(?i)([a-z]:[\\/]+Users[\\/]+)(?!(?:Public|Default|All Users)(?:[\\/]|$))(?:[^\\/""<>|:*?\r\n]{1,64}(?=[\\/])|[^\\/\s""'<>|:*?,;)\]]+)")]
    private static partial Regex UserFolderRegex();

    [GeneratedRegex(@"(?i)\b[a-z0-9._%+-]+@[a-z0-9-]+(?:\.[a-z0-9-]+)*\.[a-z]{2,}\b")]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"(?i)((?:[?&/]|%3F|%26|%2F)ip(?:[=/]|%3D|%2F))(?:\d{1,3}(?:\.\d{1,3}){3}|[0-9a-f]{0,4}(?:(?::|%3A)[0-9a-f]{0,4}){2,7})")]
    private static partial Regex IpParamRegex();

    [GeneratedRegex(@"(?i)\b(Authorization\s*:\s*)(?:(?:Bearer|Basic)\s+)?[^\s""']+")]
    private static partial Regex AuthorizationHeaderRegex();

    [GeneratedRegex(@"(?<!\S)(" + CredentialFlags + @"(?:\s+|=))(?:""[^""]*""|'[^']*'|\S+)")]
    private static partial Regex CredentialFlagRegex();

    [GeneratedRegex("^" + CredentialFlags + "$")]
    private static partial Regex CredentialFlagNameRegex();

    [GeneratedRegex("(?i)^(?:" + SecretFieldNames + ")$")]
    private static partial Regex SecretFieldNameRegex();

    [GeneratedRegex(@"(?i)\b([a-z][a-z0-9+.-]*://)[^:/\s@]+:[^@\s]+@([^\s/]+)")]
    private static partial Regex ProxyCredentialsRegex();

    [GeneratedRegex(@"(?i)""(" + SecretFieldNames + @")""\s*:\s*""[^""]*""")]
    private static partial Regex JsonTokenFieldRegex();

    [GeneratedRegex(@"(?i)([?&](?:po_?token|pot|sap?isid|sid|auth_token|ct0|key)=)[^&\s""']+")]
    private static partial Regex QueryTokenParamRegex();

    [GeneratedRegex(@"(?i)\b((?:__Secure-[13]P(?:APISID|SID|SIDCC)|(?:HS|SS|APIS|SAPIS)ID|LOGIN_INFO|YTSESSION-[^=;\s]+|auth_token|ct0|Cookie\s*:)\s*=?\s*)[^\s;""']+")]
    private static partial Regex CookieHeaderRegex();

    [GeneratedRegex(@"(?m)^([^\t#\r\n]+\t(?:TRUE|FALSE)\t[^\t]+\t(?:TRUE|FALSE)\t\d+\t(?:__Secure-[^\t]+|(?:HS|SS|APIS|SAPIS)?ID|LOGIN_INFO|YTSESSION-[^\t]+|auth_token|ct0)\t).+$")]
    private static partial Regex NetscapeCookieLineRegex();
}
