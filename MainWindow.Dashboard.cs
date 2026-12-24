using System;
using Microsoft.UI.Windowing;
using Microsoft.UI.Dispatching;
using Windows.Graphics;
using WinUIEx;
using XrayUI.Services;

namespace XrayUI;

public sealed partial class MainWindow
{
    private SettingsService _placementStore = null!;
    private RectInt32? _normalBounds;
    private DispatcherQueueTimer? _saveBoundsTimer;
    private void AttachDashboardWindow(SettingsService store)
    {
        _placementStore=store;
        _normalBounds=DashboardPlacement.Read();
        _saveBoundsTimer=DispatcherQueue.CreateTimer();
        _saveBoundsTimer.Interval=TimeSpan.FromMilliseconds(550);
        _saveBoundsTimer.IsRepeating=false;
        _saveBoundsTimer.Tick+=(_,_)=>RememberNormalBounds();
        AppWindow.Changed+=DashboardWindowChanged;
        FullModePanel.PaneChanged+=UpdateDashboardRendering;
    }
    private void DashboardWindowChanged(AppWindow window,AppWindowChangedEventArgs args)
    {
        UpdateDashboardRendering();
        if (_initialized && (args.DidPositionChange || args.DidSizeChange) && !_allowClose &&
            !_isHiddenToTray && !ViewModel.IsMiniMode && window.IsVisible)
        { _saveBoundsTimer?.Stop(); _saveBoundsTimer?.Start(); }
    }
    private void UpdateDashboardRendering()
    {
        bool visible=XrayUI.Helpers.MotionPolicy.CanRender(AppWindow.IsVisible,
            AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized }, _isHiddenToTray) && !ViewModel.IsMiniMode &&
            ViewModel.MainContentVisibility==Visibility.Visible && FullModePanel.ShowsConnection;
        ControlPanel.SetDashboardRendering(visible);
    }
    private void RememberNormalBounds()
    {
        if (!_initialized || _needsCenterOnFirstShow || ViewModel.IsMiniMode || _isHiddenToTray ||
            !AppWindow.IsVisible || AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Restored }) return;
        var pos=AppWindow.Position; var size=AppWindow.Size;
        var r=new RectInt32(pos.X,pos.Y,size.Width,size.Height);
        if (!DashboardPlacement.Valid(r) || (_normalBounds is { } old && old.Equals(r))) return;
        _normalBounds=r;
        _= _placementStore.SaveDashboardPlacementAsync(r);
    }
    private bool TryRestoreDashboardPlacement()
    {
        if (_normalBounds is not { } r) return false;
        try
        {
            var display=DisplayArea.GetFromRect(r,DisplayAreaFallback.Primary);
            if(display==null) return false;
            var x=display.OuterBounds; var w=display.WorkArea;
            if(w.Width<=0 || w.Height<=0) return false;
            // WorkArea has a monitor-relative offset; MoveAndResize needs screen coordinates.
            var screenWork=new RectInt32(x.X+w.X,x.Y+w.Y,w.Width,w.Height);
            double dpi=this.GetDpiForWindow()/96d;
            var next=DashboardPlacement.Fit(r,screenWork,(int)Math.Ceiling(FullModeMinWidth*Math.Max(1,dpi)),
                (int)Math.Ceiling(FullModeMinHeight*Math.Max(1,dpi)));
            AppWindow.MoveAndResize(next);
            return true;
        }
        catch(Exception) { return false; }
    }
}
