#if ZLV_SMOKE_TEST
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using XrayUI.Helpers;
using XrayUI.Models;
using XrayUI.Views;

namespace XrayUI;

public partial class App
{
    // Use real bindings, search handler and buttons but only synthetic dependencies.
    // No HTTP requests, settings writes, UAC, startup task changes or VPN commands.
    private static async Task VerifySettingsModeSmokeAsync(Grid host, string log)
    {
        var settings=new AppSettings();
        settings.Preferences.PreferTun=true;
        settings.Preferences.AutoRecover=true;
        settings.Preferences.Probe="head";
        bool previousMotion=MotionPolicy.ReduceMotion;
        var vm=new PersonalizeViewModel(null!,null!,null!) { InterfaceSmokePreferences=settings.Preferences };
        vm.LoadDisplayOptions(settings);
        var control=new ControlPanelViewModel(null!,null!,null!,null!,null!,null!);
        var list=new ServerListViewModel(null!,null!,null!,null!);
        var view=new PersonalizeControl{ViewModel=vm,Control=control,Servers=list,Width=420,Height=580};
        var loaded=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        view.Loaded+=(_,_)=>loaded.TrySetResult();
        host.Children.Add(view);
        try
        {
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(10));
            async Task Settle()
            {
                var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                if(!view.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low,()=>ready.TrySetResult()))
                    throw new InvalidOperationException("Settings dispatcher closed.");
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            await Settle();
            var category=(ComboBox)view.FindName("CategoryPicker");
            var rail=(ListView)view.FindName("CategoryRail");
            var sections=(StackPanel)view.FindName("Sections");
            var picker=(ComboBox)view.FindName("AdvancedModePicker");
            var search=(TextBox)view.FindName("Search");
            var open=(Button)view.FindName("ShowAdvancedMatches");
            var hint=(FrameworkElement)view.FindName("AdvancedMatches");
            var empty=(TextBlock)view.FindName("NoMatches");

            FrameworkElement Section(string key)=>sections.Children.OfType<FrameworkElement>().Single(x=>x.Tag as string==key);
            void Check(bool ok,string context){if(!ok)throw new InvalidOperationException("Settings mode: "+context);}
            var initialNetwork=(control.IsTunMode,control.IsSystemProxyEnabled,control.RoutingMode,control.IsRunning,
                settings.TunMtu,settings.TunOutboundInterface,settings.TunIpv6Enabled,settings.TunLeakGuardEnabled,
                settings.Preferences.PreferTun,settings.Preferences.AutoRecover,settings.Preferences.Probe);
            Check(picker.SelectedIndex==0 && Section("Tun").Visibility==Visibility.Visible &&
                  Section("TunAdvanced").Visibility==Visibility.Collapsed && Section("Dns").Visibility==Visibility.Collapsed,"basic default");
            Check(category.Items.Count==5 && category.SelectedIndex==0 && category.Visibility==Visibility.Visible &&
                  rail.Visibility==Visibility.Collapsed && !view.Deferred.Theme && !view.Deferred.Subscriptions &&
                  !view.Deferred.Port && view.MaterializedProtocolPicker==null,"narrow category picker and deferred controls");
            category.SelectedIndex=1; await Settle();
            Check(Section("Theme").Visibility==Visibility.Visible && Section("Tun").Visibility==Visibility.Collapsed &&
                  view.Deferred.Theme && !view.Deferred.Colors,"appearance navigation");
            await VerifyWindowPalettePickerAsync(view, vm, Settle, log);
            var reduce=(ToggleSwitch)view.FindName("ReduceMotionToggle");
            category.SelectedIndex=2; await Settle();
            var manage=(Button)view.FindName("SubscriptionManagerButton");
            Check(manage!=null && Section("Subscriptions").Visibility==Visibility.Visible &&
                  ReferenceEquals(manage.Command,list.OpenSubscriptionsOnManagePageCommand),"real subscription manager command (not invoked)");
            category.SelectedIndex=3; await Settle();
            Check(Section("SecuritySummary").Visibility==Visibility.Visible && Section("Port").Visibility==Visibility.Collapsed &&
                  ((TextBlock)view.FindName("SecurityOverview")).Text.Length>0,"security overview in Basic");
            // Search from Security must find an Advanced DNS setting in Connection without switching the saved mode by itself.
            search.Text="FakeDNS";
            await Settle();
            Check(hint.Visibility==Visibility.Visible && Section("Dns").Visibility==Visibility.Collapsed &&
                  empty.Visibility==Visibility.Collapsed && !vm.AdvancedSettings,"advanced match in basic");
            var peer=new ButtonAutomationPeer(open);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            await Settle();
            Check(vm.AdvancedSettings && settings.Preferences.AdvancedSettings && picker.SelectedIndex==1 &&
                  search.Text=="FakeDNS" && Section("Dns").Visibility==Visibility.Visible && hint.Visibility==Visibility.Collapsed,
                  "explicit advanced transition preserves query");
            search.Text="unlikely-smoke-empty-8491"; await Settle();
            Check(empty.Visibility==Visibility.Visible && hint.Visibility==Visibility.Collapsed,"no matches");
            search.Text=""; await Settle();
            Check(category.SelectedIndex==3 && Section("SecuritySummary").Visibility==Visibility.Visible,"clearing search restores category");
            category.SelectedIndex=0; await Settle();
            Check(Section("TunAdvanced").Visibility==Visibility.Visible && Section("Profile").Visibility==Visibility.Visible,"advanced index");
            category.SelectedIndex=3; await Settle();
            Check(Section("Maintenance").Visibility==Visibility.Visible,"advanced maintenance visibility");
            await VerifyMaintenanceSmokeAsync(view,vm,control);
            File.AppendAllText(log,"PASS safe diagnostic UI, explicit fake clipboard, confirmation and disconnected/start ownership gates; synthetic proxy only.\n");
            category.SelectedIndex=4; await Settle();
            vm.SetLocalUsage(new UsageTotals(65,1,90000,2));
            await Settle();
            var usage=(TextBlock)view.FindName("SessionUsageSummary");
            Check(Section("Usage").Visibility==Visibility.Visible && usage.Text.Contains("0:01:05") && usage.Text.Contains("25:00:00"),
                "UTC aggregate day/week text, including over 24 hours");
            File.AppendAllText(log,"PASS aggregate usage in Advanced settings; synthetic day/week fixture only.\n");
            category.SelectedIndex=1; await Settle();
            reduce.IsOn=true; await Settle();
            Check(vm.ReduceMotion && settings.Preferences.ReduceMotion && !MotionPolicy.Allow(true),"reduced motion preference");
            picker.SelectedIndex=0; await Settle();
            Check(!vm.AdvancedSettings && !settings.Preferences.AdvancedSettings && Section("TunAdvanced").Visibility==Visibility.Collapsed,
                "return to basic");
            Check(Section("Usage").Visibility==Visibility.Collapsed && Section("Maintenance").Visibility==Visibility.Collapsed,"aggregates and maintenance belong in Advanced only");
            Check(!view.Deferred.Colors && !view.Deferred.Port && !view.Deferred.Maintenance,"Basic releases all deferred advanced bodies");
            view.Width=780; view.UpdateLayout(); await Settle();
            Check(rail.Visibility==Visibility.Visible && category.Visibility==Visibility.Collapsed && rail.SelectedIndex==1,"wide section rail");
            rail.SelectedIndex=2; await Settle();
            Check(category.SelectedIndex==2 && Section("Subscriptions").Visibility==Visibility.Visible,"keyboard-compatible rail selection");
            view.Width=300; view.UpdateLayout(); await Settle();
            Check(category.Visibility==Visibility.Visible && rail.Visibility==Visibility.Collapsed &&
                  category.SelectedIndex==2 && Grid.GetRow(picker)==1,"narrow stacked controls and preserved selection");
            File.AppendAllText(log,"PASS settings categories: five real sections, wide rail and narrow native picker, global search, subscription command identity, deferred materialization and preserved selections. Synthetic only.\n");
            var restored=new PersonalizeViewModel(null!,null!,null!);
            restored.LoadDisplayOptions(settings);
            Check(!restored.AdvancedSettings && restored.ReduceMotion,"mode and motion restored in fresh VM");
            Check(initialNetwork==(control.IsTunMode,control.IsSystemProxyEnabled,control.RoutingMode,control.IsRunning,
                settings.TunMtu,settings.TunOutboundInterface,settings.TunIpv6Enabled,settings.TunLeakGuardEnabled,
                settings.Preferences.PreferTun,settings.Preferences.AutoRecover,settings.Preferences.Probe),"network settings changed");
            File.AppendAllText(log,"PASS real Basic/Advanced settings controls, search-to-Advanced, no matches, persistence, reduced motion and unchanged synthetic network settings.\n");
        }
        finally { host.Children.Remove(view); list.Dispose(); MotionPolicy.ReduceMotion=previousMotion; }
    }
}
#endif
