using System;
using System.Runtime.CompilerServices;
using Microsoft.UI.System;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace XrayUI.Helpers;

// Mark only a decorative child; mouse events, focus, selection and hit-testing stay
// on its stationary parent. No compositor work, global subscribers or timers at rest.
public sealed partial class HoverLift : DependencyObject
{
    public static readonly DependencyProperty EnabledProperty = DependencyProperty.RegisterAttached(
        "Enabled", typeof(bool), typeof(HoverLift), new PropertyMetadata(false, OnChanged));
    public static bool GetEnabled(DependencyObject target) => (bool)target.GetValue(EnabledProperty);
    public static void SetEnabled(DependencyObject target, bool value) => target.SetValue(EnabledProperty,value);
    private static readonly ConditionalWeakTable<FrameworkElement,State> States = new();
    private static readonly ConditionalWeakTable<XamlRoot,Contrast> Contrasts = new();

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if(d is not FrameworkElement child) return;
        if((bool)e.NewValue) States.GetValue(child, x => new State(x));
        else if(States.TryGetValue(child, out var state)) { state.Dispose(); States.Remove(child); }
    }

    private sealed class Contrast
    {
        internal readonly ThemeSettings? Settings;
        internal Contrast(XamlRoot root)
        {
            try { Settings=ThemeSettings.CreateForWindowId(root.ContentIslandEnvironment.AppWindowId); }
            catch(Exception) { /* Accessibility unknown: no custom motion. */ }
        }
        internal bool CanAnimate
        {
            get { try { return Settings?.HighContrast == false; } catch(Exception) { return false; } }
        }
    }

    private sealed class State
    {
        private readonly FrameworkElement _child;
        private Control? _host;
        private Contrast? _contrast;
        private TranslateTransform? _offset;
        private Storyboard? _story;
        private bool _hot;
        internal State(FrameworkElement child)
        {
            _child=child;
            child.Loaded+=Loaded; child.Unloaded+=Unloaded;
            if(child.IsLoaded) Attach();
        }
        private void Loaded(object sender,RoutedEventArgs e) => Attach();
        private void Unloaded(object sender,RoutedEventArgs e) => Detach();
        internal void Dispose() { Detach(); _child.Loaded-=Loaded; _child.Unloaded-=Unloaded; }

        private void Attach()
        {
            if(_host!=null) return;
            for(var p=VisualTreeHelper.GetParent(_child); p!=null; p=VisualTreeHelper.GetParent(p))
            {
                if(p is ComboBox or ComboBoxItem) return; // shared category template inside the compact native picker
                if(p is not (ButtonBase or ListViewItem or MenuFlyoutItem)) continue;
                _host=(Control)p;
                _host.PointerEntered+=Enter; _host.PointerExited+=Exit;
                _host.PointerCanceled+=Cancel; _host.IsEnabledChanged+=EnabledChanged;
                _child.DataContextChanged+=Recycled;
                return;
            }
        }
        private void Detach()
        {
            Reset();
            if(_host==null) return;
            _host.PointerEntered-=Enter; _host.PointerExited-=Exit;
            _host.PointerCanceled-=Cancel; _host.IsEnabledChanged-=EnabledChanged;
            _child.DataContextChanged-=Recycled; _host=null;
        }
        private void Recycled(FrameworkElement sender,DataContextChangedEventArgs args) => Reset();
        private void EnabledChanged(object sender,DependencyPropertyChangedEventArgs e) { if(e.NewValue is false) Reset(); }
        private void Cancel(object sender,PointerRoutedEventArgs e) => Reset();
        private void Enter(object sender,PointerRoutedEventArgs e)
        {
            Move(true, e.Pointer.PointerDeviceType==Microsoft.UI.Input.PointerDeviceType.Mouse);
        }
        private void Exit(object sender,PointerRoutedEventArgs e)
        {
            if(e.Pointer.PointerDeviceType==Microsoft.UI.Input.PointerDeviceType.Mouse) Move(false);
        }
        private void OnContrast(ThemeSettings sender,object args)
        {
            if(_child.DispatcherQueue.HasThreadAccess) CheckPolicy();
            else _child.DispatcherQueue.TryEnqueue(CheckPolicy);
        }
        private void CheckPolicy()
        {
            if(_contrast?.CanAnimate!=true || !UiMotion.Allowed) Reset();
        }
        private void Unwatch()
        {
            if(_contrast==null) return;
            if(_contrast.Settings!=null) _contrast.Settings.Changed-=OnContrast;
            UiMotion.Changed-=CheckPolicy; _contrast=null;
        }

        internal void Move(bool hot,bool mouse=true)
        {
            if(_host==null || !mouse || _hot==hot) return;
            if(_child.XamlRoot is not { } root || !UiMotion.Allowed) { Reset(); return; }
            var contrast=Contrasts.GetValue(root, x => new Contrast(x));
            if(!MotionPolicy.CanLift(mouse,_host.IsEnabled,UiMotion.Allowed,contrast.CanAnimate)) { Reset(); return; }
            if(_offset==null)
            {
                // Do not replace someone else's transform, even if temporarily at zero.
                if(_child.ReadLocalValue(UIElement.RenderTransformProperty)!=DependencyProperty.UnsetValue || _child.RenderTransform is { } existing && existing is not MatrixTransform { Matrix: { M11:1, M12:0, M21:0, M22:1, OffsetX:0, OffsetY:0 } }) return;
                _offset=new TranslateTransform();
                _child.RenderTransform=_offset;
            }
            if(_contrast==null)
            {
                _contrast=contrast;
                if(contrast.Settings!=null) contrast.Settings.Changed+=OnContrast;
                UiMotion.Changed+=CheckPolicy;
            }
            _hot=hot;
            // Sample the currently rendered dependency property before stopping. A fast
            // pointer reversal continues from this frame rather than jumping to an endpoint.
            var start=_offset.Y;
            if(_story!=null) { _story.Completed-=Finished; _story.Stop(); }
            _offset.Y=start;
            var animation=new DoubleAnimation { From=start, To=hot?MotionPolicy.HoverOffset:0d,
                Duration=new Duration(TimeSpan.FromMilliseconds(MotionPolicy.HoverDurationMs(hot))),
                EasingFunction=new CubicEase { EasingMode=EasingMode.EaseOut } };
            Storyboard.SetTarget(animation,_offset); Storyboard.SetTargetProperty(animation,"Y");
            _story=new Storyboard(); _story.Children.Add(animation);
            _story.Completed+=Finished; _story.Begin();
        }

        private void Finished(object? sender,object args)
        {
            if(_story==null || !ReferenceEquals(_story,sender)) return;
            _story.Completed-=Finished; _story.Stop(); _story=null;
            if(_offset!=null) _offset.Y=_hot?MotionPolicy.HoverOffset:0;
            if(!_hot) Reset();
        }
        private void Reset()
        {
            _hot=false;
            if(_story!=null) { _story.Completed-=Finished; _story.Stop(); _story=null; }
            if(_offset!=null)
            {
                _offset.Y=0;
                if(ReferenceEquals(_child.RenderTransform,_offset)) _child.ClearValue(UIElement.RenderTransformProperty);
                _offset=null;
            }
            Unwatch();
        }
#if ZLV_SMOKE_TEST
        internal bool Attached=>_host!=null;
        internal bool Hot=>_hot;
        internal bool Idle=>!_hot && _offset==null && _story==null && _contrast==null;
#endif
    }

#if ZLV_SMOKE_TEST
    internal static bool SmokeAttached(FrameworkElement child)=>States.TryGetValue(child,out var st)&&st.Attached;
    internal static void SmokePointer(FrameworkElement child,bool inside,bool mouse=true) { if(States.TryGetValue(child,out var st))st.Move(inside,mouse); }
    internal static bool SmokeHot(FrameworkElement child)=>States.TryGetValue(child,out var st)&&st.Hot;
    internal static bool SmokeIdle(FrameworkElement child)=>!States.TryGetValue(child,out var st)||st.Idle;
    internal static bool SmokeCanRun(FrameworkElement child)=>child.XamlRoot is {} root && UiMotion.Allowed && Contrasts.GetValue(root,x=>new Contrast(x)).CanAnimate;
#endif
}
