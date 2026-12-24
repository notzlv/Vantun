using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace XrayUI.Services;

/// <summary>Opt-in subscription device identity. A private random seed persists across app
/// updates; a distinct stable ID is derived for each HTTPS provider origin. Never read hardware
/// serials or include the seed itself in a request, backup, or log.</summary>
internal static class SubscriptionDeviceIdentity
{
    private static readonly object SeedLock = new();
    internal static bool IsSecure(Uri? uri) => uri is { IsAbsoluteUri: true } &&
        uri.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(uri.UserInfo);

    private static string Origin(Uri uri) => $"{uri.Scheme}://{uri.IdnHost.ToLowerInvariant()}:{uri.Port}";

    internal static bool CanRedirect(Uri original, Uri next) =>
        IsSecure(original) && IsSecure(next) &&
        string.Equals(Origin(original), Origin(next), StringComparison.Ordinal);

    internal static bool IsRedirect(HttpStatusCode status) => (int)status is 301 or 302 or 303 or 307 or 308;

    internal static string GetScopedId(string seedPath, Uri provider)
    {
        if (!IsSecure(provider)) throw new ArgumentException("Device identity requires HTTPS.", nameof(provider));
        byte[] seed;
        lock (SeedLock)
        {
            if (!File.Exists(seedPath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(seedPath))!);
                var candidate = RandomNumberGenerator.GetBytes(32);
                var temporary = seedPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllBytes(temporary, candidate);
                    try { File.Move(temporary, seedPath, overwrite: false); }
                    catch (IOException) when (File.Exists(seedPath)) { /* other instance won */ }
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            seed = File.ReadAllBytes(seedPath);
            // Fail closed on damage instead of registering a different device silently.
            if (seed.Length != 32) throw new IOException("Invalid saved device identity.");
        }
        return Convert.ToHexString(HMACSHA256.HashData(seed, Encoding.UTF8.GetBytes("zlv-hwid-v1|" + Origin(provider))));
    }

    internal static void AddHeaders(HttpRequestMessage request, bool enabled, string seedPath)
    {
        if (!enabled) return;
        var uri = request.RequestUri;
        if (!IsSecure(uri)) throw new ArgumentException("Device identity requires HTTPS.");
        request.Headers.Add("x-hwid", GetScopedId(seedPath, uri!));
        request.Headers.Add("x-device-os", "Windows");
        request.Headers.Add("x-device-model", "Vantun");
    }

    internal static bool HeaderTrue(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) && values.Any(v =>
            string.Equals(v.Trim(), "true", StringComparison.OrdinalIgnoreCase) || v.Trim() == "1");
}
