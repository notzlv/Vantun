param(
  [Parameter(Mandatory=$true)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
  [Parameter(Mandatory=$true)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9 -]{0,40}$')][string]$Name,
  [Parameter(Mandatory=$true)][string]$Toolchain,
  [Parameter(Mandatory=$true)][string]$PublishDir,
  [Parameter(Mandatory=$true)][string]$OutputDir,
  [string]$Channel = 'alpha'
)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$dotnet=Join-Path $Toolchain 'dotnet\dotnet.exe'
$iscc=Join-Path $Toolchain 'inno-6.7.4-portable\ISCC.exe'
$PublishDir=[IO.Path]::GetFullPath($PublishDir); $OutputDir=[IO.Path]::GetFullPath($OutputDir)
if(Test-Path $PublishDir){ throw 'Choose a new, empty publish directory to avoid bundling old files.' }
$env:DOTNET_ROOT=Split-Path $dotnet
$env:DOTNET_CLI_HOME=Join-Path $Toolchain 'cli'
$env:NUGET_PACKAGES=Join-Path $Toolchain 'nuget'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$identity = & (Join-Path $PSScriptRoot 'ReleaseIdentity.ps1') -Version $Version -Channel $Channel
$semVersion = $identity.SemVer
& (Join-Path $PSScriptRoot 'Test-ReleasePayload.ps1') -Root $root
& $dotnet publish (Join-Path $root 'Vantun.csproj') -c Release -r win-x64 -p:Platform=x64 -p:PublishAot=false -p:PublishTrimmed=true -p:WindowsAppSDKSelfContained=true -p:SelfContained=true -p:BuildingForCI=true -p:ZlvSmokeTest=false -p:DebugType=none -p:DebugSymbols=false "-p:Version=$semVersion" "-p:Product=$Name" -o $PublishDir
if($LASTEXITCODE){throw 'Publish failed.'}
if ((Get-Item -LiteralPath (Join-Path $PublishDir 'ZLV-Proxy.exe')).VersionInfo.ProductVersion -cne $semVersion) { throw 'Published application version does not match the release tag.' }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README-RU.txt'),(Join-Path $PSScriptRoot 'THIRD-PARTY-NOTICES.txt'),(Join-Path $PSScriptRoot 'UPDATING.md') -Destination $PublishDir
$licenseDest=Join-Path $PublishDir 'licenses'; New-Item -ItemType Directory -Force $licenseDest | Out-Null
Get-ChildItem (Join-Path $PSScriptRoot 'licenses') -File | Copy-Item -Destination $licenseDest
Copy-Item (Join-Path $PSScriptRoot 'licenses\NuGet-current') -Destination $licenseDest -Recurse
& (Join-Path $PSScriptRoot 'Test-ReleasePayload.ps1') -Root $PublishDir -Published
New-Item -ItemType Directory -Force $OutputDir | Out-Null
$launcherDir=Join-Path $OutputDir ("compat-"+$semVersion)
if(Test-Path -LiteralPath $launcherDir){throw 'Choose a fresh release staging directory.'}
New-Item -ItemType Directory -Path $launcherDir | Out-Null
$launcher=Join-Path $launcherDir 'ZLV-Proxy.exe'
$nestedLauncher=Join-Path $launcherDir 'compat-nested.exe'
$layoutMarker=Join-Path $launcherDir 'vantun-layout-v3.txt'
& (Join-Path $PSScriptRoot 'Build-CompatLauncher.ps1') -OutputFile $launcher -NestedOutputFile $nestedLauncher -MarkerFile $layoutMarker -ClientHostPath (Join-Path $PublishDir 'ZLV-Proxy.exe') -ClientPriPath (Join-Path $PublishDir 'ZLV-Proxy.pri')
& $iscc "/DNestedLauncherPath=$nestedLauncher" "/DLauncherPath=$launcher" "/DLayoutMarkerPath=$layoutMarker" "/DAppName=$Name" "/DAppVersion=$Version" "/DDisplayVersion=$semVersion" "/DArtifactVersion=$($identity.ArtifactVersion)" "/DPublishDir=$PublishDir" "/DReleaseOutput=$OutputDir" (Join-Path $PSScriptRoot 'Vantun.iss')
if($LASTEXITCODE){throw 'Installer compilation failed.'}
$installer=Join-Path $OutputDir "$Name-$($identity.ArtifactVersion)-win-x64-Setup.exe"
if(!(Test-Path -LiteralPath $installer)){throw 'Installer missing.'}
$hash=(Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  $(Split-Path -Leaf $installer)" | Set-Content -Encoding ascii "$installer.sha256"
Get-Item -LiteralPath $installer | Select-Object Name,Length
