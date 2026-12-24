using System.Reflection;
using XrayUI.Services;

namespace XrayUI.Tests;

public class SafeDiagnosticReportTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 11, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ReportsRealFieldsWithoutEndpointIdentityOrExactTimestamp()
    {
        var input = new SafeDiagnosticSnapshot
        {
            ClientVersion = new Version(1, 0, 6, 123), CoreVersion = new Version(26, 12, 22),
            WindowsVersion = new Version(10, 0, 22631, 4012), Mode = SafeDiagnosticReport.ConfiguredMode(true, true),
            Routing = SafeDiagnosticReport.ConfiguredRouting("smart", false), CoreRunning = true,
            LastHealth = Health.NoResponse, LastCoreProblem = CoreStartupProblem.PortInUse,
            ServerCount = 14, SubscriptionCount = 2,
            LastProbe = new(SafeDiagnosticReport.ProbeCode("real"), 142, Now.AddMinutes(-5))
        };
        string value = SafeDiagnosticReport.Build(input, Now);
        Assert.Equal("vantun-diagnostics=1\nclient.version=1.0.6\ncore.version=26.12.22\nwindows.version=10.0 (build 22631)\nmode.configured=tun\nrouting.configured=smart\ncore.running=yes\nhealth.last=no-response\ncore.last-error=port-in-use\nservers.count=14\nsubscriptions.count=2\nprobe.method=proxy-get\nprobe.result=success\nprobe.elapsed-ms=142\nprobe.age=under-1h\n", value);
    }

    [Theory]
    [InlineData("https://user:FAKE_PASSWORD@private.invalid/secret?token=FAKE123")]
    [InlineData("vless://11111111-1111-4111-8111-111111111111@private.invalid")]
    [InlineData("192.0.2.42")]
    [InlineData("C:\\Users\\SyntheticUser\\config.json")]
    [InlineData("mynode\nraw-url=https://private.invalid")]
    public void UnknownInputCannotEscapeThroughRouteProbeOrError(string secret)
    {
        // The application may already possess an error object, but only its safe enum
        // is accepted here. Its node/port/detail never fit the report's input contract.
        var problem = new CoreStartupDiagnosis(CoreStartupProblem.PortInUse, secret, secret);
        var snapshot = new SafeDiagnosticSnapshot
        {
            Routing = SafeDiagnosticReport.ConfiguredRouting(secret, false), LastCoreProblem = problem.Problem,
            LastProbe = new(SafeDiagnosticReport.ProbeCode(secret), 125, Now)
        };
        string value = SafeDiagnosticReport.Build(snapshot, Now);
        Assert.DoesNotContain(secret, value);
        Assert.Contains("routing.configured=unknown\n", value);
        Assert.Contains("probe.method=unknown\nprobe.result=unknown\nprobe.elapsed-ms=n/a\n", value);
        Assert.Contains("core.last-error=port-in-use\n", value);
    }

    [Fact]
    public void UnknownAndMissingValuesDoNotInventHealthOrConnectivity()
    {
        var value = SafeDiagnosticReport.Build(new SafeDiagnosticSnapshot
        {
            ClientVersion = new Version(0,0,0), CoreVersion = new Version(123456, 0, 0),
            Mode = (DiagnosticMode)123, Routing = (DiagnosticRouting)456,
            LastHealth = (Health)789, LastCoreProblem = (CoreStartupProblem)123,
            ServerCount = -1, SubscriptionCount = int.MaxValue
        }, Now);
        foreach (var key in new[] {"client.version","core.version","windows.version","mode.configured","routing.configured","core.running","health.last","core.last-error","servers.count","subscriptions.count"})
            Assert.Contains(key + "=unknown\n", value);
        Assert.Contains("probe.result=not-recorded\n", value);
        Assert.DoesNotContain("789", value);
    }

    [Theory]
    [InlineData(-1,"timeout","n/a")]
    [InlineData(-2,"failed","n/a")]
    [InlineData(-3,"unknown","n/a")]
    [InlineData(0,"success","0")]
    [InlineData(120001,"unknown","n/a")]
    public void ProbePreservesKnownOutcomesAndRejectsFutureTimestamps(int ms, string outcome, string metric)
    {
        string value = SafeDiagnosticReport.Build(new() {LastProbe = new(DiagnosticProbe.NodeIcmp, ms, Now.AddMinutes(2))}, Now);
        Assert.Contains("probe.result="+outcome+"\n",value);
        Assert.Contains("probe.elapsed-ms="+metric+"\n",value);
        Assert.Contains("probe.age=unknown\n",value);
    }

    [Fact]
    public void NoArbitraryTextOrProfileObjectsCanBePassedIntoSnapshot()
    {
        var approved = new[] {typeof(Version),typeof(DiagnosticMode),typeof(DiagnosticRouting),typeof(bool?),
            typeof(Health?),typeof(CoreStartupProblem?),typeof(int?),typeof(DiagnosticProbeSample?)};
        var props = typeof(SafeDiagnosticSnapshot).GetProperties(BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public);
        Assert.All(props, prop => Assert.Contains(prop.PropertyType,approved));
        var sample = typeof(DiagnosticProbeSample).GetProperties(BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic);
        Assert.All(sample, prop => Assert.Contains(prop.PropertyType, new[] {typeof(DiagnosticProbe),typeof(int),typeof(DateTimeOffset?)}));
    }
}
