using FluentYTDL.Contracts.Ipc;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Core.Routing;

namespace FluentYTDL.Core.Download;

/// <summary>
/// Turns pasted links into one download item per video, and decides whether those items can be queued
/// straight away or the user has to be asked first.
/// </summary>
public static class DownloadListExpander
{
    /// <summary>Reads at most <paramref name="maxEntries"/> entries of one playlist, channel or search, in order.</summary>
    public delegate Task ListReader(
        ParsedUrlTarget target, int maxEntries, Func<MediaSummary, Task> onEntry, CancellationToken ct);

    /// <summary>Which of these videos were downloaded before or are on their way.</summary>
    public delegate Task<IReadOnlySet<string>> KnownVideoFinder(IReadOnlyCollection<ParsedUrlTarget> videos, CancellationToken ct);

    /// <param name="findKnown">Set when videos of a list that were downloaded before are to be skipped. A link to a single video never is.</param>
    public static async Task<ExpandForDownloadResponse> ExpandAsync(
        ExpandForDownloadRequest request,
        BlindPlaylistExpandSettings settings,
        ListReader readList,
        KnownVideoFinder? findKnown = null,
        CancellationToken ct = default)
    {
        List<ParsedUrlTarget> targets = [.. request.Targets.Where(t => t.Accepted)];
        bool wantsToPick = request.ForPicking || settings.Policy == BlindPlaylistExpandPolicy.AlwaysInspectList;

        // A single list opens in the list page, which reads it itself.
        if (wantsToPick && !request.ForPicking && targets.Count == 1 && IsList(targets[0]))
        {
            return new ExpandForDownloadResponse(ListExpandDecision.Pick, [], Truncated: false, settings.HardMaxItems);
        }

        List<EnqueueBatchItem> items = [];
        HashSet<string> seen = [.. targets.Where(t => !IsList(t)).Select(KeyOf)];
        int listBudget = Math.Max(0, settings.HardMaxItems - seen.Count);
        int listItemCount = 0;
        bool hasList = false;
        bool truncated = false;

        foreach (ParsedUrlTarget target in targets)
        {
            if (!IsList(target))
            {
                items.Add(new EnqueueBatchItem(target));
                continue;
            }

            hasList = true;
            if (listItemCount >= listBudget)
            {
                truncated = true;
                continue;
            }

            truncated |= await ReadListAsync(target).ConfigureAwait(false);
        }

        int skipped = 0;
        if (findKnown is not null && hasList && !wantsToPick)
        {
            IReadOnlySet<string> known = await findKnown([.. items.Where(i => i.Summary is not null).Select(i => i.Target)], ct).ConfigureAwait(false);
            skipped = items.RemoveAll(i => i.Summary is not null && known.Contains(i.Target.NormalizedUrl));
            listItemCount -= skipped;
        }

        ListExpandDecision decision =
            hasList && wantsToPick ? ListExpandDecision.Pick
            : settings.Policy == BlindPlaylistExpandPolicy.AutoWithinThreshold && listItemCount > settings.AutoThreshold
                ? ListExpandDecision.Confirm
                : ListExpandDecision.Enqueue;
        return new ExpandForDownloadResponse(decision, items, truncated, settings.HardMaxItems, skipped);

        // Returns true when the list holds more videos than may still be added.
        async Task<bool> ReadListAsync(ParsedUrlTarget list)
        {
            int remaining = listBudget - listItemCount;
            int read = 0;

            // One extra entry tells a list that just fits from one that does not. The limit goes to the reader
            // because yt-dlp reads a whole channel, which can take minutes, before it reports the first video.
            await readList(list, remaining + 1, OnEntry, ct).ConfigureAwait(false);
            return read > remaining;

            Task OnEntry(MediaSummary summary)
            {
                read++;
                ParsedUrlTarget video = UrlTargetParser.ParseSingle(summary.CanonicalUrl);
                if (listItemCount < listBudget && video.Accepted && !IsList(video) && seen.Add(KeyOf(video)))
                {
                    listItemCount++;
                    items.Add(new EnqueueBatchItem(video, Summary: summary));
                }

                return Task.CompletedTask;
            }
        }
    }

    private static bool IsList(ParsedUrlTarget target) => target.TargetKind
        is UrlTargetKind.YtPlaylist
        or UrlTargetKind.YtChannel
        or UrlTargetKind.YtCustomPath
        or UrlTargetKind.YtSearch;

    private static string KeyOf(ParsedUrlTarget target) => target.VideoId ?? target.NormalizedUrl;
}
