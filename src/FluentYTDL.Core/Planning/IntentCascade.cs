using FluentYTDL.Contracts.Planning;

namespace FluentYTDL.Core.Planning;

public static class IntentCascade
{
    public static EffectiveIntent Collapse(
        GlobalDefaultsConfig global,
        IntentLayer? preset = null,
        IntentLayer? batch = null,
        IntentLayer? item = null)
    {
        ArgumentNullException.ThrowIfNull(global);

        DeliveryMode mode = global.DeliveryMode;
        VideoSelectionOverride video = EnsureRootNonInherit(global.Video, new VideoSelectionAuto());
        AudioSelectionOverride audio = EnsureRootNonInherit(
            global.Audio,
            new AudioSelectionAuto(AudioSelectionStrategy.OriginalFirst, ["zh-Hans", "en"]));
        SubtitleSelectionOverride subtitles = EnsureRootNonInherit<SubtitleSelectionOverride>(
            global.Subtitles,
            new SubtitleSelectionDisabled());
        CoverSelectionOverride cover = EnsureRootNonInherit(
            global.Cover,
            new CoverSelectionAuto());
        ClipSectionOverride clip = new ClipSectionDisabled();
        ContainerKind container = global.PreferredContainer;
        AudioExtractPreset audioExtract = global.AudioExtractPreset;
        string outputDir = global.OutputDirectory;
        string filenameTemplate = global.FilenameTemplate;
        int? rateLimit = global.RateLimitKiBps;
        int? minFloor = global.MinAcceptableNominalTier;
        bool embedMetadata = global.EmbedMetadata;
        bool embedChapters = global.EmbedChapters;
        bool loudnorm = global.LoudnessNormalize;

        foreach (IntentLayer? layer in (IntentLayer?[])[preset, batch, item])
        {
            if (layer is null)
            {
                continue;
            }

            if (layer.DeliveryMode is DeliveryModeExplicit dm)
            {
                mode = dm.Mode;
            }

            if (layer.Video is not VideoSelectionInherit)
            {
                video = layer.Video;
            }

            if (layer.Audio is not AudioSelectionInherit)
            {
                audio = layer.Audio;
            }

            if (layer.Subtitles is not SubtitleSelectionInherit)
            {
                subtitles = layer.Subtitles;
            }

            if (layer.Cover is not CoverSelectionInherit)
            {
                cover = layer.Cover;
            }

            if (layer.ClipSection is not ClipSectionInherit)
            {
                clip = layer.ClipSection;
            }

            if (layer.PreferredContainer is ContainerExplicit ce)
            {
                container = ce.Value;
            }

            if (layer.AudioExtract is AudioExtractExplicit ae)
            {
                audioExtract = ae.Preset;
            }

            // An empty output directory or filename template is not a valid yt-dlp target, so
            // "disabled" cannot apply here; it falls back to the inherited value.
            outputDir = layer.OutputDirectory switch
            {
                StringSettingExplicit se when !string.IsNullOrWhiteSpace(se.Value) => se.Value,
                _ => outputDir,
            };

            // An empty output directory or filename template is not a valid yt-dlp target, so
            // "disabled" cannot apply here; it falls back to the inherited value.
            filenameTemplate = layer.FilenameTemplate switch
            {
                StringSettingExplicit fe when !string.IsNullOrWhiteSpace(fe.Value) => fe.Value,
                _ => filenameTemplate,
            };

            rateLimit = layer.RateLimitKiBps switch
            {
                IntSettingDisabled => null,
                IntSettingExplicit ie => ie.Value,
                _ => rateLimit,
            };

            minFloor = layer.MinAcceptableNominalTier switch
            {
                IntSettingDisabled => null,
                IntSettingExplicit me => me.Value,
                _ => minFloor,
            };

            embedMetadata = layer.EmbedMetadata switch
            {
                BoolSettingDisabled => false,
                BoolSettingExplicit be => be.Value,
                _ => embedMetadata,
            };

            embedChapters = layer.EmbedChapters switch
            {
                BoolSettingDisabled => false,
                BoolSettingExplicit ce2 => ce2.Value,
                _ => embedChapters,
            };

            loudnorm = layer.LoudnessNormalize switch
            {
                BoolSettingDisabled => false,
                BoolSettingExplicit le => le.Value,
                _ => loudnorm,
            };
        }

        return new EffectiveIntent(
            DeliveryMode: mode,
            Video: video,
            Audio: audio,
            Subtitles: subtitles,
            Cover: cover,
            ClipSection: clip,
            PreferredContainer: container,
            AudioExtractPreset: audioExtract,
            OutputDirectory: outputDir,
            FilenameTemplate: filenameTemplate,
            RateLimitKiBps: rateLimit,
            MinAcceptableNominalTier: minFloor,
            EmbedMetadata: embedMetadata,
            EmbedChapters: embedChapters,
            LoudnessNormalize: loudnorm);
    }

    private static T EnsureRootNonInherit<T>(T value, T fallback)
    {
        return value switch
        {
            VideoSelectionInherit or AudioSelectionInherit or SubtitleSelectionInherit or CoverSelectionInherit => fallback,
            _ => value,
        };
    }
}
