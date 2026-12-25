using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using XrayUI.Helpers;
using XrayUI.Models;
using XrayUI.Services;

namespace XrayUI.ViewModels;

// Measurements of a live session are not interchangeable with isolated node benchmarks:
// custom/split routing may send the HTTPS test host direct. Never feed those results to smart
// ranking or to a server's measured latency cache. Stop/reapply/method changes retire the sample.
public partial class ControlPanelViewModel
{
    private CancellationTokenSource? _livePing;
    private int? _livePingMs;
    internal Func<ServerEntry,string,int?,CancellationToken,Task<int>>? LivePingProbe { get; set; }
    internal Func<ServerEntry,string,int,Task>? SaveLivePing { get; set; }
    private string LiveMethod => ProbeMethods.Normalize(ReadDashboardMethod());
    private string LiveMethodName => LiveMethod switch { "head"=>"HEAD", "connect"=>"TCP", "icmp"=>"ICMP", _=>"GET" };
    public bool CanMeasureLivePing => IsRunning && !IsReapplying && ActiveServer!=null && _livePing==null && LivePingProbe!=null;
    public string LivePingHint => Loc.Format(ProbeMethods.ViaProxy(LiveMethod)?"LivePing_SessionHint":"LivePing_EndpointHint", ActiveServer?.Name??"",LiveMethodName);
    public string LivePingCaption => _livePing!=null ? L.ServerDetail_Testing : _livePingMs is int ms ? FormatLivePing(ms) : Loc.GetString("LivePing_Action");
    internal string? LivePingMetric => _livePing!=null ? L.ServerDetail_Testing :
        _livePingMs is int ms ? $"{FormatLivePing(ms)} · {LiveMethodName}" : null;
    private static string FormatLivePing(int ms) => ms switch {
        >=0 => Loc.Format("ServerDetail_LatencyMs",ms), -1=>L.ServerDetail_Timeout,
        ProbePathGuard.Unmeasurable=>Loc.GetString("Latency_NotMeasured"), _=>L.ServerDetail_Failed };

    private void NotifyLivePing()
    {
        OnPropertyChanged(nameof(CanMeasureLivePing)); OnPropertyChanged(nameof(LivePingCaption));
        OnPropertyChanged(nameof(LivePingHint)); OnPropertyChanged(nameof(LivePingMetric));
        MeasureLivePingCommand.NotifyCanExecuteChanged();
    }
    internal void InvalidateLivePing()
    {
        var run=_livePing; _livePing=null; _livePingMs=null;
        run?.Cancel(); NotifyLivePing();
    }
    [RelayCommand(CanExecute=nameof(CanMeasureLivePing))]
    private async Task MeasureLivePing()
    {
        if(!CanMeasureLivePing || ActiveServer is not {} node || LivePingProbe is not {} probe) return;
        var mode=LiveMethod; var port=ActiveLocalProxyPort; var run=new CancellationTokenSource();
        _livePing=run; NotifyLivePing();
        bool Current() => ReferenceEquals(_livePing,run) && ReferenceEquals(ActiveServer,node) &&
            !IsReapplying && mode==LiveMethod && port==ActiveLocalProxyPort && !run.IsCancellationRequested;
        try
        {
            int ms=(!ProbeMethods.ViaProxy(mode) && IsTunMode) ? ProbePathGuard.Unmeasurable : await probe(node,mode,port,run.Token);
            if(Current())
            {
                _livePingMs=ms;
                // Only persist a value to the node's cache when attributable to that node.
                // TUN can make a TCP/ICMP endpoint appear local. Do not report a false near-zero value.
                if(ms!=ProbePathGuard.Unmeasurable && !IsTunMode && (!ProbeMethods.ViaProxy(mode) || (_qualityRoutesViaNode && !IsCustomConfigActive)) && SaveLivePing is {} save)
                    await save(node,mode,ms);
            }
        }
        catch(OperationCanceledException) when(run.IsCancellationRequested) { }
        catch(Exception) { if(Current()) _livePingMs=HttpLatencyMeasurement.Failed; }
        finally { if(ReferenceEquals(_livePing,run)) _livePing=null; run.Dispose(); NotifyLivePing(); }
    }
}

public sealed partial class ServerListViewModel
{
    internal ControlPanelViewModel? LiveLatencyOwner { get; set; }
    internal Task SaveSessionPingAsync(ServerEntry node,string mode,int ms) =>
        Servers.Contains(node) && LatencyTestMode==mode ? RecordDetailMeasurementAsync(node,mode,ms) : Task.CompletedTask;
    internal async Task<int> MeasureSessionPingAsync(ServerEntry node,string mode,int? port,CancellationToken ct)
    {
        if(!ProbeMethods.ViaProxy(mode))
            return await MeasureEndpointAsync(node,Servers.ToArray(),mode,ct);
        if(port is not (>0 and <=65535)) return ProbePathGuard.Unmeasurable;
        // No system proxy/direct fallback, no temporary core. A live mixed/HTTP inbound supports HTTP CONNECT.
        using var client=ConnectionChecks.Via(port.Value,socks:false,discardUnreadBody:true);
        var budget=TimeSpan.FromSeconds(7);
        var result=await HttpLatencyMeasurement.MeasureAsync(client,ConnectionChecks.Primary,budget,ct,mode=="head");
        return result>=0 ? result : await HttpLatencyMeasurement.MeasureAsync(client,ConnectionChecks.Secondary,budget,ct,mode=="head");
    }
}
