using System.Net;
using System.Net.Sockets;
using XrayUI.Models;
using XrayUI.Services;

namespace XrayUI.Tests;

public class Alpha103Tests
{
    [Theory]
    [InlineData("bind: address already in use")]
    [InlineData("bind: Only one usage of each socket address is normally permitted")]
    [InlineData("socket WSAEADDRINUSE")]
    public void PortConflictsAreDistinctFromServerTimeouts(string error) =>
        Assert.Equal(CoreStartupProblem.PortInUse, CoreStartupDiagnosis.Parse(error).Problem);

    [Fact]
    public void RecoveryWaitsForRepeatedFailuresAndHasAFiniteBudget()
    {
        var policy = new RecoveryPolicy();
        Assert.Equal(RecoveryStep.Wait, policy.Observe(Health.NoResponse, true));
        Assert.Equal(RecoveryStep.Wait, policy.Observe(Health.NoResponse, true));
        foreach (var seconds in new[] {2,5,10,30,60})
        {
            Assert.Equal(RecoveryStep.Retry, policy.Observe(Health.NoResponse, true));
            Assert.Equal(seconds, policy.DelaySeconds);
            policy.Attempted();
        }
        Assert.Equal(RecoveryStep.Stop, policy.Observe(Health.NoResponse, true));
        Assert.Equal(RecoveryStep.Wait, policy.Observe(Health.Healthy, true));
        Assert.Equal(2, policy.DelaySeconds);
        Assert.Equal(RecoveryStep.Wait, policy.Observe(Health.TunMissing, true));
    }

    [Fact]
    public void LossOfLinkPausesRecoveryAndManualModeNeverRestarts()
    {
        var policy = new RecoveryPolicy();
        Assert.Equal(RecoveryStep.Retry, policy.Observe(Health.CoreExited, true));
        policy.Attempted();
        for (int i = 0; i < 20; i++)
            Assert.Equal(RecoveryStep.Wait, policy.Observe(Health.Offline, true));
        Assert.Equal(5, policy.DelaySeconds);
        Assert.Equal(RecoveryStep.Stop, policy.Observe(Health.CoreExited, false));
        Assert.Equal(RecoveryStep.Wait, policy.Observe(Health.NoResponse, false));
        Assert.False(ClientPreferences.Fresh().AutoRecover);
    }

    [Fact]
    public void AliasGroupingOnlySharesIdenticalShadowsocksOutbounds()
    {
        ServerEntry Node(string name) => new() { Name = name, Host = "example.invalid", Port = 443,
            Protocol = "ss", Password = "test", Encryption = "chacha20-ietf-poly1305" };
        var aliases = Enumerable.Range(1,12).Select(i => Node($"Auto {i}")).ToList();
        var different = Node("different");
        different.Password = "other";
        var mask = Node("mask");
        mask.Finalmask = "{}";
        var a = Node("first");
        var b = Node("second");
        a.Protocol = b.Protocol = "vless";
        var groups = ProbeGroups.Create([..aliases, different, mask, a, b]);
        Assert.Equal(5, groups.Count);
        Assert.Equal(12, groups[aliases[0]].Count);
    }

    [Theory]
    [InlineData("https://check.example.org/generate_204",true)]
    [InlineData("http://check.example.org/generate_204",true)]
    [InlineData("https://check.example.org/generate_204?key=private",false)]
    [InlineData("http://127.0.0.1/generate_204",false)]
    [InlineData("http://[::1]/generate_204",false)]
    [InlineData("https://example.local/generate_204",false)]
    [InlineData("https://name:password@example.org/generate_204",false)]
    [InlineData("https://example.org:8080/generate_204",false)]
    [InlineData("file:///etc/hosts",false)]
    public void EntryAddressRules(string value, bool allowed)
        => Assert.Equal(allowed, ConnectionChecks.EntryUrl(value) != null);

    [Fact]
    public void SearchCombinesTermsWithoutCaseOrOrderDependence()
    {
        Assert.True(SettingsSearch.Matches("Приложения и системный ПРОКСИ", "прокси  систем"));
        Assert.False(SettingsSearch.Matches("DNS", "port DNS"));
        Assert.True(SettingsSearch.Matches("DNS", "  "));
    }

    private sealed class Response(HttpStatusCode code, HttpMethod expected) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Assert.Equal(expected, message.Method);
            return Task.FromResult(new HttpResponseMessage(code));
        }
    }

    [Fact]
    public async Task HeadSuccessAndExternalDenialAreSeparateResults()
    {
        var token = TestContext.Current.CancellationToken;
        using var entry = new HttpClient(new Response(HttpStatusCode.NoContent, HttpMethod.Head));
        using var blocked = new HttpClient(new Response(HttpStatusCode.Forbidden, HttpMethod.Get));
        Assert.True((await ConnectionChecks.RequestAsync(entry, "https://example.org/generate_204",token,true)).Success);
        Assert.Equal(new CheckResult(CheckState.Http,403),
            await ConnectionChecks.RequestAsync(blocked,ConnectionChecks.Primary,token));
        Assert.Equal(CheckState.Tls, CheckResult.Error(new HttpRequestException(HttpRequestError.SecureConnectionError)).State);
        Assert.Equal(CheckState.Dns, CheckResult.Error(new SocketException((int)SocketError.HostNotFound)).State);
    }

    [Fact]
    public async Task CancellationIsNotAHealthFailure()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        using var stub = new HttpClient(new Response(HttpStatusCode.NoContent, HttpMethod.Get));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ConnectionChecks.RequestAsync(stub, ConnectionChecks.Primary, cancel.Token));
    }
}
