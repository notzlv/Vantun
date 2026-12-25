using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using XrayUI.Helpers;
using XrayUI.Models;

namespace XrayUI.ViewModels;

public partial class MainViewModel
{
    private SessionUsage? _usage;
    private DispatcherQueueTimer? _usageClock;
    private int _usageStopped;
    private bool _usageLoaded, _usageSuspended;
    private static TimeSpan MonoNow()=>Stopwatch.GetElapsedTime(0L);

    private async Task InitializeSessionUsageAsync()
    {
#if ZLV_SMOKE_TEST
        await Task.CompletedTask; return; // smoke builds must not record a real process or user profile
#else
        if(Volatile.Read(ref _usageStopped)!=0)return;
        var ledger=await _settings.LoadUsageAsync();
        if(Volatile.Read(ref _usageStopped)!=0)return;
        _usage=ledger; _usageLoaded=true;
        if(ledger!=null)
        {
            ControlPanel.AutomaticRecoveryConfirmed+=OnUsageRecoveryConfirmed;
            ControlPanel.XrayService.RunningChanged+=UsageCoreState;
            if(_uiDispatcher!=null)
            {
                _usageClock=_uiDispatcher.CreateTimer(); _usageClock.Interval=TimeSpan.FromMinutes(1);
                _usageClock.IsRepeating=true; _usageClock.Tick+=UsageClockTick;
            }
            ObserveUsageState();
        }
        RefreshUsageText();
#endif
    }

    private bool UsageCoreAlive()
    {
        try { return ControlPanel.XrayService.IsRunning; }
        catch(InvalidOperationException) { return false; }
        catch(System.ComponentModel.Win32Exception) { return false; }
    }

    private void UsageCoreState(object? sender,bool running)
    {
        // Xray's Exited notification may arrive on a worker thread. Close the interval at
        // the actual observed exit, not the next timer tick. Never update WinUI from here.
        if(running || Volatile.Read(ref _usageStopped)!=0 || _usage is not { } ledger)return;
        ledger.Observe(false,DateTimeOffset.UtcNow,MonoNow());
        _=_settings.SaveUsageAsync(ledger);
    }

    private void OnUsageRecoveryConfirmed()
    {
        if(_usage==null || Volatile.Read(ref _usageStopped)!=0 || !ControlPanel.IsRunning ||
           ControlPanel.ActiveServer==null || !UsageCoreAlive())return;
        _usage.RecoveryConfirmed(DateTimeOffset.UtcNow);
        _=_settings.SaveUsageAsync(_usage);
        if(_showPersonalize) RefreshUsageText();
    }

    // WM_POWERBROADCAST is observed only; do not handle/veto Windows power transitions.
    internal void UsagePowerEvent(int powerEvent)
    {
        // Independent, in-memory display clock even when the optional usage ledger is unavailable.
        ControlPanel.XrayService?.SessionDuration.Power(powerEvent);
        if(_usage==null || Volatile.Read(ref _usageStopped)!=0)return;
        if(powerEvent==4) // PBT_APMSUSPEND
        {
            _usageSuspended=true; _usageClock?.Stop();
            _usage.Observe(false,DateTimeOffset.UtcNow,MonoNow(),creditPrevious:UsageCoreAlive());
            _=_settings.SaveUsageAsync(_usage);
        }
        else if(powerEvent==18) // PBT_APMRESUMEAUTOMATIC: also delivered on user-initiated wake
        {
            // If Windows didn't send a suspend notification, drop the unobserved span.
            _usage.Observe(false,DateTimeOffset.UtcNow,MonoNow(),creditPrevious:false);
            _usageSuspended=false; ObserveUsageState();
        }
    }

    private void UsageClockTick(DispatcherQueueTimer sender,object args)=>ObserveUsageState();
    private void ObserveUsageState()
    {
        var ledger=_usage;
        if(ledger==null || Volatile.Read(ref _usageStopped)!=0)return;
        bool session=ControlPanel.IsRunning && ControlPanel.ActiveServer!=null;
        bool observedRunning=session && UsageCoreAlive();
        bool live=observedRunning && !_usageSuspended && !ControlPanel.IsReapplying;
        // A scheduled sample finding a dead core must not credit the unobserved tail.
        // On an orderly stop/reapply the transition itself closes the active interval.
        ledger.Observe(live,DateTimeOffset.UtcNow,MonoNow(),creditPrevious:observedRunning);
        if(live) { if(_usageClock?.IsRunning==false) _usageClock.Start(); }
        else _usageClock?.Stop();
        _=_settings.SaveUsageAsync(ledger);
        if(_showPersonalize) RefreshUsageText();
    }

    private void RefreshUsageText()
    {
        if(!_usageLoaded)return;
        Personalize.SetLocalUsage(_usage?.Totals(DateTimeOffset.UtcNow));
    }

    internal void StopSessionUsage(bool fastShutdown)
    {
        if(Interlocked.Exchange(ref _usageStopped,1)!=0)return;
        if(_usageClock is { } timer)
        {
            void StopTimer()
            {
                try{timer.Stop();timer.Tick-=UsageClockTick;}catch(Exception){}
            }
            if (_uiDispatcher?.HasThreadAccess!=false)StopTimer();
            else _uiDispatcher.TryEnqueue(StopTimer);
        }
        var ledger=_usage;
        if(ledger==null)return;
        ControlPanel.AutomaticRecoveryConfirmed-=OnUsageRecoveryConfirmed;
        ControlPanel.XrayService.RunningChanged-=UsageCoreState;
        ledger.Observe(false,DateTimeOffset.UtcNow,MonoNow(),creditPrevious:UsageCoreAlive());
        // Background writes don't need a UI continuation. Never hold shutdown/network cleanup
        // hostage to I/O; after an abnormal exit the last completed minute remains on disk.
        var save=_settings.SaveUsageAsync(ledger);
        if(!fastShutdown && !save.IsCompleted)try{save.Wait(TimeSpan.FromMilliseconds(150));}catch(Exception){}
    }
}
