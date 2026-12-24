using XrayUI.Services;

namespace XrayUI.Tests;
public class ProbePathGuardTests
{
    [Fact]
    public void NativeAdapterEvidenceMatchesWindowsAbiAndRejectsInvalidId()
    {
        Assert.Equal(1352, XrayUI.Helpers.ProbePhysicalInterface.NativeRowSize);
        Assert.False(XrayUI.Helpers.ProbePhysicalInterface.IsVerified("not-an-interface-guid"));
        if (OperatingSystem.IsWindows())
            Assert.False(XrayUI.Helpers.ProbePhysicalInterface.IsVerified(Guid.Empty.ToString()));
    }

    [Fact]
    public void UnmeasurableIsNotDisplayedAsTimeoutOrFailure()
    {
        var node = new XrayUI.Models.ServerEntry { LatencyMs = ProbePathGuard.Unmeasurable };
        Assert.Equal("Latency_NotMeasured", node.LatencyText);
    }

    [Theory]
    [InlineData(true, null, "vless", false)]
    [InlineData(true, " ", "vless", false)]
    [InlineData(true, "auto", "vless", false)]
    [InlineData(true, "Ethernet", "wireguard", false)]
    [InlineData(true, "Ethernet", "WireGuard", false)]
    [InlineData(true, "Ethernet", null, false)]
    [InlineData(true, "Wi-Fi", "vless", true)]
    [InlineData(false, null, "wireguard", true)]
    [InlineData(false, null, "vless", true)]
    public void RequiresPinnablePhysicalFirstHopOnlyWhileTunOwnsRoute(bool tun, string? egress, string? firstHop, bool expected)
        => Assert.Equal(expected, ProbePathGuard.CanMeasure(tun, egress, firstHop));
}
