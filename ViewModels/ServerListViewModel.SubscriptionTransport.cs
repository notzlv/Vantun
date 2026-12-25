using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using XrayUI.Helpers;
using XrayUI.Models;
using XrayUI.Services;

namespace XrayUI.ViewModels
{
    public sealed partial class ServerListViewModel
    {
        // All redirects are checked explicitly and HWID is attached per request only.

        private static HttpClient CreateSubscriptionHttpClient(bool allowAutoRedirect = true)
        {
            // Covers the whole operation (connect + TLS + body read), not just the response headers.
            // A subscription body is small enough that anything which will succeed lands well inside
            // this; past it we would only be delaying the same error, and Update all multiplies the
            // wait by ceil(count / MaxConcurrentRefresh).
            var client = new HttpClient(new HttpClientHandler
            {
                Proxy = new RunningCoreOrSystemProxy(),
                UseProxy = true,
                AllowAutoRedirect = allowAutoRedirect,
            })
            { Timeout = TimeSpan.FromSeconds(10) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd(SubscriptionUserAgent);
            return client;
        }

        /// <summary>Set by MainViewModel: the local proxy URL while the core is running, null
        /// otherwise. Static because the shared <see cref="Http"/> client is; wired once at
        /// composition time.</summary>
        internal static Func<string?>? GetLocalProxyUrl { get; set; }

        /// <summary>
        /// Routes subscription fetches through the running core's local proxy inbound instead of
        /// trusting the Windows proxy settings. IsProxyRunning only says the core is up: in manual
        /// mode the system proxy stays untouched, so a default HttpClient would fetch DIRECT, fail
        /// on proxy-only links, and — because a failed attempt advances the schedule anchor — burn
        /// the whole interval silently. GetProxy is consulted per request, so start/stop and port
        /// edits are picked up without rebuilding the client. With the core stopped or no local
        /// proxy inbound, this falls back to the system default.
        /// </summary>
        private sealed class RunningCoreOrSystemProxy : IWebProxy
        {
            public ICredentials? Credentials { get; set; }

            public Uri? GetProxy(Uri destination) =>
                GetLocalProxyUrl?.Invoke() is { } proxyUrl
                    ? new Uri(proxyUrl)
                    : HttpClient.DefaultProxy.GetProxy(destination);

            public bool IsBypassed(Uri host) =>
                GetLocalProxyUrl?.Invoke() is null && HttpClient.DefaultProxy.IsBypassed(host);
        }

        private static async Task<(List<ServerEntry>? entries, string? error)> FetchSubscriptionNodesAsync(SubscriptionEntry sub)
        {
            // Kick off the traffic/expiry probe concurrently with the node fetch, headers-only so the
            // clash config body is never downloaded. Deliberately not deferred until the node fetch
            // shows no header: measured against real providers, ~95% emit `subscription-userinfo` only
            // to a Clash-looking UA, which the v2rayN fetch below never sends. Probing lazily would
            // therefore add a serial round trip to almost every refresh (a + b instead of max(a, b))
            // to save a request on the rare provider that answers any UA.
            var url = sub.Url;
            var sendHwid = sub.SendHwid;
            var metaTask = FetchSubscriptionAsync(url, ClashUserAgent, sendHwid, headersOnly: true, timeout: SubscriptionMetaTimeout);

            var (raw, mainUsage, error) = await FetchSubscriptionAsync(url, userAgent: null, sendHwid: sendHwid);

            // Best-effort, and applied even if node parsing fails below. The probe wins when it lands;
            // the node response is the fallback for the minority of providers that do answer a v2rayN
            // UA, so a probe that timed out no longer leaves stale figures on the card. A miss on both
            // keeps the previous figures. A response that *did* carry the header mirrors it exactly, so
            // a dropped quota/expiry clears — leaving a stale date would keep re-saving it forever.
            var usage = (await metaTask).usage ?? mainUsage;
            if (usage is { } u)
                sub.Usage = u;

            if (raw == null)
                return (null, error);

            List<ServerEntry> entries;
            try { entries = await SubscriptionParser.ParseDetachedAsync(raw); }
            catch (DamagedSubscriptionException) { return (null, Loc.GetString("Subscription_DamagedData")); }
            catch (System.IO.InvalidDataException) { return (null, Loc.GetString("Subscription_TooLarge")); }
            var hadPlaceholders = entries.RemoveAll(IsProviderPlaceholder) > 0;
            if (hadPlaceholders && entries.Count == 0)
                return (null, Loc.GetString(sendHwid ? "Subscription_HwidRejected" : "Subscription_HwidRequired"));

            if (entries.Count == 0)
            {
                // Nothing parsed as a v2rayN link list, and the first response wasn't YAML either.
                // Many providers do UA-based content negotiation and only emit a Clash/mihomo config
                // when the request *looks* like Clash, so the v2rayN fetch above never saw that YAML.
                // Re-fetch once with a Clash UA before giving up. Only reached on a zero-hit first
                // fetch, so normal link-list subscriptions never pay for this extra request. A network
                // error on the retry is ignored: the first fetch succeeded, its content was just
                // unparseable, so the NoParsed error below is the accurate outcome.
                var (clashRaw, clashUsage, clashError) = await FetchSubscriptionAsync(url, ClashUserAgent, sendHwid);

                // Same UA as the probe, so this response carries the header whenever the probe would
                // have. Worth taking when the probe itself came back empty (typically a timeout).
                if (usage == null && clashUsage is { } cu)
                    sub.Usage = cu;

                if (clashRaw != null)
                {
                    try { entries = await SubscriptionParser.ParseDetachedAsync(clashRaw); }
                    catch (DamagedSubscriptionException) { return (null, Loc.GetString("Subscription_DamagedData")); }
                    catch (System.IO.InvalidDataException) { return (null, Loc.GetString("Subscription_TooLarge")); }
                    hadPlaceholders = entries.RemoveAll(IsProviderPlaceholder) > 0;
                    if (hadPlaceholders && entries.Count == 0)
                        return (null, Loc.GetString(sendHwid ? "Subscription_HwidRejected" : "Subscription_HwidRequired"));
                }
                else if (clashError is not null && sendHwid)
                    return (null, clashError);
            }

            if (entries.Count == 0)
                return (null, L.Subscription_NoParsed);
            entries.RemoveAll(entry => !CoreOutboundSettings.IsSupported(entry.Protocol));
            if (entries.Count == 0)
                return (null, Loc.GetString("Subscription_UnsupportedProtocol"));

            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                SubscriptionDownloadLimits.SecureImportedNode(entry);
                if (string.IsNullOrEmpty(entry.Name))
                    entry.Name = $"{sub.Name} #{i + 1}";
                entry.SubscriptionId = sub.Id;
            }

            return (entries, null);
        }

        // Some providers encode a notice as dummy VLESS entries rather than a real server.
        private static bool IsProviderPlaceholder(ServerEntry entry) =>
            entry.Host == "0.0.0.0" && entry.Port == 1;

        // One subscription request, shared by the node fetch, the Clash-UA retry and the traffic probe.
        // A null userAgent leaves the request with no UA of its own, so it inherits the shared client's
        // default v2rayN UA. headersOnly skips the body (raw comes back null) for probes that only want
        // the `subscription-userinfo` header; timeout overrides the shared client's. Never throws —
        // failures come back in error, and usage is simply null when the provider didn't send the header.
        private static async Task<(string? raw, SubscriptionUserInfo? usage, string? error)> FetchSubscriptionAsync(
            string url, string? userAgent, bool sendHwid, bool headersOnly = false, TimeSpan? timeout = null, Action<HttpResponseMessage>? inspect = null)
        {
            try
            {
                // No identifying headers on plain HTTP, or on redirects to another origin.
                if (!Uri.TryCreate(url, UriKind.Absolute, out var original))
                    return (null, null, L.Subscription_UnknownError);
                if (!SubscriptionDeviceIdentity.IsSecure(original))
                    return (null, null, Loc.GetString("Subscription_HttpsRequired"));
                using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(10));
                var current = original;
                for (int redirects = 0; ; redirects++)
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, current);
                    if (userAgent != null)
                        req.Headers.UserAgent.ParseAdd(userAgent);
                    if (sendHwid)
                        SubscriptionDeviceIdentity.AddHeaders(req, true,
                            System.IO.Path.Combine(AppPaths.LocalAppDataDir, "subscription-device-id"));
                    using var resp = await Http.SendAsync(
                        req,
                        HttpCompletionOption.ResponseHeadersRead,
                        cts.Token);
                    if (SubscriptionDeviceIdentity.IsRedirect(resp.StatusCode))
                    {
                        if (redirects >= 5 || resp.Headers.Location is not { } location ||
                            !Uri.TryCreate(current, location, out var next) ||
                            !SubscriptionDeviceIdentity.IsSecure(next) ||
                            (sendHwid && !SubscriptionDeviceIdentity.CanRedirect(original, next)))
                            return (null, null, Loc.GetString(sendHwid ? "Subscription_HwidRedirect" : "Subscription_HttpsRequired"));
                        current = next;
                        continue;
                    }
                    if (SubscriptionDeviceIdentity.HeaderTrue(resp, "x-hwid-max-devices-reached") ||
                        SubscriptionDeviceIdentity.HeaderTrue(resp, "x-hwid-limit"))
                        return (null, null, Loc.GetString("Subscription_HwidLimit"));
                    if (SubscriptionDeviceIdentity.HeaderTrue(resp, "x-hwid-not-supported"))
                        return (null, null, Loc.GetString(sendHwid ? "Subscription_HwidRejected" : "Subscription_HwidRequired"));
                    if (!resp.IsSuccessStatusCode)
                        return (null, null, Loc.Format("Subscription_HttpError", (int)resp.StatusCode));
                    if (!headersOnly && SubscriptionDownloadLimits.IsPartial(resp))
                        return (null, null, Loc.GetString("Subscription_DamagedData"));
                    inspect?.Invoke(resp);
                    return (headersOnly ? null : await SubscriptionDownloadLimits.ReadBodyAsync(resp.Content, cts.Token), ReadUserInfo(resp), null);
                }
            }
            catch (DamagedSubscriptionException)
            {
                return (null, null, Loc.GetString("Subscription_DamagedData"));
            }
            catch (System.IO.InvalidDataException)
            {
                return (null, null, Loc.GetString("Subscription_TooLarge"));
            }
            catch (OperationCanceledException)
            {
                return (null, null, Loc.GetString("Subscription_Timeout"));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Subscriptions] Fetch failed: {ex.GetType().Name}");
                return (null, null, L.Subscription_FetchFailed);
            }
        }

        // `subscription-userinfo` lands on the response or the content headers depending on the server.
        // Null when absent, which the caller reads as "no news" rather than "quota cleared".
        private static SubscriptionUserInfo? ReadUserInfo(HttpResponseMessage resp) =>
            resp.Headers.TryGetValues("subscription-userinfo", out var values) ||
            resp.Content.Headers.TryGetValues("subscription-userinfo", out values)
                ? ParseSubscriptionUserInfo(values.FirstOrDefault())
                : null;

        // Parses `upload=..; download=..; total=..; expire=..` (bytes; expire in unix seconds).
        private static SubscriptionUserInfo ParseSubscriptionUserInfo(string? value)
        {
            long? up = null, down = null, total = null;
            DateTimeOffset? expire = null;
            if (string.IsNullOrWhiteSpace(value))
                return default;

            foreach (var part in value.Split(';'))
            {
                var kv = part.Split('=', 2);
                if (kv.Length != 2) continue;
                var key = kv[0].Trim();
                var val = kv[1].Trim();
                switch (key)
                {
                    case "upload":   if (long.TryParse(val, out var u)) up = u; break;
                    case "download": if (long.TryParse(val, out var d)) down = d; break;
                    case "total":    if (long.TryParse(val, out var t)) total = t; break;
                    case "expire":   if (long.TryParse(val, out var e) && e > 0) expire = DateTimeOffset.FromUnixTimeSeconds(e); break;
                }
            }
            return new SubscriptionUserInfo(up, down, total, expire);
        }
    }
}
