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
    public sealed partial class ServerListViewModel
    {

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

        [ObservableProperty]
        public partial ObservableCollection<ServerEntry> Servers { get; set; }

        partial void OnServersChanging(ObservableCollection<ServerEntry> oldValue, ObservableCollection<ServerEntry> newValue)
        {
            _rowProjection.Invalidate();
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

        public IReadOnlyList<ServerEntry> SearchServers(string query)
        {
            if (string.Equals(_suggestionQuery,query,StringComparison.Ordinal)) return _suggestionRows;
            return VisibleServers
                .Where(s => !string.IsNullOrEmpty(s.Name) &&
                            s.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                .Take(MaxSearchSuggestions)
                .ToArray();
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
            _rowProjection.Invalidate();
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
            var scope=SelectedChip?.Kind;
            var source=_rowProjection.Order(Servers);
            var filtered=ServerRowProjection.Filter(source,query,scope==ServerGroupChip.ChipKind.Favorites,
                scope==ServerGroupChip.ChipKind.Ungrouped,scope==ServerGroupChip.ChipKind.Subscription ? SelectedChip?.SubscriptionId??"" : null);
            _suggestionQuery=searching?query:null;
            _suggestionRows=searching ? filtered.AsSpan(0,Math.Min(MaxSearchSuggestions,filtered.Length)).ToArray() : Array.Empty<ServerEntry>();
            IReadOnlyList<ServerEntry> ordered=SortMode switch
            {
                ServerSortMode.Active when CanSortByActive => ServerRowProjection.ActiveFirst(filtered),
                ServerSortMode.Protocol when SortDescending => filtered.OrderByDescending(s=>s.Protocol??"",StringComparer.OrdinalIgnoreCase).ToArray(),
                ServerSortMode.Protocol => filtered.OrderBy(s=>s.Protocol??"",StringComparer.OrdinalIgnoreCase).ToArray(),
                ServerSortMode.Latency => ServerRowProjection.ByLatency(filtered,SortDescending),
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

        /// <summary>
        /// Raised once whenever the known-subscription set changes — added, refreshed, renamed or
        /// deleted. A rename changes what a node's group is called without touching the node, so
        /// <see cref="ServerEntry"/> property notifications can't cover it; this is that signal.
        /// </summary>
        public event Action? GroupNamesChanged;
    }
}
