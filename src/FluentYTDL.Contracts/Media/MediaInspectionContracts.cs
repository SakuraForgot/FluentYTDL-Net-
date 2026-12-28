namespace FluentYTDL.Contracts.Media;

public sealed record MediaStreamInspectionRecord(
    int Index,
    string CodecType,
    string CodecName,
    string? Profile,
    int? Width,
    int? Height,
    int? EffectiveShortEdge,
    string? PixelFormat,
    string? ColorSpace,
    string? ColorTransfer,
    string? ColorPrimaries,
    int? SampleRate,
    int? Channels,
    string? Language,
    bool AttachedPic,
    double? FrameRate = null,
    int? BitDepth = null,
    int? DolbyVisionProfile = null,
    int? MaxLuminanceNits = null);

public sealed record MediaInspectionReport(
    string FilePath,
    string ContainerFormat,
    long FileSizeBytes,
    double DurationSeconds,
    long? BitRate,
    int StreamCount,
    int ChapterCount,
    int EmbeddedPictureCount,
    IReadOnlyList<MediaStreamInspectionRecord> Streams,
    IReadOnlyDictionary<string, string> Tags,
    IReadOnlyList<string> Conflicts,
    bool BudgetExceededWarning,
    DateTimeOffset InspectedAtUtc);
