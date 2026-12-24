using Xunit;
using XrayUI.Services;
using XrayUI.Models;
using System.Text.Json.Nodes;

namespace XrayUI.Tests;

public sealed class VantunSecurityTests
{
    [Fact]
    public void LanPasswordAndPortAreSafe()
    {
        var password = LanAccessPolicy.GeneratePassword();
        Assert.True(LanAccessPolicy.IsValidPassword(password));
        Assert.NotEqual(password, LanAccessPolicy.GeneratePassword());
        Assert.Equal(65534, LanAccessPolicy.LanPort(65535));
        Assert.Throws<InvalidOperationException>(() => LanAccessPolicy.BuildInbound(16890, null));
        var inbound = LanAccessPolicy.BuildInbound(16890, password);
        Assert.Equal(16891, inbound["port"]!.GetValue<int>());
        Assert.Equal("password", inbound["settings"]!["auth"]!.GetValue<string>());
        Assert.Equal(password, inbound["settings"]!["accounts"]![0]!["pass"]!.GetValue<string>());
        Assert.False(inbound["settings"]!["udp"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("0.0.0.0", true)]
    [InlineData("192.168.1.5", true)]
    public void CustomProfileCannotExposeOpenProxy(string host, bool blocked)
    {
        var config = new JsonObject { ["inbounds"] = new JsonArray(new JsonObject { ["protocol"] = "socks", ["listen"] = host, ["settings"] = new JsonObject { ["auth"] = "noauth" } }) };
        Assert.Equal(blocked, LanAccessPolicy.HasUnauthenticatedExternalProxy(config));
    }

    [Fact]
    public void CustomProtectedProxyAccepted()
    {
        var config = new JsonObject { ["inbounds"] = new JsonArray(LanAccessPolicy.BuildInbound(16890, LanAccessPolicy.GeneratePassword())) };
        Assert.False(LanAccessPolicy.HasUnauthenticatedExternalProxy(config));
    }

    [Fact]
    public void DpapiSettingsAndServersRoundTripAndMigrate()
    {
        if (!OperatingSystem.IsWindows()) return;
        const string settings = "{\"Language\":\"ru-RU\",\"Subscriptions\":[{\"Url\":\"https://example.invalid/secret-abc\"}],\"LanPassword\":\"secret-lan-pw\"}";
        Assert.True(SecureLocalConfig.ReadSettings(settings).NeedsMigration);
        string encrypted = SecureLocalConfig.ProtectSettings(settings);
        Assert.DoesNotContain("secret-abc", encrypted);
        Assert.DoesNotContain("secret-lan-pw", encrypted);
        Assert.Contains("ru-RU", encrypted);
        var result = SecureLocalConfig.ReadSettings(encrypted);
        Assert.False(result.NeedsMigration);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(settings), JsonNode.Parse(result.Json)));
        const string servers = "[{\"Password\":\"synthetic-private-key\"}]";
        Assert.True(SecureLocalConfig.ReadServers(servers).NeedsMigration);
        var encServers = SecureLocalConfig.ProtectServers(servers);
        Assert.DoesNotContain("synthetic-private-key", encServers);
        Assert.Equal(servers, SecureLocalConfig.ReadServers(encServers).Json);
        Assert.False(SecureLocalConfig.ReadServers(encServers).NeedsMigration);
    }

    [Fact]
    public void InvalidEnvelopeNeverFallsBackToEmptyServerList()
    {
        Assert.ThrowsAny<Exception>(() => SecureLocalConfig.ReadServers("{\"format\":\"vantun-dpapi-v1\",\"data\":\"not-base64\"}"));
        Assert.ThrowsAny<Exception>(() => SecureLocalConfig.ReadSettings("{\"VantunProtectedCredentials\":{\"format\":\"unexpected\",\"data\":\"abc\"}}"));
    }

    [Fact]
    public void ReleaseSelectorIgnoresDraftAndForeignOrMalformedTags()
    {
        var items = new GhRelease[]
        {
            new() { TagName = "v1.0.0-alpha", Prerelease = true },
            new() { TagName = "v1.0.1-alpha", Prerelease = true },
            new() { TagName = "v1.0.1-beta.2", Prerelease = true },
            new() { TagName = "v9.9.9", Draft = true },
            new() { TagName = "v2.0.0-alpha/../../evil", Prerelease = true },
            new() { TagName = "https://example.invalid/v99.0.0" }
        };
        var update = VantunReleaseSelector.FindNewer(items, new Version(1,0,0), "1.0.0-alpha");
        Assert.Equal("v1.0.1-beta.2", update!.TagName);
        Assert.Equal("https://github.com/notzlv/Vantun/releases/tag/v1.0.1-beta.2", update.ReleaseUrl);
        Assert.Null(VantunReleaseSelector.FindNewer(items, new Version(1,0,2), "1.0.2-alpha"));
    }

    [Fact]
    public void FinalAlphaAndFutureBetaVersionOrderingIsNumeric()
    {
        GhRelease[] releases = [new(){TagName="v1.0.9-alpha",Prerelease=true},
            new(){TagName="v1.0.10-alpha",Prerelease=true},
            new(){TagName="v1.1.0-beta.1",Prerelease=true,Draft=true}];
        var next = VantunReleaseSelector.FindNewer(releases,new Version(1,0,9),"1.0.9-alpha");
        Assert.Equal("v1.0.10-alpha",next!.TagName);
        Assert.Null(VantunReleaseSelector.FindNewer(releases,new Version(1,0,10),"1.0.10-alpha"));
        releases[2].Draft=false;
        Assert.Equal("v1.1.0-beta.1",VantunReleaseSelector.FindNewer(releases,new Version(1,0,10),"1.0.10-alpha")!.TagName);
    }
}
