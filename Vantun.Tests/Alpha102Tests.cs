using System.Net;
using System.Text.Json;
using XrayUI.Models;
using XrayUI.Services;

namespace XrayUI.Tests;

public class Alpha102Tests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LegacyModeMigratesOnceAndIgnoresSubsequentCleanup(bool legacy)
    {
        Assert.True(ClientPreferences.Fresh().PreferTun);
        var prefs = new ClientPreferences();
        prefs.Normalize(legacy);
        var restored = JsonSerializer.Deserialize<ClientPreferences>(JsonSerializer.Serialize(prefs))!;
        restored.Normalize(!legacy);
        Assert.Equal(legacy, restored.PreferTun);
    }

    [Theory]
    [InlineData("Latency", "real")]
    [InlineData("Protocol", "connect")]
    [InlineData("Active", "real")]
    [InlineData("Default", "connect")]
    public void ListPreferenceSurvivesReloadWithoutMeasurements(string sort, string probe)
    {
        var p = new ClientPreferences { Sort = sort, Probe = probe, Group = "subscription-id" };
        var restored = JsonSerializer.Deserialize<ClientPreferences>(JsonSerializer.Serialize(p))!;
        restored.Normalize(false);
        Assert.Equal(sort, restored.Sort);
        Assert.Equal(probe, restored.Probe);
        Assert.Equal("subscription-id", restored.Group);
    }

    [Fact]
    public void UnknownValuesFallBack()
    {
        var p = new ClientPreferences { Sort = "999", Probe = "unknown" };
        p.Normalize(false);
        Assert.Equal("Default", p.Sort);
        Assert.Equal("real", p.Probe);
    }

    [Fact]
    public void CacheKeepsModesSeparateAndPrunesExpiredOrRemovedNodes()
    {
        var now = DateTimeOffset.UtcNow;
        var cache = new LatencyCache();
        var node = new ServerEntry { Host = "private.invalid" };
        cache.Record(node.Id, "real", 32, now);
        cache.Record(node.Id, "connect", 15, now);
        cache.Record("deleted", "real", 50, now);
        var json = JsonSerializer.Serialize(cache.Snapshot([node], now));
        Assert.DoesNotContain("private.invalid", json);
        Assert.DoesNotContain("deleted", json);
        var copy = JsonSerializer.Deserialize<LatencyCache>(json)!;
        Assert.Equal(32, copy.Read(node.Id, "real", now));
        Assert.Equal(15, copy.Read(node.Id, "connect", now));
        Assert.Null(copy.Read(node.Id, "real", now.AddMinutes(-1)));
        copy.Record(node.Id, "real", -1, now);
        Assert.Null(copy.Read(node.Id, "real", now));
        Assert.Single(copy.Results);
        Assert.Empty(copy.Snapshot([node], now.AddDays(8)).Results);
        node.LatencyMs = 45;
        node.IsCachedLatency = true;
        Assert.DoesNotContain("Latency", JsonSerializer.Serialize(node));
    }

    private sealed class Handler(Func<int, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        private int _calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => send(++_calls, token);
    }

    private static async Task<int> Measure(Func<int, CancellationToken, Task<HttpResponseMessage>> send,
        CancellationToken? token = null)
    {
        using var client = new HttpClient(new Handler(send));
        return await HttpLatencyMeasurement.MeasureAsync(client, "https://example.invalid/generate_204",
            TimeSpan.FromSeconds(2), token ?? TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task UsesOnlyTheColdRequest()
    {
        int calls = 0;
        var result = await Measure(async (_, ct) =>
        {
            calls++;
            await Task.Delay(60,ct);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        Assert.Equal(1, calls);
        Assert.True(result >= 45);
    }

    [Fact]
    public async Task TimeoutIsDifferentFromRefusalAndCaptivePortal()
    {
        Assert.Equal(-1, await Measure((_, _) => throw new TaskCanceledException()));
        Assert.Equal(-2, await Measure((_, _) => throw new HttpRequestException()));
        Assert.Equal(-2, await Measure((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))));
        Assert.Equal(-2, await Measure((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden))));
    }

    [Fact]
    public async Task CallerCancellationIsNotAProbeFailure()
    {
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Measure((_, token) =>
        {
            cts.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        }, cts.Token));
    }
}
