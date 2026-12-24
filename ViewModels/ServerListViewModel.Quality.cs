using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using XrayUI.Helpers;
using XrayUI.Models;
using XrayUI.Services;

namespace XrayUI.ViewModels;

public sealed partial class ServerListViewModel
{
    private ServerQualityHistory _quality = new();
    private HashSet<string> _qualityExclusions = new(StringComparer.Ordinal);
    private CancellationTokenSource? _qualityRun;
    private DateTimeOffset? _qualityLastChoice;
    private string? _qualityScope, _qualitySearch, _qualitySelection;
    private bool _qualityChoosing, _qualityReady;
    private string? _manualQualityId, _summaryScope, _summarySearch, _summaryOwner;
    internal void UseManualQualityTargetOnce(ServerEntry? server)
    {
        if (server!=null && Servers.Contains(server)) _manualQualityId=server.Id;
    }
    private int _qualityDataRevision, _qualitySavedRevision;
    private readonly SemaphoreSlim _qualitySaveGate = new(1,1);

    [ObservableProperty] public partial bool SmartAutoEnabled { get; set; }
    [ObservableProperty] public partial int QualityProfileIndex { get; set; }
    [ObservableProperty] public partial bool SmartEvaluationRunning { get; private set; }
    [ObservableProperty] public partial string SmartQualityStatus { get; private set; } = "";
    [ObservableProperty] public partial string SmartQualitySummary { get; private set; } = "";

    private QualityProfile SelectedQualityProfile => (QualityProfile)Math.Clamp(QualityProfileIndex,0,4);
    public bool CanEvaluateQuality => !_disposed && !SmartEvaluationRunning && !IsTestingLatencies
        && !Servers.Any(s=>s.IsTestingLatency) && VisibleServers.Any(s => CanRunServer(s) && !IsAutoExcluded(s));
    public bool IsAutoExcluded(ServerEntry? s) => s != null && _qualityExclusions.Contains(s.Id);
    private void NotifyQualityCanRun()
    {
        OnPropertyChanged(nameof(CanEvaluateQuality));
        EvaluateQualityCommand.NotifyCanExecuteChanged();
        CancelQualityCommand.NotifyCanExecuteChanged();
    }
    partial void OnSmartEvaluationRunningChanged(bool value)
    {
        NotifyQualityCanRun();
        OnPropertyChanged(nameof(CanToolbarPing));
    }
    partial void OnSmartAutoEnabledChanged(bool value) { _manualQualityId=null; if (_preferencesReady) _ = SavePreferencesAsync(); }
    partial void OnQualityProfileIndexChanged(int value)
    {
        _qualityRun?.Cancel();
        SmartQualitySummary = "";
        if (_preferencesReady) _ = SavePreferencesAsync();
    }
    [RelayCommand] private void ToggleAutoExclusion(ServerEntry? server)
    {
        if (server == null || !Servers.Contains(server)) return;
        _qualityRun?.Cancel();
        if (!_qualityExclusions.Remove(server.Id)) _qualityExclusions.Add(server.Id);
        SmartQualitySummary = "";
        NotifyQualityCanRun();
        if (_preferencesReady) _ = SavePreferencesAsync();
    }
    private bool CanCancelQuality() => SmartEvaluationRunning;
    [RelayCommand(CanExecute = nameof(CanCancelQuality))] private void CancelQuality() => _qualityRun?.Cancel();

    // Rebuilding a ListView briefly clears selection before restoring the very same ID.
    // Reconcile on the UI continuation; cancel genuine navigation, not this transient bounce.
    private async void CheckQualityContext()
    {
        if (_qualityChoosing || (_qualityRun == null && string.IsNullOrEmpty(SmartQualitySummary))) return;
        var run = _qualityRun;
        await Task.Yield();
        if (run != null && ReferenceEquals(_qualityRun, run) && !QualityContextMatches()) run.Cancel();
        if (_qualityRun==null && !string.IsNullOrEmpty(SmartQualitySummary) &&
            (_summaryScope!=ChipKey(SelectedChip) || _summarySearch!=(SearchQuery??"") || _summaryOwner!=SelectedServer?.Id))
        { SmartQualitySummary=""; SmartQualityStatus=""; }
    }
    private bool QualityContextMatches() => !_disposed && _qualityScope == ChipKey(SelectedChip)
        && _qualitySearch == (SearchQuery ?? "") && _qualitySelection == SelectedServer?.Id;

    private static Dictionary<string,ServerEntry> MapNodes(IEnumerable<ServerEntry> nodes)
        => nodes.GroupBy(x => x.Id, StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>g.First(),StringComparer.Ordinal);

    // Names, favourite marks and transient ping state do not invalidate measurements.
    // Include both chain hops; persist keys only inside the Windows-user protected cache.
    private static string KeyFor(ServerEntry node, IReadOnlyDictionary<string,ServerEntry> nodes)
    {
        ServerEntry? entry=null,exit=null;
        if (node.IsChain) { nodes.TryGetValue(node.ChainEntryServerId,out entry); nodes.TryGetValue(node.ChainExitServerId,out exit); }
        return SiteSelectionIdentity.Capture(node,entry,exit,AppJsonSerializerContext.Default.ServerEntry)!;
    }
    private static ServerEntry CloneQualityNode(ServerEntry node)
    {
        var n=new ServerEntry {Id=node.Id,SubscriptionId=node.SubscriptionId,IsFavorite=node.IsFavorite};
        n.CopyConfigFrom(node);
        return n;
    }

    private void RecordQualityProbe(string key, string mode, int ms)
    {
        if (!_qualityReady || !ProbeMethods.ViaProxy(mode) || ms < -2) return;
        _quality.RecordProxyProbe(key, mode, ms, DateTimeOffset.UtcNow);
        _qualityDataRevision++;
    }
    internal void RecordQualityHealth(ServerEntry node, bool reachable)
    {
        if (!_qualityReady || _disposed || !Servers.Contains(node)) return;
        _quality.RecordConnection(KeyFor(node,MapNodes(Servers)),reachable,DateTimeOffset.UtcNow);
        _qualityDataRevision++;
        _ = SaveQualityAsync();
    }
    private async Task SaveQualityAsync()
    {
        if (!_qualityReady || _qualitySavedRevision == _qualityDataRevision || _settings == null) return;
        await _qualitySaveGate.WaitAsync();
        try
        {
            int revision=_qualityDataRevision;
            if (_qualitySavedRevision==revision) return;
            if (await _settings.SaveQualityAsync(_quality)) _qualitySavedRevision=revision;
        }
        finally { _qualitySaveGate.Release(); }
    }
    private void LoadQualitySettings(ClientPreferences p, ServerQualityHistory history)
    {
        _quality=history;
        SmartAutoEnabled=p.SmartAutoEnabled;
        QualityProfileIndex=Math.Clamp(p.QualityProfileIndex,0,4);
        _qualityExclusions=new(p.QualityExcludedIds ?? [],StringComparer.Ordinal);
        _qualityReady=true;
    }
    // Called only for an ordinary interactive start. No outbound traffic and no live auto-switch.
    // Without fresh candidates, require an explicit choice. Excluded rows remain available
    // in manual mode or via an explicit target; never choose them automatically.
    internal ServerEntry? ResolveInteractiveQualityTarget()
    {
        var selected=SelectedServer;
        var manualId=_manualQualityId;
        _manualQualityId=null;
        if (!SmartAutoEnabled || (selected!=null && manualId==selected.Id)) return selected;
        var nodes=MapNodes(Servers);
        var eligible=VisibleServers.Where(x=>CanRunServer(x)&&!IsAutoExcluded(x)).ToArray();
        var byKey=eligible.ToDictionary(x=>KeyFor(x,nodes),x=>x,StringComparer.Ordinal);
        var now=DateTimeOffset.UtcNow;
        var requested=SelectedQualityProfile;
        var fresh=_quality.Rank(byKey.Keys,requested,now)
            .Where(s=> now-s.LastProxySuccess<=TimeSpan.FromHours(2)).Select(s=>s.Id).ToArray();
        var currentKey=selected!=null && !IsAutoExcluded(selected) ? KeyFor(selected,nodes) : null;
        var decision=_quality.Decide(fresh,requested,currentKey,_qualityLastChoice,now);
        if(decision.SelectedId==null || !byKey.TryGetValue(decision.SelectedId,out var best))
        {
            SmartQualityStatus=Loc.GetString("Quality_NoResults");
            return null;
        }
        ShowQualityDecision(byKey,decision,requested,now);
        if (selected?.Id!=best.Id) _qualityLastChoice=now;
        _qualityChoosing=true;
        try { SelectedServer=best; } finally { _qualityChoosing=false; }
        return best;
    }

    private void ShowQualityDecision(IReadOnlyDictionary<string,ServerEntry> byKey,QualityDecision decision,QualityProfile profile,DateTimeOffset now)
    {
        if (decision.SelectedId==null || !byKey.TryGetValue(decision.SelectedId,out var best)) return;
        var score=_quality.Rank(byKey.Keys,profile,now).FirstOrDefault(s=>s.Id==decision.SelectedId);
        if(score==null) return;
        var rows=new List<string> {Loc.Format("Quality_Recommended",best.Name,score.ProxyLatencyMs?.ToString()??"?")};
        if(score.BytesPerSecond is double b) rows.Add(Loc.Format("Quality_SpeedValue",(b/125000d).ToString("0.#",CultureInfo.CurrentCulture)));
        if(score.UsedProfile!=profile) rows.Add(Loc.GetString("Quality_Fallback"));
        var backups=decision.Backups.Where(byKey.ContainsKey).Take(3).Select(k=>byKey[k].Name).ToArray();
        if(backups.Length>0) rows.Add(Loc.Format("Quality_Backups",string.Join(", ",backups)));
        _summaryScope=ChipKey(SelectedChip); _summarySearch=SearchQuery??""; _summaryOwner=best.Id;
        SmartQualitySummary=string.Join("\n",rows);
    }

    // Isolated UI fixtures may substitute only the network edges in a smoke-only build.
#if ZLV_SMOKE_TEST
    private Func<IReadOnlyList<ServerEntry>,IReadOnlyList<ServerEntry>,Action<ServerEntry,int>,CancellationToken,Task>? _qualityTestProbes;
    private Func<IReadOnlyList<ServerEntry>,IReadOnlyList<ServerEntry>,CancellationToken,Task<IReadOnlyDictionary<string,double?>>>? _qualityTestSpeed;
#endif
    private Task QualitySweep(IReadOnlyList<ServerEntry> candidates,IReadOnlyList<ServerEntry> all,Action<ServerEntry,int> result,CancellationToken ct)
    {
#if ZLV_SMOKE_TEST
        if(_qualityTestProbes!=null) return _qualityTestProbes(candidates,all,result,ct);
#endif
        return _realLatencyProbe.ProbeAllAsync(candidates,all,result,ct);
    }
    private Task<IReadOnlyDictionary<string,double?>> QualitySpeeds(IReadOnlyList<ServerEntry> candidates,IReadOnlyList<ServerEntry> all,CancellationToken ct)
    {
#if ZLV_SMOKE_TEST
        if(_qualityTestSpeed!=null) return _qualityTestSpeed(candidates,all,ct);
#endif
        return _realLatencyProbe.MeasureCandidateSpeedsAsync(candidates,all,ct);
    }

    [RelayCommand(CanExecute = nameof(CanEvaluateQuality))]
    private async Task EvaluateQuality()
    {
        if(!CanEvaluateQuality) return;
        using var run=new CancellationTokenSource();
        _qualityRun=run;
        _qualityScope=ChipKey(SelectedChip); _qualitySearch=SearchQuery??""; _qualitySelection=SelectedServer?.Id;
        var ct=run.Token;
        SmartQualitySummary="";
        SmartEvaluationRunning=true;
        try
        {
            var profile=SelectedQualityProfile;
            // Freeze connection details as well as IDs. A subscription may refresh while the core runs.
            var all=Servers.Select(CloneQualityNode).ToArray();
            var frozen=MapNodes(all);
            var candidates=VisibleServers.Where(x=>CanRunServer(x)&&!IsAutoExcluded(x)&&frozen.ContainsKey(x.Id))
                .Select(x=>frozen[x.Id]).DistinctBy(x=>x.Id).ToArray();
            var keys=candidates.ToDictionary(x=>x.Id,x=>KeyFor(x,frozen),StringComparer.Ordinal);
            var successes=new HashSet<string>(StringComparer.Ordinal);
            if(candidates.Length==0){SmartQualityStatus=Loc.GetString("Quality_NoCandidates");return;}
            int done=0;
            SmartQualityStatus=Loc.Format("Quality_Progress",0,candidates.Length);
            // Bound temporary cores, port allocations and task fan-out on large subscriptions.
            foreach(var batch in candidates.Chunk(32))
            {
                ct.ThrowIfCancellationRequested();
                var results=new Dictionary<string,int>(StringComparer.Ordinal);
                await QualitySweep(batch,all,(s,ms)=>{ if(!ct.IsCancellationRequested) results[s.Id]=ms; },ct);
                ct.ThrowIfCancellationRequested();
                foreach(var (id,ms) in results)
                {
                    if(!keys.TryGetValue(id,out var key)) continue;
                    RecordQualityProbe(key,"real",ms);
                    if(ms>=0) successes.Add(key);
                }
                done+=batch.Length;
                SmartQualityStatus=Loc.Format("Quality_Progress",done,candidates.Length);
            }
            var byKey=candidates.ToDictionary(x=>keys[x.Id],x=>x,StringComparer.Ordinal);
            // An earlier unavailability must not prevent a new AI test from recovering a candidate.
            var shortlistProfile=profile==QualityProfile.AI ? QualityProfile.Balanced : profile;
            var top=_quality.Rank(successes,shortlistProfile,DateTimeOffset.UtcNow).Take(3).Select(s=>byKey[s.Id]).ToArray();
            if(top.Length>0)
            {
                SmartQualityStatus=Loc.Format("Quality_Deep",top.Length);
                var confirmed=new HashSet<string>(StringComparer.Ordinal);
                await QualitySweep(top,all,(s,ms)=>{
                    if(ct.IsCancellationRequested)return;
                    var key=keys[s.Id]; RecordQualityProbe(key,"real",ms);
                    if(ms>=0) confirmed.Add(key);
                },ct);
                ct.ThrowIfCancellationRequested();
                var firstTop=top.Select(n=>keys[n.Id]).ToHashSet(StringComparer.Ordinal);
                if(confirmed.Count==0)
                {
                    // The initial finalists all failed their second GET. Try at most three
                    // more instead of promoting a single-sample candidate as verified.
                    var next=_quality.Rank(successes.Where(k=>!firstTop.Contains(k)),shortlistProfile,DateTimeOffset.UtcNow)
                        .Take(3).Select(x=>byKey[x.Id]).ToArray();
                    if(next.Length>0)
                    {
                        SmartQualityStatus=Loc.Format("Quality_Deep",next.Length);
                        await QualitySweep(next,all,(s,ms)=>{
                            if(ct.IsCancellationRequested)return;
                            var k=keys[s.Id]; RecordQualityProbe(k,"real",ms);
                            if(ms>=0) confirmed.Add(k);
                        },ct);
                        ct.ThrowIfCancellationRequested();
                    }
                }
                successes.IntersectWith(confirmed);
                top=_quality.Rank(successes,shortlistProfile,DateTimeOffset.UtcNow).Take(3).Select(x=>byKey[x.Id]).ToArray();
            }
            if(top.Length>0 && profile is QualityProfile.Balanced or QualityProfile.Speed)
            {
                SmartQualityStatus=Loc.GetString("Quality_SpeedTesting");
                var speeds=await QualitySpeeds(top,all,ct);
                ct.ThrowIfCancellationRequested();
                foreach(var n in top)
                    if(speeds.TryGetValue(n.Id,out var speed)&&speed is >0 && double.IsFinite(speed.Value))
                    {
                        _quality.RecordThroughput(keys[n.Id],speed.Value*125000d,DateTimeOffset.UtcNow);
                        _qualityDataRevision++;
                    }
            }
            if(profile==QualityProfile.AI) foreach(var n in top)
            {
                bool? api=await ProbeAiEndpoint(n,all,ct);
                ct.ThrowIfCancellationRequested();
                if(api is bool available){ _quality.RecordAiAccess(keys[n.Id],available,DateTimeOffset.UtcNow); _qualityDataRevision++; }
            }
            ct.ThrowIfCancellationRequested();
            if(!QualityContextMatches()) { SmartQualityStatus=Loc.GetString("Quality_Cancelled");return; }
            var live=MapNodes(Servers);
            var current=VisibleServers.Where(x=>CanRunServer(x)&&!IsAutoExcluded(x)&&keys.TryGetValue(x.Id,out var k)&&successes.Contains(k)&&KeyFor(x,live)==k)
                .ToDictionary(x=>keys[x.Id],x=>x,StringComparer.Ordinal);
            var now=DateTimeOffset.UtcNow;
            var old=SelectedServer is { } sel && keys.TryGetValue(sel.Id,out var selKey)?selKey:null;
            var decision=_quality.Decide(current.Keys,profile,old,_qualityLastChoice,now);
            if(decision.SelectedId==null || !current.TryGetValue(decision.SelectedId,out var pick)){SmartQualityStatus=Loc.GetString("Quality_NoResults");return;}
            ShowQualityDecision(current,decision,profile,now);
            SmartQualityStatus=Loc.GetString("Quality_Done");
            // Explicit evaluation selects a row for the next connect. Never stop/switch the active core here.
            if(SelectedServer?.Id!=pick.Id) _qualityLastChoice=now;
            _manualQualityId=null;
            _qualityChoosing=true;
            try { SelectedServer=pick; } finally { _qualityChoosing=false; }
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested) { SmartQualityStatus=Loc.GetString("Quality_Cancelled"); }
        catch(Exception ex) { System.Diagnostics.Debug.WriteLine("[Quality] "+ex.GetType().Name); SmartQualityStatus=Loc.GetString("Quality_Failed"); }
        finally
        {
            _qualityRun=null; SmartEvaluationRunning=false;
            await SaveQualityAsync();
        }
    }

    // A provider API response is not proof of account or chat access. Authenticate nothing;
    // classify only a recognizable JSON error contract, never a 200 shell/challenge/redirect.
    private async Task<bool?> ProbeAiEndpoint(ServerEntry node,ServerEntry[] nodes,CancellationToken ct)
    {
        bool? result=null;
        await _realLatencyProbe.WithNodeAsync(node,nodes,async port=>{
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                using var client=ConnectionChecks.Via(port,discardUnreadBody:true);
                using var req=new HttpRequestMessage(HttpMethod.Get,"https://api.openai.com/v1/models");
                using var res=await client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,timeout.Token).ConfigureAwait(false);
                if(res.Headers.Contains("cf-mitigated") || res.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                   || !string.Equals(res.Content.Headers.ContentType?.MediaType,"application/json",StringComparison.OrdinalIgnoreCase)) return;
                await using var stream=await res.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                var bytes=new byte[8193];
                var len=await stream.ReadAtLeastAsync(bytes,bytes.Length,false,timeout.Token).ConfigureAwait(false);
                if(len==0 || len==bytes.Length) return;
                using var doc=JsonDocument.Parse(bytes.AsMemory(0,len));
                if(!doc.RootElement.TryGetProperty("error",out var err) || err.ValueKind!=JsonValueKind.Object)return;
                string? code=err.TryGetProperty("code",out var c)&&c.ValueKind==JsonValueKind.String?c.GetString():null;
                string? message=err.TryGetProperty("message",out var m)&&m.ValueKind==JsonValueKind.String?m.GetString():null;
                if(code=="unsupported_country_region_territory") result=false;
                else if(res.StatusCode==HttpStatusCode.Unauthorized && (code=="missing_api_key" ||
                        message?.Contains("Missing bearer",StringComparison.OrdinalIgnoreCase)==true)) result=true;
            }
            catch(OperationCanceledException) when(!ct.IsCancellationRequested){}
            catch(Exception e) when(e is HttpRequestException or JsonException or System.IO.IOException){}
        },ct);
        return result;
    }
}
