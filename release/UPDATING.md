# Updates

The Windows installer uses a stable AppId. A newer installer will replace the old program files and preserve settings in the existing user profile. The installer refuses to start replacing files while Vantun is running; close this app voluntarily before installing a newer version. It never stops the VPN itself. No configuration is shipped.

For release X.Y.Z:
1. Build with the audited SDK and runtime, passing `-p:Version=X.Y.Z` to dotnet publish. Never use the smoke-test build.
2. Test the actual published binaries and dry-run representative Xray configs. Review dependency vulnerabilities; update source notices.
3. Run Inno Setup with `/DAppVersion=X.Y.Z`. Keep the AppId and stable config directory unchanged. Test a clean install and an upgrade in a separate environment.
4. Publish the installer, matching SHA-256, source, changelog, and required third-party notices together. Sign with a trusted code-signing certificate if available. A checksum posted on the same channel is for integrity; it does not replace a trusted signature.
5. The current updater opens the official Vantun release page and never installs software. A future automatic update system must use an authenticated signed manifest, verify hashes and platform/architecture, and ask before replacing or restarting the application. Do not enable the upstream project's update feed: its packages are not for this fork.
