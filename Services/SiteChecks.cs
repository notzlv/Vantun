using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace XrayUI.Services;

internal enum SiteState { Available, Restricted, Redirect, Unclear, Failed }

internal enum SiteEvidence { None, GeminiShell, SignInRequired, RegionRestricted, CustomNotPublic, RateLimited }

internal readonly record struct SiteResult(
    int StatusCode, SiteState State, int ElapsedMs, CheckState? Error = null, bool BrowserChallenge = false,
    SiteEvidence Evidence = SiteEvidence.None);

internal static class SiteChecks
{
    internal static SiteTarget[] Targets => SiteCatalog.Defaults;

    internal static SiteState Classify(int status) => status switch
    {
        >= 200 and < 300 => SiteState.Available,
        301 or 302 or 303 or 307 or 308 => SiteState.Redirect,
        401 or 403 or 451 => SiteState.Restricted,
        0 => SiteState.Failed,
        _ => SiteState.Unclear
    };

    // Anonymous public page only. A 2xx shell never establishes permission to use Gemini chat.
    internal const int GeminiPrefixBytes = 64 * 1024;
    private static async Task<SiteEvidence> GeminiEvidenceAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.Content.Headers.ContentEncoding.Count != 0) return SiteEvidence.GeminiShell;
        string? kind = response.Content.Headers.ContentType?.MediaType;
        bool plain = string.Equals(kind, "text/plain", StringComparison.OrdinalIgnoreCase);
        if (!plain && !string.Equals(kind, "text/html", StringComparison.OrdinalIgnoreCase)) return SiteEvidence.GeminiShell;
        var prefix = new byte[GeminiPrefixBytes];
        using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        int n = await stream.ReadAtLeastAsync(prefix, prefix.Length, throwOnEndOfStream: false, cancellationToken: ct)
            .ConfigureAwait(false);
        var text = System.Text.Encoding.UTF8.GetString(prefix, 0, n);
        if (plain) return MatchGeminiMessage(text);
        // Match only complete, explicit messages, not menu links, snippets from JS,
        // untranslated message tables, comments, or unfinished markup at the byte cap.
        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant;
        var regexBudget = TimeSpan.FromMilliseconds(150);
        try
        {
            text = Regex.Replace(text, @"<!--.*?(?:-->|\z)|<(script|style|template|noscript)\b[^>]*>.*?(?:</\1\s*>|\z)",
                "", options, regexBudget);
            foreach (Match m in Regex.Matches(text, @"<(title|h1|h2|p)\b[^>]*>([^<>]{1,256})</\1\s*>",
                options, regexBudget))
            {
                var evidence = MatchGeminiMessage(m.Groups[2].Value);
                if (evidence != SiteEvidence.GeminiShell) return evidence;
            }
        }
        catch (RegexMatchTimeoutException) { /* unfamiliar document: do not infer availability */ }
        return SiteEvidence.GeminiShell;
    }

    private static SiteEvidence MatchGeminiMessage(string raw)
    {
        // English is explicitly requested; unknown wording/languages stay unconfirmed.
        if (raw.Length > 512) return SiteEvidence.GeminiShell;
        var text = string.Join(" ", WebUtility.HtmlDecode(raw).Replace('’', '\'').Split(
            (char[]?)null, StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.').ToLowerInvariant();
        return text switch
        {
            "gemini isn't currently supported in your country" or
            "gemini is not currently supported in your country" or
            "gemini isn't available in your country" or "gemini isn't available in your region" or
            "gemini is not available in your country" or "gemini is not available in your region" or
            "gemini isn't currently supported in your location" or "gemini is not currently supported in your location"
                => SiteEvidence.RegionRestricted,
            "you must sign in to use gemini" or "sign in to use gemini" or "sign in to chat with gemini"
                => SiteEvidence.SignInRequired,
            _ => SiteEvidence.GeminiShell
        };
    }

    private static bool IsGoogleAccountSignIn(Uri? location) =>
        location is { IsAbsoluteUri: true } && location.Scheme == "https" && location.IsDefaultPort
        && location.UserInfo.Length == 0 && location.IdnHost.Equals("accounts.google.com", StringComparison.OrdinalIgnoreCase)
        && (location.AbsolutePath.Equals("/ServiceLogin", StringComparison.OrdinalIgnoreCase)
            || location.AbsolutePath.StartsWith("/signin/", StringComparison.OrdinalIgnoreCase)
            || location.AbsolutePath.StartsWith("/v3/signin/", StringComparison.OrdinalIgnoreCase));


    internal static Task<SiteResult> TestAsync(HttpClient client, string host, CancellationToken ct) =>
        TestAsync(client,SiteCatalog.BuiltIns.First(t=>t.Host.Equals(host,StringComparison.OrdinalIgnoreCase)),ct);

    internal static async Task<SiteResult> TestAsync(HttpClient client, SiteTarget target, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(8));
        bool gemini = target.Id=="gemini";
        var address=target.Url;
        if(target.Custom)
        {
            if(!SiteCatalog.TryCustom(address.AbsoluteUri,out var safe)) return new(0,SiteState.Unclear,0,Evidence:SiteEvidence.CustomNotPublic);
            try
            {
                var ip=await CustomSiteProbe.ResolveAsync(client,safe.Host,limit.Token).ConfigureAwait(false);
                if(ip==null) return new(0,SiteState.Unclear,0,Evidence:SiteEvidence.CustomNotPublic);
                address=new UriBuilder(safe.Url){Host=ip.ToString()}.Uri;
            }
            catch(Exception ex) when(ex is HttpRequestException or IOException or OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException)
            {
                ct.ThrowIfCancellationRequested();
                return new(0,SiteState.Unclear,0,Evidence:SiteEvidence.CustomNotPublic);
            }
        }
        using var request = new HttpRequestMessage(HttpMethod.Get,address);
        // SocketsHttpHandler uses the Host override for TLS SNI/certificate name as well.
        // No certificate bypass; transport destination remains the verified public address.
        if(target.Custom) request.Headers.Host=target.Host;
        if(gemini) request.Headers.AcceptLanguage.ParseAdd("en");
        request.Headers.UserAgent.ParseAdd("Vantun");
        request.Headers.CacheControl = new() { NoCache = true };
        long start = Stopwatch.GetTimestamp();
        int Elapsed() => (int)Math.Ceiling(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token)
                .ConfigureAwait(false);
            int code = (int)response.StatusCode;
            // A challenge interstitial is not the application, even if it returned HTTP 200.
            bool challenge = response.Headers.TryGetValues("cf-mitigated", out var values)
                && values.Any(v => v.Trim().Equals("challenge", StringComparison.OrdinalIgnoreCase));
            var elapsed = Elapsed(); // time to headers; optional page prefix inspection is not network latency.
            var state = Classify(code);
            if (challenge) return new(code, SiteState.Restricted, elapsed, BrowserChallenge: true);
            if (code==401) return new(code,SiteState.Restricted,elapsed,Evidence:SiteEvidence.SignInRequired);
            if (code==429) return new(code,SiteState.Unclear,elapsed,Evidence:SiteEvidence.RateLimited);
            if (!gemini) return new(code, state, elapsed);
            if (code == 401 || (state == SiteState.Redirect && IsGoogleAccountSignIn(response.Headers.Location)))
                return new(code, SiteState.Restricted, elapsed, Evidence: SiteEvidence.SignInRequired);
            if (state is not (SiteState.Available or SiteState.Restricted)) return new(code, state, elapsed);
            SiteEvidence evidence;
            try { evidence = await GeminiEvidenceAsync(response, limit.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                evidence = SiteEvidence.GeminiShell; // We did receive headers; no further conclusion is justified.
            }
            if (state == SiteState.Restricted && evidence == SiteEvidence.GeminiShell) return new(code, state, elapsed);
            return new(code, evidence == SiteEvidence.GeminiShell ? SiteState.Unclear : SiteState.Restricted,
                elapsed, Evidence: evidence);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return new(0, SiteState.Failed, Elapsed(), CheckResult.Error(ex).State);
        }
    }

    internal static Task RunAsync(int port, Action<int,SiteResult> report, CancellationToken ct) =>
        RunAsync(port,SiteCatalog.Defaults,report,ct);

    internal static async Task RunAsync(int port, SiteTarget[] targets, Action<int,SiteResult> report, CancellationToken ct)
    {
        using var client = ConnectionChecks.Via(port, discardUnreadBody: true);
        await Parallel.ForAsync(0, targets.Length, new ParallelOptions { CancellationToken=ct, MaxDegreeOfParallelism=3 },
            async (i,token) => report(i, await TestAsync(client, targets[i], token).ConfigureAwait(false)))
            .ConfigureAwait(false);
    }
}
