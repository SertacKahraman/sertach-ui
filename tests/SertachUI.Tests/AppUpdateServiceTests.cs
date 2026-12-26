using SertachUI.Services;
using Xunit;

namespace SertachUI.Tests;

public sealed class AppUpdateServiceTests
{
    [Theory]
    [InlineData("v2.0.0", 2, 0, 0)]
    [InlineData("2.1.3", 2, 1, 3)]
    [InlineData("v1.0.10", 1, 0, 10)]
    public void TryParseReleaseVersion_ParsesValidTags(string tag, int major, int minor, int build)
    {
        Assert.True(AppUpdateService.TryParseReleaseVersion(tag, out var ver));
        Assert.Equal(new Version(major, minor, build), new Version(ver.Major, ver.Minor, ver.Build));
    }

    [Theory]
    [InlineData("")]
    [InlineData("nightly")]
    [InlineData("v")]
    [InlineData("release-abc")]
    public void TryParseReleaseVersion_RejectsInvalidTags(string tag)
    {
        Assert.False(AppUpdateService.TryParseReleaseVersion(tag, out _));
    }
}
