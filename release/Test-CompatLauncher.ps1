param([Parameter(Mandatory=$true)][string]$Stage)
$ErrorActionPreference='Stop'
$Stage=[IO.Path]::GetFullPath($Stage)
if(Test-Path -LiteralPath $Stage){throw 'Fixture needs a fresh staging directory.'}
New-Item -ItemType Directory -Path $Stage, "$Stage\app" | Out-Null
$observed="$Stage\observed.txt"; $env:VANTUN_LAUNCHER_FIXTURE_FILE=$observed
@'
using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
class Fixture {
  static void Main(string[] args) {
    var rows = new List<string>{Environment.CurrentDirectory,AppDomain.CurrentDomain.BaseDirectory};
    foreach (var s in args) rows.Add(Convert.ToBase64String(Encoding.UTF8.GetBytes(s)));
    File.WriteAllLines(Environment.GetEnvironmentVariable("VANTUN_LAUNCHER_FIXTURE_FILE"),rows.ToArray());
  }
}
'@ | Set-Content -LiteralPath "$Stage\Target.cs" -Encoding utf8
& "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe "/out:$Stage\app\Vantun.exe" "$Stage\Target.cs"
if($LASTEXITCODE){throw 'Could not compile inert fixture.'}
[IO.File]::WriteAllText("$Stage\app\Vantun.pri","inert resource fixture")
& (Join-Path $PSScriptRoot 'Build-CompatLauncher.ps1') -OutputFile "$Stage\ZLV-Proxy.exe" -NestedOutputFile "$Stage\app\ZLV-Proxy.exe" -MarkerFile "$Stage\app\vantun-layout-v3.txt" -ClientHostPath "$Stage\app\Vantun.exe" -ClientPriPath "$Stage\app\Vantun.pri"
$cases=@('','--startup-minimized','--parent-pid=123','white space','тест 🐱','a"b','trailing\','double\\','a\\"b','space and slash \','&not-shell | ! % *')
foreach($entry in @("$Stage\ZLV-Proxy.exe","$Stage\app\ZLV-Proxy.exe")){
$observed=if($entry -ceq "$Stage\ZLV-Proxy.exe"){"$Stage\root-observed.txt"}else{"$Stage\old-nested-observed.txt"}
$env:VANTUN_LAUNCHER_FIXTURE_FILE=$observed
$pinfo=[Diagnostics.ProcessStartInfo]::new($entry);$pinfo.UseShellExecute=$false
$pinfo.WorkingDirectory=$Stage
foreach($s in $cases){ $pinfo.ArgumentList.Add($s) }
$p=[Diagnostics.Process]::Start($pinfo)
try{if(!$p.WaitForExit(7000) -or $p.ExitCode){throw 'Launcher failed.'}}finally{$p.Dispose()}
$deadline=[DateTime]::UtcNow.AddSeconds(8);do{if(Test-Path -LiteralPath $observed){break};Start-Sleep -Milliseconds 50}while([DateTime]::UtcNow -lt $deadline)
$lines=@([IO.File]::ReadAllLines($observed))
if($lines.Count -ne 2+$cases.Count -or $lines[0].TrimEnd('\') -ine "$Stage\app" -or $lines[1].TrimEnd('\') -ine "$Stage\app"){throw 'Nested location, workdir or argument count changed.'}
for($i=0;$i -lt $cases.Count;$i++){if([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($lines[2+$i])) -cne $cases[$i]){throw "Argument mismatch at $i"}}
}
$mark=[IO.File]::ReadAllLines("$Stage\app\vantun-layout-v3.txt")
if($mark.Count -ne 4 -or $mark[0] -cne 'VANTUN-INSTALL-LAYOUT-3'){throw 'Wrong layout marker'}
$i=1;foreach($f in @("$Stage\ZLV-Proxy.exe","$Stage\app\ZLV-Proxy.exe")){
  if($mark[$i++] -cne (Get-FileHash $f).Hash.ToLowerInvariant()){throw 'Layout digest mismatch'}
}
$pair='apphost-pri:'+(Get-FileHash "$Stage\app\Vantun.exe").Hash.ToLowerInvariant()+':'+(Get-FileHash "$Stage\app\Vantun.pri").Hash.ToLowerInvariant()
if($mark[3] -cne [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::ASCII.GetBytes($pair))).ToLowerInvariant()){throw 'Apphost/PRI pair mismatch'}
"PASS two fixed compatibility entry points, nested workdir, $($cases.Count) exact argv values each, SHA-bound launchers and apphost/PRI pair; inert fixture. No real client started."
