using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace XrayUI.Models;

public enum QualityProfile { Balanced, Latency, Speed, Stability, AI }

public sealed record ServerQualityScore(string Id, double Score, int? ProxyLatencyMs, string ProbeMode,
    double? BytesPerSecond, double SuccessRate, bool? AiAvailable, QualityProfile UsedProfile,
    int PathSamples, DateTimeOffset LastProxySuccess)
{
    public DateTimeOffset? SpeedMeasuredAt { get; init; }
    public bool SpeedCompared { get; init; }
}
public sealed record QualityDecision(string? SelectedId, IReadOnlyList<string> Backups, string Reason, bool ShouldSwitch);

// Local measurements only: never store endpoints, URLs, credentials, subscriptions or service names.
public sealed class ServerQualityHistory
{
    public const int MaxNodes = 2048;
    public const int MaxSamplesPerNode = 16;
    public const int MaxJsonChars = 4 * 1024 * 1024;
    private enum Kind : byte { Get, Head, Connection, Speed, Ai }
    // Preserve information by kind: frequent HTTP measurements must not evict a real speed or AI result.
    private static readonly int[] Budgets = [5, 4, 3, 2, 2];
    private const double Hour = 3600d;
    private readonly object _gate = new();
    private readonly Dictionary<string,List<QualityObservation>> _nodes = new(StringComparer.Ordinal);
    public int NodeCount { get { lock (_gate) return _nodes.Count; } }

    private static bool IdOk(string? id) => id is { Length: > 0 and <= 80 }
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    private static bool Valid(byte kind, double n) => double.IsFinite(n) && (Kind)kind switch
    {
        Kind.Get or Kind.Head => n == -1 || (n >= 0 && n <= 600000 && n == Math.Truncate(n)),
        Kind.Connection or Kind.Ai => n is 0 or 1,
        Kind.Speed => n > 0 && n <= 1e12,
        _ => false
    };

    // Only completed real/head attempts; pass -1/-2 for timeout/failure. Cancellations/skips must not be recorded.
    public void RecordProxyProbe(string id, string mode, int ms, DateTimeOffset at)
    {
        if (mode is not ("real" or "head") || ms < -2) return;
        Add(id, mode == "real" ? Kind.Get : Kind.Head, ms >= 0 ? ms : -1, at);
    }
    // Caller must supply throughput actually measured during an active transfer; not idle bytes, link rate or inferred speed.
    public void RecordThroughput(string id, double bytesPerSecond, DateTimeOffset at) => Add(id,Kind.Speed,bytesPerSecond,at);
    public void RecordConnection(string id, bool success, DateTimeOffset at) => Add(id,Kind.Connection,success?1:0,at);
    // Unknowns, browser challenges and a responding public home page are not positive AI feature attestations.
    public void RecordAiAccess(string id, bool available, DateTimeOffset at) => Add(id,Kind.Ai,available?1:0,at);

    private void Add(string id, Kind k, double value, DateTimeOffset at)
    {
        if (!IdOk(id) || !Valid((byte)k,value)) return;
        lock (_gate) Insert(id,new((byte)k,value,at.ToUnixTimeMilliseconds()));
    }
    private void Insert(string id, QualityObservation sample)
    {
        if (!_nodes.TryGetValue(id,out var rows))
        {
            if (_nodes.Count >= MaxNodes)
            {
                var oldest = _nodes.MinBy(p => p.Value[^1].T);
                if (sample.T < oldest.Value[^1].T) return;
                _nodes.Remove(oldest.Key);
            }
            _nodes[id] = rows = new(MaxSamplesPerNode);
        }
        // Keep event time ordering for out-of-order completions/restores.
        int pos = rows.FindIndex(x => x.T > sample.T);
        if (pos == -1) rows.Add(sample); else rows.Insert(pos,sample);
        if (rows.Count(x => x.K == sample.K) > Budgets[sample.K])
            rows.RemoveAt(rows.FindIndex(x => x.K == sample.K));
    }

    private static double Age(long t, DateTimeOffset now) => (now.ToUnixTimeMilliseconds() - (double)t)/1000;
    private static bool Live(QualityObservation x, DateTimeOffset now, double hours)
        => Age(x.T,now) >= 0 && Age(x.T,now) <= hours*Hour;
    private static double Weight(QualityObservation x, DateTimeOffset now) => Math.Pow(0.5,Age(x.T,now)/(36*Hour));
    private static bool Path(QualityObservation s) => s.K == (byte)Kind.Get || s.K == (byte)Kind.Head;
    private static bool Passed(QualityObservation s) => Path(s) ? s.V >= 0 : s.V == 1;

    // Pass the complete inventory, not visible/filtered rows. Missing IDs get a three-day grace period.
    public void Prune(IEnumerable<string> allKnownIds, DateTimeOffset now)
    {
        // Fresh history neither needs inventory enumeration nor expensive node fingerprints.
        var candidates = new HashSet<string>(StringComparer.Ordinal);
        lock (_gate) foreach(var key in _nodes.Keys.ToArray())
        {
            var r = _nodes[key]; r.RemoveAll(x=>!Live(x,now,14*24));
            if (r.Count == 0) _nodes.Remove(key);
            else if (!Live(r[^1],now,72)) candidates.Add(key);
        }
        if (candidates.Count == 0) return;
        foreach (var key in allKnownIds)
        {
            candidates.Remove(key);
            if (candidates.Count == 0) return;
        }
        lock (_gate) foreach (var key in candidates)
            if (_nodes.TryGetValue(key,out var rows) && (rows.Count==0 || !Live(rows[^1],now,72))) _nodes.Remove(key);
    }
    public IReadOnlyList<ServerQualityScore> Rank(IEnumerable<string> ids, QualityProfile profile, DateTimeOffset now)
    {
        if (!Enum.IsDefined(profile)) profile=QualityProfile.Balanced;
        var keys = ids.Where(IdOk).Distinct(StringComparer.Ordinal).ToArray();
        var ranks = new List<ServerQualityScore>();
        lock (_gate) foreach(var id in keys)
            if (_nodes.TryGetValue(id,out var data) && ScoreNode(id,data,profile,now) is { } rank) ranks.Add(rank);
        ApplyBalancedSpeed(ranks,now); // includes explicitly marked Balanced fallbacks
        // Evidence for an explicitly requested profile leads; fallback entries are clearly marked as Balanced.
        return ranks.OrderByDescending(x=>x.UsedProfile==profile).ThenByDescending(x=>x.Score)
            .ThenByDescending(x=>x.LastProxySuccess).ThenBy(x=>x.Id,StringComparer.Ordinal).ToArray();
    }

    // A shared transfer test is expensive, so only compare a small competitive shortlist.
    // Fixed "unknown = 0" would punish untested nodes, and directly comparing throughput in Mbps
    // to a latency score would shift all measured nodes as a group merely because they were tested.
    private static void ApplyBalancedSpeed(List<ServerQualityScore> scores, DateTimeOffset now)
    {
        var top=scores.Where(x=>x.UsedProfile==QualityProfile.Balanced).OrderByDescending(x=>x.Score).ThenByDescending(x=>x.LastProxySuccess)
            .ThenBy(x=>x.Id,StringComparer.Ordinal).Take(3)
            .Where(x=>x.BytesPerSecond is > 0 && x.SpeedMeasuredAt is { } at && now-at<=TimeSpan.FromHours(2))
            .OrderByDescending(x=>x.SpeedMeasuredAt).ToArray();
        for(int i=0; i<top.Length-1; i++)
        {
            var at=top[i].SpeedMeasuredAt!.Value;
            var group=top.Skip(i).TakeWhile(x=>at-x.SpeedMeasuredAt!.Value<=TimeSpan.FromMinutes(30)).ToArray();
            if(group.Length<2) continue;
            double anchor=group.Average(x=>x.Score);
            double refSpeed=Math.Exp(group.Average(x=>Math.Log(x.BytesPerSecond!.Value)));
            foreach(var item in group)
            {
                double speed=item.BytesPerSecond!.Value;
                // A peer at the geometric mean speed receives the group's mean base score. A faster/slower
                // peer moves symmetrically around that anchor. All other candidates keep their original score.
                double speedScore=Math.Clamp(anchor+100*(speed/(speed+refSpeed)-.5),0,100);
                int index=scores.IndexOf(item);
                scores[index]=item with {Score=Math.Round(.8*item.Score+.2*speedScore,3), SpeedCompared=true};
            }
            break; // compare one coherent measurement window, never disconnected sets of samples
        }
    }

    private static ServerQualityScore? ScoreNode(string id,List<QualityObservation> data,QualityProfile profile,DateTimeOffset now)
    {
        var items=data.Where(x=>Live(x,now,14*24)).ToArray();
        var paths=items.Where(Path).ToArray();
        // Keep the two HTTP lanes separate for both timing and reliability. For example, a server
        // rejecting HEAD must not give an otherwise healthy GET route two false failures.
        bool Quarantined(QualityObservation[] r) => r.Length>=2 && !Passed(r[^1]) && !Passed(r[^2])
            && Live(r[^1],now,5d/60) && Live(r[^2],now,15d/60);
        var getRows=paths.Where(x=>x.K==(byte)Kind.Get).ToArray();
        var headRows=paths.Where(x=>x.K==(byte)Kind.Head).ToArray();
        var lastGet=getRows.LastOrDefault(x=>x.V>=0 && Live(x,now,72));
        var lastHead=headRows.LastOrDefault(x=>x.V>=0 && Live(x,now,72));
        if (Quarantined(getRows))
        {
            lastGet=null;
            // A HEAD success observed before two new GET failures is not current proof of recovery.
            if (lastHead!=null && lastHead.T<=getRows[^1].T) lastHead=null;
        }
        if (Quarantined(headRows)) lastHead=null;
        if (lastGet==null && lastHead==null) return null;
        bool get=lastGet!=null && (Live(lastGet,now,24) || lastHead==null || lastHead.T<=lastGet.T);
        var lane=get ? getRows : headRows;
        var latest=(get ? lastGet : lastHead)!;
        var connections=items.Where(x=>x.K==(byte)Kind.Connection).ToArray();
        if (Quarantined(connections) && connections[^1].T>=latest.T) return null;
        var recent=items.Where(x=>x.K==(byte)(get?Kind.Get:Kind.Head) || x.K==(byte)Kind.Connection).ToArray();
        var chosen=lane.Where(x=>x.V>=0 && Live(x,now,72)).ToArray();
        double w=chosen.Sum(x=>Weight(x,now)), mean=chosen.Sum(x=>x.V*Weight(x,now))/w;
        double jitter=chosen.Length < 2 ? .55 : 1/(1+3*chosen.Sum(x=>Weight(x,now)*Math.Abs(x.V-mean))/(w*Math.Max(30,mean)));
        double total=recent.Sum(x=>Weight(x,now)), passed=recent.Where(Passed).Sum(x=>Weight(x,now));
        double reliability=(passed+1.5)/(total+2), confidence=1-Math.Exp(-total/3);
        double latency=250/(250+mean), freshness=Math.Pow(.5,Age(latest.T,now)/(72*Hour));
        var transfer=items.LastOrDefault(x=>x.K==(byte)Kind.Speed && Live(x,now,24));
        double? speed=transfer?.V;
        var ai=items.LastOrDefault(x=>x.K==(byte)Kind.Ai && Live(x,now,24));
        bool? supportsAi=ai==null ? null : ai.V==1;
        if (profile==QualityProfile.AI && supportsAi==false) return null;
        QualityProfile effective=profile switch { QualityProfile.Speed when speed==null => QualityProfile.Balanced,
            QualityProfile.AI when supportsAi!=true => QualityProfile.Balanced,_=>profile };
        double baseScore=.42*latency+.38*reliability+.12*jitter+.08*confidence;
        double score=effective switch
        {
            QualityProfile.Latency => .75*latency+.20*reliability+.05*jitter,
            QualityProfile.Stability => .67*reliability+.21*jitter+.12*confidence,
            QualityProfile.Speed => .65*Math.Min(1,Math.Log10(1+speed!.Value/100000)/3)+.25*reliability+.10*latency,
            _ => baseScore
        };
        return new(id,Math.Round(100*score*(.85+.15*freshness),3),(int)Math.Round(mean),
            get?"real":"head",speed,passed/total,supportsAi,effective,lane.Length,DateTimeOffset.FromUnixTimeMilliseconds(latest.T))
            { SpeedMeasuredAt=transfer==null ? null : DateTimeOffset.FromUnixTimeMilliseconds(transfer.T) };
    }

    public QualityDecision Decide(IEnumerable<string> ids, QualityProfile profile, string? currentId, DateTimeOffset? lastSwitchUtc, DateTimeOffset now)
    {
        var ranks=Rank(ids,profile,now);
        if (ranks.Count==0) return new(null,Array.Empty<string>(),"no-evidence",false);
        var best=ranks[0]; var current=ranks.FirstOrDefault(x=>x.Id==currentId);
        string reason="best"; var pick=best;
        if (current?.Id==best.Id) reason="already-best";
        else if (current!=null)
        {
            if (lastSwitchUtc is { } at && at<=now && now-at < TimeSpan.FromMinutes(3)) {pick=current;reason="cooldown";}
            else if (current.UsedProfile==best.UsedProfile && best.Score-current.Score<8) {pick=current;reason="hysteresis";}
        }
        else if (currentId!=null) reason="current-ineligible";
        return new(pick.Id,ranks.Where(x=>x.Id!=pick.Id).Select(x=>x.Id).ToArray(),reason,pick.Id!=currentId);
    }

    public string ToJson(DateTimeOffset? now = null)
    {
        var at=now??DateTimeOffset.UtcNow;var snapshot=new QualitySnapshot();
        lock (_gate) foreach(var p in _nodes)
        {
            var r=p.Value.Where(x=>Live(x,at,14*24)).ToList();
            if(r.Count>0) snapshot.N.Add(p.Key,r);
        }
        return JsonSerializer.Serialize(snapshot,QualityJsonContext.Default.QualitySnapshot);
    }
    public static ServerQualityHistory FromJson(string? json, DateTimeOffset? now=null)
    {
        var h=new ServerQualityHistory(); if (string.IsNullOrWhiteSpace(json) || json.Length>MaxJsonChars) return h;
        var at=now??DateTimeOffset.UtcNow;
        try
        {
            var s=JsonSerializer.Deserialize(json,QualityJsonContext.Default.QualitySnapshot);
            if(s==null || s.V!=1 || s.N==null || s.N.Count>MaxNodes) return h;
            foreach(var p in s.N)
            {
                if(!IdOk(p.Key) || p.Value==null || p.Value.Count>MaxSamplesPerNode) continue;
                foreach(var x in p.Value)
                    if(x!=null && Valid(x.K,x.V) && Live(x,at,14*24)) h.Insert(p.Key,x);
            }
        }catch(JsonException){return new();}
        return h;
    }
}

internal sealed record QualityObservation([property:JsonRequired] byte K,[property:JsonRequired] double V,[property:JsonRequired] long T);
internal sealed class QualitySnapshot
{
    [JsonRequired] public int V {get;set;}=1;
    [JsonRequired] public Dictionary<string,List<QualityObservation>> N {get;set;}=new(StringComparer.Ordinal);
}
[JsonSourceGenerationOptions(GenerationMode=JsonSourceGenerationMode.Metadata,MaxDepth=12)]
[JsonSerializable(typeof(QualitySnapshot))]
internal partial class QualityJsonContext: JsonSerializerContext { }
