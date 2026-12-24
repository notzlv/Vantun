using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using XrayUI.Models;
using XrayUI.Services;

namespace XrayUI.Tests;

public sealed class SiteCatalogTests
{
    [Fact]
    public void ExistingUsersKeepExactlyNineUntilTheyExplicitlyChooseOthers()
    {
        Assert.Equal(new[]{"Google","YouTube","ChatGPT","Claude","Discord","GitHub","Gemini","Telegram","Reddit"},
            SiteCatalog.Selected(new()).Select(t=>t.Name));
        Assert.Equal(23,SiteCatalog.BuiltIns.Length);
        Assert.Equal(23,SiteCatalog.BuiltIns.DistinctBy(t=>t.Id).Count());
        Assert.All(SiteCatalog.BuiltIns,t=>{Assert.Equal("https",t.Url.Scheme);Assert.Empty(t.Url.UserInfo);Assert.False(t.Custom);});
    }
    [Fact]
    public void RoundTripSelectionAndCustomListIsBounded()
    {
        Assert.True(SiteCatalog.TryCustom("https://WWW.wikipedia.org/wiki/Main_Page",out var custom));
        var p=new ClientPreferences{VisibleSiteIds=["dockerhub","openaiapi",custom.Id,"invalid-id"],
            CustomSiteUrls=[custom.Url.AbsoluteUri,..Enumerable.Range(1,15).Select(i=>$"https://h{i}.wikipedia.org/")]};
        var copy=JsonSerializer.Deserialize<ClientPreferences>(JsonSerializer.Serialize(p))!;
        Assert.Equal(new[]{"OpenAI API","Docker Hub",custom.Name},SiteCatalog.Selected(copy).Select(t=>t.Name));
        Assert.Equal(SiteCatalog.MaxCustom,SiteCatalog.All(copy).Count(t=>t.Custom));
        copy.VisibleSiteIds=[];Assert.Empty(SiteCatalog.Selected(copy));
    }

    [Theory]
    [InlineData("http://public.org/")] [InlineData("https://user:pwd@public.org/")] [InlineData("https://@public.org/")]
    [InlineData("https://127.0.0.1/")] [InlineData("https://2130706433/")] [InlineData("https://[::1]/")]
    [InlineData("https://localhost/")] [InlineData("https://switch.local/")] [InlineData("https://router.home.arpa/")]
    [InlineData("https://public.org:8080/")] [InlineData("https://public.org/a?token=secret")]
    [InlineData("https://public.org/a#x")] [InlineData("https://bad_host.org/")] [InlineData("file:///tmp/a")]
    [InlineData("https://dns.invalid/")] [InlineData("https://foo.org/a%0db")]
    public void RejectsUnapprovedDestinations(string value) => Assert.False(SiteCatalog.TryCustom(value,out _));

    [Theory]
    [InlineData("0.0.0.0")] [InlineData("127.0.0.1")] [InlineData("100.64.0.1")] [InlineData("169.254.169.254")]
    [InlineData("198.19.0.1")] [InlineData("192.168.1.2")] [InlineData("172.19.1.1")] [InlineData("10.1.2.3")]
    [InlineData("224.0.0.2")] [InlineData("::ffff:127.0.0.1")] [InlineData("::1")] [InlineData("fe80::a")]
    [InlineData("fc00::1")] [InlineData("64:ff9b::7f00:1")] [InlineData("2002:7f00:1::")] [InlineData("2001:db8::1")]
    public void NonPublicOrSpecialAnswersAreDenied(string answer)=>Assert.False(SiteCatalog.IsPublic(IPAddress.Parse(answer)));

    private sealed class DnsStub(HttpMessageHandler transport):DelegatingHandler(transport)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct) =>
            req.RequestUri!.Host=="dns.google" ? Task.FromResult(Answer("1.1.1.1")) : base.SendAsync(req,ct);
    }

    [Fact]
    public async Task RealSocksReceivesOnlyPinnedIpAndRealTlsHelloUsesOriginalDomain()
    {
        // Only two loopback sockets exist: the fake SOCKS server acknowledges CONNECT
        // without ever opening an outbound socket. TLS is deliberately stopped after ClientHello;
        // no certificate callbacks or OS trust settings are changed.
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(10));var ct=budget.Token;
        using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        var port=((IPEndPoint)listener.LocalEndpoint).Port;
        string? helloName=null;
        async Task Serve()
        {
            using var peer=await listener.AcceptTcpClientAsync(ct);using var s=peer.GetStream();
            async Task<byte[]> Read(int n){var b=new byte[n];await s.ReadExactlyAsync(b,ct);return b;}
            var hello=await Read(2);Assert.Equal((byte)5,hello[0]);Assert.Contains((byte)0,await Read(hello[1]));
            await s.WriteAsync(new byte[]{5,0},ct);
            Assert.Equal(new byte[]{5,1,0,1},await Read(4)); // IPv4, not a second DNS lookup
            Assert.Equal(new byte[]{1,1,1,1,1,187},await Read(6)); // pinned IP:443
            await s.WriteAsync(new byte[]{5,0,0,1,127,0,0,1,1,187},ct);
            using var ssl=new SslStream(s);
            await Assert.ThrowsAnyAsync<Exception>(()=>ssl.AuthenticateAsServerAsync((_,h,_,_)=>
            {
                helloName=h.ServerName;
                throw new AuthenticationException("Synthetic end of handshake after ClientHello.");
            },null,ct));
        }
        using var via=new HttpClient(new DnsStub(new SocketsHttpHandler {
            Proxy=new WebProxy($"socks5://127.0.0.1:{port}"),UseProxy=true,UseCookies=false,AllowAutoRedirect=false
        }));
        Assert.True(SiteCatalog.TryCustom("https://public.org/smoke",out var target));
        var server=Serve();var result=await SiteChecks.TestAsync(via,target,ct);await server;
        Assert.Equal("public.org",helloName);Assert.Equal(SiteState.Failed,result.State);
    }

    private sealed class Probe(Func<HttpRequestMessage,HttpResponseMessage> fn):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)=>Task.FromResult(fn(req));
    }
    private static HttpResponseMessage Answer(params string[] addresses)=>new(HttpStatusCode.OK)
    {Content=new StringContent(JsonSerializer.Serialize(new{Status=0, Answer=addresses.Select(ip=>new{type=ip.Contains(':')?28:1,data=ip})}),Encoding.UTF8,"application/dns-json")};

    [Fact]
    public async Task ConnectsToVerifiedLiteralAndUsesHostnameForTlsAndHttp()
    {
        Assert.True(SiteCatalog.TryCustom("https://public.org/test",out var t));
        int lookups=0,gets=0;
        using var via=new HttpClient(new Probe(req=>
        {
            if(req.RequestUri!.Host=="dns.google"){lookups++;return Answer("1.1.1.1");}
            gets++;Assert.Equal("https://1.1.1.1/test",req.RequestUri.AbsoluteUri);
            Assert.Equal("public.org",req.Headers.Host);Assert.Null(req.Headers.Authorization);Assert.Equal(HttpMethod.Get,req.Method);
            return new(HttpStatusCode.OK);
        }));
        Assert.Equal(SiteState.Available,(await SiteChecks.TestAsync(via,t,TestContext.Current.CancellationToken)).State);
        Assert.Equal(1,lookups);Assert.Equal(1,gets);
    }

    [Theory]
    [InlineData("127.0.0.1")] [InlineData("169.254.0.1")] [InlineData("192.168.9.3")]
    public async Task RejectsMixedPrivateAnswersWithoutContactingTarget(string privateIp)
    {
        Assert.True(SiteCatalog.TryCustom("https://public.org/",out var t));
        using var via=new HttpClient(new Probe(req=>{Assert.Equal("dns.google",req.RequestUri!.Host);return Answer("1.1.1.1",privateIp);}));
        var r=await SiteChecks.TestAsync(via,t,TestContext.Current.CancellationToken);Assert.Equal(SiteEvidence.CustomNotPublic,r.Evidence);Assert.Equal(0,r.StatusCode);
    }

    [Fact]
    public async Task OversizeDnsResponseDoesNotSendRequestToSite()
    {
        Assert.True(SiteCatalog.TryCustom("https://public.org/",out var t));
        using var via=new HttpClient(new Probe(req=>{Assert.Equal("dns.google",req.RequestUri!.Host);return new(HttpStatusCode.OK){Content=new ByteArrayContent(new byte[16385])};}));
        Assert.Equal(SiteEvidence.CustomNotPublic,(await SiteChecks.TestAsync(via,t,TestContext.Current.CancellationToken)).Evidence);
    }
}
