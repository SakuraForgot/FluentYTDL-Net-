using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using FluentYTDL.Contracts.Serialization;

namespace FluentYTDL.Contracts.CodeGen;

public static class ContractExportRunner
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public static string ExportJsonSchemaBundle()
    {
        JsonSerializerOptions options = AppJsonContext.Default.Options;
        JsonSchemaExporterOptions exporterOptions = new()
        {
            TreatNullObliviousAsNonNullable = true,
        };

        JsonObject definitions = new();
        foreach (Type type in TypeScriptContractEmitter.RootContractTypes.OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            JsonNode schemaNode = options.GetJsonSchemaAsNode(type, exporterOptions);
            definitions[type.Name] = schemaNode;
        }

        JsonObject root = new()
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
            ["title"] = "FluentYTDL.Contracts",
            ["definitions"] = definitions,
        };

        return root.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }) + "\n";
    }

    public static void WriteContracts(string tsOutputPath, string schemaOutputPath)
    {
        string? tsDir = Path.GetDirectoryName(tsOutputPath);
        if (!string.IsNullOrEmpty(tsDir))
        {
            Directory.CreateDirectory(tsDir);
        }

        string? schemaDir = Path.GetDirectoryName(schemaOutputPath);
        if (!string.IsNullOrEmpty(schemaDir))
        {
            Directory.CreateDirectory(schemaDir);
        }

        string tsContent = TypeScriptContractEmitter.EmitTypeScript();
        string schemaContent = ExportJsonSchemaBundle();

        File.WriteAllText(tsOutputPath, tsContent, Utf8NoBom);
        File.WriteAllText(schemaOutputPath, schemaContent, Utf8NoBom);
    }
}
