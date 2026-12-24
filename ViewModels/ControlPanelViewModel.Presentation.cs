using XrayUI.Helpers;

namespace XrayUI.ViewModels;

public partial class ControlPanelViewModel
{
    // Display snapshots only. No UI state initiates, retries or ends a connection.
    private enum DashboardWork { Apply, Start, Stop, Switch, Recover }
    private DashboardWork _dashboardWork;
    private bool _dashboardFailed;

    private void BeginDashboardWork(DashboardWork work)
    {
        _dashboardWork = work;
        _dashboardFailed = false;
        // A recovery can transition to stopping while the same gate is held;
        // the enum changed even when the boolean did not. Always update the caption.
        if(IsReapplying)
        {
            NotifyDashboardPresentation();
            OnPropertyChanged(nameof(ConnectionHeading));
        }
        else IsReapplying = true; // existing start/stop gate
    }

    private void MarkDashboardFailed()
    {
        _dashboardFailed = true;
        NotifyDashboardPresentation();
        OnPropertyChanged(nameof(ConnectionHeading));
    }

    public string ConnectionHeading => _dashboardFailed ? Loc.GetString("PreviewConnection_Failed") : IsReapplying ? Loc.GetString(_dashboardWork switch
    {
        DashboardWork.Start => "PreviewConnection_Starting",
        DashboardWork.Stop => "PreviewConnection_Stopping",
        DashboardWork.Switch or DashboardWork.Recover => "PreviewConnection_Reconnecting",
        _ => "ControlPanel_StatusApplying"
    }) :
        _healthText is not null ? Loc.GetString("PreviewConnection_Attention") :
        IsRunning ? L.TrayPanel_Connected : Loc.GetString("PreviewConnection_Disconnected");

    public string DashboardCaption => _healthText ?? (IsRunning && !string.IsNullOrWhiteSpace(_activeServerName)
        ? Loc.Format("PreviewConnection_Active", _activeServerName)
        : _dashboardFailed ? Loc.GetString("PreviewConnection_TryAgain")
        : IsReapplying ? string.Empty : Loc.GetString("PreviewConnection_StartHint"));
    public string DashboardGlyph => _dashboardFailed ? "\uE7BA" : IsReapplying ? "\uE895" : _healthText is not null ? "\uE7BA" : IsRunning ? "\uE73E" : "\uE83F";
    public string DashboardActionText => IsReapplying ? Loc.GetString("PreviewConnection_Wait") : StartStopButtonContent;
    public string DashboardProxyName => Loc.GetString(IsSystemProxyEnabled ? "PreviewConnection_SystemProxy" : "PreviewConnection_ManualProxy");
    public string DashboardModeName => IsTunMode ? "TUN" : DashboardProxyName;

    private void NotifyDashboardPresentation()
    {
        OnPropertyChanged(nameof(DashboardGlyph));
        OnPropertyChanged(nameof(DashboardCaption));
        OnPropertyChanged(nameof(DashboardActionText));
    }
}