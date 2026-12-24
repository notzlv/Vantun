using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using XrayUI.Helpers;
using XrayUI.Models;
using XrayUI.Services;

namespace XrayUI.ViewModels;

public sealed partial class ServerListViewModel
{
    internal int CountIdentical(ServerEntry server) =>
        ProbeGroups.Create(Servers).Values.FirstOrDefault(g => g.Contains(server))?.Count ?? 1;

    internal async Task<string?> ReadCheckHintAsync(ServerEntry server)
    {
        var sub = _knownSubscriptions.FirstOrDefault(x => x.Id == server.SubscriptionId);
        if (sub == null) return null;
        string? hint = null;
        await FetchSubscriptionAsync(sub.Url, null, sub.SendHwid, headersOnly: true, inspect: response =>
        {
            if (response.Headers.TryGetValues("ping-type", out var modes) &&
                modes.Contains("proxy-head", StringComparer.OrdinalIgnoreCase) &&
                response.Headers.TryGetValues("check-url-via-proxy", out var urls))
                hint = ConnectionChecks.EntryUrl(urls.FirstOrDefault());
        });
        return hint;
    }

    private static string Describe(CheckResult result) => result.State switch
    {
        CheckState.Ok => Loc.Format("ServerDetail_LatencyMs", result.Value),
        CheckState.Http => "HTTP " + result.Value,
        _ => Loc.GetString("Check_" + result.State)
    };

    internal async Task<string> DiagnoseAsync(ServerEntry server, string? entryUrl, CancellationToken ct)
    {
        var nodes = Servers.ToArray();
        if (!XrayConfigBuilder.TryResolveHops(server, nodes, out _, out var entry))
            return Loc.GetString("Check_Core");
        var endpoint = entry ?? server;
        var lines = new System.Collections.Generic.List<string>();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var host = endpoint.Host.Trim('[', ']');
            var ipLiteral = IPAddress.TryParse(host, out _);
            var addresses = await Dns.GetHostAddressesAsync(host, timeout.Token);
            lines.Add("DNS   ·   " + (ipLiteral ? "IP" : Loc.Format("ServerDetail_LatencyMs", timer.ElapsedMilliseconds)));
            if (endpoint.Protocol != "wireguard" && endpoint.Protocol != "hysteria2")
            {
                using var tcp = new TcpClient();
                timer.Restart();
                await tcp.ConnectAsync(addresses, endpoint.Port, timeout.Token);
                lines.Add("TCP   ·   " + Loc.Format("ServerDetail_LatencyMs", timer.ElapsedMilliseconds));
            }
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ArgumentException)
        {
            ct.ThrowIfCancellationRequested();
            lines.Add((lines.Count == 0 ? "DNS" : "TCP") + "   ·   " + Describe(CheckResult.Error(ex)));
        }

        var report = await _realLatencyProbe.DiagnoseAsync(server, nodes, entryUrl, ct);
        if (report.Entry.State != CheckState.Skipped) lines.Add("HEAD   ·   " + Describe(report.Entry));
        lines.Add("Google HTTPS   ·   " + Describe(report.Primary));
        lines.Add("Cloudflare HTTPS   ·   " + Describe(report.Secondary));
        lines.Add("");
        lines.Add(Loc.GetString(report.Primary.Success && report.Secondary.Success ? "Diag_Good" :
            report.Primary.Success || report.Secondary.Success ? "Diag_Partial" :
            report.Entry.Success ? "Diag_OnlyEntry" : "Diag_Failed"));
        return string.Join(Environment.NewLine, lines);
    }
}
