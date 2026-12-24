#if ZLV_SMOKE_TEST
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XrayUI.Models;

namespace XrayUI.ViewModels;

public sealed partial class ServerListViewModel
{
    internal static async Task ExerciseSmartSelectionSmokeAsync()
    {
        using var vm=new ServerListViewModel(null!,null!,null!,null!);
        var a=new ServerEntry {Id="candidate-a",Name="A",Protocol="vless",Host="a.invalid",Port=443};
        var b=new ServerEntry {Id="candidate-b",Name="B",Protocol="vless",Host="b.invalid",Port=443};
        var c=new ServerEntry {Id="candidate-c",Name="C",Protocol="vless",Host="c.invalid",Port=443};
        vm.Servers.Add(a); vm.Servers.Add(b); vm.Servers.Add(c);
        vm._qualityReady=true;
        vm.QualityProfileIndex=(int)QualityProfile.Latency;
        vm.SelectedServer=b;
        vm.ToggleAutoExclusionCommand.Execute(c);
        if(!vm.CanEvaluateQuality || !vm.IsAutoExcluded(c)) throw new InvalidOperationException("Smart candidates unavailable.");
        int batches=0;
        vm._qualityTestProbes=(rows,_,report,ct)=>{
            ct.ThrowIfCancellationRequested(); batches++;
            if(rows.Any(n=>ReferenceEquals(n,a) || n.Id==c.Id)) throw new InvalidOperationException("Live or excluded row used.");
            foreach(var n in rows) report(n,n.Id==a.Id?19:900);
            return Task.CompletedTask;
        };
        vm._qualityTestSpeed=(_,_,_)=>throw new InvalidOperationException("Speed must not run for latency profile.");
        await vm.EvaluateQualityCommand.ExecuteAsync(null);
        if(batches!=2 || vm.SelectedServer!=a || !vm.SmartQualitySummary.Contains("A")
            || !vm.SmartQualitySummary.Contains("B") || vm.SmartEvaluationRunning)
            throw new InvalidOperationException("Expected A and its standby B.");
        vm.SmartAutoEnabled=true;
        if(vm.ResolveInteractiveQualityTarget()!=a) throw new InvalidOperationException("No verified candidate at connect.");
        vm.SelectedServer=b;
        vm.UseManualQualityTargetOnce(b);
        if(vm.ResolveInteractiveQualityTarget()!=b) throw new InvalidOperationException("Manual target was overridden.");

        // Rechecking a modified endpoint must not reuse observations for the old config.
        a.Port=8443;
        vm.SelectedServer=a;
        if(vm.ResolveInteractiveQualityTarget()!=b) throw new InvalidOperationException("Stale endpoint quality reused.");

        // Cancellation reaches the running probe and does not change the user's current row.
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm._qualityTestProbes=async (_,_,_,ct)=>{entered.TrySetResult();await Task.Delay(Timeout.Infinite,ct);};
        var running=vm.EvaluateQualityCommand.ExecuteAsync(null);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if(!vm.SmartEvaluationRunning || vm.CanEvaluateQuality || vm.CanToolbarPing) throw new InvalidOperationException("Busy guard missing.");
        vm.CancelQualityCommand.Execute(null);
        await running.WaitAsync(TimeSpan.FromSeconds(5));
        if(vm.SmartEvaluationRunning || vm.SelectedServer!=b || !string.IsNullOrEmpty(vm.SmartQualitySummary))
            throw new InvalidOperationException("Canceled smart run changed state.");
        vm.ToggleAutoExclusionCommand.Execute(b);
        if(vm.ResolveInteractiveQualityTarget()!=null) throw new InvalidOperationException("Excluded candidate chosen with no fresh alternative.");

        // All three initial finalists fail the second GET. A fourth may be recommended
        // only after it, too, has independently passed the repeat, never from one sample.
        using var fallback=new ServerListViewModel(null!,null!,null!,null!);
        fallback._qualityReady=true;
        fallback.QualityProfileIndex=(int)QualityProfile.Latency;
        for(int i=1;i<=4;i++) fallback.Servers.Add(new ServerEntry {Id="reserve-"+i,Name="R"+i,Protocol="vless",Host="r"+i+".invalid",Port=443});
        var counts=new Dictionary<string,int>();
        fallback._qualityTestProbes=(rows,_,report,ct)=>{
            foreach(var n in rows)
            {
                counts.TryGetValue(n.Id,out int prior); counts[n.Id]=prior+1;
                report(n,prior==0 || n.Id=="reserve-4" ? n.Id[^1]-'0' : -1);
            }
            return Task.CompletedTask;
        };
        await fallback.EvaluateQualityCommand.ExecuteAsync(null);
        if(fallback.SelectedServer?.Id!="reserve-4" || counts["reserve-4"]!=2)
            throw new InvalidOperationException("Reserve promoted without a repeat test.");
    }
}
#endif
