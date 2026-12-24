using System.Collections.Specialized;
using System.Text.Json;
using XrayUI.Models;
namespace XrayUI.Tests;

public sealed class VisibleServerRowsTests
{
    private static ServerEntry S(string id)=>new(){Id=id,Name=id,Protocol="socks",Host="example.invalid",Port=1080};
    [Fact]
    public void FiveThousandRowsUseOneResetAndNoOpEmitsNoNotifications()
    {
        var view=new ResetRangeCollection<ServerEntry>();
        var rows=Enumerable.Range(0,5000).Select(i=>S("id"+i)).ToArray();
        var events=new List<NotifyCollectionChangedAction>();
        view.CollectionChanged += (_,e)=>events.Add(e.Action);
        int starts=0;
        Assert.True(view.ReplaceWith(rows,()=>starts++));
        Assert.False(view.ReplaceWith(rows.ToArray(),()=>starts++));
        Assert.Equal(1,starts);Assert.Equal(new[]{NotifyCollectionChangedAction.Reset},events);
        Array.Reverse(rows);Assert.True(view.ReplaceWith(rows));
        Assert.Equal(2,events.Count);Assert.Same(rows[0],view[0]);Assert.All(events,e=>Assert.Equal(NotifyCollectionChangedAction.Reset,e));
    }

    [Fact]
    public void NewReferenceWithSameIdIsNotANoOpAndSelectionUsesNewConfiguration()
    {
        var a=S("a");var b=S("b");var fresh=S("a");fresh.Port=5555;
        var view=new ResetRangeCollection<ServerEntry>(); view.ReplaceWith([a,b]);
        Assert.True(view.ReplaceWith([b,fresh]));
        var restored=ResetRangeCollection<ServerEntry>.Restore(view,a,[a,b],s=>s.Id);
        Assert.Same(fresh,restored.Primary);
        Assert.Equal(new[]{fresh,b},restored.Selected);
    }

    [Fact]
    public void RemovedPrimaryFallsBackToSurvivingMultiselectOrRealNull()
    {
        var a=S("a");var b=S("b");var c=S("c");
        var restored=ResetRangeCollection<ServerEntry>.Restore([b,c],a,[a,b,b],s=>s.Id);
        Assert.Same(b,restored.Primary);Assert.Equal(new[]{b},restored.Selected);
        restored=ResetRangeCollection<ServerEntry>.Restore([c],a,[a,b],s=>s.Id);
        Assert.Null(restored.Primary);Assert.Empty(restored.Selected);
    }

    [Fact]
    public void OrdinaryDragRemainsAnObservableMoveNotAReset()
    {
        var a=S("a");var b=S("b");var view=new ResetRangeCollection<ServerEntry>();view.ReplaceWith([a,b]);
        NotifyCollectionChangedAction? action=null;view.CollectionChanged+=(_,e)=>action=e.Action;
        view.Move(0,1); Assert.Equal(NotifyCollectionChangedAction.Move,action);Assert.Equal(new[]{b,a},view.ToArray());
    }

    [Fact]
    public void SortDirectionDefaultsToAscendingAndSurvivesSave()
    {
        Assert.False(JsonSerializer.Deserialize<ClientPreferences>("{}")!.SortDescending);
        var p=new ClientPreferences{Sort="Latency",SortDescending=true};var reloaded=JsonSerializer.Deserialize<ClientPreferences>(JsonSerializer.Serialize(p))!;
        reloaded.Normalize(false);Assert.True(reloaded.SortDescending);Assert.Equal("Latency",reloaded.Sort);
    }
}
