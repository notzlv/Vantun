using System;
using System.Text.Json.Nodes;
using XrayUI.Models;

namespace XrayUI.Services;

/// <summary>Xray 26.12 removed legacy nested settings.servers/settings.vnext.
/// Generate the official flat outbound schema. See infra/conf at v26.12.22.</summary>
internal static class CoreOutboundSettings
{
    internal static bool IsSupported(string? protocol) =>
        protocol?.ToLowerInvariant() is "ss" or "vless" or "vmess" or "trojan" or "hysteria2" or "socks" or "http" or "wireguard";
    private static JsonObject Address(ServerEntry server) =>
        new() { ["address"] = server.Host, ["port"] = server.Port };

    internal static JsonObject Shadowsocks(ServerEntry server)
    {
        var settings = Address(server);
        settings["method"] = server.Encryption;
        settings["password"] = server.Password;
        return settings;
    }

    internal static JsonObject Vmess(ServerEntry server)
    {
        var settings = Address(server);
        settings["id"] = server.Uuid;
        settings["security"] = "auto";
        return settings;
    }

    internal static JsonObject Vless(ServerEntry server)
    {
        var settings = Address(server);
        settings["id"] = server.Uuid;
        settings["encryption"] = string.IsNullOrEmpty(server.VlessEncryption) ? "none" : server.VlessEncryption;
        if (!string.IsNullOrWhiteSpace(server.Flow)) settings["flow"] = server.Flow;
        return settings;
    }

    internal static JsonObject UserPassword(ServerEntry server)
    {
        var settings = Address(server);
        if (!string.IsNullOrWhiteSpace(server.Username) || !string.IsNullOrWhiteSpace(server.Password))
        {
            settings["user"] = server.Username;
            settings["pass"] = server.Password;
        }
        return settings;
    }
}