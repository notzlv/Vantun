#if ZLV_SMOKE_TEST
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using XrayUI.Controls;
using XrayUI.Helpers;
using XrayUI.Models;
using XrayUI.Services;
using XrayUI.Views;

namespace XrayUI;

public partial class App
{
    // Integration test on the loaded, production WinUI tree: all servers are synthetic and only
    // the measuring delegate is replaced. Never start a core, read a profile or change the network.
    private static async Task VerifySiteStateSmokeAsync(ServerDetailControl view, ServerDetailViewModel vm, string log)
    {
        var initial = vm.SelectedServer ?? throw new InvalidOperationException("Synthetic node missing.");
        var grid = (Grid)view.FindName("SiteGrid");
        var summary = (TextBlock)view.FindName("SiteSummary");
        var retest = (Button)view.FindName("RetestLatencyButton");
        var run = (Button)view.FindName("CheckSites");
        var chips = grid.Children.OfType<SiteStatusChip>().ToArray();
        if (chips.Length != SiteChecks.Targets.Length) throw new InvalidOperationException("Unexpected site card count.");

        async Task Settle()
        {
            // Await the actual dispatcher, not a guessed sleep: allow normal-priority binding
            // and selection identity reconciliation to run before reading the rendered controls.
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!view.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => ready.TrySetResult()))
                throw new InvalidOperationException("UI dispatch failed.");
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }

        string[] Presented() => chips.Select(c => ((TextBlock)c.FindName("Metric")).Text).Append(summary.Text).ToArray();
        static void Same(string[] a, string[] b, string reason)
        {
            if (!a.SequenceEqual(b)) throw new InvalidOperationException(reason);
        }
        string[] Seed()
        {
            // The fixture uses the same chip.Paint(result) rendering path as a completed test.
            view.PaintSiteSmokeSamples();
            summary.Text = Loc.Format("Sites_Result", 4, chips.Length, "12:34");
            return Presented();
        }

        var oldMeasure = vm.MeasureDetailAsync;
        var oldRecord = vm.RecordDetailMeasurementAsync;
        var oldServers = vm.GetAllServers;
        try
        {
            await Settle();
            string[] idle = Presented();
            string[] baseline = Seed();
            if (baseline.Take(chips.Length).SequenceEqual(idle.Take(chips.Length)) || baseline[^1] == idle[^1])
                throw new InvalidOperationException("Site samples/summary were not seeded.");
            int calls = 0, saved = 0;
            vm.GetAllServers = () => new[] { initial };
            vm.MeasureDetailAsync = (node, nodes, mode, ct) =>
            {
                if (!ReferenceEquals(node, initial) || nodes.Length != 1 || mode != "real")
                    throw new InvalidOperationException("Unexpected detail ping target or mode.");
                ct.ThrowIfCancellationRequested();
                calls++;
                return Task.FromResult(47);
            };
            vm.RecordDetailMeasurementAsync = (node, mode, value) =>
            {
                saved++;
                node.IsCachedLatency = false;
                node.LatencyMs = value;
                return Task.CompletedTask;
            };
            if (retest.Command is not IAsyncRelayCommand ping || !ping.CanExecute(null))
                throw new InvalidOperationException("Real bound ping command unavailable.");
            await ping.ExecuteAsync(null);
            await Settle();
            if (calls != 1 || saved != 1 || initial.LatencyMs != 47 || vm.IsTestingLatency)
                throw new InvalidOperationException("Bound ping command did not complete with the controlled sample.");
            Same(baseline, Presented(), "Completed site results lost after detail ping.");

            initial.LatencyMs = 61; // A streamed sample from the list's batch also updates the model.
            initial.IsCachedLatency = true;
            await Settle();
            Same(baseline, Presented(), "Completed site results lost after streamed latency update.");

            vm.SelectedServer = null; // ListView clears/restores selection in the same dispatcher turn on sorting.
            vm.SelectedServer = initial;
            await Settle();
            Same(baseline, Presented(), "Completed site results lost after same-row selection bounce.");

            var equivalent = new ServerEntry { Id = initial.Id };
            equivalent.CopyConfigFrom(initial);
            vm.SelectedServer = equivalent;
            await Settle();
            Same(baseline, Presented(), "Completed site results lost after rebinding equivalent row.");

            equivalent.Port = 8443;
            await Settle();
            Same(idle, Presented(), "Modified endpoint retained stale site results.");
            if (!run.IsEnabled) throw new InvalidOperationException("Changed endpoint cannot be checked.");
            Seed();
            var other = new ServerEntry();
            other.CopyConfigFrom(equivalent); // Identical endpoint, different stable row ID.
            vm.SelectedServer = other;
            await Settle();
            Same(idle, Presented(), "Different row reused stale site results.");
            Seed();
            vm.SelectedServer = null;
            await Settle();
            Same(idle, Presented(), "Persistent deselection retained stale results.");
            if (run.IsEnabled) throw new InvalidOperationException("Empty selection kept the check button enabled.");

            File.AppendAllText(log, "PASS bound detail ping, streamed latency, same-row selection bounce and equivalent rebind preserve chips and summary; changed endpoint, new row and persistent deselection reset them (synthetic, no network).\n");
        }
        finally
        {
            vm.MeasureDetailAsync = oldMeasure;
            vm.RecordDetailMeasurementAsync = oldRecord;
            vm.GetAllServers = oldServers;
            vm.SelectedServer = initial;
            await Settle();
        }
    }
}
#endif
