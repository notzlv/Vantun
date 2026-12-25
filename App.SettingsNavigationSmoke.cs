#if ZLV_SMOKE_TEST
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using XrayUI.Helpers;
using XrayUI.Models;
using XrayUI.Services;
using XrayUI.Views;

namespace XrayUI;

public partial class App
{
    private static bool IsSettingsNavSmoke => Array.Exists(Environment.GetCommandLineArgs(), a => a=="--test-settings-navigation");
    private async Task RunSettingsNavigationSmokeAsync()
    {
        var lines=new List<string>{"Synthetic settings navigation: 5000 rows; one cold and ten warm opens; UI command to WinUI layout + low-priority dispatcher turn. Not network or end-user wall time."};
        string file=Path.Combine(AppContext.BaseDirectory,"settings-nav-smoke.log");
        try
        {
            var host=new Grid{Width=460,Height=650,RequestedTheme=ElementTheme.Dark};
            _window=new Window{Title="Vantun synthetic settings test",Content=host};
            _window.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(-32000,-32000,520,720));
            _window.Activate();
            var vm=new MainViewModel(null!,null!,new XrayService(),null!,null!,null!);
            vm.Personalize.InterfaceSmokePreferences=new AppSettings().Preferences;
            int colorEvents=0;
            for(int i=0;i<5000;i++)
            {
                var s=new ServerEntry{Id="settings-"+i,Name="Synthetic "+i,Host="example.invalid",Port=443,Protocol="vless"};
                s.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(ServerEntry.Protocol))colorEvents++;};
                vm.ServerList.Servers.Add(s); // no InitializeAsync: no disk, live profiles, tray or network
            }
            var home=new Border(); host.Children.Add(home);
            var pageReveal=new NavigationReveal();
            PersonalizeControl? view=null;
            vm.PropertyChanged+=(_,e)=>
            {
                if(e.PropertyName!=nameof(MainViewModel.PersonalizeVisibility))return;
                if(view==null && vm.PersonalizeVisibility==Visibility.Visible)
                {
                    view=new(){ViewModel=vm.Personalize,Control=vm.ControlPanel,Servers=vm.ServerList};
                    host.Children.Add(view);
                }
                if(view!=null)
                {
                    view.Visibility=vm.PersonalizeVisibility; home.Visibility=vm.MainContentVisibility;
                    pageReveal.Enter(view.Visibility==Visibility.Visible ? view : home);
                }
            };
            await PerfLowTurn(host);
            var ms=new List<double>();
            for(int i=0;i<11;i++)
            {
                int before=colorEvents, hotkeysBefore=vm.Personalize.FormattedHotkeys;
                long start=Stopwatch.GetTimestamp();
                vm.ControlPanel.ShowPersonalizeCommand.Execute(null);
                host.UpdateLayout(); await PerfLowTurn(host);host.UpdateLayout();
                double ready=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if(view?.IsLoaded!=true || view.Visibility!=Visibility.Visible || view.ActualHeight<=0 ||
                    view.FindName("Search") is not TextBox{IsLoaded:true} || vm.PersonalizeVisibility!=Visibility.Visible)
                    throw new InvalidOperationException("Settings did not become ready.");
                lines.Add($"open={i}; ready_ms={F(ready)}; protocol_notices={colorEvents-before}");
                if(i!=0)
                {
                    ms.Add(ready);
                    if(vm.Personalize.FormattedHotkeys!=hotkeysBefore)
                        throw new InvalidOperationException("Warm settings open reformatted unchanged hotkeys.");
                }
                vm.GoBackCommand.Execute(null);host.UpdateLayout();await PerfLowTurn(host);
                if(view.Visibility!=Visibility.Collapsed)throw new InvalidOperationException("Back did not hide settings.");
            }
            lines.Add($"warm_p50_ms={F(Quantile(ms,.5))}; warm_p95_ms={F(Quantile(ms,.95))}");
            lines.Add("protocol_notices="+colorEvents);
            if(colorEvents!=0) throw new InvalidOperationException("Opening settings rebroadcast unchanged protocol colors.");
            // Capture only the synthetic settings view. This is intentionally outside the timing loop.
            vm.ControlPanel.ShowPersonalizeCommand.Execute(null); await PerfLowTurn(host);
            var viewReady=view ?? throw new InvalidOperationException("No settings view to capture.");
            var category=(ComboBox)viewReady.FindName("CategoryPicker");
            var rail=(ListView)viewReady.FindName("CategoryRail");
            async Task Frame(int width, int height, int index, string name)
            {
                double scale=host.XamlRoot.RasterizationScale;
                _window.AppWindow.Resize(new Windows.Graphics.SizeInt32((int)Math.Ceiling((width+20)*scale),(int)Math.Ceiling((height+45)*scale)));
                host.Width=width;host.Height=height;
                host.Background=new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(255,32,32,32));
                host.Padding=new Thickness(12);host.UpdateLayout();await PerfLowTurn(host);
                if(rail.Visibility==Visibility.Visible)rail.SelectedIndex=index;else category.SelectedIndex=index;
                host.UpdateLayout();await PerfLowTurn(host); await Task.Delay(180);host.UpdateLayout();
                if(rail.Visibility==Visibility.Visible && (rail.Items.Count!=5 || rail.ContainerFromIndex(index) is not ListViewItem { ActualHeight: > 0 })) throw new InvalidOperationException("Settings rail items did not render.");
                var bmp=new Microsoft.UI.Xaml.Media.Imaging.RenderTargetBitmap();await bmp.RenderAsync(host);
                var buf=await bmp.GetPixelsAsync();var pixels=new byte[buf.Length];
                using(var reader=Windows.Storage.Streams.DataReader.FromBuffer(buf))reader.ReadBytes(pixels);
                var target=Path.Combine(AppContext.BaseDirectory,name);File.WriteAllBytes(target,[]);
                var image=await Windows.Storage.StorageFile.GetFileFromPathAsync(target);
                using var output=await image.OpenAsync(Windows.Storage.FileAccessMode.ReadWrite);
                var encoder=await Windows.Graphics.Imaging.BitmapEncoder.CreateAsync(Windows.Graphics.Imaging.BitmapEncoder.PngEncoderId,output);
                encoder.SetPixelData(Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,(uint)bmp.PixelWidth,(uint)bmp.PixelHeight,96,96,pixels);
                await encoder.FlushAsync();
            }
            if(viewReady.SearchTextsBuilt!=0) throw new InvalidOperationException("Cold settings open constructed search-only metadata.");
            await VerifyTabRevealsAsync(host,home,viewReady,category,vm,pageReveal,lines);
            var search=(TextBox)viewReady.FindName("Search");
            search.Text="DNS"; await PerfLowTurn(host);
            var built=viewReady.SearchTextsBuilt;
            int expected=((StackPanel)viewReady.FindName("Sections")).Children.OfType<FrameworkElement>().Count(x=>x.Tag is string);
            if(built!=expected || expected==0) throw new InvalidOperationException("Settings search index did not correspond to the XAML wrappers.");
            int passes=viewReady.SettingsFilterPasses,writes=viewReady.SectionVisibilityWrites;
            search.Text="  dns "; await PerfLowTurn(host);
            if(viewReady.SettingsFilterPasses!=passes || viewReady.SectionVisibilityWrites!=writes)
                throw new InvalidOperationException("Equivalent settings query updated layout.");
            search.Text="unknown-fixture"; await PerfLowTurn(host);
            writes=viewReady.SectionVisibilityWrites;
            search.Text="another-unknown-fixture"; await PerfLowTurn(host);
            if(viewReady.SectionVisibilityWrites!=writes || viewReady.SearchTextsBuilt!=built)
                throw new InvalidOperationException("Warm search rebuilt unchanged section metadata or visibility.");
            search.Text=""; await PerfLowTurn(host);
            // Process-local fake shortcut only; do not register keys or persist user settings.
            var previous=GlobalHotkeyStore.GetCombo(GlobalHotkeyStore.RestoreId);
            int hotkeys=vm.Personalize.FormattedHotkeys;
            try
            {
                uint testKey=previous.Vk==0x4b?0x4cu:0x4bu;
                GlobalHotkeyStore.SetCombo(GlobalHotkeyStore.RestoreId,GlobalHotkeyStore.ModControl,testKey);
                vm.Personalize.LoadFromStore();
                if(vm.Personalize.FormattedHotkeys!=hotkeys+1 ||
                    vm.Personalize.HotkeyRestoreDisplay!=GlobalHotkeyStore.FormatDisplay(GlobalHotkeyStore.ModControl,testKey))
                    throw new InvalidOperationException("External hotkey change was not displayed on reload.");
            }
            finally { GlobalHotkeyStore.SetCombo(GlobalHotkeyStore.RestoreId,previous.Mods,previous.Vk);vm.Personalize.LoadFromStore(); }
            lines.Add($"PASS settings work counters: cold search docs=0; lazy docs={built}; warm extra docs=0; equivalent query passes=0; unchanged result wrapper writes=0; ten warm opens extra hotkey formats=0; changed external combo refreshed.");
            await Frame(900,650,0,"settings-preview-wide.png");
            await Frame(365,650,1,"settings-preview-narrow.png");
            vm.ServerList.Dispose();
            lines.Add("result=PASS");
        }
        catch(Exception e){lines.Add("result=FAIL");lines.Add(e.ToString());}
        finally{File.WriteAllLines(file,lines);Exit();}
    }
}
#endif