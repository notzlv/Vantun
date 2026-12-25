#if ZLV_SMOKE_TEST
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using XrayUI.Models;
using XrayUI.Views;

namespace XrayUI.ViewModels
{
    public sealed partial class ServerListViewModel
    {
        // Hook in OnSelectedServerChanged before PersistSelectedServerIdAsync (see INTEGRATION.md).
        internal bool PerformanceFixture { get; private set; }
        internal static ServerListViewModel NewPerformanceFixture()
            => new ServerListViewModel(null!,null!,null!,null!) { PerformanceFixture=true };
        internal void SeedPerformanceFixture(ServerEntry[] rows)
        {
            if (!PerformanceFixture || Servers.Count != 0) throw new InvalidOperationException("Invalid seed.");
            // Same batched insertion/rebuild path as LoadServersAsync, minus disk, decryption and network.
            MutateServersInBatch(()=>{foreach(var row in rows) Servers.Add(row);});
        }
    }
}

namespace XrayUI
{
    public partial class App
    {
        private static bool IsPerformanceSmoke => Array.Exists(Environment.GetCommandLineArgs(), a => a=="--test-performance");
        private const int PerfWarmups=2, PerfRepeats=20;
        private sealed record PerfRow(int N,string Phase,int Iter,double Sync,double Ready,int Changes,int Resets,
            int Swaps,int Realized,int Visible);
        private sealed class PerfCounter : IDisposable
        {
            private readonly ServerListViewModel _vm;
            private INotifyCollectionChanged _source;
            internal int Changes,Resets,Swaps;
            public PerfCounter(ServerListViewModel vm)
            {
                _vm=vm; _source=(INotifyCollectionChanged)vm.VisibleServers;
                _source.CollectionChanged+=Changed; vm.PropertyChanged+=Rebind;
            }
            private void Rebind(object? sender,PropertyChangedEventArgs e)
            {
                if (!string.IsNullOrEmpty(e.PropertyName) && e.PropertyName!=nameof(_vm.VisibleServers)) return;
                var s=(INotifyCollectionChanged)_vm.VisibleServers;
                if (ReferenceEquals(s,_source)) return;
                _source.CollectionChanged-=Changed; _source=s; _source.CollectionChanged+=Changed; Swaps++;
            }
            private void Changed(object? sender,NotifyCollectionChangedEventArgs e)
            { Changes++; if(e.Action==NotifyCollectionChangedAction.Reset) Resets++; }
            internal void Zero(){Changes=Resets=Swaps=0;}
            public void Dispose(){_source.CollectionChanged-=Changed;_vm.PropertyChanged-=Rebind;}
        }

        private static int CountRealized(ListView list)
        {
            static IEnumerable<ListViewItem> LiveItems(DependencyObject root)
            {
                if(root is ListViewItem container){yield return container;yield break;}
                for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                    foreach(var x in LiveItems(VisualTreeHelper.GetChild(root,i))) yield return x;
            }
            return list.ItemsPanelRoot is { } root ? LiveItems(root).Count(x=>list.IndexFromContainer(x)>=0) : 0;
        }
        private static async Task PerfLowTurn(FrameworkElement e)
        {
            var turn=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if(!e.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low,()=>turn.TrySetResult())) throw new InvalidOperationException("Dispatcher closed.");
            await turn.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }
        private static string F(double n)=>n.ToString("F3",CultureInfo.InvariantCulture);
        private static double Quantile(IEnumerable<double> seq,double q)
        {var a=seq.OrderBy(x=>x).ToArray();return a[(int)Math.Ceiling(q*a.Length)-1];}

        private async Task RunPerformanceSmokeAsync()
        {
            // Only this entry point may invoke the perf fixture. Never call MainWindow or LoadServersAsync.
            var tag=DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmssfff",CultureInfo.InvariantCulture)+"-"+Guid.NewGuid().ToString("N")[..6];
            string dir=Path.Combine(AppContext.BaseDirectory,"performance",tag);
            Directory.CreateDirectory(dir);
            var rows=new List<PerfRow>();
            var meta=new List<string>{"metric_version=1","sizes=1000,5000","repeats=20","warmup=2",
                "locale=ru-RU","theme=dark","viewport_dip=460x650",
                "raw timings exclude fixture generation, checks, result logging; include property setter and WinUI layout/dispatcher handoff",
                "not a frame-time, memory, startup, disk IO or network measurement"};
            try
            {
                var host=new Grid{Width=460,Height=650,RequestedTheme=ElementTheme.Dark,Padding=new Thickness(12)};
                _window=new Window{Title="Vantun synthetic list performance",Content=host};
                _window.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(-32000,-32000,510,720));
                _window.Activate();
                foreach(int n in new[]{1000,5000})
                {
                    var data=Enumerable.Range(0,n).Select(i=>new ServerEntry {
                        Id="perf-"+i.ToString("D5",CultureInfo.InvariantCulture),
                        Name=(i%4==0?"Helsinki":"Stockholm")+" "+i.ToString("D5",CultureInfo.InvariantCulture),
                        Host="example.invalid",Port=443,Protocol=(i%3==0?"trojan":"vless"),
                        IsFavorite=i%10==0,LatencyMs=12+((i*337+17)%1013)
                    }).ToArray();
                    var all=data.Select(s=>s.Id).ToArray();var filtered=data.Where(x=>x.Name.StartsWith("Helsinki",StringComparison.Ordinal)).Select(x=>x.Id).ToArray();
                    var favorites=data.Where(x=>x.IsFavorite).Select(x=>x.Id).ToArray();
                    var latency=data.OrderBy(x=>x.LatencyMs).Select(x=>x.Id).ToArray();
                    using var vm=ServerListViewModel.NewPerformanceFixture();
                    var view=new ServerListControl{ViewModel=vm,IsHitTestVisible=false};
                    var loaded=new TaskCompletionSource();view.Loaded+=(_,_)=>loaded.TrySetResult();host.Children.Add(view);
                    try
                    {
                        await loaded.Task.WaitAsync(TimeSpan.FromSeconds(15));
                        await PerfLowTurn(view);
                        var list=view.FindName("ServersListView") as ListView ?? throw new InvalidOperationException("Real server list not found.");
                        using var obs=new PerfCounter(vm);
                        var anchor=data[0];
                        async Task Measure(string phase,int iter,Action action,string[] expected,bool validateSelection)
                        {
                            obs.Zero();
                            long ts=Stopwatch.GetTimestamp();action();
                            double sync=Stopwatch.GetElapsedTime(ts).TotalMilliseconds;
                            bool settled=false;
                            do
                            {
                                list.UpdateLayout();
                                await PerfLowTurn(view);
                                list.UpdateLayout();
                                settled=list.Items.Count==expected.Length && vm.VisibleServers.Count==expected.Length && expected.Length>0 &&
                                  ((ServerEntry)list.Items[0]).Id==expected[0] && ((ServerEntry)list.Items[expected.Length-1]).Id==expected[^1] &&
                                  list.ActualHeight>0 && list.ItemsPanelRoot is { } panel && panel.Children.Count>0;
                                if(!settled) await Task.Delay(8);
                            } while(!settled && Stopwatch.GetElapsedTime(ts)<TimeSpan.FromSeconds(30));
                            double ready=Stopwatch.GetElapsedTime(ts).TotalMilliseconds;
                            if(!settled)throw new InvalidOperationException($"{n}/{phase}: visible list did not settle.");
                            int realized=CountRealized(list);
                            if(realized<=0 || realized>expected.Length)throw new InvalidOperationException($"{n}/{phase}: unrealized list.");
                            if(!vm.VisibleServers.Select(x=>x.Id).SequenceEqual(expected) ||
                               !list.Items.Cast<ServerEntry>().Select(x=>x.Id).SequenceEqual(expected))
                                 throw new InvalidOperationException($"{n}/{phase}: wrong filter/sort order.");
                            if(validateSelection && (vm.SelectedServer?.Id!=anchor.Id || (list.SelectedItem as ServerEntry)?.Id!=anchor.Id))
                                 throw new InvalidOperationException($"{n}/{phase}: selection lost/desynchronized.");
                            if(iter>=0) rows.Add(new(n,phase,iter,sync,ready,obs.Changes,obs.Resets,obs.Swaps,realized,expected.Length));
                        }
                        await Measure("initial_batch",0,()=>vm.SeedPerformanceFixture(data),all,false);
                        vm.SelectedServer=anchor;list.ScrollIntoView(anchor);await PerfLowTurn(view);list.UpdateLayout();
                        if((list.SelectedItem as ServerEntry)?.Id!=anchor.Id)throw new InvalidOperationException("Initial selection was not bound.");

                        for(int pass=-PerfWarmups;pass<PerfRepeats;pass++)
                        {
                            var tf=vm.GroupChips.Single(c=>c.Kind==ServerGroupChip.ChipKind.Favorites);
                            var ta=vm.GroupChips.Single(c=>c.Kind==ServerGroupChip.ChipKind.All);
                            await Measure("query_quarter",pass,()=>vm.SearchQuery="Helsinki",filtered,true);
                            var suggestions=vm.SearchServers("Helsinki");
                            if(suggestions.Count==0 || suggestions[0].Id!=anchor.Id || suggestions.Any(s=>!s.Name.StartsWith("Helsinki",StringComparison.Ordinal)))
                                throw new InvalidOperationException("Incorrect search suggestions.");
                            await Measure("clear_query",pass,()=>vm.SearchQuery="",all,true);
                            await Measure("favorite_group",pass,()=>vm.SelectedChip=tf,favorites,true);
                            await Measure("all_group",pass,()=>vm.SelectedChip=ta,all,true);
                            await Measure("latency_sort",pass,()=>vm.SortMode=ServerSortMode.Latency,latency,true);
                            await Measure("default_sort",pass,()=>vm.SortMode=ServerSortMode.Default,all,true);
                        }
                    }
                    finally {host.Children.Remove(view); await PerfLowTurn(host);}
                }
                meta.Add("result=PASS");
            }
            catch(Exception ex){meta.Add("result=FAIL");meta.Add(ex.ToString());}
            finally
            {
                try
                {
                    var raw=new List<string>{"size\tphase\titeration\tsync_ms\tready_ms\tcollection_events\treset_events\tsource_swaps\trealized_containers\tvisible_items"};
                    raw.AddRange(rows.Select(r=>$"{r.N}\t{r.Phase}\t{r.Iter}\t{F(r.Sync)}\t{F(r.Ready)}\t{r.Changes}\t{r.Resets}\t{r.Swaps}\t{r.Realized}\t{r.Visible}"));
                    File.WriteAllLines(Path.Combine(dir,"samples.tsv"),raw);
                    var summary=new List<string>{"size\tphase\tn\tsync_p50_ms\tsync_p95_ms\tready_p50_ms\tready_p95_ms\tmedian_events\tmedian_resets\tmax_realized"};
                    foreach(var g in rows.GroupBy(r=>(r.N,r.Phase)))
                    {
                        // One initial batch per size and process: the median/p95 cells must not invent a distribution.
                        string q(double p,Func<PerfRow,double> select)=>g.Count()<PerfRepeats?"NA":F(Quantile(g.Select(select),p));
                        summary.Add($"{g.Key.N}\t{g.Key.Phase}\t{g.Count()}\t{q(.5,r=>r.Sync)}\t{q(.95,r=>r.Sync)}\t{q(.5,r=>r.Ready)}\t{q(.95,r=>r.Ready)}\t{Quantile(g.Select(r=>(double)r.Changes),.5)}\t{Quantile(g.Select(r=>(double)r.Resets),.5)}\t{g.Max(r=>r.Realized)}");
                    }
                    File.WriteAllLines(Path.Combine(dir,"summary.tsv"),summary);
                    File.WriteAllLines(Path.Combine(dir,"result.txt"),meta);
                } finally {Exit();}
            }
        }
    }
}
#endif
