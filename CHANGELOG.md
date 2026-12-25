# Changelog

## [1.1.0-beta.3] (candidate)

- Align service status cards across responsive layouts and preserve readable status text at larger font sizes.
- Install the main executable as Vantun.exe; keep compatibility launchers for old shortcuts and preserve the existing profile and update identity.
- Refresh the screenshots and concise 1.1.0 roadmap; archive the longer development history.

## [1.1.0-beta.2]

- Open a service card to see what the result means and what to try next. A sign-in page, browser challenge or regional restriction is distinguished from a connection failure; opening the explanation does not send another request.
- The connection panel shows country names in the selected interface language. Server names from your subscription stay unchanged.
- Split the server-list and Xray configuration code by responsibility and moved WinUI smoke checks into a dedicated source folder. The refactor does not add a new routing or latency mode.

## [1.1.0-beta.1]

- Keep runtime components in the app subdirectory, with a launcher in the installation root and documentation together; preserve existing local data and recognize known legacy program files.

- Redesigned adaptive dashboard, settings categories, native selection and scrollbar, short page/hover transitions, and an accurate session timer.
- Liquid Glass, AMOLED, Material You, Graphite, Fjord and Terracotta palettes; system-dependent transparency and an opaque fallback.
- Active-connection latency retesting, separate measurement modes, selectable site checks and smart quality profiles.
- More efficient large subscription parsing, protected server snapshots, list projection and settings search; stable scrolling and retained selection.
- Preserve verified proxy ownership, protect local configurations and validate pinned Windows x64 components before packaging; channel-aware release notifications.

## [1.0.11-alpha] (local release candidate)

- Fix persistent proxy-ownership refusal blocking TUN after a failed proxy change. Retire stale ownership evidence only after safe checks or explicit disconnected review; preserve unrelated Windows proxy/PAC state and log only allowlisted diagnostic codes.
- Defer advanced settings sections and the protocol color picker; skip unchanged color notifications and unnecessary quality-inventory fingerprints on startup.
- Offer Material You-inspired Windows accent, AMOLED, Graphite, Fjord and Terracotta palettes, preserving native controls, light/dark/system brightness and high contrast. Use legible protocol names with a colored marker and an outlined active-server badge.

## [1.0.10-alpha] (local release candidate)

- Consolidate the checked quality, UI, performance and network-safety checkpoints; prepare a Windows x64 installer and source archive.
- Verify numeric update ordering, 680 unit tests, 64 packaged regression checks, isolated WinUI, a same-harness 1000/5000-node comparison, and 100 loopback-only Xray start/auth/stop cycles with released ports. The running VPN was not changed.
- Beta gates remain open: full real TUN lifecycle, WinINet/PAC crash scenarios, 24-hour stability, Windows 10/11 and DNS/IPv6 testing. No system Kill Switch is enabled.

## [1.0.9-alpha] (local checkpoint)

- Restore only the system-proxy tuple with verified ownership, using a protected write-ahead lease and conditional native transaction; refuse ambiguous or externally modified state.
- Stop the owned Xray before retiring local TUN state; never delete routes or reset adapter DNS merely by prefix, name or address.
- Add explicit disconnected-only network maintenance and an allowlisted, manually copied diagnostic report; no credential, host, raw log or user data export. Native transaction tested on a disposable synthetic key, not live Internet Settings.

## [1.0.8-alpha] (local checkpoint)

- Batch list updates, skip unchanged rows, preserve selection and visible scroll anchor; persist sorting direction.
- Respect OS and app motion preferences; stop hidden visual timers and coalesce log refreshes.
- Store local seven-day aggregate connection time and confirmed recoveries without browsing history or identifiers.
- 630 unit tests, 64 packaged regression checks and isolated WinUI passed. 5000-row synthetic list update p95: latency sort 55.817 → 23.852 ms, search 28.823 → 16.156 ms. Not a frame-rate or full app benchmark.

## [1.0.7-alpha] (local checkpoint)

- Adaptive dashboard, short-window navigation, active session metrics, collapsible technical details and saved window bounds.
- Basic and Advanced settings with a saved mode, search guidance and reduced-motion preference; configuration remains unchanged when switching modes.
- Expand the selectable website catalog to 23 services and up to six explicitly added HTTPS sites, with no background requests or account-access claims. Custom targets use public DNS over the selected proxy and a pinned public destination.
- Verified 606 unit tests, 64 packaged regression checks and actual isolated WinUI controls; working VPN left unchanged.

## [1.0.6-alpha] (local checkpoint)

- Add bounded, protected per-node quality history, five profiles, explicit server selection, standby nodes and opt-in selection at connect. Never infer speed from ping.
- Measure bounded download samples on up to three candidates; do not score unverified probe paths under TUN.
- Retain the last working subscription on invalid responses or write errors; preserve favourites and stable identity; do not switch a running VPN when the active node is removed.
- 545 unit tests, 64 packaged regression checks (before the final manual-menu refinement) and repeat isolated WinUI checks passed. No live VPN switching or real bandwidth claims.

## [1.0.5-alpha] - 2026-12-24

- Fix the server detail latency caption and help text when switching between proxy GET/HEAD, TCP and ICMP; identify TCP/ICMP as entry-node diagnostics, not proxy latency.
- Preserve website check results and in-flight checks when repeating latency measurements or rebuilding the list around the same selected server; reset on genuine selection or connection configuration changes.
- Show the connected heading only for a running, non-reapplying, healthy connection; keep transition and recovery notices.

### Verification (2026-12-24, Windows x64)

- 480 unit tests, 63 packaged regression checks and isolated WinUI binding/state tests passed. The active VPN process remained unchanged; a fresh installation and full TUN lifecycle were not performed for this release.

## [1.0.4-alpha]

- Measure a new HTTPS GET through the selected node in both the list and details. Discard old warm-connection measurements.
- Show local country flags and test nine websites on demand from the main screen.
- Add bundled icons for all nine site checks, report HTTP response time and distinguish explicit browser challenges from ordinary HTTP access restrictions.
- Redesign site status chips for light and dark themes; never mark an anonymous Gemini HTML shell as confirmed chat access.
- Add four persistent ping methods (proxy GET/HEAD, TCP and ICMP) with independent caches, plus selected-subscription refresh and a new ping action icon in the main toolbar.

### Verification (2026-12-24, Windows x64)

- 476 unit tests and 62 packaged regression checks passed. The installed 1.0.4-alpha application DLL matched the published build.
- Live test on an existing real VPN server: all 10 expected HTTP(S) responses passed (five through the local proxy and five independently through the verified IPv4 TUN interface); TCP DNS through TUN returned a valid answer. Five DNS-over-HTTPS lookups through the local proxy also passed. No server or network setting was changed.
- Manual UI: rechecked all nine service cards (six HTTP 200 without an explicit restriction, Claude and Reddit returned HTTP 403, Gemini returned HTTP 302; account access was not tested), opened all four ping methods, and exercised the individual server measurement in each mode. The GET result was restored from its separate cache after switching back. The existing successful subscription refresh status was visible; no additional real subscription refresh was initiated.
- Known UI issues found: the detail latency caption stays `Via Proxy GET` in other modes, and a repeated latency measurement can reset site-check results on the same selected server. TCP/ICMP may report local-route times under TUN (1/0 ms in this test); they are not end-to-end VPN latency. Prefer proxy GET/HEAD for end-to-end checks.
- Not covered: fresh-profile TUN startup/UAC, VPN connect/disconnect and node switching, sleep/recovery, IPv6, UDP/QUIC, DNS leak testing and account functionality. This is a live connectivity check, not a full security or stability audit.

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
