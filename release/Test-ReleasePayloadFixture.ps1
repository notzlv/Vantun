param([Parameter(Mandatory=$true)][string]$KnownGoodRoot)
$ErrorActionPreference='Stop'
$validator=Join-Path $PSScriptRoot 'Test-ReleasePayload.ps1'
$manifest=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'xray-payload.json') -Raw -Encoding UTF8 | ConvertFrom-Json
& $validator -Root $KnownGoodRoot | Out-Null
# Self-contained and offline: work exclusively on copies of already pinned public files.
$fixture=Join-Path ([IO.Path]::GetTempPath()) ('vantun-release-gate-'+[Guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $fixture)
function Expect-Rejection([string]$pattern) {
    $message=$null
    try { & $validator -Root $fixture -Published | Out-Null } catch { $message=$_.Exception.Message }
    if ($null -eq $message -or $message -notmatch $pattern) { throw "Release gate did not reject the intended condition: $pattern" }
}
try {
    foreach ($f in $manifest.files) {
        $dest=Join-Path $fixture $f.path
        [void](New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($dest)) -Force)
        Copy-Item -LiteralPath (Join-Path $KnownGoodRoot $f.path) -Destination $dest
    }
    & $validator -Root $fixture -Published | Out-Null
    $missing=Join-Path $fixture 'Assets/rules/geoip.dat'
    Remove-Item -LiteralPath $missing
    Expect-Rejection 'Missing release payload'
    [IO.File]::WriteAllBytes($missing,[byte[]](1,2,3))
    Expect-Rejection 'SHA-256 mismatch'
    Copy-Item -LiteralPath (Join-Path $KnownGoodRoot 'Assets/rules/geoip.dat') -Destination $missing -Force
    foreach ($name in @('servers.json.bak','wininet-proxy-lease.v1','fixture.pfx','fixture.dmp','test.log')) {
        $path=Join-Path (Join-Path $fixture 'Assets/rules') $name
        [IO.File]::WriteAllText($path,'synthetic')
        Expect-Rejection 'Unexpected private state'
        Remove-Item -LiteralPath $path
    }
    & $validator -Root $fixture -Published | Out-Null
    Write-Output 'Passed 9 release-payload fixture checks: intact twice, missing, changed, 5 private/debug names.'
}
finally {
    $resolved=(Get-Item -LiteralPath $fixture).FullName
    if ([IO.Path]::GetDirectoryName($resolved) -ne [IO.Path]::GetTempPath().TrimEnd('\','/') -or [IO.Path]::GetFileName($resolved) -notmatch '^vantun-release-gate-[a-f0-9]{32}$') { throw 'Unexpected fixture cleanup path.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
