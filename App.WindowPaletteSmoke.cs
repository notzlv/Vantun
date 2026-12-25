#if ZLV_SMOKE_TEST
using System;
using System.IO;
using System.Linq;
using Microsoft.UI.Xaml.Media.Imaging;
using XrayUI.Controls;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;
using XrayUI.Helpers;
using XrayUI.Models;
using XrayUI.Services;
using XrayUI.Views;

namespace XrayUI;

public partial class App
{
    private static async Task VerifyWindowPalettePickerAsync(PersonalizeControl view, PersonalizeViewModel vm, Func<Task> settle, string log)
    {
        var picker=(ComboBox)view.FindName("WindowPalettePicker");
        if (picker.Items.Count != 6) throw new InvalidOperationException("Missing palette choices");
        var old=WindowPalette.Current;
        var theme=ThemeHelper.CurrentTheme;
        try
        {
            for(int i=1; i<=5; i++)
            {
                picker.SelectedIndex=i;
                await settle();
                var key=WindowPalette.FromIndex(i);
                if (vm.SelectedPaletteIndex!=i || WindowPalette.Current!=key) throw new InvalidOperationException("Palette picker was not applied: "+key);
                var fixture=new AppSettings();
                vm.SavePalette(fixture);
                string json=JsonSerializer.Serialize(fixture,AppJsonSerializerContext.Default.AppSettings);
                var loaded=JsonSerializer.Deserialize(json,AppJsonSerializerContext.Default.AppSettings)!;
                WindowPalette.Select(loaded.WindowPaletteSetting);
                if (WindowPalette.Current!=key || ThemeHelper.CurrentTheme!=theme) throw new InvalidOperationException("Saved palette changed the brightness setting: "+key);
                if (WindowPalette.Surface(key,true,true)!=null || WindowPalette.Surface(key,false,true)!=null)
                    throw new InvalidOperationException("Did not yield to high contrast");
            }
            if (WindowPalette.ToIndex("unknown")!=0 || WindowPalette.ToIndex(null)!=0 ||
                WindowPalette.ToIndex(JsonSerializer.Deserialize("{}",AppJsonSerializerContext.Default.AppSettings)?.WindowPaletteSetting)!=0)
                throw new InvalidOperationException("Legacy or unknown palette changed the classic theme.");
            File.AppendAllText(log,"PASS window palette: real picker; five settings JSON round trips; unchanged brightness; high contrast and legacy/unknown preference fallback.\n");
        }
        finally { picker.SelectedIndex=WindowPalette.ToIndex(old); WindowPalette.Select(old); }
    }

    private static async Task VerifyWindowPaletteFramesAsync(Window window,Grid root,Grid siteGrid,ServerListControl list,Func<string,Task> capture)
    {
        var original=root.Background;
        var oldTheme=root.RequestedTheme;
        var oldRoot=ThemeHelper.RootElement;
        var oldPreference=ThemeHelper.CurrentTheme;
        ThemeHelper.RootElement=root;
        var old=WindowPalette.Current;
        var highContrast=new AccessibilitySettings().HighContrast;
        var selected=list.ViewModel.SelectedServer;
        var rows=(ListView)list.FindName("ServersListView");
        var focusButton=(Button)list.FindName("TestLatencyButton");
        var rowSelection=rows.SelectedItem;
        var useNativeFocus=focusButton.UseSystemFocusVisuals;
        bool canPing=focusButton.IsEnabled;
        var siteChips=siteGrid.Children.OfType<SiteStatusChip>().ToArray();
        if(siteChips.Length!=9) throw new InvalidOperationException("Expected nine icon chips.");
        WindowPalette.Attach(window,root);
        try
        {
            AssertInkContrast();
            var accent=new UISettings().GetColorValue(UIColorType.Accent);
            foreach(var key in new[]{"Graphite","Fjord","Terracotta","Material","Amoled"})
            foreach(var mode in new[]{ElementTheme.Dark,ElementTheme.Light})
            {
                ThemeHelper.ApplyTheme(mode);
                WindowPalette.Select(key);
                await Task.Delay(190);
                var effective=key=="Amoled"?ElementTheme.Dark:mode;
                if (root.ActualTheme!=effective || ThemeHelper.CurrentTheme!=mode) throw new InvalidOperationException("Brightness override and preference diverged incorrectly.");
                var expected=WindowPalette.Surface(key,effective==ElementTheme.Dark,highContrast,accent);
                if(expected is { } color && (root.Background is not SolidColorBrush brush || brush.Color!=color))
                    throw new InvalidOperationException("Window surface did not follow "+key+" "+mode);
                if(highContrast && !ReferenceEquals(root.Background,original))
                    throw new InvalidOperationException("High contrast brush replaced");
                if(!ReferenceEquals(list.ViewModel.SelectedServer,selected) || !ReferenceEquals(rows.SelectedItem,rowSelection) ||
                   focusButton.IsEnabled!=canPing || focusButton.UseSystemFocusVisuals!=useNativeFocus)
                    throw new InvalidOperationException("Palette changed native selection/focus/availability.");
                foreach (var chip in siteChips)
                {
                    var logo=(Image)chip.FindName("Logo");
                    if (chip.ActualTheme!=effective || logo.Source is not SvgImageSource svg ||
                        svg.UriSource.AbsolutePath.EndsWith("-dark.svg",StringComparison.Ordinal)!=(highContrast || effective==ElementTheme.Dark) ||
                        logo.ActualWidth<20 || logo.ActualHeight<20 ||
                        chip.FindName("IconWell") is not Border { Background: SolidColorBrush matte } ||
                        matte.Color != ((highContrast || effective==ElementTheme.Dark) ? Windows.UI.Color.FromArgb(255,21,24,29) : Windows.UI.Color.FromArgb(255,250,251,252)))
                        throw new InvalidOperationException("Site icon failed to use the rendered theme asset.");
                    if (string.IsNullOrWhiteSpace(((TextBlock)chip.FindName("Metric")).Text) ||
                        string.IsNullOrWhiteSpace(((TextBlock)chip.FindName("ServiceName")).Text))
                        throw new InvalidOperationException("Empty service metric or name.");
                }
                await capture($"palette-{key.ToLowerInvariant()}-{mode.ToString().ToLowerInvariant()}.png");
            }
            bool oldMotion=MotionPolicy.ReduceMotion;
            try
            {
                MotionPolicy.ReduceMotion=true;
                WindowPalette.Select("Graphite"); WindowPalette.Select("Fjord");
                if(root.BackgroundTransition!=null) throw new InvalidOperationException("Reduced motion did not disable the palette transition.");
            }
            finally { MotionPolicy.ReduceMotion=oldMotion; }
            WindowPalette.Select("Default");
            if (!ReferenceEquals(root.Background,original) || root.ActualTheme!=ElementTheme.Light) throw new InvalidOperationException("Classic backdrop or saved brightness was lost.");
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"palette-dashboard.log"),
                "PASS: five palettes x two brightness settings, nine themed SVGs each; valid system-focus/selection/availability, 80 ink contrast checks >=7:1, restored classic backdrop and light preference. Synthetic screen only.\n");
        }
        finally
        {
            WindowPalette.Select(old); ThemeHelper.ApplyTheme(oldPreference);
            ThemeHelper.RootElement=oldRoot; root.RequestedTheme=oldTheme;
        }
    }

    private static void AssertInkContrast()
    {
        static double L(byte c){double s=c/255.0;return s<=0.04045?s/12.92:Math.Pow((s+0.055)/1.055,2.4);}
        foreach(var key in new[]{"Graphite","Fjord","Terracotta","Material","Amoled"})
        foreach(var dark in new[]{true,false})
        for(int mask=0;mask<8;mask++)
        {
            var accent=Windows.UI.Color.FromArgb(255,(byte)((mask&1)*255),(byte)(((mask>>1)&1)*255),(byte)(((mask>>2)&1)*255));
            var color=WindowPalette.Surface(key,dark,false,accent)!.Value;
            bool lightInk=key=="Amoled"||dark;
            double Y=0.2126*L(color.R)+0.7152*L(color.G)+0.0722*L(color.B);
            if((lightInk?1.05/(Y+0.05):(Y+0.05)/0.05)<7) throw new InvalidOperationException("Insufficient surface/ink contrast: "+key);
        }
    }
}
#endif
