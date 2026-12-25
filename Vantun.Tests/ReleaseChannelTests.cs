using XrayUI.Models;
using XrayUI.Services;
using Xunit;

namespace XrayUI.Tests;

public sealed class ReleaseChannelTests
{
    static GhRelease Release(string tag, bool preview) => new() { TagName = tag, Prerelease = preview };
    static UpdateInfo? Find(string installed, params GhRelease[] feed) =>
        VantunReleaseSelector.FindNewer(feed, Version.Parse(installed.Split('-')[0]), installed);

    [Fact] public void MatchingNumberedBetaDoesNotOfferItself() =>
        Assert.Null(Find("1.1.0-beta.1", Release("v1.1.0-beta.1", true)));
    [Fact] public void LaterBetaIterationWinsNumerically() =>
        Assert.Equal("v1.1.0-beta.10", Find("1.1.0-beta.2", Release("v1.1.0-beta.1", true),
            Release("v1.1.0-beta.10", true), Release("v1.1.0-beta.3", true))!.TagName);
    [Fact] public void StableSkipsAllPreviewChannelsEvenWhenNumberIsHigher() =>
        Assert.Null(Find("1.1.0", Release("v1.2.0-alpha", true), Release("v1.2.0-beta.1", true), Release("v1.2.0-rc.1", true)));
    [Fact] public void StableStillFindsStableBehindHigherNumberedPreview() =>
        Assert.Equal("v1.1.3", Find("1.1.0", Release("v1.2.0-beta.1", true), Release("v1.1.3", false))!.TagName);
    [Theory]
    [InlineData("1.0.13-alpha", "v1.0.14-alpha", true)]
    [InlineData("1.1.0-beta", "v1.1.0-beta.1", true)]
    [InlineData("1.1.0-beta.1", "v1.1.0-rc.1", true)]
    [InlineData("1.1.0-rc.1", "v1.1.0", false)]
    public void ExistingChannelsCanAdvance(string installed, string tag, bool preview) =>
        Assert.Equal(tag, Find(installed, Release(tag, preview))!.TagName);
}
