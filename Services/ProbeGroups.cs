using System.Collections.Generic;
using XrayUI.Models;

namespace XrayUI.Services;

// Fields used by BuildSsOutbound. Never log the grouping key or persist it.
internal static class ProbeGroups
{
    internal static Dictionary<ServerEntry, List<ServerEntry>> Create(IEnumerable<ServerEntry> servers)
    {
        var groups = new Dictionary<ServerEntry, List<ServerEntry>>();
        var ss = new Dictionary<(string, int, string, string, string), ServerEntry>();
        foreach (var server in servers)
        {
            var representative = server;
            if (server.Protocol == "ss")
            {
                var key = (server.Host.ToLowerInvariant(), server.Port, server.Encryption, server.Password, server.Finalmask);
                if (!ss.TryAdd(key, server)) representative = ss[key];
            }
            if (!groups.TryGetValue(representative, out var group))
                groups.Add(representative, group = new());
            group.Add(server);
        }
        return groups;
    }
}
