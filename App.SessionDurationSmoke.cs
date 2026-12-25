#if ZLV_SMOKE_TEST
using System;
using System.IO;
using System.Threading.Tasks;
using XrayUI.Models;
using XrayUI.Views;

namespace XrayUI;

public partial class App
{
    // Test the production single-second WinUI DispatcherQueueTimer on a rendered
    // dashboard. The clock is fake, the timer and label are not. No real process runs.
    private static async Task VerifySessionDurationAsync(ControlPanelControl view,ControlPanelViewModel vm,string log)
    {
        var label=(TextBlock)view.FindName("TimeMetric");
        var metrics=(Grid)view.FindName("SessionMetrics");
        var clock=vm.SmokeClock!;var owner=vm.SmokeClockOwner!;
        var slot=label.TransformToVisual(metrics).TransformBounds(new Windows.Foundation.Rect(0,0,label.ActualWidth,label.ActualHeight));
        if(slot.X < -1 || slot.Right>metrics.ActualWidth+1 || label.ActualWidth<=0)
            throw new InvalidOperationException("Clock overflows compact dashboard.");
        var score=vm.ReadDashboardScore; int expensive=0;
        vm.ReadDashboardScore=s=>{expensive++;return score(s);};
        try
        {
            string baseline=label.Text;
            vm.SmokeAwakeTime+=TimeSpan.FromSeconds(1);
            // No call to UpdateSession: only the actual registered timer can advance the label here.
            var timeout=System.Diagnostics.Stopwatch.StartNew();
            while(label.Text==baseline && timeout.Elapsed<TimeSpan.FromSeconds(5)) await Task.Delay(60);
            if(label.Text!="00:03:52" || expensive!=0) throw new InvalidOperationException("Visible clock did not tick independently of expensive session metrics: "+label.Text+" score="+expensive);
            vm.SmokeAwakeTime+=TimeSpan.FromSeconds(1); timeout.Restart();
            while(label.Text=="00:03:52" && timeout.Elapsed<TimeSpan.FromSeconds(5)) await Task.Delay(60);
            if(label.Text!="00:03:53" || expensive!=0) throw new InvalidOperationException("Second visible clock tick failed: "+label.Text);
            view.SetDashboardRendering(false); vm.SmokeAwakeTime+=TimeSpan.FromSeconds(27);
            if(view.IsSessionTimerRunning) throw new InvalidOperationException("Hidden clock still ticking.");
            view.SetDashboardRendering(true);
            if(label.Text!="00:04:20" || !view.IsSessionTimerRunning) throw new InvalidOperationException("Returning to dashboard reset/lost the clock.");
            clock.Power(4);vm.SmokeAwakeTime+=TimeSpan.FromHours(5);clock.Power(18);
            vm.SmokeAwakeTime+=TimeSpan.FromSeconds(1);
            vm.NotifySmokeClockChanged();
            if(label.Text!="00:04:21") throw new InvalidOperationException("Observed suspend counted as connected time.");
            clock.End(owner);vm.NotifySmokeClockChanged();
            if(label.Text!=CoreSessionDuration.Format(null) || view.IsSessionTimerRunning) throw new InvalidOperationException("Dead core clock continued.");
            var next=new object();clock.Starting(next);vm.NotifySmokeClockChanged();
            if(view.IsSessionTimerRunning) throw new InvalidOperationException("Unconfirmed reconnect started clock.");
            clock.Confirm(next);vm.NotifySmokeClockChanged();clock.End(owner);
            if(label.Text!="00:00:00" || !view.IsSessionTimerRunning) throw new InvalidOperationException("Ready reconnect did not start new epoch.");
            File.AppendAllText(log,"PASS actual 1s clock tick; no country/score/ping refresh from tick; compact bounds; hidden/return, synthetic suspend, stop and same-node reconnect.\n");
        }
        finally { vm.ReadDashboardScore=score; }
    }
}
#endif
