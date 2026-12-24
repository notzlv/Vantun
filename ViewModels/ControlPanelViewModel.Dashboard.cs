using System;
using System.Diagnostics;
using System.Linq;
using XrayUI.Models;

namespace XrayUI.ViewModels;

public partial class ControlPanelViewModel
{
    internal Func<ServerEntry, double?> ReadDashboardScore { get; set; } = _ => null;
    internal Func<string> ReadDashboardMethod { get; set; } = () => "real";
    internal long SessionStartedAt { get; private set; }
    private void TrackSessionClock(bool running) => SessionStartedAt = running ? Stopwatch.GetTimestamp() : 0;
#if ZLV_SMOKE_TEST
    internal void SetDashboardFixture(ServerEntry server)
    {
        ShutdownMonitor(); // fixture never starts a monitor or captures a real session
        _activeServer = server; _activeServerName = server.Name;
        ReadDashboardScore = _ => 75;
        IsRunning = true;
        SessionStartedAt = Stopwatch.GetTimestamp()-231*Stopwatch.Frequency;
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
