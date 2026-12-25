using System;
using XrayUI.Helpers;

namespace XrayUI.Views;

// Wide: both panes stay visible. Narrow: show one full-width pane without rebuilding either view.
public sealed partial class DashboardShell : UserControl
{
    private readonly NavigationReveal _paneReveal=new();
#if ZLV_SMOKE_TEST
    internal NavigationReveal PaneReveal=>_paneReveal;
#endif
    public DashboardShell() { InitializeComponent(); Unloaded+=(_,_)=>_paneReveal.Stop(); }
    public UIElement ServerPane { get => ServerHolder.Child; set => ServerHolder.Child = value; }
    public UIElement ConnectionPane { get => ConnectionHolder.Child; set => ConnectionHolder.Child = value; }
    internal event Action? PaneChanged;
    internal bool ShowsConnection => ConnectionHolder.Visibility==Visibility.Visible;
    private bool _connection = true, _sync;
    private void OnShellSizeChanged(object sender, SizeChangedEventArgs e) => ApplyLayout(e.NewSize.Width);
    private void OnPanesSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Height <= 0) return;
        // The list always receives a finite viewport, including the first XAML measure.
        ServerHolder.Height = Math.Max(450, e.NewSize.Height);
        ServerViewport.VerticalScrollBarVisibility=e.NewSize.Height < 450 ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
    }
    private void OnTab(object sender, RoutedEventArgs e)
    {
        if (_sync || Panes == null) return;
        bool next=ReferenceEquals(sender,ConnectionTab);
        bool navigating=IsLoaded && next!=_connection && PanesNav.Visibility==Visibility.Visible;
        _connection=next;
        ApplyLayout(ActualWidth);
        if(navigating) _paneReveal.Enter(next ? ConnectionHolder : ServerViewport);
    }
    internal void ShowConnection()
    {
        _paneReveal.Stop(); // parent performs the settings-page reveal, never both
        _connection = true;
        ApplyLayout(ActualWidth);
    }
    private void ApplyLayout(double width)
    {
        if (Panes == null || width <= 0) return;
        bool compact = width < 800;
        if(!compact && PanesNav.Visibility==Visibility.Visible) _paneReveal.Stop();
        bool wasVisible=ShowsConnection;
        _sync = true;
        try
        {
            ConnectionTab.IsChecked = _connection;
            ServersTab.IsChecked = !_connection;
            PanesNav.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
            ServerViewport.Visibility = !compact || !_connection ? Visibility.Visible : Visibility.Collapsed;
            ConnectionHolder.Visibility = !compact || _connection ? Visibility.Visible : Visibility.Collapsed;
            Panes.ColumnSpacing = compact ? 0 : 12;
            Panes.ColumnDefinitions[0].MaxWidth = compact ? double.PositiveInfinity : 600;
            Panes.ColumnDefinitions[0].Width = new GridLength(compact ? 1 : 1.1, GridUnitType.Star);
            Panes.ColumnDefinitions[1].Width = compact ? new GridLength(0) : new GridLength(1.4, GridUnitType.Star);
            Grid.SetColumn(ConnectionHolder, compact ? 0 : 1);
        }
        finally { _sync = false; }
        if(wasVisible!=ShowsConnection) PaneChanged?.Invoke();
    }
}
