namespace FluentYTDL.Core.Processing;

/// <summary>Writes tags and the cover into audio-only files (MP3, FLAC, Opus, ...) with ATL.</summary>
internal static class AudioTagWriter
{
    public static async Task WriteAsync(
        string audioPath,
        string? coverPath,
        MediaMetadataPayload meta,
        List<string> warnings,
        CancellationToken ct)
    {
        try
        {
            byte[]? coverBytes = !string.IsNullOrWhiteSpace(coverPath) && File.Exists(coverPath)
                ? await File.ReadAllBytesAsync(coverPath, ct).ConfigureAwait(false)
                : null;

            await Task.Run(() =>
            {
                var track = new ATL.Track(audioPath);
                if (!string.IsNullOrWhiteSpace(meta.Title)) track.Title = meta.Title;
                if (!string.IsNullOrWhiteSpace(meta.Artist)) track.Artist = meta.Artist;
                if (!string.IsNullOrWhiteSpace(meta.AlbumArtist ?? meta.Artist)) track.AlbumArtist = (meta.AlbumArtist ?? meta.Artist)!;
                if (!string.IsNullOrWhiteSpace(meta.Album)) track.Album = meta.Album;
                if (!string.IsNullOrWhiteSpace(meta.Description)) track.Description = meta.Description;
                if (!string.IsNullOrWhiteSpace(meta.SourceUrl))
                {
                    track.AdditionalFields["FLUENTYTDL_SOURCE_URL"] = meta.SourceUrl;
                }

                if (!string.IsNullOrWhiteSpace(meta.VideoId))
                {
                    track.AdditionalFields["FLUENTYTDL_VIDEO_ID"] = meta.VideoId;
                }

                if (coverBytes is { Length: >= PostProcessor.MinValidCoverBytes })
                {
                    track.EmbeddedPictures.Clear();
                    track.EmbeddedPictures.Add(ATL.PictureInfo.fromBinaryData(coverBytes, ATL.PictureInfo.PIC_TYPE.Front));
                }

                if (!track.Save())
                {
                    warnings.Add("atl_save_returned_false");
                }
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            warnings.Add($"atl_tag_failed:{ex.Message}");
        }
    }
}
