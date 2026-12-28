using FluentYTDL.Core.Download;
using Xunit;

namespace FluentYTDL.Core.Tests;

/// <summary>File names that keep the videos of a playlist in order.</summary>
public sealed class ListNumberingTests
{
    private const string Title = "%(title)s.%(ext)s";

    [Theory]
    [InlineData(Title, 1, 12, "01 - %(title)s.%(ext)s")]
    [InlineData(Title, 7, 120, "007 - %(title)s.%(ext)s")]
    [InlineData("%(uploader)s/%(title)s.%(ext)s", 3, 3, "%(uploader)s/03 - %(title)s.%(ext)s")]
    [InlineData(Title, null, 12, Title)]
    public void NumberGoesInFrontOfTheFileName(string template, int? position, int last, string expected) =>
        Assert.Equal(expected, ListNumbering.Apply(template, position, last));
}
