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
        private static JsonObject BuildRouting(AppSettings settings)
        {
            // Global mode bypasses both AdvancedRouting and the smart-mode default template;
            // it always force-routes everything to the proxy outbound after the TUN prefix.
            if (settings.RoutingMode == "global")
            {
                return BuildGlobalRouting(settings);
            }

            // Smart mode: AdvancedRouting (if set) replaces the default routing template.
            // TUN lead rules and CustomRules are merged on top, so the user cannot lock
            // themselves out of TUN-required system traffic by writing a bad advanced JSON.
            var hasAdvancedRouting = settings.AdvancedRouting is not null;
            var baseRouting = hasAdvancedRouting
                ? (JsonObject)settings.AdvancedRouting!.DeepClone()
                : BuildDefaultRoutingTemplate(settings, includeFallback: false);

            // baseRouting is exclusively owned (fresh clone or fresh build). Build a fresh rules
            // array so the TUN lead rules can be put in front of the user's own.
            var baseRules = baseRouting["rules"] as JsonArray ?? new JsonArray();
            var rules = BuildSmartRules(settings, baseRules);
            baseRouting["rules"] = rules;

            if (!hasAdvancedRouting)
            {
                AddDefaultProxyFallbackRule(rules);
            }

            if (baseRouting["domainStrategy"] is null)
            {
                baseRouting["domainStrategy"] = "AsIs";
            }

            return baseRouting;
        }

        private static JsonObject BuildGlobalRouting(AppSettings settings)
        {
            var rules = new JsonArray();
            AppendTunLeadRules(rules, settings);

            AppendTunUdp443BlockRule(rules, settings);

            AddNode(rules, new JsonObject
            {
                ["type"] = "field",
                ["outboundTag"] = ProxyOutboundTag,
                ["network"] = "tcp,udp"
            });

            return new JsonObject
            {
                ["domainStrategy"] = "AsIs",
                ["rules"] = rules
            };
        }

        /// <summary>
        /// Builds smart-mode rules. In TUN mode, process rules from both the UI and
        /// AdvancedRouting are promoted before the UDP/443 quench rule so explicit
        /// per-process bypasses for QUIC-based clients are not shadowed.
        /// </summary>
        private static JsonArray BuildSmartRules(AppSettings settings, JsonArray baseRules)
        {
            var rules = new JsonArray();

            if (settings.IsTunMode)
            {
                AppendTunLeadRules(rules, settings);
                AddCustomRules(rules, settings.CustomRules, IsProcessCustomRule);
                AddClonedRules(rules, baseRules, IsProcessRoutingRule);
                AppendTunUdp443BlockRule(rules, settings);
                AddCustomRules(rules, settings.CustomRules, rule => !IsProcessCustomRule(rule));
                AddClonedRules(rules, baseRules, rule => !IsProcessRoutingRule(rule));
            }
            else
            {
                AddCustomRules(rules, settings.CustomRules, _ => true);
                AddClonedRules(rules, baseRules, _ => true);
            }

            return rules;
        }

        /// <summary>
        /// Adds the fixed TUN lead rules that must stay before user/advanced rules:
        /// FakeDNS DNS capture first, then xray/self direct.
        /// </summary>
        private static void AppendTunLeadRules(JsonArray rules, AppSettings settings)
        {
            if (!settings.IsTunMode) return;

            if (IsTunDnsHijacked(settings))
            {
                // Must precede the self/xray direct rule so DNS queries from tun-in get
                // intercepted by xray's internal DNS handler (and the fakedns pool) rather
                // than being forwarded upstream.
                AddNode(rules, new JsonObject
                {
                    ["type"] = "field",
                    ["inboundTag"] = CreateStringArray(XrayConfigConstants.TunInboundTag),
                    ["port"] = "53",
                    ["outboundTag"] = XrayConfigConstants.DnsOutboundTag,
                });
            }

            AddNode(rules, new JsonObject
            {
                ["type"] = "field",
                ["outboundTag"] = DirectOutboundTag,
                // Keep the plain process-name fallback as well as Xray's path sugars. Process
                // attribution for a second helper core can occasionally lack the full path.
                ["process"] = CreateStringArray("self/", "xray/", "xray")
            });
        }

        private static void AppendTunUdp443BlockRule(JsonArray rules, AppSettings settings)
        {
            if (!settings.IsTunMode) return;

            AddNode(rules, new JsonObject
            {
                ["type"] = "field",
                ["outboundTag"] = BlockOutboundTag,
                ["network"] = "udp",
                ["port"] = "443"
            });
        }

        private static void AddCustomRules(
            JsonArray rules,
            IEnumerable<CustomRoutingRule>? customRules,
            Func<CustomRoutingRule, bool> predicate)
        {
            if (customRules is null) return;

            foreach (var rule in customRules)
            {
                if (!rule.IsEnabled || rule.MatchValues.Count == 0 || !predicate(rule))
                    continue;

                AddNode(rules, CustomRuleToJsonObject(rule));
            }
        }

        private static void AddClonedRules(
            JsonArray rules,
            JsonArray sourceRules,
            Func<JsonNode?, bool> predicate)
        {
            foreach (var rule in sourceRules)
            {
                if (rule is null || !predicate(rule))
                    continue;

                AddNode(rules, rule.DeepClone());
            }
        }

        private static bool IsProcessCustomRule(CustomRoutingRule rule) => rule.Type == "process";

        private static bool IsProcessRoutingRule(JsonNode? rule) =>
            rule is JsonObject ruleObject && ruleObject["process"] is not null;

        /// <summary>
        /// The default smart-mode routing object — proxy Google, direct domestic geosite/geoip
        /// (per settings.RoutingRegion), fallback everything else to proxy. Returned as a fresh JsonObject so callers can
        /// either inject it into the live xray config or persist it as the seed of
        /// settings.AdvancedRouting (the "advanced editor" template).
        /// </summary>
        public static JsonObject BuildDefaultRoutingTemplate(AppSettings settings, bool includeFallback = true)
        {
            var rules = new JsonArray();

            AddNode(rules, new JsonObject
            {
                ["type"] = "field",
                ["outboundTag"] = ProxyOutboundTag,
                ["domain"] = CreateStringArray("geosite:google")
            });
            var (geositeDomestic, geoipDomestic) = RegionGeoTokens(settings.RoutingRegion);
            AddNode(rules, new JsonObject
            {
                ["type"] = "field",
                ["outboundTag"] = DirectOutboundTag,
                ["domain"] = CreateStringArray(geositeDomestic, "geosite:private")
            });
            AddNode(rules, new JsonObject
            {
                ["type"] = "field",
                ["outboundTag"] = DirectOutboundTag,
                ["ip"] = CreateStringArray(geoipDomestic, "geoip:private")
            });
            if (includeFallback)
            {
                AddDefaultProxyFallbackRule(rules);
            }

            return new JsonObject
            {
                ["domainStrategy"] = "AsIs",
                ["rules"] = rules
            };
        }

        private static void AddDefaultProxyFallbackRule(JsonArray rules)
        {
            AddNode(rules, new JsonObject
            {
                ["type"] = "field",
                ["outboundTag"] = ProxyOutboundTag,
                ["network"] = "tcp,udp"
            });
        }

        /// <summary>
        /// Maps a routing region code to its domestic geosite/geoip tokens. "cn" (default) uses
        /// geosite:cn / geoip:cn; "ru"/"ir" use geosite:category-ru|ir + geoip:ru|ir — the shipped
        /// geosite.dat (Loyalsoldier) has no bare geosite:ru / geosite:ir, only the category-* lists.
        /// </summary>
        private static (string geosite, string geoip) RegionGeoTokens(string? region) => region switch
        {
            "ru" => ("geosite:category-ru", "geoip:ru"),
            "ir" => ("geosite:category-ir", "geoip:ir"),
            _    => ("geosite:cn", "geoip:cn"),
        };

        /// <summary>
        /// Default "direct" DNS resolver for the selected region, used only when the user hasn't set
        /// <see cref="AppSettings.DirectDnsServer"/>. CN uses AliDNS; RU/IR use well-known
        /// in-country public resolvers (Yandex / Shecan).
        ///
        /// Deliberately not split by TUN mode. It used to be (223.5.5.5 under TUN, 114.114.114.114
        /// otherwise), which was residue from the original two hardcoded server lists rather than a
        /// decision: DNS here is split-horizon either way — domestic domains to this resolver,
        /// everything else to the proxy resolver — so leak prevention comes from that structure,
        /// not from which domestic resolver answers. The RU and IR arms never made the distinction
        /// either. AliDNS is the better single default: anycast, and it supports EDNS Client Subnet,
        /// which 114DNS does not, so CDN answers land geographically closer.
        /// </summary>
        private static string DefaultDirectDns(string? region) => region switch
        {
            "ru" => "77.88.8.8",
            "ir" => "178.22.122.100",
            _    => "223.5.5.5",
        };

        private static JsonObject CustomRuleToJsonObject(CustomRoutingRule rule)
        {
            var node = new JsonObject
            {
                ["type"] = "field",
                ["outboundTag"] = rule.OutboundTag,
            };
            switch (rule.Type)
            {
                case "ip":      node["ip"]      = CreateStringArray(rule.MatchValues); break;
                case "process": node["process"] = CreateStringArray(rule.MatchValues); break;
                default:        node["domain"]  = CreateStringArray(rule.MatchValues); break;
            }
            return node;
        }

        private static JsonObject BuildDns(AppSettings settings)
        {
            var (geositeDomestic, _) = RegionGeoTokens(settings.RoutingRegion);
            var directDns = settings.DirectDnsServer ?? DefaultDirectDns(settings.RoutingRegion);
            var proxyDns = settings.ProxyDnsServer ?? DefaultProxyDns;

            var directEntry = new JsonObject
            {
                ["address"]      = directDns,
                ["domains"]      = CreateStringArray(geositeDomestic, "geosite:private"),
                ["skipFallback"] = true,
            };


            var proxyEntry = new JsonObject
            {
                ["address"] = proxyDns,
            };

            var servers = new JsonArray();
            if (IsFakeDnsActive(settings))
            {
                // FakeDNS must be first: it answers initial client lookups with fake IPs. The
                // real DNS entries below handle outbound-side resolution after sniffing recovers
                // the original domain.
                AddValue(servers, XrayConfigConstants.FakeDnsServerTag);
            }
            AddNode(servers, directEntry);
            AddNode(servers, proxyEntry);

            return new JsonObject
            {
                ["servers"]       = servers,
                ["queryStrategy"] = settings.DnsQueryStrategy,
                ["disableCache"]  = !settings.DnsCacheEnabled
            };
        }

        private static JsonArray CreateStringArray(params string[] values)
        {
            var array = new JsonArray();
            foreach (var value in values)
            {
                AddValue(array, value);
            }

            return array;
        }

        private static JsonArray CreateStringArray(IEnumerable<string> values)
        {
            var array = new JsonArray();
            foreach (var value in values)
            {
                AddValue(array, value);
            }

            return array;
        }

        private static void AddNode(JsonArray array, JsonNode node)
        {
            array.Add(node);
        }

        private static void AddValue(JsonArray array, string value)
        {
            array.Add((JsonNode?)JsonValue.Create(value));
        }

    }
}
