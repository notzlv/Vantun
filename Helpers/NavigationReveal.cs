using System;
using Microsoft.UI.System;
using Microsoft.UI.Xaml.Media.Animation;

namespace XrayUI.Helpers;

// One finite reveal per navigation region. Animate opacity only: the destination's
// position, hit targets, focus and scroll geometry are final from the first frame.
// We never display an outgoing overlay or duplicate/materialize either view.
internal sealed class NavigationReveal
{
    internal const int Milliseconds=165;
    private const double StartOpacity=.64;
    private Storyboard? _active;
    private FrameworkElement? _target;
    private XamlRoot? _root;
    private ThemeSettings? _accessibility;
    private int _generation;

    internal void Enter(FrameworkElement target)
    {
        // Navigation wins immediately. Invalidate an earlier queued reveal even if it
        // had no storyboard yet; there can be just one active destination per region.
        // While stepping quickly through categories, resume the same body's current
        // opacity instead of flashing it back to the initial tone on every click.
        double from=ReferenceEquals(_target,target) && _active!=null ? Math.Clamp(target.Opacity,StartOpacity,1d) : StartOpacity;
        Stop();
        if(!UiMotion.Allowed) return;
        int ticket=_generation;
        if(target.IsLoaded && target.Visibility==Visibility.Visible) Begin(target,from);
        else target.DispatcherQueue.TryEnqueue(()=>
        {
            // x:Bind Visibility and first lazy construction can complete after the VM event.
            if(ticket==_generation && target.IsLoaded && target.Visibility==Visibility.Visible) Begin(target,from);
        });
    }

    private bool Permitted(FrameworkElement target)
    {
        if(!UiMotion.Allowed || target.XamlRoot is not { } root) return false;
#if ZLV_SMOKE_TEST
        if(_contrastVeto) return false;
#endif
        try
        {
            if(!ReferenceEquals(root,_root))
            {
                _accessibility=null;
                _root=root;
                _accessibility=ThemeSettings.CreateForWindowId(root.ContentIslandEnvironment.AppWindowId);
            }
            return _accessibility?.HighContrast==false;
        }
        catch(Exception) { return false; } // unknown accessibility state: instant switch
    }

    private void Begin(FrameworkElement target,double from)
    {
        if(!Permitted(target)) return;
        try
        {
            // These dedicated page containers have opacity 1. Leave an external
            // visual treatment or binding that already dims the container untouched.
            if(Math.Abs(target.Opacity-1)>.001) return;
            _target=target;
            var fade=new DoubleAnimation { From=from, To=1d,
                EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},
                Duration=new Duration(TimeSpan.FromMilliseconds(Milliseconds)) };
            Storyboard.SetTarget(fade,target); Storyboard.SetTargetProperty(fade,"Opacity");
            _active=new Storyboard { FillBehavior=FillBehavior.Stop };
            _active.Children.Add(fade);
            _active.Completed+=Finished;
            target.Unloaded+=Unloaded;
            UiMotion.Changed+=CheckNow;
            _accessibility!.Changed+=OnContrast;
            _active.Begin();
#if ZLV_SMOKE_TEST
            Starts++;
#endif
        }
        catch(System.Runtime.InteropServices.COMException) { Stop(); }
    }
    private void Unloaded(object sender,RoutedEventArgs args)=>Stop();
    private void Finished(object? sender,object args)
    {
        if(ReferenceEquals(sender,_active)) Stop();
    }
    private void OnContrast(ThemeSettings sender,object args)
    {
        if(_target is not { } target) return;
        if(target.DispatcherQueue.HasThreadAccess) CheckNow();
        else target.DispatcherQueue.TryEnqueue(CheckNow);
    }
    private void CheckNow() { if(_target is {} target && !Permitted(target)) Stop(); }
    internal void Stop()
    {
        unchecked { _generation++; }
        if(_active!=null)
        {
            var story=_active; _active=null;
            story.Completed-=Finished;
            story.Stop(); // restore prior/base value; no new local value or focus request
        }
        if(_target!=null)
        {
            _target.Unloaded-=Unloaded; _target=null;
            UiMotion.Changed-=CheckNow;
            if(_accessibility!=null) { try { _accessibility.Changed-=OnContrast; } catch(Exception) { } }
        }
    }
#if ZLV_SMOKE_TEST
    private bool _contrastVeto;
    internal void TestContrastVeto(bool value) { _contrastVeto=value; CheckNow(); }
    internal int Starts {get;private set;}
    internal bool IsActive=>_active!=null;
    internal bool CanRun(FrameworkElement target)=>Permitted(target);
#endif
}
