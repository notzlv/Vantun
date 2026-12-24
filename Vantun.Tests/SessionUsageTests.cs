using System.Text.Json;
using XrayUI.Models;
using XrayUI.Services;

namespace XrayUI.Tests;

public sealed class SessionUsageTests
{
    private static readonly DateTimeOffset Base=new(2026,1,1,12,0,0,TimeSpan.Zero);
    private static TimeSpan S(double sec)=>TimeSpan.FromSeconds(sec);
    [Fact]
    public void CountsOnlyObservedActiveIntervalsAndNoExtraTimeFromDuplicateChanges()
    {
        var u=new SessionUsage();
        u.Observe(false,Base,S(0));
        u.Observe(true,Base.AddSeconds(15),S(15));
        u.Observe(true,Base.AddSeconds(45),S(45));
        u.Observe(true,Base.AddSeconds(45),S(45));
        u.Observe(false,Base.AddSeconds(60),S(60));
        u.Observe(false,Base.AddHours(15),S(54000));
        Assert.Equal(45L,u.Totals(Base).TodaySeconds);
        Assert.Equal(45L,u.Totals(Base.AddHours(15)).WeekSeconds);
    }
    [Fact]
    public void UtcMidnightSplitsElapsedTimeAndUsesUtcRatherThanLocalOffset()
    {
        var start=new DateTimeOffset(2026,1,2,2,59,40,TimeSpan.FromHours(3));
        var end=start.AddSeconds(50);
        var u=new SessionUsage(); u.Observe(true,start,S(0));u.Observe(false,end,S(50));
        Assert.Equal(30L,u.Totals(end).TodaySeconds);
        Assert.Equal(50L,u.Totals(end).WeekSeconds);
    }
    [Fact]
    public void WallClockCorrectionLongSleepAndUncertainExitNeverInflateDuration()
    {
        var u=new SessionUsage(); u.Observe(true,Base,S(0));
        u.Observe(true,Base.AddSeconds(60),S(60));
        u.Observe(true,Base.AddHours(3),S(61)); // wall clock jumped
        u.Observe(true,Base.AddHours(3).AddSeconds(30),S(91));
        u.Observe(true,Base.AddHours(8).AddSeconds(30),S(18091)); // suspended
        u.Observe(false,Base.AddHours(8).AddSeconds(60),S(18121),creditPrevious:false);
        Assert.Equal(90L,u.Totals(Base.AddHours(8).AddSeconds(60)).WeekSeconds);
    }
    [Fact]
    public void MonotonicTimeIsAuthoritativeWithinClockDriftTolerance()
    {
        var u=new SessionUsage(); u.Observe(true,Base,S(10));
        u.Observe(true,Base.AddSeconds(11),S(20));
        u.Observe(false,Base.AddSeconds(10),S(19)); // stale event must not turn a newer session off
        u.Observe(false,Base.AddSeconds(21),S(30));
        Assert.Equal(20L,u.Totals(Base).TodaySeconds);
    }
    [Fact]
    public void ExplicitSuspendAndResumeExcludeEvenAShortSleep()
    {
        var u=new SessionUsage();
        u.Observe(true,Base,S(0)); u.Observe(false,Base.AddSeconds(10),S(10));
        u.Observe(false,Base.AddSeconds(40),S(40),creditPrevious:false); u.Observe(true,Base.AddSeconds(40),S(40));
        u.Observe(false,Base.AddSeconds(45),S(45));
        Assert.Equal(15L,u.Totals(Base).TodaySeconds);
    }
    [Fact]
    public void CrashDoesNotResumeAnOpenIntervalFromAnotherProcess()
    {
        var u=new SessionUsage(); u.Observe(true,Base,S(0)); u.Observe(true,Base.AddMinutes(1),S(60));
        var restarted=SessionUsage.FromJson(u.ToJson(Base.AddMinutes(1)),Base.AddHours(2))!;
        restarted.Observe(false,Base.AddHours(2),S(0));
        Assert.Equal(60L,restarted.Totals(Base.AddHours(2)).WeekSeconds);
        restarted.RecoveryConfirmed(Base.AddHours(2));
        Assert.Equal(0,restarted.Totals(Base.AddHours(2)).WeekRecoveries);
    }
    [Fact]
    public void CountOnlyACompletedRestartFollowedByPositiveHealthAndOnlyOnce()
    {
        var p=new RecoveryConfirmation();
        Assert.False(p.Observe(true)); Assert.False(p.Observe(false));
        p.Restarted();Assert.False(p.Observe(false));p.Restarted();
        Assert.True(p.Observe(true)); Assert.False(p.Observe(true));
        p.Restarted();Assert.True(p.Observe(true));
        var u=new SessionUsage();
        u.RecoveryConfirmed(Base); Assert.Equal(0,u.Totals(Base).TodayRecoveries);
        u.Observe(true,Base,S(0));u.RecoveryConfirmed(Base);u.Observe(false,Base.AddSeconds(1),S(1));
        u.RecoveryConfirmed(Base);Assert.Equal(1,u.Totals(Base).TodayRecoveries);
    }
    [Fact]
    public void PersistOnlySevenDayBucketsContainingCoarseIntegerTotals()
    {
        var u=new SessionUsage();
        for(int i=0;i<10;i++)
        {
            var day=Base.AddDays(i);
            u.Observe(true,day,S(i*86400));u.RecoveryConfirmed(day);u.Observe(false,day.AddSeconds(5),S(i*86400+5));
        }
        var end=Base.AddDays(9); var json=u.ToJson(end);
        Assert.True(json.Length<SessionUsage.MaxFileBytes);
        using var doc=JsonDocument.Parse(json);
        Assert.Equal(new[]{"v","days"},doc.RootElement.EnumerateObject().Select(x=>x.Name).ToArray());
        var rows=doc.RootElement.GetProperty("days");Assert.Equal(7,rows.GetArrayLength());
        Assert.All(rows.EnumerateArray(),r=>{Assert.Equal(3,r.GetArrayLength());Assert.All(r.EnumerateArray(),n=>Assert.Equal(JsonValueKind.Number,n.ValueKind));});
        var read=SessionUsage.FromJson(json,end)!;Assert.Equal(new UsageTotals(5,1,35,7),read.Totals(end));
        Assert.Equal(new UsageTotals(0,0,0,0),read.Totals(end.AddDays(7)));
    }
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"v\":2,\"days\":[]}")]
    [InlineData("{\"v\":1,\"days\":[[10,999999,0]]}")]
    [InlineData("{\"v\":1,\"days\":[[10,1,0],[10,1,0]]}")]
    [InlineData("{\"v\":1,\"days\":[[\"private\",9,2]]}")]
    [InlineData("{\"v\":1,\"days\":[],\"node\":1}")]
    [InlineData("{\"v\":1,\"days\":[[10,1,-1]]}")]
    public void RejectsUnknownAndCorruptData(string json) => Assert.Null(SessionUsage.FromJson(json,Base));
}
