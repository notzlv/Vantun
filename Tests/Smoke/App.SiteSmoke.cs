#if ZLV_SMOKE_TEST
using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using XrayUI.Models;
using XrayUI.Views;

namespace XrayUI;

public partial class App
{
    private static bool IsSiteCardSmoke => Array.Exists(Environment.GetCommandLineArgs(), a => a is "--test-sites" or "--test-controls" or "--test-dashboard");

    private async Task RunSiteCardSmokeAsync()
    {
        if (Array.Exists(Environment.GetCommandLineArgs(), a => a == "--test-dashboard")) { await RunDashboardSmokeAsync(); return; }
        if (Array.Exists(Environment.GetCommandLineArgs(), a => a == "--test-controls")) { await RunListControlsSmokeAsync(); return; }
        var output = AppContext.BaseDirectory;
        var log = Path.Combine(output, "site-card-smoke.log");
        try
        {
            var sample = new ServerDetailViewModel(null!, null!)
            {
                SelectedServer = new ServerEntry { Name = "Germany - UI test", Host = "example.invalid", Port = 443, Protocol = "vless" }
            };
            var view = new ServerDetailControl { ViewModel = sample, IsHitTestVisible = false };
            var host = new Grid { Width = 520, Height = 820, RequestedTheme = ElementTheme.Dark,
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255,32,32,32)) };
            host.Children.Add(view);
            _window = new Window { Title = "Vantun isolated site card smoke", Content = host };
            var loaded = new TaskCompletionSource();
            view.Loaded += (_, _) => loaded.TrySetResult();
            _window.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(-32000,-32000,540,860));
            _window.Activate();
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await view.VerifyProbeLabelBindingsAsync();
            File.AppendAllText(log, "PASS details label and help: GET, HEAD, TCP, ICMP, unknown fallback. No network requests.\n");
            await VerifySiteStateSmokeAsync(view, sample, log);
            await view.VerifySiteCatalogSmokeAsync(log);
            await VerifyConnectionHeadingSmokeAsync(host, log);
            view.PaintSiteSmokeSamples();
            async Task Capture(string filename, ElementTheme theme, double width)
            {
                host.RequestedTheme = theme;
                host.Width = width;
                host.Background = new SolidColorBrush(theme == ElementTheme.Dark
                    ? Windows.UI.Color.FromArgb(255,32,32,32) : Windows.UI.Color.FromArgb(255,247,247,247));
                await Task.Delay(750);
                var site = (FrameworkElement)view.FindName("SiteGrid");
                if (site.ActualWidth <= 0 || site.ActualHeight <= 0) throw new InvalidOperationException("Site grid not laid out");
                var bitmap = new RenderTargetBitmap();
                await bitmap.RenderAsync(host);
                var buffer = await bitmap.GetPixelsAsync();
                var pixels = new byte[buffer.Length];
                using (var reader = DataReader.FromBuffer(buffer)) reader.ReadBytes(pixels);
                string path = Path.Combine(output,filename);
                File.WriteAllBytes(path, Array.Empty<byte>());
                var file = await StorageFile.GetFileFromPathAsync(path);
                using var stream = await file.OpenAsync(FileAccessMode.ReadWrite);
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                    (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels);
                await encoder.FlushAsync();
                File.AppendAllText(log, $"PASS {filename}: {bitmap.PixelWidth}x{bitmap.PixelHeight}; site grid {site.ActualWidth:0}x{site.ActualHeight:0}\n");
            }
            await VerifyServiceCardGeometryAsync(view,host,log);
            await Capture("site-dark.png", ElementTheme.Dark, 520);
            await Capture("site-light.png", ElementTheme.Light, 520);
            await Capture("site-narrow.png", ElementTheme.Dark, 300);
        }
        catch (Exception ex) { File.AppendAllText(log, "FAIL " + ex + Environment.NewLine); }
        finally { Exit(); }
    }
}
#endif