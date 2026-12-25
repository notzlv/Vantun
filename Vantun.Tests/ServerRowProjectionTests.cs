using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using XrayUI.Models;
namespace XrayUI.Tests;

public sealed class ServerRowProjectionTests
{
    static ServerEntry Row(int i) => new() {Id="id"+i,Name="Helsinki "+i,Protocol="socks",Host="example.invalid",Port=1080};
    static ServerEntry[] LegacyLatency(ServerEntry[] xs, bool desc) => xs.OrderBy(s=>s.LatencyMs switch { null=>2, <0=>1, _=>0 })
        .ThenBy(s=>desc && s.LatencyMs is >=0 ? -(long)s.LatencyMs.Value : s.LatencyMs??int.MaxValue).ToArray();

    [Theory][InlineData(false)][InlineData(true)]
    public void LatencyMatchesStableTwoKeySortWithSentinelsAndExtremeInts(bool desc)
    {
        var rng=new Random(137);int?[] values=[null,int.MinValue,-3,-2,-1,0,0,1,11,int.MaxValue,int.MaxValue];
        for(int j=0;j<15;j++)
        {
            var rows=Enumerable.Range(0,117+j).Select(i=>{var r=Row(i);r.LatencyMs=values[rng.Next(values.Length)];return r;}).ToArray();
            var input=rows.ToArray();var expected=LegacyLatency(rows,desc);
            var result=ServerRowProjection.ByLatency(rows,desc);
            Assert.Equal(expected,result);Assert.Equal(input,rows);Assert.Same(result,ServerRowProjection.ByLatency(result,desc));
            rows[10].LatencyMs=0;rows[11].LatencyMs=null;Assert.Equal(LegacyLatency(rows,desc),ServerRowProjection.ByLatency(rows,desc));
        }
    }

    [Fact] public void ActivePartitionPreservesOrderWithoutMutatingSource()
    {
        var rows=Enumerable.Range(0,40).Select(Row).ToArray();Assert.Same(rows,ServerRowProjection.ActiveFirst(rows));
        foreach(var i in new[]{0,2,8,39})rows[i].IsActive=true;
        var copy=rows.ToArray();var result=ServerRowProjection.ActiveFirst(rows);
        Assert.Equal(rows.OrderByDescending(s=>s.IsActive),result);Assert.Equal(copy,rows);
        Assert.Same(result,ServerRowProjection.ActiveFirst(result));
    }

    [Fact] public void FilteringKeepsSourceOrderAndRereadsMutableFields()
    {
        var rows=Enumerable.Range(0,500).Select(i=>{var r=Row(i);r.Name=i%4==0?"МоСКва":i%2==0?"BERLIN":"Helsinki";
            r.IsFavorite=i%7==0;r.SubscriptionId=i%2==0?"a":i%3==0?"b":i%5==0?null!:"";return r;}).ToArray();
        Assert.Same(rows,ServerRowProjection.Filter(rows,"",false,false,null));
        foreach(var q in new[]{"","моск","in","not present"})foreach(var f in new[]{false,true})
        foreach(var ungrouped in new[]{false,true})foreach(var sub in new string?[]{null,"a","b",""})
        {
            var expected=rows.Where(s=>(!f||s.IsFavorite)&&(!ungrouped||string.IsNullOrEmpty(s.SubscriptionId))&&
                (sub==null||s.SubscriptionId==sub)&&(q.Length==0||s.Name.Contains(q,StringComparison.OrdinalIgnoreCase))).ToArray();
            Assert.Equal(expected,ServerRowProjection.Filter(rows,q,f,ungrouped,sub));
        }
        rows[0].Name="Fresh"; rows[0].IsFavorite=true;rows[0].SubscriptionId="z";
        Assert.Same(rows[0],Assert.Single(ServerRowProjection.Filter(rows,"fresh",true,false,"z")));
    }

    [Fact] public void SourceSnapshotsStayIndependentAcrossMoveReplaceClearAndSameId()
    {
        var source=new ObservableCollection<ServerEntry>(Enumerable.Range(0,4).Select(Row));
        var p=new ServerRowProjection();source.CollectionChanged+=(_,_)=>p.Invalidate();
        var old=p.Order(source);Assert.Same(old,p.Order(source));source.Move(0,3);
        var moved=p.Order(source);Assert.Equal(source,moved);Assert.NotSame(old,moved);Assert.Equal("id0",old[0].Id);
        var replacement=Row(1);source[0]=replacement;var fresh=p.Order(source);
        Assert.Same(replacement,fresh[0]);Assert.NotSame(old[1],fresh[0]);
        source.Clear();Assert.Empty(p.Order(source));Assert.Equal(4,fresh.Length);
    }
    [Fact] public void RestoringSingleSelectionKeepsFirstMatchingIdAndNeverAnOldInstance()
    {
        var a=Row(3);var fresh1=Row(3);var fresh2=Row(3);var b=Row(4);
        foreach(var primary in new ServerEntry?[]{null,a})
        {
            var found=ResetRangeCollection<ServerEntry>.Restore([b,fresh1,fresh2],primary,[a],r=>r.Id);
            Assert.Same(fresh1,found.Primary);Assert.Same(fresh1,Assert.Single(found.Selected));
        }
        var fallback=ResetRangeCollection<ServerEntry>.Restore([b],a,[b],r=>r.Id);
        Assert.Same(b,fallback.Primary);Assert.Same(b,Assert.Single(fallback.Selected));
        Assert.Empty(ResetRangeCollection<ServerEntry>.Restore([b],a,[],r=>r.Id).Selected);
    }
}
