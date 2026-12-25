param(
    [Parameter(Mandatory=$true)][string]$OutputFile,
    [Parameter(Mandatory=$true)][string]$NestedOutputFile,
    [Parameter(Mandatory=$true)][string]$MarkerFile,
    [Parameter(Mandatory=$true)][string]$ClientHostPath,
    [Parameter(Mandatory=$true)][string]$ClientPriPath
)
$ErrorActionPreference='Stop'
$source=Join-Path $PSScriptRoot 'launcher\VantunCompatLauncher.cs'
$icon=Join-Path $PSScriptRoot '..\Assets\Icons\output.ico'
$compiler=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if(!(Test-Path -LiteralPath $compiler -PathType Leaf)){throw 'The .NET Framework C# compiler is required.'}
if(!(Test-Path -LiteralPath $ClientHostPath -PathType Leaf) -or !(Test-Path -LiteralPath $ClientPriPath -PathType Leaf)){throw 'Missing source apphost or PRI.'}
$targets=@($OutputFile,$NestedOutputFile,$MarkerFile) | ForEach-Object { [IO.Path]::GetFullPath($_) }
if(@($targets|Select-Object -Unique).Count -ne 3){throw 'Use distinct, fresh output paths.'}
foreach($to in $targets){if(Test-Path -LiteralPath $to){throw 'Choose fresh compatibility outputs.'}}
foreach($to in @($OutputFile,$NestedOutputFile)){
    $opts=@('/nologo','/optimize+','/target:winexe','/platform:anycpu',"/out:$to","/win32icon:$icon",'/reference:System.Windows.Forms.dll')
    if($to -eq $NestedOutputFile){$opts+='/define:NESTED_COMPAT_LAUNCHER'}
    & $compiler @opts $source
    if($LASTEXITCODE -or !(Test-Path -LiteralPath $to -PathType Leaf)){throw 'Compatibility launcher build failed.'}
}
$lines=@('VANTUN-INSTALL-LAYOUT-3')
foreach($p in @($OutputFile,$NestedOutputFile)){$lines+=(Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash.ToLowerInvariant()}
$pair='apphost-pri:'+(Get-FileHash -LiteralPath $ClientHostPath).Hash.ToLowerInvariant()+':'+(Get-FileHash -LiteralPath $ClientPriPath).Hash.ToLowerInvariant()
$lines+=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::ASCII.GetBytes($pair))).ToLowerInvariant()
[IO.File]::WriteAllLines($MarkerFile,[string[]]$lines,[Text.Encoding]::ASCII)
