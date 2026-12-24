using XrayUI.Models;
using XrayUI.Services;

namespace XrayUI.Tests;

public sealed class CoreOutboundSettingsTests
{
    private static ServerEntry Sample() => new()
    {
        Host = "example.invalid", Port = 443, Uuid = "11111111-1111-4111-8111-111111111111",
        Encryption = "aes-128-gcm", Password = "synthetic", Username = "sample", Flow = "xtls-rprx-vision"
    };

    [Theory]
    [InlineData("vless", true)]
    [InlineData("ss", true)]
    [InlineData("anytls", false)]
    [InlineData("unknown", false)]
    public void OfficialCoreProtocolSupport(string protocol, bool expected) =>
        Assert.Equal(expected, CoreOutboundSettings.IsSupported(protocol));

    [Fact]
    public void FlatVless()
    {
        var value = CoreOutboundSettings.Vless(Sample());
        Assert.Equal("example.invalid", value["address"]!.GetValue<string>());
        Assert.Equal(443, value["port"]!.GetValue<int>());
        Assert.Equal("none", value["encryption"]!.GetValue<string>());
        Assert.Equal("xtls-rprx-vision", value["flow"]!.GetValue<string>());
        Assert.Null(value["vnext"]);
    }

    [Fact]
    public void FlatVmess()
    {
        var value = CoreOutboundSettings.Vmess(Sample());
        Assert.Equal("11111111-1111-4111-8111-111111111111", value["id"]!.GetValue<string>());
        Assert.Null(value["vnext"]);
    }

    [Fact]
    public void FlatShadowsocks()
    {
        var value = CoreOutboundSettings.Shadowsocks(Sample());
        Assert.Equal("aes-128-gcm", value["method"]!.GetValue<string>());
        Assert.Equal("synthetic", value["password"]!.GetValue<string>());
        Assert.Null(value["servers"]);
    }

    [Fact]
    public void FlatSocksHttpAuth()
    {
        var value = CoreOutboundSettings.UserPassword(Sample());
        Assert.Equal("sample", value["user"]!.GetValue<string>());
        Assert.Equal("synthetic", value["pass"]!.GetValue<string>());
        Assert.Null(value["servers"]);
    }
}