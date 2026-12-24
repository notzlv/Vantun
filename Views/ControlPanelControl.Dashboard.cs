using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Dispatching;
using XrayUI.Models;
using XrayUI.Services;

namespace XrayUI.Views;

public sealed partial class ControlPanelControl
{
    private DispatcherQueueTimer? _sessionTimer;
    private ServerEntry? _sessionNode;
    private bool _canRender = true;
#if ZLV_SMOKE_TEST
    internal bool IsSessionTimerRunning => _sessionTimer?.IsRunning == true;
#endif
    internal void SetDashboardRendering(bool value)
    {
        if (_canRender == value) return;
        _canRender = value;
        UpdateSession();
    }
    private void ConnectSessionUi()
    {
        ViewModel.PropertyChanged += SessionChanged;
        _sessionTimer ??= DispatcherQueue.CreateTimer();
        _sessionTimer.Interval = TimeSpan.FromMinutes(1);
        _sessionTimer.Tick += TickSession;
        UpdateSession();
    }
    private void DisconnectSessionUi()
    {
        if (_sessionTimer != null) { _sessionTimer.Stop(); _sessionTimer.Tick -= TickSession; }
        ViewModel.PropertyChanged -= SessionChanged;
        AttachSessionNode(null);
    }
    private void TickSession(DispatcherQueueTimer sender, object args) => UpdateSession();
    private void SessionChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(ControlPanelViewModel.IsRunning) or nameof(ControlPanelViewModel.StatusText))
            UpdateSession();
    }
    private void NodeChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(ServerEntry.Name) or nameof(ServerEntry.LatencyText)) UpdateSession();
    }
    private void AttachSessionNode(ServerEntry? server)
    {
        if (ReferenceEquals(server,_sessionNode)) return;
        if (_sessionNode != null) _sessionNode.PropertyChanged -= NodeChanged;
        _sessionNode = server;
        if (server != null) server.PropertyChanged += NodeChanged;
    }
    private void UpdateSession()
    {
        if (_sessionTimer == null || ViewModel == null) return;
        var server = ViewModel.ActiveServer;
        bool active = _canRender && server != null && ViewModel.IsRunning;
        AttachSessionNode(active ? server : null);
        SessionMetrics.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        if (!active || server == null) { _sessionTimer.Stop(); return; }
        var code = CountryFlag.Code(server.Name);
        string country = code?.ToUpperInvariant() ?? "—";
        try { if (code != null) country = new RegionInfo(country).DisplayName; } catch (ArgumentException) { }
        CountryMetric.Text = country;
        var method = ViewModel.ReadDashboardMethod() switch { "head" => "HEAD", "connect" => "TCP", "icmp" => "ICMP", _ => "GET" };
        PingMetric.Text = server.HasLatency ? $"{server.LatencyText} · {method}" : "—";
        var quality = ViewModel.ReadDashboardScore(server);
        QualityMetric.Text = quality is double q ? $"{Math.Round(q):0}/100" : "—";
        var elapsed = ViewModel.SessionStartedAt > 0 ? Stopwatch.GetElapsedTime(ViewModel.SessionStartedAt) : TimeSpan.Zero;
        TimeMetric.Text = $"{(long)elapsed.TotalHours:00}:{elapsed.Minutes:00}";
        if (!_sessionTimer.IsRunning) _sessionTimer.Start();
    }
}
