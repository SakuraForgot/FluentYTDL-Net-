using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Core.Download;
using FluentYTDL.Core.Planning;
using FluentYTDL.Core.Processing;
using FluentYTDL.Core.Routing;
using FluentYTDL.Core.Toolchain;
using Xunit;

namespace FluentYTDL.Core.Tests;

/// <summary>
/// Guards four output defects: loudness normalization lowering audio quality, clips of one video
/// sharing a file name, MKV covers always being labelled as JPEG, and MKV covers exposing local paths.
/// </summary>
public sealed class AudioClipCoverOutputTests
{
    [Theory]
    [InlineData(AudioExtractPreset.Mp3320, ".mp3", "libmp3lame", "-b:a", "320k")]
    [InlineData(AudioExtractPreset.Mp3192, ".mp3", "libmp3lame", "-b:a", "192k")]
    [InlineData(AudioExtractPreset.Mp3V0, ".mp3", "libmp3lame", "-q:a", "0")]
    [InlineData(AudioExtractPreset.Aac256, ".m4a", "aac", "-b:a", "256k")]
    [InlineData(AudioExtractPreset.Opus128, ".opus", "libopus", "-b:a", "128k")]
    public void Loudnorm_KeepsPresetQuality(AudioExtractPreset preset, string ext, string encoder, string flag, string value)
    {
        YtDlpCliSpec spec = ResolveAudioPlan(preset).CliSpec;

        IReadOnlyList<string> args = LoudnormArguments.Build("in" + ext, "out" + ext, spec, sourceSampleRate: 48000, sourceBitRate: 90_000);

        Assert.Equal(encoder, ValueAfter(args, "-c:a"));
        Assert.Equal(value, ValueAfter(args, flag));
        Assert.Equal("48000", ValueAfter(args, "-ar"));
        Assert.Equal("out" + ext, args[^1]);
    }

    [Theory]
    [InlineData(".m4a", "aac", 256_400, "256k")]
    [InlineData(".opus", "libopus", 109_000, "160k")]
    [InlineData(".m4a", "aac", 900_000, "320k")]
    public void Loudnorm_OriginalAudio_NeverGoesBelowSource(string ext, string encoder, long sourceBitRate, string expected)
    {
        YtDlpCliSpec spec = ResolveAudioPlan(AudioExtractPreset.BestOriginal).CliSpec;

        IReadOnlyList<string> args = LoudnormArguments.Build("in" + ext, "out" + ext, spec, sourceSampleRate: 48000, sourceBitRate: sourceBitRate);

        Assert.Equal(encoder, ValueAfter(args, "-c:a"));
        Assert.Equal(expected, ValueAfter(args, "-b:a"));
    }

    [Theory]
    [InlineData(AudioExtractPreset.Flac, ".flac")]
    [InlineData(AudioExtractPreset.Wav, ".wav")]
    public void Loudnorm_LosslessFormats_KeepSampleRateAndSetNoBitRate(AudioExtractPreset preset, string ext)
    {
        IReadOnlyList<string> args = LoudnormArguments.Build(
            "in" + ext, "out" + ext, ResolveAudioPlan(preset).CliSpec, sourceSampleRate: 44100, sourceBitRate: 900_000);

        Assert.Equal("44100", ValueAfter(args, "-ar"));
        Assert.DoesNotContain("-b:a", args);
        Assert.DoesNotContain("-q:a", args);
    }

    [Fact]
    public void NewInstall_AudioOnly_KeepsOriginalAudioAndStillWritesTags()
    {
        GlobalDefaultsConfig defaults = GlobalDefaultsConfig.CreateDefault("out") with { DeliveryMode = DeliveryMode.AudioOnly };

        ExecutionPlan plan = PlanResolver.ResolvePlan(null, IntentCascade.Collapse(defaults), new RuntimeCapabilities(true, true, true, true));

        Assert.True(plan.IsExecutable);
        Assert.Equal("best", plan.CliSpec.AudioFormat);
        Assert.DoesNotContain(plan.PostProcessSteps, s => s.Owner == ActionOwner.AppFfmpegLoudnorm);
        Assert.Contains(plan.PostProcessSteps, s => s.Owner == ActionOwner.AppAtlNet);
    }

    [Fact]
    public void Loudnorm_UnknownSourceFacts_StillAvoidEncoderDefaults()
    {
        IReadOnlyList<string> args = LoudnormArguments.Build(
            "in.m4a", "out.m4a", ResolveAudioPlan(AudioExtractPreset.BestOriginal).CliSpec, sourceSampleRate: null, sourceBitRate: null);

        Assert.Equal("48000", ValueAfter(args, "-ar"));
        Assert.Equal("192k", ValueAfter(args, "-b:a"));
    }

    [Fact]
    public void Loudnorm_Opus_UsesSupportedSampleRate()
    {
        IReadOnlyList<string> args = LoudnormArguments.Build(
            "in.opus", "out.opus", ResolveAudioPlan(AudioExtractPreset.Opus128).CliSpec, sourceSampleRate: 44100, sourceBitRate: null);

        Assert.Equal("48000", ValueAfter(args, "-ar"));
    }

    [Theory]
    [InlineData("%(title)s [%(id)s].%(ext)s", "%(title)s [%(id)s] [clip 00-00-10-00-01-05].%(ext)s")]
    [InlineData("%(uploader)s/%(title)s.%(ext)s", "%(uploader)s/%(title)s [clip 00-00-10-00-01-05].%(ext)s")]
    [InlineData("%(title)s", "%(title)s [clip 00-00-10-00-01-05]")]
    public void ClipFilename_AppendsRangeBeforeExtension(string template, string expected) =>
        Assert.Equal(expected, ClipFilename.Apply(template, Clip(10, 65)));

    [Fact]
    public void ClipFilename_LeavesFullDownloadsAlone() =>
        Assert.Equal("%(title)s.%(ext)s", ClipFilename.Apply("%(title)s.%(ext)s", new ClipPlan(false, null, null, null, null, false, false)));

    [Fact]
    public void BuildArguments_TwoClipsOfOneVideo_GetDifferentNames()
    {
        string first = OutputTemplateFor(10, 65);
        string second = OutputTemplateFor(3600, 3725);

        Assert.Contains("[clip 00-00-10-00-01-05]", first, StringComparison.Ordinal);
        Assert.Contains("[clip 01-00-00-01-02-05]", second, StringComparison.Ordinal);
        Assert.NotEqual(first, second);
    }

    [Theory]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0 }, "image/png", "cover.png")]
    [InlineData(new byte[] { 0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x45, 0x42, 0x50 }, "image/webp", "cover.webp")]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0, 0, 0, 0, 0, 0, 0 }, "image/jpeg", "cover.jpg")]
    public void MkvCover_IsLabelledByContent_AndHidesLocalPath(byte[] header, string mimeType, string name)
    {
        using var sb = new TestSandbox();
        string path = Path.Combine(sb.RootDir, "cover.jpg");
        File.WriteAllBytes(path, header);

        IReadOnlyList<string> args = MkvCoverAttachment.BuildArguments(path);

        Assert.Equal(path, ValueAfter(args, "-attach"));
        Assert.Contains($"mimetype={mimeType}", args);
        Assert.Contains($"filename={name}", args);
    }

    private static string OutputTemplateFor(double start, double end)
    {
        using var sb = new TestSandbox();
        AppSettings settings = AppSettings.CreateDefault(Path.Combine(sb.RootDir, "out"));
        EffectiveIntent intent = IntentCascade.Collapse(settings.DefaultPreset) with
        {
            ClipSection = new ClipSectionExplicit(start, end, ClipPrecisionMode.Coarse),
        };
        ExecutionPlan plan = PlanResolver.ResolvePlan(null, intent, new RuntimeCapabilities(true, false, false, true));
        using StagingTransaction staging = StagingTransaction.Create("t_clip", intent.OutputDirectory);
        IReadOnlyList<string> args = DownloadCommandBuilder.BuildDownloadArguments(
            UrlTargetParser.ParseSingle("https://www.youtube.com/watch?v=WhWc3b3KhnY"),
            plan,
            settings,
            sb.Paths,
            new ToolchainManager(sb.Paths),
            staging,
            "http://127.0.0.1:4416",
            potReady: false,
            accountSabrOnly: false,
            cookieRunfilePath: null);
        return ValueAfter(args, "-o");
    }

    private static ExecutionPlan ResolveAudioPlan(AudioExtractPreset preset)
    {
        GlobalDefaultsConfig defaults = GlobalDefaultsConfig.CreateDefault("out") with
        {
            DeliveryMode = DeliveryMode.AudioOnly,
            AudioExtractPreset = preset,
            LoudnessNormalize = true,
        };
        return PlanResolver.ResolvePlan(null, IntentCascade.Collapse(defaults), new RuntimeCapabilities(true, false, false, true));
    }

    private static ClipPlan Clip(double start, double end) =>
        new(true, start, end, ClipPrecisionMode.Coarse, null, false, false);

    private static string ValueAfter(IReadOnlyList<string> args, string flag)
    {
        int index = args.ToList().IndexOf(flag);
        Assert.True(index >= 0, $"missing {flag}");
        return args[index + 1];
    }
}
