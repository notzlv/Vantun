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

        private void RestoreMeasurements(IEnumerable<ServerEntry> servers)
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var server in servers)
            {
                var ms = _latency.Read(server.Id, LatencyTestMode, now);
                server.IsCachedLatency = ms.HasValue;
                server.LatencyMs = ms;
            }
        }

        private Task SaveMeasurementsAsync() =>
            Task.WhenAll(_settings.SaveLatencyAsync(_latency.Snapshot(Servers, DateTimeOffset.UtcNow)), SaveQualityAsync());

        // ── Latency batch test ────────────────────────────────────────────────

        // Flat property (not a nested Command.IsRunning x:Bind) so the button's spinner
        // binding stays WUI2010-safe.
        [ObservableProperty]
        public partial bool IsTestingLatencies { get; private set; }

        partial void OnIsTestingLatenciesChanged(bool value)
        {
            OnPropertyChanged(nameof(CanToolbarPing));
            NotifyQualityCanRun();
        }

        // Business code (CLAUDE.md convention), set from the test button's right-click menu:
        //   "connect" → TCP handshake to the server endpoint (no core needed)
        //   "real"    → HTTP round-trip routed through a throwaway xray core (v2rayN "real delay")
        // Default to the HTTP probe until saved preferences have loaded.
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsConnectProbe))]
        [NotifyPropertyChangedFor(nameof(IsRealProbe))]
        [NotifyPropertyChangedFor(nameof(IsHeadProbe))]
        [NotifyPropertyChangedFor(nameof(IsIcmpProbe))]
        public partial string LatencyTestMode { get; set; }
        public bool IsConnectProbe => LatencyTestMode == "connect";
        public bool IsRealProbe => LatencyTestMode == "real";
        public bool IsHeadProbe => LatencyTestMode == "head";
        public bool IsIcmpProbe => LatencyTestMode == "icmp";

        partial void OnLatencyTestModeChanged(string value)
        {
            if (!_preferencesReady) return;
            RestoreMeasurements(Servers);
            if (SortMode == ServerSortMode.Latency) RebuildGroupedView();
            _ = SavePreferencesAsync();
        }

        // Show each result as it arrives, then sort and persist the batch once.
        [RelayCommand]
        private async Task TestAllLatencies()
        {
            if (SmartEvaluationRunning) return;
            var servers = VisibleServers.Where(CanRunServer).ToList();

			if (servers.Count == 0) return;

            IsTestingLatencies = true;
            _latencySortRefreshPending = false;
            try
            {
                await ProbeLatenciesAsync(servers);
            }
            finally
            {
                // Keep per-row latency values streaming during the sweep, but only rebuild
                // the whole collection once after the last result. Capture and clear the
                // pending state before rebuilding so an exception cannot leave the next run
                // carrying stale batch state.
                var refreshLatencySort = _latencySortRefreshPending
                    && SortMode == ServerSortMode.Latency;
                _latencySortRefreshPending = false;
                IsTestingLatencies = false;

                if (refreshLatencySort)
                    RebuildGroupedView();
                await SaveMeasurementsAsync();
            }
        }

        // The probe LatencyTestMode picks. Both are handed the whole list (Servers) next to the
        // nodes under test: a chain resolves its hops from it, and a hop may sit outside them.
        private Task ProbeLatenciesAsync(List<ServerEntry> servers)
        {
            var mode = ProbeMethods.Normalize(LatencyTestMode);
            if (!ProbeMethods.ViaProxy(mode)) return TestConnectLatenciesAsync(servers, mode);
            var nodes = MapNodes(Servers);
            var keys = servers.ToDictionary(s=>s,s=>KeyFor(s,nodes));
            return _realLatencyProbe.ProbeAllAsync(servers, Servers, (s, ms) =>
            {
                if (keys.TryGetValue(s,out var key)) RecordQualityProbe(key, mode, ms);
                ApplyLatencyResult(s, mode, ms);
            }, head: mode == "head");
        }

        // "connect" mode: direct TCP-handshake probe to each server endpoint, in parallel
        // (capped concurrency). No proxy core involved.
        private async Task TestConnectLatenciesAsync(List<ServerEntry> servers, string mode)
        {
            using var throttle = new SemaphoreSlim(MaxConcurrentProbes);
            var nodes = Servers.ToArray();

            var tasks = servers.Select(async server =>
            {
                await throttle.WaitAsync();
                try
                {
                    // ProbeAsync is already async I/O, awaited directly (no Task.Run hop). No
                    // ConfigureAwait(false): the continuation resumes on the UI thread (WinUI
                    // sync context), so ApplyLatencyResult's bound updates are safe.
                    var result = await MeasureEndpointAsync(server, nodes, mode, CancellationToken.None);
                    ApplyLatencyResult(server, mode, result);
                }
                finally
                {
                    throttle.Release();
                }
            });

            await Task.WhenAll(tasks);
        }

        // "real" mode: route a real HTTP request through each server via a dedicated throwaway
        // xray core. Works even when nothing is connected and never touches the live session.
        // ProbeAllAsync marshals ApplyLatencyResult back onto the UI thread.
        internal async Task<int> MeasureDetailAsync(ServerEntry server, ServerEntry[] nodes, string mode, CancellationToken ct)
        {
            if (!ProbeMethods.ViaProxy(mode)) return await MeasureEndpointAsync(server,nodes,mode,ct);
            var key = KeyFor(server,MapNodes(nodes));
            var ms = await _realLatencyProbe.MeasureOneAsync(server,nodes,ct,head:mode=="head");
            ct.ThrowIfCancellationRequested();
            RecordQualityProbe(key,mode,ms);
            return ms;
        }

        private async Task<int> MeasureEndpointAsync(ServerEntry server, ServerEntry[] nodes, string mode, CancellationToken ct)
        {
            var result = await _latencyProbe.ProbeAsync(server, nodes, TimeSpan.FromSeconds(3), icmp: mode == "icmp", cancellationToken: ct);
            return result.Status == LatencyProbeStatus.Success ? result.Milliseconds ?? -2
                : result.Status == LatencyProbeStatus.Timeout ? -1 : -2;
        }

        // Single-node test from a row's context menu, through the toolbar sweep's own probe so
        // the two numbers compare. Progress shows only on the row (ServerEntry.IsTestingLatency):
        // IsTestingLatencies stays false, so the toolbar never reads as a full sweep running.
        [RelayCommand]
        private async Task TestServerLatency(ServerEntry? server)
        {
            if (server is null || !CanTestServerLatency(server))
                return;

            if (LiveLatencyOwner is {} live && ReferenceEquals(live.ActiveServer,server))
            {
                if(!live.MeasureLivePingCommand.CanExecute(null)) return;
                // The connection pane may not be visible on a narrow Servers tab. Show the
                // actual session sample here too, without turning a routed result into a node benchmark.
                var busy=Loc.Format("LivePing_RowFeedback",server.Name,L.ServerDetail_Testing);
                ToolbarRefreshFeedback=busy; server.IsTestingLatency=true; NotifyQualityCanRun();
                try { await live.MeasureLivePingCommand.ExecuteAsync(null); }
                finally
                {
                    server.IsTestingLatency=false; NotifyQualityCanRun();
                    // A simultaneous subscription refresh owns its own feedback, don't overwrite it.
                    if(ToolbarRefreshFeedback==busy) ToolbarRefreshFeedback=
                        ReferenceEquals(live.ActiveServer,server) && live.LivePingMetric is {} sample
                        ? Loc.Format("LivePing_RowFeedback",server.Name,sample) : string.Empty;
                }
                return;
            }
            var mode = LatencyTestMode;
            server.IsTestingLatency = true;
            NotifyQualityCanRun();
            try
            {
                await ProbeLatenciesAsync(new List<ServerEntry> { server });
            }
            catch (Exception ex)
            {
                // Fired from a menu click nobody awaits: a throw here would take the app down.
                Debug.WriteLine($"[Latency] Single-node test failed for {server.Id}: {ex}");
                ApplyLatencyResult(server, mode, -2);
            }
            finally
            {
                server.IsTestingLatency = false;
                NotifyQualityCanRun();
                await SaveMeasurementsAsync();
            }
        }

        // Not while this row is already testing or a sweep (which covers this row anyway) is
        // running, nor for a chain that can't run at all (a hop missing, or entry == exit):
        // the Start button's own gate.
        public bool CanTestServerLatency(ServerEntry server) =>
            !server.IsTestingLatency
            && !(LiveLatencyOwner is {} live && ReferenceEquals(live.ActiveServer,server) && !live.CanMeasureLivePing)
            && !IsTestingLatencies && !SmartEvaluationRunning
            && CanRunServer(server);

        internal Task RecordDetailMeasurementAsync(ServerEntry server, string mode, int result)
        {
            ApplyLatencyResult(server, mode, result);
            return SaveMeasurementsAsync();
        }
        private void ApplyLatencyResult(ServerEntry server, string mode, int latencyMs)
        {
            ObserveDiagnosticProbe(mode,latencyMs);
            _latency.Record(server.Id, mode, latencyMs, DateTimeOffset.UtcNow);
            if (mode != LatencyTestMode) return;
            server.IsCachedLatency = false;
            server.LatencyMs = latencyMs;

            if (SortMode != ServerSortMode.Latency)
                return;

            if (IsTestingLatencies)
                _latencySortRefreshPending = true;
            else
                RebuildGroupedView();
        }
    }
}
