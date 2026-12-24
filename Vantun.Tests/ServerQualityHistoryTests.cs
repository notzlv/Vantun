using XrayUI.Models;

namespace XrayUI.Tests;

public class ServerQualityHistoryTests
{
    private static readonly DateTimeOffset T = new(2025, 2, 1, 12, 0, 0, TimeSpan.Zero);
    private static ServerQualityHistory Pair(int a=50, int b=80)
    {
        var h=new ServerQualityHistory();
        for (int i=0;i<4;i++)
        {h.RecordProxyProbe("a","real",a,T.AddMinutes(-i)); h.RecordProxyProbe("b","real",b,T.AddMinutes(-i));}
        return h;
    }

    [Fact] public void OnlySuccessfulProxyChecksCreateEligibleCandidates()
    {
        var h=new ServerQualityHistory();
        foreach(var m in new[]{"connect","icmp","GET","unknown"}) h.RecordProxyProbe("a",m,1,T);
        h.RecordConnection("a",true,T);h.RecordThroughput("a",1000000,T);h.RecordAiAccess("a",true,T);
        h.RecordProxyProbe("b","head",-2,T);
        var d=h.Decide(["a","b"],QualityProfile.Latency,"a",T,T);
        Assert.Null(d.SelectedId);Assert.False(d.ShouldSwitch);Assert.Empty(d.Backups);
    }
    [Fact] public void PreferredGetAndFallbackHeadAreLabeledAndNeverAveraged()
    {
        var h=new ServerQualityHistory();h.RecordProxyProbe("a","real",600,T.AddHours(-2));
        h.RecordProxyProbe("a","head",10,T);
        var a=Assert.Single(h.Rank(["a","a"],QualityProfile.Latency,T));
        Assert.Equal("real",a.ProbeMode);Assert.Equal(600,a.ProxyLatencyMs);
        h.RecordProxyProbe("a","head",10,T.AddHours(25));
        var b=Assert.Single(h.Rank(["a"],QualityProfile.Latency,T.AddHours(25)));
        Assert.Equal("head",b.ProbeMode);Assert.Equal(10,b.ProxyLatencyMs);
    }
    [Fact] public void UnavailableHeadCannotPoisonGoodGetReliabilityOrCauseFailover()
    {
        var h=Pair(); var baseline=h.Rank(["a"],QualityProfile.Stability,T)[0];
        h.RecordProxyProbe("a","head",-2,T);h.RecordProxyProbe("a","head",-2,T);
        var unchanged=Assert.Single(h.Rank(["a"],QualityProfile.Stability,T));
        Assert.Equal("real",unchanged.ProbeMode);Assert.Equal(baseline,unchanged);
    }
    [Fact] public void FreshEvidenceMattersAndStaleFutureSamplesAreNotEligible()
    {
        var h=new ServerQualityHistory();h.RecordProxyProbe("old","real",75,T.AddHours(-32));
        h.RecordProxyProbe("fresh","real",75,T);h.RecordProxyProbe("stale","real",1,T.AddDays(-4));
        h.RecordProxyProbe("future","real",1,T.AddHours(1));
        var ranked=h.Rank(["stale","future","old","fresh"],QualityProfile.Balanced,T);
        Assert.Equal(new[]{"fresh","old"},ranked.Select(x=>x.Id));
    }
    [Fact] public void ComparableRecentMeasuredSpeedChangesBalancedOrderButUnknownIsUnchanged()
    {
        var h=Pair(60,60);
        for(int i=0;i<4;i++) h.RecordProxyProbe("c","real",60,T.AddMinutes(-i));
        var original=h.Rank(["a","b","c"],QualityProfile.Balanced,T);
        Assert.All(original,x=>Assert.False(x.SpeedCompared));
        h.RecordThroughput("a",1e6,T.AddMinutes(-4));
        var single=h.Rank(["a","b","c"],QualityProfile.Balanced,T);
        Assert.All(single,x=>Assert.False(x.SpeedCompared));
        Assert.Equal(original.Select(x=>x.Score),single.Select(x=>x.Score));
        h.RecordThroughput("b",9e6,T);
        var ranked=h.Rank(["a","b","c"],QualityProfile.Balanced,T);
        Assert.Equal("b",ranked[0].Id);
        Assert.True(ranked.Single(x=>x.Id=="a").SpeedCompared);
        Assert.True(ranked.Single(x=>x.Id=="b").SpeedCompared);
        var aiFallback=h.Rank(["a","b","c"],QualityProfile.AI,T);
        Assert.Equal(ranked.Select(x=>(x.Id,x.Score)),aiFallback.Select(x=>(x.Id,x.Score)));
        var untested=ranked.Single(x=>x.Id=="c");
        Assert.False(untested.SpeedCompared);Assert.Null(untested.BytesPerSecond);
        Assert.Equal(original.Single(x=>x.Id=="c").Score,untested.Score);
    }
    [Fact] public void BalancedUsesBaselineForStaleOrNonComparableSpeedWindows()
    {
        var h=Pair(60,60);
        h.RecordThroughput("a",1e6,T.AddMinutes(-45));h.RecordThroughput("b",9e6,T);
        var separated=h.Rank(["a","b"],QualityProfile.Balanced,T);
        Assert.All(separated,x=>Assert.False(x.SpeedCompared));
        h.RecordThroughput("a",1e6,T);h.RecordThroughput("b",9e6,T);
        var old=h.Rank(["a","b"],QualityProfile.Balanced,T.AddHours(3));
        Assert.All(old,x=>Assert.False(x.SpeedCompared));
    }
    [Fact] public void MeasuredSpeedTakesPriorityOnlyWhenAvailable()
    {
        var h=Pair();var fallback=h.Rank(["a","b"],QualityProfile.Speed,T);
        Assert.All(fallback,x=>{Assert.Null(x.BytesPerSecond);Assert.Equal(QualityProfile.Balanced,x.UsedProfile);});
        h.RecordThroughput("b",5e6,T);h.RecordThroughput("a",0,T);h.RecordThroughput("a",double.NaN,T);
        h.RecordThroughput("a",double.PositiveInfinity,T);
        var r=h.Rank(["a","b"],QualityProfile.Speed,T);
        Assert.Equal("b",r[0].Id);Assert.Equal(5e6,r[0].BytesPerSecond);Assert.Equal(QualityProfile.Speed,r[0].UsedProfile);
        Assert.Null(r[1].BytesPerSecond);Assert.Equal(QualityProfile.Balanced,r[1].UsedProfile);
        Assert.All(h.Rank(["a","b"],QualityProfile.Speed,T.AddHours(25)), x=>Assert.Equal(QualityProfile.Balanced,x.UsedProfile));
    }
    [Fact] public void AiNeedsFreshExplicitEvidenceAndDoesNotInterpretAnHttpHomePage()
    {
        var h=Pair();h.RecordAiAccess("b",true,T);
        var r=h.Rank(["a","b"],QualityProfile.AI,T);
        Assert.Equal("b",r[0].Id);Assert.True(r[0].AiAvailable);Assert.Null(r[1].AiAvailable);
        Assert.Equal(QualityProfile.Balanced,r[1].UsedProfile);
        h.RecordAiAccess("b",false,T.AddSeconds(1));
        var only=Assert.Single(h.Rank(["a","b"],QualityProfile.AI,T.AddSeconds(1)));
        Assert.Equal("a",only.Id);
        Assert.All(h.Rank(["a","b"],QualityProfile.AI,T.AddHours(25)), x=>Assert.Equal(QualityProfile.Balanced,x.UsedProfile));
    }
    [Fact] public void StabilityCountsRealErrorsAndFailuresReduceConfidence()
    {
        var h=Pair(65,65);h.RecordConnection("a",false,T.AddSeconds(-10));
        var r=h.Rank(["a","b"],QualityProfile.Stability,T);
        Assert.Equal("b",r[0].Id);Assert.Equal(1.0,r[0].SuccessRate);
        Assert.InRange(r[1].SuccessRate,0.0,0.99);Assert.True(r[0].Score>r[1].Score);
    }
    [Fact] public void ConsecutiveFailuresOverrideCooldownButTimeoutIsNotForever()
    {
        var h=Pair();h.RecordProxyProbe("a","real",-1,T.AddSeconds(1));
        h.RecordProxyProbe("a","real",-2,T.AddSeconds(2));
        h.RecordConnection("a",true,T.AddSeconds(3)); // A local process starting isn't a recovered proxy.
        var d=h.Decide(["a","b"],QualityProfile.Balanced,"a",T,T.AddSeconds(3));
        Assert.True(d.ShouldSwitch);Assert.Equal("b",d.SelectedId);Assert.Equal("current-ineligible",d.Reason);
        Assert.Contains(h.Rank(["a","b"],QualityProfile.Balanced,T.AddMinutes(6)),p=>p.Id=="a");
        h.RecordProxyProbe("a","head",43,T.AddSeconds(4));
        Assert.Contains(h.Rank(["a","b"],QualityProfile.Balanced,T.AddSeconds(4)),p=>p.Id=="a");
    }
    [Fact] public void HysteresisAndCooldownPreventThrashingAndReserveExcludesChosen()
    {
        var near=Pair(100,105).Decide(["a","b"],QualityProfile.Latency,"b",null,T);
        Assert.Equal("b",near.SelectedId);Assert.False(near.ShouldSwitch);Assert.Equal("hysteresis",near.Reason);
        Assert.Equal(new[]{"a"},near.Backups);
        var h=Pair(10,1000);
        var wait=h.Decide(["a","b"],QualityProfile.Latency,"b",T.AddMinutes(-1),T);
        Assert.Equal("b",wait.SelectedId);Assert.Equal("cooldown",wait.Reason);
        var go=h.Decide(["a","b"],QualityProfile.Latency,"b",T.AddMinutes(-4),T);
        Assert.Equal("a",go.SelectedId);Assert.True(go.ShouldSwitch);Assert.Equal(new[]{"b"},go.Backups);
    }
    [Fact] public void InvalidIdSensitiveEndpointsAndSkipsAreNotStored()
    {
        var h=new ServerQualityHistory();
        foreach(var id in new[]{"", "https://example.invalid/sub","user:example","test@sample","server.invalid","a b",new string('x',81)})
            h.RecordProxyProbe(id,"real",100,T);
        h.RecordProxyProbe("a","real",-3,T);
        Assert.Equal(0,h.NodeCount);Assert.DoesNotContain("example",h.ToJson(T));
    }
    [Fact] public void SerializationIsBoundedAndRoundTripsWithoutSettingsOrEndpointData()
    {
        var h=new ServerQualityHistory();
        for(int i=0;i<2080;i++){string id="s"+i;h.RecordProxyProbe(id,"real",40,T.AddSeconds(-2080+i));}
        for(int i=1;i<=40;i++)foreach(var m in new[]{"head","real"})h.RecordProxyProbe("s2079",m,i,T.AddMilliseconds(i));
        h.RecordConnection("s2079",true,T);h.RecordThroughput("s2079",42e6,T);h.RecordAiAccess("s2079",true,T);
        string s=h.ToJson(T.AddSeconds(1));Assert.True(s.Length<ServerQualityHistory.MaxJsonChars);
        var restored=ServerQualityHistory.FromJson(s,T.AddSeconds(1));Assert.Equal(2048,restored.NodeCount);
        var a=Assert.Single(restored.Rank(["s0","s2079"],QualityProfile.AI,T.AddSeconds(1)));
        Assert.Equal(5,a.PathSamples);Assert.True(a.AiAvailable);Assert.Equal(42e6,a.BytesPerSecond);
        var many=restored.Rank(Enumerable.Range(0,2080).Select(i=>"s"+i),QualityProfile.Speed,T.AddSeconds(1));
        Assert.Equal(2048,many.Count);
    }
    [Fact] public void FreshHistorySkipsAll5000InventoryFingerprintsAndStaleChecksRemainBounded()
    {
        var h=new ServerQualityHistory(); int enumerated=0;
        IEnumerable<string> Known() { for(int i=0;i<5000;i++){enumerated++; yield return "s"+i;} }
        h.Prune(Known(),T); Assert.Equal(0,enumerated);
        h.RecordProxyProbe("s0","real",10,T);
        h.Prune(Known(),T); Assert.Equal(0,enumerated);
        h.Prune(Known(),T.AddHours(73)); Assert.Equal(1,enumerated); Assert.Equal(1,h.NodeCount);
        h.RecordProxyProbe("missing","real",10,T);
        h.Prune(Known(),T.AddHours(73)); Assert.Equal(5001,enumerated); Assert.Equal(1,h.NodeCount);
    }
    [Fact] public void PruneUsesGraceForMissingIdsAndDropsStaleKnownIds()
    {
        var h=Pair();h.RecordProxyProbe("stale","real",10,T.AddDays(-16));
        h.Prune(["a","stale"],T);Assert.Equal(2,h.NodeCount);
        h.Prune(["a"],T.AddHours(73));Assert.Equal(1,h.NodeCount);
    }
    [Theory]
    [InlineData("")][InlineData("{bad")][InlineData("{\"V\":99,\"N\":{}}")]
    [InlineData("{\"N\":{}}")][InlineData("{\"V\":1,\"N\":{\"a\":[null]}}")]
    public void CorruptOrUnsupportedSnapshotsDoNotBreakStartup(string json)
        => Assert.Equal(0,ServerQualityHistory.FromJson(json,T).NodeCount);
}
