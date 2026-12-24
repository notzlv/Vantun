using System;
using System.Threading.Tasks;
using XrayUI.Services;

namespace XrayUI.ViewModels;

public partial class ControlPanelViewModel
{
    internal Health? LastDiagnosticHealth { get; private set; }

#if ZLV_SMOKE_TEST
    private Func<bool>? _maintenanceCoreSmoke;
    private Func<ProxyChangeResult>? _maintenanceRestoreSmoke;
    internal async Task ExerciseMaintenanceGateSmokeAsync()
    {
        int calls=0;
        _maintenanceRestoreSmoke=()=>{calls++;return ProxyChangeResult.NoLease;};
        try
        {
            _maintenanceCoreSmoke=()=>true;
            if(CanRepairOwnedProxy || await TryRestoreOwnedProxyAsync()!=null || calls!=0)
                throw new InvalidOperationException("Running core admitted maintenance.");
            _maintenanceCoreSmoke=()=>false;
            await _reapplyLock.WaitAsync();
            try { if(await TryRestoreOwnedProxyAsync()!=null || calls!=0) throw new InvalidOperationException("Connection gate not honored."); }
            finally { _reapplyLock.Release(); }
            if(await TryRestoreOwnedProxyAsync()!=ProxyChangeResult.NoLease || calls!=1) throw new InvalidOperationException("Idle confirmed owner action failed.");
        }
        finally { _maintenanceCoreSmoke=null;_maintenanceRestoreSmoke=null; }
    }
#endif
    internal bool TryReadCoreRunning(out bool running)
    {
#if ZLV_SMOKE_TEST
        if(_maintenanceCoreSmoke!=null){running=_maintenanceCoreSmoke();return true;}
#endif
        try {running=_xray.IsRunning;return true;}
        catch(InvalidOperationException){running=false;return false;}
        catch(System.ComponentModel.Win32Exception){running=false;return false;}
    }
    internal bool CanRepairOwnedProxy => !_exiting && !IsRunning && !IsReapplying
        && TryReadCoreRunning(out bool running) && !running;

    // Run only from the confirmed Maintenance action. Own the same start/stop gate and
    // recheck live state after confirmation. No DNS, adapter, hosts or route operations.
    internal async Task<ProxyChangeResult?> TryRestoreOwnedProxyAsync()
    {
        if(!_reapplyLock.Wait(0))return null;
        try
        {
            if(_exiting || IsRunning || IsReapplying || !TryReadCoreRunning(out bool running) || running)return null;
#if ZLV_SMOKE_TEST
            // No registry access in any smoke build even if the UI is accidentally wired to production.
            return await Task.FromResult(_maintenanceRestoreSmoke?.Invoke());
#else
            return await Task.Run(()=>_exiting ? (ProxyChangeResult?)null : SystemProxyService.RepairReviewed());
#endif
        }
        finally { _reapplyLock.Release(); }
    }
}
