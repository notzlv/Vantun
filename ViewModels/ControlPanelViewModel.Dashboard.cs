using System;
using System.Linq;
using XrayUI.Models;

namespace XrayUI.ViewModels;

public partial class ControlPanelViewModel
{
    internal Func<ServerEntry, double?> ReadDashboardScore { get; set; } = _ => null;
    internal Func<string> ReadDashboardMethod { get; set; } = () => "real";
    internal TimeSpan? DashboardSessionElapsed
    {
        get
        {
            if(!IsRunning) return null;
#if ZLV_SMOKE_TEST
            if(SmokeClock!=null) return SmokeClock.Elapsed;
#endif
            return _xray?.SessionDuration.Elapsed;
        }
    }
#if ZLV_SMOKE_TEST
    internal TimeSpan SmokeAwakeTime {get;set;}
    internal CoreSessionDuration? SmokeClock {get;private set;}
    internal object? SmokeClockOwner {get;private set;}
    internal void NotifySmokeClockChanged()=>OnPropertyChanged(nameof(StatusText));
    internal void SetDashboardFixture(ServerEntry server)
    {
        ShutdownMonitor(); // fixture never starts a monitor or captures a real session
        _activeServer = server; _activeServerName = server.Name;
        ReadDashboardScore = _ => 75;
        IsRunning = true;
        SmokeAwakeTime=TimeSpan.Zero;
        SmokeClock=new(()=>SmokeAwakeTime); SmokeClockOwner=new object();
        SmokeClock.Starting(SmokeClockOwner); SmokeClock.Confirm(SmokeClockOwner); SmokeAwakeTime=TimeSpan.FromSeconds(231);
    }
#endif
}

public sealed partial class ServerListViewModel
{
    internal double? ReadDashboardScore(ServerEntry server)
    {
        if (!_qualityReady || !Servers.Contains(server)) return null;
        var key = KeyFor(server,MapNodes(Servers));
        var now = DateTimeOffset.UtcNow;
        var score = _quality.Rank(new[]{key}, QualityProfile.Balanced, now).FirstOrDefault();
        return score != null && now-score.LastProxySuccess <= TimeSpan.FromHours(2) ? score.Score : null;
    }
}
