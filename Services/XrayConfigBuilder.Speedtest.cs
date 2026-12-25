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
        private const string SpeedtestOutboundTagPrefix = "out-";

        // A chain's entry hop is tagged after its node's outbound ("out-3" → "out-3-entry"), so a
        // rejection the core pins on the hop still maps back to the node (SpeedtestEntryIndex).
        private const string SpeedtestChainEntryTagSuffix = "-entry";

        /// <summary>
        /// Maps an outbound tag of a <see cref="BuildSpeedtestConfig"/> config back to the index
        /// of the node it was built for, a chain's entry hop included, or -1 when the tag is not
        /// one of those (null, the freedom fallback). Lets the latency probe find the node the
        /// core rejected by the tag in the core's own error, without knowing the tag scheme.
        /// </summary>
        public static int SpeedtestEntryIndex(string? outboundTag)
        {
            if (outboundTag is null
                || !outboundTag.StartsWith(SpeedtestOutboundTagPrefix, StringComparison.Ordinal))
                return -1;

            var digits = outboundTag.AsSpan(SpeedtestOutboundTagPrefix.Length);
            if (digits.EndsWith(SpeedtestChainEntryTagSuffix, StringComparison.Ordinal))
                digits = digits[..^SpeedtestChainEntryTagSuffix.Length];

            return int.TryParse(
                digits,
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out var index)
                ? index
                : -1;
        }

        /// <summary>
        /// The nodes that carry <paramref name="server"/>'s traffic, resolved as the live config
        /// resolves them (<see cref="ResolveChainServers"/>): the node itself, or a chain's exit
        /// hop dialing through its entry hop, which is then the first connection made. False for
        /// a chain that cannot run (a hop missing, both hops the same node, or a hop that is
        /// itself a chain), so a latency probe can fail that node alone; the live path's
        /// exception would take down every node in a speed-test config.
        /// </summary>
        public static bool TryResolveHops(
            ServerEntry server,
            IEnumerable<ServerEntry> availableServers,
            out ServerEntry exit,
            out ServerEntry? chainEntry)
        {
            exit = server;
            chainEntry = null;
            if (!server.IsChain)
                return true;

            try
            {
                (chainEntry, exit) = ResolveChainServers(server, availableServers);
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        /// <summary>
        /// True when the core is certain to refuse <paramref name="server"/>'s outbound as a
        /// plaintext proxy (<see cref="PlaintextProxyRule"/>), judged on the outbound this builder
        /// emits for it. An outbound that fails to build is not certain either;
        /// <see cref="BuildSpeedtestConfig"/> meets the same error and reports it.
        /// </summary>
        public static bool IsRefusedAsPlaintext(ServerEntry server)
        {
            try
            {
                // Only VLESS or Trojan with no stream security can be refused, so only those get
                // an outbound built, read off the same two fields BuildProxyOutbound and
                // BuildStreamSettings map. A skip that went stale would only cost the probe a
                // restart; the refusal itself is still judged on the built JSON.
                if (server.Protocol.ToLowerInvariant() is not ("vless" or "trojan")
                    || !(string.IsNullOrWhiteSpace(server.Security) || server.Security.ToLowerInvariant() == "none"))
                    return false;

                return PlaintextProxyRule.IsRefused(BuildProxyOutbound(server, SpeedtestOutboundTagPrefix));
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Builds a dedicated speed-test config for the "real delay" latency test: one socks
        /// inbound per node, routed 1:1 (in-{i} → out-{i}) to the outbound that carries it. For a
        /// chain, out-{i} is the exit hop dialing through out-{i}-entry, the live config's shape,
        /// so the probe crosses both hops. Run in a throwaway core separate from the live
        /// connection. No TUN/DNS/fakedns — just enough to route an HTTP probe through each node.
        /// </summary>
        /// <param name="nodes">Each node with its local socks port and resolved hops.</param>
        /// <param name="outboundInterface">Resolved physical interface name to pin every proxy
        /// outbound to (see <see cref="TunService.ResolveOutboundInterface"/>), or null for no
        /// pin. The pin is required when another Xray process owns a full-route TUN, otherwise
        /// this helper core's node connections can be captured and proxy-looped. Taken verbatim —
        /// callers resolve the "auto" sentinel first.</param>
        public static string BuildSpeedtestConfig(
            IReadOnlyList<SpeedtestNode> nodes,
            string? outboundInterface)
        {
            var inbounds = new JsonArray();
            var outbounds = new JsonArray();
            var rules = new JsonArray();

            for (int i = 0; i < nodes.Count; i++)
            {
                var node = nodes[i];
                var inTag = $"in-{i}";
                var outTag = $"{SpeedtestOutboundTagPrefix}{i}";

                AddNode(inbounds, new JsonObject
                {
                    ["tag"] = inTag,
                    ["protocol"] = "socks",
                    ["listen"] = "127.0.0.1",
                    ["port"] = node.Port,
                    ["settings"] = new JsonObject
                    {
                        ["auth"] = "noauth",
                        ["udp"] = false
                    }
                });

                var outbound = BuildProxyOutbound(node.Exit, outTag);
                if (outboundInterface is not null)
                {
                    ApplyOutboundInterface(outbound, outboundInterface);
                }
                AddNode(outbounds, outbound);

                // A chain: the exit hop above dials through its entry hop, pinned too, as
                // BuildOutbounds builds and pins a live chain.
                if (node.ChainEntry is { } entryServer)
                {
                    var entryTag = outTag + SpeedtestChainEntryTagSuffix;
                    ApplyDialerProxy(outbound, entryTag);
                    var entry = BuildProxyOutbound(entryServer, entryTag);
                    if (outboundInterface is not null)
                    {
                        ApplyOutboundInterface(entry, outboundInterface);
                    }
                    AddNode(outbounds, entry);
                }

                AddNode(rules, new JsonObject
                {
                    ["type"] = "field",
                    ["inboundTag"] = CreateStringArray(inTag),
                    ["outboundTag"] = outTag
                });
            }

            // Freedom fallback so any unmatched traffic inside the core has somewhere to go.
            AddNode(outbounds, new JsonObject
            {
                ["tag"] = DirectOutboundTag,
                ["protocol"] = "freedom",
                ["settings"] = new JsonObject()
            });

            var config = new JsonObject
            {
                // Keep ≥ warning visibility: XrayReadySignal needs the "started" line.
                ["log"] = new JsonObject { ["loglevel"] = "warning" },
                ["inbounds"] = inbounds,
                ["outbounds"] = outbounds,
                ["routing"] = new JsonObject
                {
                    ["domainStrategy"] = "AsIs",
                    ["rules"] = rules
                }
            };

            return config.ToJsonString(JsonOpts);
        }
    }
}
