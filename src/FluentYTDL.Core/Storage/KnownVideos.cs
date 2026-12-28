using System.Text.Json;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Serialization;
using Microsoft.Data.Sqlite;

namespace FluentYTDL.Core.Storage;

/// <summary>
/// Tells which videos were downloaded before or are on their way, so that a list read again only adds new ones.
/// The task list is the memory: a task removed from it is forgotten, a file deleted from disk is not.
/// </summary>
public sealed class KnownVideos(SqliteDatabase db)
{
    // Failed and cancelled tasks do not count: the user still has no file.
    private const string CountedStatuses = "'completed','queued','extracting','downloading','postprocessing','paused'";
    private const int ChunkSize = 200;

    /// <returns>The normalized links that have a task for the whole video in this delivery mode.</returns>
    public async Task<IReadOnlySet<string>> FindAsync(
        IReadOnlyCollection<ParsedUrlTarget> videos,
        DeliveryMode mode,
        CancellationToken ct = default)
    {
        HashSet<string> known = [];
        await using SqliteConnection conn = await db.OpenConnectionAsync(ct).ConfigureAwait(false);
        foreach (ParsedUrlTarget[] chunk in videos.Chunk(ChunkSize))
        {
            // YouTube links differ in many ways, so the video id decides where there is one.
            ILookup<string, string> links = chunk.ToLookup(KeyOf, v => v.NormalizedUrl);
            await using SqliteCommand cmd = conn.CreateCommand();
            string names = string.Join(',', links.Select((key, i) =>
            {
                cmd.Parameters.AddWithValue($"$k{i}", key.Key);
                return $"$k{i}";
            }));
            cmd.CommandText = $"""
                SELECT COALESCE(video_id, normalized_url), effective_intent_json FROM tasks
                WHERE COALESCE(video_id, normalized_url) IN ({names}) AND status IN ({CountedStatuses});
                """;
            await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                if (IsWholeVideo(reader.GetString(1), mode))
                {
                    known.UnionWith(links[reader.GetString(0)]);
                }
            }
        }

        return known;
    }

    private static string KeyOf(ParsedUrlTarget video) => video.VideoId ?? video.NormalizedUrl;

    private static bool IsWholeVideo(string intentJson, DeliveryMode mode)
    {
        try
        {
            return JsonSerializer.Deserialize(intentJson, AppJsonContext.Default.EffectiveIntent) is { } intent
                && intent.DeliveryMode == mode
                && intent.ClipSection is not ClipSectionExplicit;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            // Tasks taken over from the old version say nothing about what was downloaded; it was nearly always the video.
            return mode == DeliveryMode.VideoWithAudio;
        }
    }
}
