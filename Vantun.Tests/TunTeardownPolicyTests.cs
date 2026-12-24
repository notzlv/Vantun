using XrayUI.Services;

namespace XrayUI.Tests;

public class TunTeardownPolicyTests
{
    [Fact]
    public void NoReceiptCannotTriggerCleanup() =>
        Assert.Equal(TunMarkerDisposition.NoMarker, TunTeardownPolicy.Classify(null));

    [Theory]
    [InlineData("")]
    [InlineData("example.invalid")]
    [InlineData("192.0.2.1")]
    [InlineData("0.0.0.0/1")]
    [InlineData("128.0.0.0/1")]
    [InlineData("2001:db8::1")]
    [InlineData("xray-tun")]
    [InlineData("physical-adapter")]
    public void LegacyMarkerOnlyAuthorizesRetiringLocalMetadata(string marker) =>
        Assert.Equal(TunMarkerDisposition.DiscardUnprovenMarker, TunTeardownPolicy.Classify(marker));

    [Fact]
    public void MigrationIsIdempotentAndDoesNotLogServerAddress()
    {
        const string privateName = "private-user-host.invalid";
        string? stored = privateName;
        int writes = 0;
        var log = new List<string>();
        void Forget() { stored = null; writes++; }
        Assert.Equal(TunMarkerDisposition.DiscardUnprovenMarker,
            TunTeardownPolicy.RetireLegacyMarker(stored, Forget, log.Add));
        Assert.Equal(TunMarkerDisposition.NoMarker,
            TunTeardownPolicy.RetireLegacyMarker(stored, Forget, log.Add));
        Assert.Equal(1, writes);
        Assert.DoesNotContain(privateName, Assert.Single(log));
    }

    [Fact]
    public void LoggingFailureDoesNotRepeatOrEscalateCleanup()
    {
        string? stored = "synthetic.invalid";
        Assert.Equal(TunMarkerDisposition.DiscardUnprovenMarker,
            TunTeardownPolicy.RetireLegacyMarker(stored, () => stored = null, _ => throw new IOException("synthetic")));
        Assert.Null(stored);
    }

    [Fact]
    public async Task ReapplyAwaitsOwnedCoreBeforeReleasingMetadata()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new List<string>();
        var teardown = TunTeardownPolicy.StopThenReleaseAsync(
            async () => { order.Add("stopping"); await gate.Task; order.Add("stopped"); },
            () => { order.Add("release"); return Task.CompletedTask; });
        Assert.Equal(new[] { "stopping" }, order);
        gate.SetResult();
        await teardown;
        Assert.Equal(new[] { "stopping", "stopped", "release" }, order);
    }

    [Fact]
    public async Task FailedStopDoesNotReportMetadataReleased()
    {
        bool released = false;
        await Assert.ThrowsAsync<IOException>(() => TunTeardownPolicy.StopThenReleaseAsync(
            () => Task.FromException(new IOException("synthetic")), () => { released = true; return Task.CompletedTask; }));
        Assert.False(released);
    }
}