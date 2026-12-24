using System;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace XrayUI.Services;

internal static class LanAccessPolicy
{
    public const string Username = "vantun";
    public static string GeneratePassword() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
    public static bool IsValidPassword(string? password) => password is { Length: 32 } && System.Linq.Enumerable.All(password, char.IsAsciiHexDigit);
    public static int LanPort(int localPort) => localPort is >= 1024 and <= 65535
        ? (localPort == 65535 ? 65534 : localPort + 1)
        : throw new ArgumentOutOfRangeException(nameof(localPort));

    public static JsonObject BuildInbound(int localPort, string? password)
    {
        if (!IsValidPassword(password)) throw new InvalidOperationException("LAN requires authenticated access. Turn LAN on again to generate a password.");
        return new JsonObject
        {
            ["tag"] = "vantun-lan-in", ["protocol"] = "socks", ["listen"] = "0.0.0.0", ["port"] = LanPort(localPort),
            ["settings"] = new JsonObject
            {
                ["auth"] = "password", ["accounts"] = new JsonArray(new JsonObject { ["user"] = Username, ["pass"] = password }),
                // No unauthenticated UDP access; TCP SOCKS and HTTP both require the account.
                ["udp"] = false
            },
            ["sniffing"] = XrayInboundSniffing.Create()
        };
    }

    private static string? AsString(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out string? value) ? value : null;
    private static bool IsLoopback(string? host) => host != null && (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address)));

    // Custom profiles must not bypass the UI's authenticated LAN protection.
    public static bool HasUnauthenticatedExternalProxy(JsonObject config)
    {
        if (config["inbounds"] is not JsonArray inbounds) return false;
        foreach (var node in inbounds)
        {
            if (node is not JsonObject inbound) continue;
            var protocol = AsString(inbound["protocol"]);
            if (!(protocol is "socks" or "http" or "mixed") || IsLoopback(AsString(inbound["listen"]))) continue;
            if (inbound["settings"] is not JsonObject settings) return true;
            if (protocol != "http" && AsString(settings["auth"]) != "password") return true;
            if (settings["accounts"] is not JsonArray accounts || accounts.Count == 0) return true;
            foreach (var account in accounts)
                if (account is not JsonObject a || string.IsNullOrWhiteSpace(AsString(a["user"])) || string.IsNullOrWhiteSpace(AsString(a["pass"]))) return true;
        }
        return false;
    }
}
