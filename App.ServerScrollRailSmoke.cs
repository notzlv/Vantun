#if ZLV_SMOKE_TEST
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using XrayUI.Models;
using XrayUI.Views;

namespace XrayUI;

public partial class App
{
    // Native ListView + ScrollViewer + native arrow UIA provider, all synthetic rows.
    // No global mouse input, Windows setting change, real profile or networking.
    private static async Task VerifyServerScrollRailAsync(Grid host,string log)
    {
        static void Check(bool ok,string detail) { if(!ok) throw new InvalidOperationException("Server scrollbar: "+detail); }
        static T? Find<T>(DependencyObject root,string name) where T:FrameworkElement
        {
            if(root is T x && x.Name==name)return x;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
                if(Find<T>(VisualTreeHelper.GetChild(root,i),name) is {} found)return found;
            return null;
        }
        using var vm=ServerListViewModel.NewPerformanceFixture();
        vm.SeedPerformanceFixture(Enumerable.Range(0,1200).Select(i=>new ServerEntry{Id=$"rail-{i}",Name=$"Demo node {i:D4}",Host="example.invalid",Port=443,Protocol="vless",LatencyMs=39}).ToArray());
        var view=new ServerListControl{ViewModel=vm}; var oldTheme=host.RequestedTheme; var oldBg=host.Background;double oldWidth=host.Width;
        host.Children.Clear();host.RowDefinitions.Clear();host.Children.Add(view);
        var list=(ListView)view.FindName("ServersListView");
        async Task Settle(){await PerfLowTurn(view);host.UpdateLayout();await Task.Delay(80);await PerfLowTurn(view);}
        async Task Frame(string filename)
        {
            var bmp=new RenderTargetBitmap();await bmp.RenderAsync(host);
            var buffer=await bmp.GetPixelsAsync();var pixels=new byte[buffer.Length];using(var reader=DataReader.FromBuffer(buffer))reader.ReadBytes(pixels);
            var path=Path.Combine(AppContext.BaseDirectory,filename);File.WriteAllBytes(path,[]);
            var file=await StorageFile.GetFileFromPathAsync(path);using var stream=await file.OpenAsync(FileAccessMode.ReadWrite);
            var encoder=await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId,stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied,(uint)bmp.PixelWidth,(uint)bmp.PixelHeight,96,96,pixels);await encoder.FlushAsync();
        }
        try
        {
            await Settle();
            var viewer=Find<ScrollViewer>(list,"ScrollViewer")??throw new InvalidOperationException("Main list viewer unavailable");
            var bar=Find<ScrollBar>(viewer,"VerticalScrollBar")??throw new InvalidOperationException("Native vertical bar unavailable");
            foreach(var (theme,width) in new[]{(ElementTheme.Dark,440d),(ElementTheme.Light,330d)})
            {
                host.RequestedTheme=theme;host.Width=width;var c=(byte)(theme==ElementTheme.Dark?32:247);
                host.Background=new SolidColorBrush(Windows.UI.Color.FromArgb(255,c,c,c));await Settle();
                Check(viewer.ComputedVerticalScrollBarVisibility==Visibility.Visible && viewer.ScrollableHeight>1000,"1200-row list not scrollable");
                var thumb=Find<Thumb>(bar,"VerticalThumb")??throw new InvalidOperationException("Missing native thumb");var ink=Find<Border>(thumb,"ThumbInk");
                var down=Find<RepeatButton>(bar,"VerticalSmallIncrease")??throw new InvalidOperationException("Missing native down button");
                var up=Find<RepeatButton>(bar,"VerticalSmallDecrease")??throw new InvalidOperationException("Missing native up button");
                Check(ReferenceEquals(bar.Style,list.Resources["ServerVerticalRailStyle"]) && bar.ActualWidth>=23.9 && thumb.ActualWidth>=23.9 &&
                    thumb.ActualHeight>=35.9 && ink is { ActualWidth: >=7.9 } && down.ActualHeight>=25.9 && up.ActualHeight>=25.9,"small or unstyled controls");
                Check(Find<FontIcon>(up,"ServerArrowUp")?.FontSize==14 && Find<FontIcon>(down,"ServerArrowDown")?.FontSize==14,"arrow glyph size");
                viewer.ChangeView(null,0,null,true);await Settle();
                var row=(ListViewItem)(list.ContainerFromIndex(0)??throw new InvalidOperationException("Row 0 missing"));
                var rowBounds=row.TransformToVisual(list).TransformBounds(new Rect(0,0,row.ActualWidth,row.ActualHeight));
                var railBounds=bar.TransformToVisual(list).TransformBounds(new Rect(0,0,bar.ActualWidth,bar.ActualHeight));
                Check(rowBounds.Right<=railBounds.Left+.5,"row overlaps the rail: "+rowBounds+" / "+railBounds);
                var peer=FrameworkElementAutomationPeer.CreatePeerForElement(down);
                Check(peer?.GetPattern(PatternInterface.Invoke) is IInvokeProvider,"native down arrow has no Invoke provider");
                ((IInvokeProvider)peer!.GetPattern(PatternInterface.Invoke)).Invoke();
                for(int n=0;n<12 && viewer.VerticalOffset<=0;n++)await Settle();
                Check(viewer.VerticalOffset>0,"native down arrow did not move the viewport");
                double afterDown=viewer.VerticalOffset;
                var upPeer=FrameworkElementAutomationPeer.CreatePeerForElement(up);
                ((IInvokeProvider)upPeer!.GetPattern(PatternInterface.Invoke)).Invoke();
                for(int n=0;n<12 && viewer.VerticalOffset>=afterDown;n++)await Settle();
                Check(viewer.VerticalOffset<afterDown,"native up arrow did not move the viewport");
                // Click the actual unused track below the thumb: the default RepeatButton
                // alignment must not shrink this transparent page target to zero pixels.
                var page=Find<RepeatButton>(bar,"VerticalLargeIncrease")??throw new InvalidOperationException("Missing native page area");
                Check(page.ActualWidth>=23.9 && page.ActualHeight>10,"track is not clickable across its width");
                var pagePeer=FrameworkElementAutomationPeer.CreatePeerForElement(page);
                ((IInvokeProvider)pagePeer!.GetPattern(PatternInterface.Invoke)).Invoke();
                for(int n=0;n<12 && viewer.VerticalOffset<=afterDown;n++)await Settle();
                Check(viewer.VerticalOffset>afterDown,"native track click did not page scroll");
                viewer.ChangeView(null,viewer.ScrollableHeight*.48,null,true);await Settle();
                Check(Math.Abs(bar.Value-viewer.VerticalOffset)<2 && bar.Value>0,"native thumb not synchronized with viewport");
                Check(list.ItemsPanelRoot is ItemsStackPanel && CountRealized(list)<40,"large list is no longer virtualized");
                await Frame(theme==ElementTheme.Dark?"scrollbar-wide-dark.png":"scrollbar-narrow-light.png");
                File.AppendAllText(log,$"PASS server rail {theme} {width}: native arrow actions scrolled, thumb={thumb.ActualWidth}x{thumb.ActualHeight}, ink={ink!.ActualWidth}, divider gap={railBounds.Left-rowBounds.Right:0.##} DIP; 1200 rows, realized={CountRealized(list)}.\n");
            }
            vm.SearchQuery="does-not-exist-in-fixture";await Settle();
            Check(viewer.ComputedVerticalScrollBarVisibility==Visibility.Collapsed,"rail should hide without overflow");
            File.AppendAllText(log,"PASS empty filter hides unused bar; no second scroll controller.\n");
        }
        finally{host.Children.Clear();host.Width=oldWidth;host.Background=oldBg;host.RequestedTheme=oldTheme;}
    }
}
#endif
