#if ZLV_SMOKE_TEST
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using XrayUI.Helpers;
using XrayUI.Models;
using XrayUI.Services;
using XrayUI.Views;

namespace XrayUI;

public partial class App
{
    private static bool IsSettingsNavSmoke => Array.Exists(Environment.GetCommandLineArgs(), a => a=="--test-settings-navigation");
    private async Task RunSettingsNavigationSmokeAsync()
    {
        var lines=new List<string>{"Synthetic settings navigation: 5000 rows; one cold and ten warm opens; UI command to WinUI layout + low-priority dispatcher turn. Not network or end-user wall time."};
        string file=Path.Combine(AppContext.BaseDirectory,"settings-nav-smoke.log");
        try
        {
            var host=new Grid{Width=460,Height=650,RequestedTheme=ElementTheme.Dark};
            _window=new Window{Title="Vantun synthetic settings test",Content=host};
            _window.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(-32000,-32000,520,720));
            _window.Activate();
            var vm=new MainViewModel(null!,null!,new XrayService(),null!,null!,null!);
            vm.Personalize.InterfaceSmokePreferences=new AppSettings().Preferences;
            int colorEvents=0;
            for(int i=0;i<5000;i++)
            {
                var s=new ServerEntry{Id="settings-"+i,Name="Synthetic "+i,Host="example.invalid",Port=443,Protocol="vless"};
                s.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(ServerEntry.Protocol))colorEvents++;};
                vm.ServerList.Servers.Add(s); // no InitializeAsync: no disk, live profiles, tray or network
            }
            PersonalizeControl? view=null;
            vm.PropertyChanged+=(_,e)=>
            {
                if(e.PropertyName!=nameof(MainViewModel.PersonalizeVisibility))return;
                if(view==null && vm.PersonalizeVisibility==Visibility.Visible)
                {
                    view=new(){ViewModel=vm.Personalize,Control=vm.ControlPanel,Servers=vm.ServerList};
                    host.Children.Add(view);
                }
                if(view!=null)view.Visibility=vm.PersonalizeVisibility;
            };
            await PerfLowTurn(host);
            var ms=new List<double>();
            for(int i=0;i<11;i++)
            {
                int before=colorEvents;
                long start=Stopwatch.GetTimestamp();
                vm.ControlPanel.ShowPersonalizeCommand.Execute(null);
                host.UpdateLayout(); await PerfLowTurn(host);host.UpdateLayout();
                double ready=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if(view?.IsLoaded!=true || view.Visibility!=Visibility.Visible || view.ActualHeight<=0 ||
                    view.FindName("Search") is not TextBox{IsLoaded:true} || vm.PersonalizeVisibility!=Visibility.Visible)
                    throw new InvalidOperationException("Settings did not become ready.");
                lines.Add($"open={i}; ready_ms={F(ready)}; protocol_notices={colorEvents-before}");
                if(i!=0)ms.Add(ready);
                vm.GoBackCommand.Execute(null);host.UpdateLayout();await PerfLowTurn(host);
                if(view.Visibility!=Visibility.Collapsed)throw new InvalidOperationException("Back did not hide settings.");
            }
            lines.Add($"warm_p50_ms={F(Quantile(ms,.5))}; warm_p95_ms={F(Quantile(ms,.95))}");
            lines.Add("protocol_notices="+colorEvents);
            if(colorEvents!=0) throw new InvalidOperationException("Opening settings rebroadcast unchanged protocol colors.");
            vm.ServerList.Dispose();
            lines.Add("result=PASS");
        }
        catch(Exception e){lines.Add("result=FAIL");lines.Add(e.ToString());}
        finally{File.WriteAllLines(file,lines);Exit();}
    }
}
#endif