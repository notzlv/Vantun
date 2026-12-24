using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using XrayUI.Helpers;
using XrayUI.Models;

namespace XrayUI.Services
{
    /// <summary>
    /// "Real delay" latency test (v2rayN-style): routes a real HTTP request through each server
    /// and times the round trip. Spins up a dedicated throwaway xray core with its own ports and
    /// config — completely separate from the live connection owned by <see cref="XrayService"/> —
    /// so it works even when nothing is connected and never disturbs the user's active session.
    ///
    /// A chain is measured through both hops (its exit hop dialing through its entry hop, as the
    /// live config builds it), so its number is the full chain's round trip.
    /// </summary>
    public sealed class RealLatencyProbeService
    {
        private readonly SettingsService _settings;
        private readonly TunService _tunService;

        /// <summary>
        /// Live "a TUN session currently owns the default route" check, wired by the composition
        /// root (same callback pattern as ControlPanelViewModel.GetSelectedServer). Preferred over
        /// settings.IsTunMode, which is persisted runtime state that lags the UI toggle and can
        /// survive a crash as a stale true.
        /// </summary>
        public Func<bool> IsTunActive { get; set; } = () => false;

        public RealLatencyProbeService(SettingsService settings, TunService tunService)
        {
            _settings = settings;
            _tunService = tunService;
        }

        // HTTPS on purpose. Some CDN/Worker-fronted nodes never relay plaintext HTTP to a domain
        // target (and SOCKS5 here hands the core the hostname, not an IP), so the http:// form of
        // this URL timed out on every node of such a subscription even though they browse fine.
        // Same URL as mihomo's default health check.
        private const string TestUrl = ConnectionChecks.Primary;

        private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(7);

        // Limit simultaneous tunnel handshakes on bandwidth-constrained links.
        private const int MaxConcurrency = 10;

        // Upper bound on waiting for the throwaway core's readiness line (printed after every
        // socks inbound is bound — see XrayReadySignal). Normally arrives in tens of ms; the
        // cap reproduces the old fixed-delay behavior if the core stays silent.
        private static readonly TimeSpan CoreReadyCap = TimeSpan.FromSeconds(2);

        /// <summary>
        /// How many nodes the core may reject, one restart each, before the run is given up as
        /// failed. A rejection is a config-parse error, so each restart costs a process spawn
        /// plus a parse of the whole config (about 180 ms at 2,000 nodes); the cap bounds a list
        /// made almost entirely of unloadable nodes. Plaintext nodes the core is certain to
        /// refuse never reach the core, so they do not count against it.
        /// </summary>
        private const int MaxRejectedNodes = 32;

        // Dedicated config path, separate from XrayService's xray_config.json so a test never
        // clobbers the live session's config file.
        private static readonly string ConfigPath = AppPaths.XraySpeedtestConfigPath;

        // One run at a time: every run writes ConfigPath and deletes it when done, so a
        // single-node test overlapping the toolbar sweep would hand one core the other's config
        // (its probes then hit ports nobody listens on).
        private readonly SemaphoreSlim _runGate = new(1, 1);

        /// <summary>Populated when the test core fails to start; empty on success.</summary>
        public string LastError { get; private set; } = string.Empty;

        /// <summary>
        /// Probes every server in <paramref name="servers"/> and reports each result through
        /// <paramref name="onResult"/> (latency in ms, or -1 for timeout, -2 for other errors) as it lands.
        /// The HTTP timing runs off the UI thread for accuracy; <paramref name="onResult"/> is
        /// marshalled back to the calling (UI) thread, so it may touch bound state directly.
        /// </summary>
        /// <param name="availableServers">The whole server list, which chains resolve their hops
        /// from (a hop may be outside <paramref name="servers"/>). Read on the calling (UI)
        /// thread, so the live collection is fine.</param>
        public async Task ProbeAllAsync(
            IReadOnlyList<ServerEntry> servers,
            IEnumerable<ServerEntry> availableServers,
            Action<ServerEntry, int> onResult,
            CancellationToken ct = default, bool head = false)
        {
            // No ConfigureAwait(false): the run must start on the caller's (UI) thread, whose
            // context it captures for onResult and on which it reads availableServers.
            await _runGate.WaitAsync(ct);
            try
            {
                var groups = ProbeGroups.Create(servers);
                await ProbeAllCoreAsync(new List<ServerEntry>(groups.Keys), availableServers,
                    (server, ms) =>
                    {
                        foreach (var alias in groups[server]) onResult(alias, ms);
                    }, ct, head: head);
            }
            finally
            {
                _runGate.Release();
            }
        }

        private static async Task<int> MeasureHttpAsync(int port, CancellationToken ct, bool head)
        {
            using var client = ConnectionChecks.Via(port);
            var ms = await HttpLatencyMeasurement.MeasureAsync(client, TestUrl, ProbeTimeout, ct, head).ConfigureAwait(false);
            return ms >= 0 ? ms : await HttpLatencyMeasurement.MeasureAsync(client,
                ConnectionChecks.Secondary, ProbeTimeout, ct, head).ConfigureAwait(false);
        }

        internal async Task<int> MeasureOneAsync(ServerEntry server, IEnumerable<ServerEntry> nodes, CancellationToken ct, bool head = false)
        {
            var result = HttpLatencyMeasurement.Failed;
            bool attributable = await WithNodeAsync(server, nodes, async port => { result = await MeasureHttpAsync(port, ct, head); }, ct);
            return attributable ? result : ProbePathGuard.Unmeasurable;
        }

        internal async Task<bool> WithNodeAsync(ServerEntry server, IEnumerable<ServerEntry> nodes,
            Func<int, Task> action, CancellationToken ct)
        {
            await _runGate.WaitAsync(ct);
            try { return await ProbeAllCoreAsync(new[] {server}, nodes, (_, _) => { }, ct, action); }
            finally { _runGate.Release(); }
        }

        // Only called by an explicitly requested deep quality check. Cap, deduplication,
        // per-node timeouts, serialization and cancellation are handled by BoundedSpeedProbe.
        internal Task<IReadOnlyDictionary<string, double?>> MeasureCandidateSpeedsAsync(
            IReadOnlyList<ServerEntry> ranked, IReadOnlyList<ServerEntry> nodes, CancellationToken ct)
        {
            var snapshot = new List<ServerEntry>(nodes);
            return BoundedSpeedProbe.MeasureRankedAsync(ranked, async (node, token) =>
            {
                double? result = null;
                bool attributable = await WithNodeAsync(node, snapshot, async port =>
                {
                    // Explicit SOCKS on the throwaway core; never the system route.
                    using var client = ConnectionChecks.Via(port, discardUnreadBody: true);
                    result = await BoundedSpeedProbe.MeasureHttpAsync(client, token).ConfigureAwait(false);
                }, token);
                return attributable ? result : null;
            }, ct);
        }

        // Use the same throwaway core, hop resolution and interface pin as the list.
        internal async Task<NodeReport> DiagnoseAsync(ServerEntry server, IEnumerable<ServerEntry> all,
            string? entryUrl, CancellationToken ct)
        {
            await _runGate.WaitAsync(ct);
            try
            {
                NodeReport? report = null;
                await ProbeAllCoreAsync(new[] { server }, all, (_, _) => { }, ct, async port =>
                {
                    using var client = ConnectionChecks.Via(port);
                    var primary = await ConnectionChecks.RequestAsync(client, TestUrl, ct);
                    var secondary = await ConnectionChecks.RequestAsync(client, ConnectionChecks.Secondary, ct);
                    var entry = ConnectionChecks.EntryUrl(entryUrl) is string url
                        ? await ConnectionChecks.RequestAsync(client, url, ct, head: true)
                        : new CheckResult(CheckState.Skipped);
                    report = new(primary, secondary, entry);
                });
                return report ?? new(new(CheckState.Core), new(CheckState.Skipped), new(CheckState.Skipped));
            }
            finally { _runGate.Release(); }
        }

        private async Task<bool> ProbeAllCoreAsync(
            IReadOnlyList<ServerEntry> servers,
            IEnumerable<ServerEntry> availableServers,
            Action<ServerEntry, int> onResult,
            CancellationToken ct, Func<int, Task>? diagnose = null, bool head = false)
        {
            LastError = string.Empty;
            if (servers.Count == 0)
                return true;

            // Capture the caller's context (the UI thread) so results marshal back to it for safe
            // binding updates, while the timing itself runs off-thread (ConfigureAwait(false)) —
            // UI-thread scheduling delay must not inflate the measured RTT. A result reported
            // while still on that thread (before the first real await) lands inline, so it falls
            // inside the caller's batch instead of after a run that ended without yielding.
            var ui = SynchronizationContext.Current;
            void Report(ServerEntry s, int ms)
            {
                if (ui is null || SynchronizationContext.Current == ui)
                    onResult(s, ms);
                else
                    ui.Post(_ => onResult(s, ms), null);
            }

            if (!File.Exists(XrayService.ExePath))
            {
                LastError = Loc.Format("Xray_ExeNotFound", XrayService.ExePath);
                foreach (var s in servers)
                    Report(s, ProbePathGuard.Unmeasurable);
                return false;
            }

            // 1. Resolve each node to the hops that carry it (a chain: exit through entry) and
            // report the ones that cannot run: a chain whose hops do not resolve, or any hop
            // PlaintextProxyRule says the core will refuse (dialerProxy does not exempt a chain's
            // exit hop). Give each of the rest a free loopback port.
            var entries = new List<SpeedtestNode>(servers.Count);
            foreach (var s in servers)
            {
                if (XrayConfigBuilder.TryResolveHops(s, availableServers, out var exit, out var chainEntry)
                    && !XrayConfigBuilder.IsRefusedAsPlaintext(exit)
                    && (chainEntry is null || !XrayConfigBuilder.IsRefusedAsPlaintext(chainEntry)))
                    entries.Add(new SpeedtestNode(s, LoopbackPort.PickFree(), exit, chainEntry));
                else
                    Report(s, HttpLatencyMeasurement.Failed);
            }
            if (entries.Count < servers.Count)
                Debug.WriteLine($"[RealLatencyProbe] 跳过 {servers.Count - entries.Count} 个内核必拒的明文节点或链路不全的链式节点");
            if (entries.Count == 0)
                return true;

            // 2. Bind the throwaway core to the physical egress while TUN owns the default
            // route. autoOutboundsInterface belongs to the live core's TUN inbound and does not
            // protect this second xray process, so its proxy outbounds need an explicit sockopt.
            var settings = await _settings.LoadSettingsAsync().ConfigureAwait(false);
            bool tunActive = IsTunActive();
            var outboundInterface = tunActive
                ? _tunService.ResolveOutboundInterface(settings.TunOutboundInterface, requireVerifiedHardware: true)
                : null;
            if (tunActive)
            {
                // WireGuard cannot take the interface pin on the hop that physically dials out.
                // Never leak a check to the active tunnel or penalize its candidate for a local limitation.
                entries.RemoveAll(e =>
                {
                    if (ProbePathGuard.CanMeasure(true, outboundInterface, (e.ChainEntry ?? e.Exit).Protocol)) return false;
                    Report(e.Server, ProbePathGuard.Unmeasurable);
                    return true;
                });
                if (entries.Count == 0)
                {
                    LastError = Loc.GetString("Check_UnverifiedProbeRoute");
                    return false;
                }
            }
            Debug.WriteLine($"[RealLatencyProbe] 测速出口网卡: {outboundInterface ?? "系统默认路由"}");

            Process? process = null;

            try
            {
                // 3-5. Write the dedicated multi-inbound speed-test config and start the
                // throwaway core on it. One config carries every node, and the core refuses the
                // whole file over a single outbound it will not load (a removed Shadowsocks
                // cipher, a plaintext node step 1 could not rule on). Its error names that
                // outbound, so that node is reported failed and the core restarted without it;
                // otherwise one such node in a subscription fails the test for every other.
                try { File.Delete(ConfigPath); } catch { } // Remove obsolete temporary config.
                int rejectedNodes = 0;
                while (true)
                {
                    string configJson = XrayConfigBuilder.BuildSpeedtestConfig(entries, outboundInterface);


                    var output = new StringBuilder();
                    process = await StartCoreAsync(configJson, output, ct).ConfigureAwait(false);
                    if (!process.HasExited)
                        break;

                    // Exited is not yet drained: wait for the redirected streams to reach EOF so
                    // the "Failed to start" line is in the log before it is read for the tag.
                    await XrayService.DrainOutputAsync(process, ct).ConfigureAwait(false);
                    string log;
                    lock (output) log = output.ToString().Trim();
                    string failure = XrayService.DescribeStartFailure(log, process.ExitCode, out var diagnosis);
                    process.Dispose();
                    process = null;

                    int rejected = XrayConfigBuilder.SpeedtestEntryIndex(diagnosis.OutboundTag);
                    if (rejected < 0 || rejected >= entries.Count || ++rejectedNodes > MaxRejectedNodes)
                    {
                        // Not a failure one node can be blamed for (or far too many of them).
                        LastError = failure;
                        foreach (var e in entries)
                            Report(e.Server, ProbePathGuard.Unmeasurable);
                        return false;
                    }

                    Debug.WriteLine($"[RealLatencyProbe] 内核拒绝节点 {entries[rejected].Server.Name}: {failure}");
                    Report(entries[rejected].Server, HttpLatencyMeasurement.Failed);
                    entries.RemoveAt(rejected);
                    if (entries.Count == 0)
                    {
                        LastError = failure;
                        return true;
                    }
                }

                if (diagnose != null)
                {
                    await diagnose(entries[0].Port).ConfigureAwait(false);
                    return true;
                }

                // 6. Probe each server through its own socks port (capped concurrency).
                using var throttle = new SemaphoreSlim(MaxConcurrency);
                var tasks = new List<Task>(entries.Count);
                foreach (var e in entries)
                    tasks.Add(ProbeOneAsync(e.Server, e.Port, throttle, Report, ct, head));

                await Task.WhenAll(tasks).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // entries, not servers: a node the core rejected above already has its result.
                LastError = ex.Message;
                foreach (var e in entries)
                    Report(e.Server, ProbePathGuard.Unmeasurable);
                return false;
            }
            finally
            {
                // 7. Tear down the throwaway core and its temp config.
                KillAndDispose(process);

                try
                {
                    if (File.Exists(ConfigPath))
                        File.Delete(ConfigPath);
                }
                catch { }
            }
        }

        /// <summary>
        /// Launches the throwaway core on <see cref="ConfigPath"/> and waits until it reports
        /// its inbounds up, exits, or <see cref="CoreReadyCap"/> passes. The caller owns the
        /// returned process and tells the outcomes apart by <see cref="Process.HasExited"/>.
        /// </summary>
        /// <param name="output">Receives everything the core prints; lock it to read.</param>
        private static async Task<Process> StartCoreAsync(string configJson, StringBuilder output, CancellationToken ct)
        {
            var process = new Process { StartInfo = XrayService.CreateCoreStartInfo() };
            try
            {
                var readySignal = XrayReadySignal.Attach(process);
                // xray logs to both stdout and stderr; capture both so a failed start has a reason.
                void Capture(string? line)
                {
                    if (line is null) return;
                    lock (output) output.AppendLine(line);
                }
                process.OutputDataReceived += (_, e) => Capture(e.Data);
                process.ErrorDataReceived += (_, e) => Capture(e.Data);

                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                await XrayService.SendConfigAsync(process, configJson, ct).ConfigureAwait(false);

                await readySignal.WaitAsync(CoreReadyCap, ct).ConfigureAwait(false);
                return process;
            }
            catch
            {
                // Never handed to the caller, so its finally cannot clean this one up.
                KillAndDispose(process);
                throw;
            }
        }

        private static void KillAndDispose(Process? process)
        {
            if (process is null)
                return;

            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch { }

            process.Dispose();
        }

        private static async Task ProbeOneAsync(
            ServerEntry server,
            int port,
            SemaphoreSlim throttle,
            Action<ServerEntry, int> report,
            CancellationToken ct, bool head)
        {
            await throttle.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                report(server, await MeasureHttpAsync(port, ct, head).ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                report(server, HttpLatencyMeasurement.Failed);
            }
            finally
            {
                throttle.Release();
            }
        }
    }
}
