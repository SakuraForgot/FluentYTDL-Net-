using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FluentYTDL.Core.Processing;

/// <summary>Reads frame rate, colour depth and HDR facts from what ffprobe tells about one stream.</summary>
public sealed partial record PictureDetails(double? FrameRate, int? BitDepth, int? DolbyVisionProfile, int? MaxLuminanceNits)
{
    public static PictureDetails Read(JsonElement stream)
    {
        int? dolbyVision = null;
        int? contentLight = null;
        int? masteringLight = null;
        if (stream.TryGetProperty("side_data_list", out JsonElement sideData) && sideData.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement entry in sideData.EnumerateArray())
            {
                switch (Text(entry, "side_data_type"))
                {
                    case "DOVI configuration record":
                        dolbyVision = (int?)Number(entry, "dv_profile");
                        break;
                    case "Content light level metadata":
                        contentLight = Nits(entry, "max_content");
                        break;
                    case "Mastering display metadata":
                        masteringLight = Nits(entry, "max_luminance");
                        break;
                }
            }
        }

        bool stillPicture = stream.TryGetProperty("disposition", out JsonElement disposition) && Number(disposition, "attached_pic") == 1;
        double? frameRate = stillPicture ? null : Positive(Number(stream, "avg_frame_rate")) ?? Positive(Number(stream, "r_frame_rate"));
        return new PictureDetails(
            frameRate is { } rate ? Math.Round(rate, 2) : null,
            BitDepthOf(stream),
            dolbyVision,
            contentLight ?? masteringLight);
    }

    private static int? BitDepthOf(JsonElement stream)
    {
        if (Text(stream, "pix_fmt") is not { } format)
        {
            return null;
        }

        if (Positive(Number(stream, "bits_per_raw_sample")) is { } bits)
        {
            return (int)bits;
        }

        Match deep = DeepPixelFormat().Match(format);
        return deep.Success ? int.Parse(deep.Groups[1].Value, CultureInfo.InvariantCulture) : 8;
    }

    private static int? Nits(JsonElement entry, string name) => Positive(Number(entry, name)) is { } value ? (int)Math.Round(value) : null;

    private static double? Positive(double? value) => value > 0 ? value : null;

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>ffprobe writes numbers as numbers, as text or as fractions ("30000/1001").</summary>
    private static double? Number(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement value))
        {
            return null;
        }

        string[] parts = value.ToString().Split('/');
        double[] numbers = [.. parts.Select(p => double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) ? n : 0)];
        return numbers switch
        {
            [var whole] => whole,
            [var top, > 0 and var bottom] => top / bottom,
            _ => null,
        };
    }

    /// <summary>"yuv420p10le" and "p010le" end with their depth; 8-bit formats have no byte order.</summary>
    [GeneratedRegex("(9|10|12|14|16)(?:le|be)$")]
    private static partial Regex DeepPixelFormat();
}
