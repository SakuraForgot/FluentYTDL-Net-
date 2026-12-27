using System.Text.Json.Serialization;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Settings;

namespace FluentYTDL.Contracts.Diagnostics;

[JsonConverter(typeof(JsonStringEnumConverter<DiagnosticLevelKind>))]
public enum DiagnosticLevelKind
{
    [JsonStringEnumMemberName("error")]
    Error,

    [JsonStringEnumMemberName("warning")]
    Warning,
}

[JsonConverter(typeof(JsonStringEnumConverter<DiagnosticSeverityKind>))]
public enum DiagnosticSeverityKind
{
    [JsonStringEnumMemberName("fatal")]
    Fatal,

    [JsonStringEnumMemberName("recoverable")]
    Recoverable,

    [JsonStringEnumMemberName("warning")]
    Warning,
}

[JsonConverter(typeof(JsonStringEnumConverter<RetryPolicyKind>))]
public enum RetryPolicyKind
{
    [JsonStringEnumMemberName("never")]
    Never,

    [JsonStringEnumMemberName("immediate")]
    Immediate,

    [JsonStringEnumMemberName("backoff")]
    Backoff,

    [JsonStringEnumMemberName("after_fix")]
    AfterFix,
}

public sealed record RetryPolicyInfo(
    RetryPolicyKind Policy,
    int MaxAttempts,
    int BaseSeconds);

public sealed record DiagnosticEventRecord(
    string Code,
    DiagnosticLevelKind Level,
    string Component,
    string RawLine,
    int LineNumber,
    int Priority);

/// <summary>Why one of several tried routes failed.</summary>
public sealed record RouteFailure(RouteIdentityKind Identity, YtDlpChannelKind Core, string Code);

/// <param name="RouteFailures">The reason of each route, when more than one was tried.</param>
public sealed record DiagnosisResult(
    string Code,
    string Category,
    DiagnosticSeverityKind Severity,
    string Component,
    string? FixActionCode,
    RetryPolicyInfo Retry,
    int ExitCode,
    string Phase,
    int RulesVersion,
    string? OverrideTitle,
    string? OverrideMessage,
    IReadOnlyList<string> ExtraNoteCodes,
    IReadOnlyList<DiagnosticEventRecord> Events,
    string RawTail,
    IReadOnlyList<RouteFailure>? RouteFailures = null);

[JsonConverter(typeof(JsonStringEnumConverter<TraceLogLevel>))]
public enum TraceLogLevel
{
    [JsonStringEnumMemberName("trace")]
    Trace,

    [JsonStringEnumMemberName("debug")]
    Debug,

    [JsonStringEnumMemberName("info")]
    Info,

    [JsonStringEnumMemberName("warning")]
    Warning,

    [JsonStringEnumMemberName("error")]
    Error,
}

public sealed record TraceLogEntry(
    long Seq,
    DateTimeOffset TimestampUtc,
    TraceLogLevel Level,
    string SessionId,
    string? FlowId,
    string? TaskId,
    string? RunId,
    string? AttemptId,
    string Category,
    string Message);
