#if ZLV_SMOKE_TEST
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Input;
using XrayUI.Helpers;
using XrayUI.Views;

namespace XrayUI;

public partial class App
{
    // Navigate via the actual VM commands and category selector. The window uses only
    // synthetic preferences and server names; no profile/network APIs are invoked.
    private static async Task VerifyTabRevealsAsync(Grid host,Border home,PersonalizeControl view,ComboBox picker,
        MainViewModel vm,NavigationReveal page,List<string> lines)
    {
        static void Check(bool value,string label) { if(!value) throw new InvalidOperationException("Tab transition: "+label); }
        var scroller=(FrameworkElement)view.FindName("SettingsScroller");
        var search=(TextBox)view.FindName("Search");
        var categories=view.CategoryReveal;
        bool old=MotionPolicy.ReduceMotion;
        try
        {
            MotionPolicy.ReduceMotion=false;
            await Task.Delay(300);
            var viewModel=view.ViewModel;
            int before=page.Starts;
            vm.GoBackCommand.Execute(null); await PerfLowTurn(host);
            Check(view.Visibility==Visibility.Collapsed && home.Visibility==Visibility.Visible,"back did not show home");
            vm.ControlPanel.ShowPersonalizeCommand.Execute(null); await PerfLowTurn(host);
            Check(ReferenceEquals(view.ViewModel,viewModel) && ReferenceEquals(view.FindName("Search"),search) &&
                ReferenceEquals(host.Children[1],view) && home.Visibility==Visibility.Collapsed && view.Visibility==Visibility.Visible,
                "settings or search control recreated, or outgoing content still visible");
            if(page.CanRun(home)) Check(page.Starts==before+2,"forward/back effects not both started");
            bool focused=picker.Focus(FocusState.Programmatic);
            int start=categories.Starts;
            picker.SelectedIndex=1; picker.SelectedIndex=2; picker.SelectedIndex=1;
            await PerfLowTurn(host);
            if(categories.CanRun(scroller)) Check(categories.Starts==start+3,"rapid category changes not retargeted");
            Check(!focused || ReferenceEquals(FocusManager.GetFocusedElement(view.XamlRoot),picker),"category focus moved");
            start=categories.Starts;
            search.Text="DNS"; await PerfLowTurn(host); search.Text=""; await PerfLowTurn(host);
            Check(categories.Starts==start && picker.SelectedIndex==1,"typing restarted reveal or reset category");
            await Task.Delay(350);
            Check(!page.IsActive && !categories.IsActive && view.Opacity==1 && scroller.Opacity==1 && view.IsHitTestVisible,
                "animation did not release opacity and leave controls interactive");
            picker.SelectedIndex=3;
            MotionPolicy.ReduceMotion=true;
            Check(!categories.IsActive && scroller.Opacity==1,"app veto did not snap in-flight fade");
            start=categories.Starts; picker.SelectedIndex=1;
            Check(start==categories.Starts,"reduce motion started animation");
            MotionPolicy.ReduceMotion=false; UiMotion.TestSystemVeto(true); picker.SelectedIndex=2;
            Check(start==categories.Starts,"system animation veto ignored");
            UiMotion.TestSystemVeto(false); categories.TestContrastVeto(true); picker.SelectedIndex=1;
            Check(start==categories.Starts && !categories.IsActive,"high contrast veto ignored");
            categories.TestContrastVeto(false);
            lines.Add("PASS tab navigation: home/settings + Back, retained controls, rapid category changes, no search-triggered fade, focus and hit targets stable.");
            lines.Add($"PASS animation gates: reduced motion, simulated system and contrast veto. Page starts total={page.Starts}; category starts total={categories.Starts}; host allows motion={page.CanRun(home)}.");
        }
        finally
        {
            categories.TestContrastVeto(false); UiMotion.TestSystemVeto(false);
            MotionPolicy.ReduceMotion=old; page.Stop(); categories.Stop();
        }
    }
}
#endif
