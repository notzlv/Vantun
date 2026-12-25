#if ZLV_SMOKE_TEST
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using XrayUI.Models;
using XrayUI.Services;
using XrayUI.Views;

namespace XrayUI;

public partial class App
{
    // Production panes and controls with isolated view models. Never open MainWindow, load profiles,
    // start a recovery monitor, write window placement or send network requests.
    private async Task RunDashboardSmokeAsync()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "dashboard-smoke.log");
        ControlPanelControl? controls = null;
        try
        {
            void Assert(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }
            var fit=DashboardPlacement.Fit(new RectInt32(9000,9000,8000,7000),new RectInt32(-1920,30,1920,1040),430,260);
            Assert(fit.X==-1920 && fit.Y==30 && fit.Width==1920 && fit.Height==1040,"Missing-monitor bounds not constrained.");
            var left=DashboardPlacement.Fit(new RectInt32(-1600,100,800,550),new RectInt32(-1920,30,1920,1040),430,260);
            Assert(left.X==-1600 && left.Y==100 && left.Width==800,"Valid secondary-monitor bounds changed.");
            Assert(!DashboardPlacement.Valid(new RectInt32(-32000,-32000,950,600)), "Hidden bounds accepted.");

            var list=await ServerListControl.CreateToolbarSmokeAsync();
            var node=list.ViewModel.Servers.First(); node.Name="Germany · Berlin"; node.LatencyMs=42;
            // README artwork uses only these deterministic synthetic entries. No profile is loaded,
            // no subscription URL is supplied, and every host is reserved for invalid examples.
            var demoNodes = new (string Name, string Protocol, int Ms)[]
            {
                ("Netherlands · Amsterdam", "vless", 53), ("Finland · Helsinki", "trojan", 48),
                ("United Kingdom · London", "vless", 67), ("United States · New York", "ss", 104),
                ("Sweden · Stockholm", "vmess", 58), ("Japan · Tokyo", "vless", 138),
                ("France · Paris", "trojan", 62),
            };
            for (int i=0;i<demoNodes.Length;i++)
            {
                var demo=demoNodes[i];
                list.ViewModel.Servers.Add(new ServerEntry {Name=demo.Name,Protocol=demo.Protocol,
                    Host=$"node-{i+2}.example.invalid",Port=443,LatencyMs=demo.Ms,SubscriptionId=node.SubscriptionId});
            }
            node.IsActive=true;
            list.ViewModel.SelectedServer=node;
            var panelVm=new ControlPanelViewModel(null!,null!,null!,null!,null!,null!);
            panelVm.SetDashboardFixture(node);
            controls=new ControlPanelControl{ViewModel=panelVm};
            var detail=new ServerDetailControl{ViewModel=new ServerDetailViewModel(null!,null!) {SelectedServer=node}};
            detail.ViewModel.ActiveServer=node;
            detail.ViewModel.OnProxyRunningChanged(true); // no legacy AI probes in this synthetic fixture
            var right=new StackPanel{Spacing=12}; right.Children.Add(new Border{Padding=new Thickness(12),Child=controls}); right.Children.Add(detail);
            var shell=new DashboardShell{Width=930,Height=580,
                ServerPane=new Border{Padding=new Thickness(12),Child=list},
                ConnectionPane=new ScrollViewer{Content=right,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled}};
            var canvas=new Grid{Width=930,Height=580,RequestedTheme=ElementTheme.Dark, Background=new SolidColorBrush(Windows.UI.Color.FromArgb(255,32,32,32))};
            canvas.Children.Add(shell);
            var loaded=new TaskCompletionSource(); shell.Loaded+=(_,_)=>loaded.TrySetResult();
            _window=new Window{Title="Vantun isolated dashboard",Content=canvas};
            _window.AppWindow.MoveAndResize(new RectInt32(-32000,-32000,1100,760)); _window.Activate();
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(10)); await Task.Delay(350);
            var nav=(Grid)shell.FindName("PanesNav"); var viewport=(ScrollViewer)shell.FindName("ServerViewport");
            Assert(nav.Visibility==Visibility.Collapsed && shell.ShowsConnection && viewport.Visibility==Visibility.Visible, "Wide panes missing.");
            Assert(list.ActualHeight>=440 && list.ActualHeight<=590 && list.ActualWidth>300, "Server list did not get a finite viewport.");
            Assert(((TextBlock)controls.FindName("CountryMetric")).Text!="—" && ((TextBlock)controls.FindName("PingMetric")).Text.Contains("42") &&
                   ((TextBlock)controls.FindName("QualityMetric")).Text=="75/100" && ((TextBlock)controls.FindName("TimeMetric")).Text=="00:03:51", "Incorrect session metrics.");
            var fixtureLanguage = Environment.GetCommandLineArgs();
            var expectedCountry = Array.Exists(fixtureLanguage, a => a == "--fixture-lang=ru-RU") ? "Германия" :
                Array.Exists(fixtureLanguage, a => a == "--fixture-lang=en-US") ? "Germany" : null;
            if (expectedCountry != null)
            {
                var countryText = ((TextBlock)controls.FindName("CountryMetric")).Text;
                Assert(countryText == expectedCountry, "Country not localized for the selected interface language.");
                File.AppendAllText(path, $"PASS country display in explicit UI locale: {countryText}. Synthetic Germany node.\n");
            }
            var technical=(Expander)detail.FindName("TechnicalDetails");
            Assert(!technical.IsExpanded,"Technical details must start collapsed."); technical.IsExpanded=true; technical.IsExpanded=false;
            var targetCaption=(TextBlock)detail.FindName("ServiceTargetCaption");
            Assert(targetCaption.Text==XrayUI.Helpers.Loc.GetString("PreviewConnection_ProbeActive"),"Active probe target unclear.");
            detail.ViewModel.SelectedServer=list.ViewModel.Servers.Skip(1).First(); await Task.Yield();
            Assert(targetCaption.Text.Contains("Amsterdam") && panelVm.ActiveServer==node && panelVm.IsRunning,"A preview selection switched or mislabeled the live session.");
            detail.ViewModel.SelectedServer=node; await Task.Yield();
            detail.PaintSiteSmokeSamples();
            await VerifyLiveSessionPingAsync(controls,list,detail,node,path);
            await Capture("dashboard-wide-dark.png");
            // A taller, wider viewport makes the entire service grid readable in the README
            // without altering the existing wide/compact/short layout assertions.
            var originalSize=_window.AppWindow.Size;
            var scale=canvas.XamlRoot.RasterizationScale;
            _window.AppWindow.Resize(new SizeInt32((int)Math.Ceiling(1050*scale),(int)Math.Ceiling(890*scale)));
            canvas.Width=shell.Width=1024;canvas.Height=shell.Height=820;
            await Task.Delay(350);shell.UpdateLayout();
            var siteGrid=(Grid)detail.FindName("SiteGrid");
            var siteBounds=siteGrid.TransformToVisual(canvas).TransformBounds(
                new Windows.Foundation.Rect(0,0,siteGrid.ActualWidth,siteGrid.ActualHeight));
            Assert(list.ViewModel.VisibleServers.Count==8 && ReferenceEquals(list.ViewModel.SelectedServer,node) &&
                   siteGrid.Children.Count==9 && siteBounds.Bottom<=canvas.ActualHeight+1 && siteBounds.Top>=0,
                   "README fixture must show the selected demo node and all nine site chips.");
            await VerifyDashboardIconsAsync(list, controls, path);
            await Capture("dashboard-readme.png");
            await VerifyWindowPaletteFramesAsync(_window, canvas, siteGrid, list, Capture);
            _window.AppWindow.Resize(originalSize);
            canvas.Width=shell.Width=930;canvas.Height=shell.Height=580;
            canvas.RequestedTheme=ElementTheme.Light; canvas.Background=new SolidColorBrush(Windows.UI.Color.FromArgb(255,247,247,247));
            canvas.Width=shell.Width=408; await Task.Delay(250);
            Assert(nav.Visibility==Visibility.Visible && shell.ShowsConnection && viewport.Visibility==Visibility.Collapsed, "Compact navigation missing.");
            Assert(((Border)shell.FindName("ConnectionHolder")).ActualWidth<=409, "Connection pane overflow.");
            await Capture("dashboard-compact-light.png");
            await VerifySessionDurationAsync(controls,panelVm,path);
            int priorPaneReveals=shell.PaneReveal.Starts;
            ((RadioButton)shell.FindName("ServersTab")).IsChecked=true; await Task.Delay(100);
            if(shell.PaneReveal.CanRun(viewport)) Assert(shell.PaneReveal.Starts==priorPaneReveals+1,"Compact tab reveal was not started.");
            Assert(!shell.ShowsConnection && viewport.Visibility==Visibility.Visible && ReferenceEquals(list.ViewModel.SelectedServer,node),"Compact navigation lost selection.");
            canvas.Height=shell.Height=235; await Task.Delay(150);
            shell.UpdateLayout();
            var holder=(Border)shell.FindName("ServerHolder");
            var listFrame=(Border)shell.ServerPane; var rows=(ListView)list.FindName("ServersListView");
            // Height is set on ServerHolder, not ServerListControl. The fixture/production frame
            // deliberately reserve padding around the list; assert each link of the layout chain.
            double inset=listFrame.Padding.Top+listFrame.Padding.Bottom+listFrame.BorderThickness.Top+listFrame.BorderThickness.Bottom;
            var bounds=$"short shell={shell.ActualHeight:0.##}; viewport={viewport.ViewportHeight:0.##}; extent={viewport.ExtentHeight:0.##}; scrollable={viewport.ScrollableHeight:0.##}; holder={holder.ActualHeight:0.##}; list={list.ActualHeight:0.##}; inset={inset:0.##}; row viewport={rows.ActualHeight:0.##}";
            File.AppendAllText(path,bounds+Environment.NewLine);
            Assert(Math.Abs(holder.ActualHeight-450)<1 && Math.Abs(list.ActualHeight+inset-holder.ActualHeight)<1 &&
                   viewport.ViewportHeight>0 && viewport.ViewportHeight<shell.ActualHeight &&
                   viewport.ScrollableHeight>0 && rows.ActualHeight>0 && rows.ActualHeight<=list.ActualHeight,
                   "Short server pane not scrollable or finite: "+bounds);
            viewport.ChangeView(null,viewport.ScrollableHeight,null,true);
            await Task.Delay(150);
            Assert(Math.Abs(viewport.VerticalOffset-viewport.ScrollableHeight)<1,"Cannot reach server list by scrolling: "+bounds);
            shell.ShowConnection(); await Task.Delay(150);
            Assert(shell.ShowsConnection && panelVm.IsRunning,"Navigation lost the session state.");
            await VerifyMotionSmokeAsync(canvas,controls);
            controls.SetDashboardRendering(false);
            Assert(((Grid)controls.FindName("SessionMetrics")).Visibility==Visibility.Collapsed,"Hidden connection UI still rendering metrics.");
            Assert(!controls.IsSessionTimerRunning,"Session timer kept running when hidden.");
            controls.SetDashboardRendering(true);
            Assert(controls.IsSessionTimerRunning,"Visible session timer did not resume.");
            File.AppendAllText(path,"PASS motion accessibility: app/system veto applied to rendered status and window transition; hidden session timer stopped and resumed.\n");
            File.AppendAllText(path,"PASS responsive dashboard: two panes, compact navigation, bounded virtualized list, short-height scrolling, preserved selection, 4 real-control session metrics, technical disclosure, monitor bounds and hidden timer guard. Synthetic session only; no VPN lifecycle.\n");
            async Task Capture(string filename)
            {
                var bmp=new RenderTargetBitmap();await bmp.RenderAsync(canvas); var buffer=await bmp.GetPixelsAsync();
                var pixels=new byte[buffer.Length];using(var reader=DataReader.FromBuffer(buffer))reader.ReadBytes(pixels);
                var filePath=Path.Combine(AppContext.BaseDirectory,filename); File.WriteAllBytes(filePath,[]);
                var file=await StorageFile.GetFileFromPathAsync(filePath);using var stream=await file.OpenAsync(FileAccessMode.ReadWrite);
                var encoder=await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId,stream);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied,(uint)bmp.PixelWidth,(uint)bmp.PixelHeight,96,96,pixels);await encoder.FlushAsync();
            }
        }
        catch(Exception ex){File.AppendAllText(path,"FAIL "+ex+Environment.NewLine);}
        finally {controls?.SetDashboardRendering(false);Exit();}
    }
}
#endif
