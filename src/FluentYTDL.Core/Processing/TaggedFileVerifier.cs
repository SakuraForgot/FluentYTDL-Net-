using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Processing;

/// <summary>
/// Decides whether a file with new tags may replace the original. The tag writers' own exit codes are not trusted:
/// the result is read again with ffprobe.
/// </summary>
internal sealed class TaggedFileVerifier(AppPaths paths, ToolchainManager toolchain)
{
    /// <exception cref="InvalidDataException">The downloaded file itself is broken.</exception>
    public Task<ContainerSnapshot> ReadOriginalAsync(string path, CancellationToken ct) =>
        ContainerSnapshot.ReadAsync(path, paths, toolchain, ct);

    /// <summary>A tag or cover that did not arrive only adds a warning; the file is still better than without tags.</summary>
    /// <returns>Why the new file must be thrown away, or null when it is fine.</returns>
    public async Task<string?> FindDamageAsync(
        string originalPath,
        ContainerSnapshot original,
        string candidatePath,
        IReadOnlyDictionary<MediaTag, string> written,
        bool coverWritten,
        List<string> warnings,
        CancellationToken ct)
    {
        ContainerSnapshot candidate;
        try
        {
            candidate = await ContainerSnapshot.ReadAsync(candidatePath, paths, toolchain, ct).ConfigureAwait(false);
            string? damage = ContainerCheck.FindDamage(original, candidate);
            if (damage is not null)
            {
                return damage;
            }

            if (Path.GetExtension(candidatePath).ToLowerInvariant() is ".mp4" or ".m4a" or ".m4v" or ".mov"
                && !Mp4ProtectedAtoms.Read(originalPath).SequenceEqual(Mp4ProtectedAtoms.Read(candidatePath)))
            {
                return "mp4_atoms";
            }
        }
        catch (InvalidDataException ex)
        {
            return ex.Message;
        }

        IReadOnlyList<MediaTag> missing = TagReadback.FindMismatches(written, candidate.Tags);
        if (missing.Count > 0)
        {
            warnings.Add($"tags_not_confirmed:{string.Join(',', missing)}");
        }

        if (coverWritten && candidate.PictureCount == 0)
        {
            warnings.Add("cover_not_confirmed");
        }

        return null;
    }
}
