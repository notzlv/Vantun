using System;
using System.Diagnostics;
using System.Globalization;

namespace XrayUI.Models;

// A display-only epoch for one successfully started core instance. No network calls,
// persisted clock, wall time or background ticking. A previous process may signal
// Exited late: identity (not node ID or IsRunning) controls all transitions.
internal sealed class CoreSessionDuration
{
    private readonly Func<TimeSpan> _now;
    private readonly object _gate=new();
    private object? _owner;
    private bool _ready, _sleeping;
    private TimeSpan? _anchor;
    private TimeSpan _bank;

    internal CoreSessionDuration(Func<TimeSpan>? monotonic=null) =>
        _now=monotonic ?? (()=>Stopwatch.GetElapsedTime(0L));

    internal void Starting(object owner)
    {
        lock(_gate)
        {
            _owner=owner; _ready=false; _anchor=null; _bank=TimeSpan.Zero;
        }
    }
    internal void Confirm(object owner)
    {
        lock(_gate)
        {
            if(!ReferenceEquals(owner,_owner) || _ready) return;
            _ready=true; _anchor=_sleeping?null:_now();
        }
    }
    internal void End(object? owner)
    {
        lock(_gate)
        {
            if(owner==null || !ReferenceEquals(owner,_owner)) return;
            _owner=null; _ready=false; _anchor=null; _bank=TimeSpan.Zero;
        }
    }
    // Existing WM_POWERBROADCAST notifications only. No wake lock or extra system API.
    internal void Power(int powerEvent)
    {
        lock(_gate)
        {
            if(powerEvent==4 && !_sleeping)
            {
                if(_ready) _bank=ReadLocked();
                _anchor=null; _sleeping=true;
            }
            else if((powerEvent is 6 or 7 or 18) && _sleeping)
            {
                _sleeping=false; if(_ready) _anchor=_now();
            }
        }
    }
    private TimeSpan ReadLocked()
    {
        if(_anchor is not {} anchor) return _bank;
        var now=_now(); return now>anchor ? _bank+(now-anchor) : _bank;
    }
    internal TimeSpan? Elapsed
    {
        get { lock(_gate) return _ready ? ReadLocked() : null; }
    }
    internal static string Format(TimeSpan? value)
    {
        if(value is not {} t || t<TimeSpan.Zero) return "\u2014";
        return string.Create(CultureInfo.InvariantCulture,$"{t.Ticks/TimeSpan.TicksPerHour:00}:{t.Minutes:00}:{t.Seconds:00}");
    }
}
