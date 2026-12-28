using System.Text;
using System.Text.Json;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Core.Media;
using FluentYTDL.Core.Processing;
using Xunit;

namespace FluentYTDL.Core.Tests;

/// <summary>Which facts about a video end up in its file, and in the name of a cover.</summary>
public sealed class MediaTagTests
{
    private const string Video = """
        {"id":"abc123def45","title":"Trip to Lofoten","channel":"Arctic Frames","channel_id":"UC1","uploader":"Arctic Frames",
         "webpage_url":"https://www.youtube.com/watch?v=abc123def45&list=PLprivate&si=track","upload_date":"20240229",
         "description":"Line one\r\nLine two","categories":["Travel"],"tags":["norway","4k"],"license":"CC BY",
         "artist":"Background Band","track":"Background Song","formats":[]}
        """;

    private const string Song = """
        {"id":"song1234567","title":"Artist - Song (Official Audio)","channel":"Some Artist - Topic","track":"Song",
         "artists":["Some Artist","Guest"],"album":"The Album","album_artists":["Some Artist"],"release_date":"20200101","release_year":2019,
         "upload_date":"20210505","genres":["Rock"],"composers":["C. Omposer"],"copyright":"(P) Label","track_number":3,"disc_number":1,
         "webpage_url":"https://www.youtube.com/watch?v=song1234567","formats":[]}
        """;

    private static CanonicalMedia Map(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        return CanonicalMediaMapper.MapCanonicalMedia(doc.RootElement, "anon");
    }

    private static IReadOnlyDictionary<MediaTag, string> Tags(string json, bool audioOnly = false) =>
        MediaMetadataPayload.From(Map(json), null, null, audioOnly, writeTags: true).Tags;

    [Fact]
    public void Video_KeepsChannelAsArtist_AndCarriesTheFactsThatWereLost()
    {
        IReadOnlyDictionary<MediaTag, string> tags = Tags(Video);

        Assert.Equal("Trip to Lofoten", tags[MediaTag.Title]);
        // A song playing in someone's video does not make its singer the author.
        Assert.Equal("Arctic Frames", tags[MediaTag.Artist]);
        Assert.Equal("Line one\nLine two", tags[MediaTag.Description]);
        Assert.Equal("2024", tags[MediaTag.Year]);
        Assert.Equal("2024-02-29", tags[MediaTag.UploadDate]);
        Assert.Equal("Travel", tags[MediaTag.Categories]);
        Assert.Equal("norway; 4k", tags[MediaTag.Keywords]);
        Assert.Equal("CC BY", tags[MediaTag.License]);
        Assert.Equal("UC1", tags[MediaTag.ChannelId]);
        Assert.Equal("abc123def45", tags[MediaTag.VideoId]);
        Assert.Equal("https://www.youtube.com/watch?v=abc123def45", tags[MediaTag.SourceUrl]);
        Assert.DoesNotContain(MediaTag.Album, tags.Keys);
    }

    [Fact]
    public void Song_UsesRealArtistsAlbumAndReleaseYear()
    {
        IReadOnlyDictionary<MediaTag, string> tags = Tags(Song, audioOnly: true);

        Assert.Equal("Song", tags[MediaTag.Title]);
        Assert.Equal("Some Artist; Guest", tags[MediaTag.Artist]);
        Assert.Equal("Some Artist", tags[MediaTag.AlbumArtist]);
        Assert.Equal("The Album", tags[MediaTag.Album]);
        Assert.Equal("2019", tags[MediaTag.Year]);
        Assert.Equal("2020-01-01", tags[MediaTag.ReleaseDate]);
        Assert.Equal("Rock", tags[MediaTag.Genre]);
        Assert.Equal("C. Omposer", tags[MediaTag.Composer]);
        Assert.Equal("(P) Label", tags[MediaTag.Copyright]);
        Assert.Equal("3", tags[MediaTag.TrackNumber]);
        Assert.Equal("1", tags[MediaTag.DiscNumber]);

        Assert.Equal("Artist - Song (Official Audio)", Tags(Song)[MediaTag.Title]);
    }

    [Fact]
    public void Series_And_Creators_AreCarried()
    {
        IReadOnlyDictionary<MediaTag, string> tags = Tags("""
            {"id":"e","title":"Pilot","channel":"Studio","creators":["Ann","Bob","Ann"],"series":"Show","season_number":2,"episode_number":5,"episode_id":"S2E5"}
            """);
        Assert.Equal("Ann; Bob", tags[MediaTag.Artist]);
        Assert.Equal("Show", tags[MediaTag.Series]);
        Assert.Equal("2", tags[MediaTag.SeasonNumber]);
        Assert.Equal("5", tags[MediaTag.EpisodeNumber]);
        Assert.Equal("S2E5", tags[MediaTag.EpisodeId]);
    }

    [Fact]
    public void InvalidValues_AreLeftOut_AndLongDescriptionIsCutAtACharacter()
    {
        string longText = new('测', 10_000);
        IReadOnlyDictionary<MediaTag, string> tags = Tags(JsonSerializer.Serialize(new
        {
            id = "x", title = "T", upload_date = "20230230", release_year = 0, track_number = -1, album = "NA", genre = "  ", description = longText,
        }));
        Assert.DoesNotContain(MediaTag.UploadDate, tags.Keys);
        Assert.DoesNotContain(MediaTag.Year, tags.Keys);
        Assert.DoesNotContain(MediaTag.TrackNumber, tags.Keys);
        Assert.DoesNotContain(MediaTag.Album, tags.Keys);
        Assert.DoesNotContain(MediaTag.Genre, tags.Keys);
        Assert.True(Encoding.UTF8.GetByteCount(tags[MediaTag.Description]) <= 16384);
        Assert.StartsWith(tags[MediaTag.Description], longText);
    }

    [Theory]
    [InlineData("https://rr1---sn-x.googlevideo.com/videoplayback?expire=1&sig=2")]
    [InlineData("https://user:secret@example.com/v")]
    public void TemporaryOrPrivateLinks_AreNeverWritten(string url) => Assert.Null(SourceUrlTag.Clean(url));

    [Fact]
    public void MetadataTurnedOff_WritesNoTags_ButStillNamesTheCover()
    {
        MediaMetadataPayload payload = MediaMetadataPayload.From(Map(Video), null, null, audioOnly: false, writeTags: false);
        Assert.Empty(payload.Tags);
        Assert.Equal("20240229 Arctic Frames - Trip to Lofoten", PostProcessor.FormatCoverStem("%(upload_date)s %(uploader)s - %(title)s.%(ext)s", payload));
    }

    [Fact]
    public void CoverName_UsesTheChannel_EvenWhenTheArtistDiffers()
    {
        MediaMetadataPayload payload = MediaMetadataPayload.From(Map(Song), null, null, audioOnly: false, writeTags: true);
        Assert.Equal("Some Artist - Topic", PostProcessor.FormatCoverStem("%(uploader)s", payload));
    }

    [Fact]
    public void AudioTags_KeepSemicolonsInTextAndSeveralArtists()
    {
        using var sb = new TestSandbox();
        string path = Path.Combine(sb.Paths.DataRoot, "silence.wav");
        byte[] wav = new byte[44 + 9600];
        "RIFF"u8.CopyTo(wav);
        BitConverter.TryWriteBytes(wav.AsSpan(4), wav.Length - 8);
        "WAVEfmt "u8.CopyTo(wav.AsSpan(8));
        BitConverter.TryWriteBytes(wav.AsSpan(16), 16);
        BitConverter.TryWriteBytes(wav.AsSpan(20), (short)1);
        BitConverter.TryWriteBytes(wav.AsSpan(22), (short)1);
        BitConverter.TryWriteBytes(wav.AsSpan(24), 48000);
        BitConverter.TryWriteBytes(wav.AsSpan(28), 96000);
        BitConverter.TryWriteBytes(wav.AsSpan(32), (short)2);
        BitConverter.TryWriteBytes(wav.AsSpan(34), (short)16);
        "data"u8.CopyTo(wav.AsSpan(36));
        BitConverter.TryWriteBytes(wav.AsSpan(40), 9600);
        File.WriteAllBytes(path, wav);

        Assert.True(AudioTagWriter.Save(path, new Dictionary<MediaTag, string>
        {
            [MediaTag.Artist] = "A; B",
            [MediaTag.Description] = "one; two; three",
        }, cover: null));

        var track = new ATL.Track(path);
        Assert.Equal("A; B", track.Artist);
        Assert.Equal("one; two; three", track.AdditionalFields["FLUENTYTDL_DESCRIPTION"]);
    }

    [Fact]
    public void ReadBack_ReportsMissingAndChangedTags_AndAcceptsEachContainersOwnNames()
    {
        Dictionary<MediaTag, string> written = new()
        {
            [MediaTag.Title] = "T", [MediaTag.AlbumArtist] = "AA", [MediaTag.Artist] = "A; B",
            [MediaTag.Description] = "one\ntwo", [MediaTag.TrackNumber] = "3", [MediaTag.VideoId] = "id",
        };
        Dictionary<string, string> found = new(StringComparer.OrdinalIgnoreCase)
        {
            ["title"] = "T", ["ALBUMARTIST"] = "AA", ["artist"] = "A;B", ["synopsis"] = "one\r\ntwo", ["track"] = "3", ["fluentytdl_video_id"] = "id",
        };
        Assert.Empty(TagReadback.FindMismatches(written, found));

        found["title"] = "Other";
        found.Remove("synopsis");
        Assert.Equal([MediaTag.Title, MediaTag.Description], TagReadback.FindMismatches(written, found));
    }

    [Fact]
    public void OmittedKinds_AreLeftOut_AndTheRestStays()
    {
        IReadOnlyDictionary<MediaTag, string> all = Tags(Video);
        IReadOnlyDictionary<MediaTag, string> some = MediaMetadataPayload.From(
            Map(Video), null, null, audioOnly: false, writeTags: true, [OptionalMetadataKind.Description, OptionalMetadataKind.SourceLink]).Tags;

        Assert.Contains(MediaTag.Description, all.Keys);
        Assert.Equal(
            all.Keys.Except([MediaTag.Description, MediaTag.SourceUrl, MediaTag.Comment]).Order(),
            some.Keys.Order());
    }

    /// <summary>"Me at the zoo" has one ready-made MP4: nothing is merged, though the plan expected MKV.</summary>
    [Theory]
    [InlineData(".MP4", ActionOwner.AppAtomicParsley)]
    [InlineData(".m4a", ActionOwner.AppAtomicParsley)]
    [InlineData(".mkv", ActionOwner.AppFfmpegMetadata)]
    [InlineData(".webm", ActionOwner.AppFfmpegMetadata)]
    [InlineData(".opus", ActionOwner.AppAtlNet)]
    [InlineData(".srt", null)]
    public void TagsAreWrittenTheWayTheActualFileNeeds(string extension, ActionOwner? writer) =>
        Assert.Equal(writer, MediaTagWriter.WriterFor(extension));
}
