using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;

namespace FluentYTDL.Core.Planning;

public static class ContainerResolver
{
    public static string? ChooseLosslessMergeContainer(string? videoExt, string? audioExt)
    {
        string v = NormalizeExt(videoExt);
        string a = NormalizeExt(audioExt);
        if (v.Length == 0 || a.Length == 0)
        {
            return null;
        }

        if (v == "webm" && a == "webm")
        {
            return "webm";
        }

        if (v is "mp4" or "m4v" && a is "m4a" or "aac" or "mp4")
        {
            return "mp4";
        }

        return "mkv";
    }

    public static string? ContainerKindToString(ContainerKind kind) => kind switch
    {
        ContainerKind.Auto => null,
        ContainerKind.Mp4 => "mp4",
        ContainerKind.Mkv => "mkv",
        ContainerKind.Webm => "webm",
        ContainerKind.Mov => "mov",
        _ => null,
    };

    public static string MapAudioPresetToExtension(AudioExtractPreset preset) => preset switch
    {
        AudioExtractPreset.BestOriginal => "best",
        AudioExtractPreset.Mp3320 or AudioExtractPreset.Mp3192 or AudioExtractPreset.Mp3V0 => "mp3",
        AudioExtractPreset.Aac256 => "m4a",
        AudioExtractPreset.Flac => "flac",
        AudioExtractPreset.Opus128 => "opus",
        AudioExtractPreset.Wav => "wav",
        _ => "mp3",
    };

    /// <summary>
    /// <c>--audio-format best</c> keeps the source codec; yt-dlp then writes the codec's own
    /// extension (Opus in WebM becomes .opus, Vorbis .ogg, AAC .m4a). Null when unknown (blind).
    /// </summary>
    public static string? MapOriginalAudioExtension(AudioCodecFamily? codec, string? sourceExt) => codec switch
    {
        AudioCodecFamily.Opus => "opus",
        AudioCodecFamily.Vorbis => "ogg",
        AudioCodecFamily.Aac => "m4a",
        AudioCodecFamily.Mp3 => "mp3",
        AudioCodecFamily.Flac => "flac",
        _ => NormalizeExt(sourceExt) is { Length: > 0 } e && e != "webm" ? e : null,
    };

    public static ContainerResolution Resolve(
        bool audioOnly,
        ContainerKind userContainer,
        string? videoExt,
        string? audioExt,
        bool embedSubtitles,
        int subtitleLangCount,
        int audioTrackCount,
        bool audioMultistreamsRequested,
        AudioExtractPreset audioExtractPreset,
        bool embedStyledSubtitles = false,
        AudioCodecFamily? audioCodec = null)
    {
        if (audioOnly)
        {
            string? audioExtResolved = audioExtractPreset == AudioExtractPreset.BestOriginal
                ? MapOriginalAudioExtension(audioCodec, audioExt)
                : MapAudioPresetToExtension(audioExtractPreset);
            return new ContainerResolution(
                RequestedContainer: audioExtResolved,
                ResolvedContainer: null,
                ResolvedAudioFormat: audioExtResolved,
                ResolvedExtension: audioExtResolved,
                Overridden: false,
                ReasonCode: null,
                NeedsAudioMultistreams: false);
        }

        string? requested = ContainerKindToString(userContainer);
        string? naive = ChooseLosslessMergeContainer(videoExt, audioExt);
        string? candidate = requested ?? naive;
        bool needsMulti = audioTrackCount > 1 || audioMultistreamsRequested;

        (string? finalContainer, string? reason) = ResolveVideoLadder(
            candidate,
            videoExt,
            audioExt,
            embedSubtitles,
            subtitleLangCount,
            needsMulti,
            embedStyledSubtitles);

        bool overridden = requested is not null
            && !string.Equals(finalContainer, requested, StringComparison.OrdinalIgnoreCase)
            && reason is not null;

        return new ContainerResolution(
            RequestedContainer: requested,
            ResolvedContainer: finalContainer,
            ResolvedAudioFormat: null,
            ResolvedExtension: finalContainer,
            Overridden: overridden,
            ReasonCode: reason,
            NeedsAudioMultistreams: needsMulti);
    }

    public static IReadOnlyList<PlanDiagnostic> CheckCodecCompatWarnings(
        string? resolvedContainer,
        VideoCodecFamily? vcodec,
        AudioCodecFamily? acodec)
    {
        List<PlanDiagnostic> list = [];
        if (string.IsNullOrEmpty(resolvedContainer))
        {
            return list;
        }

        string c = resolvedContainer.ToLowerInvariant();
        if (c == "mp4")
        {
            if (vcodec is VideoCodecFamily.Vp9 or VideoCodecFamily.Av1)
            {
                list.Add(new PlanDiagnostic(
                    Code: "codec_mp4_vp9_av1_compat",
                    Severity: PlanDiagnosticSeverity.Warning,
                    Parameters: new Dictionary<string, string>
                    {
                        ["codec"] = vcodec.ToString()!.ToLowerInvariant(),
                        ["container"] = "mp4",
                    },
                    SuggestedActionCode: "switch_container_mkv"));
            }

            if (acodec == AudioCodecFamily.Opus)
            {
                list.Add(new PlanDiagnostic(
                    Code: "codec_mp4_opus_compat",
                    Severity: PlanDiagnosticSeverity.Warning,
                    Parameters: new Dictionary<string, string>
                    {
                        ["container"] = "mp4",
                    },
                    SuggestedActionCode: "switch_container_mkv"));
            }
        }
        else if (c == "webm")
        {
            if (vcodec is VideoCodecFamily.Avc1 or VideoCodecFamily.Hevc)
            {
                list.Add(new PlanDiagnostic(
                    Code: "codec_webm_h26x_incompatible",
                    Severity: PlanDiagnosticSeverity.Warning,
                    Parameters: new Dictionary<string, string>
                    {
                        ["codec"] = vcodec.ToString()!.ToLowerInvariant(),
                        ["container"] = "webm",
                    },
                    SuggestedActionCode: "switch_container_mkv"));
            }

            if (acodec == AudioCodecFamily.Aac)
            {
                list.Add(new PlanDiagnostic(
                    Code: "codec_webm_aac_incompatible",
                    Severity: PlanDiagnosticSeverity.Warning,
                    Parameters: new Dictionary<string, string>
                    {
                        ["container"] = "webm",
                    },
                    SuggestedActionCode: "switch_container_mkv"));
            }
        }

        return list;
    }

    private static (string? Container, string? Reason) ResolveVideoLadder(
        string? candidate,
        string? videoExt,
        string? audioExt,
        bool embedSubtitles,
        int subtitleLangCount,
        bool needsMulti,
        bool embedStyledSubtitles)
    {
        if (needsMulti && IsUpgradableToMkv(candidate))
        {
            return ("mkv", "audio_multistream");
        }

        // MP4/MOV can only carry mov_text, which drops ASS styling; WebM carries WebVTT only.
        if (embedStyledSubtitles && (candidate is null || candidate.ToLowerInvariant() is "mp4" or "webm" or "mov"))
        {
            return ("mkv", "subtitle_ass_styling");
        }

        if (embedSubtitles && subtitleLangCount > 1 && IsUpgradableToMkv(candidate))
        {
            return ("mkv", "subtitle_multi_lang");
        }

        if (embedSubtitles && string.Equals(candidate, "webm", StringComparison.OrdinalIgnoreCase))
        {
            return ("mkv", "subtitle_webm_incompatible");
        }

        if (embedSubtitles && candidate is null)
        {
            return ("mkv", "subtitle_container_unset");
        }

        if (candidate is null)
        {
            if (NormalizeExt(videoExt).Length > 0 || NormalizeExt(audioExt).Length > 0)
            {
                return ("mkv", null);
            }

            return (null, null);
        }

        return (candidate, null);
    }

    private static bool IsUpgradableToMkv(string? candidate) =>
        candidate is null || candidate.ToLowerInvariant() is "mp4" or "webm";

    private static string NormalizeExt(string? ext) =>
        (ext ?? string.Empty).Trim().ToLowerInvariant();
}
