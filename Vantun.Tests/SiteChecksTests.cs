using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using XrayUI.Services;

namespace XrayUI.Tests;

public sealed class SiteChecksTests
{
    private sealed class Reply(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
            => send(req, ct);
    }

    [Theory]
    [InlineData(200, false, "Available")]
    [InlineData(200, true, "Restricted")]
    [InlineData(403, true, "Restricted")]
    [InlineData(302, false, "Redirect")]
    [InlineData(401, false, "Restricted")]
    [InlineData(429, false, "Unclear")]
    [InlineData(503, false, "Unclear")]
    public async Task ReportsFirstHttpResponseWithoutReadingBody(int code, bool challenge, string state)
    {
        using var client = new HttpClient(new Reply((req, ct) =>
        {
            Assert.Equal(HttpMethod.Get, req.Method);
            Assert.Equal("https://chatgpt.com/", req.RequestUri?.AbsoluteUri);
            Assert.True(req.Headers.CacheControl?.NoCache);
            Assert.Null(req.Headers.Authorization);
            var response = new HttpResponseMessage((HttpStatusCode)code) { Content = new NeverRead() };
            if (challenge) response.Headers.Add("cf-mitigated", "challenge");
            if (code == 302) response.Headers.Location = new Uri("https://example.org/");
            return Task.FromResult(response);
        }));
        var result = await SiteChecks.TestAsync(client, "chatgpt.com", TestContext.Current.CancellationToken);
        Assert.Equal(code, result.StatusCode);
        Assert.Equal(state, result.State.ToString());
        Assert.Equal(challenge, result.BrowserChallenge);
        Assert.True(result.ElapsedMs >= 0);
        Assert.Null(result.Error);
    }

    [Theory]
    [InlineData(200, "<html><title>Google Gemini</title><a href='https://accounts.google.com/'>Sign in</a></html>", null, "Unclear", "GeminiShell")]
    [InlineData(200, "<script>const text = \"<p>Gemini is not available in your country</p>\";</script><h1>Gemini</h1>", null, "Unclear", "GeminiShell")]
    [InlineData(200, "<!-- <h1>Sign in to use Gemini</h1> -->", null, "Unclear", "GeminiShell")]
    [InlineData(200, "<h1>Gemini isn&#39;t currently supported in your country.</h1>", null, "Restricted", "RegionRestricted")]
    [InlineData(403, "<h1>Gemini is not available in your region</h1>", null, "Restricted", "RegionRestricted")]
    [InlineData(200, "<p>You must sign in to use Gemini.</p>", null, "Restricted", "SignInRequired")]
    [InlineData(302, "", "https://accounts.google.com/ServiceLogin", "Restricted", "SignInRequired")]
    [InlineData(302, "", "https://accounts.google.com/v3/signin/identifier", "Restricted", "SignInRequired")]
    [InlineData(302, "", "https://accounts.google.com.example.org/signin/x", "Redirect", "None")]
    [InlineData(302, "", "https://gemini.google.com/", "Redirect", "None")]
    [InlineData(401, "", null, "Restricted", "SignInRequired")]
    [InlineData(403, "<title>Forbidden</title>", null, "Restricted", "None")]
    public async Task GeminiInspectsPublicPageConservatively(int code, string page, string? location,
        string expectedState, string expectedEvidence)
    {
        using var client = new HttpClient(new Reply((req, ct) =>
        {
            Assert.Equal(HttpMethod.Get, req.Method);
            Assert.Equal("https://gemini.google.com/app", req.RequestUri?.AbsoluteUri);
            Assert.Null(req.Headers.Authorization);
            Assert.False(req.Headers.Contains("Cookie"));
            Assert.Contains(req.Headers.AcceptLanguage, v => v.Value == "en");
            var r = new HttpResponseMessage((HttpStatusCode)code) { Content = new StringContent(page, Encoding.UTF8, "text/html") };
            if (location != null) r.Headers.Location = new Uri(location);
            return Task.FromResult(r);
        }));
        var result = await SiteChecks.TestAsync(client, "gemini.google.com", TestContext.Current.CancellationToken);
        Assert.Equal(expectedState, result.State.ToString());
        Assert.Equal(expectedEvidence, result.Evidence.ToString());
        Assert.Equal(code, result.StatusCode);
    }

    [Fact]
    public async Task GeminiDoesNotInspectBodyBeyondTheBoundedPrefix()
    {
        var bytes = Encoding.ASCII.GetBytes(new string(' ', SiteChecks.GeminiPrefixBytes) + "<h1>Sign in to use Gemini</h1>");
        using var client = new HttpClient(new Reply((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(Encoding.ASCII.GetString(bytes), Encoding.UTF8, "text/html")
        })));
        var result = await SiteChecks.TestAsync(client, "gemini.google.com", TestContext.Current.CancellationToken);
        Assert.Equal(SiteState.Unclear, result.State);
        Assert.Equal(SiteEvidence.GeminiShell, result.Evidence);
    }

    private sealed class NeverRead : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => throw new InvalidOperationException("Probes only need headers.");
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
    }

    [Fact]
    public async Task ReportsTransportFailureSeparatelyFromHttp()
    {
        using var client = new HttpClient(new Reply((_, _) =>
            throw new HttpRequestException(HttpRequestError.SecureConnectionError, "test")));
        var result = await SiteChecks.TestAsync(client, "github.com", TestContext.Current.CancellationToken);
        Assert.Equal(0, result.StatusCode);
        Assert.Equal(SiteState.Failed, result.State);
        Assert.Equal(CheckState.Tls, result.Error);
    }

    [Fact]
    public async Task UserCancellationDoesNotTurnIntoFailedSites()
    {
        using var ready = new CancellationTokenSource();
        using var token = new CancellationTokenSource();
        using var client = new HttpClient(new Reply(async (_, ct) =>
        {
            ready.Cancel();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new HttpResponseMessage();
        }));
        var probe = SiteChecks.TestAsync(client, "github.com", token.Token);
        Assert.True(ready.IsCancellationRequested);
        token.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe);
    }

    [Fact]
    public async Task ProductionBatchSendsAllNineHttpsHostsToChosenSocksProxyAndNeverFallsBack()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var hosts = new List<string>();
        var results = new ConcurrentDictionary<int,SiteResult>();
        async Task RecordRequests()
        {
            for (int i = 0; i < SiteChecks.Targets.Length; ++i)
            {
                using var socket = await listener.AcceptTcpClientAsync(ct);
                using var stream = socket.GetStream();
                async Task<byte[]> Read(int n)
                {
                    var bytes = new byte[n];
                    await stream.ReadExactlyAsync(bytes,ct);
                    return bytes;
                }
                var auth = await Read(2);
                Assert.Equal(5, (int)auth[0]);
                Assert.Contains((byte)0, await Read(auth[1]));
                await stream.WriteAsync(new byte[]{5,0}, ct);
                Assert.Equal(new byte[]{5,1,0,3}, await Read(4)); // CONNECT; domain resolved at the proxy.
                var len = (await Read(1))[0];
                hosts.Add(Encoding.ASCII.GetString(await Read(len)));
                Assert.Equal(new byte[]{1,187}, await Read(2)); // TCP 443
                // Deny every request. No traffic leaves the machine.
                await stream.WriteAsync(new byte[]{5,2,0,1,0,0,0,0,0,0}, ct);
            }
        }
        await Task.WhenAll(RecordRequests(), SiteChecks.RunAsync(port,
            (i,r) => Assert.True(results.TryAdd(i,r)), ct));
        Assert.Equal(SiteChecks.Targets.Select(t => t.Host).Order(), hosts.Order());
        Assert.Equal(SiteChecks.Targets.Length, results.Count);
        Assert.All(results.Values, r => { Assert.Equal(SiteState.Failed, r.State); Assert.Equal(0, r.StatusCode); });
    }
}
