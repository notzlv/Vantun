using System;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System.Power;
using Windows.UI;
using Windows.UI.ViewManagement;
using XrayUI.Models;

namespace XrayUI.Helpers;

// One cached window brush, no extra compositor/controller, per-element blur, image,
// active animation, panel effect or idle timer. Always reuse the window owner's existing backdrop.
internal sealed class LiquidGlassMaterial : IDisposable
{
    private readonly Window _window;
    private readonly FrameworkElement _root;
    private readonly UISettings _ui;
    private readonly Action _refresh;
    private bool _effectsSubscribed, _powerSubscribed, _disposed;
    private GlassPalette.Material _mode;
    private bool _dark;
    private LinearGradientBrush? _brush;
    internal LiquidGlassMaterial(Window window,FrameworkElement root,UISettings ui,Action refresh)
    {
        _window=window;_root=root;_ui=ui;_refresh=refresh;
        try { _ui.AdvancedEffectsEnabledChanged+=EffectsChanged; _effectsSubscribed=true; } catch(Exception) { }
        try { PowerManager.EnergySaverStatusChanged+=PowerChanged; _powerSubscribed=true; } catch(Exception) { }
        // Secondary windows assign their own native backdrop *after* Attach.
        _root.Loaded+=Loaded;
    }
    private void EffectsChanged(UISettings sender,object args)=>Dispatch();
    private void PowerChanged(object? sender,object args)=>Dispatch();
    private void Loaded(object sender,RoutedEventArgs args)=>Dispatch();
    private void Dispatch() => _root.DispatcherQueue.TryEnqueue(()=>{ if(!_disposed)_refresh(); });

    private bool SupportedBackdrop() => OperatingSystem.IsWindowsVersionAtLeast(10,0,22000)
        && (_window.SystemBackdrop switch {
            MicaBackdrop => MicaController.IsSupported(),
            DesktopAcrylicBackdrop => DesktopAcrylicController.IsSupported(),
            _ => false // Plain window, custom tray backdrop or unavailable material.
        });
    internal LinearGradientBrush? Resolve(bool dark,bool? highContrast)
    {
        bool supported=false,effects=false,normalPower=false;
        if(highContrast==false)
        {
            try
            {
                supported=SupportedBackdrop();
                effects=_effectsSubscribed && _ui.AdvancedEffectsEnabled;
                normalPower=_powerSubscribed && PowerManager.EnergySaverStatus is EnergySaverStatus.Off or EnergySaverStatus.Disabled;
            }
            catch(Exception) { supported=false; }
        }
#if ZLV_SMOKE_TEST
        if(WindowPalette.GlassEffectsVeto) effects=false; // Never forces an OS-disabled effect on.
#endif
        var mode=GlassPalette.Resolve(highContrast,supported,effects,normalPower);
        if(mode==GlassPalette.Material.NativeContrast){ _brush=null;return null; }
        if(_brush!=null && mode==_mode && _dark==dark) return _brush;
        var brush=new LinearGradientBrush{StartPoint=new Point(.02,0),EndPoint=new Point(.98,1)};
        foreach(var stop in dark?GlassPalette.Dark:GlassPalette.Light)
            brush.GradientStops.Add(new GradientStop{Offset=stop.Offset,Color=Color.FromArgb(
                mode==GlassPalette.Material.Translucent?stop.A:(byte)255,stop.R,stop.G,stop.B)});
        _mode=mode;_dark=dark;return _brush=brush;
    }
    public void Dispose()
    {
        if(_disposed)return;
        _disposed=true;_root.Loaded-=Loaded;
        if(_effectsSubscribed) { try{_ui.AdvancedEffectsEnabledChanged-=EffectsChanged;}catch(Exception){} }
        if(_powerSubscribed) { try{PowerManager.EnergySaverStatusChanged-=PowerChanged;}catch(Exception){} }
        _brush=null;
    }
}
