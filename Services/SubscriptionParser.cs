using System;
using System.Collections.Generic;
using System.Text;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using XrayUI.Models;

namespace XrayUI.Services
{
    /// <summary>
    /// Decodes a subscription response body (standard/URL-safe/unpadded Base64 or plain text)
    /// and parses it as a newline-delimited share-link list, falling back to Clash / Clash.Meta
    /// YAML when no line parses as a share link.
    /// </summary>
    public static class SubscriptionParser
    {
        // Never capture the subscription entry, UI collection or settings service here. Only the
        // response string crosses threads; ServerEntry instances remain unbound until await returns.
        private static readonly SemaphoreSlim ParseSlots = new(2,2);
        internal static async Task<List<ServerEntry>> ParseDetachedAsync(string raw,CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();
            if (raw.Length < 32 * 1024) return ParseCore(raw,true,ct);
            if (raw.Length > SubscriptionDownloadLimits.MaxBodyBytes) throw new InvalidDataException("Subscription too large.");
            await ParseSlots.WaitAsync(ct).ConfigureAwait(false);
            try { return await Task.Run(()=>ParseCore(raw,true,ct),ct).ConfigureAwait(false); }
            finally { ParseSlots.Release(); }
        }

        public static List<ServerEntry> Parse(string raw, bool requireComplete = false) =>
            ParseCore(raw,requireComplete,CancellationToken.None);
        private static List<ServerEntry> ParseCore(string raw, bool requireComplete, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return [];
            if (raw.Length > SubscriptionDownloadLimits.MaxBodyBytes)
                throw new System.IO.InvalidDataException("Subscription too large.");

            var text = (TryDecodeBase64Payload(raw) ?? raw).TrimStart('\uFEFF');

            if (requireComplete && (text.TrimStart().StartsWith("<", StringComparison.Ordinal) || text.Contains('\0')))
                throw new DamagedSubscriptionException();
            bool unexpectedLine = false;
            var entries = new List<ServerEntry>();
            using var reader = new StringReader(text);
            while (reader.ReadLine() is string line)
            {
                ct.ThrowIfCancellationRequested();
                if (line.Length == 0) continue;
                var row = line.Trim();
                var entry = NodeLinkParser.Parse(row);
                if (requireComplete && entry == null && row.Length != 0 && !row.StartsWith("#") && !row.StartsWith(";") && !row.StartsWith("//"))
                {
                    // Unknown schemes may be valid for another client. A broken known link or
                    // arbitrary text among real links must not silently reduce a working feed.
                    int schemeEnd = row.IndexOf("://", StringComparison.Ordinal);
                    bool otherScheme = schemeEnd > 0 && Uri.CheckSchemeName(row[..schemeEnd])
                        && row[..schemeEnd].ToLowerInvariant() is not ("ss" or "vmess" or "vless" or "trojan" or "hysteria2" or "socks5" or "anytls");
                    if (!otherScheme) unexpectedLine = true;
                }
                if (entry != null)
                {
                    if (entries.Count >= SubscriptionDownloadLimits.MaxNodes)
                        throw new System.IO.InvalidDataException("Too many subscription nodes.");
                    if (requireComplete) ValidateNode(entry);
                    entries.Add(entry);
                }
            }

            // Fall back to Clash YAML only when no line parsed as a share link, so a normal link
            // list never pays for a YAML parse. The order is safe for Clash configs because no
            // supported link scheme (deliberately no http://) matches one of their lines, such as
            // a health-check URL folded onto its own line.
            if (entries.Count != 0 && unexpectedLine) throw new DamagedSubscriptionException();
            if (entries.Count == 0)
            {
                try
                {
                    entries.AddRange(ClashConfigParser.Parse(text, requireComplete).Nodes);
                }
                catch (DamagedSubscriptionException) { throw; }
                catch
                {
                    // Not valid YAML either — caller treats an empty list as "nothing parsed".
                }
            }

            if (entries.Count > SubscriptionDownloadLimits.MaxNodes)
                throw new System.IO.InvalidDataException("Too many subscription nodes.");
            ct.ThrowIfCancellationRequested();
            return entries;
        }

        internal static void ValidateNode(ServerEntry e)
        {
            if (string.IsNullOrWhiteSpace(e.Host) || e.Port is < 1 or > 65535 ||
                (e.Protocol is "vless" or "vmess" && string.IsNullOrWhiteSpace(e.Uuid)) ||
                (e.Protocol is "ss" && (string.IsNullOrWhiteSpace(e.Encryption) || string.IsNullOrEmpty(e.Password))) ||
                (e.Protocol is "trojan" or "hysteria2" or "anytls" && string.IsNullOrEmpty(e.Password)) ||
                (e.Protocol == "wireguard" && (string.IsNullOrWhiteSpace(e.WgPrivateKey) || string.IsNullOrWhiteSpace(e.WgPublicKey))))
                throw new DamagedSubscriptionException();
        }

        private static string? TryDecodeBase64Payload(string raw)
        {
            var trimmed = raw.Trim().TrimStart('\uFEFF');

            // Drop whitespace (MIME line wrapping) and bail out at the first character outside the
            // standard/URL-safe Base64 alphabet: plain link lists and YAML always contain ':', so
            // they exit here without a decode attempt. TryBase64Decode maps the URL-safe alphabet,
            // restores missing padding and decodes UTF-8 leniently, so one bad byte in a display
            // name doesn't discard the whole feed.
            var sb = new StringBuilder();
            foreach (var c in trimmed)
            {
                if (char.IsWhiteSpace(c))
                    continue;

                if (!char.IsAsciiLetterOrDigit(c) && c is not ('+' or '/' or '=' or '-' or '_'))
                    return null;

                sb.Append(c);
            }

            if (sb.Length == 0)
                return null;

            var decoded = NodeLinkParser.TryBase64Decode(sb.ToString());
            return decoded is not null && decoded.IndexOf('\0') < 0 ? decoded : null;
        }
    }
}
