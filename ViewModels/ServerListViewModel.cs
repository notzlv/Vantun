using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using XrayUI.Helpers;
using XrayUI.Models;
using XrayUI.Services;

namespace XrayUI.ViewModels
{
    public enum ServerSortMode
    {
        Default,
        Active,
        Protocol,
        Latency,
    }

    public sealed partial class ServerListViewModel : ObservableObject, IDisposable
    {
        private const string AllChipKey            = "__all__";
        private const string UngroupedChipKey      = "__ungrouped__";
        private const string FavoritesChipKey      = "__favorites__";
        private const string SubscriptionUserAgent = "Vantun/1.0 (v2ray-compatible)";
        // Retry UA for providers that only emit a Clash/mihomo YAML config under a Clash-looking UA.
        // Mimics Clash Verge Rev (a widely-used mihomo-based client); the "clash" substring is what
        // most backends key on to serve their config — see the zero-hit retry in FetchSubscriptionNodesAsync.
        private const string ClashUserAgent        = "Vantun/1.0 (Clash-compatible)";
        // The traffic/expiry probe is best-effort and runs concurrently with the node fetch. Kept under
        // the client timeout above so a stalled Clash-UA request can't hold an otherwise-finished
        // refresh spinning — it is headers-only, so it has less to do anyway. See FetchSubscriptionNodesAsync.
        private static readonly TimeSpan SubscriptionMetaTimeout = TimeSpan.FromSeconds(8);

        private static readonly HttpClient Http = CreateSubscriptionHttpClient(allowAutoRedirect: false);

        private readonly IDialogService     _dialogs;
        private readonly SettingsService    _settings;
        private readonly LatencyProbeService _latencyProbe;
        private readonly RealLatencyProbeService _realLatencyProbe;
        private readonly SemaphoreSlim      _settingsWriteLock = new(1, 1);
        private readonly SemaphoreSlim      _serversWriteLock  = new(1, 1);
        private readonly SubscriptionRefreshBatchRunner _subscriptionRefreshRunner = new();
        private readonly HashSet<string> _refreshingSubscriptionIds = new(StringComparer.Ordinal);
        private const int MaxConcurrentProbes = 16;
        private readonly List<ServerEntry> _selectedServers = new();
        private bool _disposed;

        // ── Grouping state ────────────────────────────────────────────────────
        private bool _suppressRebuild;
        private bool _preferencesReady;
        private string? _restoreGroup;
        private LatencyCache _latency = new();

        private async Task SavePreferencesAsync()
        {
            if (!_preferencesReady || _rebuildAllInProgress) return;
            try
            {
                var settings = await _settings.LoadSettingsAsync();
                var prefs = settings.Preferences;
                var group = SelectedChip == null ? prefs.Group : ChipKey(SelectedChip);
                var sort = SortMode.ToString();
                if (prefs.Group == group && prefs.Sort == sort && prefs.SortDescending==SortDescending && prefs.Probe == LatencyTestMode
                    && prefs.SmartAutoEnabled == SmartAutoEnabled && prefs.QualityProfileIndex == QualityProfileIndex
                    && _qualityExclusions.SetEquals(prefs.QualityExcludedIds ?? [])) return;
                prefs.SmartAutoEnabled = SmartAutoEnabled;
                prefs.QualityProfileIndex = Math.Clamp(QualityProfileIndex,0,4);
                prefs.QualityExcludedIds = _qualityExclusions.OrderBy(id=>id,StringComparer.Ordinal).ToArray();
                prefs.Group = group;
                prefs.Sort = sort;
                prefs.SortDescending = SortDescending;
                prefs.Probe = LatencyTestMode;
                await _settings.SaveSettingsAsync(settings);
            }
            catch (Exception ex) { Debug.WriteLine($"List preferences save failed: {ex.Message}"); }
        }
        // True while RebuildAll is mid-flight. RebuildGroupChips recreates every chip
        // object, so re-asserting SelectedChip would
        // otherwise fire RebuildGroupedView again right before RebuildAll's own final
        // call — rebuilding the visible list twice per change, and each extra Clear()
        // bounces SelectedServer, which cancels/restarts the detail pane's latency probe.
        private bool _rebuildAllInProgress;
        private List<SubscriptionEntry> _knownSubscriptions = new();
        private bool _scheduledRefreshRunning;

        public ObservableCollection<ServerGroupChip> GroupChips { get; } = new();
        private readonly ServerRowProjection _rowProjection = new();
        private readonly ResetRangeCollection<ServerEntry> _visible = new();
        private string? _suggestionQuery;
        private IReadOnlyList<ServerEntry> _suggestionRows=Array.Empty<ServerEntry>();

        public ServerListViewModel(IDialogService dialogs, SettingsService settings, LatencyProbeService latencyProbe, RealLatencyProbeService realLatencyProbe)
        {
            _dialogs  = dialogs;
            _settings = settings;
            _latencyProbe = latencyProbe;
            _realLatencyProbe = realLatencyProbe;
            Servers = new ObservableCollection<ServerEntry>();
            SearchQuery = string.Empty;
            LatencyTestMode = "real";

            ProtocolColorStore.ColorsChanged += OnProtocolColorsChanged;
        }

        private void OnProtocolColorsChanged(object? sender, EventArgs e)
        {
            foreach (var s in Servers)
                s.RefreshProtocolColor();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _qualityRun?.Cancel();
            ProtocolColorStore.ColorsChanged -= OnProtocolColorsChanged;
            Servers.CollectionChanged -= OnServersCollectionChanged;
            foreach (var server in _selectedServers)
            {
                server.PropertyChanged -= OnSelectedItemPropertyChanged;
            }
            _settingsWriteLock.Dispose();
            _serversWriteLock.Dispose();
            _subscriptionRefreshRunner.Dispose();
        }

        private Task _persistSelectionChain = Task.CompletedTask;

        // ── Search ────────────────────────────────────────────────────────────

        private const int MaxSearchSuggestions = 20;

        // ── Persistence ───────────────────────────────────────────────────────

        public async Task LoadServersAsync()
        {
            var listTask     = _settings.LoadServersAsync();
            var settingsTask = _settings.LoadSettingsAsync();
            var latencyTask = _settings.LoadLatencyAsync();
            var qualityTask = _settings.LoadQualityAsync();
            await Task.WhenAll(listTask, settingsTask, latencyTask, qualityTask);
            _preferencesReady = false;
            var prefs = settingsTask.Result.Preferences;
            LoadQualitySettings(prefs, qualityTask.Result);
            IEnumerable<string> InventoryKeys()
            {
                var inventory = MapNodes(listTask.Result);
                foreach(var node in inventory.Values) yield return KeyFor(node,inventory);
            }
            _quality.Prune(InventoryKeys(), DateTimeOffset.UtcNow);
            _restoreGroup = prefs.Group;
            _latency = latencyTask.Result;
            LatencyTestMode = prefs.Probe;
            RestoreMeasurements(listTask.Result);
            SortDescending = prefs.SortDescending;
            SortMode = Enum.TryParse<ServerSortMode>(prefs.Sort, out var sort) ? sort : ServerSortMode.Default;
            if (_settings.ServerReadFailed)
                await _dialogs.ShowErrorAsync(Loc.GetString("StoredData_Title"), Loc.GetString("StoredData_ServerReadFailed"));

            _knownSubscriptions = settingsTask.Result.Subscriptions != null
                ? new List<SubscriptionEntry>(settingsTask.Result.Subscriptions)
                : new List<SubscriptionEntry>();

            MutateServersInBatch(() =>
            {
                foreach (var s in listTask.Result)
                    Servers.Add(s);
            });

            _preferencesReady = true;
            if (VisibleServers.Count > 0 && SelectedServer == null)
            {
                var lastId = settingsTask.Result.LastSelectedServerId;
                SelectedServer = (!string.IsNullOrEmpty(lastId)
                    ? VisibleServers.FirstOrDefault(x => string.Equals(x.Id, lastId, StringComparison.Ordinal))
                    : null)
                    ?? VisibleServers[0];
            }
            ServersChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Raised after the list is loaded from or saved to servers.json.</summary>
        public event EventHandler? ServersChanged;

        // Serializes servers.json writers the way _settingsWriteLock already does for settings.json.
        // SaveServersAsync snapshots and serializes synchronously, then awaits a temp-write + atomic
        // File.Replace; two overlapping saves therefore commit in whatever order their writes happen
        // to finish, and an older snapshot landing last rolls the file back over the newer one. The
        // wait resumes on the UI thread, so the snapshot is taken by whichever writer holds the lock —
        // the last commit is always the newest list. Update all made this routine rather than rare.
        private async Task SaveAsync()
        {
            await _serversWriteLock.WaitAsync();
            try
            {
                await _settings.SaveServersAsync(Servers);
            }
            finally
            {
                _serversWriteLock.Release();
            }
            ServersChanged?.Invoke(this, EventArgs.Empty);
        }

        private bool _latencySortRefreshPending;
    }
}
