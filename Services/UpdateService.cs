using System;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using XrayUI.Helpers;
using XrayUI.Models;

namespace XrayUI.Services;

/// <summary>Notification only. The app cannot download, execute or install updates.</summary>
public sealed class UpdateService : IUpdateService
{
    public async Task<UpdateInfo?> CheckAsync(string? proxyUrl, CancellationToken ct)
    {
        if (AppVersion.IsDevBuild) return null;
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = !string.IsNullOrEmpty(proxyUrl), Proxy = string.IsNullOrEmpty(proxyUrl) ? null : new WebProxy(proxyUrl) };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Vantun/{AppVersion.Current}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        using var cap = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cap.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await client.GetAsync(VantunReleaseSelector.FeedUrl, HttpCompletionOption.ResponseHeadersRead, cap.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var json = await SubscriptionDownloadLimits.ReadBodyAsync(response.Content, cap.Token).ConfigureAwait(false);
        var items = JsonSerializer.Deserialize(json, AppJsonSerializerContext.Default.ListGhRelease) ?? [];
        // InformationalVersion is semver, set to 1.0.1-alpha for this and future prereleases.
        var tag = typeof(UpdateService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? AppVersion.Current.ToString(3);
        return VantunReleaseSelector.FindNewer(items, AppVersion.Current, tag.Split('+')[0]);
    }
}
