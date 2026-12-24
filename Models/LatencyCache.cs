using System;
using System.Collections.Generic;

namespace XrayUI.Models;

// No hosts, subscription URLs or credentials. Kept out of settings and exports.
internal sealed class LatencyCache
{
    internal sealed record Sample(int Ms, DateTimeOffset At);
    public Dictionary<string, Sample> Results { get; set; } = new();

    public void Record(string id, string mode, int ms, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(id)) return;
        var key = ProbeMethods.CachePrefix(mode) + ":" + id;
        if (ms < 0) Results.Remove(key);
        else Results[key] = new(ms, now);
    }

    public int? Read(string id, string mode, DateTimeOffset now)
    {
        if (!Results.TryGetValue(ProbeMethods.CachePrefix(mode) + ":" + id, out var sample) ||
            sample is null || sample.Ms < 0 || sample.At > now ||
            now - sample.At > TimeSpan.FromDays(7)) return null;
        return sample.Ms;
    }

    public LatencyCache Snapshot(IEnumerable<ServerEntry> servers, DateTimeOffset now)
    {
        var copy = new LatencyCache();
        foreach (var server in servers)
        {
            foreach (var mode in ProbeMethods.All)
                if (Read(server.Id, mode, now) != null)
                {
                    var key = ProbeMethods.CachePrefix(mode) + ":" + server.Id;
                    copy.Results[key] = Results[key];
                }
        }
        return copy;
    }


}
