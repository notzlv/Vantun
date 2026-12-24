#if ZLV_SMOKE_TEST
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Media;
using XrayUI.Helpers;
using XrayUI.Views;

namespace XrayUI.ViewModels
{
    public partial class ControlPanelViewModel
    {
        // Only present in the smoke build. Never executes a connection/reapply command.
        internal void SetReapplyingForHeadingSmoke(bool value) => IsReapplying = value;
    }
}

namespace XrayUI
{
    public partial class App
    {
        private static async Task VerifyConnectionHeadingSmokeAsync(Grid host, string log)
        {
            // All services and the active node remain null. MonitorSession returns before starting a task.
            var vm = new ControlPanelViewModel(null!, null!, null!, null!, null!, null!);
            var panel = new ControlPanelControl { ViewModel = vm, IsHitTestVisible = false };
            var loaded = new TaskCompletionSource();
            panel.Loaded += (_, _) => loaded.TrySetResult();
            host.Children.Add(panel);
            try
            {
                await loaded.Task.WaitAsync(TimeSpan.FromSeconds(10));
                string neutral = Loc.GetString("ControlPanel_ConnectionHeading"), connected = L.TrayPanel_Connected;
                if (string.IsNullOrWhiteSpace(neutral) || string.IsNullOrWhiteSpace(connected) || neutral == connected)
                    throw new InvalidOperationException("Distinct connection heading translations required.");
                static IEnumerable<TextBlock> TextNodes(DependencyObject node)
                {
                    if (node is TextBlock text) yield return text;
                    for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                        foreach (var child in TextNodes(VisualTreeHelper.GetChild(node, i))) yield return child;
                }
                // Verify a single real rendered element all the way through, not just VM strings.
                var heading = TextNodes(panel).Single(t => t.Text == neutral);
                async Task Expect(string expected, string state)
                {
                    await Task.Yield();
                    if (heading.Text != expected)
                        throw new InvalidOperationException("Connection heading incorrect during " + state);
                }
                vm.IsRunning = true;
                await Expect(connected, "connected");
                vm.SetReapplyingForHeadingSmoke(true);
                await Expect(neutral, "reapplying");
                vm.SetReapplyingForHeadingSmoke(false);
                await Expect(connected, "reapplied");
                vm.IsRunning = false;
                await Expect(neutral, "disconnected");
                File.AppendAllText(log, "PASS live connection heading: disconnected, connected, reapplying, reconnected, disconnected. Synthetic VM only.\n");
            }
            finally { host.Children.Remove(panel); }
        }
    }
}
#endif
