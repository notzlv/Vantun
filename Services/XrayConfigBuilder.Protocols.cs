using System;
using System.Linq;
using System.Collections.Generic;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using XrayUI.Helpers;
using XrayUI.Models;

namespace XrayUI.Services
{
    public static partial class XrayConfigBuilder
    {
        private static JsonObject BuildProxyOutbound(ServerEntry server, string tag)
        {
            return server.Protocol.ToLowerInvariant() switch
            {
                "vmess" => BuildVmessOutbound(server, tag),
                "vless" => BuildVlessOutbound(server, tag),
                "hysteria2" => BuildHysteria2Outbound(server, tag),
                "trojan" => BuildTrojanOutbound(server, tag),
                "ss" => BuildSsOutbound(server, tag),
                "socks" => BuildSocksOutbound(server, tag),
                "http" => BuildHttpOutbound(server, tag),
                "wireguard" => BuildWireguardOutbound(server, tag),
                _ => throw new InvalidOperationException(Loc.GetString("Subscription_UnsupportedProtocol"))
            };
        }

        private static JsonObject BuildSsOutbound(ServerEntry server, string tag)
        {
            var outbound = new JsonObject
            {
                ["tag"] = tag,
                ["protocol"] = "shadowsocks",
                ["settings"] = CoreOutboundSettings.Shadowsocks(server),
                ["streamSettings"] = new JsonObject { ["network"] = "tcp" }
            };
            ApplyFinalmask((JsonObject)outbound["streamSettings"]!, server);
            return outbound;
        }

        private static JsonObject BuildVmessOutbound(ServerEntry server, string tag) =>
            new JsonObject
            {
                ["tag"] = tag,
                ["protocol"] = "vmess",
                ["settings"] = CoreOutboundSettings.Vmess(server),
                ["streamSettings"] = BuildStreamSettings(server)
            };

        private static JsonObject BuildVlessOutbound(ServerEntry server, string tag) =>
            new JsonObject
            {
                ["tag"] = tag,
                ["protocol"] = "vless",
                ["settings"] = CoreOutboundSettings.Vless(server),
                ["streamSettings"] = BuildStreamSettings(server)
            };

        private static JsonObject BuildHysteria2Outbound(ServerEntry server, string tag)
        {
            var sni = string.IsNullOrWhiteSpace(server.Sni) ? server.Host : server.Sni;

            // hysteria2 forks the *stream* shape, not the TLS block underneath — no uTLS
            // fingerprint because it is QUIC, everything else identical to the shared path.
            var tlsSettings = BuildTlsSettings(server, sni);

            var streamSettings = new JsonObject
            {
                ["network"] = "hysteria",
                ["security"] = "tls",
                ["tlsSettings"] = tlsSettings,
                ["hysteriaSettings"] = new JsonObject
                {
                    ["version"] = 2,
                    ["auth"] = server.Password
                }
            };
            ApplyFinalmask(streamSettings, server);

            return new JsonObject
            {
                ["tag"] = tag,
                ["protocol"] = "hysteria",
                ["settings"] = new JsonObject
                {
                    ["version"] = 2,
                    ["address"] = server.Host,
                    ["port"] = server.Port
                },
                ["streamSettings"] = streamSettings
            };
        }

        private static JsonObject BuildTrojanOutbound(ServerEntry server, string tag)
        {
            return new JsonObject
            {
                ["tag"] = tag,
                ["protocol"] = "trojan",
                ["settings"] = new JsonObject
                {
                    ["address"] = server.Host,
                    ["port"] = server.Port,
                    ["password"] = server.Password
                },
                ["streamSettings"] = BuildStreamSettings(server)
            };
        }

        private static JsonObject BuildAnyTlsOutbound(ServerEntry server, string tag)
        {
            // anytls only interoperates as TCP under TLS or REALITY. Import and the editor already
            // store it that way; pinning it here covers a hand-edited servers file too. The core
            // does not refuse plaintext anytls the way it refuses plaintext VLESS/Trojan, and would
            // send sha256(password), which is the credential itself, in the clear.
            var security = string.Equals(server.Security, "reality", StringComparison.OrdinalIgnoreCase)
                ? "reality"
                : "tls";

            return new JsonObject
            {
                ["tag"] = tag,
                ["protocol"] = "anytls",
                ["settings"] = new JsonObject
                {
                    ["address"] = server.Host,
                    ["port"] = server.Port,
                    ["password"] = server.Password
                },
                ["streamSettings"] = BuildStreamSettings(server, network: "tcp", security: security)
            };
        }

        private static JsonObject BuildSocksOutbound(ServerEntry server, string tag) =>
            new JsonObject
            {
                ["tag"] = tag,
                ["protocol"] = "socks",
                ["settings"] = CoreOutboundSettings.UserPassword(server)
            };

        private static JsonObject BuildHttpOutbound(ServerEntry server, string tag) =>
            new JsonObject
            {
                ["tag"] = tag,
                ["protocol"] = "http",
                ["settings"] = CoreOutboundSettings.UserPassword(server)
            };

        private static JsonObject BuildWireguardOutbound(ServerEntry server, string tag)
        {
            var address = CreateStringArray(
                server.WgLocalAddress.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

            var peer = new JsonObject
            {
                ["publicKey"] = server.WgPublicKey,
                ["endpoint"] = FormatEndpoint(server.Host, server.Port),
                ["allowedIPs"] = CreateStringArray("0.0.0.0/0", "::/0"),
                ["keepAlive"] = 0
            };
            if (!string.IsNullOrWhiteSpace(server.WgPreSharedKey))
            {
                peer["preSharedKey"] = server.WgPreSharedKey;
            }

            var peers = new JsonArray();
            AddNode(peers, peer);

            // No domainStrategy: the core removed it from the wireguard outbound. Domain targets
            // are resolved through the tunnel by its remoteDNS, whose default list is kept.
            var settings = new JsonObject
            {
                ["secretKey"] = server.WgPrivateKey,
                ["peers"] = peers
            };

            // Omit address entirely when no CIDR was configured: an explicit "address": [] reads as
            // "the user set zero local addresses", whereas omitting it lets xray fall back to its
            // built-in default. Mirrors the omit-when-empty handling of mtu/reserved/preSharedKey.
            if (address.Count > 0)
            {
                settings["address"] = address;
            }

            if (server.WgMtu > 0)
            {
                settings["mtu"] = server.WgMtu;
            }

            var reserved = ParseWireguardReserved(server.WgReserved);
            if (reserved is not null)
            {
                settings["reserved"] = reserved;
            }

            return new JsonObject
            {
                ["tag"] = tag,
                ["protocol"] = "wireguard",
                ["settings"] = settings
            };
        }

        /// <summary>Wraps a bare IPv6 literal in brackets so "host:port" stays unambiguous.</summary>
        private static string FormatEndpoint(string host, int port)
        {
            var formatted = host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;
            return $"{formatted}:{port}";
        }

        /// <summary>
        /// Parses xray's WireGuard reserved bytes into a 3-int JsonArray. Accepts both the integer
        /// form ("209,98,59") and the base64 scalar form ("U4An", common for Cloudflare WARP nodes);
        /// returns null when it resolves to neither exactly three integers nor exactly three bytes.
        /// </summary>
        private static JsonArray? ParseWireguardReserved(string reserved)
        {
            if (string.IsNullOrWhiteSpace(reserved))
                return null;

            var trimmed = reserved.Trim();

            // Integer form: exactly three comma-separated ints.
            var parts = trimmed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 3 && parts.All(p => int.TryParse(p, out _)))
            {
                return ToReservedArray(parts.Select(int.Parse));
            }

            // Base64 form: WARP-style "U4An" decodes to the three reserved bytes. Dropping it would
            // silently omit settings.reserved and break the handshake for those nodes.
            try
            {
                var bytes = Convert.FromBase64String(trimmed);
                if (bytes.Length == 3)
                {
                    return ToReservedArray(bytes.Select(b => (int)b));
                }
            }
            catch (FormatException)
            {
            }

            return null;
        }

        private static JsonArray ToReservedArray(IEnumerable<int> values)
        {
            var array = new JsonArray();
            foreach (var value in values)
            {
                array.Add((JsonNode?)JsonValue.Create(value));
            }
            return array;
        }

    }
}
