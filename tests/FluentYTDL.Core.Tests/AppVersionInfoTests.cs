using FluentYTDL.Core.Runtime;

namespace FluentYTDL.Core.Tests;

public sealed class AppVersionInfoTests
{
    [Theory]
    [InlineData("4.0.0-beta.1+3007c1e", "4.0.0-beta.1")]
    [InlineData("4.0.0", "4.0.0")]
    public void KeepsThePreviewPart_AndDropsTheCommit(string full, string shown) =>
        Assert.Equal(shown, AppVersionInfo.WithoutBuildDetails(full));

    [Fact]
    public void Current_IsTheVersionSetForTheProject_NotTheDefault() =>
        Assert.StartsWith("4.", AppVersionInfo.Current);
}
