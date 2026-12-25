#if ZLV_SMOKE_TEST
using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using XrayUI.Views;

namespace XrayUI;

public partial class App
{
    private async Task RunListControlsSmokeAsync()
    {
        var output = AppContext.BaseDirectory;
        var log = Path.Combine(output, "list-controls-smoke.log");
        try
        {
            var toolbar = await ServerListControl.CreateToolbarSmokeAsync();
            var ping = new PingMethodPicker { IsHitTestVisible = false };
            var host = new Grid { Width = 440, Height = 640, RequestedTheme = ElementTheme.Dark,
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255,32,32,32)), Padding = new Thickness(12) };
            host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1,GridUnitType.Star) });
            host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            host.RowSpacing = 16;
            host.Children.Add(toolbar);
            host.Children.Add(ping);
            Grid.SetRow(ping,1);
            var loaded = new TaskCompletionSource();
            host.Loaded += (_, _) => loaded.TrySetResult();
            _window = new Window { Title = "Vantun isolated controls smoke", Content = host };
            _window.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(-32000,-32000,490,700));
            _window.Activate();
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Task.Delay(250);
            await ExerciseHoverLiftAsync(toolbar,log);
            if (!ping.ExercisePicker()) throw new InvalidOperationException("Ping method picker failed to change modes");
            File.AppendAllText(log,"PASS picker GET/HEAD/TCP/ICMP and selection explanation; synthetic toolbar command selection and busy guard passed.\n");
            async Task Capture(string filename, ElementTheme theme, double width)
            {
                host.RequestedTheme = theme;
                host.Width = width;
                host.Background = new SolidColorBrush(theme == ElementTheme.Dark
                    ? Windows.UI.Color.FromArgb(255,32,32,32) : Windows.UI.Color.FromArgb(255,247,247,247));
                await Task.Delay(750);
                var bar = (FrameworkElement)toolbar.FindName("MainToolbar");
                if (bar.ActualWidth <= 0 || bar.ActualHeight <= 0) throw new InvalidOperationException("Toolbar not laid out");
                var bitmap = new RenderTargetBitmap();
                await bitmap.RenderAsync(host);
                var buffer = await bitmap.GetPixelsAsync();
                var pixels = new byte[buffer.Length];
                using (var reader = DataReader.FromBuffer(buffer)) reader.ReadBytes(pixels);
                string path = Path.Combine(output, filename);
                File.WriteAllBytes(path, Array.Empty<byte>());
                var file = await StorageFile.GetFileFromPathAsync(path);
                using var stream = await file.OpenAsync(FileAccessMode.ReadWrite);
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                    (uint)bitmap.PixelWidth, (uint)bitmap.PixelHeight, 96, 96, pixels);
                await encoder.FlushAsync();
                File.AppendAllText(log, $"PASS {filename}: {bitmap.PixelWidth}x{bitmap.PixelHeight}; toolbar {bar.ActualWidth:0}x{bar.ActualHeight:0}\n");
            }
            await ServerListViewModel.ExerciseSmartSelectionSmokeAsync();
            File.AppendAllText(log, "PASS smart selection orchestration with synthetic probes.\n");
            toolbar.ExercisePreviewScopes();
            File.AppendAllText(log,"PASS preview list: scoped search, Favorites, subscription management and no implicit VPN switch.\n");
            await toolbar.ExerciseQualityPanelAsync();
            File.AppendAllText(log, "PASS smart selection controls: five localized profiles, explicit opt-in, per-node exclusion/include, explicit manual target used exactly once, and real command bindings; synthetic profile only.\n");
            await Capture("quality-dark.png", ElementTheme.Dark, 440);
            await Capture("quality-light.png", ElementTheme.Light, 440);
            await Capture("quality-narrow.png", ElementTheme.Dark, 236);
            toolbar.CloseQualityPanelSmoke();
            await Capture("toolbar-dark.png", ElementTheme.Dark, 440);
            await Capture("toolbar-light.png", ElementTheme.Light, 440);
            await Capture("toolbar-narrow.png", ElementTheme.Dark, 236);
            host.Width=440;
            await VerifySettingsModeSmokeAsync(host, log);
            // Separate native scrollbar verification before collection-anchor verification.
            await VerifyServerScrollRailAsync(host, log);
            await VerifyVisibleListSmokeAsync(host, log);
        }
        catch (Exception ex) { File.AppendAllText(log,"FAIL " + ex + Environment.NewLine); }
        finally { Exit(); }
    }
}
#endif