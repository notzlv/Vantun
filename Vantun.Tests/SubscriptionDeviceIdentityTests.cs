using System.Net;
using System.Net.Http;
using System.Text.Json;
using XrayUI.Models;
using XrayUI.Services;

namespace XrayUI.Tests;

public sealed class SubscriptionDeviceIdentityTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "zlv-hwid-test-" + Guid.NewGuid().ToString("N"));
    private string SeedPath => Path.Combine(_directory, "device");
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }

    [Fact]
    public void OptOut_DoesNotCreateFileOrSendHeaders()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/a");
        SubscriptionDeviceIdentity.AddHeaders(request, false, SeedPath);
        Assert.False(request.Headers.Contains("x-hwid"));
        Assert.False(File.Exists(SeedPath));
    }

    [Fact]
    public void OptIn_AddsValidStableIdButNotSeed()
    {
        var first = SubscriptionDeviceIdentity.GetScopedId(SeedPath, new Uri("https://example.test/a"));
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.test/b?token=synthetic");
        SubscriptionDeviceIdentity.AddHeaders(request, true, SeedPath);
        Assert.Matches("^[A-F0-9]{64}$", first);
        Assert.Equal(first, request.Headers.GetValues("x-hwid").Single());
        Assert.Equal("Windows", request.Headers.GetValues("x-device-os").Single());
        Assert.NotEqual(Convert.ToHexString(File.ReadAllBytes(SeedPath)), first);
    }

    [Fact]
    public void DifferentOriginsHaveDifferentIds()
    {
        var first = SubscriptionDeviceIdentity.GetScopedId(SeedPath, new Uri("https://example.test"));
        Assert.NotEqual(first, SubscriptionDeviceIdentity.GetScopedId(SeedPath, new Uri("https://other.test")));
        Assert.NotEqual(first, SubscriptionDeviceIdentity.GetScopedId(SeedPath, new Uri("https://example.test:8443")));
        Assert.Equal(first, SubscriptionDeviceIdentity.GetScopedId(SeedPath, new Uri("https://EXAMPLE.test:443/other")));
    }

    [Fact]
    public void CorruptSeedFailsWithoutReplacingIt()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllBytes(SeedPath, new byte[] { 1, 2 });
        Assert.Throws<IOException>(() => SubscriptionDeviceIdentity.GetScopedId(SeedPath, new Uri("https://example.test")));
        Assert.Equal(new byte[] { 1, 2 }, File.ReadAllBytes(SeedPath));
    }

    [Theory]
    [InlineData("https://example.test/other", true)]
    [InlineData("http://example.test/other", false)]
    [InlineData("https://other.test/other", false)]
    [InlineData("https://example.test:8443/other", false)]
    [InlineData("https://user@example.test/other", false)]
    public void RedirectsStayOnOriginalHttpsOrigin(string destination, bool allowed) =>
        Assert.Equal(allowed, SubscriptionDeviceIdentity.CanRedirect(new Uri("https://example.test/sub"), new Uri(destination)));

    [Fact]
    public void InsecureUrlCannotCreateDeviceIdentity()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.test/sub");
        Assert.Throws<ArgumentException>(() => SubscriptionDeviceIdentity.AddHeaders(request, true, SeedPath));
        Assert.False(request.Headers.Contains("x-hwid"));
        Assert.False(File.Exists(SeedPath));
    }

    [Fact]
    public void DeviceLimitResponseRecognized()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.Forbidden);
        response.Headers.Add("x-hwid-max-devices-reached", "true");
        Assert.True(SubscriptionDeviceIdentity.HeaderTrue(response, "x-hwid-max-devices-reached"));
        Assert.False(SubscriptionDeviceIdentity.HeaderTrue(response, "x-hwid-not-supported"));
    }

    [Fact]
    public void ConsentPersistsInSettingsButIsNotExported()
    {
        var sub = new SubscriptionEntry { SendHwid = true };
        Assert.True(JsonSerializer.Deserialize<SubscriptionEntry>(JsonSerializer.Serialize(sub))!.SendHwid);
        Assert.False(new SubscriptionEntry().SendHwid);
        Assert.False(SubscriptionPresetEntry.FromSubscription(sub).ToSubscription().SendHwid);
    }
}
