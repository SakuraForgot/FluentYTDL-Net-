using System.Globalization;
using FluentYTDL.Core.Download;

namespace FluentYTDL.Core.Processing;

/// <summary>Writes tags and the cover into audio-only files (MP3, FLAC, Opus, ...) with ATL.</summary>
internal sealed class AudioTagWriter(TaggedFileVerifier verifier)
{
    // By default ATL splits every text at ";", which cuts descriptions apart. No real text contains this one.
    internal const char ValueSeparator = '\u001F';

    static AudioTagWriter() => ATL.Settings.DisplayValueSeparator = ValueSeparator;

    public async Task<StagedArtifactCandidate> WriteAsync(
        StagedArtifactCandidate primary,
        string? coverPath,
        MediaMetadataPayload meta,
        StagingTransaction staging,
        List<string> warnings,
        CancellationToken ct)
    {
        byte[]? cover = File.Exists(coverPath) ? await File.ReadAllBytesAsync(coverPath, ct).ConfigureAwait(false) : null;
        if (cover is { Length: < PostProcessor.MinValidCoverBytes })
        {
            cover = null;
        }

        if (meta.Tags.Count == 0 && cover is null)
        {
            return primary;
        }

        ContainerSnapshot original = await verifier.ReadOriginalAsync(primary.StagedPath, ct).ConfigureAwait(false);
        // ATL changes a file in place, so it only ever gets a copy.
        string candidateOut = Path.Combine(staging.WorkDir, $"atl_out{primary.TargetExtension}");
        try
        {
            File.Copy(primary.StagedPath, candidateOut, overwrite: true);
            if (!await Task.Run(() => Save(candidateOut, meta.Tags, cover), ct).ConfigureAwait(false))
            {
                warnings.Add("atl_save_returned_false");
                return primary;
            }

            string? damage = await verifier.FindDamageAsync(primary.StagedPath, original, candidateOut, meta.Tags, cover is not null, warnings, ct).ConfigureAwait(false);
            if (damage is not null)
            {
                warnings.Add($"atl_verification_failed_kept_original:{damage}");
                return primary;
            }

            File.Move(candidateOut, primary.StagedPath, overwrite: true);
            return primary with { SizeBytes = new FileInfo(primary.StagedPath).Length };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            warnings.Add($"atl_tag_failed:{ex.Message}");
            return primary;
        }
        finally
        {
            try { File.Delete(candidateOut); } catch { /* the staging folder is removed anyway */ }
        }
    }

    internal static bool Save(string path, IReadOnlyDictionary<MediaTag, string> tags, byte[]? cover)
    {
        bool usesId3 = Path.GetExtension(path).ToLowerInvariant() is ".mp3" or ".aac" or ".wav";
        var track = new ATL.Track(path);
        if (path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) && track.Remove())
        {
            // ATL only adds ID3, which can hold a cover, to a WAV without the short note FFmpeg leaves in it.
            track = new ATL.Track(path);
        }

        foreach ((MediaTag tag, string value) in tags)
        {
            switch (tag)
            {
                case MediaTag.Title: track.Title = value; break;
                case MediaTag.Artist: track.Artist = value; break;
                case MediaTag.AlbumArtist: track.AlbumArtist = value; break;
                case MediaTag.Album: track.Album = value; break;
                case MediaTag.Year: track.Year = int.Parse(value, CultureInfo.InvariantCulture); break;
                case MediaTag.Comment: track.Comment = value; break;
                // ATL would use the ID3 field for subtitles.
                case MediaTag.Description when !usesId3: track.Description = value; break;
                case MediaTag.Genre: track.Genre = value; break;
                case MediaTag.Composer: track.Composer = value; break;
                case MediaTag.Copyright: track.Copyright = value; break;
                case MediaTag.TrackNumber: track.TrackNumber = int.Parse(value, CultureInfo.InvariantCulture); break;
                case MediaTag.DiscNumber: track.DiscNumber = int.Parse(value, CultureInfo.InvariantCulture); break;
                default: track.AdditionalFields[MediaTagNames.Own(tag)] = value; break;
            }
        }

        if (cover is not null)
        {
            track.EmbeddedPictures.Clear();
            track.EmbeddedPictures.Add(ATL.PictureInfo.fromBinaryData(cover, ATL.PictureInfo.PIC_TYPE.Front));
        }

        return track.Save();
    }
}
