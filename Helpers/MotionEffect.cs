using System;
using System.Runtime.CompilerServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI.ViewManagement;

namespace XrayUI.Helpers;

// One OS listener, one UI dispatcher. Loaded effects reconfigure immediately without
// a render loop; unloaded/recycled rows are never retained by a static subscriber.
internal static class UiMotion
{
    private static readonly UISettings SystemSettings = new();
    private static readonly DispatcherQueue? Ui = DispatcherQueue.GetForCurrentThread();
    internal static event Action? Changed;
    static UiMotion()
    {
        MotionPolicy.Changed += Dispatch;
        // The property is available on older Windows too; only live notifications require build 19041.
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            SystemSettings.AnimationsEnabledChanged += (_, _) => Dispatch();
    }
    private static void Dispatch()
    {
        if(Ui == null || Ui.HasThreadAccess) Changed?.Invoke();
        else Ui.TryEnqueue(()=>Changed?.Invoke());
    }
#if ZLV_SMOKE_TEST
    private static bool _simulateSystemVeto;
    internal static void TestSystemVeto(bool veto) { _simulateSystemVeto=veto; Dispatch(); }
    internal static bool Allowed => MotionPolicy.Allow(SystemSettings.AnimationsEnabled && !_simulateSystemVeto);
#else
    internal static bool Allowed => MotionPolicy.Allow(SystemSettings.AnimationsEnabled);
#endif
}

public sealed partial class MotionEffect : DependencyObject
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.RegisterAttached(
        "Kind",typeof(string),typeof(MotionEffect),new PropertyMetadata("",ChangedKind));
    public static void SetKind(DependencyObject target,string value) => target.SetValue(KindProperty,value);
    public static string GetKind(DependencyObject target) => (string)target.GetValue(KindProperty);
    private static readonly ConditionalWeakTable<FrameworkElement,State> States=new();
    private static void ChangedKind(DependencyObject d,DependencyPropertyChangedEventArgs args)
    {
        if(d is FrameworkElement element) States.GetValue(element,e=>new State(e)).Refresh();
    }
    private sealed class State
    {
        private readonly FrameworkElement _element;
        private bool _attached;
        private long? _visibilityToken;
        internal State(FrameworkElement element)
        {
            _element=element;
            element.Loaded+=OnLoaded; element.Unloaded+=OnUnloaded;
            if(element.IsLoaded) Attach();
        }
        private void OnLoaded(object sender,RoutedEventArgs args)=>Attach();
        private void Attach()
        {
            if (_attached) return;
            _attached=true;
            UiMotion.Changed+=Refresh;
            if (GetKind(_element)=="SettingsContent")
                _visibilityToken=_element.RegisterPropertyChangedCallback(UIElement.VisibilityProperty,(_,_)=>AnimateContent());
            Refresh();
        }
        private void OnUnloaded(object sender,RoutedEventArgs args)
        {
            if(!_attached)return;
            _attached=false; UiMotion.Changed-=Refresh;
            if(_visibilityToken is long token){_element.UnregisterPropertyChangedCallback(UIElement.VisibilityProperty,token);_visibilityToken=null;}
        }
        internal void Refresh()
        {
            if(!_attached)return;
            bool allow=UiMotion.Allowed;
            string kind=GetKind(_element);
            if(kind is "Badge" or "Status")
            {
                _element.OpacityTransition=allow ? new ScalarTransition { Duration=TimeSpan.FromMilliseconds(150) } : null;
                if(kind=="Badge") _element.ScaleTransition=allow?new Vector3Transition { Duration=TimeSpan.FromMilliseconds(150) }:null;
            }
            else if(kind=="Brush")
            {
                var t=allow?new BrushTransition{Duration=TimeSpan.FromMilliseconds(80)}:null;
                if(_element is Grid grid) grid.BackgroundTransition=t;
                else if(_element is ContentPresenter presenter) presenter.BackgroundTransition=t;
            }
            else if(kind=="SettingsContent" && !allow) SnapContent();
        }
        private void SnapContent()
        {
            var visual=ElementCompositionPreview.GetElementVisual(_element);
            visual.StopAnimation("Opacity"); visual.Opacity=1;
        }
        private void AnimateContent()
        {
            SnapContent();
            if (_element.Visibility!=Visibility.Visible || !UiMotion.Allowed) return;
            var visual=ElementCompositionPreview.GetElementVisual(_element);
            var anim=visual.Compositor.CreateScalarKeyFrameAnimation();
            anim.InsertKeyFrame(0,.82f); anim.InsertKeyFrame(1,1f);
            anim.Duration=TimeSpan.FromMilliseconds(150);
            visual.StartAnimation("Opacity",anim);
        }
    }
}
