#if ZLV_SMOKE_TEST
using System;
using System.Threading.Tasks;
using XrayUI.Helpers;
using XrayUI.Services;
using XrayUI.Views;

namespace XrayUI;

public partial class App
{
    private static async Task VerifyMaintenanceSmokeAsync(PersonalizeControl view,PersonalizeViewModel vm,ControlPanelViewModel control)
    {
        int copies=0,reports=0,repairs=0,confirms=0;
        string? copied=null;
        bool disconnected=true,consent=false;
        ProxyChangeResult? result=ProxyChangeResult.Restored;
        vm.CaptureSafeDiagnostics=()=>{reports++;return new SafeDiagnosticSnapshot { ClientVersion=new(1,0,9), CoreRunning=false,
            Mode=DiagnosticMode.Tun,Routing=DiagnosticRouting.Global,ServerCount=17,SubscriptionCount=2 };};
        vm.MaintenanceCopySmoke=text=>{copies++;copied=text;return true;};
        vm.MaintenanceConfirmSmoke=()=>{confirms++;return Task.FromResult(consent);};
        vm.CanRestoreOwnedProxy=()=>disconnected;
        vm.RestoreOwnedProxy=()=>{repairs++;return Task.FromResult(result);};
        vm.NotifyMaintenanceState();
        var copy=(Button)view.FindName("CopyDiagnosticsButton"); var restore=(Button)view.FindName("RestoreNetworkButton");
        if(copy.Command==null || restore.Command is not IAsyncRelayCommand repair || !repair.CanExecute(null))throw new InvalidOperationException("Maintenance buttons not bound.");
        if(reports!=0 || copies!=0 || repairs!=0)throw new InvalidOperationException("Maintenance fired when opened.");
        copy.Command.Execute(null);
        if(copies!=1||reports!=1||copied==null||!copied.Contains("client.version=1.0.9")||!copied.Contains("servers.count=17")||
           vm.MaintenanceFeedback!=Loc.GetString("Maintenance_Copied"))throw new InvalidOperationException("Explicit safe copy failed.");
        await repair.ExecuteAsync(null);
        if(repairs!=0||confirms!=1||vm.MaintenanceFeedback!=Loc.GetString("Maintenance_Cancelled"))throw new InvalidOperationException("Decline changed proxy.");
        consent=true;
        foreach(var (outcome,key) in new[]{(ProxyChangeResult.NoLease,"Maintenance_NoLease"),(ProxyChangeResult.ReviewRequired,"Maintenance_Review"),
                    (ProxyChangeResult.Refused,"Maintenance_Review"),(ProxyChangeResult.NotificationFailed,"Maintenance_Notification"),
                    (ProxyChangeResult.RecordRetired,"Maintenance_RecordRetired"), (ProxyChangeResult.Restored,"Maintenance_Restored")})
        {
            result=outcome;
            await repair.ExecuteAsync(null);
            if(vm.MaintenanceFeedback!=Loc.GetString(key))throw new InvalidOperationException("Unsafe maintenance result: "+outcome);
        }
        var previous=repairs;
        vm.MaintenanceConfirmSmoke=()=>{disconnected=false;return Task.FromResult(true);};
        await repair.ExecuteAsync(null);
        if(repairs!=previous || repair.CanExecute(null) || vm.MaintenanceFeedback!=Loc.GetString("Maintenance_Busy"))
            throw new InvalidOperationException("State change during confirmation was not respected.");
        await control.ExerciseMaintenanceGateSmokeAsync();
    }
}
#endif
