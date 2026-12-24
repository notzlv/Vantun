using System;
using System.Diagnostics;
using System.IO;
using XrayUI.Helpers;
using XrayUI.Services;

namespace XrayUI.ViewModels;

public partial class MainViewModel
{
    private void WireMaintenance()
    {
        Personalize.CaptureSafeDiagnostics=CaptureSafeDiagnostics;
        Personalize.CanRestoreOwnedProxy=()=>ControlPanel.CanRepairOwnedProxy;
        Personalize.RestoreOwnedProxy=ControlPanel.TryRestoreOwnedProxyAsync;
        Personalize.NotifyMaintenanceState();
    }
    private static Version? BundledCoreVersion()
    {
        try
        {
            // Read only numeric PE version metadata. Never execute the binary, parse arbitrary
            // product strings, upload the filename, or copy a path into the report.
            var f=FileVersionInfo.GetVersionInfo(XrayService.ExePath);
            return new Version(f.FileMajorPart,f.FileMinorPart,f.FileBuildPart);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
        {return null;}
    }
    private SafeDiagnosticSnapshot CaptureSafeDiagnostics()
    {
        var cp=ControlPanel;
        var error=cp.XrayService.LastError;
        return new SafeDiagnosticSnapshot
        {
            ClientVersion=AppVersion.Current,
            CoreVersion=BundledCoreVersion(),
            WindowsVersion=Environment.OSVersion.Version,
            Mode=SafeDiagnosticReport.ConfiguredMode(cp.IsTunMode,cp.IsSystemProxyEnabled),
            Routing=SafeDiagnosticReport.ConfiguredRouting(cp.RoutingMode,cp.IsCustomConfigActive),
            CoreRunning=cp.TryReadCoreRunning(out bool running)?running:null,
            LastHealth=cp.LastDiagnosticHealth,
            LastCoreProblem=string.IsNullOrEmpty(error)?null:CoreStartupDiagnosis.Parse(error).Problem,
            ServerCount=ServerList.Servers.Count,SubscriptionCount=ServerList.DiagnosticSubscriptionCount,
            LastProbe=ServerList.LastDiagnosticProbe
        };
    }
}
