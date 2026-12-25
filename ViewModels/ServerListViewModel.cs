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

        // Localized labels — looked up lazily so language changes apply at startup.
        private static string AllChipName     => L.ServerList_AllServers;
        private static string UngroupedName   => L.ServerList_Ungrouped;
        private static string FavoritesName   => L.ServerList_Favorites;
        private static string UnnamedSubLabel => L.ServerList_UnnamedSub;
        private static string OrphanSubLabel  => L.ServerList_OrphanSub;

        // What a subscription is called in the UI. Shared by the filter chips and the detail
        // pane's group row so the two can't drift apart on the unnamed-subscription fallback.
        private static string SubscriptionLabel(SubscriptionEntry sub)
            => string.IsNullOrWhiteSpace(sub.Name) ? UnnamedSubLabel : sub.Name;

        private static readonly HttpClient Http = CreateSubscriptionHttpClient(allowAutoRedirect: false);
        // All redirects are checked explicitly and HWID is attached per request only.

        private static HttpClient CreateSubscriptionHttpClient(bool allowAutoRedirect = true)
        {
            // Covers the whole operation (connect + TLS + body read), not just the response headers.
            // A subscription body is small enough that anything which will succeed lands well inside
            // this; past it we would only be delaying the same error, and Update all multiplies the
            // wait by ceil(count / MaxConcurrentRefresh).
            var client = new HttpClient(new HttpClientHandler
            {
                Proxy = new RunningCoreOrSystemProxy(),
                UseProxy = true,
                AllowAutoRedirect = allowAutoRedirect,
            })
            { Timeout = TimeSpan.FromSeconds(10) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd(SubscriptionUserAgent);
            return client;
        }

        /// <summary>Set by MainViewModel: the local proxy URL while the core is running, null
        /// otherwise. Static because the shared <see cref="Http"/> client is; wired once at
        /// composition time.</summary>
        internal static Func<string?>? GetLocalProxyUrl { get; set; }

        /// <summary>
        /// Routes subscription fetches through the running core's local proxy inbound instead of
        /// trusting the Windows proxy settings. IsProxyRunning only says the core is up: in manual
        /// mode the system proxy stays untouched, so a default HttpClient would fetch DIRECT, fail
        /// on proxy-only links, and — because a failed attempt advances the schedule anchor — burn
        /// the whole interval silently. GetProxy is consulted per request, so start/stop and port
        /// edits are picked up without rebuilding the client. With the core stopped or no local
        /// proxy inbound, this falls back to the system default.
        /// </summary>
        private sealed class RunningCoreOrSystemProxy : IWebProxy
        {
            public ICredentials? Credentials { get; set; }

            public Uri? GetProxy(Uri destination) =>
                GetLocalProxyUrl?.Invoke() is { } proxyUrl
                    ? new Uri(proxyUrl)
                    : HttpClient.DefaultProxy.GetProxy(destination);

            public bool IsBypassed(Uri host) =>
                GetLocalProxyUrl?.Invoke() is null && HttpClient.DefaultProxy.IsBypassed(host);
        }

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

        private void RestoreMeasurements(IEnumerable<ServerEntry> servers)
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var server in servers)
            {
                var ms = _latency.Read(server.Id, LatencyTestMode, now);
                server.IsCachedLatency = ms.HasValue;
                server.LatencyMs = ms;
            }
        }

        private Task SaveMeasurementsAsync() =>
            Task.WhenAll(_settings.SaveLatencyAsync(_latency.Snapshot(Servers, DateTimeOffset.UtcNow)), SaveQualityAsync());
        // True while RebuildAll is mid-flight. RebuildGroupChips recreates every chip
        // object, so re-asserting SelectedChip would
        // otherwise fire RebuildGroupedView again right before RebuildAll's own final
        // call — rebuilding the visible list twice per change, and each extra Clear()
        // bounces SelectedServer, which cancels/restarts the detail pane's latency probe.
        private bool _rebuildAllInProgress;
        private List<SubscriptionEntry> _knownSubscriptions = new();
        private bool _scheduledRefreshRunning;

        public ObservableCollection<ServerGroupChip> GroupChips { get; } = new();
        private readonly ResetRangeCollection<ServerEntry> _visible = new();
        public ObservableCollection<ServerEntry> VisibleServers => _visible;
        internal bool IsResettingVisible { get; private set; }
        internal event Action? VisibleResetStarting;
        internal event Action<IReadOnlyList<ServerEntry>>? VisibleResetFinished;
        // WinUI may write null to SelectedItem while it consumes a Reset. That internal
        // rebind must not become a real server change or persist an intermediate deselection.
        public ServerEntry? ListSelection
        {
            get => SelectedServer;
            set { if (!IsResettingVisible) SelectedServer=value; }
        }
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

        [ObservableProperty]
        public partial ObservableCollection<ServerEntry> Servers { get; set; }

        partial void OnServersChanging(ObservableCollection<ServerEntry> oldValue, ObservableCollection<ServerEntry> newValue)
        {
            if (oldValue is not null)
                oldValue.CollectionChanged -= OnServersCollectionChanged;
        }

        partial void OnServersChanged(ObservableCollection<ServerEntry> value)
        {
            if (value is not null)
                value.CollectionChanged += OnServersCollectionChanged;
            NotifySelectedServerRunStateChanged();
        }

        [ObservableProperty]
        public partial ServerGroupChip? SelectedChip { get; set; }

        partial void OnSelectedChipChanged(ServerGroupChip? value)
        {
            CheckQualityContext();
            NotifyToolbarState();
            OnPropertyChanged(nameof(CanSortByActive));

            if (_rebuildAllInProgress || value == null) return;
            _ = SavePreferencesAsync();
            // Active-first ordering applies only in All. Keep the requested sort across groups.
            OnPropertyChanged(nameof(IsSortActive));
            OnPropertyChanged(nameof(IsSortDefault));
            RebuildGroupedView();
            OnPropertyChanged(nameof(CanReorderInCurrentChip));
        }

        public bool CanReorderInCurrentChip =>
            string.IsNullOrWhiteSpace(SearchQuery)
            && IsSortDefault
            && VisibleServers.Count > 1
            && !HasMultipleSelectedServers;

        [ObservableProperty]
        public partial ServerSortMode SortMode { get; set; }

        partial void OnSortModeChanged(ServerSortMode value)
        {
            OnPropertyChanged(nameof(CanReverseSort));
            OnPropertyChanged(nameof(IsSortDefault));
            OnPropertyChanged(nameof(IsSortActive));
            _ = SavePreferencesAsync();
            OnPropertyChanged(nameof(IsSortProtocol));
            OnPropertyChanged(nameof(IsSortLatency));
            OnPropertyChanged(nameof(CanReorderInCurrentChip));
            if (!_rebuildAllInProgress)
                RebuildGroupedView();
        }

        // Active-server sorting is only available for chip = All; other chips should not
        // promote a single active server to the top of the subset.
        public bool CanSortByActive => SelectedChip?.Kind == ServerGroupChip.ChipKind.All;

        public bool CanSortByLatency => Servers.Count > 0;

        // Shadow props for RadioMenuFlyoutItem.IsChecked TwoWay binding.
        public bool IsSortDefault
        {
            get => SortMode == ServerSortMode.Default || (SortMode == ServerSortMode.Active && !CanSortByActive);
            set { if (value) SortMode = ServerSortMode.Default; }
        }

        public bool IsSortActive
        {
            get => SortMode == ServerSortMode.Active && CanSortByActive;
            set { if (value) SortMode = ServerSortMode.Active; }
        }

        public bool IsSortProtocol
        {
            get => SortMode == ServerSortMode.Protocol;
            set { if (value) SortMode = ServerSortMode.Protocol; }
        }

        [ObservableProperty]
        public partial bool SortDescending { get; set; }
        public bool CanReverseSort => SortMode is ServerSortMode.Latency or ServerSortMode.Protocol;
        partial void OnSortDescendingChanged(bool value)
        {
            _ = SavePreferencesAsync();
            if(CanReverseSort && !_rebuildAllInProgress) RebuildGroupedView();
        }

        public bool IsSortLatency
        {
            get => SortMode == ServerSortMode.Latency;
            set { if (value) SortMode = ServerSortMode.Latency; }
        }

        public bool SelectAllGroup()
        {
            var allChip = GroupChips.FirstOrDefault(c => c.Kind == ServerGroupChip.ChipKind.All);
            if (allChip == null || SelectedChip?.Kind == ServerGroupChip.ChipKind.All)
                return false;

            SelectedChip = allChip;
            return true;
        }

        [ObservableProperty]
        public partial string? SearchQuery { get; set; }

        partial void OnSearchQueryChanged(string? value)
        {
            // Search inside the displayed scope; typing must not reset a saved group.
            CheckQualityContext();
            RebuildGroupedView();
        }

        public bool IsChipBarVisible =>
            GroupChips.Count > 0;

        public bool IsFilterBarVisible =>
            IsChipBarVisible && IsFilterPanelOpen;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsFilterBarVisible))]
        public partial bool IsFilterPanelOpen { get; set; }

        [ObservableProperty]
        public partial ServerEntry? SelectedServer { get; set; }

        partial void OnSelectedServerChanged(ServerEntry? value)
        {
            OnPropertyChanged(nameof(ListSelection));
            CheckQualityContext();
            SetSelectedServers(value is null
                ? Array.Empty<ServerEntry>()
                : new[] { value });
#if ZLV_SMOKE_TEST
            if (PerformanceFixture) return; // Synthetic selection benchmark does not persist any profile.
#endif
            _persistSelectionChain = PersistSelectedServerIdAsync(_persistSelectionChain, value?.Id);
        }

        private Task _persistSelectionChain = Task.CompletedTask;

        /// <summary>Persists the selection Id for the next launch. Writes are chained on
        /// <see cref="_persistSelectionChain"/> so concurrent saves can never land out of
        /// order, and a queued value is dropped once the selection has moved past it —
        /// e.g. the transient null every RebuildGroupedView produces through the ListView's
        /// TwoWay binding, or all but the last entry of a rapid selection burst.</summary>
        private async Task PersistSelectedServerIdAsync(Task previous, string? id)
        {
            try { await previous; } catch { }
            try
            {
                // Rebuilds clear and re-select synchronously on this same callstack; yield
                // so the supersede check below sees the settled selection, not the transient.
                await Task.Yield();
                if (!string.Equals(id, SelectedServer?.Id, StringComparison.Ordinal)) return;

                var s = await _settings.LoadSettingsAsync();
                if (string.Equals(s.LastSelectedServerId, id, StringComparison.Ordinal)) return;
                s.LastSelectedServerId = id;
                await _settings.SaveSettingsAsync(s);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ServerList] Persist selection failed: {ex.Message}");
            }
        }

        [ObservableProperty]
        public partial bool IsProxyRunning { get; set; }

        /// <summary>Set by MainViewModel: hands the running session over to the currently
        /// selected server (ControlPanel.SwitchToSelectedServerAsync). Used when a
        /// subscription refresh replaces the node that carries the live connection.</summary>
        public Func<Task>? RequestSwitchToSelectedServer { get; set; }

        partial void OnIsProxyRunningChanged(bool value)
        {
            NotifyServerActionStateChanged();
            if (SortMode == ServerSortMode.Active)
                RebuildGroupedView();
        }

        public bool IsSelectedServerLocked => IsProxyRunning && SelectedServer?.IsActive == true;

        public int SelectedServerCount =>
            _selectedServers.Count > 0 ? _selectedServers.Count : (SelectedServer is null ? 0 : 1);

        public bool HasMultipleSelectedServers => _selectedServers.Count > 1;

        public bool HasLockedSelectedServer => IsProxyRunning && (
            _selectedServers.Count > 0
                ? _selectedServers.Any(s => s.IsActive)
                : SelectedServer?.IsActive == true);

        public bool CanEditSelectedServer => SelectedServer != null
            && !HasMultipleSelectedServers
            && !IsSelectedServerLocked;

        public bool CanRemoveSelectedServer => SelectedServerCount > 0 && !HasLockedSelectedServer;

        public bool CanRunSelectedServer => CanRunServer(SelectedServer);

        public bool CanRunServer(ServerEntry? server)
        {
            if (server is null) return false;
            if (!server.IsChain) return CoreOutboundSettings.IsSupported(server.Protocol);

            return IsResolvableChainEndpoint(server.ChainEntryServerId)
                   && IsResolvableChainEndpoint(server.ChainExitServerId)
                   && !string.Equals(
                       server.ChainEntryServerId,
                       server.ChainExitServerId,
                       StringComparison.Ordinal);
        }

        private bool IsResolvableChainEndpoint(string serverId)
        {
            return !string.IsNullOrWhiteSpace(serverId)
                   && Servers.Any(server =>
                       !server.IsChain
                       && CoreOutboundSettings.IsSupported(server.Protocol)
                       && string.Equals(server.Id, serverId, StringComparison.Ordinal));
        }

        private List<ServerEntry> GetSelectedServersSnapshot() => _selectedServers.Count > 0
            ? _selectedServers.ToList()
            : SelectedServer is null ? new List<ServerEntry>() : new List<ServerEntry> { SelectedServer };

        public void SetSelectedServers(IReadOnlyList<ServerEntry> selectedServers)
        {
            if (_selectedServers.Count==selectedServers.Count && _selectedServers.SequenceEqual(selectedServers)) return;
            foreach (var server in _selectedServers)
                server.PropertyChanged -= OnSelectedItemPropertyChanged;

            _selectedServers.Clear();
            _selectedServers.AddRange(selectedServers);

            foreach (var server in _selectedServers)
                server.PropertyChanged += OnSelectedItemPropertyChanged;

            NotifyServerActionStateChanged();
        }

        // ── Search ────────────────────────────────────────────────────────────

        private const int MaxSearchSuggestions = 20;

        public IReadOnlyList<ServerEntry> SearchServers(string query)
        {
            if (string.Equals(_suggestionQuery,query,StringComparison.Ordinal)) return _suggestionRows;
            return VisibleServers
                .Where(s => !string.IsNullOrEmpty(s.Name) &&
                            s.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                .Take(MaxSearchSuggestions)
                .ToArray();
        }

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

        public event EventHandler? RevealSelectionRequested;

        public void RevealServer(ServerEntry server)
        {
            SearchQuery = string.Empty;
            if (!VisibleServers.Contains(server)) SelectAllGroup();
            SelectedServer = server;
            RevealSelectionRequested?.Invoke(this, EventArgs.Empty);
        }

        public async Task SaveOrderAsync()
        {
            // Search results are not reorderable, so VisibleServers maps cleanly to either
            // all servers or the currently selected group.
            if (CanReorderInCurrentChip)
            {
                var newOrder = VisibleServers.ToList();
                if (newOrder.Count > 0)
                {
                    var positions = new Dictionary<ServerEntry, int>(Servers.Count);
                    for (int i = 0; i < Servers.Count; i++)
                        positions[Servers[i]] = i;

                    var slots = newOrder
                        .Where(positions.ContainsKey)
                        .Select(s => positions[s])
                        .OrderBy(i => i)
                        .ToList();

                    if (slots.Count == newOrder.Count)
                    {
                        MutateServersInBatch(() =>
                        {
                            for (int i = 0; i < newOrder.Count; i++)
                            {
                                var entry      = newOrder[i];
                                var currentIdx = Servers.IndexOf(entry);
                                var targetIdx  = slots[i];
                                if (currentIdx >= 0 && currentIdx != targetIdx)
                                    Servers.Move(currentIdx, targetIdx);
                            }
                        }, rebuild: false);
                    }
                }
            }

            await SaveAsync();
        }

        private void MutateServersInBatch(Action mutate, bool rebuild = true)
        {
            _suppressRebuild = true;
            try
            {
                mutate();
            }
            finally
            {
                _suppressRebuild = false;
                if (rebuild) RebuildAll();
                NotifySelectedServerRunStateChanged();
            }
        }

        private void RebuildAll()
        {
            _rebuildAllInProgress = true;
            try
            {
                OnPropertyChanged(nameof(CanSortByLatency));
                OnPropertyChanged(nameof(IsSortDefault));
                OnPropertyChanged(nameof(IsSortLatency));

                RebuildGroupChips();
            }
            finally
            {
                _rebuildAllInProgress = false;
            }
            RebuildGroupedView();
        }

        // ── Grouping logic ────────────────────────────────────────────────────

        private void OnServersCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (_suppressRebuild) return;
            // Move events come from intra-group drag-reorder; membership is unchanged.
            if (e.Action == NotifyCollectionChangedAction.Move) return;

            RebuildAll();
            NotifySelectedServerRunStateChanged();
        }

        private void RebuildGroupChips()
        {
            // Single pass: count servers grouped by SubscriptionId (empty/null → ungrouped bucket).
            var countsBySub = new Dictionary<string, int>(StringComparer.Ordinal);
            int ungroupedCount = 0;
            foreach (var s in Servers)
            {
                if (string.IsNullOrEmpty(s.SubscriptionId))
                    ungroupedCount++;
                else
                    countsBySub[s.SubscriptionId] = countsBySub.GetValueOrDefault(s.SubscriptionId) + 1;
            }

            var knownIds = new HashSet<string>(
                _knownSubscriptions.Where(k => !string.IsNullOrEmpty(k.Id)).Select(k => k.Id!),
                StringComparer.Ordinal);

            var previouslySelectedKey = _restoreGroup ?? ChipKey(SelectedChip);
            _restoreGroup = null;
            GroupChips.Clear();

            GroupChips.Add(new ServerGroupChip
            {
                Kind        = ServerGroupChip.ChipKind.All,
                DisplayName = AllChipName,
            });

            // Keep the Favorites navigation target stable, even in an empty library.
            GroupChips.Add(new ServerGroupChip
            {
                Kind        = ServerGroupChip.ChipKind.Favorites,
                DisplayName = FavoritesName,
            });

            foreach (var sub in _knownSubscriptions)
            {
                if (string.IsNullOrEmpty(sub.Id)) continue;
                if (!countsBySub.TryGetValue(sub.Id, out var count)) continue;
                GroupChips.Add(new ServerGroupChip
                {
                    Kind           = ServerGroupChip.ChipKind.Subscription,
                    DisplayName    = SubscriptionLabel(sub),
                    SubscriptionId = sub.Id,
                    Subscription   = sub,
                });
            }

            // Surface orphan subscription IDs (present on nodes but not in _knownSubscriptions)
            // so users can find and clean up nodes left behind by a deleted subscription.
            foreach (var (id, count) in countsBySub)
            {
                if (knownIds.Contains(id)) continue;
                GroupChips.Add(new ServerGroupChip
                {
                    Kind           = ServerGroupChip.ChipKind.Subscription,
                    DisplayName    = OrphanSubLabel,
                    SubscriptionId = id,
                    Subscription   = null,
                });
            }

            if (ungroupedCount > 0)
            {
                GroupChips.Add(new ServerGroupChip
                {
                    Kind        = ServerGroupChip.ChipKind.Ungrouped,
                    DisplayName = UngroupedName,
                });
            }

            ServerGroupChip? toSelect = null;
            if (previouslySelectedKey != null)
                toSelect = GroupChips.FirstOrDefault(c => ChipKey(c) == previouslySelectedKey);
            toSelect ??= GroupChips.FirstOrDefault();

            if (!ReferenceEquals(SelectedChip, toSelect))
            {
                SelectedChip = toSelect;
            }

            OnPropertyChanged(nameof(IsSortActive));
            OnPropertyChanged(nameof(IsSortDefault));
            OnPropertyChanged(nameof(IsChipBarVisible));
            OnPropertyChanged(nameof(IsFilterBarVisible));
        }

        /// <summary>
        /// Display name of the group a node belongs to — the subscription it came from, or the
        /// ungrouped label for manually added nodes. Shares <see cref="SubscriptionLabel"/> with the
        /// chips built in <see cref="RebuildGroupChips"/>, and repeats the orphan case, so the detail
        /// pane and the filter dropdown can't disagree on a node's group. Favorites is not a group:
        /// it is a cross-cutting flag, so it never appears here.
        /// </summary>
        public string GetGroupDisplayName(ServerEntry? server)
        {
            if (server is null) return string.Empty;
            if (string.IsNullOrEmpty(server.SubscriptionId)) return UngroupedName;

            var sub = _knownSubscriptions.FirstOrDefault(s => s.Id == server.SubscriptionId);
            if (sub is null) return OrphanSubLabel;

            return SubscriptionLabel(sub);
        }

        private static string? ChipKey(ServerGroupChip? chip) => chip?.Kind switch
        {
            ServerGroupChip.ChipKind.All          => AllChipKey,
            ServerGroupChip.ChipKind.Ungrouped    => UngroupedChipKey,
            ServerGroupChip.ChipKind.Favorites    => FavoritesChipKey,
            ServerGroupChip.ChipKind.Subscription => chip!.SubscriptionId,
            _                                     => null,
        };

        private void RebuildGroupedView()
        {
            var query=(SearchQuery??string.Empty).Trim();
            bool searching=query.Length!=0;
            var suggestions=new List<ServerEntry>(searching ? MaxSearchSuggestions : 0);
            var filtered=new List<ServerEntry>(Servers.Count);
            var kind=SelectedChip?.Kind; var subscriptionId=SelectedChip?.SubscriptionId??"";
            foreach(var server in Servers)
            {
                if(searching && (string.IsNullOrEmpty(server.Name) || !server.Name.Contains(query,StringComparison.OrdinalIgnoreCase))) continue;
                if(kind==ServerGroupChip.ChipKind.Subscription && server.SubscriptionId!=subscriptionId ||
                    kind==ServerGroupChip.ChipKind.Ungrouped && !string.IsNullOrEmpty(server.SubscriptionId) ||
                    kind==ServerGroupChip.ChipKind.Favorites && !server.IsFavorite) continue;
                if(searching && suggestions.Count<MaxSearchSuggestions) suggestions.Add(server); // scoped, stable source order
                filtered.Add(server);
            }
            _suggestionQuery=searching?query:null;
            _suggestionRows=suggestions;
            IReadOnlyList<ServerEntry> ordered=SortMode switch
            {
                ServerSortMode.Active when CanSortByActive => filtered.OrderBy(s=>s.IsActive?0:1).ToArray(),
                ServerSortMode.Protocol when SortDescending => filtered.OrderByDescending(s=>s.Protocol??"",StringComparer.OrdinalIgnoreCase).ToArray(),
                ServerSortMode.Protocol => filtered.OrderBy(s=>s.Protocol??"",StringComparer.OrdinalIgnoreCase).ToArray(),
                // Keep failures and missing values after real measurements in BOTH directions;
                // OrderBy/ThenBy remain stable for ties.
                ServerSortMode.Latency => filtered.OrderBy(s=>LatencySortBucket(s.LatencyMs))
                    .ThenBy(s=>SortDescending && s.LatencyMs is >=0 ? -(long)s.LatencyMs.Value : s.LatencyMs??int.MaxValue).ToArray(),
                _ => filtered
            };
            var primary=SelectedServer;
            IReadOnlyList<ServerEntry> selected=Array.Empty<ServerEntry>();
            try
            {
                if(_visible.ReplaceWith(ordered,()=>
                {
                    selected=GetSelectedServersSnapshot();
                    IsResettingVisible=true; VisibleResetStarting?.Invoke();
                }))
                {
                    var keep=ResetRangeCollection<ServerEntry>.Restore(ordered,primary,selected,s=>s.Id);
                    SelectedServer=keep.Primary;
                    SetSelectedServers(keep.Selected);
                    VisibleResetFinished?.Invoke(keep.Selected);
                }
            }
            finally { IsResettingVisible=false; }

            OnPropertyChanged(nameof(CanToolbarPing));
            NotifyQualityCanRun();
            OnPropertyChanged(nameof(CanReorderInCurrentChip));
        }

        // Latency sort ordering buckets: 0 = a real measurement (sorted by ms),
        // 1 = failed/timeout (negative sentinel), 2 = never tested (null). Failures and
        // untested both sink below real results, with untested last.
        private static int LatencySortBucket(int? latencyMs) => latencyMs switch
        {
            null   => 2,
            < 0    => 1,
            _      => 0,
        };

        /// <summary>
        /// Raised once whenever the known-subscription set changes — added, refreshed, renamed or
        /// deleted. A rename changes what a node's group is called without touching the node, so
        /// <see cref="ServerEntry"/> property notifications can't cover it; this is that signal.
        /// </summary>
        public event Action? GroupNamesChanged;

        private void OnSelectedItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(ServerEntry.Protocol)
                or nameof(ServerEntry.ChainEntryServerId)
                or nameof(ServerEntry.ChainExitServerId))
            {
                NotifySelectedServerRunStateChanged();
            }

            if (e.PropertyName == nameof(ServerEntry.IsActive))
            {
                NotifyServerActionStateChanged();
                if (SortMode == ServerSortMode.Active)
                    RebuildGroupedView();
            }
        }

        private void NotifyServerActionStateChanged()
        {
            NotifyToolbarState();
            OnPropertyChanged(nameof(IsSelectedServerLocked));
            OnPropertyChanged(nameof(SelectedServerCount));
            OnPropertyChanged(nameof(HasMultipleSelectedServers));
            OnPropertyChanged(nameof(HasLockedSelectedServer));
            OnPropertyChanged(nameof(CanEditSelectedServer));
            OnPropertyChanged(nameof(CanRemoveSelectedServer));
            OnPropertyChanged(nameof(CanReorderInCurrentChip));
            NotifySelectedServerRunStateChanged();
        }

        private void NotifySelectedServerRunStateChanged()
        {
            OnPropertyChanged(nameof(CanRunSelectedServer));
            OnPropertyChanged(nameof(CanToolbarPing));
        }

        // ── Latency batch test ────────────────────────────────────────────────

        // Flat property (not a nested Command.IsRunning x:Bind) so the button's spinner
        // binding stays WUI2010-safe.
        [ObservableProperty]
        public partial bool IsTestingLatencies { get; private set; }

        partial void OnIsTestingLatenciesChanged(bool value)
        {
            OnPropertyChanged(nameof(CanToolbarPing));
            NotifyQualityCanRun();
        }

        // Business code (CLAUDE.md convention), set from the test button's right-click menu:
        //   "connect" → TCP handshake to the server endpoint (no core needed)
        //   "real"    → HTTP round-trip routed through a throwaway xray core (v2rayN "real delay")
        // Default to the HTTP probe until saved preferences have loaded.
        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(IsConnectProbe))]
        [NotifyPropertyChangedFor(nameof(IsRealProbe))]
        [NotifyPropertyChangedFor(nameof(IsHeadProbe))]
        [NotifyPropertyChangedFor(nameof(IsIcmpProbe))]
        public partial string LatencyTestMode { get; set; }
        public bool IsConnectProbe => LatencyTestMode == "connect";
        public bool IsRealProbe => LatencyTestMode == "real";
        public bool IsHeadProbe => LatencyTestMode == "head";
        public bool IsIcmpProbe => LatencyTestMode == "icmp";

        partial void OnLatencyTestModeChanged(string value)
        {
            if (!_preferencesReady) return;
            RestoreMeasurements(Servers);
            if (SortMode == ServerSortMode.Latency) RebuildGroupedView();
            _ = SavePreferencesAsync();
        }

        // Show each result as it arrives, then sort and persist the batch once.
        [RelayCommand]
        private async Task TestAllLatencies()
        {
            if (SmartEvaluationRunning) return;
            var servers = VisibleServers.Where(CanRunServer).ToList();

			if (servers.Count == 0) return;

            IsTestingLatencies = true;
            _latencySortRefreshPending = false;
            try
            {
                await ProbeLatenciesAsync(servers);
            }
            finally
            {
                // Keep per-row latency values streaming during the sweep, but only rebuild
                // the whole collection once after the last result. Capture and clear the
                // pending state before rebuilding so an exception cannot leave the next run
                // carrying stale batch state.
                var refreshLatencySort = _latencySortRefreshPending
                    && SortMode == ServerSortMode.Latency;
                _latencySortRefreshPending = false;
                IsTestingLatencies = false;

                if (refreshLatencySort)
                    RebuildGroupedView();
                await SaveMeasurementsAsync();
            }
        }

        // The probe LatencyTestMode picks. Both are handed the whole list (Servers) next to the
        // nodes under test: a chain resolves its hops from it, and a hop may sit outside them.
        private Task ProbeLatenciesAsync(List<ServerEntry> servers)
        {
            var mode = ProbeMethods.Normalize(LatencyTestMode);
            if (!ProbeMethods.ViaProxy(mode)) return TestConnectLatenciesAsync(servers, mode);
            var nodes = MapNodes(Servers);
            var keys = servers.ToDictionary(s=>s,s=>KeyFor(s,nodes));
            return _realLatencyProbe.ProbeAllAsync(servers, Servers, (s, ms) =>
            {
                if (keys.TryGetValue(s,out var key)) RecordQualityProbe(key, mode, ms);
                ApplyLatencyResult(s, mode, ms);
            }, head: mode == "head");
        }

        // "connect" mode: direct TCP-handshake probe to each server endpoint, in parallel
        // (capped concurrency). No proxy core involved.
        private async Task TestConnectLatenciesAsync(List<ServerEntry> servers, string mode)
        {
            using var throttle = new SemaphoreSlim(MaxConcurrentProbes);
            var nodes = Servers.ToArray();

            var tasks = servers.Select(async server =>
            {
                await throttle.WaitAsync();
                try
                {
                    // ProbeAsync is already async I/O, awaited directly (no Task.Run hop). No
                    // ConfigureAwait(false): the continuation resumes on the UI thread (WinUI
                    // sync context), so ApplyLatencyResult's bound updates are safe.
                    var result = await MeasureEndpointAsync(server, nodes, mode, CancellationToken.None);
                    ApplyLatencyResult(server, mode, result);
                }
                finally
                {
                    throttle.Release();
                }
            });

            await Task.WhenAll(tasks);
        }

        // "real" mode: route a real HTTP request through each server via a dedicated throwaway
        // xray core. Works even when nothing is connected and never touches the live session.
        // ProbeAllAsync marshals ApplyLatencyResult back onto the UI thread.
        internal async Task<int> MeasureDetailAsync(ServerEntry server, ServerEntry[] nodes, string mode, CancellationToken ct)
        {
            if (!ProbeMethods.ViaProxy(mode)) return await MeasureEndpointAsync(server,nodes,mode,ct);
            var key = KeyFor(server,MapNodes(nodes));
            var ms = await _realLatencyProbe.MeasureOneAsync(server,nodes,ct,head:mode=="head");
            ct.ThrowIfCancellationRequested();
            RecordQualityProbe(key,mode,ms);
            return ms;
        }

        private async Task<int> MeasureEndpointAsync(ServerEntry server, ServerEntry[] nodes, string mode, CancellationToken ct)
        {
            var result = await _latencyProbe.ProbeAsync(server, nodes, TimeSpan.FromSeconds(3), icmp: mode == "icmp", cancellationToken: ct);
            return result.Status == LatencyProbeStatus.Success ? result.Milliseconds ?? -2
                : result.Status == LatencyProbeStatus.Timeout ? -1 : -2;
        }

        // Single-node test from a row's context menu, through the toolbar sweep's own probe so
        // the two numbers compare. Progress shows only on the row (ServerEntry.IsTestingLatency):
        // IsTestingLatencies stays false, so the toolbar never reads as a full sweep running.
        [RelayCommand]
        private async Task TestServerLatency(ServerEntry? server)
        {
            if (server is null || !CanTestServerLatency(server))
                return;

            if (LiveLatencyOwner is {} live && ReferenceEquals(live.ActiveServer,server))
            {
                if(!live.MeasureLivePingCommand.CanExecute(null)) return;
                // The connection pane may not be visible on a narrow Servers tab. Show the
                // actual session sample here too, without turning a routed result into a node benchmark.
                var busy=Loc.Format("LivePing_RowFeedback",server.Name,L.ServerDetail_Testing);
                ToolbarRefreshFeedback=busy; server.IsTestingLatency=true; NotifyQualityCanRun();
                try { await live.MeasureLivePingCommand.ExecuteAsync(null); }
                finally
                {
                    server.IsTestingLatency=false; NotifyQualityCanRun();
                    // A simultaneous subscription refresh owns its own feedback, don't overwrite it.
                    if(ToolbarRefreshFeedback==busy) ToolbarRefreshFeedback=
                        ReferenceEquals(live.ActiveServer,server) && live.LivePingMetric is {} sample
                        ? Loc.Format("LivePing_RowFeedback",server.Name,sample) : string.Empty;
                }
                return;
            }
            var mode = LatencyTestMode;
            server.IsTestingLatency = true;
            NotifyQualityCanRun();
            try
            {
                await ProbeLatenciesAsync(new List<ServerEntry> { server });
            }
            catch (Exception ex)
            {
                // Fired from a menu click nobody awaits: a throw here would take the app down.
                Debug.WriteLine($"[Latency] Single-node test failed for {server.Id}: {ex}");
                ApplyLatencyResult(server, mode, -2);
            }
            finally
            {
                server.IsTestingLatency = false;
                NotifyQualityCanRun();
                await SaveMeasurementsAsync();
            }
        }

        // Not while this row is already testing or a sweep (which covers this row anyway) is
        // running, nor for a chain that can't run at all (a hop missing, or entry == exit):
        // the Start button's own gate.
        public bool CanTestServerLatency(ServerEntry server) =>
            !server.IsTestingLatency
            && !(LiveLatencyOwner is {} live && ReferenceEquals(live.ActiveServer,server) && !live.CanMeasureLivePing)
            && !IsTestingLatencies && !SmartEvaluationRunning
            && CanRunServer(server);

        internal Task RecordDetailMeasurementAsync(ServerEntry server, string mode, int result)
        {
            ApplyLatencyResult(server, mode, result);
            return SaveMeasurementsAsync();
        }

        private bool _latencySortRefreshPending;
        private void ApplyLatencyResult(ServerEntry server, string mode, int latencyMs)
        {
            ObserveDiagnosticProbe(mode,latencyMs);
            _latency.Record(server.Id, mode, latencyMs, DateTimeOffset.UtcNow);
            if (mode != LatencyTestMode) return;
            server.IsCachedLatency = false;
            server.LatencyMs = latencyMs;

            if (SortMode != ServerSortMode.Latency)
                return;

            if (IsTestingLatencies)
                _latencySortRefreshPending = true;
            else
                RebuildGroupedView();
        }

        // ── Import via link ───────────────────────────────────────────────────

        [RelayCommand]
        private async Task ImportFromLink()
        {
            var text = await _dialogs.ShowImportLinkDialogAsync();
            if (text == null) return;

            var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            int added = 0;
            ServerEntry? lastAdded = null;

            MutateServersInBatch(() =>
            {
                foreach (var line in lines)
                {
                    var entry = NodeLinkParser.Parse(line.Trim());
                    if (entry == null || !CoreOutboundSettings.IsSupported(entry.Protocol)) continue;
                    SubscriptionDownloadLimits.SecureImportedNode(entry);

                    if (string.IsNullOrWhiteSpace(entry.Name))
                    {
                        var host = NodeLinkSerializer.FormatHost(entry.Host);
                        entry.Name = entry.Port > 0 ? $"{host}:{entry.Port}" : host;
                    }

                    Servers.Add(entry);
                    lastAdded = entry;
                    added++;
                }
            });

            if (added == 0)
            {
                await _dialogs.ShowErrorAsync(L.Import_ParseFailed, L.Import_ParseFailedMsg);
                return;
            }

            SelectedServer = lastAdded;
            await SaveAsync();
        }

        // ── Subscriptions ─────────────────────────────────────────────────────

        /// <summary>
        /// Gives manually-triggered and scheduled batches one bounded fan-out and one error policy.
        /// The entries are a snapshot so editing or deleting subscriptions while a batch is in
        /// flight cannot invalidate its enumeration.
        /// </summary>
        private async Task RefreshSubscriptionsAsync(
            IReadOnlyList<SubscriptionEntry> subscriptions,
            Action<int, int>? progress = null)
        {
            var reserved = new List<SubscriptionEntry>(subscriptions.Count);
            foreach (var sub in subscriptions)
            {
                if (_refreshingSubscriptionIds.Add(sub.Id))
                    reserved.Add(sub);
            }

            var skipped = subscriptions.Count - reserved.Count;
            NotifyToolbarState();
            if (skipped > 0)
                progress?.Invoke(skipped, subscriptions.Count);

            await _subscriptionRefreshRunner.RunAsync(
                reserved,
                async sub =>
                {
                    (string Url, bool Hwid)? fetched = null;
                    try
                    {
                        fetched = await RefreshSubscriptionAsync(sub);
                    }
                    catch (Exception ex)
                    {
                        sub.LastError = L.Subscription_FetchFailed;
                        Debug.WriteLine($"[Subscriptions] Refresh failed: {ex.GetType().Name}");
                        if (!IsKnownSubscription(sub)) return;
                        try
                        {
                            await UpsertSubscriptionAsync(sub);
                        }
                        catch (Exception persistEx)
                        {
                            Debug.WriteLine(
                                $"[Subscriptions] Failed to persist refresh error: {persistEx.GetType().Name}");
                        }
                    }
                    finally
                    {
                        // Released when THIS entry finishes, not when the whole batch does. A
                        // batch-wide release would leave an early-finished entry's refresh button
                        // silently dead until the slowest entry completes — and could strip a
                        // reservation a newer batch legitimately took for the same id meanwhile.
                        _refreshingSubscriptionIds.Remove(sub.Id);
                        NotifyToolbarState();
                    }

                    // A URL edit saved after the refetch loop's last look had its own refetch
                    // swallowed by the reservation just released. Everything from the release
                    // above to the reserve inside the carry runs synchronously on the UI thread,
                    // so nothing can steal the id in between. Fire-and-forget: this lambda still
                    // holds one of the runner's slots, and awaiting a nested batch from here
                    // could exhaust them.
                    if (fetched is { } result &&
                        (!string.Equals(result.Url, sub.Url, StringComparison.Ordinal) || result.Hwid != sub.SendHwid) &&
                        IsKnownSubscription(sub))
                        _ = CarryMissedUrlEditAsync(sub);
                },
                (completed, _) => progress?.Invoke(skipped + completed, subscriptions.Count));
        }

        /// <summary>
        /// Runs the refetch a tail-window URL edit was denied (see the carry comment above).
        /// The old link's figures are dropped for the same reason CommitEditAsync drops them —
        /// a different link is a different account.
        /// </summary>
        private async Task CarryMissedUrlEditAsync(SubscriptionEntry sub)
        {
            try
            {
                sub.Usage = default;
                await RefreshSubscriptionsAsync((SubscriptionEntry[])[sub]);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Subscriptions] Carry-over refresh failed for {sub.Id}: {ex}");
            }
        }

        /// <summary>
        /// Liveness check for an in-flight refresh: by reference, not id. Every live path shares
        /// one instance (the dialog binds the entries in <see cref="_knownSubscriptions"/>), so a
        /// same-id different-instance means the list was rebuilt underneath us — a mid-session
        /// preset import, whose entries keep their exported ids. The stale object's result must
        /// be discarded there just like after a delete, or its final upsert would overwrite the
        /// freshly imported name, URL and cleared refresh schedule.
        /// </summary>
        private bool IsKnownSubscription(SubscriptionEntry sub) =>
            _knownSubscriptions.Any(s => ReferenceEquals(s, sub));

        /// <summary>
        /// An enabled schedule without an anchor came from an external/hand-edited settings file.
        /// Anchor it at startup so enabling never causes an unexpected immediate network request.
        /// </summary>
        public async Task InitializeSubscriptionRefreshSchedulesAsync(DateTimeOffset now)
        {
            // Anchor everything first, then persist: the sweep only ever reads the in-memory
            // entries, so it must never observe a half-anchored list across the awaits below.
            var anchored = new List<SubscriptionEntry>();
            foreach (var sub in _knownSubscriptions)
            {
                if (sub.IsAutoRefreshEnabled && !sub.LastRefreshAttempt.HasValue)
                {
                    sub.LastRefreshAttempt = now;
                    anchored.Add(sub);
                }
            }

            foreach (var sub in anchored)
            {
                try
                {
                    await UpsertSubscriptionAsync(sub);
                }
                catch (Exception ex)
                {
                    // Keep the in-memory anchors so this process still waits a full interval.
                    Debug.WriteLine($"[Subscriptions] Failed to persist schedule anchor for {sub.Id}: {ex}");
                }
            }
        }

        /// <summary>
        /// Called from the UI dispatcher timer. Overlapping sweeps are excluded here; overlap
        /// between a sweep and a manual refresh of the same entry is excluded one level down, by
        /// the id reservation in <see cref="RefreshSubscriptionsAsync"/>.
        /// </summary>
        /// <remarks>
        /// Sweeps are skipped while the proxy is down. The fetch goes out through the system proxy,
        /// and subscription URLs are commonly unreachable without it, so an unproxied sweep mostly
        /// buys a ten-second timeout — and because a failed attempt still moves the anchor, it would
        /// spend a whole interval's retry budget on a request that was never going to land. Nothing
        /// is lost by waiting: the timer keeps ticking, so a schedule that comes due while
        /// disconnected runs within a minute of the proxy coming up. Manual refresh and Update all
        /// are unaffected — those are the escape hatch for a subscription URL that resolves direct.
        /// </remarks>
        public async Task RefreshDueSubscriptionsAsync(DateTimeOffset now)
        {
            if (_disposed || _scheduledRefreshRunning || !IsProxyRunning) return;

            var due = _knownSubscriptions
                .Where(sub => SubscriptionRefreshSchedule.IsDue(
                    sub.AutoRefreshIntervalMinutes,
                    sub.LastRefreshAttempt,
                    now))
                .ToList();
            if (due.Count == 0) return;

            _scheduledRefreshRunning = true;
            try
            {
                await RefreshSubscriptionsAsync(due);
            }
            finally
            {
                _scheduledRefreshRunning = false;
            }
        }

        [RelayCommand]
        private Task OpenSubscriptions() => ShowSubscriptionsDialogAsync(startOnManagePage: false);

        /// <summary>
        /// Same dialog, opened straight on the manage page. Used by entry points that name an
        /// existing subscription (the detail pane's group link) rather than offering to add one.
        /// </summary>
        [RelayCommand]
        public Task OpenSubscriptionsOnManagePageAsync() => ShowSubscriptionsDialogAsync(startOnManagePage: true);

        private async Task ShowSubscriptionsDialogAsync(bool startOnManagePage)
        {
            var vm = new ManageSubscriptionsViewModel(
                _knownSubscriptions,
                RefreshSubscriptionsAsync,
                DeleteSubscriptionAsync,
                EditSubscriptionAsync);

            if (startOnManagePage)
                vm.ShowManagePage();

            var sub = await _dialogs.ShowSubscriptionsDialogAsync(vm);
            if (sub == null) return;

            sub.Id = Guid.NewGuid().ToString("N");
            sub.LastRefreshAttempt = DateTimeOffset.UtcNow;

            var (entries, error) = await FetchSubscriptionNodesAsync(sub);

            if (entries != null)
            {
                MutateServersInBatch(() =>
                {
                    foreach (var e in entries) Servers.Add(e);
                }, rebuild: false);
                sub.LastUpdated = DateTimeOffset.Now;
                sub.LastError   = null;
            }
            else
            {
                sub.LastError = error;
            }

            await UpsertSubscriptionAsync(sub);
            TrackKnownSubscription(sub);
            GroupNamesChanged?.Invoke();
            RebuildAll();

            if (entries != null && SelectedServer == null && Servers.Count > 0)
                SelectedServer = Servers[^1];

            await SaveAsync();

            if (entries == null)
            {
                await _dialogs.ShowErrorAsync(L.Subscription_FetchFailed, error ?? L.Subscription_UnknownError);
            }
        }

        private static async Task<(List<ServerEntry>? entries, string? error)> FetchSubscriptionNodesAsync(SubscriptionEntry sub)
        {
            // Kick off the traffic/expiry probe concurrently with the node fetch, headers-only so the
            // clash config body is never downloaded. Deliberately not deferred until the node fetch
            // shows no header: measured against real providers, ~95% emit `subscription-userinfo` only
            // to a Clash-looking UA, which the v2rayN fetch below never sends. Probing lazily would
            // therefore add a serial round trip to almost every refresh (a + b instead of max(a, b))
            // to save a request on the rare provider that answers any UA.
            var url = sub.Url;
            var sendHwid = sub.SendHwid;
            var metaTask = FetchSubscriptionAsync(url, ClashUserAgent, sendHwid, headersOnly: true, timeout: SubscriptionMetaTimeout);

            var (raw, mainUsage, error) = await FetchSubscriptionAsync(url, userAgent: null, sendHwid: sendHwid);

            // Best-effort, and applied even if node parsing fails below. The probe wins when it lands;
            // the node response is the fallback for the minority of providers that do answer a v2rayN
            // UA, so a probe that timed out no longer leaves stale figures on the card. A miss on both
            // keeps the previous figures. A response that *did* carry the header mirrors it exactly, so
            // a dropped quota/expiry clears — leaving a stale date would keep re-saving it forever.
            var usage = (await metaTask).usage ?? mainUsage;
            if (usage is { } u)
                sub.Usage = u;

            if (raw == null)
                return (null, error);

            List<ServerEntry> entries;
            try { entries = SubscriptionParser.Parse(raw, requireComplete: true); }
            catch (DamagedSubscriptionException) { return (null, Loc.GetString("Subscription_DamagedData")); }
            catch (System.IO.InvalidDataException) { return (null, Loc.GetString("Subscription_TooLarge")); }
            var hadPlaceholders = entries.RemoveAll(IsProviderPlaceholder) > 0;
            if (hadPlaceholders && entries.Count == 0)
                return (null, Loc.GetString(sendHwid ? "Subscription_HwidRejected" : "Subscription_HwidRequired"));

            if (entries.Count == 0)
            {
                // Nothing parsed as a v2rayN link list, and the first response wasn't YAML either.
                // Many providers do UA-based content negotiation and only emit a Clash/mihomo config
                // when the request *looks* like Clash, so the v2rayN fetch above never saw that YAML.
                // Re-fetch once with a Clash UA before giving up. Only reached on a zero-hit first
                // fetch, so normal link-list subscriptions never pay for this extra request. A network
                // error on the retry is ignored: the first fetch succeeded, its content was just
                // unparseable, so the NoParsed error below is the accurate outcome.
                var (clashRaw, clashUsage, clashError) = await FetchSubscriptionAsync(url, ClashUserAgent, sendHwid);

                // Same UA as the probe, so this response carries the header whenever the probe would
                // have. Worth taking when the probe itself came back empty (typically a timeout).
                if (usage == null && clashUsage is { } cu)
                    sub.Usage = cu;

                if (clashRaw != null)
                {
                    try { entries = SubscriptionParser.Parse(clashRaw, requireComplete: true); }
                    catch (DamagedSubscriptionException) { return (null, Loc.GetString("Subscription_DamagedData")); }
                    catch (System.IO.InvalidDataException) { return (null, Loc.GetString("Subscription_TooLarge")); }
                    hadPlaceholders = entries.RemoveAll(IsProviderPlaceholder) > 0;
                    if (hadPlaceholders && entries.Count == 0)
                        return (null, Loc.GetString(sendHwid ? "Subscription_HwidRejected" : "Subscription_HwidRequired"));
                }
                else if (clashError is not null && sendHwid)
                    return (null, clashError);
            }

            if (entries.Count == 0)
                return (null, L.Subscription_NoParsed);
            entries.RemoveAll(entry => !CoreOutboundSettings.IsSupported(entry.Protocol));
            if (entries.Count == 0)
                return (null, Loc.GetString("Subscription_UnsupportedProtocol"));

            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                SubscriptionDownloadLimits.SecureImportedNode(entry);
                if (string.IsNullOrEmpty(entry.Name))
                    entry.Name = $"{sub.Name} #{i + 1}";
                entry.SubscriptionId = sub.Id;
            }

            return (entries, null);
        }

        // Some providers encode a notice as dummy VLESS entries rather than a real server.
        private static bool IsProviderPlaceholder(ServerEntry entry) =>
            entry.Host == "0.0.0.0" && entry.Port == 1;

        // One subscription request, shared by the node fetch, the Clash-UA retry and the traffic probe.
        // A null userAgent leaves the request with no UA of its own, so it inherits the shared client's
        // default v2rayN UA. headersOnly skips the body (raw comes back null) for probes that only want
        // the `subscription-userinfo` header; timeout overrides the shared client's. Never throws —
        // failures come back in error, and usage is simply null when the provider didn't send the header.
        private static async Task<(string? raw, SubscriptionUserInfo? usage, string? error)> FetchSubscriptionAsync(
            string url, string? userAgent, bool sendHwid, bool headersOnly = false, TimeSpan? timeout = null, Action<HttpResponseMessage>? inspect = null)
        {
            try
            {
                // No identifying headers on plain HTTP, or on redirects to another origin.
                if (!Uri.TryCreate(url, UriKind.Absolute, out var original))
                    return (null, null, L.Subscription_UnknownError);
                if (!SubscriptionDeviceIdentity.IsSecure(original))
                    return (null, null, Loc.GetString("Subscription_HttpsRequired"));
                using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(10));
                var current = original;
                for (int redirects = 0; ; redirects++)
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, current);
                    if (userAgent != null)
                        req.Headers.UserAgent.ParseAdd(userAgent);
                    if (sendHwid)
                        SubscriptionDeviceIdentity.AddHeaders(req, true,
                            System.IO.Path.Combine(AppPaths.LocalAppDataDir, "subscription-device-id"));
                    using var resp = await Http.SendAsync(
                        req,
                        HttpCompletionOption.ResponseHeadersRead,
                        cts.Token);
                    if (SubscriptionDeviceIdentity.IsRedirect(resp.StatusCode))
                    {
                        if (redirects >= 5 || resp.Headers.Location is not { } location ||
                            !Uri.TryCreate(current, location, out var next) ||
                            !SubscriptionDeviceIdentity.IsSecure(next) ||
                            (sendHwid && !SubscriptionDeviceIdentity.CanRedirect(original, next)))
                            return (null, null, Loc.GetString(sendHwid ? "Subscription_HwidRedirect" : "Subscription_HttpsRequired"));
                        current = next;
                        continue;
                    }
                    if (SubscriptionDeviceIdentity.HeaderTrue(resp, "x-hwid-max-devices-reached") ||
                        SubscriptionDeviceIdentity.HeaderTrue(resp, "x-hwid-limit"))
                        return (null, null, Loc.GetString("Subscription_HwidLimit"));
                    if (SubscriptionDeviceIdentity.HeaderTrue(resp, "x-hwid-not-supported"))
                        return (null, null, Loc.GetString(sendHwid ? "Subscription_HwidRejected" : "Subscription_HwidRequired"));
                    if (!resp.IsSuccessStatusCode)
                        return (null, null, Loc.Format("Subscription_HttpError", (int)resp.StatusCode));
                    if (!headersOnly && SubscriptionDownloadLimits.IsPartial(resp))
                        return (null, null, Loc.GetString("Subscription_DamagedData"));
                    inspect?.Invoke(resp);
                    return (headersOnly ? null : await SubscriptionDownloadLimits.ReadBodyAsync(resp.Content, cts.Token), ReadUserInfo(resp), null);
                }
            }
            catch (DamagedSubscriptionException)
            {
                return (null, null, Loc.GetString("Subscription_DamagedData"));
            }
            catch (System.IO.InvalidDataException)
            {
                return (null, null, Loc.GetString("Subscription_TooLarge"));
            }
            catch (OperationCanceledException)
            {
                return (null, null, Loc.GetString("Subscription_Timeout"));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[Subscriptions] Fetch failed: {ex.GetType().Name}");
                return (null, null, L.Subscription_FetchFailed);
            }
        }

        // `subscription-userinfo` lands on the response or the content headers depending on the server.
        // Null when absent, which the caller reads as "no news" rather than "quota cleared".
        private static SubscriptionUserInfo? ReadUserInfo(HttpResponseMessage resp) =>
            resp.Headers.TryGetValues("subscription-userinfo", out var values) ||
            resp.Content.Headers.TryGetValues("subscription-userinfo", out values)
                ? ParseSubscriptionUserInfo(values.FirstOrDefault())
                : null;

        // Parses `upload=..; download=..; total=..; expire=..` (bytes; expire in unix seconds).
        private static SubscriptionUserInfo ParseSubscriptionUserInfo(string? value)
        {
            long? up = null, down = null, total = null;
            DateTimeOffset? expire = null;
            if (string.IsNullOrWhiteSpace(value))
                return default;

            foreach (var part in value.Split(';'))
            {
                var kv = part.Split('=', 2);
                if (kv.Length != 2) continue;
                var key = kv[0].Trim();
                var val = kv[1].Trim();
                switch (key)
                {
                    case "upload":   if (long.TryParse(val, out var u)) up = u; break;
                    case "download": if (long.TryParse(val, out var d)) down = d; break;
                    case "total":    if (long.TryParse(val, out var t)) total = t; break;
                    case "expire":   if (long.TryParse(val, out var e) && e > 0) expire = DateTimeOffset.FromUnixTimeSeconds(e); break;
                }
            }
            return new SubscriptionUserInfo(up, down, total, expire);
        }

        /// <summary>Returns the URL whose fetch result this refresh recorded, so the caller can
        /// detect an edit that landed after the refetch loop's last look — during the apply /
        /// save / handover / upsert awaits — and schedule the fetch that edit was denied.</summary>
        private Task<(string Url, bool Hwid)> RefreshSubscriptionAsync(SubscriptionEntry sub)
        {
#if ZLV_SMOKE_TEST
            if (_refreshSmokeIo is { } io) return RefreshSubscriptionCoreAsync(sub,io.Fetch,io.Save,io.Upsert);
#endif
            return RefreshSubscriptionCoreAsync(sub,FetchSubscriptionNodesAsync,
                rows => _settings.SaveServersAsync(rows, requireWrite: true),UpsertSubscriptionAsync);
        }

        private async Task<(string Url, bool Hwid)> RefreshSubscriptionCoreAsync(SubscriptionEntry sub,
            Func<SubscriptionEntry,Task<(List<ServerEntry>? entries,string? error)>> fetch,
            Func<IEnumerable<ServerEntry>,Task> save, Func<SubscriptionEntry,Task> upsert)
        {
            sub.IsBusy = true;
            sub.LastRefreshAttempt = DateTimeOffset.UtcNow;
            try
            {
                var urlAtFetch = sub.Url;
                var hwidAtFetch = sub.SendHwid;
                // Quotas and nodes form one candidate: do not advance old metadata on a failed fetch.
                SubscriptionEntry Candidate() => new() { Id=sub.Id, Name=sub.Name, Url=sub.Url, SendHwid=sub.SendHwid, Usage=sub.Usage };
                var candidate = Candidate();
                var (newEntries, error) = await fetch(candidate);

                // An edit can change the URL while the fetch is in flight — the edit's own
                // refetch is skipped by the id reservation, so this refresh carries it:
                // refetch until the result matches the URL the entry currently has, instead
                // of recording the old link's nodes and quota as a fresh fetch of the new one.
                while (!string.Equals(urlAtFetch, sub.Url, StringComparison.Ordinal) || hwidAtFetch != sub.SendHwid)
                {
                    urlAtFetch = sub.Url;
                    hwidAtFetch = sub.SendHwid;
                    // Same policy as CommitEditAsync: a different link is a different account.
                    // The superseded fetch may have written the old link's userinfo after the
                    // edit cleared it, and a provider that omits the header must not inherit it.
                    candidate = Candidate();
                    candidate.Usage = default;
                    (newEntries, error) = await fetch(candidate);
                }

                // Deleted — or replaced wholesale by a mid-session preset import — while the
                // fetch was in flight: applying the result would re-add the nodes as an orphan
                // group, and the finally's upsert would re-create (or overwrite) the settings
                // entry with pre-delete/pre-import state.
                if (!IsKnownSubscription(sub)) return (urlAtFetch, hwidAtFetch);

                if (newEntries == null)
                {
                    sub.LastError = Loc.Format("Subscription_UpdateFailed", error);
                    return (urlAtFetch, hwidAtFetch);
                }

                bool Current() => _settings?.ServerWritesSealed != true && IsKnownSubscription(sub) && string.Equals(urlAtFetch, sub.Url, StringComparison.Ordinal)
                    && hwidAtFetch == sub.SendHwid;
                bool applied = false, saved = false;
                await _serversWriteLock.WaitAsync();
                try
                {
                    if (!Current()) return (urlAtFetch, hwidAtFetch);
                    var removed = Servers.Where(s => s.SubscriptionId == sub.Id).ToList();
                    bool ActiveWouldDisappear() => IsProxyRunning && removed.Any(old => old.IsActive && !newEntries.Any(row => row.Id == old.Id));
                    // A refresh is not consent to switch the live tunnel to a different node.
                    bool ConcurrentSafe() => Current() && !ActiveWouldDisappear();
                    await SubscriptionReplacement.CommitAsync(removed, newEntries,
                        async rows =>
                        {
                            await save(Servers.Where(s => s.SubscriptionId != sub.Id).Concat(rows));
                            saved = true;
                        },
                        rows =>
                        {
                            var wasSelectedId = SelectedServer?.Id;
                            MutateServersInBatch(() =>
                            {
                                foreach (var s in removed) Servers.Remove(s);
                                foreach (var s in rows) Servers.Add(s);
                            });
                            if (wasSelectedId != null)
                                SelectedServer = Servers.FirstOrDefault(s => s.Id == wasSelectedId)
                                    ?? rows.FirstOrDefault() ?? Servers.FirstOrDefault();
                            sub.Usage = candidate.Usage;
                            sub.LastUpdated = DateTimeOffset.Now;
                            sub.LastError = null;
                            applied = true;
                        }, ConcurrentSafe);
                    // URL edit/delete while the atomic file write was pending: undo its staged
                    // snapshot on disk. The in-memory list has not been changed.
                    if (!applied && saved && _settings?.ServerWritesSealed != true) await save(Servers);
                    if (!applied && Current() && ActiveWouldDisappear()) throw new ActiveSubscriptionNodeRemovedException();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[Subscriptions] Refresh commit failed: {ex.GetType().Name}");
                    sub.LastError = Loc.Format("Subscription_UpdateFailed", Loc.GetString(ex is ActiveSubscriptionNodeRemovedException ? "Subscription_ActiveWouldDisappear" : ex is DamagedSubscriptionException ? "Subscription_DamagedData" : "Subscription_SaveFailed"));
                    return (urlAtFetch, hwidAtFetch);
                }
                finally { _serversWriteLock.Release(); }

                if (!applied) return (urlAtFetch, hwidAtFetch);
                ServersChanged?.Invoke(this, EventArgs.Empty);

                return (urlAtFetch, hwidAtFetch);
            }
            finally
            {
                try
                {
                    if (IsKnownSubscription(sub))
                        await upsert(sub);
                }
                finally
                {
                    // Cleared only after the upsert: the caller releases the id reservation
                    // synchronously right after this method returns, so the refresh button
                    // never shows enabled while a click on it would still hit the reservation.
                    sub.IsBusy = false;
                }
            }
        }

        private async Task EditSubscriptionAsync(SubscriptionEntry sub)
        {
            await UpsertSubscriptionAsync(sub);
            TrackKnownSubscription(sub);
            GroupNamesChanged?.Invoke();
            RebuildAll();
        }

        private async Task<bool> DeleteSubscriptionAsync(SubscriptionEntry sub)
        {
            if (IsSubscriptionLocked(sub.Id))
            {
                sub.LastError = L.Subscription_StopFirst_Delete;
                return false;
            }

            var removed = Servers.Where(s => s.SubscriptionId == sub.Id).ToList();
            MutateServersInBatch(() =>
            {
                foreach (var s in removed) Servers.Remove(s);
            }, rebuild: false);

            await RemoveSubscriptionAsync(sub.Id);
            _knownSubscriptions.RemoveAll(item =>
                string.Equals(item.Id, sub.Id, StringComparison.Ordinal));
            GroupNamesChanged?.Invoke();
            RebuildAll();

            if (SelectedServer != null && !Servers.Contains(SelectedServer))
                SelectedServer = Servers.FirstOrDefault();

            await SaveAsync();
            return true;
        }

        private bool IsSubscriptionLocked(string subscriptionId)
        {
            return IsProxyRunning && Servers.Any(s =>
                s.IsActive &&
                string.Equals(s.SubscriptionId, subscriptionId, StringComparison.Ordinal));
        }

        private async Task UpsertSubscriptionAsync(SubscriptionEntry sub)
        {
            await _settingsWriteLock.WaitAsync();
            try
            {
                var settings = await _settings.LoadSettingsAsync();
                settings.Subscriptions ??= new List<SubscriptionEntry>();

                var idx = settings.Subscriptions.FindIndex(s => s.Id == sub.Id);
                var snapshot = CloneForPersistence(sub);
                if (idx >= 0) settings.Subscriptions[idx] = snapshot;
                else          settings.Subscriptions.Add(snapshot);

                await _settings.SaveSettingsAsync(settings);
            }
            finally
            {
                _settingsWriteLock.Release();
            }
        }

        private async Task RemoveSubscriptionAsync(string subId)
        {
            await _settingsWriteLock.WaitAsync();
            try
            {
                var settings = await _settings.LoadSettingsAsync();
                if (settings.Subscriptions == null) return;
                settings.Subscriptions.RemoveAll(s => s.Id == subId);
                if (settings.Subscriptions.Count == 0) settings.Subscriptions = null;
                await _settings.SaveSettingsAsync(settings);
            }
            finally
            {
                _settingsWriteLock.Release();
            }
        }

        private void TrackKnownSubscription(SubscriptionEntry sub)
        {
            var index = _knownSubscriptions.FindIndex(item =>
                string.Equals(item.Id, sub.Id, StringComparison.Ordinal));
            if (index >= 0)
                _knownSubscriptions[index] = sub;
            else
                _knownSubscriptions.Add(sub);
        }

        private static SubscriptionEntry CloneForPersistence(SubscriptionEntry sub) => new()
        {
            Id          = sub.Id,
            Name        = sub.Name,
            Url         = sub.Url,
            SendHwid    = sub.SendHwid,
            LastUpdated = sub.LastUpdated,
            LastError   = sub.LastError,
            Usage       = sub.Usage,
            AutoRefreshIntervalMinutes = sub.AutoRefreshIntervalMinutes,
            LastRefreshAttempt = sub.LastRefreshAttempt,
        };

        // ── Add manual ────────────────────────────────────────────────────────

        [RelayCommand]
        private async Task AddManual()
        {
            var entry = await _dialogs.ShowEditServerDialogAsync(null);
            if (entry == null) return;

            Servers.Add(entry);
            SelectedServer = entry;
            await SaveAsync();
        }

        [RelayCommand]
        private async Task AddChainProxy()
        {
            var entry = await _dialogs.ShowChainProxyDialogAsync(Servers);
            if (entry == null) return;

            Servers.Add(entry);
            SelectedServer = entry;
            await SaveAsync();
        }

        // ── Edit ──────────────────────────────────────────────────────────────

        [RelayCommand]
        private async Task EditServer()
        {
            if (SelectedServer is null) return;
            if (HasMultipleSelectedServers) return;

            if (SelectedServer.IsChain)
            {
                var chainResult = await _dialogs.ShowChainProxyDialogAsync(Servers, SelectedServer);
                if (chainResult == null) return;

                await SaveAsync();
                return;
            }

            // Pass existing so dialog can pre-populate; dialog mutates and returns same ref on Primary
            var result = await _dialogs.ShowEditServerDialogAsync(SelectedServer);
            if (result == null) return;

            // result is the same object (mutated in-place by DialogService)
            await SaveAsync();
        }

        // ── Share ─────────────────────────────────────────────────────────────

        [RelayCommand]
        private async Task ShareServer()
        {
            if (SelectedServer is null) return;

            var link = NodeLinkSerializer.ToLink(SelectedServer);
            if (string.IsNullOrEmpty(link))
            {
                await _dialogs.ShowErrorAsync(L.Share_NotSupported, L.Share_NotSupportedMsg);
                return;
            }

            await _dialogs.ShowShareLinkDialogAsync(SelectedServer.Name, link);
        }

        // ── Favorite ─────────────────────────────────────────────────────────

        [RelayCommand]
        private async Task ToggleFavorite()
        {
            if (SelectedServer is null) return;
            var server = SelectedServer;
            var isFavoritesChip = SelectedChip?.Kind == ServerGroupChip.ChipKind.Favorites;
            server.IsFavorite = !server.IsFavorite;

            if (isFavoritesChip && !server.IsFavorite)
            {
                RebuildAll();
                // The current node is no longer in Favorites; select the first node after rebuilding.
                SelectedServer = VisibleServers.FirstOrDefault();
            }

            await SaveAsync();
        }

        // ── Remove ────────────────────────────────────────────────────────────

        [RelayCommand]
        private async Task RemoveServer()
        {
            var selectedServers = GetSelectedServersSnapshot();
            if (selectedServers.Count == 0) return;
            if (IsProxyRunning && selectedServers.Any(s => s.IsActive)) return;

            var isBatchDelete = selectedServers.Count > 1;
            var message = isBatchDelete
                ? Loc.Format("Confirm_DeleteBatchMsg", selectedServers.Count)
                : Loc.Format("Confirm_DeleteMsg", selectedServers[0].Name);

            var confirmed = await _dialogs.ShowConfirmationAsync(
                L.Confirm_DeleteTitle,
                message,
                L.Dialog_Delete,
                L.Dialog_Cancel,
                isDanger: true);
            if (!confirmed) return;

            ServerEntry? nextSelected;
            if (isBatchDelete)
            {
                var firstVisibleIdx = selectedServers
                    .Select(s => VisibleServers.IndexOf(s))
                    .Where(i => i >= 0)
                    .DefaultIfEmpty(0)
                    .Min();

                MutateServersInBatch(() =>
                {
                    foreach (var server in selectedServers)
                        Servers.Remove(server);
                });

                nextSelected = VisibleServers.Count > 0
                    ? VisibleServers[Math.Min(firstVisibleIdx, VisibleServers.Count - 1)]
                    : Servers.FirstOrDefault();
            }
            else
            {
                var toRemove = selectedServers[0];
                var idx      = Servers.IndexOf(toRemove);
                Servers.Remove(toRemove);

                nextSelected = Servers.Count > 0
                    ? Servers[Math.Max(0, idx - 1)]
                    : null;
            }

            SelectedServer = nextSelected;

            await SaveAsync();
        }
    }
}
