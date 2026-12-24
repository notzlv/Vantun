using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using XrayUI.Models;

namespace XrayUI.Services;

internal sealed class DamagedSubscriptionException : System.FormatException { }

internal static class SubscriptionDownloadLimits
{
    internal const int MaxBodyBytes = 4 * 1024 * 1024;
    internal const int MaxNodes = 5000;

    internal static bool IsPartial(HttpResponseMessage response) => response.StatusCode == System.Net.HttpStatusCode.PartialContent
        || response.Content.Headers.ContentRange != null;

    // Do not trust Content-Length: stream with a hard cap, even for chunked responses.
    internal static async Task<string> ReadBodyAsync(HttpContent content, CancellationToken ct)
    {
        if (content.Headers.ContentLength is > MaxBodyBytes)
            throw new InvalidDataException("Subscription too large.");
        using var stream = await content.ReadAsStreamAsync(ct);
        using var output = new MemoryStream();
        var buffer = new byte[16384];
        while (true)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(), ct);
            if (n == 0) break;
            if (output.Length + n > MaxBodyBytes)
                throw new InvalidDataException("Subscription too large.");
            await output.WriteAsync(buffer.AsMemory(0, n), ct);
        }
        if (content.Headers.ContentLength is long expected && output.Length != expected)
            throw new DamagedSubscriptionException();
        using var bounded = new ByteArrayContent(output.ToArray());
        bounded.Headers.ContentType = content.Headers.ContentType;
        return await bounded.ReadAsStringAsync(ct);
    }

    // Only the explicit manual server editor may opt out of certificate verification.
    internal static void SecureImportedNode(ServerEntry entry) => entry.AllowInsecure = false;
}