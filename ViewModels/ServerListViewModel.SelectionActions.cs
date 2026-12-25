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

        public event EventHandler? RevealSelectionRequested;

        public void RevealServer(ServerEntry server)
        {
            SearchQuery = string.Empty;
            if (!VisibleServers.Contains(server)) SelectAllGroup();
            SelectedServer = server;
            RevealSelectionRequested?.Invoke(this, EventArgs.Empty);
        }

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
