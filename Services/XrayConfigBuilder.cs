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
    /// <summary>
    /// A built config plus the runtime facts the C# side needs from it.
    /// </summary>
    /// <param name="Json">The config text handed to xray.exe.</param>
    /// <param name="SystemProxyPort">The port SystemProxyService should advertise, read back out
    /// of the built config so a profile that moves the port cannot desync the two. Null when the
    /// config exposes no socks/http inbound on a plain integer port.</param>
    /// <param name="RouteTest">Where the running core answers route tests. Null only when a config
    /// profile declares its own api section.</param>
    /// <param name="DialedHost">The host the core connects to directly: the node's own, or a
    /// chain's entry hop as resolved for this build. TUN cleanup is keyed on it.</param>
    public readonly record struct BuiltXrayConfig(
        string Json, int? SystemProxyPort, RouteTestEndpoint? RouteTest, string DialedHost)
    {
        // Strict evidence for per-node health history. Generated non-TUN Global has one
        // unconditional proxy rule; custom, Smart and TUN rules can have other routes.
        public bool IsUnconditionalProxyRoute { get; init; }
    }

    /// <summary>
    /// One node of a speed-test config (<see cref="XrayConfigBuilder.BuildSpeedtestConfig"/>).
    /// </summary>
    /// <param name="Server">The node being measured, the one its result is reported for.</param>
    /// <param name="Port">The local socks port its probe enters through.</param>
    /// <param name="Exit">The node whose outbound carries the probe: <paramref name="Server"/>
    /// itself, or a chain's exit hop.</param>
    /// <param name="ChainEntry">A chain's entry hop, which <paramref name="Exit"/> dials through;
    /// null for a plain node. Both hops come from
    /// <see cref="XrayConfigBuilder.TryResolveHops"/>.</param>
    public readonly record struct SpeedtestNode(ServerEntry Server, int Port, ServerEntry Exit, ServerEntry? ChainEntry);

    /// <summary>
    /// Builds an xray-core JSON configuration string for the given server and app settings.
    /// Uses JsonObject/JsonArray so Native AOT does not need reflection-based serialization.
    /// </summary>
    public static partial class XrayConfigBuilder
    {
        private const string ProxyOutboundTag      = XrayConfigConstants.ProxyOutboundTag;
        private const string DirectOutboundTag     = XrayConfigConstants.DirectOutboundTag;
        private const string BlockOutboundTag      = XrayConfigConstants.BlockOutboundTag;
        private const string ChainEntryOutboundTag = XrayConfigConstants.ChainEntryOutboundTag;

        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            WriteIndented = true
        };

        /// <param name="apiPort">Loopback port for the route-test API.</param>
        public static BuiltXrayConfig Build(
            ServerEntry server,
            AppSettings settings,
            int apiPort,
            IEnumerable<ServerEntry>? availableServers = null,
            string? profileJson = null)
        {
            var config = profileJson is null
                ? BuildGenerated(settings)
                : ParseProfileOrThrow(profileJson, settings.IsTunMode);

            if (LanAccessPolicy.HasUnauthenticatedExternalProxy(config))
                throw new InvalidOperationException(Loc.GetString("Error_InsecureLanProfile"));

            // outbounds are never the profile's to write: they are the selected node. Injecting
            // them last means the same code path serves both, and a profile cannot desync the
            // config from the server list.
            var outbounds = BuildOutbounds(
                server, settings, availableServers,
                profileMode: profileJson is not null,
                forwardNonAddressDns: TunBlocksOutsideDns(config),
                dialedServer: out var dialedServer);
            config["outbounds"] = outbounds;

            var routeTest = AddRouteTestApi(config, outbounds, apiPort, settings.IsTunMode);

            return new BuiltXrayConfig(
                config.ToJsonString(JsonOpts),
                ResolveSystemProxyPort(config),
                routeTest,
                dialedServer.Host) { IsUnconditionalProxyRoute = profileJson == null && !settings.IsTunMode && settings.RoutingMode == "global" };
        }

        /// <summary>
        /// Exposes RoutingService on loopback so the log window can ask the live router where a
        /// destination goes. api.listen opens the gRPC listener directly, with no inbound or
        /// routing rule of its own, so the rest of the config is untouched. Added here rather than
        /// in BuildGenerated so profile templates stay free of it; a profile that declares its own
        /// api section keeps it, and route tests are then unavailable.
        /// </summary>
        private static RouteTestEndpoint? AddRouteTestApi(
            JsonObject config, JsonArray outbounds, int port, bool tunMode)
        {
            if (config.ContainsKey("api")) return null;

            config["api"] = new JsonObject
            {
                ["tag"] = XrayConfigConstants.ApiTag,
                ["listen"] = $"127.0.0.1:{port}",
                ["services"] = CreateStringArray("RoutingService"),
            };

            // Both read back from the built config rather than assumed, like the system proxy
            // port: a profile may tag its inbounds anything, and xray's fallback for unmatched
            // traffic is whichever outbound happens to come first.
            var inboundTag = config["inbounds"] is JsonArray inbounds
                ? ConfigProfileJson.FindRouteTestInboundTag(inbounds, tunMode)
                : null;
            var defaultOutboundTag =
                outbounds.FirstOrDefault() is JsonObject first
                && first["tag"] is JsonValue tag
                && tag.TryGetValue<string>(out var text)
                    ? text
                    : string.Empty;

            return new RouteTestEndpoint(port, inboundTag, defaultOutboundTag);
        }

        /// <summary>
        /// Everything XrayUI generates itself. outbounds is an empty placeholder that Build
        /// overwrites: assigning to a key JsonObject already holds keeps its position, which is
        /// what preserves the historical log/dns/inbounds/outbounds/routing order in the file.
        /// </summary>
        private static JsonObject BuildGenerated(AppSettings settings)
        {
            var config = new JsonObject
            {
                ["log"] = BuildLog(settings),
                ["dns"] = BuildDns(settings),
                ["inbounds"] = BuildInbounds(settings),
                ["outbounds"] = new JsonArray(),
                ["routing"] = BuildRouting(settings)
            };

            if (IsFakeDnsActive(settings))
            {
                var pools = new JsonArray();
                AddNode(pools, new JsonObject
                {
                    ["ipPool"] = XrayConfigConstants.FakeDnsPoolV4,
                    ["poolSize"] = 65535,
                });
                AddNode(pools, new JsonObject
                {
                    ["ipPool"] = XrayConfigConstants.FakeDnsPoolV6,
                    ["poolSize"] = 65535,
                });
                config["fakedns"] = pools;
            }

            return config;
        }

        /// <summary>
        /// The starting point the profile editor offers for a new profile: the generated config
        /// for the given mode, minus outbounds. Takes no ServerEntry, so a profile can be
        /// written before any node is selected.
        /// </summary>
        public static string BuildProfileTemplate(AppSettings settings, bool tunMode)
        {
            // The slot, not the live toggle, decides which shape the template has. Clone rather
            // than flip the flag in place: settings is SettingsService's cached instance.
            var scoped = settings.Clone();
            scoped.IsTunMode = tunMode;
            scoped.AllowLanConnections = false;
            scoped.LanPassword = null;

            var template = BuildGenerated(scoped);
            template.Remove("outbounds");

            return template.ToJsonString(JsonOpts);
        }

        /// <summary>
        /// Re-validates a profile on the way into a start. The editor already checked it, but
        /// nothing stops a user from hand-editing the file afterwards, and xray's own parse
        /// error would point at the generated config with no hint that a profile caused it.
        /// </summary>
        private static JsonObject ParseProfileOrThrow(string profileJson, bool tunMode)
        {
            var result = ConfigProfileJson.Validate(profileJson, tunMode);
            if (result.Config is not null) return result.Config;

            var detail = result.Detail ?? result.Error.ToString();
            throw new InvalidOperationException(
                Loc.Format("Error_ConfigProfileFailedMsg", ConfigProfileStore.PathFor(tunMode), detail));
        }

        /// <summary>
        /// The port SystemProxyService should write into the WinInet registry, read back out of
        /// the config that was actually built. Reading it here rather than from
        /// <see cref="AppSettings.LocalMixedPort"/> is what keeps a profile that moves the port
        /// from pointing the system proxy at a port nothing listens on.
        /// </summary>
        private static int? ResolveSystemProxyPort(JsonObject config) =>
            config["inbounds"] is JsonArray inbounds
                ? ConfigProfileJson.FindSystemProxyPort(inbounds)
                : null;

        /// <summary>True when xray will be built with a fakedns pool wired to the TUN inbound.</summary>
        private static bool IsFakeDnsActive(AppSettings settings) =>
            settings.IsTunMode && settings.FakeDnsEnabled;

        private static JsonObject BuildLog(AppSettings settings)
        {
            var log = new JsonObject
            {
                // loglevel governs the error log only. The access log ("access" unset = stdout)
                // keeps printing one [inbound -> outbound] verdict line per connection either way,
                // so proxy/direct visibility survives the quiet default.
                ["loglevel"] = XrayLogLevel.Normalize(settings.XrayLogLevel),
                ["access"] = XrayLogLevel.Normalize(settings.XrayLogLevel) == XrayLogLevel.Warning ? "none" : ""
            };

            if (LogMaskAddress.IsEnabled(settings.LogMaskAddress))
            {
                log["maskAddress"] = settings.LogMaskAddress;
            }

            if (settings.DnsLog)
            {
                log["dnsLog"] = true;
            }

            return log;
        }

        private static JsonArray BuildInbounds(AppSettings settings)
        {
            var list = new JsonArray();

            if (settings.IsTunMode)
            {
                AddNode(list, BuildTunInbound(settings));
            }

            AddNode(list, BuildMixedInbound(settings));
            if (settings.AllowLanConnections)
                AddNode(list, LanAccessPolicy.BuildInbound(settings.LocalMixedPort, settings.LanPassword));

            return list;
        }

        private static JsonObject BuildMixedInbound(AppSettings settings) => new()
        {
            ["tag"] = XrayConfigConstants.MixedInboundTag,
            ["protocol"] = "socks",
            ["listen"] = "127.0.0.1",
            ["port"] = settings.LocalMixedPort,
            ["settings"] = new JsonObject
            {
                ["auth"] = "noauth",
                ["udp"] = true
            },
            ["sniffing"] = XrayInboundSniffing.Create()
        };

        private static JsonObject BuildTunInbound(AppSettings settings)
        {
            // IPv6 is opt-in: only when enabled do we hand the TUN a v6 gateway and hijack ::/0,
            // so IPv4-only networks keep the leak-free v4-only behaviour.
            var gateway = settings.TunIpv6Enabled
                ? CreateStringArray(XrayConfigConstants.TunGatewayV4, XrayConfigConstants.TunGatewayV6)
                : CreateStringArray(XrayConfigConstants.TunGatewayV4);
            var autoRoutes = settings.TunIpv6Enabled
                ? CreateStringArray(XrayConfigConstants.TunAutoRouteV4, XrayConfigConstants.TunAutoRouteV6)
                : CreateStringArray(XrayConfigConstants.TunAutoRouteV4);

            var tunSettings = new JsonObject
            {
                ["name"] = XrayConfigConstants.TunInterfaceName,
                ["mtu"] = XrayConfigConstants.NormalizeTunMtu(settings.TunMtu),
                ["gateway"] = gateway,
                ["autoSystemRoutingTable"] = autoRoutes,
                ["autoOutboundsInterface"] = XrayConfigConstants.TunOutboundInterfaceAuto
            };

            if (IsLeakGuardActive(settings))
            {
                // Windows queries the DNS servers of every interface, each through its own
                // interface, so routes alone do not keep lookups inside the TUN. The "dns"
                // filter blocks those; the core then requires a resolver on the TUN itself,
                // inside the gateway or routed range. The address is nominal: the port-53 lead
                // rule hands every query from tun-in to dns-out, so nothing is ever sent to it.
                tunSettings["dns"] = CreateStringArray(XrayConfigConstants.TunDnsV4);
                // "misconfigtun" blocks the IP version that has no route into the TUN, which
                // is IPv6 unless TunIpv6Enabled is on.
                tunSettings["autoSystemWfpBlockLeak"] = CreateStringArray("dns", "misconfigtun");
            }

            return new JsonObject
            {
                ["tag"] = XrayConfigConstants.TunInboundTag,
                ["protocol"] = "tun",
                ["settings"] = tunSettings,
                ["sniffing"] = XrayInboundSniffing.Create(
                    fakeDnsEnabled: settings.FakeDnsEnabled,
                    leakGuardActive: IsLeakGuardActive(settings)),
            };
        }

        /// <summary>
        /// True when DNS queries entering through the TUN are answered by xray's own DNS module
        /// (a port-53 rule to dns-out) rather than forwarded. FakeDNS needs that to hand out
        /// fake IPs; the leak guard needs it because the resolver it puts on the TUN is nominal.
        /// </summary>
        private static bool IsTunDnsHijacked(AppSettings settings) =>
            IsFakeDnsActive(settings) || IsLeakGuardActive(settings);

        /// <summary>True when the generated TUN inbound carries the WFP leak filters.</summary>
        private static bool IsLeakGuardActive(AppSettings settings) =>
            settings.IsTunMode && settings.TunLeakGuardEnabled;

        /// <summary>
        /// True when the config's TUN inbound blocks other programs' DNS outside the TUN
        /// (<c>autoSystemWfpBlockLeak</c> lists "dns"), which is what obliges dns-out to answer
        /// every query type — see <see cref="ApplyDnsForwarding"/>. Read back from the built
        /// config rather than from settings, like the system proxy port: a profile started
        /// from the template while the guard was on carries these filters in its own inbound,
        /// whatever the setting says by the time it runs.
        /// </summary>
        private static bool TunBlocksOutsideDns(JsonObject config) =>
            config["inbounds"] is JsonArray inbounds
            && inbounds.OfType<JsonObject>().Any(inbound =>
                IsString(inbound["protocol"], "tun")
                && inbound["settings"] is JsonObject tunSettings
                && tunSettings["autoSystemWfpBlockLeak"] is JsonArray leaks
                && leaks.Any(leak => IsString(leak, "dns")));

        private static bool IsString(JsonNode? node, string expected) =>
            node is JsonValue value
            && value.TryGetValue<string>(out var text)
            && string.Equals(text, expected, StringComparison.OrdinalIgnoreCase);

    }
}
