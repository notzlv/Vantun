using System;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using XrayUI.Helpers;
using XrayUI.Models;
using XrayUI.Services;

namespace XrayUI.Views;

public sealed partial class ServerDetailControl
{
    private CancellationTokenSource? _siteRun;
    private readonly XrayUI.Controls.SiteStatusChip[] _siteChips = new XrayUI.Controls.SiteStatusChip[SiteChecks.Targets.Length];

    public static ImageSource? Flag(string name) => CountryFlag.Code(name) is string code
        ? new BitmapImage(new Uri("ms-appx:///Assets/Flags/"+code+".png")) : null;
    public static Visibility FlagVisibility(string name) => CountryFlag.Code(name) == null ? Visibility.Collapsed : Visibility.Visible;
    public static string DisplayName(string name) => CountryFlag.Display(name);

    private void InitSites()
    {
        for (int i = 0; i < SiteChecks.Targets.Length; i++)
        {
            var chip = new XrayUI.Controls.SiteStatusChip();
            chip.Configure(SiteChecks.Targets[i].Name);
            _siteChips[i] = chip;
            SiteGrid.Children.Add(chip);
        }

        // Reflow when the detail pane narrows rather than clipping the brand, name or status.
        LayoutSites(SiteGrid.ActualWidth);
        SiteGrid.SizeChanged += (_, e) => LayoutSites(e.NewSize.Width);
        Loaded += (_,_) => { ViewModel.PropertyChanged += SiteSelectionChanged; ResetSites(); };
        Unloaded += (_,_) => { ViewModel.PropertyChanged -= SiteSelectionChanged; _siteRun?.Cancel(); };
    }

    private void LayoutSites(double width)
    {
        var columns = width >= 515 ? 3 : width >= 334 ? 2 : 1;
        if (SiteGrid.ColumnDefinitions.Count == columns) return;
        SiteGrid.ColumnDefinitions.Clear();
        SiteGrid.RowDefinitions.Clear();
        for (int col = 0; col < columns; col++)
            SiteGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < SiteGrid.Children.Count; i++)
        {
            if (i % columns == 0)
                SiteGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow((FrameworkElement)SiteGrid.Children[i], i / columns);
            Grid.SetColumn((FrameworkElement)SiteGrid.Children[i], i % columns);
        }
    }

    private void SiteSelectionChanged(object? sender, PropertyChangedEventArgs args)
    {
        if(args.PropertyName==nameof(ViewModel.SelectedServer) || args.PropertyName==nameof(ViewModel.SelectedHost))
            ResetSites();
    }

    private void ResetSites()
    {
        _siteRun?.Cancel();
        _siteRun = null;
        CheckSites.IsEnabled = ViewModel.SelectedServer != null;
        CheckSites.Content = Loc.GetString("Sites_Run");
        SiteSummary.Text = Loc.GetString("Sites_Help");
        for(int i=0;i<_siteChips.Length;i++) Paint(i,null);
    }

    private void Paint(int i, SiteResult? result) => _siteChips[i].Paint(result);

#if ZLV_SMOKE_TEST
    // Deterministic preview for the isolated UI smoke test. Never probes or changes a real connection.
    internal void PaintSiteSmokeSamples()
    {
        foreach (var (target, i) in SiteChecks.Targets.Select((t, i) => (t, i)))
        {
            SiteResult? sample = target.Name switch
            {
                "Google" => null,
                "YouTube" => new SiteResult(200, SiteState.Available, 38),
                "ChatGPT" => new SiteResult(403, SiteState.Restricted, 76, BrowserChallenge: true),
                "Claude" => new SiteResult(200, SiteState.Available, 64),
                "Discord" => new SiteResult(0, SiteState.Failed, 8000, CheckState.Timeout),
                "GitHub" => new SiteResult(200, SiteState.Available, 51),
                "Gemini" => new SiteResult(200, SiteState.Unclear, 82, Evidence: SiteEvidence.GeminiShell),
                "Telegram" => new SiteResult(302, SiteState.Redirect, 49),
                _ => new SiteResult(200, SiteState.Available, 58)
            };
            Paint(i, sample);
        }
    }
#endif

    private async void CheckSites_Click(object sender,RoutedEventArgs args)
    {
        if (_siteRun != null) { _siteRun.Cancel(); return; }
        if (ViewModel.SelectedServer is not ServerEntry node) return;
        ResetSites();
        using var source = new CancellationTokenSource();
        _siteRun = source;
        var ct = source.Token;
        CheckSites.Content = L.Dialog_Cancel;
        SiteSummary.Text = L.ServerDetail_Testing;
        var queue = DispatcherQueue;
        var results = new SiteResult?[SiteChecks.Targets.Length];
        try
        {
            await ViewModel.NodeProbe.WithNodeAsync(node, ViewModel.GetAllServers().ToArray(),
                port => SiteChecks.RunAsync(port,(index,status) =>
                {
                    results[index] = status;
                    queue.TryEnqueue(() => { if (_siteRun == source && !ct.IsCancellationRequested) Paint(index,status); });
                },ct),ct);
            if (_siteRun != source) return;
            ct.ThrowIfCancellationRequested();
            for(int i=0;i<results.Length;i++) Paint(i,results[i]);
            SiteSummary.Text = results.Any(x => !x.HasValue) ? Loc.GetString("Check_Core") :
                Loc.Format("Sites_Result",results.Count(x => x?.State == SiteState.Available),results.Length,DateTime.Now.ToString("HH:mm"));
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested) { if (_siteRun == source) ResetSites(); }
        catch { if (_siteRun == source) SiteSummary.Text = L.ServerDetail_Failed; }
        finally
        {
            if (_siteRun == source) { _siteRun = null; CheckSites.Content = Loc.GetString("Sites_Run"); }
        }
    }
}
