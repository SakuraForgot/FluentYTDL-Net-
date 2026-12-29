using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using FluentYTDL.Contracts.AppUpdate;
using FluentYTDL.Contracts.Auth;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Ipc;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Serialization;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Contracts.Toolchain;

namespace FluentYTDL.Contracts.CodeGen;

public static class TypeScriptContractEmitter
{
    public static readonly IReadOnlyList<Type> RootContractTypes =
    [
        typeof(ParsedUrlTarget),
        typeof(BatchParseResult),
        typeof(MediaSummary),
        typeof(CanonicalMedia),
        typeof(IntentLayer),
        typeof(BlindPlaylistExpandSettings),
        typeof(GlobalDefaultsConfig),
        typeof(EffectiveIntent),
        typeof(RuntimeCapabilities),
        typeof(ExecutionPlan),
        typeof(PlanReceipt),
        typeof(VideoSelectionOverride),
        typeof(AudioSelectionOverride),
        typeof(SubtitleSelectionOverride),
        typeof(CoverSelectionOverride),
        typeof(DeliveryModeOverride),
        typeof(ContainerOverride),
        typeof(AudioExtractOverride),
        typeof(StringSettingOverride),
        typeof(IntSettingOverride),
        typeof(BoolSettingOverride),
        typeof(IpcRequestEnvelope),
        typeof(IpcCancelEnvelope),
        typeof(IpcResponseEnvelope),
        typeof(StateSnapshotEnvelope),
        typeof(IpcEventEnvelope),
        typeof(AppSettings),
        typeof(CustomArgsValidationResult),
        typeof(TaskRecord),
        typeof(TaskPageResult),
        typeof(ArtifactManifestEntry),
        typeof(NotificationRecord),
        typeof(DeleteNotificationsRequest),
        typeof(AccountProfileRecord),
        typeof(DiagnosisResult),
        typeof(TraceLogEntry),
        typeof(ToolStatusRecord),
        typeof(ToolReleaseCheckResult),
        typeof(PotDiagnosticStatus),
        typeof(ToolUpdatesSnapshot),
        typeof(AppUpdateState),
        typeof(AccountAuthStatus),
        typeof(CookieImportResult),
        typeof(MediaInspectionReport),
        typeof(GatekeeperStatusDto),
        typeof(AppBootstrapSnapshot),
        typeof(ParseInputRequest),
        typeof(ExtractSingleRequest),
        typeof(ExtractSingleResponse),
        typeof(ResolvePlanRequest),
        typeof(ResolvePlanResponse),
        typeof(StartPlaylistStreamRequest),
        typeof(PlaylistStreamBatchPayload),
        typeof(PlaylistStreamSummary),
        typeof(VideoPreviewRequest),
        typeof(VideoPreviewResponse),
        typeof(ProbeThumbnailsRequest),
        typeof(ProbeThumbnailsResponse),
        typeof(EnqueueSingleRequest),
        typeof(EnqueueBatchItem),
        typeof(EnqueueBatchRequest),
        typeof(EnqueueBatchResponse),
        typeof(ExpandForDownloadRequest),
        typeof(ExpandForDownloadResponse),
        typeof(FindKnownVideosRequest),
        typeof(FindKnownVideosResponse),
        typeof(QueryTasksRequest),
        typeof(TaskControlRequest),
        typeof(TaskControlResponse),
        typeof(UpdateSettingsRequest),
        typeof(DownloadPreset),
        typeof(ChangeDownloadPresetRequest),
        typeof(SettingsBackupRequest),
        typeof(UpdateSettingsResponse),
        typeof(ValidateCustomArgsRequest),
        typeof(OpenInteractiveAuthRequest),
        typeof(ImportCookieTextRequest),
        typeof(SwitchAccountProfileRequest),
        typeof(RenewAccountProfileRequest),
        typeof(DeleteAccountProfileRequest),
        typeof(RenameAccountProfileRequest),
        typeof(ToggleSabrFlagRequest),
        typeof(AuthOperationResponse),
        typeof(PickFileSystemRequest),
        typeof(PickFileSystemResponse),
        typeof(CheckToolUpdatesRequest),
        typeof(StartToolUpdatesRequest),
        typeof(CheckAppUpdateRequest),
        typeof(ImportLocalToolRequest),
        typeof(InspectMediaFileRequest),
        typeof(ExportMediaReportRequest),
        typeof(ExportBugBundleRequest),
        typeof(ExportPathResponse),
        typeof(ImportLegacyDataRequest),
        typeof(LegacyImportResult),
        typeof(OpenDetachedWindowRequest),
        typeof(DroppedFileResponse),
        typeof(WindowStatePayload),
        typeof(TitlebarSlotRect),
        typeof(TitlebarRectsPayload),
        typeof(PageDimPayload),
        typeof(WindowActionPayload),
        typeof(ExternalUrlNotificationPayload),
        typeof(SystemAppearancePayload),
        typeof(HostPushEnvelope),
    ];

    public static string EmitTypeScript()
    {
        JsonSerializerOptions options = AppJsonContext.Default.Options;
        NullabilityInfoContext nullCtx = new();
        HashSet<Type> discovered = [];
        Queue<Type> queue = new();

        foreach (Type root in RootContractTypes)
        {
            EnqueueType(root, discovered, queue);
        }

        while (queue.Count > 0)
        {
            Type current = queue.Dequeue();
            if (current.IsEnum)
            {
                continue;
            }

            JsonTypeInfo typeInfo = options.GetTypeInfo(current);
            if (typeInfo.PolymorphismOptions is { } poly)
            {
                foreach (JsonDerivedType derived in poly.DerivedTypes)
                {
                    EnqueueType(derived.DerivedType, discovered, queue);
                }
            }

            foreach (JsonPropertyInfo prop in typeInfo.Properties)
            {
                EnqueueReferencedTypes(prop.PropertyType, discovered, queue);
            }
        }

        List<Type> enums = discovered
            .Where(t => t.IsEnum)
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToList();

        List<Type> polymorphicBases = discovered
            .Where(t => !t.IsEnum && t.GetCustomAttribute<JsonPolymorphicAttribute>() is not null)
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToList();

        HashSet<Type> derivedOwnedByBase = [];
        foreach (Type baseType in polymorphicBases)
        {
            JsonTypeInfo baseInfo = options.GetTypeInfo(baseType);
            if (baseInfo.PolymorphismOptions is { } poly)
            {
                foreach (JsonDerivedType d in poly.DerivedTypes)
                {
                    derivedOwnedByBase.Add(d.DerivedType);
                }
            }
        }

        List<Type> interfaces = discovered
            .Where(t => !t.IsEnum && !polymorphicBases.Contains(t) && !derivedOwnedByBase.Contains(t))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToList();

        StringBuilder sb = new();
        sb.AppendLine("// <auto-generated>");
        sb.AppendLine("// Generated by FluentYTDL.Contracts.CodeGen.TypeScriptContractEmitter from AppJsonContext.");
        sb.AppendLine("// Do not edit manually; run scripts/gen-contracts.ps1 instead.");
        sb.AppendLine("// </auto-generated>");
        sb.AppendLine();
        sb.AppendLine("export type JsonValue = unknown;");
        sb.AppendLine();

        foreach (Type enumType in enums)
        {
            EmitEnum(sb, enumType);
        }

        foreach (Type polyType in polymorphicBases)
        {
            EmitPolymorphicUnion(sb, polyType, options, nullCtx);
        }

        foreach (Type ifaceType in interfaces)
        {
            EmitInterface(sb, ifaceType, options, nullCtx);
        }

        EmitCodeCatalog(sb);

        return sb.ToString();
    }

    /// <summary>
    /// Emits <see cref="ContractCodeCatalog"/> as <c>as const</c> arrays (+ derived union types) and parameter maps,
    /// so the frontend can lint that every backend code has UI copy. Output is ordinal-sorted.
    /// </summary>
    private static void EmitCodeCatalog(StringBuilder sb)
    {
        sb.AppendLine("// ---- Backend code catalog (FluentYTDL.Contracts.Diagnostics.ContractCodeCatalog) ----");
        sb.AppendLine();

        foreach (ContractCodeGroup group in ContractCodeCatalog.Groups)
        {
            sb.Append("export const ").Append(group.TsConstName).AppendLine(" = [");
            foreach (string code in group.Codes.OrderBy(c => c, StringComparer.Ordinal))
            {
                sb.Append("  ").Append(TsString(code)).AppendLine(",");
            }

            sb.AppendLine("] as const;");
            sb.Append("export type ").Append(group.TsTypeName).Append(" = (typeof ").Append(group.TsConstName).AppendLine(")[number];");
            sb.AppendLine();
        }

        foreach (ContractParameterMap map in ContractCodeCatalog.ParameterMaps)
        {
            sb.Append("export const ").Append(map.TsConstName).AppendLine(": Readonly<Record<string, readonly string[]>> = {");
            foreach (KeyValuePair<string, string[]> entry in map.Parameters.OrderBy(e => e.Key, StringComparer.Ordinal))
            {
                sb.Append("  ").Append(TsString(entry.Key)).Append(": [")
                    .Append(string.Join(", ", entry.Value.OrderBy(v => v, StringComparer.Ordinal).Select(TsString)))
                    .AppendLine("],");
            }

            sb.AppendLine("};");
            sb.AppendLine();
        }

        sb.Append("export const IPC_DIAGNOSIS_ERROR_PARAMETERS: readonly string[] = [")
            .Append(string.Join(", ", ContractCodeCatalog.IpcDiagnosisErrorParameters.Select(TsString)))
            .AppendLine("];");
        sb.Append("export const DIAGNOSIS_FALLBACK_CODE = ").Append(TsString(ContractCodeCatalog.DiagnosisFallbackCode)).AppendLine(";");
        sb.Append("export const CONTAINER_UPGRADED_DIAGNOSTIC_PREFIX = ").Append(TsString(ContractCodeCatalog.ContainerUpgradedDiagnosticPrefix)).AppendLine(";");
        sb.Append("export const DEGRADED_STATUS_DETAIL_PREFIX = ").Append(TsString(ContractCodeCatalog.DegradedStatusDetailPrefix)).AppendLine(";");
        sb.Append("export const ACCOUNTS_CHANGED_PUSH_TOPIC = ").Append(TsString(ContractCodeCatalog.PushTopics.AccountsChanged)).AppendLine(";");
        sb.Append("export const SYSTEM_ACCENT_PUSH_TOPIC = ").Append(TsString(ContractCodeCatalog.PushTopics.SystemAccent)).AppendLine(";");
        sb.Append("export const APP_UPDATE_PUSH_TOPIC = ").Append(TsString(ContractCodeCatalog.PushTopics.AppUpdateChanged)).AppendLine(";");
        sb.Append("export const TOOL_UPDATES_PUSH_TOPIC = ").Append(TsString(ContractCodeCatalog.PushTopics.ToolUpdatesChanged)).AppendLine(";");
    }

    private static string TsString(string value) =>
        "'" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal) + "'";

    private static void EmitEnum(StringBuilder sb, Type enumType)
    {
        List<string> members = [];
        foreach (FieldInfo field in enumType.GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            JsonStringEnumMemberNameAttribute? attr = field.GetCustomAttribute<JsonStringEnumMemberNameAttribute>();
            string wireName = attr?.Name ?? JsonNamingPolicy.SnakeCaseLower.ConvertName(field.Name);
            members.Add($"'{wireName}'");
        }

        sb.Append("export type ").Append(enumType.Name).Append(" = ")
            .Append(string.Join(" | ", members)).AppendLine(";");
        sb.AppendLine();
    }

    private static void EmitPolymorphicUnion(
        StringBuilder sb,
        Type baseType,
        JsonSerializerOptions options,
        NullabilityInfoContext nullCtx)
    {
        JsonTypeInfo baseInfo = options.GetTypeInfo(baseType);
        JsonPolymorphismOptions poly = baseInfo.PolymorphismOptions
            ?? throw new InvalidOperationException($"Missing polymorphism metadata on {baseType.Name}");
        string discriminatorProp = poly.TypeDiscriminatorPropertyName;

        sb.Append("export type ").Append(baseType.Name).AppendLine(" =");

        List<JsonDerivedType> derivedTypes = poly.DerivedTypes
            .OrderBy(d => d.TypeDiscriminator?.ToString(), StringComparer.Ordinal)
            .ToList();

        for (int i = 0; i < derivedTypes.Count; i++)
        {
            JsonDerivedType derived = derivedTypes[i];
            string discriminator = derived.TypeDiscriminator?.ToString()
                ?? throw new InvalidOperationException($"Non-string discriminator on {derived.DerivedType.Name}");
            JsonTypeInfo derivedInfo = options.GetTypeInfo(derived.DerivedType);

            sb.AppendLine("  | {");
            sb.Append("      readonly ").Append(discriminatorProp).Append(": '").Append(discriminator).AppendLine("';");
            foreach (JsonPropertyInfo prop in derivedInfo.Properties)
            {
                if (string.Equals(prop.Name, discriminatorProp, StringComparison.Ordinal))
                {
                    continue;
                }

                string tsType = FormatPropertyType(prop, nullCtx);
                sb.Append("      readonly ").Append(prop.Name).Append(": ").Append(tsType).AppendLine(";");
            }

            sb.Append("    }");
            sb.AppendLine(i == derivedTypes.Count - 1 ? ";" : string.Empty);
        }

        sb.AppendLine();
    }

    private static void EmitInterface(
        StringBuilder sb,
        Type ifaceType,
        JsonSerializerOptions options,
        NullabilityInfoContext nullCtx)
    {
        JsonTypeInfo info = options.GetTypeInfo(ifaceType);
        sb.Append("export interface ").Append(ifaceType.Name).AppendLine(" {");
        foreach (JsonPropertyInfo prop in info.Properties)
        {
            string tsType = FormatPropertyType(prop, nullCtx);
            sb.Append("  readonly ").Append(prop.Name).Append(": ").Append(tsType).AppendLine(";");
        }

        sb.AppendLine("}");
        sb.AppendLine();
    }

    private static string FormatPropertyType(JsonPropertyInfo prop, NullabilityInfoContext nullCtx)
    {
        if (prop.AttributeProvider is PropertyInfo pi)
        {
            NullabilityInfo nullInfo = nullCtx.Create(pi);
            return FormatType(nullInfo.Type, nullInfo);
        }

        return FormatRawType(prop.PropertyType);
    }

    private static string FormatType(Type type, NullabilityInfo nullInfo)
    {
        Type? nullableUnderlying = Nullable.GetUnderlyingType(type);
        if (nullableUnderlying is not null)
        {
            return $"{FormatRawType(nullableUnderlying)} | null";
        }

        string core = FormatTypeNonNull(type, nullInfo);
        return nullInfo.ReadState == NullabilityState.Nullable ? $"{core} | null" : core;
    }

    private static string FormatTypeNonNull(Type type, NullabilityInfo? nullInfo)
    {
        if (type == typeof(string) || type == typeof(DateTimeOffset))
        {
            return "string";
        }

        if (type == typeof(bool))
        {
            return "boolean";
        }

        if (type == typeof(int) || type == typeof(long) || type == typeof(double) || type == typeof(decimal))
        {
            return "number";
        }

        if (type == typeof(JsonElement))
        {
            return "JsonValue";
        }

        if (type.IsGenericType)
        {
            Type def = type.GetGenericTypeDefinition();
            if (def == typeof(IReadOnlyList<>) || def == typeof(List<>))
            {
                NullabilityInfo? elemNull = nullInfo is { GenericTypeArguments.Length: 1 }
                    ? nullInfo.GenericTypeArguments[0]
                    : null;
                Type elemType = type.GetGenericArguments()[0];
                string elemTs = elemNull is not null ? FormatType(elemType, elemNull) : FormatRawType(elemType);
                return $"readonly ({elemTs})[]";
            }

            if (def == typeof(IReadOnlyDictionary<,>) || def == typeof(Dictionary<,>))
            {
                Type valType = type.GetGenericArguments()[1];
                NullabilityInfo? valNull = nullInfo is { GenericTypeArguments.Length: 2 }
                    ? nullInfo.GenericTypeArguments[1]
                    : null;
                string valTs = valNull is not null ? FormatType(valType, valNull) : FormatRawType(valType);
                return $"Readonly<Record<string, {valTs}>>";
            }
        }

        if (type.IsArray)
        {
            Type elemType = type.GetElementType()!;
            string elemTs = FormatRawType(elemType);
            return $"readonly ({elemTs})[]";
        }

        return type.Name;
    }

    private static string FormatRawType(Type type)
    {
        Type? nullableUnderlying = Nullable.GetUnderlyingType(type);
        if (nullableUnderlying is not null)
        {
            return $"{FormatRawType(nullableUnderlying)} | null";
        }

        return FormatTypeNonNull(type, null);
    }

    private static void EnqueueType(Type type, HashSet<Type> discovered, Queue<Type> queue)
    {
        Type unwrapped = Nullable.GetUnderlyingType(type) ?? type;
        if (IsPrimitiveOrBuiltin(unwrapped))
        {
            return;
        }

        if (discovered.Add(unwrapped))
        {
            queue.Enqueue(unwrapped);
        }
    }

    private static void EnqueueReferencedTypes(Type type, HashSet<Type> discovered, Queue<Type> queue)
    {
        Type unwrapped = Nullable.GetUnderlyingType(type) ?? type;
        if (unwrapped.IsArray)
        {
            EnqueueReferencedTypes(unwrapped.GetElementType()!, discovered, queue);
            return;
        }

        if (unwrapped.IsGenericType)
        {
            foreach (Type arg in unwrapped.GetGenericArguments())
            {
                EnqueueReferencedTypes(arg, discovered, queue);
            }

            return;
        }

        EnqueueType(unwrapped, discovered, queue);
    }

    private static bool IsPrimitiveOrBuiltin(Type type)
    {
        return type.IsPrimitive
            || type == typeof(string)
            || type == typeof(decimal)
            || type == typeof(DateTimeOffset)
            || type == typeof(JsonElement)
            || type == typeof(object);
    }
}
