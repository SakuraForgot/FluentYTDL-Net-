using System.Text.Json.Serialization;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;

namespace FluentYTDL.Contracts.Ipc;

// Messages for turning pasted links into one download item per video before anything is queued.

[JsonConverter(typeof(JsonStringEnumConverter<ListExpandDecision>))]
public enum ListExpandDecision
{
    /// <summary>Queue the items now.</summary>
    [JsonStringEnumMemberName("enqueue")]
    Enqueue,

    /// <summary>More videos than the user's threshold: ask before queueing the items.</summary>
    [JsonStringEnumMemberName("confirm")]
    Confirm,

    /// <summary>The user wants to choose from the list first.</summary>
    [JsonStringEnumMemberName("pick")]
    Pick
}

/// <param name="DeliveryMode">Only videos already downloaded in this way are skipped.</param>
/// <param name="ForPicking">Always expand and answer <see cref="ListExpandDecision.Pick"/>, whatever the policy.</param>
public sealed record ExpandForDownloadRequest(
    IReadOnlyList<ParsedUrlTarget> Targets,
    bool ForPicking = false,
    DeliveryMode DeliveryMode = DeliveryMode.VideoWithAudio);

/// <param name="Items">One entry per video. Empty for a single list the user wants to open and pick from.</param>
/// <param name="SkippedCount">Videos of a list left out because they were downloaded before or are on their way.</param>
/// <param name="Truncated">True when videos were left out because of <paramref name="MaxItems"/>.</param>
public sealed record ExpandForDownloadResponse(
    ListExpandDecision Decision,
    IReadOnlyList<EnqueueBatchItem> Items,
    bool Truncated,
    int MaxItems,
    int SkippedCount = 0);

public sealed record FindKnownVideosRequest(
    IReadOnlyList<string> Urls,
    DeliveryMode DeliveryMode);

/// <param name="Urls">The links from the request that were downloaded before or are on their way.</param>
/// <param name="Deselect">The user wants them left out unless picked by hand.</param>
public sealed record FindKnownVideosResponse(
    IReadOnlyList<string> Urls,
    bool Deselect);
