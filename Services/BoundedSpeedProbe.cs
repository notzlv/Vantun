using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using XrayUI.Models;

namespace XrayUI.Services;

// Explicit download-only sample to one public test host. No ID, credentials, account,
// subscription, upload, alternate host or direct fallback is part of the request.
internal static class BoundedSpeedProbe
{
    internal const int SampleBytes = 256 * 1024;
    internal const int CandidateLimit = 3;
    internal const string DownloadUrl = "https://fsn1-speed.hetzner.com/100MB.bin";
    private static readonly TimeSpan HttpBudget = TimeSpan.FromSeconds(7);
    private static readonly TimeSpan NodeBudget = TimeSpan.FromSeconds(12);

    // The shortlist is already ranked by the caller. Snapshot on the caller's UI thread;
    // never enumerate a changing observable server list or start multiple cores in parallel.
    internal static async Task<IReadOnlyDictionary<string, double?>> MeasureRankedAsync(
        IReadOnlyList<ServerEntry> ranked, Func<ServerEntry, CancellationToken, Task<double?>> measure,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var unique = new HashSet<string>(StringComparer.Ordinal);
        var shortlist = ranked.Where(n => n != null && !string.IsNullOrEmpty(n.Id) && unique.Add(n.Id))
                              .Take(CandidateLimit).Select(n => (Node: n, Id: n.Id)).ToArray();
        var results = new Dictionary<string, double?>(StringComparer.Ordinal);
        foreach (var (node, id) in shortlist)
        {
            ct.ThrowIfCancellationRequested();
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(NodeBudget);
            double? value;
            try
            {
                value = await measure(node, limit.Token);
                ct.ThrowIfCancellationRequested();
                if (limit.IsCancellationRequested || value is not > 0 || !double.IsFinite(value.Value)) value = null;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { value = null; }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TimeoutException)
            {
                ct.ThrowIfCancellationRequested();
                value = null;
            }
            results[id] = value;
        }
        return results;
    }

    // Mbps = verified HTTP payload bits / elapsed seconds, including TCP/TLS/TTFB overhead.
    // A small end-to-end transfer to one location is NOT a line-rate bandwidth benchmark.
    internal static async Task<double?> MeasureHttpAsync(HttpClient client, CancellationToken ct,
        TimeProvider? clock = null)
    {
        ct.ThrowIfCancellationRequested();
        clock ??= TimeProvider.System;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(HttpBudget);
        using var request = new HttpRequestMessage(HttpMethod.Get, DownloadUrl);
        request.Headers.Range = new RangeHeaderValue(0, SampleBytes - 1);
        request.Headers.AcceptEncoding.ParseAdd("identity");
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        request.Headers.ConnectionClose = true;
        var started = clock.GetTimestamp();
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token)
                .ConfigureAwait(false);
            limit.Token.ThrowIfCancellationRequested();
            var headers = response.Content.Headers;
            var range = headers.ContentRange;
            // A server that ignores Range can try to send 100 MB. Reject it BEFORE opening
            // the body. Production uses MaxResponseDrainSize=0, so disposing cannot drain it.
            if (response.StatusCode != HttpStatusCode.PartialContent ||
                range == null || !string.Equals(range.Unit, "bytes", StringComparison.OrdinalIgnoreCase) ||
                range.From != 0 || range.To != SampleBytes - 1 || range.Length is null || range.Length < SampleBytes ||
                headers.ContentLength != SampleBytes ||
                !string.Equals(headers.ContentType?.MediaType, "application/octet-stream", StringComparison.OrdinalIgnoreCase) ||
                headers.ContentEncoding.Any(e => !e.Equals("identity", StringComparison.OrdinalIgnoreCase)))
                return null;

            await using var body = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            var buffer = new byte[16 * 1024];
            int count = 0;
            while (count < SampleBytes)
            {
                var n = await body.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, SampleBytes - count)), limit.Token)
                    .ConfigureAwait(false);
                if (n == 0) return null; // Short response cannot establish the promised sample.
                count += n;
            }
            limit.Token.ThrowIfCancellationRequested();
            var seconds = clock.GetElapsedTime(started).TotalSeconds;
            return seconds > 0 && double.IsFinite(seconds) ? count * 8d / seconds / 1_000_000d : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }
}
