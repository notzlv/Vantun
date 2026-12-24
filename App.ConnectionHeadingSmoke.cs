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
        internal void SetHeadingSmokeState(string state)
        {
            if (state=="starting") BeginDashboardWork(DashboardWork.Start);
            else if (state=="retry") BeginDashboardWork(DashboardWork.Recover);
            else if (state=="stopping") BeginDashboardWork(DashboardWork.Stop);
            else if (state=="failed") MarkDashboardFailed();
            else IsReapplying=false;
        }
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
                var heading = (TextBlock)panel.FindName("SessionHeading");
                var button = (Microsoft.UI.Xaml.Controls.Primitives.ToggleButton)panel.FindName("ConnectAction");
                var mode = (DropDownButton)panel.FindName("ConnectionModePicker");
                var lockedLabel=(TextBlock)panel.FindName("LockedModeLabel");
                async Task Expect(string text, bool locked)
                {
                    panel.UpdateLayout(); await Task.Delay(80); panel.UpdateLayout();
                    if (heading.Text!=text || (locked && (mode.IsEnabled || lockedLabel.Visibility!=Visibility.Visible || lockedLabel.Text!=vm.DashboardModeName)) || (vm.IsReapplying && button.IsEnabled))
                        throw new InvalidOperationException($"Connection interlock/state expected=[{text}] actual=[{heading.Text}] VM=[{vm.ConnectionHeading}] locked={locked} modeEnabled={mode.IsEnabled} running={vm.IsRunning} applying={vm.IsReapplying} actionEnabled={button.IsEnabled}");
                }
                await Expect(Loc.GetString("PreviewConnection_Disconnected"),false);
                vm.SetHeadingSmokeState("starting"); await Expect(Loc.GetString("PreviewConnection_Starting"),true);
                vm.IsRunning=true; vm.SetHeadingSmokeState("idle"); await Expect(L.TrayPanel_Connected,true);
                vm.SetHeadingSmokeState("retry"); await Expect(Loc.GetString("PreviewConnection_Reconnecting"),true);
                vm.SetHeadingSmokeState("stopping"); await Expect(Loc.GetString("PreviewConnection_Stopping"),true);
                vm.IsRunning=false; vm.SetHeadingSmokeState("idle"); await Expect(Loc.GetString("PreviewConnection_Disconnected"),false);
                vm.SetHeadingSmokeState("failed"); await Expect(Loc.GetString("PreviewConnection_Failed"),false);
                if (button.Width!=140 || !mode.IsEnabled || mode.Content?.ToString()!=Loc.GetString("PreviewConnection_SystemProxy"))
                    throw new InvalidOperationException("Stable action/mode caption failed.");
                vm.IsSystemProxyEnabled=false;
                await Task.Yield();
                if (mode.Content?.ToString()!=Loc.GetString("PreviewConnection_ManualProxy"))
                    throw new InvalidOperationException("Manual proxy advertised as system proxy.");
                File.AppendAllText(log, "PASS live connection heading: disconnected, starting, connected, reconnecting, stopping, failed. Manual vs system proxy and disabled mode during a session. Synthetic VM only.\n");
            }
            finally { host.Children.Remove(panel); }
        }
    }
}
#endif
