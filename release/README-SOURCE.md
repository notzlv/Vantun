# Vantun source archive

Independent Windows GUI fork of PhoenixNil/XrayUI-dev commit 157175abf30ddaad311b201cfd43a64c6bfda7d7 (Apache-2.0). See LICENSE and THIRD-PARTY-NOTICES.txt. This archive contains the modified source and tests, without user configurations, credentials, build outputs, or upstream binary payloads. Upstream CI publication workflows are intentionally omitted.

## Build prerequisites
- Windows x64, .NET SDK 11.0.101, Inno Setup 6.7.4. Build using the exact NuGet versions in Vantun.csproj and Vantun.Tests; see the dependency inventory. Build-Release.ps1 expects the toolchain at `<toolchain>/dotnet` and `<toolchain>/inno-6.7.4-portable`; the NuGet cache is `<toolchain>/nuget`.
- Obtain Xray release archive from https://github.com/XTLS/Xray-core/releases/tag/v26.12.22 (Windows x64), verify SHA-256 `911102b2e68f91e38c44a54081657c25c586a1f4119a809b68e24c2e382a369d`, extract xray.exe and wintun.dll under Assets/engine and geoip.dat and geosite.dat under Assets/rules. The data source references and hashes are in THIRD-PARTY-NOTICES.txt. No ARM64 installer is produced by this release.
- Build with `release/Build-Release.ps1 -Version 1.1.0 -Channel beta.1 -Name Vantun -Toolchain <toolchain> -PublishDir <new-empty-directory> -OutputDir <output-directory>`. Review logs, run the unit tests and actual-config probe; no connection is made by the probe. Do not publish without verifying the installer.
- No standalone updater is built or shipped; Vantun checks its own public release feed and opens the official release page. See UPDATING.md.

For Windows x64 releases, the authoritative payload lock is `release/xray-payload.json`: the upstream archive and four member digests. Update it and THIRD-PARTY-NOTICES.txt together on an intentional core/rules upgrade. Build-Release.ps1 verifies source assets and the assembled payload before Inno runs. Manual build/probe workflows should run `./release/Test-ReleasePayload.ps1 -Root <publish-directory> -Published` before executing or packaging that payload. Filename checks are a safeguard for known private state, not a general secret scanner.
