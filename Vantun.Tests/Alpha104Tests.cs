using System.Net;
using XrayUI.Services;
using XrayUI.Models;

namespace XrayUI.Tests;

public class Alpha104Tests
{
    [Theory]
    [InlineData("🇳🇱 Автовыбор", "nl")]
    [InlineData("Германия 12", "de")]
    [InlineData("Амстердам", "nl")]
    [InlineData("US-01", "us")]
    [InlineData("Finland 02", "fi")]
    [InlineData("AI 02", null)]
    [InlineData("Нейросети", null)]
    public void FlagsFollowName(string name,string? expected)
        => Assert.Equal(expected, CountryFlag.Code(name));

    [Theory]
    [InlineData(200, "Available")]
    [InlineData(403, "Restricted")]
    [InlineData(302, "Redirect")]
    [InlineData(429, "Unclear")]
    [InlineData(0, "Failed")]
    public void HttpResultsStayDistinct(int code,string expected)
        => Assert.Equal(expected,SiteChecks.Classify(code).ToString());

    [Fact]
    public void LegacyWarmResultsAreNotReused()
    {
        var cache = new LatencyCache();
        var now = DateTimeOffset.UtcNow;
        cache.Results["real:node"] = new(1,now);
        Assert.Null(cache.Read("node","real",now));
        cache.Record("node","real",47,now);
        Assert.Equal(47,cache.Read("node","real",now));
    }

    private sealed class VerifyGet : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token)
        {
            Assert.Equal(HttpMethod.Get,req.Method);
            Assert.True(req.Headers.ConnectionClose);
            Assert.True(req.Headers.CacheControl?.NoCache);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        }
    }

    [Fact]
    public async Task GetRequestsFreshConnection()
    {
        using var client = new HttpClient(new VerifyGet());
        Assert.True(await HttpLatencyMeasurement.MeasureAsync(client,ConnectionChecks.Primary,
            TimeSpan.FromSeconds(2),TestContext.Current.CancellationToken) >= 0);
    }
}
