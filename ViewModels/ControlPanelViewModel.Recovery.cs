using System;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;
using XrayUI.Helpers;
using XrayUI.Models;
using XrayUI.Services;

namespace XrayUI.ViewModels;

public partial class ControlPanelViewModel
{
    private CancellationTokenSource? _monitor;
    private string? _healthText;
    private volatile bool _exiting;
    public bool RecoveryEnabled { get; private set; }
    internal event Action? AutomaticRecoveryConfirmed;

    internal void InitializeRecovery(bool enabled) => RecoveryEnabled = enabled;

    internal async Task SetRecoveryAsync(bool enabled)
    {
        var settings = await _settings.LoadSettingsAsync();
        settings.Preferences.AutoRecover = enabled;
        await TrySaveSettingsAsync(settings, "connection recovery");
        RecoveryEnabled = enabled;
        MonitorSession();
    }

    public void ShutdownMonitor()
    {
        _exiting = true;
        _monitor?.Cancel();
    }

    private void MonitorSession()
    {
        InvalidateLivePing();
        _monitor?.Cancel();
        _monitor = null;
        _healthText = null;
        LastDiagnosticHealth = null;
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ConnectionHeading));
        NotifyDashboardPresentation();
        if (!IsRunning || _activeServer is null || _exiting) return;
        _monitor = new CancellationTokenSource();
        _ = WatchAsync(_activeServer, _monitor);
    }

    private static (bool Online, bool Tun) Interfaces()
    {
        bool online = false, tun = false;
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up) continue;
            if (adapter.Name.Equals(XrayConfigConstants.TunInterfaceName, StringComparison.OrdinalIgnoreCase))
                tun = true;
            else if (!TunService.IsTunLikeInterface(adapter) && adapter.GetIPProperties().GatewayAddresses.Any())
                online = true;
        }
        return (online, tun);
    }

    private async Task<Health> InspectAsync(CancellationToken ct)
    {
        if (!RecoveryEnabled) return _xray.IsRunning ? Health.Healthy : Health.CoreExited;
        var net = await Task.Run(Interfaces, ct);
        if (!net.Online) return Health.Offline;
        if (!_xray.IsRunning) return Health.CoreExited;
        if (IsTunMode && !IsCustomConfigActive && !net.Tun) return Health.TunMissing;
        // A custom profile may expose only authenticated or protocol-specific inbounds.
        if (IsCustomConfigActive || ActiveLocalProxyPort is not int port) return Health.Healthy;
        var node = _activeServer;
        var reachable = await ConnectionChecks.ReachableAsync(port, ct);
        ct.ThrowIfCancellationRequested();
        if (node != null && ReferenceEquals(node,_activeServer) && !IsReapplying
            && _qualityRoutesViaNode && !IsCustomConfigActive && !IsTunMode)
            RecordRouteHealth?.Invoke(node,reachable);
        return reachable ? Health.Healthy : Health.NoResponse;
    }

    private void HealthText(string? text)
    {
        if (text == _healthText) return;
        _healthText = text;
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ConnectionHeading));
        NotifyDashboardPresentation();
        if (text != null) _xray.AppendDiagnosticLog("[Vantun] " + text);
    }

    // Runs on the UI context. Every session has its own token, including reconnects
    // to the same server. No callback can bring a manually stopped session back.
    private async Task WatchAsync(ServerEntry server, CancellationTokenSource source)
    {
        var ct = source.Token;
        var policy = new RecoveryPolicy();
        var confirmation = new RecoveryConfirmation();
        bool Current() => !ct.IsCancellationRequested && !_exiting && IsRunning &&
            ReferenceEquals(server, _activeServer);
        try
        {
            var next = DateTimeOffset.UtcNow.AddSeconds(12);
            while (Current())
            {
                await Task.Delay(2000, ct);
                if (IsReapplying || !Current()) continue;
                if (_xray.IsRunning && (!RecoveryEnabled || DateTimeOffset.UtcNow < next)) continue;
                Health health;
                try { health = await InspectAsync(ct); }
                catch (NetworkInformationException) { health = Health.Offline; }
                if (!Current() || IsReapplying) continue;
                LastDiagnosticHealth = health;
                next = DateTimeOffset.UtcNow.AddSeconds(health == Health.Healthy ? 45 : 5);
                HealthText(health == Health.Healthy ? null : Loc.GetString("Health_" + health));
                if (confirmation.Observe(health == Health.Healthy && _xray.IsRunning))
                    AutomaticRecoveryConfirmed?.Invoke();
                var step = policy.Observe(health, RecoveryEnabled);
                if (step == RecoveryStep.Wait) continue;

                if (step == RecoveryStep.Retry)
                {
                    HealthText(Loc.Format("Health_Retry", policy.DelaySeconds));
                    await Task.Delay(TimeSpan.FromSeconds(policy.DelaySeconds), ct);
                    if (!Current() || IsReapplying) continue;
                    // Recheck before disrupting a recovered connection.
                    try
                    {
                        if (await InspectAsync(ct) != health) { next = DateTimeOffset.MinValue; continue; }
                    }
                    catch (NetworkInformationException) { next = DateTimeOffset.MinValue; continue; }
                }

                await _reapplyLock.WaitAsync(ct);
                try
                {
                    if (!Current() || IsReapplying) continue;
                    BeginDashboardWork(step == RecoveryStep.Stop ? DashboardWork.Stop : DashboardWork.Recover);
                    if (step == RecoveryStep.Stop)
                    {
                        if (!_xray.IsRunning || health == Health.TunMissing)
                            await StopCurrentSessionAsync();
                        HealthText(Loc.GetString("Health_Stopped"));
                        return;
                    }

                    policy.Attempted();
                    await RecoverCoreAsync(server, ct);
                    if (Current() && _xray.IsRunning) confirmation.Restarted();
                    next = DateTimeOffset.UtcNow.AddSeconds(5);
                    HealthText(Loc.GetString("Health_Verify"));
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    _xray.AppendDiagnosticLog("[Vantun] " + ex.GetType().Name);
                    HealthText(Loc.GetString(CoreStartupDiagnosis.Parse(_xray.LastError).Problem == CoreStartupProblem.PortInUse
                        ? "Health_Port" : "Health_RetryFailed"));
                }
                finally
                {
                    IsReapplying = false;
                    _reapplyLock.Release();
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _xray.AppendDiagnosticLog("[Vantun] " + ex.GetType().Name);
            if (Current()) HealthText(Loc.GetString("Health_Stopped"));
        }
        finally
        {
            if (ReferenceEquals(_monitor, source)) _monitor = null;
            source.Dispose();
        }
    }

    private async Task RecoverCoreAsync(ServerEntry server, CancellationToken ct)
    {
        var settings = await _settings.LoadSettingsAsync();
        if (settings.IsFailedLoadFallback) throw new InvalidOperationException();
        ApplyLiveSessionState(settings);
        var config = await BuildForNextStartAsync(server, settings, IsTunMode);
        ct.ThrowIfCancellationRequested();
        // Keep the requested server, routing rules and mode. Never fall back to direct.
        if (IsTunMode)
        {
            await TunTeardownPolicy.StopThenReleaseAsync(_xray.StopAsync, ReleaseTunStateAsync);
            settings.IsTunMode = true;
        }
        ct.ThrowIfCancellationRequested();
        if (!await _xray.StartAsync(config)) throw new InvalidOperationException();
        if (_exiting) { _xray.StopForShutdown(); return; }
        _activeLocalProxyPort = config.SystemProxyPort;
        _qualityRoutesViaNode = config.IsUnconditionalProxyRoute;
        if (IsTunMode)
        {
            _tunService.DiscardLegacyMarker(settings);
            await TrySaveSettingsAsync(settings, "recovered TUN");
        }
        else ApplySystemProxy(config.SystemProxyPort);
    }
}
