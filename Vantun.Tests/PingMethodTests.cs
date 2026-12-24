using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using XrayUI.Models;
using XrayUI.Services;

namespace XrayUI.Tests;

public class PingMethodTests
{
    [Theory]
    [InlineData("real", true)]
    [InlineData("head", true)]
    [InlineData("connect", false)]
    [InlineData("icmp", false)]
    public void StoredChoiceKeepsItsOwnRouteAndCache(string mode, bool viaProxy)
    {
        var p = new ClientPreferences { Probe = mode };
        p = JsonSerializer.Deserialize<ClientPreferences>(JsonSerializer.Serialize(p))!;
        p.Normalize(false);
        Assert.Equal(mode, p.Probe);
        Assert.Equal(viaProxy, ProbeMethods.ViaProxy(mode));
        var c = new LatencyCache();
        var n = new ServerEntry { Id = "test" };
        var now = DateTimeOffset.UtcNow;
        c.Record(n.Id, mode, 21, now);
        var snap = c.Snapshot([n], now);
        foreach (var choice in ProbeMethods.All)
            Assert.Equal(choice == mode ? (int?)21 : null, snap.Read(n.Id, choice, now));
    }

    [Fact]
    public void OldMixedTcpIcmpCacheDoesNotAppearAsTcp()
    {
        var c = new LatencyCache();
        var now = DateTimeOffset.UtcNow;
        c.Results["connect:test"] = new(2, now);
        Assert.Null(c.Read("test", "connect", now));
        Assert.False(ProbeMethods.TcpApplicable("Hysteria2"));
        Assert.False(ProbeMethods.TcpApplicable("wireguard"));
        Assert.True(ProbeMethods.TcpApplicable("vless"));
    }

    private sealed class FakeHttp(bool head, HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(head ? HttpMethod.Head : HttpMethod.Get, request.Method);
            Assert.True(request.Headers.ConnectionClose);
            Assert.True(request.Headers.CacheControl?.NoCache);
            return Task.FromResult(new HttpResponseMessage(status));
        }
    }

    [Theory]
    [InlineData(true, 204, true)]
    [InlineData(false, 204, true)]
    [InlineData(true, 405, false)]
    [InlineData(true, 200, false)]
    [InlineData(false, 403, false)]
    public async Task ProxyMethodUsesExpectedVerbAndMustSee204(bool head, int status, bool ok)
    {
        using var c = new HttpClient(new FakeHttp(head,(HttpStatusCode)status));
        var ms = await HttpLatencyMeasurement.MeasureAsync(c, "https://unit.invalid/generate_204",
            TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken, head);
        Assert.Equal(ok, ms >= 0);
    }

    [Fact]
    public async Task TcpMeasuresLoopbackPortNotHttp()
    {
        using var l = new TcpListener(IPAddress.Loopback,0);
        l.Start();
        var r = await new TcpConnectProbeService().ProbeAsync("127.0.0.1", ((IPEndPoint)l.LocalEndpoint).Port,
            TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.Equal(LatencyProbeStatus.Success, r.Status);
        Assert.True(r.Milliseconds >= 0);
    }

    [Fact]
    public async Task IcmpMeasuresLoopbackHost()
    {
        var r = await new PingProbeService().ProbeAsync("127.0.0.1",TimeSpan.FromSeconds(2),TestContext.Current.CancellationToken);
        Assert.Equal(LatencyProbeStatus.Success, r.Status);
        Assert.True(r.Milliseconds >= 0);
    }
}
