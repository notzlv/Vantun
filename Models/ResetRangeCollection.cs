using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;

namespace XrayUI.Models;

// Keep an ordinary mutable ObservableCollection for the WinUI projection and drag/move.
// Compare row instances, not IDs: a refreshed configuration must replace an old instance.
internal sealed class ResetRangeCollection<T> : ObservableCollection<T> where T:class
{
    internal bool ReplaceWith(IReadOnlyList<T> next, Action? before=null)
    {
        if(Count==next.Count)
        {
            int i=0; while(i<Count && ReferenceEquals(this[i],next[i])) i++;
            if(i==Count) return false;
        }
        CheckReentrancy();
        before?.Invoke();
        int oldCount=Count;
        if(Items is List<T> list)
        {
            list.Clear(); list.EnsureCapacity(next.Count); list.AddRange(next);
        }
        else { Items.Clear(); foreach(var row in next) Items.Add(row); }
        if(oldCount!=Count) OnPropertyChanged(new(nameof(Count)));
        OnPropertyChanged(new("Item[]"));
        OnCollectionChanged(new(NotifyCollectionChangedAction.Reset));
        return true;
    }

    internal static (T? Primary,T[] Selected) Restore(IReadOnlyList<T> visible,T? primary,
        IReadOnlyList<T> selected,Func<T,string> id)
    {
        if(selected.Count==0 && primary==null) return (null,[]);
        // The common one-row case does not need three hash tables and a list.
        // Scan visible order: the first replacement with the saved ID still wins.
        if(selected.Count<=1)
        {
            var key=id(primary??selected[0]);
            if(selected.Count==0 || primary==null || string.Equals(id(selected[0]),key,StringComparison.Ordinal))
            {
                for(int i=0;i<visible.Count;i++)
                {
                    var row=visible[i];
                    if(string.Equals(id(row),key,StringComparison.Ordinal)) return (row,[row]);
                }
                return (null,[]);
            }
        }
        var needed=selected.Select(id).ToHashSet(StringComparer.Ordinal);
        if(primary!=null) needed.Add(id(primary));
        var found=new Dictionary<string,T>(StringComparer.Ordinal);
        foreach(var row in visible)
        {
            var key=id(row); if(needed.Remove(key)) found.Add(key,row);
            if(needed.Count==0) break;
        }
        var keep=new List<T>(selected.Count);
        var seen=new HashSet<string>(StringComparer.Ordinal);
        T? main=primary==null?null:found.GetValueOrDefault(id(primary));
        if(main!=null){keep.Add(main);seen.Add(id(main));}
        foreach(var item in selected)
        {
            var key=id(item);
            if(seen.Add(key) && found.TryGetValue(key,out var replacement)) keep.Add(replacement);
        }
        return (main??keep.FirstOrDefault(),keep.ToArray());
    }
}
