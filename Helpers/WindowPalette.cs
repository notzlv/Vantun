using System;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace XrayUI.Helpers;

// A palette changes only the window surface. Controls, focus cues, status colours and
// light/dark/system behaviour remain native. No resource tree rewrites or idle timers; a single native brush transition is optional.
internal static class WindowPalette
{
    internal static string Current { get; private set; } = "Default";
    private static event Action? Changed;
    internal static int ToIndex(string? key) => key switch { "Graphite" => 1, "Fjord" => 2, "Terracotta" => 3, "Material" => 4, "Amoled" => 5, "LiquidGlass" => 6, _ => 0 };
    internal static string FromIndex(int index) => index switch { 1 => "Graphite", 2 => "Fjord", 3 => "Terracotta", 4 => "Material", 5 => "Amoled", 6 => "LiquidGlass", _ => "Default" };

    internal static void Select(string? key)
    {
        key = FromIndex(ToIndex(key));
        if (key == Current) return;
        Current = key;
        ThemeHelper.ApplyTheme(ThemeHelper.CurrentTheme); // re-resolve AMOLED without overwriting the user's brightness preference
        Changed?.Invoke();
    }

    // Opaque colours keep contrast independent of the desktop wallpaper. The classic
    // palette restores the original window brush, revealing the user's Mica/Acrylic again.
    internal static ElementTheme EffectiveTheme(ElementTheme preference) => Current == "Amoled" ? ElementTheme.Dark : preference;
    internal static Color? Surface(string key, bool dark, bool highContrast, Color accent = default)
    {
        if (highContrast) return null;
        if (key == "Amoled") return Color.FromArgb(255,0,0,0);
        if (key == "Material")
        {
            // Tint a luminance-bounded neutral surface with the Windows accent. No wallpaper
            // access, snapshots or Android theme dependencies. Keeps native white/black text legible
            // with all accent colours, including vivid yellow, pure black and white.
            int basis = dark ? 22 : 252, amount = dark ? 17 : 12;
            byte Mix(byte component) => (byte)((basis * (100 - amount) + component * amount + 50) / 100);
            return Color.FromArgb(255, Mix(accent.R), Mix(accent.G), Mix(accent.B));
        }
        int rgb = (key, dark) switch
        {
            ("Graphite", true) => 0x242831, ("Graphite", false) => 0xEBEDF2,
            ("Fjord", true) => 0x172D37, ("Fjord", false) => 0xE0EFF0,
            ("Terracotta", true) => 0x392824, ("Terracotta", false) => 0xF5E9E0,
            _ => -1
        };
        return rgb < 0 ? null : Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }

    internal static void BackdropChanged() { if(Current=="LiquidGlass") Changed?.Invoke(); }
#if ZLV_SMOKE_TEST
    internal static bool GlassEffectsVeto {get;private set;}
    internal static void TestGlassEffectsVeto(bool value) { GlassEffectsVeto=value;BackdropChanged(); }
#endif
    internal static void Attach(Window window, FrameworkElement root)
    {
        if (root is not Panel panel) return;
        var original = panel.Background;
        SolidColorBrush? tint = null;
        LiquidGlassMaterial? glass=null;
        LinearGradientBrush? ownedGlass=null;
        ElementTheme appliedTheme = ElementTheme.Default;
        var grid = root as Grid;
        Microsoft.UI.System.ThemeSettings? accessibility = null;
        var ui = new UISettings();
        var dispatcher = root.DispatcherQueue;
        bool closed = false;
        void Refresh()
        {
            if (closed) return;
            Color accent = default; bool highContrast = true;
            try { highContrast = accessibility?.HighContrast != false; if (Current == "Material") accent = ui.GetColorValue(UIColorType.Accent); } catch(Exception) { highContrast = true; }
            var actualTheme = root.ActualTheme;
            if(Current=="LiquidGlass")
            {
                if(grid!=null) grid.BackgroundTransition=null;
                glass??=new LiquidGlassMaterial(window,root,ui,Refresh);
                var next=glass.Resolve(actualTheme==ElementTheme.Dark,highContrast);
                if(next!=null)
                {
                    if(!ReferenceEquals(panel.Background,next)) panel.Background=next;
                }
                else if((ownedGlass!=null && ReferenceEquals(panel.Background,ownedGlass)) ||
                        (tint!=null && ReferenceEquals(panel.Background,tint))) panel.Background=original;
                ownedGlass=next;tint=null;appliedTheme=actualTheme;
                return;
            }
            if(glass!=null)
            {
                glass.Dispose();glass=null;
                if(ownedGlass!=null && ReferenceEquals(panel.Background,ownedGlass)) panel.Background=original;
                ownedGlass=null;
            }
            if (Surface(Current, actualTheme == ElementTheme.Dark, highContrast, accent) is { } color)
            {
                // Never blend across light/dark brightness: text changes immediately and must
                // keep its contrast. Only two custom opaque surfaces of the same brightness
                // may use one short native transition, with no repeating animation.
                bool animate = grid != null && tint != null && ReferenceEquals(panel.Background,tint)
                    && appliedTheme == actualTheme && root.IsLoaded && root.Visibility == Visibility.Visible
                    && UiMotion.Allowed;
                if (tint == null || tint.Color != color)
                {
                    if(grid != null) grid.BackgroundTransition = animate ? new BrushTransition{Duration=TimeSpan.FromMilliseconds(150)} : null;
                    tint = new SolidColorBrush(color);
                    panel.Background = tint;
                }
                else if(!animate && grid != null) grid.BackgroundTransition=null;
            }
            else
            {
                if(grid!=null) grid.BackgroundTransition=null;
                var previousTint=tint;
                tint=null;
                if(previousTint!=null && ReferenceEquals(panel.Background,previousTint)) panel.Background=original;
            }
            appliedTheme=actualTheme;
        }
        void OnTheme(FrameworkElement _, object args) => Refresh();
        void OnContrast(Microsoft.UI.System.ThemeSettings _, object args) => dispatcher.TryEnqueue(Refresh);
        void OnAccent(UISettings _, object args) => dispatcher.TryEnqueue(Refresh);
        // WinUI 3 has no CoreWindow. Window-specific ThemeSettings is the supported
        // desktop contrast notification API; fail back to native surface if unavailable.
        try
        {
            accessibility = Microsoft.UI.System.ThemeSettings.CreateForWindowId(window.AppWindow.Id);
            accessibility.Changed += OnContrast;
        }
        catch (Exception) { accessibility = null; }
        bool accentSubscribed = false;
        try { ui.ColorValuesChanged += OnAccent; accentSubscribed = true; }
        catch (Exception) { /* Current accent is still read on theme changes. */ }
        Refresh();
        Changed += Refresh;
        UiMotion.Changed += Refresh;
        root.ActualThemeChanged += OnTheme;
        window.Closed += (_, _) =>
        {
            closed = true;
            glass?.Dispose();glass=null;
            Changed -= Refresh;
            UiMotion.Changed -= Refresh;
            if(grid != null) grid.BackgroundTransition=null;
            if(accentSubscribed) { try { ui.ColorValuesChanged -= OnAccent; } catch(Exception) { } }
            root.ActualThemeChanged -= OnTheme;
            if(accessibility != null) { try { accessibility.Changed -= OnContrast; } catch(Exception) { } }
        };
    }
}
