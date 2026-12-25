param(
    [Parameter(Mandatory=$true)][string]$Version,
    [Parameter(Mandatory=$true)][string]$Channel
)
# Keep GH tags, .NET InformationalVersion and the installer's display identity in lockstep.
# Numeric file/assembly versions cannot carry a suffix. Do not rename established alpha installers.
if ($Version -cnotmatch '^(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)$') {
    throw 'Version must be canonical MAJOR.MINOR.PATCH.'
}
foreach ($part in $Version.Split('.')) {
    $n = 0
    if (-not [int]::TryParse($part, [ref]$n) -or $n -gt 65534) { throw 'Version component exceeds the assembly-version range.' }
}
if ($Channel -cnotmatch '^(?:stable|(?:alpha|beta|rc)(?:\.[1-9][0-9]*)?)$') {
    throw 'Use stable, alpha, beta, rc or a numbered prerelease such as beta.1.'
}
if ($Channel.Contains('.')) {
    $n = 0
    if (-not [int]::TryParse($Channel.Split('.')[1], [ref]$n)) { throw 'Prerelease number exceeds the supported range.' }
}
$semver = if ($Channel -ceq 'stable') { $Version } else { "$Version-$Channel" }
[pscustomobject]@{
    SemVer = $semver
    Tag = "v$semver"
    Numeric = $Version
    ArtifactVersion = if ($Channel.Contains('.')) { $semver } else { $Version }
}
