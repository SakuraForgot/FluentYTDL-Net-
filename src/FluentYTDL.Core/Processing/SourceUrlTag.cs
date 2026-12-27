namespace FluentYTDL.Core.Processing;

/// <summary>
/// Reduces the source link written into media files to what identifies the video, dropping the user's
/// playlist id and share tracking codes.
/// </summary>
public static class SourceUrlTag
{
    public static string? Clean(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https"))
        {
            return url;
        }

        // Links to the media itself expire, and a link with a login in it is private.
        if (uri.UserInfo.Length > 0
            || uri.Host.EndsWith("googlevideo.com", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith("akamaized.net", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string page = uri.GetLeftPart(UriPartial.Path);
        string? videoParameter = uri.Query.TrimStart('?').Split('&')
            .FirstOrDefault(p => p.StartsWith("v=", StringComparison.Ordinal));
        return videoParameter is null ? page : $"{page}?{videoParameter}";
    }
}
