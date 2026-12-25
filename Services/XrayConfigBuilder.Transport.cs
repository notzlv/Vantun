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
        /// <summary>
        /// The tlsSettings keys that are the same for every TLS outbound. hysteria2 builds its own
        /// streamSettings because its stream shape differs, but the TLS block underneath is the
        /// same contract — routing both through here is what stops each new TLS field from having
        /// to be written twice and drifting. Transport-specific keys (uTLS fingerprint, ECH) are
        /// added by the caller.
        /// </summary>
        private static JsonObject BuildTlsSettings(ServerEntry server, string sni)
        {
            var tlsSettings = new JsonObject
            {
                ["serverName"] = sni,
                ["allowInsecure"] = false // Xray 26.12 removed insecure TLS.
            };

            // A node masquerading behind someone else's serverName authenticates by certificate
            // fingerprint instead of by chain. Protocol-agnostic; REALITY is unaffected because it
            // authenticates with the x25519 public key and has no tlsSettings at all.
            if (!string.IsNullOrWhiteSpace(server.PinnedPeerCertSha256))
            {
                tlsSettings["pinnedPeerCertSha256"] = server.PinnedPeerCertSha256;
            }

            // The core verifies against its own bundled CA list by default and no longer
            // consults the Windows certificate store, so a node signed by a private CA the user
            // installed there needs this to keep verifying.
            if (server.UseSystemCa)
            {
                tlsSettings["useSystemCA"] = true;
            }

            return tlsSettings;
        }

        // network / security, when given (lowercase), replace the stored Network / Security: for a
        // protocol whose stream shape is fixed rather than chosen by the user.
        private static JsonObject BuildStreamSettings(
            ServerEntry server, string? network = null, string? security = null)
        {
            network ??= string.IsNullOrWhiteSpace(server.Network)
                ? "tcp"
                : server.Network.ToLowerInvariant();
            security ??= string.IsNullOrWhiteSpace(server.Security)
                ? "none"
                : server.Security.ToLowerInvariant();

            var stream = new JsonObject
            {
                ["network"] = network,
                ["security"] = security
            };

            if (security == "tls")
            {
                // CDN/tunnel nodes (Host header != connect address) need the SNI to match the
                // Host header when no explicit SNI is given, or the edge can't route the TLS
                // handshake. Same fallback rule as v2rayN; only ws/xhttp carry a Host header.
                var hostHeader = (network == "ws" || network == "xhttp") ? server.WsHost : null;
                var sni = !string.IsNullOrWhiteSpace(server.Sni) ? server.Sni
                    : !string.IsNullOrWhiteSpace(hostHeader) ? hostHeader
                    : server.Host;
                var tlsSettings = BuildTlsSettings(server, sni);
                // uTLS fingerprint applies to the TCP-based transports only, so it stays here
                // rather than in the shared builder that hysteria2 also goes through.
                tlsSettings["fingerprint"] =
                    string.IsNullOrWhiteSpace(server.Fingerprint) ? "chrome" : server.Fingerprint;

                if (string.Equals(server.Protocol, "vless", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(server.EchConfigList))
                {
                    // No echForceQuery beside it: the core dropped that field (ECH is forced
                    // whenever a config list is set) and silently ignores it now.
                    tlsSettings["echConfigList"] = server.EchConfigList;
                }

                stream["tlsSettings"] = tlsSettings;
            }
            else if (security == "reality")
            {
                var sni = string.IsNullOrWhiteSpace(server.Sni) ? server.Host : server.Sni;
                var fingerprint = string.IsNullOrWhiteSpace(server.Fingerprint) ? "chrome" : server.Fingerprint;
                var spiderX = string.IsNullOrWhiteSpace(server.SpiderX) ? "/" : server.SpiderX;

                stream["realitySettings"] = new JsonObject
                {
                    ["serverName"] = sni,
                    ["fingerprint"] = fingerprint,
                    ["publicKey"] = server.PublicKey,
                    ["shortId"] = server.ShortId,
                    ["spiderX"] = spiderX
                };
            }

            if (network == "ws")
            {
                var wsSettings = new JsonObject
                {
                    ["path"] = server.Path
                };

                // The standalone "host" key, same as xhttp below. The older headers.Host
                // spelling still loads but logs a "will be removed soon" deprecation warning.
                if (!string.IsNullOrWhiteSpace(server.WsHost))
                {
                    wsSettings["host"] = server.WsHost;
                }

                stream["wsSettings"] = wsSettings;
            }
            else if (network == "grpc")
            {
                stream["grpcSettings"] = new JsonObject
                {
                    ["serviceName"] = server.Path
                };
            }
            else if (network == "xhttp")
            {
                var settings = new JsonObject
                {
                    ["path"] = server.Path
                };

                if (!string.IsNullOrWhiteSpace(server.WsHost))
                {
                    settings["host"] = server.WsHost;
                }

                var mode = XhttpSettings.NormalizeMode(server.XhttpMode);

                if (FinalmaskJson.Parse(server.XhttpExtra) is JsonObject extra)
                {
                    NormalizeXhttpDownloadSettings(extra);
                    settings["extra"] = extra;

                    // xray refuses to load stream-one combined with a download split ("Can not
                    // use "downloadSettings" in "stream-one" mode"). The split server is the
                    // intent-bearing half of that contradiction, so keep it and omit the mode —
                    // auto picks a split-compatible one.
                    if (mode == XhttpSettings.StreamOne && extra["downloadSettings"] is JsonObject)
                    {
                        mode = string.Empty;
                    }
                }

                if (!string.IsNullOrEmpty(mode))
                {
                    settings["mode"] = mode;
                }

                stream["xhttpSettings"] = settings;
            }

            ApplyFinalmask(stream, server);
            return stream;
        }

        private static void ApplyFinalmask(JsonObject streamSettings, ServerEntry server)
        {
            var finalmask = FinalmaskJson.Parse(server.Finalmask);
            if (finalmask is JsonObject root)
            {
                FinalmaskJson.TranslateLegacyUdpHop(root);
                streamSettings["finalmask"] = root;
            }
        }

        // v2board panels emit v2rayN-compact downloadSettings inside extra ({"server","servername","path","port"}),
        // but xray-core wants a StreamConfig-shaped object (address + network/security/tlsSettings/xhttpSettings).
        // xray silently ignores the unknown compact keys, leaving address empty — the download leg never comes up
        // even though `-test` reports Configuration OK. Translated at emit time only, so the stored/shared extra
        // stays byte-faithful to what the subscription sent.
        private static void NormalizeXhttpDownloadSettings(JsonObject extra)
        {
            if (extra["downloadSettings"] is not JsonObject download)
                return;

            var isCompact = download["server"] is not null
                || download["servername"] is not null
                || download["path"] is not null;
            if (!isCompact)
                return;

            if (download["address"] is null && download["server"] is JsonNode address)
            {
                // Detach before re-parenting — JsonNode enforces a single parent.
                download.Remove("server");
                download["address"] = address;
            }

            if (download["network"] is null)
            {
                download["network"] = "xhttp";
            }

            if (download["xhttpSettings"] is null && download["path"] is JsonNode path)
            {
                download.Remove("path");
                // The download leg carries no mode — only the upload leg negotiates it.
                download["xhttpSettings"] = new JsonObject { ["path"] = path };
            }

            if (download["tlsSettings"] is null && download["servername"] is JsonNode serverName)
            {
                download.Remove("servername");
                if (download["security"] is null)
                {
                    download["security"] = "tls";
                }
                download["tlsSettings"] = new JsonObject { ["serverName"] = serverName };
            }
        }

    }
}
