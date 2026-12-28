using System.Text.Json;
using FluentYTDL.Core.Download;
using FluentYTDL.Core.Processing;
using Xunit;

namespace FluentYTDL.Core.Tests;

/// <summary>What the media inspector tells about the picture, and the free space noted when a download starts.</summary>
public sealed class PictureDetailsTests
{
    private static PictureDetails Read(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        return PictureDetails.Read(doc.RootElement);
    }

    [Fact]
    public void HdrVideo_TellsFrameRateDepthDolbyVisionAndBrightness()
    {
        PictureDetails d = Read("""
            {"pix_fmt":"yuv420p10le","avg_frame_rate":"60000/1001","r_frame_rate":"60/1","side_data_list":[
              {"side_data_type":"DOVI configuration record","dv_profile":8},
              {"side_data_type":"Mastering display metadata","max_luminance":"40000000/10000"},
              {"side_data_type":"Content light level metadata","max_content":1000,"max_average":400}]}
            """);
        Assert.Equal(new PictureDetails(59.94, 10, 8, 1000), d);
    }

    [Fact]
    public void BrightnessOfTheMasteringScreen_IsUsedWhenTheContentGivesNone()
    {
        PictureDetails d = Read("""
            {"side_data_list":[{"side_data_type":"Mastering display metadata","max_luminance":"10000000/10000"},
              {"side_data_type":"Content light level metadata","max_content":0}]}
            """);
        Assert.Equal(1000, d.MaxLuminanceNits);
    }

    [Theory]
    [InlineData("""{"pix_fmt":"yuv420p","avg_frame_rate":"25/1"}""", 25.0, 8)]
    [InlineData("""{"pix_fmt":"yuv420p","bits_per_raw_sample":"8","avg_frame_rate":"0/0","r_frame_rate":"30/1"}""", 30.0, 8)]
    [InlineData("""{"pix_fmt":"p010le"}""", null, 10)]
    [InlineData("""{"pix_fmt":"nv12"}""", null, 8)]
    [InlineData("""{"codec_name":"opus","avg_frame_rate":"0/0","r_frame_rate":"0/0"}""", null, null)]
    [InlineData("""{"pix_fmt":"yuvj420p","avg_frame_rate":"0/0","r_frame_rate":"90000/1","disposition":{"attached_pic":1}}""", null, 8)]
    public void OrdinaryStreams(string json, double? frameRate, int? bitDepth) =>
        Assert.Equal(new PictureDetails(frameRate, bitDepth, null, null), Read(json));

    [Fact]
    public void FreeSpace_NamesTheDriveOnly()
    {
        string folder = Path.Combine(Path.GetTempPath(), "private folder");
        string text = DiskSpace.Describe(folder);
        Assert.Contains("GB", text, StringComparison.Ordinal);
        Assert.DoesNotContain("private folder", text, StringComparison.Ordinal);
        Assert.Contains("unknown", DiskSpace.Describe(@"\\no-such-server\share\x"), StringComparison.Ordinal);
    }
}
