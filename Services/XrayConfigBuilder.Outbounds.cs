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
        /// <param name="profileMode">Set when the config came from a hand-written profile, which
        /// makes block and dns-out unconditional. Deriving the set from the tags the routing
        /// rules name would look tighter and fail badly: tags are also referenced from
        /// routing.balancers[].selector and an outbound's own sockopt.dialerProxy, and a set that
        /// misses one leaves xray refusing to start on an unknown tag. The superset fails safe
        /// instead — both outbounds are inert when nothing routes to them. Kept in agreement with
        /// <see cref="ConfigProfileJson.InjectedOutboundTags"/>, which declares the same tags as
        /// legal to reference.</param>
        /// <param name="forwardNonAddressDns">Give dns-out a real upstream for non-A/AAAA
        /// queries; see <see cref="TunBlocksOutsideDns"/>.</param>
        /// <param name="dialedServer">The node the core connects to directly:
        /// <paramref name="server"/> itself, or a chain's entry hop.</param>
        private static JsonArray BuildOutbounds(
            ServerEntry server,
            AppSettings settings,
            IEnumerable<ServerEntry>? availableServers,
            bool profileMode,
            bool forwardNonAddressDns,
            out ServerEntry dialedServer)
        {
            var list = new JsonArray();

            if (server.IsChain)
            {
                var (entryServer, exitServer) = ResolveChainServers(server, availableServers);
                var proxy = BuildProxyOutbound(exitServer, ProxyOutboundTag);
                var chainEntry = BuildProxyOutbound(entryServer, ChainEntryOutboundTag);
                ApplyDialerProxy(proxy, ChainEntryOutboundTag);
                AddNode(list, proxy);
                AddNode(list, chainEntry);
                dialedServer = entryServer;
            }
            else
            {
                AddNode(list, BuildProxyOutbound(server, ProxyOutboundTag));
                dialedServer = server;
            }

            var direct = new JsonObject
            {
                ["tag"] = DirectOutboundTag,
                ["protocol"] = "freedom",
                ["settings"] = new JsonObject()
            };

            AddNode(list, direct);

            // block outbound is needed by:
            //   1. TUN mode's UDP:443 quench rule
            //   2. Any enabled custom rule targeting "block" (smart mode only)
            bool customRulesUseBlock =
                settings.RoutingMode == "smart"
                && settings.CustomRules is { } rules
                && rules.Any(r => r.IsEnabled
                                  && r.MatchValues.Count > 0
                                  && r.OutboundTag == BlockOutboundTag);

            if (profileMode || settings.IsTunMode || customRulesUseBlock)
            {
                AddNode(list, new JsonObject
                {
                    ["tag"] = BlockOutboundTag,
                    ["protocol"] = "blackhole",
                    ["settings"] = new JsonObject()
                });
            }

            if (profileMode || IsTunDnsHijacked(settings))
            {
                var dnsOut = new JsonObject
                {
                    ["tag"] = XrayConfigConstants.DnsOutboundTag,
                    ["protocol"] = "dns",
                };

                if (forwardNonAddressDns)
                {
                    ApplyDnsForwarding(dnsOut, settings);
                }

                AddNode(list, dnsOut);
            }

            var outboundInterface = NormalizeTunOutboundInterface(settings.TunOutboundInterface);
            if (settings.IsTunMode && outboundInterface is not null)
            {
                foreach (var outbound in list.OfType<JsonObject>())
                {
                    var tag = outbound["tag"]?.GetValue<string>();
                    if (tag is ProxyOutboundTag or DirectOutboundTag or ChainEntryOutboundTag)
                    {
                        ApplyOutboundInterface(outbound, outboundInterface);
                    }
                }
            }

            return list;
        }

        /// <summary>
        /// Gives dns-out a real upstream for everything that is not an A/AAAA query. With no
        /// rules the core answers those types (TXT, SRV, MX, HTTPS...) with an empty success,
        /// which is survivable only while Windows can still ask the physical adapters' DNS
        /// servers. The leak guard blocks exactly that, leaving dns-out the one resolver other
        /// programs can reach — so it has to answer every type. The query's own destination
        /// cannot be the upstream: it is the nominal <see cref="XrayConfigConstants.TunDnsV4"/>.
        ///
        /// Forwarded queries are dialed by this outbound directly rather than routed, so they
        /// are sent through the proxy outbound explicitly; going out the physical adapter would
        /// be the very leak the guard is there to close. TCP, because not every proxy protocol
        /// carries UDP (http does not) and every public resolver answers on TCP 53.
        /// </summary>
        private static void ApplyDnsForwarding(JsonObject dnsOut, AppSettings settings)
        {
            var rules = new JsonArray();
            // Explicit, though it restates the core's default for these two types: once any
            // rule exists, an unlisted A/AAAA query would fall through to the forward below
            // and skip xray's DNS module (split-horizon servers, FakeDNS pool).
            AddNode(rules, new JsonObject
            {
                ["action"] = "hijack",
                ["qType"] = "1,28"
            });
            AddNode(rules, new JsonObject
            {
                ["action"] = "direct"
            });

            dnsOut["settings"] = new JsonObject
            {
                ["rewriteNetwork"] = "tcp",
                ["rewriteAddress"] = ForwardDnsAddress(settings.ProxyDnsServer),
                ["rewritePort"] = 53,
                ["rules"] = rules
            };

            ApplyDialerProxy(dnsOut, ProxyOutboundTag);
        }

        /// <summary>
        /// The plain-DNS address forwarded queries are rewritten to. The user's proxy resolver
        /// when it is a bare IP; a DoH/DoT URL or a host name cannot be used here (the dns
        /// outbound speaks only classic DNS, and resolving a name would need the very resolver
        /// being configured), so those fall back to the default.
        /// </summary>
        private static string ForwardDnsAddress(string? proxyDnsServer) =>
            IPAddress.TryParse(proxyDnsServer?.Trim(), out var ip) ? ip.ToString() : DefaultProxyDns;

        private const string DefaultProxyDns = "8.8.8.8";

        internal static string? NormalizeTunOutboundInterface(string? interfaceName)
        {
            if (string.IsNullOrWhiteSpace(interfaceName))
                return null;

            var value = interfaceName.Trim();
            return string.Equals(value, XrayConfigConstants.TunOutboundInterfaceAuto, StringComparison.OrdinalIgnoreCase)
                ? null
                : value;
        }

        private static (ServerEntry entryServer, ServerEntry exitServer) ResolveChainServers(
            ServerEntry chain,
            IEnumerable<ServerEntry>? availableServers)
        {
            if (availableServers is null)
            {
                throw new InvalidOperationException(L.Chain_NeedServerList);
            }

            ServerEntry? entryServer = null;
            ServerEntry? exitServer = null;
            foreach (var s in availableServers)
            {
                if (entryServer is null && s.Id == chain.ChainEntryServerId) entryServer = s;
                if (exitServer is null && s.Id == chain.ChainExitServerId) exitServer = s;
                if (entryServer is not null && exitServer is not null) break;
            }

            if (entryServer is null || exitServer is null)
            {
                throw new InvalidOperationException(L.Chain_EndpointMissing);
            }

            // The rule ServerListViewModel.CanRunServer applies to Start and the row menu, so the
            // toolbar sweep, which has no such gate, refuses the same chains.
            if (string.Equals(chain.ChainEntryServerId, chain.ChainExitServerId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(L.ChainProxy_EntryExitSame);
            }

            if (entryServer.IsChain || exitServer.IsChain)
            {
                throw new InvalidOperationException(L.Chain_NoNesting);
            }

            return (entryServer, exitServer);
        }

        /// <summary>
        /// Makes <paramref name="outbound"/> dial through the outbound tagged
        /// <paramref name="tag"/>. This is the only spelling the core still accepts: outbound
        /// "proxySettings" was removed in Xray 26.9.9 and now fails config parsing outright.
        /// Unlike the interface pin below, this applies to wireguard too — the core routes that
        /// outbound's UDP through the same dialer.
        /// </summary>
        private static void ApplyDialerProxy(JsonObject outbound, string tag)
        {
            GetOrAddSockopt(outbound)["dialerProxy"] = tag;
        }

        private static void ApplyOutboundInterface(JsonObject outbound, string interfaceName)
        {
            // Wireguard outbounds carry no streamSettings, so a sockopt pin cannot apply there —
            // the process-routing rule stays their only cover. Centralized here so every caller
            // gets the exemption without repeating it.
            var protocol = outbound["protocol"]?.GetValue<string>();
            if (string.Equals(protocol, "wireguard", StringComparison.OrdinalIgnoreCase))
                return;

            GetOrAddSockopt(outbound)["interface"] = interfaceName;
        }

        // Both callers above write into the same sockopt object (a chain's exit outbound gets a
        // dialerProxy and, in TUN mode, an interface pin), so this must merge, never replace.
        private static JsonObject GetOrAddSockopt(JsonObject outbound)
        {
            var streamSettings = outbound["streamSettings"] as JsonObject;
            if (streamSettings is null)
            {
                streamSettings = new JsonObject();
                outbound["streamSettings"] = streamSettings;
            }

            var sockopt = streamSettings["sockopt"] as JsonObject;
            if (sockopt is null)
            {
                sockopt = new JsonObject();
                streamSettings["sockopt"] = sockopt;
            }

            return sockopt;
        }

    }
}
