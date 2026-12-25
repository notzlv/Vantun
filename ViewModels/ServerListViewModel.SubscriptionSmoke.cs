#if ZLV_SMOKE_TEST
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using XrayUI.Models;
using XrayUI.Services;

namespace XrayUI.ViewModels;

public partial class ServerListViewModel
{
    private sealed record RefreshSmokeIo(Func<SubscriptionEntry,Task<(List<ServerEntry>? entries,string? error)>> Fetch,
        Func<IEnumerable<ServerEntry>,Task> Save, Func<SubscriptionEntry,Task> Upsert);
    private RefreshSmokeIo? _refreshSmokeIo;

    // Uses the actual toolbar command, batch runner, selection/favourite handling and
    // production parser/commit. Only the provider/storage are in memory. No real profiles,
    // subscription requests, tunnels, files or settings are touched.
    private static async Task VerifyRefreshPreservationSmokeAsync()
    {
        using var vm = new ServerListViewModel(null!,null!,null!,null!);
        var stamp = DateTimeOffset.UtcNow.AddDays(-1);
        var sub = new SubscriptionEntry { Id="fixture-sub",Name="Fixture",Url="https://fixture.invalid/sub",LastUpdated=stamp };
        var old = SubscriptionParser.Parse("socks5://test.invalid:1080#Previous",requireComplete:true).Single();
        old.Id="fixture-id"; old.SubscriptionId=sub.Id; old.IsFavorite=true; old.IsActive=true;
        vm._knownSubscriptions.Add(sub);
        vm.Servers.Add(old);
        vm.SelectedChip=vm.GroupChips.Single(c => c.SubscriptionId == sub.Id);
        vm.SelectedServer=old;
        vm.IsProxyRunning=true;
        var disk = new[] { old.Name };
        var mode="network"; int fetches=0, writes=0, upserts=0, switches=0;
        const string link = "socks5://test.invalid:1080#Renamed";
        vm.RequestSwitchToSelectedServer=()=>{switches++;return Task.CompletedTask;};
        vm._refreshSmokeIo = new(async request =>
        {
            ++fetches;
            await Task.Yield(); // exercise the real async command path
            if (mode == "network") return (null,"fixture: transport error");
            var body = mode switch { "empty" => "", "malformed" => link+"\nvmess://e30=",
                "removed" or "race" => "socks5://new.invalid:1080#Replacement", _ => link };
            List<ServerEntry> rows;
            // Force the production detached parse threshold while keeping a single known node.
            if(mode=="success") body="#"+new string('s',34000)+"\n"+body;
            int ownerThread=Environment.CurrentManagedThreadId;
            try { rows=await SubscriptionParser.ParseDetachedAsync(body); }
            catch (DamagedSubscriptionException) { return (null,"fixture: damaged"); }
            if( Environment.CurrentManagedThreadId!=ownerThread) throw new InvalidOperationException("Detached parse did not return to the UI owner.");
            if (rows.Count==0) return (null,"fixture: empty");
            foreach(var row in rows) row.SubscriptionId=request.Id;
            return (rows,null);
        }, rows=>
        {
            if (mode == "disk") throw new IOException("synthetic failure");
            writes++;disk=rows.Select(s=>s.Name).ToArray();
            if (mode == "race") { vm.IsProxyRunning=true; old.IsActive=true; }
            return Task.CompletedTask;
        }, _=>{upserts++;return Task.CompletedTask;});

        async Task Refresh(string newMode)
        {
            mode=newMode;
            if (!vm.RefreshToolbarSubscriptionCommand.CanExecute(null)) throw new InvalidOperationException("Fixture cannot refresh");
            await vm.RefreshToolbarSubscriptionCommand.ExecuteAsync(null);
        }
        void RequireOld()
        {
            if (!sub.HasError || sub.LastUpdated!=stamp || !ReferenceEquals(vm.Servers.Single(),old) ||
                !ReferenceEquals(vm.SelectedServer,old) || !old.IsFavorite || old.Name!="Previous" ||
                !disk.SequenceEqual(new[]{"Previous"}) || switches!=0) throw new InvalidOperationException("Failed refresh replaced saved state: "+mode);
        }
        foreach(var failure in new[]{"network","empty","malformed","disk","removed"})
        {
            await Refresh(failure); RequireOld();
        }
        if(writes!=0) throw new InvalidOperationException("Bad data reached storage");
        vm.IsProxyRunning=false; old.IsActive=false;
        await Refresh("race"); RequireOld(); // became active during save: saved snapshot restored
        if(writes!=2) throw new InvalidOperationException("Did not restore stale disk snapshot");
        await Refresh("success");
        if(sub.HasError || sub.LastUpdated<=stamp || !ReferenceEquals(vm.Servers.Single(),old)
            || !ReferenceEquals(vm.SelectedServer,old) || old.Name!="Renamed" || !old.IsFavorite
            || old.Id!="fixture-id" || switches!=0 || fetches!=7 || upserts!=7 || !disk.SequenceEqual(new[]{"Renamed"}))
            throw new InvalidOperationException("Valid refresh lost favourite, selection or ID");
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"subscription-refresh-smoke.log"),
            "PASS actual toolbar command, reservation, parser and commit: 7 synthetic refreshes. Network, empty, malformed, disk failure, live node removal, in-flight activation/rollback, and successful rename. No tunnel switched; no external requests or profile reads.\n");
    }
}
#endif
