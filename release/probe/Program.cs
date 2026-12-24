using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;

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
foreach(var proto in new[]{"vless","vmess","ss","trojan","hysteria2","socks","http","wireguard"})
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
                var built=builderT.GetMethod("Build", BindingFlags.Public|BindingFlags.Static)!.Invoke(null,new object?[]{Node(proto),setting,29091,null,null})!;
                var json=(string)built.GetType().GetProperty("Json")!.GetValue(built)!;
                using var cfg=JsonDocument.Parse(json);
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
    var result=parser.GetMethod("Parse")!.Invoke(null,new object[]{yaml});
    int count=(int)result!.GetType().GetProperty("Count")!.GetValue(result)!;
    if(count==1){Console.WriteLine("OK trimmed YAML parser");passed++;}
    else{Console.WriteLine($"FAIL YAML expected 1 got {count}");failed++;}
}catch(Exception e){Console.WriteLine($"FAIL YAML: {e.InnerException?.Message??e.Message}");failed++;}
var policy = asm.GetType("XrayUI.Services.CoreOutboundSettings",true)!;
var unsupported = (bool)policy.GetMethod("IsSupported",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,new object?[]{"anytls"})!;
if(!unsupported){Console.WriteLine("OK unsupported AnyTLS blocked by protocol policy");passed++;}
else{Console.WriteLine("FAIL unsupported AnyTLS allowed");failed++;}
Console.WriteLine($"Passed={passed} Failed={failed}");
return failed==0 ? 0 : 1;