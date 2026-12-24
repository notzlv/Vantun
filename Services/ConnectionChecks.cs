using System;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace XrayUI.Services;

internal enum CheckState { Ok, Timeout, Dns, Refused, Transport, Tls, Http, Core, Skipped }
internal readonly record struct CheckResult(CheckState State, int Value = 0)
{
    internal bool Success => State == CheckState.Ok;
    internal static CheckResult Error(Exception e) => e switch
    {
        OperationCanceledException => new(CheckState.Timeout),
        HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } => new(CheckState.Tls),
        HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError } => new(CheckState.Dns),
        _ when e.GetBaseException() is SocketException socket => socket.SocketErrorCode switch
        {
            SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => new(CheckState.Dns),
            SocketError.ConnectionRefused => new(CheckState.Refused),
            SocketError.TimedOut => new(CheckState.Timeout),
            _ => new(CheckState.Transport)
        },
        _ => new(CheckState.Transport)
    };
}

internal static class ConnectionChecks
{
    internal const string Primary = "https://www.gstatic.com/generate_204";
    internal const string Secondary = "https://cp.cloudflare.com/generate_204";

    // HEAD is opt-in and never used to infer Internet access or trigger recovery.
    // Only run after the user previews and confirms the destination.
    internal static string? EntryUrl(string? text)
    {
        if (!Uri.TryCreate(text, UriKind.Absolute, out var u) || u.IsLoopback ||
            u.Scheme is not ("http" or "https") || !u.IsDefaultPort ||
            u.HostNameType != UriHostNameType.Dns || !u.Host.Contains('.') ||
            u.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            u.UserInfo.Length != 0 || u.Query.Length != 0 || u.Fragment.Length != 0 ||
            u.AbsolutePath != "/generate_204") return null;
        return u.AbsoluteUri;
    }

    internal static HttpClient Via(int port, bool socks = true, bool discardUnreadBody = false)
    {
        var handler = new SocketsHttpHandler
        {
            Proxy = new WebProxy($"{(socks ? "socks5" : "http")}://127.0.0.1:{port}"),
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = true
        };
        // Probes examining only headers or a bounded prefix do not need to drain a large site for reuse.
        if (discardUnreadBody) handler.MaxResponseDrainSize = 0;
        return new(handler);
    }

    internal static async Task<CheckResult> RequestAsync(HttpClient client, string url,
        CancellationToken ct, bool head = false)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(7));
        try
        {
            using var request = new HttpRequestMessage(head ? HttpMethod.Head : HttpMethod.Get, url);
            long start = Stopwatch.GetTimestamp();
            using var reply = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                limit.Token).ConfigureAwait(false);
            return reply.StatusCode == HttpStatusCode.NoContent
                ? new(CheckState.Ok, (int)Stopwatch.GetElapsedTime(start).TotalMilliseconds)
                : new(CheckState.Http, (int)reply.StatusCode);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return CheckResult.Error(ex);
        }
    }

    internal static async Task<bool> ReachableAsync(int port, CancellationToken ct)
    {
        using var client = Via(port, socks: false);
        var primary = await RequestAsync(client, Primary, ct).ConfigureAwait(false);
        if (primary.Success) return true;
        var secondary = await RequestAsync(client, Secondary, ct).ConfigureAwait(false);
        // An HTTP policy response after TLS is evidence of a working path.
        return secondary.Success || primary.State == CheckState.Http || secondary.State == CheckState.Http;
    }
}

internal sealed record NodeReport(CheckResult Primary, CheckResult Secondary, CheckResult Entry);
