#if ZLV_SMOKE_TEST
using System;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using XrayUI.Models;
using XrayUI.Views;

namespace XrayUI;

public partial class App
{
    private static async Task VerifyVisibleListSmokeAsync(Grid host,string log)
    {
        using var vm=ServerListViewModel.NewPerformanceFixture();
        var rows=Enumerable.Range(0,120).Select(i=>new ServerEntry{Id=$"demo-{i}",Name=$"Row {i:D3}",
            Protocol="socks",Host="example.invalid",Port=1080,LatencyMs=i<118?120-i:i==118?-1:null}).ToArray();
        vm.SeedPerformanceFixture(rows);
        vm.SelectedServer=rows[80]; // persisted selection is intentionally far below the first page
        var view=new ServerListControl{ViewModel=vm,IsHitTestVisible=false};
        host.Children.Clear();host.RowDefinitions.Clear();host.Children.Add(view);
        var list=(ListView)view.FindName("ServersListView");
        async Task Settle()
        {
            for(int i=0;i<3;i++)
            {
                var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                if(!view.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low,()=>ready.TrySetResult()))
                    throw new InvalidOperationException("Fixture dispatcher unavailable");
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));host.UpdateLayout();
            }
        }
        await Settle();
        await VerifyServerListPositionAsync(view,list,rows,Settle,log);
        await VerifyRowSelectionFramesAsync(host, view, list, rows, Settle, log);
        vm.SelectedServer=rows[48];await Settle();
        list.SelectedItems.Add(rows[50]);list.ScrollIntoView(rows[48],ScrollIntoViewAlignment.Leading);await Settle();
        if(!vm.HasMultipleSelectedServers || list.SelectedItems.Count!=2) throw new InvalidOperationException("Synthetic multiselect not established");
        int first=((ItemsStackPanel)list.ItemsPanelRoot).FirstVisibleIndex;
        if(first<0 || first>=list.Items.Count) throw new InvalidOperationException("Missing visible scroll anchor");
        var anchorId=((ServerEntry)list.Items[first]).Id;
        int resets=0,other=0;
        vm.VisibleServers.CollectionChanged+=(_,e)=>{if(e.Action==NotifyCollectionChangedAction.Reset)resets++;else other++;};
        vm.SortMode=XrayUI.ViewModels.ServerSortMode.Protocol; // same order: no new collection event
        await Settle(); if(resets!=0 || other!=0)throw new InvalidOperationException("No-op sort reset visible rows");
        vm.SortMode=XrayUI.ViewModels.ServerSortMode.Latency;await Settle();
        if(resets!=1 || other!=0 || !list.SelectedItems.Cast<ServerEntry>().Select(s=>s.Id).ToHashSet().SetEquals(new[]{rows[48].Id,rows[50].Id})
            || vm.SelectedServer?.Id!=rows[48].Id) throw new InvalidOperationException("Single-reset sort did not retain primary/multiple selection");
        var panel=(ItemsStackPanel)list.ItemsPanelRoot;
        var anchor=vm.VisibleServers.First(s=>s.Id==anchorId);int index=vm.VisibleServers.IndexOf(anchor);
        if(index<panel.FirstVisibleIndex || index>panel.LastVisibleIndex) throw new InvalidOperationException("Anchor not visible after reorder");
        vm.SortDescending=true;await Settle();
        if(!ReferenceEquals(vm.VisibleServers[0],rows[0]) || vm.VisibleServers[^2].LatencyMs!=-1 || vm.VisibleServers[^1].LatencyMs!=null)
            throw new InvalidOperationException("Descending latency did not preserve failed/untested buckets");
        var fresh=new ServerEntry{Id=rows[48].Id,Name=rows[48].Name,Host="fresh.invalid",Port=5555,Protocol="socks",LatencyMs=72};
        vm.Servers[48]=fresh;await Settle();
        if(!ReferenceEquals(vm.SelectedServer,fresh) || !list.SelectedItems.Contains(fresh) || list.SelectedItems.Contains(rows[48]))
            throw new InvalidOperationException("Same-ID replacement retained stale configuration");
        vm.SearchQuery="Row 050";await Settle();
        if(!ReferenceEquals(vm.SelectedServer,rows[50]) || list.SelectedItems.Count!=1 || vm.VisibleServers.Count!=1)
            throw new InvalidOperationException("Filter did not keep remaining selected row");
        vm.SearchQuery="unmatched";await Settle();
        if(vm.SelectedServer!=null || list.SelectedItems.Count!=0 || vm.VisibleServers.Count!=0)
            throw new InvalidOperationException("Actual deselection did not clear selection");
        File.AppendAllText(log,"PASS visible list: no-op=0 events, reorder=1 Reset, primary and multiple selection, viewport anchor visible, descending buckets, new instance with same ID, filter/real deselection. Synthetic rows only.\n");
        host.Children.Clear();
    }
}
#endif
