using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace XrayUI.Models;

internal readonly record struct UsageTotals(long TodaySeconds,int TodayRecoveries,long WeekSeconds,int WeekRecoveries);

// All persisted values are daily aggregates. NEVER persist the active marker, sampling
// timestamps or Stopwatch origin: after a crash a new process starts with no elapsed interval.
internal sealed class SessionUsage
{
    internal const int MaxFileBytes=4096;
    private const int Days=7,MaxRecoveries=86400;
    private static readonly TimeSpan LongGap=TimeSpan.FromSeconds(90), ClockTolerance=TimeSpan.FromSeconds(3);
    private sealed class Day { internal long Ticks; internal int Recoveries; }
    private readonly Dictionary<int,Day> _days=[];
    private readonly object _gate=new();
    private bool _active;
    private TimeSpan _lastTick;
    private DateTimeOffset _lastUtc;
    private static int DayNumber(DateTimeOffset t)=>DateOnly.FromDateTime(t.UtcDateTime).DayNumber;
    private void Trim(int today)
    {
        foreach(int day in _days.Keys.Where(k=>k<today-(Days-1) || k>today).ToArray()) _days.Remove(day);
    }
    private Day Get(int date)
    {
        if(!_days.TryGetValue(date,out var d)) _days[date]=d=new();
        return d;
    }
    private void Add(int date,long ticks)
    {
        if(ticks>0) {var d=Get(date); d.Ticks=Math.Min(TimeSpan.TicksPerDay,d.Ticks+ticks);}
    }

    // now is wall time only for the UTC bucket; mono is process-local monotonic elapsed time.
    // Unknown intervals (sleep, missing core, large clock correction) are deliberately not filled in.
    internal void Observe(bool active,DateTimeOffset now,TimeSpan mono,bool creditPrevious=true)
    {
        now=now.ToUniversalTime();
        lock(_gate)
        {
            // Ignore a stale cross-thread notification sampled before a newer one. A new
            // process uses a freshly loaded accumulator with no monotonic baseline.
            if(mono<_lastTick)return;
            int today=DayNumber(now);
            if(_active && creditPrevious)
            {
                var elapsed=mono-_lastTick;
                var wall=now-_lastUtc;
                if(elapsed>TimeSpan.Zero && elapsed<=LongGap && wall>=TimeSpan.Zero && (wall-elapsed).Duration()<=ClockTolerance)
                {
                    int prior=DayNumber(_lastUtc);
                    if(prior==today) Add(today,elapsed.Ticks);
                    else if(prior+1==today && wall>TimeSpan.Zero)
                    {
                        long midnight=now.UtcDateTime.Date.Ticks;
                        long before=(long)(elapsed.Ticks * ((midnight-_lastUtc.UtcDateTime.Ticks)/(double)wall.Ticks));
                        before=Math.Clamp(before,0,elapsed.Ticks);
                        Add(prior,before); Add(today,elapsed.Ticks-before);
                    }
                }
            }
            _active=active; _lastTick=mono; _lastUtc=now;
            Trim(today);
        }
    }

    internal void RecoveryConfirmed(DateTimeOffset now)
    {
        lock(_gate)
        {
            if(!_active)return;
            int day=DayNumber(now); Trim(day);
            var d=Get(day); d.Recoveries=Math.Min(MaxRecoveries,d.Recoveries+1);
        }
    }
    internal UsageTotals Totals(DateTimeOffset now)
    {
        lock(_gate)
        {
            int today=DayNumber(now); Trim(today); _days.TryGetValue(today,out var t);
            return new((t?.Ticks??0)/TimeSpan.TicksPerSecond,t?.Recoveries??0,
                _days.Values.Sum(x=>x.Ticks)/TimeSpan.TicksPerSecond,_days.Values.Sum(x=>x.Recoveries));
        }
    }

    internal string ToJson(DateTimeOffset now)
    {
        lock(_gate)
        {
            Trim(DayNumber(now));
            using var stream=new MemoryStream();
            using(var w=new Utf8JsonWriter(stream))
            {
                w.WriteStartObject(); w.WriteNumber("v",1); w.WriteStartArray("days");
                foreach(var (id,d) in _days.OrderBy(p=>p.Key))
                {
                    w.WriteStartArray(); w.WriteNumberValue(id);
                    w.WriteNumberValue(d.Ticks/TimeSpan.TicksPerSecond); w.WriteNumberValue(d.Recoveries); w.WriteEndArray();
                }
                w.WriteEndArray(); w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }
    }
    internal static SessionUsage? FromJson(string? text,DateTimeOffset now)
    {
        if(string.IsNullOrEmpty(text)||text.Length>MaxFileBytes)return null;
        try
        {
            using var doc=JsonDocument.Parse(text,new JsonDocumentOptions {MaxDepth=4});
            var root=doc.RootElement;
            if(root.ValueKind!=JsonValueKind.Object || root.EnumerateObject().Count()!=2 ||
               !root.TryGetProperty("v",out var version) || version.ValueKind!=JsonValueKind.Number || !version.TryGetInt32(out int v) || v!=1 ||
               !root.TryGetProperty("days",out var days) || days.ValueKind!=JsonValueKind.Array || days.GetArrayLength()>Days)return null;
            var result=new SessionUsage();
            var seen=new HashSet<int>(); int today=DayNumber(now);
            foreach(var row in days.EnumerateArray())
            {
                if(row.ValueKind!=JsonValueKind.Array || row.GetArrayLength()!=3 ||
                   row[0].ValueKind!=JsonValueKind.Number || row[1].ValueKind!=JsonValueKind.Number || row[2].ValueKind!=JsonValueKind.Number ||
                   !row[0].TryGetInt32(out int day) || !row[1].TryGetInt32(out int sec) || !row[2].TryGetInt32(out int rec) ||
                   !seen.Add(day) || day<0 || day>DateOnly.MaxValue.DayNumber || sec is <0 or >86400 || rec is <0 or >MaxRecoveries)return null;
                if(day<=today && day>=today-(Days-1))result._days[day]=new Day {Ticks=(long)sec*TimeSpan.TicksPerSecond,Recoveries=rec};
            }
            return result;
        }
        catch(JsonException){return null;}
    }
}
