using System;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using XrayUI.Helpers;
using XrayUI.Services;

namespace XrayUI.ViewModels;

public partial class PersonalizeViewModel
{
    internal Func<SafeDiagnosticSnapshot>? CaptureSafeDiagnostics { get; set; }
    internal Func<bool>? CanRestoreOwnedProxy { get; set; }
    internal Func<Task<ProxyChangeResult?>>? RestoreOwnedProxy { get; set; }
#if ZLV_SMOKE_TEST
    internal Func<Task<bool>>? MaintenanceConfirmSmoke { get; set; }
    internal Func<string,bool>? MaintenanceCopySmoke { get; set; }
#endif
    [ObservableProperty] public partial string MaintenanceFeedback { get; private set; }="";
    public bool CanRestoreNetwork => CanRestoreOwnedProxy?.Invoke()==true;
    internal void NotifyMaintenanceState()
    {
        OnPropertyChanged(nameof(CanRestoreNetwork));
        RestoreNetworkCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void CopyDiagnostics()
    {
        try
        {
            if(CaptureSafeDiagnostics==null){MaintenanceFeedback=Loc.GetString("Maintenance_CopyFailed");return;}
            string report=SafeDiagnosticReport.Build(CaptureSafeDiagnostics(),DateTimeOffset.UtcNow);
            bool copied;
#if ZLV_SMOKE_TEST
            // Canary builds must never touch a real global clipboard from this action.
            copied=MaintenanceCopySmoke?.Invoke(report)==true;
#else
            var data=new DataPackage();
            data.SetText(report);
            copied=Clipboard.SetContentWithOptions(data,new ClipboardContentOptions {
                IsAllowedInHistory=false,IsRoamable=false
            });
#endif
            MaintenanceFeedback=Loc.GetString(copied?"Maintenance_Copied":"Maintenance_CopyFailed");
        }
        catch(Exception) { MaintenanceFeedback=Loc.GetString("Maintenance_CopyFailed"); }
    }

    [RelayCommand(CanExecute=nameof(CanRestoreNetwork))]
    private async Task RestoreNetwork()
    {
        try
        {
            if(!CanRestoreNetwork || RestoreOwnedProxy==null){MaintenanceFeedback=Loc.GetString("Maintenance_Busy");return;}
#if ZLV_SMOKE_TEST
            // Smoke fixtures must supply their own confirmation and disconnected fake backend.
            if(MaintenanceConfirmSmoke==null){MaintenanceFeedback=Loc.GetString("Maintenance_Busy");return;}
            bool consent=await MaintenanceConfirmSmoke();
#else
            bool consent=await _dialogs.ShowConfirmationAsync(Loc.GetString("Maintenance_ConfirmTitle"),
                Loc.GetString("Maintenance_ConfirmBody"),Loc.GetString("Maintenance_DoRestore"),L.Dialog_Cancel);
#endif
            if(!consent){MaintenanceFeedback=Loc.GetString("Maintenance_Cancelled");return;}
            if(!CanRestoreNetwork){MaintenanceFeedback=Loc.GetString("Maintenance_Busy");return;}
            var outcome=await RestoreOwnedProxy();
            string key=outcome switch
            {
                ProxyChangeResult.Restored => "Maintenance_Restored",
                ProxyChangeResult.RecordRetired => "Maintenance_RecordRetired",
                ProxyChangeResult.NoLease => "Maintenance_NoLease",
                ProxyChangeResult.NotificationFailed => "Maintenance_Notification",
                null => "Maintenance_Busy",
                _ => "Maintenance_Review"
            };
            MaintenanceFeedback=Loc.GetString(key);
        }
        catch(Exception) { MaintenanceFeedback=Loc.GetString("Maintenance_Review"); }
        finally { NotifyMaintenanceState(); }
    }
}
