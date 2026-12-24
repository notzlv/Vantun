using System.Text.Json.Serialization;
using XrayUI.Models;
using XrayUI.Services;

namespace XrayUI.Tests;

[JsonSerializable(typeof(ServerEntry))]
internal partial class SiteSelectionFixtureContext : JsonSerializerContext { }

public sealed class SiteSelectionIdentityTests
{
    private static ServerEntry Server(string id) => new() { Id = id, Host = "example.invalid", Port = 443, Protocol = "vless" };
    private static string? Key(ServerEntry? s, ServerEntry? entry=null, ServerEntry? exit=null)
        => SiteSelectionIdentity.Capture(s,entry,exit, SiteSelectionFixtureContext.Default.ServerEntry);

    [Fact]
    public void PingRefreshAndPresentationCannotChangeSiteResultsOwner()
    {
        var s = Server("row-1");
        var before = Key(s);
        s.LatencyMs = 77;
        s.IsTestingLatency = true;
        s.IsCachedLatency = true;
        s.IsActive = true;
        s.IsFavorite = true;
        s.Name = "Renamed row";
        s.SubscriptionId = "new group";
        s.RefreshProtocolColor();
        Assert.Equal(before, Key(s));
    }

    [Fact]
    public void EquivalentRehydratedRowMatchesButAnotherRowOrNoSelectionDoesNot()
    {
        Assert.Equal(Key(Server("a")),Key(Server("a")));
        Assert.NotEqual(Key(Server("a")),Key(Server("b")));
        Assert.Null(Key(null));
    }

    [Fact]
    public void EndpointAndOtherConnectionSettingsInvalidateEvenWithSameRowId()
    {
        var s = Server("a");
        var original = Key(s);
        s.Port = 80;
        Assert.NotEqual(original, Key(s));
        s.Port = 443;
        s.WsHost = "cdn.example.invalid";
        Assert.NotEqual(original, Key(s));
        s.WsHost = "";
        s.Password = "synthetic-test-only";
        Assert.NotEqual(original, Key(s));
        s.Password = "";
        s.AllowInsecure = true;
        Assert.NotEqual(original, Key(s));
    }

    [Fact]
    public void ChainHopsAreIncludedButTheirPingsAreNot()
    {
        var chain = Server("chain"); chain.Protocol="chain"; chain.ChainEntryServerId="a"; chain.ChainExitServerId="b";
        var a=Server("a"); var b=Server("b");
        var original=Key(chain,a,b);
        a.LatencyMs=100; b.IsTestingLatency=true;
        Assert.Equal(original,Key(chain,a,b));
        b.Path="/new";
        Assert.NotEqual(original,Key(chain,a,b));
        Assert.NotEqual(original,Key(chain,null,b));
        Assert.NotEqual(original,Key(chain,b,a));
    }
}
