using System.Buffers.Binary;
using System.Text;
using FluentYTDL.Core.Processing;
using Xunit;

namespace FluentYTDL.Core.Tests;

/// <summary>A file that lost or changed something while tags were written must not replace the original.</summary>
public sealed class ContainerCheckTests
{
    private const string VideoStream = """{"codec_type":"video","codec_name":"hevc","width":3840,"height":2160,"color_transfer":"smpte2084","extradata_hash":"SHA256:aa","start_time":"0.000","duration":"10.000","side_data_list":[{"side_data_type":"DOVI configuration record","dv_profile":8}],"disposition":{"attached_pic":0},"tags":{"language":"und","ENCODER":"x"}}""";
    private const string AudioStream = """{"codec_type":"audio","codec_name":"aac","sample_rate":"48000","channels":2,"start_time":"0.000","duration":"10.000","disposition":{"attached_pic":0},"tags":{"language":"eng"}}""";
    private const string SubtitleStream = """{"codec_type":"subtitle","codec_name":"mov_text","disposition":{"attached_pic":0}}""";
    private const string CoverStream = """{"codec_type":"video","codec_name":"mjpeg","disposition":{"attached_pic":1}}""";
    private const string Chapter = """{"start_time":"0.000","end_time":"5.000","tags":{"title":"Intro"}}""";

    private static ContainerSnapshot Snapshot(string[] streams, string[]? chapters = null, string duration = "10.000") =>
        ContainerSnapshot.Parse($$$"""{"format":{"duration":"{{{duration}}}","tags":{"title":"T"}},"streams":[{{{string.Join(',', streams)}}}],"chapters":[{{{string.Join(',', chapters ?? [])}}}]}""");

    private static readonly ContainerSnapshot Before = Snapshot([VideoStream, AudioStream, SubtitleStream], [Chapter]);

    [Fact]
    public void AddedCoverAndEncoderNotes_AreFine()
    {
        ContainerSnapshot after = Snapshot([VideoStream.Replace("\"ENCODER\":\"x\"", "\"ENCODER\":\"y\"", StringComparison.Ordinal), AudioStream, SubtitleStream, CoverStream], [Chapter], "10.020");
        Assert.Null(ContainerCheck.FindDamage(Before, after));
        Assert.Equal(1, after.PictureCount);
    }

    [Fact]
    public void LostStream_IsDamage_EvenWhenACoverWasAdded() =>
        Assert.Equal("stream_count", ContainerCheck.FindDamage(Before, Snapshot([VideoStream, AudioStream, CoverStream], [Chapter])));

    [Theory]
    [InlineData("\"dv_profile\":8", "\"dv_profile\":5", "side_data_list")]
    [InlineData("SHA256:aa", "SHA256:bb", "extradata_hash")]
    [InlineData("smpte2084", "bt709", "color_transfer")]
    [InlineData("\"duration\":\"10.000\"", "\"duration\":\"9.000\"", "duration")]
    public void ChangedVideo_IsDamage(string from, string to, string field) =>
        Assert.Equal(field, ContainerCheck.FindDamage(Before, Snapshot([VideoStream.Replace(from, to, StringComparison.Ordinal), AudioStream, SubtitleStream], [Chapter])));

    [Fact]
    public void LostChapterOrShorterFile_IsDamage()
    {
        Assert.Equal("chapters", ContainerCheck.FindDamage(Before, Snapshot([VideoStream, AudioStream, SubtitleStream])));
        Assert.Equal("duration", ContainerCheck.FindDamage(Before, Snapshot([VideoStream, AudioStream, SubtitleStream], [Chapter], "8.000")));
    }

    private static byte[] Atom(string kind, params byte[][] body)
    {
        byte[] content = body.SelectMany(b => b).ToArray();
        byte[] atom = new byte[8 + content.Length];
        BinaryPrimitives.WriteUInt32BigEndian(atom, (uint)atom.Length);
        Encoding.ASCII.GetBytes(kind, atom.AsSpan(4));
        content.CopyTo(atom, 8);
        return atom;
    }

    private static byte[] Movie(byte dolbyVision, int mediaBytes, string tag) =>
    [
        .. Atom("ftyp", "isom"u8.ToArray()),
        .. Atom("moov",
            Atom("trak", Atom("mdia", Atom("minf", Atom("stbl", Atom("stsd", new byte[8],
                Atom("hvc1", new byte[78], Atom("hvcC", [1, 2]), Atom("dvvC", [dolbyVision]))))))),
            Atom("udta", Atom("meta", Encoding.UTF8.GetBytes(tag)))),
        .. Atom("mdat", new byte[mediaBytes]),
    ];

    private static IReadOnlyList<string> Protected(byte[] file)
    {
        using MemoryStream stream = new(file);
        return Mp4ProtectedAtoms.Read(stream);
    }

    [Fact]
    public void Mp4Atoms_IgnoreTags_ButNoticeDolbyVisionAndMissingMedia()
    {
        IReadOnlyList<string> before = Protected(Movie(8, 100, "old"));
        Assert.Equal(before, Protected(Movie(8, 100, "new longer tag")));
        Assert.NotEqual(before, Protected(Movie(5, 100, "old")));
        Assert.NotEqual(before, Protected(Movie(8, 90, "old")));
    }

    [Fact]
    public void Mp4Atoms_RejectATruncatedFile() =>
        Assert.Throws<InvalidDataException>(() => Protected(Movie(8, 100, "old")[..^10]));
}
