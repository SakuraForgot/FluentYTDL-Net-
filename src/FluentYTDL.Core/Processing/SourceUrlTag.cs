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

        string page = uri.GetLeftPart(UriPartial.Path);
        string? videoParameter = uri.Query.TrimStart('?').Split('&')
            .FirstOrDefault(p => p.StartsWith("v=", StringComparison.Ordinal));
        return videoParameter is null ? page : $"{page}?{videoParameter}";
    }
}
