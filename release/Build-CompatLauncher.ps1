param([Parameter(Mandatory=$true)][string]$OutputFile,[Parameter(Mandatory=$true)][string]$MarkerFile)
$ErrorActionPreference='Stop'
$source=Join-Path $PSScriptRoot 'launcher\VantunCompatLauncher.cs'
$icon=Join-Path $PSScriptRoot '..\Assets\Icons\output.ico'
$compiler=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if(!(Test-Path -LiteralPath $compiler -PathType Leaf)){ throw 'The Windows .NET Framework C# compiler is required for the compatibility launcher.' }
if((Test-Path -LiteralPath $OutputFile) -or (Test-Path -LiteralPath $MarkerFile)){ throw 'Choose a fresh launcher output file.' }
& $compiler /nologo /optimize+ /target:winexe /platform:anycpu "/out:$OutputFile" "/win32icon:$icon" /reference:System.Windows.Forms.dll $source
if($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $OutputFile -PathType Leaf)){throw 'Compatibility launcher build failed.'}
[IO.File]::WriteAllLines($MarkerFile,[string[]]@('VANTUN-INSTALL-LAYOUT-2',(Get-FileHash -LiteralPath $OutputFile -Algorithm SHA256).Hash.ToLowerInvariant()),[Text.Encoding]::ASCII)
