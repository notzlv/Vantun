using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using XrayUI.Models;

namespace XrayUI.Services;

// A refresh is staged entirely in detached rows. Failed validation or persistence never
// touches the active instance, observable list, selection, favourites or successful timestamp.
internal sealed class ActiveSubscriptionNodeRemovedException : InvalidOperationException { }

internal static class SubscriptionReplacement
{
    // Structural fields avoid delimiter collisions. Never persist or log this key.
    private readonly record struct Identity(
        string Protocol,string Host,int Port,string Network,string Security,string Path,string WsHost,string Sni,
        string Cipher,string Username,string Password,string Uuid,int AlterId,string Encryption,string Flow,
        string PublicKey,string ShortId,string WgPeer,string WgLocalKey);
    private static string Fold(string? value) => value?.Trim().ToLowerInvariant() ?? "";
    private static Identity Key(ServerEntry s) => new(Fold(s.Protocol),Fold(s.Host),s.Port,Fold(s.Network),
        Fold(s.Security),s.Path,Fold(s.WsHost),Fold(s.Sni),Fold(s.Encryption),s.Username,s.Password,Fold(s.Uuid),
        s.AlterId,s.VlessEncryption,s.Flow,s.PublicKey,s.ShortId,s.WgPublicKey,s.WgPrivateKey);

    internal static async Task CommitAsync(IReadOnlyList<ServerEntry> previous, List<ServerEntry> fresh,
        Func<IReadOnlyList<ServerEntry>,Task> persist, Action<List<ServerEntry>> apply, Func<bool> stillCurrent)
    {
        if (fresh.Count == 0) throw new DamagedSubscriptionException();
        foreach (var node in fresh) SubscriptionParser.ValidateNode(node);

        var old=Match(previous,fresh);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (int i=0;i<fresh.Count;i++)
        {
            var node=fresh[i];
            if (old[i] is not { } match) continue;
            if (!string.IsNullOrWhiteSpace(match.Id) && ids.Add(match.Id))
                node.Id=match.Id;
            node.IsFavorite=match.IsFavorite;
        }
        if (!stillCurrent()) return;
        await persist(fresh);
        if (!stillCurrent()) return;
        for (int i=0;i<fresh.Count;i++) if (old[i] is { } previousMatch) fresh[i].IsFavorite = previousMatch.IsFavorite;
        for (int i=0;i<fresh.Count;i++)
            if (old[i] is { IsActive:true } live && live.Id == fresh[i].Id)
            {
                live.CopyConfigFrom(fresh[i]);
                fresh[i]=live;
            }
        apply(fresh);
    }

    private static ServerEntry?[] Match(IReadOnlyList<ServerEntry> previous,List<ServerEntry> fresh)
    {
        var old=new ServerEntry?[fresh.Count];
        // Same named endpoint in the same slot is the existing exact-match pass in FIFO
        // order, including duplicate aliases. If *any* slot differs, use the full matcher.
        if(previous.Count==0) return old;
        if(previous.Count==fresh.Count)
        {
            int i=0;
            while(i<fresh.Count && previous[i].Name==fresh[i].Name && Key(previous[i])==Key(fresh[i]))
                i++;
            if(i==fresh.Count) { for(i=0;i<fresh.Count;i++) old[i]=previous[i]; return old; }
        }
        var named = previous.GroupBy(s => (Key(s),s.Name)).ToDictionary(g => g.Key,g => new Queue<ServerEntry>(g));
        int exactMatches=0;
        var assigned = new HashSet<ServerEntry>();

        // Reserve named matches first, so an earlier renamed alias cannot steal the ID
        // or favourite of a later exact match when a provider reorders identical endpoints.
        for (int i=0;i<fresh.Count;i++)
            if (named.TryGetValue((Key(fresh[i]),fresh[i].Name),out var q) && q.TryDequeue(out var s))
            {
                old[i]=s; assigned.Add(s); exactMatches++;
            }
        if(exactMatches==fresh.Count) return old;
        var byEndpoint = previous.GroupBy(Key).ToDictionary(g => g.Key,g => new Queue<ServerEntry>(g));
        // A provider can rotate a password/transport setting without changing its named endpoint.
        // Only use this weaker identity when the name+endpoint is unique on BOTH sides,
        // after all exact identities have been assigned. Never guess from the name alone.
        static (string,string,int,string) Label(ServerEntry s) => (Fold(s.Protocol),Fold(s.Host),s.Port,s.Name);
        var oldLabels=previous.GroupBy(Label).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single());
        var newLabels=fresh.GroupBy(Label).Where(g=>g.Count()==1).Select(g=>g.Key).ToHashSet();
        for (int i=0;i<fresh.Count;i++)
        {
            var node=fresh[i];
            if (old[i] == null && byEndpoint.TryGetValue(Key(node),out var q))
                while (q.TryDequeue(out var candidate))
                    if (assigned.Add(candidate)) { old[i]=candidate; break; }
        }

        for (int i=0;i<fresh.Count;i++)
        {
            var node=fresh[i];
            if (old[i] == null && !string.IsNullOrWhiteSpace(node.Name) && newLabels.Contains(Label(node))
                && oldLabels.TryGetValue(Label(node),out var unique) && assigned.Add(unique)) old[i]=unique;
        }
        return old;
    }
}
