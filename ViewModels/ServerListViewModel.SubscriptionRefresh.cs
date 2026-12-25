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
    }
}
