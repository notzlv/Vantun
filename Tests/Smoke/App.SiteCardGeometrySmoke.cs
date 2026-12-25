#if ZLV_SMOKE_TEST
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using XrayUI.Controls;
using XrayUI.Views;

namespace XrayUI;

public partial class App
{
    // Measure rendered buttons (not just the outer Grid or UserControl). Synthetic nine-site fixture.
    private static async Task VerifyServiceCardGeometryAsync(ServerDetailControl view, Grid host, string log)
    {
        var site=(Grid)view.FindName("SiteGrid");
        var chips=site.Children.OfType<SiteStatusChip>().ToArray();
        if(chips.Length!=9) throw new InvalidOperationException("Expected the complete sample service grid.");
        var metrics=chips.Select(c=>(TextBlock)c.FindName("Metric")).ToArray();
        var oldWidth=host.Width;var oldTheme=host.RequestedTheme;var oldBackground=host.Background;
        var sizes=metrics.Select(m=>m.FontSize).ToArray();
        var sample=metrics.Select(m=>m.Text).ToArray();
        async Task Frame(double width,int columns,bool large,string suffix)
        {
            host.Width=width;host.RequestedTheme=suffix=="two"?ElementTheme.Light:ElementTheme.Dark;
            host.Background=new Microsoft.UI.Xaml.Media.SolidColorBrush(host.RequestedTheme==ElementTheme.Light
                ? Windows.UI.Color.FromArgb(255,247,247,247) : Windows.UI.Color.FromArgb(255,32,32,32));
            for(int i=0;i<metrics.Length;i++) metrics[i].FontSize=large?19:sizes[i];
            // Force real reflow at the current language, wait for SizeChanged + arrange.
            for(int pass=0;pass<3;pass++){ await Task.Delay(50);host.UpdateLayout(); }
            if(site.ColumnDefinitions.Count!=columns) throw new InvalidOperationException($"Host {width}, grid {site.ActualWidth}, expected {columns} columns, got {site.ColumnDefinitions.Count}.");
            var lowest=double.PositiveInfinity;var highest=0d;
            foreach(var group in chips.GroupBy(c=>Grid.GetRow(c)))
            {
                Rect? first=null;
                foreach(var c in group)
                {
                    var b=(Button)c.FindName("Plate");var m=(TextBlock)c.FindName("Metric");
                    var rc=b.TransformToVisual(site).TransformBounds(new Rect(0,0,b.ActualWidth,b.ActualHeight));
                    if(rc.Width<30 || rc.Height<43 || !b.IsTabStop || !b.UseSystemFocusVisuals ||
                       m.TextWrapping!=TextWrapping.Wrap || m.IsTextTrimmed || m.ActualHeight+1<m.DesiredSize.Height ||
                       string.IsNullOrEmpty(AutomationProperties.GetHelpText(b)) || ToolTipService.GetToolTip(b)==null)
                        throw new InvalidOperationException($"Card content/help clipped or absent at {width}.");
                    lowest=Math.Min(lowest,rc.Height);highest=Math.Max(highest,rc.Height);
                    if(first is { } a && (Math.Abs(a.Top-rc.Top)>.75 || Math.Abs(a.Bottom-rc.Bottom)>.75))
                        throw new InvalidOperationException($"Visible row surfaces disagree at {width}: {a} vs {rc}.");
                    first=rc;
                }
            }
            if(!large && Math.Abs(highest-lowest)>.75) throw new InvalidOperationException("Ordinary demo cards have unequal heights across rows.");
            if(!sample.SequenceEqual(metrics.Select(m=>m.Text))) throw new InvalidOperationException("Responsive layout changed a result or removed the elapsed time.");
            if(large && metrics.Skip(1).Max(m=>m.ActualHeight) < metrics.Min(m=>m.ActualHeight)*1.5)
                throw new InvalidOperationException("The enlarged-text case did not actually wrap any labels.");
            // Keep the real backdrop behind translucent WinUI brushes; a bare transparent
            // panel would render white glyphs on white in viewers that default to white.
            var bitmap=new RenderTargetBitmap();await bitmap.RenderAsync(host);
            var area=site.TransformToVisual(host).TransformBounds(new Rect(0,0,site.ActualWidth,site.ActualHeight));
            double sx=bitmap.PixelWidth/host.ActualWidth,sy=bitmap.PixelHeight/host.ActualHeight;
            int x=Math.Clamp((int)Math.Floor(area.X*sx),0,bitmap.PixelWidth-1);
            int y=Math.Clamp((int)Math.Floor(area.Y*sy),0,bitmap.PixelHeight-1);
            int right=Math.Clamp((int)Math.Ceiling(area.Right*sx),x+1,bitmap.PixelWidth);
            int bottom=Math.Clamp((int)Math.Ceiling(area.Bottom*sy),y+1,bitmap.PixelHeight);
            var buffer=await bitmap.GetPixelsAsync();var pixels=new byte[buffer.Length];
            using(var reader=DataReader.FromBuffer(buffer))reader.ReadBytes(pixels);
            string path=Path.Combine(AppContext.BaseDirectory,"site-geometry-"+suffix+".png");
            File.WriteAllBytes(path,Array.Empty<byte>());var f=await StorageFile.GetFileFromPathAsync(path);
            using(var stream=await f.OpenAsync(FileAccessMode.ReadWrite))
            {
                var encoder=await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId,stream);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied,(uint)bitmap.PixelWidth,(uint)bitmap.PixelHeight,96,96,pixels);
                encoder.BitmapTransform.Bounds=new BitmapBounds{X=(uint)x,Y=(uint)y,Width=(uint)(right-x),Height=(uint)(bottom-y)};
                await encoder.FlushAsync();
            }
            File.AppendAllText(log,$"PASS service card geometry {suffix}: width {width}; {columns} column(s), 9 real button bounds, row tops/bottoms aligned, heights across rows {lowest:F1}..{highest:F1} DIP; metric heights {metrics.Min(m=>m.ActualHeight):F1}..{metrics.Max(m=>m.ActualHeight):F1}. No clipped text or lost help.\n");
        }
        try
        {
            await Frame(560,3,false,"three");
            await Frame(460,2,false,"two");
            await Frame(300,1,false,"one");
            await Frame(560,3,true,"wrapped");
        }
        finally
        {
            for(int i=0;i<metrics.Length;i++)metrics[i].FontSize=sizes[i];
            host.Width=oldWidth;host.RequestedTheme=oldTheme;host.Background=oldBackground;host.UpdateLayout();
        }
    }
}
#endif
