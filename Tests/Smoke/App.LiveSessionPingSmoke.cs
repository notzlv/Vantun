#if ZLV_SMOKE_TEST
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using XrayUI.Helpers;
using XrayUI.Models;
using XrayUI.Services;
using XrayUI.Views;

namespace XrayUI.ViewModels
{
    public partial class ControlPanelViewModel
    {
        internal void SetLivePingFixture(int? port,bool attributed)
        {
            _activeLocalProxyPort=port; _qualityRoutesViaNode=attributed; InvalidateLivePing();
        }
    }
}

namespace XrayUI
{
    public partial class App
    {
        private static async Task VerifyLiveSessionPingAsync(ControlPanelControl view,ServerListControl list,
            ServerDetailControl detail,ServerEntry active,string log)
        {
            static void Check(bool ok,string label) { if(!ok) throw new InvalidOperationException("Live latency: "+label); }
            var vm=view.ViewModel;
            var button=(Button)view.FindName("ActiveLatencyButton"); var metric=(TextBlock)view.FindName("PingMetric");
            var sites=(Grid)detail.FindName("SiteGrid"); var chips=sites.Children.ToArray();
            string SiteText()=>((TextBlock)detail.FindName("SiteSummary")).Text;
            var summary=SiteText();
            var previousSelected=vm.GetSelectedServer; var previousMethod=vm.ReadDashboardMethod;
            var originalTun=vm.IsTunMode; var oldOwner=list.ViewModel.LiveLatencyOwner;
            string mode="real"; int calls=0,saves=0;
            try
            {
                vm.GetSelectedServer=()=>list.ViewModel.Servers.First(x=>x!=active);
                vm.ReadDashboardMethod=()=>mode; list.ViewModel.LiveLatencyOwner=vm;
                vm.SetTunEnabledSilently(false);
                vm.SetLivePingFixture(10999,false);
                var tcs=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                vm.LivePingProbe=(node,m,p,ct)=>{
                    Check(ReferenceEquals(node,active) && m==mode && p==10999,"wrong target/mode/port");
                    calls++;return tcs.Task;};
                vm.SaveLivePing=(node,m,result)=>{ Check(ReferenceEquals(node,active) && m==mode,"cache target");saves++;return Task.CompletedTask; };
                vm.InvalidateLivePing(); await Task.Yield();
                Check(ReferenceEquals(button.Command,vm.MeasureLivePingCommand) && button.IsEnabled && button.ActualWidth>0,"button missing or disabled");
                var cmd=(IAsyncRelayCommand)button.Command;
                var work=cmd.ExecuteAsync(null);
                await Task.Yield();
                Check(calls==1 && !cmd.CanExecute(null) && metric.Text==L.ServerDetail_Testing,"busy did not render");
                tcs.SetResult(29);await work;await Task.Yield();
                Check(metric.Text.Contains("29") && metric.Text.Contains("GET") && saves==0,"split route result polluted node cache");
                vm.SetLivePingFixture(10999,true); mode="head"; vm.InvalidateLivePing();
                await list.ViewModel.TestServerLatencyCommand.ExecuteAsync(active);await Task.Yield();
                Check(calls==2 && saves==1 && metric.Text.Contains("HEAD") && list.ViewModel.ToolbarRefreshFeedback.Contains("HEAD") && !active.IsTestingLatency,"active row did not display session probe");
                Check(await list.ViewModel.MeasureSessionPingAsync(active,"real",null,default)==ProbePathGuard.Unmeasurable,"missing local port did not fail closed");
                foreach(var direct in new[]{"connect","icmp"})
                {
                    mode=direct;vm.InvalidateLivePing();vm.SetTunEnabledSilently(false);
                    await cmd.ExecuteAsync(null);
                    Check(metric.Text.Contains(direct=="connect"?"TCP":"ICMP"),"direct method");
                    var n=calls;var k=saves;vm.SetTunEnabledSilently(true);vm.InvalidateLivePing();
                    await cmd.ExecuteAsync(null); Check(calls==n && saves==k && metric.Text.Contains(Loc.GetString("Latency_NotMeasured")),"unverified TUN endpoint was measured");
                }
                vm.SetTunEnabledSilently(false);mode="head";vm.InvalidateLivePing();
                vm.LivePingProbe=(_,_,_,_)=>Task.FromResult(-1);await cmd.ExecuteAsync(null);
                Check(metric.Text.Contains(L.ServerDetail_Timeout),"timeout not shown");
                vm.LivePingProbe=(_,_,_,_)=>Task.FromResult(-2);await cmd.ExecuteAsync(null);
                Check(metric.Text.Contains(L.ServerDetail_Failed),"failure not shown");
                int before=saves;
                foreach(bool switchSession in new[]{false,true})
                {
                    var stale=new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                    vm.LivePingProbe=(_,_,_,_)=>stale.Task; var slow=cmd.ExecuteAsync(null);
                    if(switchSession) vm.SetHeadingSmokeState("retry");
                    else {mode="real";vm.InvalidateLivePing();}
                    stale.SetResult(901);await slow;
                    Check(saves==before && !metric.Text.Contains("901"),"stale response reached metrics/cache");
                    if(switchSession) vm.SetHeadingSmokeState("idle");
                }
                Check(vm.IsRunning && ReferenceEquals(vm.ActiveServer,active) && summary==SiteText() && chips.SequenceEqual(sites.Children),"session or service cards changed");
                File.AppendAllText(log,"PASS live ping: actual compact-capable button and active row command; four modes, explicit local port, busy, split-vs-attributed cache, TUN direct veto, errors, method/reconnect race, no selection or site reset. Synthetic probes only.\n");
            }
            finally
            {
                vm.ReadDashboardMethod=previousMethod; vm.GetSelectedServer=previousSelected; vm.SaveLivePing=null;
                vm.SetTunEnabledSilently(originalTun);vm.SetLivePingFixture(null,false);
                vm.LivePingProbe=(_,_,_,_)=>Task.FromResult(42);vm.InvalidateLivePing();
                list.ViewModel.LiveLatencyOwner=oldOwner;list.ViewModel.ClearLivePingSmokeFeedback();
            }
        }
    }
}
#endif
