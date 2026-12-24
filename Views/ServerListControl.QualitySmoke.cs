#if ZLV_SMOKE_TEST
using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Automation;
using XrayUI.Helpers;

namespace XrayUI.Views;

public sealed partial class ServerListControl
{
    // Tests the real view and its compiled bindings; the host supplies a synthetic, in-memory VM.
    // No VPN start, probe, subscription fetch or local user settings are needed.
    internal async Task ExerciseQualityPanelAsync()
    {
        if (QualityExpander.IsExpanded) throw new InvalidOperationException("Quality panel should start collapsed.");
        QualityExpander.IsExpanded = true;
        await Settle();
        if (QualityProfileBox.Items.Count != 5 || QualityAutoSwitch.IsOn || ViewModel.SmartAutoEnabled ||
            !ReferenceEquals(FindQualityButton.Command, ViewModel.EvaluateQualityCommand) ||
            !ReferenceEquals(CancelQualityButton.Command, ViewModel.CancelQualityCommand))
            throw new InvalidOperationException("Smart selection controls are not correctly bound.");

        int previous = ViewModel.QualityProfileIndex;
        var selected = ViewModel.SelectedServer;
        var server = ViewModel.Servers.First();
        try
        {
            for (int i = 0; i < QualityProfileBox.Items.Count; i++)
            {
                QualityProfileBox.SelectedIndex = i;
                await Settle();
                if (ViewModel.QualityProfileIndex != i ||
                    QualityProfileBox.Items[i] is not ComboBoxItem { Content: string label } || string.IsNullOrWhiteSpace(label))
                    throw new InvalidOperationException("A profile label or its two-way binding is missing.");
            }
            QualityAutoSwitch.IsOn = true;
            await Settle();
            if (!ViewModel.SmartAutoEnabled || ViewModel.IsProxyRunning)
                throw new InvalidOperationException("Auto-select must not start a connection.");

            ViewModel.SelectedServer = server;
            await Settle();
            MenuFlyoutItem Exclusion() => CreateSelectedServerContextFlyout().Items.OfType<MenuFlyoutItem>()
                .Single(x => AutomationProperties.GetAutomationId(x) == "QualityToggleExclusion");
            var item = Exclusion();
            if (item.Text != Loc.GetString("Quality_Exclude") ||
                !ReferenceEquals(item.CommandParameter, server) || !ReferenceEquals(item.Command, ViewModel.ToggleAutoExclusionCommand) ||
                !item.Command.CanExecute(item.CommandParameter))
                throw new InvalidOperationException("Missing per-node smart selection action.");
            item.Command.Execute(item.CommandParameter);
            await Settle();
            if (!ViewModel.IsAutoExcluded(server) || Exclusion().Text != Loc.GetString("Quality_Include"))
                throw new InvalidOperationException("The selected node was not excluded.");
            // The real context action is the only override here. Merely selecting an
            // excluded row must not choose it or turn on the VPN.
            var manual = CreateSelectedServerContextFlyout().Items.OfType<MenuFlyoutItem>()
                .Single(x => AutomationProperties.GetAutomationId(x) == "QualityUseManualOnce");
            if (ViewModel.ResolveInteractiveQualityTarget() != null || manual.Text != Loc.GetString("Quality_UseOnce") ||
                !ReferenceEquals(manual.CommandParameter, server) || !manual.Command.CanExecute(server))
                throw new InvalidOperationException("Explicit one-time selection action unavailable.");
            manual.Command.Execute(manual.CommandParameter);
            if (!ReferenceEquals(ViewModel.ResolveInteractiveQualityTarget(), server) ||
                ViewModel.ResolveInteractiveQualityTarget() != null || ViewModel.IsProxyRunning)
                throw new InvalidOperationException("Explicit target was not honored exactly once without connecting.");

            var include = Exclusion();
            include.Command.Execute(include.CommandParameter);
            await Settle();
            if (ViewModel.IsAutoExcluded(server))
                throw new InvalidOperationException("Could not include the synthetic node again.");
        }
        finally
        {
            QualityAutoSwitch.IsOn = false;
            QualityProfileBox.SelectedIndex = previous;
            ViewModel.SelectedServer = selected;
            await Settle();
        }

        async Task Settle()
        {
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => ready.TrySetResult()))
                throw new InvalidOperationException("Quality UI dispatcher stopped.");
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    internal void CloseQualityPanelSmoke() => QualityExpander.IsExpanded = false;
}
#endif
