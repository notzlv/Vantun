# Changelog

## [1.0.0-alpha] - 2026-12-24

Initial Vantun alpha release for Windows x64, derived from XrayUI-dev.

- Native WinUI interface, Russian localization and redesigned dashboard.
- VLESS, VMess, Shadowsocks, Trojan, Hysteria2, SOCKS, HTTP, WireGuard.
- HTTPS subscriptions, optional provider-scoped device ID, bounded downloads.
- Core Xray 26.12.22, strict TLS certificate validation, updated dependencies.
- Optional TUN and system-proxy modes, local settings, per-user installer.
- Manual upgrade support; automatic upgrades disabled pending a trusted release feed.

388 unit tests and 50 configuration/parser checks passed. Clean install, reinstall, and uninstall verified. This is not a full security audit; real traffic/TUN connectivity was not tested during release verification. Installer has no code-signing certificate.
