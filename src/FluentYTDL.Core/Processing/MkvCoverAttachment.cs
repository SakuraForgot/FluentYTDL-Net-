using FluentYTDL.Core.Media;

namespace FluentYTDL.Core.Processing;

/// <summary>
/// Builds the FFmpeg arguments that attach a cover to an MKV. The type comes from the image content,
/// because the file extension can be wrong. The attachment name is fixed, because FFmpeg otherwise
/// stores the full local path of the image in the video.
/// </summary>
public static class MkvCoverAttachment
{
    private const int HeaderBytes = 12;

    public static IReadOnlyList<string> BuildArguments(string coverPath)
    {
        (string extension, string mimeType) = Detect(coverPath);
        return
        [
            "-attach", coverPath,
            "-metadata:s:t", $"mimetype={mimeType}",
            "-metadata:s:t", $"filename=cover.{extension}",
        ];
    }

    private static (string Extension, string MimeType) Detect(string imagePath)
    {
        Span<byte> header = stackalloc byte[HeaderBytes];
        using FileStream stream = File.OpenRead(imagePath);
        int read = stream.ReadAtLeast(header, HeaderBytes, throwOnEndOfStream: false);
        ThumbnailProber.TryDetectImageMagic(header[..read], out string ext);
        return ext switch
        {
            "png" => ("png", "image/png"),
            "webp" => ("webp", "image/webp"),
            _ => ("jpg", "image/jpeg"),
        };
    }
}
