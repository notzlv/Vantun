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
    }
}
