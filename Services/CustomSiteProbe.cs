using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace XrayUI.Services;

internal static class CustomSiteProbe
{
    // Both the fixed public DNS endpoint and the HTTPS request use the selected SOCKS client.
    // Never use local DNS or pass an unchecked custom hostname to the remote proxy. Connecting
    // to the literal validated IP also prevents a second resolution after our policy check.
    internal static async Task<IPAddress?> ResolveAsync(HttpClient via, string host,CancellationToken ct)
    {
        foreach (var (kind,number) in new[]{("A",1),("AAAA",28)})
        {
            using var request=new HttpRequestMessage(HttpMethod.Get,"https://dns.google/resolve?name="+Uri.EscapeDataString(host)+"&type="+kind);
            using var response=await via.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength>16384) return null;
            using var stream=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var buf=new byte[16385];
            var n=await stream.ReadAtLeastAsync(buf,buf.Length,false,ct).ConfigureAwait(false);
            if(n>16384) return null;
            using var doc=JsonDocument.Parse(buf.AsMemory(0,n),new JsonDocumentOptions{MaxDepth=12});
            var root=doc.RootElement;
            if(!root.TryGetProperty("Status",out var status) || !status.TryGetInt32(out var value) || value!=0) return null;
            if(!root.TryGetProperty("Answer",out var answers)) continue;
            if(answers.ValueKind!=JsonValueKind.Array || answers.GetArrayLength()>64) return null;
            IPAddress? first=null;
            foreach(var answer in answers.EnumerateArray())
            {
                if(!answer.TryGetProperty("type",out var type) || !type.TryGetInt32(out var t) || t!=number) continue;
                if(!answer.TryGetProperty("data",out var data) || data.ValueKind!=JsonValueKind.String ||
                   !IPAddress.TryParse(data.GetString(),out var ip) || !SiteCatalog.IsPublic(ip) ||
                   (ip.GetAddressBytes().Length==4)!=(number==1)) return null;
                first??=ip;
            }
            if(first!=null) return first;
        }
        return null;
    }
}
