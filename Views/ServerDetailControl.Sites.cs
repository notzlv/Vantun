using System;
using System.Collections.Specialized;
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
    private bool _siteLoaded, _siteRefreshQueued, _siteSelectionInitialized;
    private string? _siteSelectionKey;
    private ServerEntry? _siteEntryHop, _siteExitHop;
    private INotifyCollectionChanged? _siteNodes;
    private XrayUI.Controls.SiteStatusChip[] _siteChips = [];
    private SiteTarget[] _siteTargets = [];
    private ClientPreferences _sitePrefs = new();
    private int _siteLoadVersion;
    private bool _sitePrefsReady;

    public static ImageSource? Flag(string name) => CountryFlag.Code(name) is string code
        ? new BitmapImage(new Uri("ms-appx:///Assets/Flags/"+code+".png")) : null;
    public static Visibility FlagVisibility(string name) => CountryFlag.Code(name) == null ? Visibility.Collapsed : Visibility.Visible;
    public static string DisplayName(string name) => CountryFlag.Display(name);

    private void InitSites()
    {
        ApplySiteTargets(SiteCatalog.Defaults);
        // Reflow when the detail pane narrows rather than clipping the brand, name or status.
        LayoutSites(SiteGrid.ActualWidth);
        SiteGrid.SizeChanged += (_, e) => LayoutSites(e.NewSize.Width);
        Loaded += (_,_) =>
        {
            _siteLoaded = true;
            _sitePrefsReady = false; CheckSites.IsEnabled = EditSiteCatalog.IsEnabled = false;
            ViewModel.PropertyChanged += SiteSelectionChanged;
            SyncSiteSelection();
            _ = LoadSiteCatalogAsync();
        };
        Unloaded += (_,_) =>
        {
            _siteLoaded = false; ++_siteLoadVersion;
            ViewModel.PropertyChanged -= SiteSelectionChanged;
            WatchSiteHops(null, null, null);
            _siteRun?.Cancel();
        };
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
        if (string.IsNullOrEmpty(args.PropertyName) || args.PropertyName is nameof(ViewModel.SelectedServer)
            or nameof(ViewModel.SelectedShareLink))
            QueueSiteSelection();
    }

    // Rebuilding the sorted/filtered ListView can synchronously select null then restore
    // the same row. Resolve the final selection after the binding notifications settle.
    private void QueueSiteSelection()
    {
        if (!_siteLoaded || _siteRefreshQueued) return;
        _siteRefreshQueued = true;
        if (!DispatcherQueue.TryEnqueue(() =>
        {
            _siteRefreshQueued = false;
            if (_siteLoaded) SyncSiteSelection();
        })) _siteRefreshQueued = false;
    }

    private void SiteHopChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(ServerEntry.LatencyMs) or nameof(ServerEntry.LatencyText)
            or nameof(ServerEntry.HasLatency) or nameof(ServerEntry.IsCachedLatency) or nameof(ServerEntry.IsTestingLatency)
            or nameof(ServerEntry.IsActive) or nameof(ServerEntry.IsFavorite) or nameof(ServerEntry.Name)) return;
        QueueSiteSelection();
    }

    private void SiteNodesChanged(object? sender, NotifyCollectionChangedEventArgs args) => QueueSiteSelection();

    private void WatchSiteHops(ServerEntry? entry, ServerEntry? exit, INotifyCollectionChanged? nodes)
    {
        if (ReferenceEquals(_siteEntryHop, entry) && ReferenceEquals(_siteExitHop, exit) && ReferenceEquals(_siteNodes, nodes)) return;
        if (_siteEntryHop != null) _siteEntryHop.PropertyChanged -= SiteHopChanged;
        if (_siteExitHop != null && !ReferenceEquals(_siteEntryHop,_siteExitHop)) _siteExitHop.PropertyChanged -= SiteHopChanged;
        if (_siteNodes != null) _siteNodes.CollectionChanged -= SiteNodesChanged;
        (_siteEntryHop,_siteExitHop,_siteNodes) = (entry,exit,nodes);
        if (entry != null) entry.PropertyChanged += SiteHopChanged;
        if (exit != null && !ReferenceEquals(entry,exit)) exit.PropertyChanged += SiteHopChanged;
        if (nodes != null) nodes.CollectionChanged += SiteNodesChanged;
    }

    private void SyncSiteSelection()
    {
        var node = ViewModel.SelectedServer;
        ServerEntry? entry = null, exit = null;
        INotifyCollectionChanged? collection = null;
        if (node is { IsChain: true })
        {
            var candidates = ViewModel.GetAllServers();
            entry = candidates.FirstOrDefault(s => s.Id == node.ChainEntryServerId);
            exit = candidates.FirstOrDefault(s => s.Id == node.ChainExitServerId);
            collection = candidates as INotifyCollectionChanged;
        }
        WatchSiteHops(entry, exit, collection);
        var key = SiteSelectionIdentity.Capture(node, entry, exit, AppJsonSerializerContext.Default.ServerEntry);
        if (_siteSelectionInitialized && _siteSelectionKey == key) return;
        _siteSelectionInitialized = true;
        _siteSelectionKey = key;
        ResetSites();
    }

    private void ResetSites()
    {
        _siteRun?.Cancel();
        _siteRun = null;
        CheckSites.IsEnabled = _sitePrefsReady && _siteTargets.Length > 0 && ViewModel.SelectedServer != null;
        CheckSites.Content = Loc.GetString("Sites_Run");
        SiteSummary.Text = Loc.GetString(_siteTargets.Length==0 ? "Sites_Empty" : "Sites_Help");
        for(int i=0;i<_siteChips.Length;i++) Paint(i,null);
    }

    private void Paint(int i, SiteResult? result) => _siteChips[i].Paint(result);

#if ZLV_SMOKE_TEST
    // Deterministic preview for the isolated UI smoke test. Never probes or changes a real connection.
    internal void PaintSiteSmokeSamples()
    {
        foreach (var (target, i) in _siteTargets.Select((t, i) => (t, i)))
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
        SyncSiteSelection();
        if (_siteRun != null) { _siteRun.Cancel(); return; }
        if (!_sitePrefsReady || _siteTargets.Length==0 || ViewModel.SelectedServer is not ServerEntry node) return;
        ResetSites();
        using var source = new CancellationTokenSource();
        _siteRun = source;
        var ct = source.Token;
        CheckSites.Content = L.Dialog_Cancel;
        SiteSummary.Text = L.ServerDetail_Testing;
        var queue = DispatcherQueue;
        var targets=_siteTargets;
        var results = new SiteResult?[targets.Length];
        try
        {
            await ViewModel.NodeProbe.WithNodeAsync(node, ViewModel.GetAllServers().ToArray(),
                port => SiteChecks.RunAsync(port,targets,(index,status) =>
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
