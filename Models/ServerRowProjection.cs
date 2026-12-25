using System;
using System.Buffers;
using System.Collections.Generic;

namespace XrayUI.Models;

// UI-thread only. Cache membership/order (never mutable names, favorite flags, protocol or latency).
// Invalidate synchronously on every source collection mutation, including Move and batched changes.
internal sealed class ServerRowProjection
{
    private ServerEntry[]? _order;
    internal void Invalidate() => _order = null;
    internal ServerEntry[] Order(ICollection<ServerEntry> source)
    {
        if (_order is not null) return _order;
        var order = new ServerEntry[source.Count];
        source.CopyTo(order, 0);
        return _order = order;
    }

    // Produce an immutable-for-the-operation snapshot; no live collection is exposed while
    // WinUI consumes Reset. Only primitive indices are pooled; no node reference enters a pool.
    internal static ServerEntry[] Filter(ServerEntry[] source, string query, bool favoritesOnly,
        bool ungroupedOnly, string? subscription)
    {
        if (source.Length == 0 || (query.Length == 0 && !favoritesOnly && !ungroupedOnly && subscription is null)) return source;
        var indices = ArrayPool<int>.Shared.Rent(source.Length);
        try
        {
            int count=0;
            for (int i=0;i<source.Length;i++)
            {
                var row=source[i];
                if (favoritesOnly && !row.IsFavorite || ungroupedOnly && !string.IsNullOrEmpty(row.SubscriptionId) ||
                    subscription is not null && row.SubscriptionId != subscription) continue;
                if (query.Length != 0 && (string.IsNullOrEmpty(row.Name) || !row.Name.Contains(query,StringComparison.OrdinalIgnoreCase))) continue;
                indices[count++]=i;
            }
            if(count==source.Length) return source;
            if(count==0) return [];
            var rows=new ServerEntry[count];
            for(int i=0;i<count;i++) rows[i]=source[indices[i]];
            return rows;
        }
        finally { ArrayPool<int>.Shared.Return(indices); }
    }

    internal static ServerEntry[] ActiveFirst(ServerEntry[] rows)
    {
        int active=0; bool needsOrder=false;
        for(int i=0;i<rows.Length;i++) if(rows[i].IsActive) { if(i!=active) needsOrder=true; active++; }
        if(!needsOrder) return rows;
        var ordered=new ServerEntry[rows.Length]; int a=0, rest=active;
        foreach(var s in rows) if(s.IsActive) ordered[a++]=s; else ordered[rest++]=s;
        return ordered;
    }

    // Rank layout (ascending unsigned): measured [0, Int32.MaxValue], negative failures
    // in signed order [2^31, 2^32-1], null at 2^32. Descending affects measurements only.
    private static ulong LatencyRank(int? ms,bool descending) => ms switch {
        null => 1UL<<32,
        <0 => (ulong)((1L<<32)+ms.Value),
        _ => (uint)(descending ? int.MaxValue-ms.Value : ms.Value)
    };
    internal static ServerEntry[] ByLatency(ServerEntry[] rows,bool descending)
    {
        if(rows.Length<2) return rows;
        var keys=ArrayPool<ulong>.Shared.Rent(rows.Length);
        try
        {
            bool needsOrder=false;
            ulong prev=0;
            for(int i=0;i<rows.Length;i++)
            {
                // Array indices fit 31 bits. Include the original position: ties preserve
                // source order even though Array.Sort of the primitive keys is not stable.
                ulong key=(LatencyRank(rows[i].LatencyMs,descending)<<31)|(uint)i;
                needsOrder |= key<prev; prev=keys[i]=key;
            }
            if(!needsOrder) return rows;
            Array.Sort(keys,0,rows.Length);
            var ordered=new ServerEntry[rows.Length];
            for(int i=0;i<rows.Length;i++) ordered[i]=rows[(int)(keys[i]&int.MaxValue)];
            return ordered;
        }
        finally { ArrayPool<ulong>.Shared.Return(keys); }
    }
}
