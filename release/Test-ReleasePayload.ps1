param(
    [Parameter(Mandatory=$true)][string]$Root,
    [switch]$Published
)
$ErrorActionPreference='Stop'
# Verify the exact Windows-x64 payload, not a freshly calculated hash of the current checkout.
# Source-only unit tests are independent of the payload. This gate is for shipping builds.
$manifest=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'xray-payload.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$allowed=@('Assets/engine/xray.exe','Assets/engine/wintun.dll','Assets/rules/geoip.dat','Assets/rules/geosite.dat')
$files=@($manifest.files)
if ($files.Count -ne $allowed.Count) { throw 'Expected exactly four Windows x64 payload entries.' }
$base=Get-Item -LiteralPath $Root -Force
if (!$base.PSIsContainer -or ($base.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Expected a normal payload directory.' }
foreach ($relative in $allowed) {
    $found=@($files | Where-Object { $_.path -ceq $relative })
    if ($found.Count -ne 1 -or $found[0].sha256 -cnotmatch '^[0-9a-f]{64}$') { throw "Invalid release manifest entry: $relative" }
    $path=$base.FullName
    foreach ($part in $relative.Split('/')) {
        $path=Join-Path $path $part
        if (!(Test-Path -LiteralPath $path)) { throw "Missing release payload: $relative" }
        $item=Get-Item -LiteralPath $path -Force
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected link in release payload: $relative" }
    }
    if ($item.PSIsContainer -or (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ine $found[0].sha256) {
        throw "Release payload SHA-256 mismatch: $relative"
    }
}
if ($Published) {
    # Inno recursively packs this directory. Fail the build on known private/app-state,
    # backup or debug artifacts instead of relying solely on the Inno exclusions.
    # Check filenames/attributes, never read or print the contents of a suspect file.
    $blocked='(?i)^(?:settings\.json|servers\.json|latency\.json|quality\.json|usage-7d\.json|window-placement\.json|recent-connections\.json|subscription-device-id|wininet-proxy-lease\.v1|xray_config(?:\.[\w-]+)?\.json|xray_speedtest\.json)(?:\..+)?$|\.(?:log|pdb|dmp|pfx|p12|pem|key|jks)$'
    $todo=New-Object 'System.Collections.Generic.Stack[string]'
    $todo.Push($base.FullName)
    while($todo.Count) {
        $dir=$todo.Pop()
        foreach($entry in Get-ChildItem -LiteralPath $dir -Force) {
            if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unexpected link in release directory.' }
            if ($entry.PSIsContainer) { $todo.Push($entry.FullName); continue }
            if ($entry.Name -match $blocked) { throw 'Unexpected private state, key, backup or debug file in release directory.' }
        }
    }
}
Write-Output "Verified $($files.Count) pinned x64 payload files ($($manifest.version)); package filename check=$($Published.IsPresent)."
