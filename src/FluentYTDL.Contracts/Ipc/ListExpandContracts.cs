using System.Text.Json.Serialization;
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

/// <param name="ForPicking">Always expand and answer <see cref="ListExpandDecision.Pick"/>, whatever the policy.</param>
public sealed record ExpandForDownloadRequest(
    IReadOnlyList<ParsedUrlTarget> Targets,
    bool ForPicking = false);

/// <param name="Items">One entry per video. Empty for a single list the user wants to open and pick from.</param>
/// <param name="Truncated">True when videos were left out because of <paramref name="MaxItems"/>.</param>
public sealed record ExpandForDownloadResponse(
    ListExpandDecision Decision,
    IReadOnlyList<EnqueueBatchItem> Items,
    bool Truncated,
    int MaxItems);
