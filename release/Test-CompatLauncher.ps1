param([Parameter(Mandatory=$true)][string]$Stage)
$ErrorActionPreference='Stop'
$Stage=[IO.Path]::GetFullPath($Stage)
if(Test-Path -LiteralPath $Stage){throw 'Fixture needs a fresh staging directory.'}
New-Item -ItemType Directory -Path $Stage, "$Stage\app" | Out-Null
& (Join-Path $PSScriptRoot 'Build-CompatLauncher.ps1') -OutputFile "$Stage\ZLV-Proxy.exe" -MarkerFile "$Stage\app\vantun-layout-v2.txt"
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
& "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe "/out:$Stage\app\ZLV-Proxy.exe" "$Stage\Target.cs"
if($LASTEXITCODE){throw 'Could not compile inert fixture.'}
$cases=@('','--startup-minimized','--parent-pid=123','white space','тест 🐱','a"b','trailing\','double\\','a\\"b','space and slash \','&not-shell | ! % *')
$pinfo=[Diagnostics.ProcessStartInfo]::new("$Stage\ZLV-Proxy.exe");$pinfo.UseShellExecute=$false
$pinfo.WorkingDirectory=$Stage
foreach($s in $cases){ $pinfo.ArgumentList.Add($s) }
$p=[Diagnostics.Process]::Start($pinfo)
try{if(!$p.WaitForExit(7000) -or $p.ExitCode){throw 'Launcher failed.'}}finally{$p.Dispose()}
$deadline=[DateTime]::UtcNow.AddSeconds(8);do{if(Test-Path -LiteralPath $observed){break};Start-Sleep -Milliseconds 50}while([DateTime]::UtcNow -lt $deadline)
$lines=@([IO.File]::ReadAllLines($observed))
if($lines.Count -ne 2+$cases.Count -or $lines[0].TrimEnd('\') -ine "$Stage\app" -or $lines[1].TrimEnd('\') -ine "$Stage\app"){throw 'Nested location, workdir or argument count changed.'}
for($i=0;$i -lt $cases.Count;$i++){if([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($lines[2+$i])) -cne $cases[$i]){throw "Argument mismatch at $i"}}
$mark=[IO.File]::ReadAllLines("$Stage\app\vantun-layout-v2.txt");if($mark.Count -ne 2 -or $mark[0] -cne 'VANTUN-INSTALL-LAYOUT-2' -or $mark[1] -cne (Get-FileHash "$Stage\ZLV-Proxy.exe").Hash.ToLowerInvariant()){throw 'Layout marker mismatch'}
"PASS fixed nested target, nested workdir, $($cases.Count) exact argv values, 2-line SHA-bound marker; inert fixture. No real client started."
