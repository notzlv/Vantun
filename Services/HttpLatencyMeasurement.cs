using System;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace XrayUI.Services;

internal static class HttpLatencyMeasurement
{
    internal const int Timeout = -1;
    internal const int Failed = -2;

    // A new HTTP connection per sample, including SOCKS and TLS setup.
    internal static async Task<int> MeasureAsync(HttpClient client, string url,
        TimeSpan budget, CancellationToken cancellationToken, bool head = false)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(budget);
        try
        {
            using var request = new HttpRequestMessage(head ? HttpMethod.Head : HttpMethod.Get, url);
            request.Headers.ConnectionClose = true;
            request.Headers.CacheControl = new() { NoCache = true };
            long start = Stopwatch.GetTimestamp();
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead,
                deadline.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.NoContent) return Failed;
            return (int)Math.Ceiling(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Timeout;
        }
        catch (HttpRequestException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Failed;
        }
    }
}
