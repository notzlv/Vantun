using System;
using System.Linq;
using System.Threading.Tasks;
using XrayUI.Helpers;
using XrayUI.Models;

namespace XrayUI.ViewModels;

public sealed partial class ServerListViewModel
{
    // A concrete filter wins. Never fan out to all subscriptions, orphan groups, or ambiguous selections.
    private SubscriptionEntry? ToolbarSubscription
    {
        get
        {
            string? id;
            if (SelectedChip?.Kind == ServerGroupChip.ChipKind.Subscription) id = SelectedChip.SubscriptionId;
            else if (HasMultipleSelectedServers || SelectedChip?.Kind == ServerGroupChip.ChipKind.Ungrouped) return null;
            else if (SelectedServer != null) id = SelectedServer.SubscriptionId;
            else return _knownSubscriptions.Count == 1 ? _knownSubscriptions[0] : null;
            return string.IsNullOrEmpty(id) ? null : _knownSubscriptions.FirstOrDefault(s => s.Id == id);
        }
    }

    private bool _toolbarRefreshRunning;
    public bool IsToolbarRefreshBusy => _toolbarRefreshRunning ||
        (ToolbarSubscription is { } s && _refreshingSubscriptionIds.Contains(s.Id));
    private bool CanRefreshToolbarSubscription() => !IsToolbarRefreshBusy && ToolbarSubscription != null;
    public bool CanToolbarPing => !SmartEvaluationRunning && !IsTestingLatencies && VisibleServers.Any(CanRunServer);

    public string ToolbarRefreshHint => ToolbarSubscription is { } s
        ? Loc.Format("Toolbar_RefreshOne", SubscriptionLabel(s)) : Loc.GetString("Toolbar_SelectSub");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToolbarFeedbackVisibility))]
    public partial string ToolbarRefreshFeedback { get; private set; } = string.Empty;
    public Visibility ToolbarFeedbackVisibility => string.IsNullOrEmpty(ToolbarRefreshFeedback)
        ? Visibility.Collapsed : Visibility.Visible;

#if ZLV_SMOKE_TEST
    internal void ClearLivePingSmokeFeedback()=>ToolbarRefreshFeedback=string.Empty;
#endif
    private void NotifyToolbarState()
    {
        OnPropertyChanged(nameof(ToolbarRefreshHint));
        OnPropertyChanged(nameof(IsToolbarRefreshBusy));
        RefreshToolbarSubscriptionCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanRefreshToolbarSubscription))]
    private async Task RefreshToolbarSubscription()
    {
        if (!CanRefreshToolbarSubscription() || ToolbarSubscription is not { } selected) return;
        string name = SubscriptionLabel(selected);
        _toolbarRefreshRunning = true;
        ToolbarRefreshFeedback = string.Empty;
        NotifyToolbarState();
        try
        {
#if ZLV_SMOKE_TEST
            if (_toolbarSmokeRefresh != null) await _toolbarSmokeRefresh(selected);
            else
#endif
            await RefreshSubscriptionsAsync(new[] { selected });
            if (IsKnownSubscription(selected))
                ToolbarRefreshFeedback = Loc.Format(selected.HasError ? "Toolbar_RefreshFailed" : "Toolbar_Refreshed", name);
        }
        catch (Exception)
        {
            ToolbarRefreshFeedback = Loc.Format("Toolbar_RefreshFailed", name);
        }
        finally
        {
            _toolbarRefreshRunning = false;
            NotifyToolbarState();
        }
    }

#if ZLV_SMOKE_TEST
    private Func<SubscriptionEntry, Task>? _toolbarSmokeRefresh;

    internal static async Task<ServerListViewModel> CreateToolbarSmokeAsync()
    {
        var vm = new ServerListViewModel(null!, null!, null!, null!);
        if (vm.RefreshToolbarSubscriptionCommand.CanExecute(null) || vm.CanToolbarPing)
            throw new InvalidOperationException("Empty toolbar must disable its actions.");
        var a = new SubscriptionEntry { Id = "smoke-a", Name = "Demo A" };
        var b = new SubscriptionEntry { Id = "smoke-b", Name = "Demo B" };
        vm._knownSubscriptions.AddRange(new[] { a, b });
        vm.Servers.Add(new ServerEntry { Name = "Demo server", Host = "example.invalid", Port = 443, Protocol = "vless", SubscriptionId = a.Id });
        if (vm.RefreshToolbarSubscriptionCommand.CanExecute(null))
            throw new InvalidOperationException("Multiple subscriptions must not default to a bulk update.");
        vm.SelectedChip = vm.GroupChips.Single(c => c.SubscriptionId == a.Id);
        var gate = new TaskCompletionSource();
        int calls = 0;
        vm._toolbarSmokeRefresh = target =>
        {
            if (!ReferenceEquals(a, target)) throw new InvalidOperationException("Wrong subscription selected.");
            calls++; return gate.Task;
        };
        if (!vm.RefreshToolbarSubscriptionCommand.CanExecute(null) || !vm.CanToolbarPing)
            throw new InvalidOperationException("Selected demo subscription and server should enable actions.");
        var first = vm.RefreshToolbarSubscriptionCommand.ExecuteAsync(null);
        if (!vm.IsToolbarRefreshBusy || vm.RefreshToolbarSubscriptionCommand.CanExecute(null) || calls != 1)
            throw new InvalidOperationException("In-flight refresh must be busy and disabled.");
        gate.SetResult();
        await first;
        if (vm.IsToolbarRefreshBusy || calls != 1 || string.IsNullOrWhiteSpace(vm.ToolbarRefreshFeedback))
            throw new InvalidOperationException("The demo refresh did not finish normally.");
        vm.ToolbarRefreshFeedback = string.Empty;
        await VerifyRefreshPreservationSmokeAsync();
        // Keep the synthetic handler installed. No click in this fixture ever fetches a subscription.
        return vm;
    }
#endif
}
