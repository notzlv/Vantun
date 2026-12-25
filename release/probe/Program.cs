using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Net;
using System.Net.Sockets;

var pub = Path.GetFullPath(args[0]);
var outdir = Path.Combine(AppContext.BaseDirectory, "synthetic");
Directory.CreateDirectory(outdir);
AssemblyLoadContext.Default.Resolving += (_, n) =>
{
    var p = Path.Combine(pub, n.Name + ".dll");
    return File.Exists(p) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(p) : null;
};
var asm = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(pub, "ZLV-Proxy.dll"));
var serverT = asm.GetType("XrayUI.Models.ServerEntry", true)!;
var settingsT = asm.GetType("XrayUI.Models.AppSettings", true)!;
var builderT = asm.GetType("XrayUI.Services.XrayConfigBuilder", true)!;
void Set(object o, string key, object val) => o.GetType().GetProperty(key, BindingFlags.Public | BindingFlags.Instance)!.SetValue(o, val);
object Node(string proto)
{
    var s = Activator.CreateInstance(serverT)!;
    Set(s, "Protocol", proto); Set(s, "Name", "SYNTHETIC-"+proto);
    Set(s, "Host", "example.invalid"); Set(s, "Port", 443);
    Set(s, "Security", "tls"); Set(s, "Uuid", "11111111-1111-4111-8111-111111111111");
    Set(s, "Sni", "example.invalid"); Set(s, "Network", "tcp"); Set(s, "Encryption", "aes-128-gcm");
    Set(s, "Password", "synthetic-test-secret"); Set(s, "Username", "synthetic-user");
    if (proto == "wireguard") {
        Set(s, "WgPrivateKey", Convert.ToBase64String(Enumerable.Repeat((byte)2, 32).ToArray()));
        Set(s, "WgPublicKey", Convert.ToBase64String(Enumerable.Repeat((byte)3, 32).ToArray()));
        Set(s, "WgLocalAddress", "10.0.0.2/32");
    }
    return s;
}
int passed=0, failed=0;

// Exercise the source-generated metadata after trimming without touching the user's files.
try
{
    var context = asm.GetType("XrayUI.Services.AppJsonSerializerContext", true)!;
    var serializer = (System.Text.Json.Serialization.JsonSerializerContext)context.GetProperty("Default")!.GetValue(null)!;
    var preferences = settingsT.GetProperty("Preferences")!;
    var original = JsonSerializer.Deserialize("""{"IsTunMode":true}""", settingsT, serializer)!;
    var prefs = preferences.GetValue(original)!;
    prefs.GetType().GetMethod("Normalize")!.Invoke(prefs, [true]);
    Set(prefs, "Sort", "Latency");
    Set(prefs, "Group", "synthetic-group");
    Set(prefs, "Probe", "connect");
    Set(prefs, "AdvancedSettings", true); Set(prefs, "ReduceMotion", true);
    Set(prefs, "SmartAutoEnabled", true); Set(prefs, "QualityProfileIndex", 2);
    Set(prefs, "VisibleSiteIds", new[] { "gmail", "custom:https://public.org/" });
    Set(prefs, "CustomSiteUrls", new[] { "https://public.org/" });
    Set(original, "IsTunMode", false);
    var restored = JsonSerializer.Deserialize(JsonSerializer.Serialize(original, settingsT, serializer), settingsT, serializer)!;
    var saved = preferences.GetValue(restored)!;
    saved.GetType().GetMethod("Normalize")!.Invoke(saved, [false]);
    object? Read(string key) => saved.GetType().GetProperty(key)!.GetValue(saved);
    if (Read("PreferTun") is not true || Read("Sort") is not "Latency"
        || Read("Group") is not "synthetic-group" || Read("Probe") is not "connect"
        || Read("AdvancedSettings") is not true || Read("ReduceMotion") is not true
        || Read("SmartAutoEnabled") is not true || Read("QualityProfileIndex") is not 2
        || Read("VisibleSiteIds") is not string[] siteIds || !siteIds.SequenceEqual(new[]{"gmail","custom:https://public.org/"})
        || Read("CustomSiteUrls") is not string[] customUrls || !customUrls.SequenceEqual(new[]{"https://public.org/"}))
        throw new Exception("Lost preferences on shutdown");
    Console.WriteLine("OK trimmed settings migration and restart"); passed++;

    var cacheT = asm.GetType("XrayUI.Models.LatencyCache", true)!;
    var cache = Activator.CreateInstance(cacheT)!;
    var now = DateTimeOffset.UtcNow;
    cacheT.GetMethod("Record")!.Invoke(cache, ["synthetic", "real", 42, now]);
    var cached = JsonSerializer.Deserialize(JsonSerializer.Serialize(cache, cacheT, serializer), cacheT, serializer)!;
    if (cacheT.GetMethod("Read")!.Invoke(cached, ["synthetic", "real", now]) is not 42)
        throw new Exception("Lost cached latency");
    Console.WriteLine("OK trimmed latency cache"); passed++;
}
catch (Exception ex)
{
    Console.WriteLine($"FAIL preferences or cache: {ex.InnerException?.Message ?? ex.Message}");
    failed++;
}
// Exercise the site-selection key in the actual trimmed release assembly, with synthetic nodes only.
try
{
    var context = asm.GetType("XrayUI.Services.AppJsonSerializerContext", true)!;
    var serializer = (System.Text.Json.Serialization.JsonSerializerContext)context.GetProperty("Default")!.GetValue(null)!;
    var keyType = asm.GetType("XrayUI.Services.SiteSelectionIdentity", true)!;
    var capture = keyType.GetMethod("Capture", BindingFlags.NonPublic | BindingFlags.Static)!;
    var sample = Node("vless");
    object? Key() => capture.Invoke(null, [sample, null, null, serializer.GetTypeInfo(serverT)]);
    var before = Key() as string;
    if (string.IsNullOrEmpty(before)) throw new Exception("Missing selection identity");
    Set(sample, "LatencyMs", 47);
    Set(sample, "IsCachedLatency", true);
    if (!Equals(before, Key())) throw new Exception("Latency invalidated site results");
    Set(sample, "Port", 8443);
    if (Equals(before, Key())) throw new Exception("Configuration failed to invalidate site results");
    Console.WriteLine("OK trimmed site selection identity"); passed++;
}
catch (Exception ex)
{
    Console.WriteLine($"FAIL trimmed site selection identity: {ex.InnerException?.GetType().Name ?? ex.GetType().Name}"); failed++;
}
// Exercise source-generated quality serialization in the shipped, trimmed assembly.
try
{
    var historyType = asm.GetType("XrayUI.Models.ServerQualityHistory", true)!;
    var profileType = asm.GetType("XrayUI.Models.QualityProfile", true)!;
    var history = Activator.CreateInstance(historyType)!;
    var at = DateTimeOffset.UtcNow;
    historyType.GetMethod("RecordProxyProbe")!.Invoke(history, ["fixture-a", "real", 62, at]);
    historyType.GetMethod("RecordProxyProbe")!.Invoke(history, ["fixture-b", "connect", 1, at]);
    var encoded = historyType.GetMethod("ToJson")!.Invoke(history, [at]) as string;
    if (string.IsNullOrEmpty(encoded)) throw new Exception("Quality cache is empty");
    var restore = historyType.GetMethod("FromJson")!.Invoke(null, [encoded, at]);
    var profile = Enum.Parse(profileType, "Balanced");
    var rank = (System.Collections.IEnumerable)historyType.GetMethod("Rank")!.Invoke(restore, [new[]{"fixture-a", "fixture-b"},profile,at])!;
    var rows = rank.Cast<object>().ToArray();
    if (rows.Length != 1 || rows[0].GetType().GetProperty("Id")!.GetValue(rows[0]) is not "fixture-a")
        throw new Exception("Quality history mixed proxy and endpoint probes");
    Console.WriteLine("OK trimmed quality history and rank"); passed++;
}
catch (Exception ex)
{
    Console.WriteLine($"FAIL trimmed quality history: {ex.InnerException?.GetType().Name ?? ex.GetType().Name}"); failed++;
}
foreach(var proto in new[]{"vless","vmess","ss","ss-chacha","trojan","hysteria2","socks","http","wireguard"})
{
    foreach(var tun in new[]{false,true})
    {
        foreach(var region in new[]{"ru","cn","ir"})
        {
            var name=$"{proto}-{region}-{(tun?"tun":"proxy")}";
            try
            {
                var setting=Activator.CreateInstance(settingsT)!;
                Set(setting,"IsTunMode",tun); Set(setting,"RoutingRegion",region);
                Set(setting,"RoutingMode","smart");
                var node = Node(proto == "ss-chacha" ? "ss" : proto);
                if (proto == "ss-chacha") Set(node, "Encryption", "chacha20-ietf-poly1305");
                var built=builderT.GetMethod("Build", BindingFlags.Public|BindingFlags.Static)!.Invoke(null,new object?[]{node,setting,29091,null,null})!;
                var json=(string)built.GetType().GetProperty("Json")!.GetValue(built)!;
                using var cfg=JsonDocument.Parse(json);
                var inputs = cfg.RootElement.GetProperty("inbounds").EnumerateArray().ToArray();
                if (inputs.Count(i => i.GetProperty("protocol").GetString() == "tun") != (tun ? 1 : 0))
                    throw new Exception("Unexpected TUN inbound count");
                var mixed = inputs.Single(i => i.GetProperty("tag").GetString() == "mixed-in");
                if (mixed.GetProperty("listen").GetString() != "127.0.0.1" || mixed.GetProperty("port").GetInt32() != 16890)
                    throw new Exception("Unexpected local proxy endpoint");
                var configFile=Path.Combine(outdir,name+".json");
                File.WriteAllText(configFile,json);
                var psi=new ProcessStartInfo(Path.Combine(pub,"Assets","engine","xray.exe")){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
                psi.ArgumentList.Add("run");psi.ArgumentList.Add("-test");psi.ArgumentList.Add("-config");psi.ArgumentList.Add(configFile);
                psi.Environment["XRAY_LOCATION_ASSET"]=Path.Combine(pub,"Assets","rules");
                using var p=Process.Start(psi)!; var so=p.StandardOutput.ReadToEndAsync();var se=p.StandardError.ReadToEndAsync();
                if(!p.WaitForExit(15000)){p.Kill();throw new Exception("Timeout");}
                var result=(await so)+" "+(await se);
                if(p.ExitCode!=0 || !result.Contains("Configuration OK",StringComparison.OrdinalIgnoreCase)){
                    failed++;Console.WriteLine($"FAIL {name}: exit {p.ExitCode} {result.Trim().Replace("\r"," ").Replace("\n"," ")}");
                }else{passed++;Console.WriteLine($"OK {name}");}
            }
            catch(Exception e){failed++;Console.WriteLine($"FAIL {name}: {e.InnerException?.Message ?? e.Message}");}
        }
    }
}
try {
    var parser=asm.GetType("XrayUI.Services.SubscriptionParser",true)!;
    var yaml="proxies:\n  - name: synthetic-ss\n    type: ss\n    server: example.invalid\n    port: 443\n    cipher: aes-128-gcm\n    password: test\n";
    // This process has the full framework, whereas the app ships a trimmed CoreLib. Calling
    // the app's pruned compiler-generated async state machine against the untrimmed interface
    // is ABI-incompatible. Check the real wrapper signature and run the same synchronous core
    // it calls for every payload. Separate WinUI coverage exercises its scheduling boundary.
    const BindingFlags stat=BindingFlags.NonPublic|BindingFlags.Static;
    var wrapper=parser.GetMethod("ParseDetachedAsync",stat,null,[typeof(string),typeof(CancellationToken)],null)
        ?? throw new MissingMethodException(parser.FullName,"ParseDetachedAsync(string,CancellationToken)");
    var core=parser.GetMethod("ParseCore",stat,null,[typeof(string),typeof(bool),typeof(CancellationToken)],null)
        ?? throw new MissingMethodException(parser.FullName,"ParseCore(string,bool,CancellationToken)");
    if (!wrapper.ReturnType.IsGenericType || wrapper.ReturnType.GetGenericTypeDefinition()!=typeof(Task<>) ||
        wrapper.ReturnType.GetGenericArguments()[0]!=core.ReturnType)
        throw new InvalidOperationException("Detached parse entry does not return the core's row list.");
    System.Collections.IList ParseSubscription(string text)=>
        (System.Collections.IList)(core.Invoke(null,[text,true,CancellationToken.None])
            ?? throw new InvalidOperationException("Trimmed parser returned null."));
    string padded="#"+new string('p',34000)+"\n"+yaml;
    foreach(var text in new[]{yaml,padded})
    {
        var result=ParseSubscription(text);
        if(result.Count!=1 || result[0] is not {} row ||
           (string?)serverT.GetProperty("Name")?.GetValue(row)!="synthetic-ss" ||
           (string?)serverT.GetProperty("Protocol")?.GetValue(row)!="ss" ||
           (string?)serverT.GetProperty("Host")?.GetValue(row)!="example.invalid" ||
           (int?)serverT.GetProperty("Port")?.GetValue(row)!=443 ||
           (string?)serverT.GetProperty("Password")?.GetValue(row)!="test")
            throw new InvalidOperationException("Trimmed YAML did not reproduce the expected synthetic SS node.");
    }
    bool rejected=false;
    try { ParseSubscription(padded+"  - {name: broken, type: vless, server: example.invalid, port: 443}\n"); }
    catch(TargetInvocationException e) when(e.InnerException?.GetType().FullName=="XrayUI.Services.DamagedSubscriptionException") { rejected=true; }
    if(!rejected) throw new InvalidOperationException("Damaged large YAML was not rejected as a whole.");
    Console.WriteLine("OK trimmed production YAML core: short/large payload, strict rejection, detached entry signature");passed++;

}catch(Exception e){Console.WriteLine($"FAIL YAML: {e.InnerException?.Message??e.Message}");failed++;}
var policy = asm.GetType("XrayUI.Services.CoreOutboundSettings",true)!;
var unsupported = (bool)policy.GetMethod("IsSupported",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,new object?[]{"anytls"})!;
if(!unsupported){Console.WriteLine("OK unsupported AnyTLS blocked by protocol policy");passed++;}
else{Console.WriteLine("FAIL unsupported AnyTLS allowed");failed++;}
try
{
    const string pass = "0123456789abcdef0123456789abcdef";
    var settings = Activator.CreateInstance(settingsT)!;
    Set(settings,"AllowLanConnections",true); Set(settings,"LanPassword",pass);
    Set(settings,"LocalMixedPort",16890);
    var built=builderT.GetMethod("Build", BindingFlags.Public|BindingFlags.Static)!.Invoke(null,new object?[]{Node("vless"),settings,29091,null,null})!;
    var text=(string)built.GetType().GetProperty("Json")!.GetValue(built)!;
    var cfg=JsonNode.Parse(text)!.AsObject();
    var inbounds=cfg["inbounds"]!.AsArray();
    var local=inbounds.First(x=>x!["tag"]!.GetValue<string>()=="mixed-in")!.AsObject();
    var lan=inbounds.First(x=>x!["tag"]!.GetValue<string>()=="vantun-lan-in")!.AsObject();
    if(local["listen"]!.GetValue<string>()!="127.0.0.1" || lan["listen"]!.GetValue<string>()!="0.0.0.0" || lan["port"]!.GetValue<int>()!=16891 || lan["settings"]!["auth"]!.GetValue<string>()!="password") throw new Exception("Unexpected LAN/local policy");
    // Dry-run the exact generated configuration through stdin. No live server contact.
    var engine=Path.Combine(pub,"Assets","engine","xray.exe");
    ProcessStartInfo StartInfo(bool test) {
        var psi=new ProcessStartInfo(engine){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,StandardInputEncoding=new UTF8Encoding(false)};
        psi.ArgumentList.Add("run"); if(test)psi.ArgumentList.Add("-test");psi.ArgumentList.Add("-config");psi.ArgumentList.Add("stdin:");
        psi.Environment["XRAY_LOCATION_ASSET"]=Path.Combine(pub,"Assets","rules"); return psi;
    }
    using(var p=Process.Start(StartInfo(true))!){
        var so=p.StandardOutput.ReadToEndAsync();var se=p.StandardError.ReadToEndAsync();await p.StandardInput.WriteAsync(text);p.StandardInput.Close();if(!p.WaitForExit(15000)){p.Kill();throw new Exception("LAN dry-run timeout");}var logs=(await so)+(await se);if(p.ExitCode!=0||!logs.Contains("Configuration OK",StringComparison.OrdinalIgnoreCase))throw new Exception("LAN dry-run rejected");
    }
    Console.WriteLine("OK generated LAN/local config via stdin");passed++;
    // Real local authentication with a throwaway core, bound ONLY to loopback, using synthetic credentials.
    int port; using(var reserved=new TcpListener(IPAddress.Loopback,0)){reserved.Start();port=((IPEndPoint)reserved.LocalEndpoint).Port;reserved.Stop();}
    var isolatedLan=lan.DeepClone().AsObject();isolatedLan["listen"]="127.0.0.1";isolatedLan["port"]=port;
    var isolated=new JsonObject{["log"]=new JsonObject{["loglevel"]="warning",["access"]="none"},["inbounds"]=new JsonArray(isolatedLan),["outbounds"]=new JsonArray(new JsonObject{["protocol"]="blackhole",["tag"]="block"})};
    using var proc=Process.Start(StartInfo(false))!;
    try {
        var so=proc.StandardOutput.ReadToEndAsync();var se=proc.StandardError.ReadToEndAsync();await proc.StandardInput.WriteAsync(isolated.ToJsonString());proc.StandardInput.Close();
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(10));var ct=cts.Token;
        async Task<TcpClient> Connect(){while(true){ct.ThrowIfCancellationRequested();if(proc.HasExited)throw new Exception("Auth core exited");var c=new TcpClient();try{await c.ConnectAsync(IPAddress.Loopback,port,ct);return c;}catch(SocketException){c.Dispose();await Task.Delay(50,ct);}}}
        async Task<byte[]> Exchange(NetworkStream stream,byte[] request,int size){await stream.WriteAsync(request,ct);var result=new byte[size];await stream.ReadExactlyAsync(result,ct);return result;}
        using(var c=await Connect()){var reply=await Exchange(c.GetStream(),[5,1,0],2);if(reply[0]!=5||reply[1]!=255)throw new Exception("Unauthenticated SOCKS accepted");}
        foreach(var correct in new[]{false,true}){
            using var c=await Connect();var stream=c.GetStream();var reply=await Exchange(stream,[5,1,2],2);if(reply[1]!=2)throw new Exception("Password negotiation failed");var user=Encoding.UTF8.GetBytes("vantun");var pw=Encoding.UTF8.GetBytes(correct?pass:"wrong-password");var req=new byte[3+user.Length+pw.Length];req[0]=1;req[1]=(byte)user.Length;user.CopyTo(req,2);req[2+user.Length]=(byte)pw.Length;pw.CopyTo(req,3+user.Length);var auth=await Exchange(stream,req,2);if((auth[1]==0)!=correct)throw new Exception("SOCKS password decision incorrect");
        }
        using(var c=await Connect()){var stream=c.GetStream();var req=Encoding.ASCII.GetBytes("CONNECT 127.0.0.1:1 HTTP/1.1\r\nHost: 127.0.0.1:1\r\n\r\n");await stream.WriteAsync(req,ct);using var reader=new StreamReader(stream,Encoding.ASCII);var line=await reader.ReadLineAsync(ct);if(line is null||!line.Contains("407",StringComparison.Ordinal))throw new Exception("Unauthenticated HTTP was not rejected");}
        Console.WriteLine("OK real loopback SOCKS password and HTTP authorization (isolated core, no external traffic)");passed++;
    } finally { if(!proc.HasExited){proc.Kill(entireProcessTree:true);proc.WaitForExit(3000);} }
}
catch(Exception e){Console.WriteLine("FAIL LAN authentication: "+(e.InnerException?.Message??e.Message));failed++;}
try {
    var secure=asm.GetType("XrayUI.Services.SecureLocalConfig",true)!;
    string Protect(string method,string json) => (string)secure.GetMethod(method)!.Invoke(null,new object[]{json})!;
    (string,bool) Read(string method,string json) => ((string,bool))secure.GetMethod(method)!.Invoke(null,new object[]{json})!;
    var settings="{\"Subscriptions\":[{\"Url\":\"https://example.invalid/synthetic-token\"}],\"LanPassword\":\"synthetic-lan-password\",\"Language\":\"ru-RU\"}";
    var protectedSettings=Protect("ProtectSettings",settings);
    if(protectedSettings.Contains("synthetic-token") || protectedSettings.Contains("synthetic-lan-password")) throw new Exception("Plaintext settings leaked");
    var restoredSettings=Read("ReadSettings",protectedSettings);
    if(restoredSettings.Item2 || !JsonNode.DeepEquals(JsonNode.Parse(settings),JsonNode.Parse(restoredSettings.Item1))) throw new Exception("Settings roundtrip failed");
    Console.WriteLine("OK trimmed DPAPI settings roundtrip");passed++;
    var servers="[{\"Name\":\"synthetic-server\",\"Password\":\"synthetic-server-password\"}]";
    var protectedServers=Protect("ProtectServers",servers);
    if(protectedServers.Contains("synthetic-server")) throw new Exception("Plaintext server data leaked");
    var restoredServers=Read("ReadServers",protectedServers);
    if(restoredServers.Item2 || !JsonNode.DeepEquals(JsonNode.Parse(servers),JsonNode.Parse(restoredServers.Item1))) throw new Exception("Servers roundtrip failed");
    // Use the exact compact source-generated metadata used for real server saves. Mutating a
    // synthetic row after capture must not change the queued snapshot; no runtime-only fields.
    var compact=(System.Text.Json.Serialization.Metadata.JsonTypeInfo)asm.GetType("XrayUI.Services.AppJsonSerializerContext",true)!.GetProperty("CompactServers",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;
    var rows=(System.Collections.IList)Activator.CreateInstance(compact.Type)!;
    var fixture=Node("socks"); rows.Add(fixture);
    string snap=JsonSerializer.Serialize(rows,compact);
    Set(fixture,"Name","edited-after-capture");
    var protectedSnap=Protect("ProtectServers",snap);
    var restoredSnap=Read("ReadServers",protectedSnap);
    var round=JsonNode.Parse(restoredSnap.Item1)![0]!;
    if(snap.Contains('\n') || protectedSnap.Contains("synthetic-test-secret") || restoredSnap.Item2 ||
        round["Name"]?.GetValue<string>()!="SYNTHETIC-socks" || round["Password"]?.GetValue<string>()!="synthetic-test-secret" ||
        round["IsActive"]!=null || round["LatencyMs"]!=null) throw new Exception("Compact staged server snapshot failed");
    Console.WriteLine("OK trimmed DPAPI servers roundtrip and independent compact staged snapshot");passed++;
} catch(Exception e){Console.WriteLine("FAIL trimmed DPAPI: "+(e.InnerException?.Message??e.Message));failed++;}
Console.WriteLine($"Passed={passed} Failed={failed}");
return failed==0 ? 0 : 1;