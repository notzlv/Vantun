# Updates

The Windows installer uses a stable AppId. A newer installer will replace the old program files and preserve settings in the existing user profile. The installer refuses to start replacing files while Vantun is running; close this app voluntarily before installing a newer version. It never stops the VPN itself. No configuration is shipped.

For release X.Y.Z:
1. Build with the audited SDK and runtime, passing the exact release version (including any prerelease suffix) to dotnet publish, e.g. `-p:Version=1.1.0-beta.2`. Never use the smoke-test build.
2. Test the actual published binaries and dry-run representative Xray configs. Review dependency vulnerabilities; update source notices.
3. Pass Inno Setup the numeric AppVersion, plus the matching display and artifact versions from ReleaseIdentity.ps1. Keep the AppId and stable config directory unchanged. Test a clean install and an upgrade in a separate environment.
4. Publish the installer, matching SHA-256, source, changelog, and required third-party notices together. Sign with a trusted code-signing certificate if available. A checksum posted on the same channel is for integrity; it does not replace a trusted signature.
5. The current updater opens the official Vantun release page and never installs software. A future automatic update system must use an authenticated signed manifest, verify hashes and platform/architecture, and ask before replacing or restarting the application. Do not enable the upstream project's update feed: its packages are not for this fork.

## Numbered release candidates

Pass the numeric version and channel separately, e.g. `-Version 1.1.0 -Channel beta.2` for tag `v1.1.0-beta.2`. The app's InformationalVersion and installer display version must both say `1.1.0-beta.2`; numeric PE/assembly versions stay `1.1.0.0`. Numbered pre-release installers include the suffix in the filename, so beta.1 cannot overwrite beta.2. Legacy, unnumbered channels keep their existing filenames. When building by hand rather than with Build-Release.ps1, pass DisplayVersion and ArtifactVersion to ISCC as well as numeric AppVersion.

A stable installation receives only stable release notifications. To join early builds explicitly, install a pre-release from the official Releases page. Notifications still do not download or execute any update.
## Installation layout

The installed application and its self-contained .NET/WinUI runtime live together in `app/`. Documentation and third-party licenses are grouped under `docs/`. The Vantun shortcut opens `app/Vantun.exe`. The two old `ZLV-Proxy.exe` paths, at the root and inside `app/`, forward existing shortcuts and startup registrations to that single client. The installer recognizes unmodified nested beta.1 and beta.2 x64 binaries or a complete v3 receipt; it refuses an unknown installation or a conflicting user file. No scheduled task, profile, or subscription is migrated. A custom taskbar pin can still need re-pinning if Windows groups the renamed application separately. The installer only cleans recognized legacy distribution files after checking their recorded SHA-256, leaving user exports, unknown files and locally changed files alone. Close the client and disconnect before updating. For a downgrade from v3 to a v2 beta or to an older flat-layout installer, close the client, uninstall the new layout first, then install the saved older version; do not install an old package directly over a running nested client. Personal settings remain in the existing Windows profile. Keep backups before changing versions.