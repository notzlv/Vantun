param([Parameter(Mandatory=$true)][string]$Stage,[Parameter(Mandatory=$true)][string]$Iscc)
# Synthetic installer only. Uses a random test AppId, a fresh test root and no user's shell shortcuts.
$ErrorActionPreference='Stop'
$lab=[IO.Path]::GetFullPath($Stage); if(Test-Path -LiteralPath $lab){throw 'Use fresh staging.'}
$guid=([Guid]::NewGuid()).ToString().ToUpperInvariant();$name='Vantun-Test-'+$guid.Substring(0,8)
$out="$lab\packages";$old="$lab\old";$new="$lab\new";$dir="$lab\installed";$shim="$lab\shim"
New-Item -ItemType Directory -Path $lab,$out,$old,$new,$shim,"$old\legacy-dir","$old\licenses","$new\licenses"|Out-Null
& (Join-Path $PSScriptRoot 'Build-CompatLauncher.ps1') -OutputFile "$shim\ZLV-Proxy.exe" -MarkerFile "$shim\vantun-layout-v2.txt"
function Put($path,$data){ [IO.File]::WriteAllText($path,$data,[Text.UTF8Encoding]::new($false)) }
foreach($inputDir in @($old,$new)){
  Put "$inputDir\ZLV-Proxy.exe" 'inert-installed-file; no executable content'
  foreach($file in @('README-RU.txt','THIRD-PARTY-NOTICES.txt','UPDATING.md','licenses\test-license.txt','vendor.dll')){Put "$inputDir\$file" ('fixture '+$file)}
}
Put "$lab\Hold.cs" 'using System; class Hold { static void Main(){Console.WriteLine("READY"); Console.ReadLine();} }'
& "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe "/out:$new\ZLV-Proxy.exe" "$lab\Hold.cs"
if($LASTEXITCODE){throw 'Inert process fixture compile failed.'}
Copy-Item "$new\ZLV-Proxy.exe" -Destination "$old\ZLV-Proxy.exe" -Force
foreach($v in @($old,$new)){New-Item -ItemType Directory -Path "$v\Assets\engine"|Out-Null;Copy-Item "$new\ZLV-Proxy.exe" -Destination "$v\Assets\engine\xray.exe"}
Put "$old\legacy-dir\keep-if-edited.dll" 'issued fixture payload'
$rows=Get-ChildItem -LiteralPath $old -File -Recurse | ForEach-Object { [IO.Path]::GetRelativePath($old,$_.FullName)+'|'+(Get-FileHash $_.FullName).Hash.ToLowerInvariant() }
[IO.File]::WriteAllLines("$lab\allowlist.txt",[string[]]$rows,[Text.Encoding]::ASCII)
$oldIss=@"
[Setup]
AppId={{$guid}
AppName=$name
AppVersion=1.1.0-beta.1
DefaultDirName=$dir
PrivilegesRequired=lowest
ArchitecturesInstallIn64BitMode=x64os
Uninstallable=yes
OutputDir=$out
OutputBaseFilename=flat-fixture
[Files]
Source: "$old\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
"@
Put "$lab\flat.iss" $oldIss
# Change only resource paths and shell shortcut destinations (keep guard and layout code untouched).
$script=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Vantun.iss'))
$script=$script.Replace('..\Assets\Icons\output.ico',(Join-Path $PSScriptRoot '..\Assets\Icons\output.ico')).Replace('Name: "{autoprograms}\','Name: "{app}\fixture-shortcuts\programs\').Replace('Name: "{autodesktop}\','Name: "{app}\fixture-shortcuts\desktop\')
[IO.File]::WriteAllText("$lab\nested.iss",$script,[Text.UTF8Encoding]::new($true))
& $Iscc "$lab\flat.iss" *> "$lab\compile-flat.log";if($LASTEXITCODE){throw 'Old fixture compilation failed'}
& $Iscc "/DInstallGuid=$guid" "/DAppName=$name" '/DAppVersion=1.1.0' '/DDisplayVersion=1.1.0-beta.1' '/DArtifactVersion=1.1.0-beta.1' "/DLauncherPath=$shim\ZLV-Proxy.exe" "/DLayoutMarkerPath=$shim\vantun-layout-v2.txt" "/DLegacyManifestPath=$lab\allowlist.txt" "/DPublishDir=$new" "/DReleaseOutput=$out" "$lab\nested.iss" *> "$lab\compile-nested.log"; if($LASTEXITCODE){Get-Content "$lab\compile-nested.log" -Tail 7; throw 'Nested fixture compilation failed'}
$setup="$out\$name-1.1.0-beta.1-win-x64-Setup.exe"
function RunFixture($file,$log,$target){
  $safe=[IO.Path]::GetFullPath($file); if(!$safe.StartsWith($lab+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Not a fixture process'}
  $arg=@('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/CURRENTUSER',"/LOG=`"$lab\$log.log`"")
  if($target){$arg += "/DIR=`"$target`""}
  $p=Start-Process -FilePath $safe -WindowStyle Hidden -ArgumentList $arg -PassThru
  try{if(!$p.WaitForExit(90000)){throw "Fixture timeout: $log"}; return $p.ExitCode} finally {$p.Dispose()}
}
function Check($ok,$label){if(!$ok){throw "FAIL: $label"}; "PASS: $label"}
function EqualHash($a,$b){ (Test-Path -LiteralPath $a -PathType Leaf) -and (Test-Path -LiteralPath $b -PathType Leaf) -and ((Get-FileHash -LiteralPath $a).Hash -eq (Get-FileHash -LiteralPath $b).Hash) }
function BusyCheck($exe,$package,$label,$target){
   $info=[Diagnostics.ProcessStartInfo]::new($exe)
   $info.WorkingDirectory=[IO.Path]::GetDirectoryName($exe);$info.UseShellExecute=$false
   $info.CreateNoWindow=$true;$info.RedirectStandardInput=$true;$info.RedirectStandardOutput=$true
   $p=[Diagnostics.Process]::Start($info)
   try {
     if($p.StandardOutput.ReadLine() -cne 'READY'){throw 'Inert fixture not ready'}
     $exitCode=RunFixture $package $label $target
     if($exitCode -eq 0 -or $p.HasExited){throw "Guard failed: $label"}
     $log=[IO.File]::ReadAllText("$lab\$label.log")
     if($log -notmatch '(?i)Close Vantun|Закройте Vantun|InitializeUninstall returned False'){throw "Expected owned-process blocker, not unrelated error: $label"}
   } finally { if(!$p.HasExited){$p.StandardInput.WriteLine('exit');$p.StandardInput.Close();[void]$p.WaitForExit(8000)};$p.Dispose() }
   "PASS: $label refused without stopping the running synthetic process"
}
$trace=@(); $k='HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{'+$guid+'}_is1'
if(Test-Path $k){throw 'Unexpected fixture registration; refusing to use it'}
try {
  $fresh="$lab\fresh"
  $trace+=Check ((RunFixture $setup 'fresh-setup' $fresh) -eq 0 -and (Test-Path "$fresh\app\ZLV-Proxy.exe") -and (Test-Path "$fresh\$name.lnk")) 'clean nested install and root shortcut'
  $freshUnins=@(Get-ChildItem $fresh -File -Filter 'unins???.exe')
  $trace+=Check ($freshUnins.Count -eq 1 -and (RunFixture $freshUnins[0].FullName 'fresh-uninstall' $null) -eq 0) 'clean nested uninstall'
  $trace+=Check ((RunFixture "$out\flat-fixture.exe" 'flat-setup' $dir) -eq 0) 'isolated flat fixture installed'
  New-Item -ItemType Directory "$dir\Import" | Out-Null
  Put "$dir\Import\test-stays.json" 'only-synthetic'; Put "$dir\unknown-private.txt" 'only-synthetic'; Put "$dir\legacy-dir\keep-if-edited.dll" 'modified by fixture owner'
  $trace+=BusyCheck "$dir\ZLV-Proxy.exe" $setup 'running-flat' $dir
  $trace+=BusyCheck "$dir\Assets\engine\xray.exe" $setup 'running-flat-core' $dir
  # The first migration attempt collides with a file belonging to another layout.
  New-Item -ItemType Directory "$dir\app" | Out-Null; Put "$dir\app\ZLV-Proxy.exe" 'user-collision'
  $trace+=Check ((RunFixture $setup 'collision' $dir) -ne 0 -and ([IO.File]::ReadAllText("$dir\app\ZLV-Proxy.exe") -ceq 'user-collision')) 'non-owned nested layout refused and left intact'
  $collisionFixture=[IO.Path]::GetFullPath("$dir\app\ZLV-Proxy.exe")
  if($collisionFixture -ne "$lab\installed\app\ZLV-Proxy.exe"){throw 'Unexpected fixture file'}
  [IO.File]::Delete($collisionFixture); [IO.Directory]::Delete("$dir\app",$false)
  $code=RunFixture $setup 'nested-setup' $dir
  if($code -ne 0){throw "Production preflight refused fixture upgrade (exit $code). Inspect nested-setup.log; do not bypass production guard."}
  $trace+=Check ((EqualHash "$dir\ZLV-Proxy.exe" "$shim\ZLV-Proxy.exe") -and (EqualHash "$dir\app\ZLV-Proxy.exe" "$new\ZLV-Proxy.exe")) 'root compatibility launcher and nested payload correct'
  $trace+=Check ((EqualHash "$dir\docs\licenses\test-license.txt" "$new\licenses\test-license.txt") -and (EqualHash "$dir\app\licenses\test-license.txt" "$new\licenses\test-license.txt")) 'documentation references resolve in both trees'
  $trace+=Check (!(Test-Path "$dir\vendor.dll") -and !(Test-Path "$dir\README-RU.txt") -and !(Test-Path "$dir\licenses")) 'known legacy files and empty owned directory retired'
  $trace+=Check (([IO.File]::ReadAllText("$dir\legacy-dir\keep-if-edited.dll") -ceq 'modified by fixture owner') -and (Test-Path "$dir\unknown-private.txt") -and (Test-Path "$dir\Import\test-stays.json")) 'modified, unknown and Import files survived upgrade'
  $shell=New-Object -ComObject WScript.Shell
  foreach($link in @("$dir\$name.lnk","$dir\fixture-shortcuts\programs\$name.lnk")){$shortcut=$shell.CreateShortcut($link);$trace+=Check ((Test-Path $link) -and $shortcut.TargetPath -ieq "$dir\app\ZLV-Proxy.exe" -and $shortcut.WorkingDirectory -ieq "$dir\app") 'shortcut points directly to nested application'}
  $trace+=BusyCheck "$dir\app\ZLV-Proxy.exe" $setup 'running-nested' $dir
  $trace+=BusyCheck "$dir\app\Assets\engine\xray.exe" $setup 'running-nested-core' $dir
  $ownerUnins=@(Get-ChildItem $dir -File -Filter 'unins???.exe')
  $trace+=BusyCheck "$dir\app\ZLV-Proxy.exe" $ownerUnins[0].FullName 'running-nested-uninstall' $null
  $foreign="$lab\external-sentinel"
  New-Item -ItemType Directory -Path $foreign|Out-Null;Put "$foreign\private" 'untouched'
  $junction="$dir\app\unexpected-junction";New-Item -ItemType Junction -Path $junction -Target $foreign|Out-Null
  $trace+=Check ((RunFixture $setup 'nested-junction-upgrade' $dir) -ne 0) 'nested junction blocks reinstall'
  $unj=@(Get-ChildItem $dir -File -Filter 'unins???.exe')
  $trace+=Check ((RunFixture $unj[0].FullName 'nested-junction-uninstall' $null) -ne 0 -and (Test-Path "$dir\app\ZLV-Proxy.exe") -and ([IO.File]::ReadAllText("$foreign\private") -ceq 'untouched')) 'junction blocks uninstall; external sentinel unchanged'
  if([IO.Path]::GetFullPath($junction) -ne "$lab\installed\app\unexpected-junction" -or !((Get-Item -LiteralPath $junction -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Unexpected fixture junction'}
  [IO.Directory]::Delete($junction,$false)
  $trace+=Check ((RunFixture $setup 'nested-reinstall' $dir) -eq 0) 'nested reinstall accepted for same registered AppId'
  $unins=@(Get-ChildItem $dir -File -Filter 'unins???.exe')
  $trace+=Check ($unins.Count -eq 1) 'only one native uninstaller remains'
  $trace+=Check ((RunFixture $unins[0].FullName 'uninstall' $null) -eq 0) 'new fixture uninstaller succeeded'
  $trace+=Check (!(Test-Path "$dir\app\ZLV-Proxy.exe") -and !(Test-Path "$dir\ZLV-Proxy.exe") -and !(Test-Path "$dir\$name.lnk") -and !(Test-Path $k)) 'owned executables, shortcut and unique fixture registration retired'
  $trace+=Check (([IO.File]::ReadAllText("$dir\legacy-dir\keep-if-edited.dll") -ceq 'modified by fixture owner') -and (Test-Path "$dir\unknown-private.txt") -and (Test-Path "$dir\Import\test-stays.json")) 'old log cannot remove edited files on uninstall; personal files survived'
  $trace+=Check ((RunFixture "$out\flat-fixture.exe" 'rollback-old-setup' $dir) -eq 0) 'supported rollback: full removal of new fixture then previous flat installer'
  $trace+=Check ((EqualHash "$dir\ZLV-Proxy.exe" "$old\ZLV-Proxy.exe") -and ([IO.File]::ReadAllText("$dir\Import\test-stays.json") -ceq 'only-synthetic') -and (Test-Path "$dir\unknown-private.txt")) 'previous flat payload restored, pre-existing Import and unknown file preserved'
  $trace+=Check ((EqualHash "$dir\legacy-dir\keep-if-edited.dll" "$old\legacy-dir\keep-if-edited.dll")) 'old installer may replace modified vendor-owned file on rollback'
  $lastUnins=@(Get-ChildItem $dir -File -Filter 'unins???.exe')
  $trace+=Check ($lastUnins.Count -eq 1 -and (RunFixture $lastUnins[0].FullName 'rollback-old-uninstall' $null) -eq 0 -and !(Test-Path $k)) 'previous fixture removed and unique registration cleaned up'
} finally {
  $trace | Set-Content "$lab\result.txt" -Encoding utf8
}
$trace
