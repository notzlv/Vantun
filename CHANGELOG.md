# Changelog

## [1.0.4-alpha]

- Measure a new HTTPS GET through the selected node in both the list and details. Discard old warm-connection measurements.
- Show local country flags and test nine websites on demand from the main screen.
- Add bundled icons for all nine site checks, report HTTP response time and distinguish explicit browser challenges from ordinary HTTP access restrictions.
- Redesign site status chips for light and dark themes; never mark an anonymous Gemini HTML shell as confirmed chat access.
- Add four persistent ping methods (proxy GET/HEAD, TCP and ICMP) with independent caches, plus selected-subscription refresh and a new ping action icon in the main toolbar.

## [1.0.3-alpha]

- Added searchable settings and descriptions for network options, updates and recovery.
- Added per-node diagnostics for DNS, TCP, HTTPS and optional provider HEAD checks. No automatic trust in provider test URLs.
- Compare two external HTTPS targets and reuse results for identical Shadowsocks aliases.
- Added optional recovery on the same server with bounded retries and manual cancellation.

## [1.0.2-alpha]

- New profiles prefer TUN. Mode preference survives shutdown. Unelevated interactive connections offer elevation and an explicit system proxy fallback.
- Remember list sorting, server group and probe mode. Cache successful measurements separately per mode for seven days.
- Keep the first successful HTTP measurement if the warm request times out. Distinguish probe failures from timeouts and reject unexpected HTTP responses.

## [1.0.1-alpha]

- Authenticated LAN proxy on a separate port; localhost remains available for system proxy.
- Windows DPAPI protection for saved subscription URLs, LAN password and server list; migration from previous JSON format.
- Xray receives generated connection configurations through standard input rather than plaintext temporary files.
- Version notifications link to Vantun's own GitHub releases. No automatic download or installation.
- Installer blocks updates and uninstallation while the client is running.
- Windows CI for source build and tests; project file names updated.

## [1.0.0-alpha] - 2026-12-24

Initial Vantun alpha release for Windows x64, derived from XrayUI-dev.

- Native WinUI interface, Russian localization and redesigned dashboard.
- VLESS, VMess, Shadowsocks, Trojan, Hysteria2, SOCKS, HTTP, WireGuard.
- HTTPS subscriptions, optional provider-scoped device ID, bounded downloads.
- Core Xray 26.12.22, strict TLS certificate validation, updated dependencies.
- Optional TUN and system-proxy modes, local settings, per-user installer.
- Manual upgrade support; automatic upgrades disabled pending a trusted release feed.

388 unit tests and 50 configuration/parser checks passed. Clean install, reinstall, and uninstall verified. This is not a full security audit; real traffic/TUN connectivity was not tested during release verification. Installer has no code-signing certificate.
