using System.Text.Json;
using System.Text.Json.Nodes;
using FluentYTDL.Contracts.CodeGen;
using FluentYTDL.Contracts.Ipc;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Serialization;
using FluentYTDL.Contracts.Settings;

namespace FluentYTDL.Core.Tests;

public sealed class ContractSerializationTests
{
    [Fact]
    public void PolymorphicOverridesAndIpcEvents_RoundtripViaSourceGeneratedContext()
    {
        SubtitleSelectionOverride[] variants =
        [
            new SubtitleSelectionInherit(),
            new SubtitleSelectionDisabled(),
            new SubtitleSelectionAuto(["zh-Hans", "en"], SubtitleSourcePolicy.ManualAndAsr, 2, SubtitleOutputFormat.Srt, true, false),
            new SubtitleSelectionExplicit(["manual:en-GB", "asr:ja"], SubtitleOutputFormat.Vtt, false, true),
        ];

        foreach (SubtitleSelectionOverride variant in variants)
        {
            string json = JsonSerializer.Serialize(variant, AppJsonContext.Default.SubtitleSelectionOverride);
            SubtitleSelectionOverride? roundtripped = JsonSerializer.Deserialize(json, AppJsonContext.Default.SubtitleSelectionOverride);
            Assert.NotNull(roundtripped);
            Assert.Equal(variant.GetType(), roundtripped!.GetType());
        }

        IpcEventEnvelope evt = new TaskProgressBatchEvent(
            42,
            [new TaskProgressDelta("t1", "r1", 0.5, 1024, 2048, 512, 2, TaskStage.Fetching)]);
        string evtJson = JsonSerializer.Serialize(evt, AppJsonContext.Default.IpcEventEnvelope);
        using JsonDocument doc = JsonDocument.Parse(evtJson);
        Assert.Equal("task.progress_batch", doc.RootElement.GetProperty("kind").GetString());
        Assert.Equal(42, doc.RootElement.GetProperty("seq").GetInt64());

        IpcEventEnvelope? evtRoundtrip = JsonSerializer.Deserialize(evtJson, AppJsonContext.Default.IpcEventEnvelope);
        TaskProgressBatchEvent typedEvt = Assert.IsType<TaskProgressBatchEvent>(evtRoundtrip);
        Assert.Equal(42, typedEvt.Seq);
        Assert.Single(typedEvt.Updates);
    }

    [Fact]
    public void GeneratedTypeScriptAndJsonSchema_AreInSyncWithCSharpContracts()
    {
        string repoRoot = FindRepoRoot();
        string tsPath = Path.Combine(repoRoot, "src", "FluentYTDL.Frontend", "src", "contracts", "generated.ts");

        Assert.True(File.Exists(tsPath), $"Missing generated TypeScript contracts at {tsPath}");

        string expectedTs = NormalizeLineEndings(TypeScriptContractEmitter.EmitTypeScript());
        string actualTs = NormalizeLineEndings(File.ReadAllText(tsPath));
        Assert.Equal(expectedTs, actualTs);

        string schemaText = ContractExportRunner.ExportJsonSchemaBundle();
        JsonNode? rootNode = JsonNode.Parse(schemaText);
        Assert.NotNull(rootNode);
        JsonObject? defs = rootNode!["definitions"]?.AsObject();
        Assert.NotNull(defs);
        Assert.True(defs!.ContainsKey(nameof(SubtitleSelectionOverride)));
        Assert.True(defs.ContainsKey(nameof(IpcEventEnvelope)));
        Assert.True(defs.ContainsKey(nameof(ExecutionPlan)));
    }

    [Fact]
    public void AlphabetizedWebViewPolymorphicPayloads_DeserializeViaAppJsonContext()
    {
        AppSettings settings = AppSettings.CreateDefault(@"C:\Downloads\FluentYTDL") with
        {
            TemporaryAnonymousMode = true,
        };

        IntentLayer populatedLayer = IntentLayer.Empty with
        {
            DeliveryMode = new DeliveryModeExplicit(DeliveryMode.VideoWithAudio),
            Video = new VideoSelectionAuto(MaxNominalTier: 1080, PreferredCodec: VideoCodecFamily.Avc1, PreferHdr: false),
            Audio = new AudioSelectionAuto(
                AudioSelectionStrategy.LanguageFirst,
                ["en", "zh-Hans"],
                AllowDescriptive: true,
                EnableMultistreams: true,
                Quality: AudioQualityPreference.Standard),
            Subtitles = new SubtitleSelectionAuto(
                ["en"],
                SubtitleSourcePolicy.ManualAndAsr,
                MaxLanguages: 2,
                OutputFormat: SubtitleOutputFormat.Srt,
                Embed: true,
                KeepExternal: false),
            Cover = new CoverSelectionAuto(CoverOutputFormat.Jpg, Embed: true, SaveExternal: false),
            ClipSection = new ClipSectionExplicit(12.5, 42.0, ClipPrecisionMode.Precise),
            PreferredContainer = new ContainerExplicit(ContainerKind.Mkv),
            AudioExtract = new AudioExtractExplicit(AudioExtractPreset.Mp3320),
            OutputDirectory = new StringSettingExplicit(@"C:\Out"),
            RateLimitKiBps = new IntSettingExplicit(5000),
            EmbedMetadata = new BoolSettingExplicit(true),
        };

        UpdateSettingsRequest updateReq = new(settings);
        string alphabetizedUpdateJson = SortJsonObjectKeysOrdinal(
            JsonSerializer.Serialize(updateReq, AppJsonContext.Default.UpdateSettingsRequest));
        using JsonDocument updateDoc = JsonDocument.Parse(alphabetizedUpdateJson);
        UpdateSettingsRequest? roundtrippedUpdate = updateDoc.RootElement.Deserialize(AppJsonContext.Default.UpdateSettingsRequest);
        Assert.NotNull(roundtrippedUpdate);
        Assert.True(roundtrippedUpdate!.Settings.TemporaryAnonymousMode);
        AudioSelectionAuto roundtrippedDefaultAudio = Assert.IsType<AudioSelectionAuto>(roundtrippedUpdate.Settings.DefaultPreset.Audio);
        Assert.Equal(["zh-Hans", "en"], roundtrippedDefaultAudio.PreferredLangs);

        ExtractSingleRequest extractReq = new(
            "https://www.youtube.com/watch?v=WhWc3b3KhnY",
            BypassCache: true,
            PresetOverride: populatedLayer,
            ItemOverride: populatedLayer);
        string alphabetizedExtractJson = SortJsonObjectKeysOrdinal(
            JsonSerializer.Serialize(extractReq, AppJsonContext.Default.ExtractSingleRequest));
        using JsonDocument extractDoc = JsonDocument.Parse(alphabetizedExtractJson);
        ExtractSingleRequest? roundtrippedExtract = extractDoc.RootElement.Deserialize(AppJsonContext.Default.ExtractSingleRequest);
        Assert.NotNull(roundtrippedExtract);
        Assert.IsType<AudioSelectionAuto>(roundtrippedExtract!.PresetOverride!.Audio);
        ClipSectionExplicit roundtrippedClip = Assert.IsType<ClipSectionExplicit>(roundtrippedExtract.PresetOverride.ClipSection);
        Assert.Equal(42.0, roundtrippedClip.EndSeconds);

        ResolvePlanRequest resolveReq = new(
            Media: null,
            BaseConfig: settings.DefaultPreset,
            PresetOverride: populatedLayer,
            BatchOverride: IntentLayer.Empty,
            ItemOverride: populatedLayer);
        string alphabetizedResolveJson = SortJsonObjectKeysOrdinal(
            JsonSerializer.Serialize(resolveReq, AppJsonContext.Default.ResolvePlanRequest));
        using JsonDocument resolveDoc = JsonDocument.Parse(alphabetizedResolveJson);
        ResolvePlanRequest? roundtrippedResolve = resolveDoc.RootElement.Deserialize(AppJsonContext.Default.ResolvePlanRequest);
        Assert.NotNull(roundtrippedResolve);
        Assert.IsType<DeliveryModeExplicit>(roundtrippedResolve!.PresetOverride!.DeliveryMode);
        Assert.IsType<AudioExtractExplicit>(roundtrippedResolve.ItemOverride!.AudioExtract);
    }

    private static string SortJsonObjectKeysOrdinal(string json)
    {
        JsonNode? parsed = JsonNode.Parse(json);
        JsonNode? sorted = SortJsonNode(parsed);
        return sorted?.ToJsonString() ?? "null";
    }

    private static JsonNode? SortJsonNode(JsonNode? node) => node switch
    {
        JsonObject obj => CreateSortedObject(obj),
        JsonArray arr => new JsonArray(arr.Select(SortJsonNode).ToArray()),
        _ => node?.DeepClone(),
    };

    private static JsonObject CreateSortedObject(JsonObject obj)
    {
        var sorted = new JsonObject();
        foreach (KeyValuePair<string, JsonNode?> kv in obj.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
        {
            sorted[kv.Key] = SortJsonNode(kv.Value);
        }

        return sorted;
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "FluentYTDL.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate FluentYTDL.slnx upward from AppContext.BaseDirectory.");
    }

    private static string NormalizeLineEndings(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal);
}
