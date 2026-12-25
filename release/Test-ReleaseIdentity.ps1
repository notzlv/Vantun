$ErrorActionPreference='Stop'
$helper=Join-Path $PSScriptRoot 'ReleaseIdentity.ps1'
$count=0
foreach ($case in @(
    @('1.0.14','alpha','1.0.14-alpha','1.0.14'),
    @('1.1.0','beta','1.1.0-beta','1.1.0'),
    @('1.1.0','beta.1','1.1.0-beta.1','1.1.0-beta.1'),
    @('1.1.0','beta.2','1.1.0-beta.2','1.1.0-beta.2'),
    @('1.1.0','beta.10','1.1.0-beta.10','1.1.0-beta.10'),
    @('1.1.0','rc.2','1.1.0-rc.2','1.1.0-rc.2'),
    @('1.1.0','stable','1.1.0','1.1.0')
)) {
    $r=& $helper -Version $case[0] -Channel $case[1]
    if ($r.Tag -cne ('v'+$case[2]) -or $r.SemVer -cne $case[2] -or $r.Numeric -cne $case[0] -or $r.ArtifactVersion -cne $case[3]) { throw "Identity mismatch: $case" }
    $count++
}
foreach ($bad in @('beta.0','beta.01','beta.-1','beta.1.2','stable.1','beta.2147483648','Beta.1','weird')) {
    $rejected=$false; try { $null = & $helper -Version '1.1.0' -Channel $bad } catch { $rejected=$true }
    if (!$rejected) { throw "Invalid channel accepted: $bad" }; $count++
}
foreach ($bad in @('01.1.0','1.1.0.0','1.1.65535')) {
    $rejected=$false; try { $null = & $helper -Version $bad -Channel 'beta.1' } catch { $rejected=$true }
    if (!$rejected) { throw "Invalid version accepted: $bad" }; $count++
}
"Passed $count release identity checks."
