using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using XrayUI.Models;

namespace XrayUI.Services;

internal sealed record SiteTarget(string Id, string Name, Uri Url, bool Custom=false)
{
    internal string Icon => Custom ? "custom" : Id;
    internal string Host => Url.IdnHost;
}
internal static class SiteCatalog
{
    internal const int DefaultCount=9, MaxCustom=6, MaxUrlLength=512;
    private static SiteTarget Built(string id,string name,string url) => new(id,name,new Uri(url));
    internal static readonly SiteTarget[] BuiltIns =
    [
        Built("google","Google","https://www.google.com/"), Built("youtube","YouTube","https://www.youtube.com/"),
        Built("chatgpt","ChatGPT","https://chatgpt.com/"), Built("claude","Claude","https://claude.ai/"),
        Built("discord","Discord","https://discord.com/"), Built("github","GitHub","https://github.com/"),
        Built("gemini","Gemini","https://gemini.google.com/app"), Built("telegram","Telegram","https://telegram.org/"),
        Built("reddit","Reddit","https://www.reddit.com/"), Built("gmail","Gmail","https://mail.google.com/"),
        Built("openaiapi","OpenAI API","https://api.openai.com/v1/models"), Built("grok","Grok","https://grok.com/"),
        Built("whatsapp","WhatsApp","https://web.whatsapp.com/"), Built("gitlab","GitLab","https://gitlab.com/explore/projects"),
        Built("npm","npm","https://www.npmjs.com/"), Built("dockerhub","Docker Hub","https://hub.docker.com/"),
        Built("instagram","Instagram","https://www.instagram.com/"), Built("x","X","https://x.com/"),
        Built("spotify","Spotify","https://open.spotify.com/"), Built("netflix","Netflix","https://www.netflix.com/"),
        Built("twitch","Twitch","https://www.twitch.tv/"), Built("steam","Steam","https://store.steampowered.com/"),
        Built("epicgames","Epic Games","https://store.epicgames.com/")
    ];
    internal static readonly SiteTarget[] Defaults=BuiltIns.Take(DefaultCount).ToArray();
    static readonly string[] Reserved = ["localhost","local","internal","intranet","localdomain","lan","home","corp","arpa","onion","test","invalid","example"];
    internal static bool TryCustom(string? raw,out SiteTarget target)
    {
        target=null!;
        raw=raw?.Trim();
        if (string.IsNullOrEmpty(raw) || raw.Length>MaxUrlLength || raw.Any(char.IsControl) ||
            raw.IndexOfAny(['\\','?','#'])>=0 || raw.Contains("%0d",StringComparison.OrdinalIgnoreCase) || raw.Contains("%0a",StringComparison.OrdinalIgnoreCase)
            || !Uri.TryCreate(raw,UriKind.Absolute,out var u) || u.Scheme!="https" || !u.IsDefaultPort
            || u.UserInfo.Length!=0 || !raw.StartsWith("https://",StringComparison.OrdinalIgnoreCase)
            || raw[8..].Split('/')[0].Contains('@') || u.HostNameType!=UriHostNameType.Dns || u.IsLoopback) return false;
        string host;
        try { host=u.IdnHost.ToLowerInvariant(); } catch(UriFormatException) { return false; }
        if (!host.Contains('.') || host.Length>253 || host.EndsWith('.') || IPAddress.TryParse(host,out _) ||
            host.Split('.').Any(s=>s.Length is <1 or >63 || s.StartsWith('-') || s.EndsWith('-') || s.Any(c=>!char.IsAsciiLetterOrDigit(c) && c!='-'))
            || !host.Split('.')[^1].Any(char.IsAsciiLetter) || Reserved.Any(z=>host.EndsWith("."+z,StringComparison.Ordinal))) return false;
        var normalized=new UriBuilder(u){Host=host,Port=-1}.Uri;
        if (normalized.AbsoluteUri.Length>MaxUrlLength) return false;
        target=new("custom:"+normalized.AbsoluteUri,host+(normalized.AbsolutePath=="/"?"":normalized.AbsolutePath),normalized,true);
        return true;
    }

    internal static SiteTarget[] All(ClientPreferences prefs) => BuiltIns.Concat(
        (prefs.CustomSiteUrls??[]).Take(MaxCustom).Select(v=>TryCustom(v,out var t)?t:null)
        .OfType<SiteTarget>().DistinctBy(t=>t.Url.AbsoluteUri)).ToArray();

    internal static SiteTarget[] Selected(ClientPreferences prefs)
    {
        if (prefs.VisibleSiteIds==null) return Defaults;
        var ids=prefs.VisibleSiteIds.Take(BuiltIns.Length+MaxCustom).ToHashSet(StringComparer.Ordinal);
        return All(prefs).Where(s=>ids.Contains(s.Id)).ToArray();
    }

    // Deliberately conservative routable addresses only. DNS answers are pinned at connect time.
    internal static bool IsPublic(IPAddress ip)
    {
        var b=ip.GetAddressBytes();
        if(ip.AddressFamily==AddressFamily.InterNetwork)
            return b[0] is >0 and <224 && b[0] is not (10 or 127) &&
                !(b[0]==100 && b[1] is >=64 and <=127) && !(b[0]==169 && b[1]==254)
                && !(b[0]==172 && b[1] is >=16 and <=31)
                && !(b[0]==192 && (b[1] is 0 or 168 || (b[1]==88 && b[2]==99)))
                && !(b[0]==198 && (b[1] is 18 or 19 || (b[1]==51 && b[2]==100)))
                && !(b[0]==203 && b[1]==0 && b[2]==113);
        return ip.AddressFamily==AddressFamily.InterNetworkV6 && ip.ScopeId==0 && (b[0]&0xe0)==0x20
            && !(b[0]==0x20 && (b[1]==2 || (b[1]==1 && (b[2]<2 || (b[2]==0x0d && b[3]==0xb8)))))
            && !(b[0]==0x3f && b[1]==0xff && (b[2]&0xf0)==0);
    }
}
