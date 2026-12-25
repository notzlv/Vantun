#if ZLV_SMOKE_TEST
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using XrayUI.Views;

namespace XrayUI;

public partial class App
{
    // Tests the real template/filter rather than assuming a non-null Geometry is legible.
    private static async Task VerifyDashboardIconsAsync(ServerListControl list, ControlPanelControl controls, string log)
    {
        foreach (var (owner, name) in new (FrameworkElement, string)[]
        {
            (list, "RefreshGlyphViewport"), (list, "SortGlyphViewport"), (controls, "SettingsGlyphViewport")
        })
        {
            if (owner.FindName(name) is not Viewbox { Child: PathIcon icon } box || icon.Data == null ||
                icon.ActualWidth != 20 || icon.ActualHeight != 20 || box.ActualWidth < 17 || box.ActualHeight < 17)
                throw new InvalidOperationException("Fluent artboard or visible icon is clipped: " + name);

            // Without a scaling viewport the formerly clipped refresh/gear retained ink only on one side.
            var bmp = new RenderTargetBitmap();
            await bmp.RenderAsync(box, 80, 80);
            var buffer = await bmp.GetPixelsAsync();
            var px = new byte[buffer.Length];
            using (var reader = DataReader.FromBuffer(buffer)) reader.ReadBytes(px);
            int[] quadrants = new int[4];
            for (int y=0; y<bmp.PixelHeight; y++)
            for (int x=0; x<bmp.PixelWidth; x++)
                if (px[(y*bmp.PixelWidth+x)*4+3] >= 32)
                    quadrants[(x < bmp.PixelWidth/2 ? 0 : 1) + (y < bmp.PixelHeight/2 ? 0 : 2)]++;
            if (quadrants.Min() < 5)
                throw new InvalidOperationException("Empty quadrant of rendered icon: " + name + " " + string.Join(",", quadrants));
            File.AppendAllText(log, $"PASS {name}: live {box.ActualWidth} DIP viewport; rendered quadrant coverage {string.Join(",", quadrants)}.\n");
        }
        // Native styling must make an unavailable action visibly different without affecting another action.
        var button=(Button)controls.FindName("PersonalizeButton");
        async Task<byte[]> Frame()
        {
            await Task.Delay(180);
            var bmp=new RenderTargetBitmap();await bmp.RenderAsync(button);
            var buffer=await bmp.GetPixelsAsync();var pixels=new byte[buffer.Length];
            using(var reader=DataReader.FromBuffer(buffer)) reader.ReadBytes(pixels);return pixels;
        }
        var original=button.ReadLocalValue(Control.IsEnabledProperty);
        try
        {
            byte[] enabled=await Frame();
            button.IsEnabled=false;
            byte[] disabled=await Frame();
            if(enabled.Length==0 || enabled.SequenceEqual(disabled))
                throw new InvalidOperationException("Native enabled/disabled glyph rendering is indistinguishable.");
        }
        finally
        {
            if(ReferenceEquals(original,DependencyProperty.UnsetValue)) button.ClearValue(Control.IsEnabledProperty);
            else if(original is bool value) button.IsEnabled=value;
        }
        File.AppendAllText(log,"PASS settings action: enabled and disabled render differently; native state restored.\n");

        var dir=Path.Combine(AppContext.BaseDirectory,"Assets","SiteIcons");
        var assets=Directory.GetFiles(dir,"*.svg").OrderBy(p=>p,StringComparer.Ordinal).ToArray();
        if(assets.Length!=48) throw new InvalidOperationException("Expected 24 matched service logo pairs.");
        double lowest=double.MaxValue;
        foreach(var asset in assets)
        {
            bool dark=asset.EndsWith("-dark.svg",StringComparison.OrdinalIgnoreCase);
            var name=Path.GetFileNameWithoutExtension(asset);
            if(!dark && !File.Exists(Path.Combine(dir,name+"-dark.svg"))) throw new InvalidOperationException("Missing dark logo: "+name);
            var path=XDocument.Load(asset).Descendants().Single(e=>e.Name.LocalName=="path");
            var rgb=(string?)path.Attribute("fill") ?? throw new InvalidOperationException("Service color missing: "+name);
            double a=IconLuma(rgb), b=IconLuma(dark?"#15181D":"#FAFBFC");
            double ratio=(Math.Max(a,b)+0.05)/(Math.Min(a,b)+0.05);
            if(ratio<5.5) throw new InvalidOperationException($"Contrast {ratio:0.00}:1 for {name}");
            lowest=Math.Min(lowest,ratio);
        }
        File.AppendAllText(log,$"PASS {assets.Length} packaged brand variants; minimum ink/matte contrast {lowest:0.00}:1.\n");
    }
    private static double IconLuma(string hex)
    {
        double Channel(int offset)
        {
            double c=Convert.ToByte(hex.Substring(offset,2),16)/255.0;
            return c<=0.04045?c/12.92:Math.Pow((c+0.055)/1.055,2.4);
        }
        return 0.2126*Channel(1)+0.7152*Channel(3)+0.0722*Channel(5);
    }
}
#endif
