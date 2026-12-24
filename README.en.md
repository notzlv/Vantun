# Vantun

[Русский](README.md) · **English**

Vantun is an Xray-based proxy client for Windows with a native WinUI 3 interface.

[Download Vantun](https://github.com/notzlv/Vantun/releases) · [Roadmap (in Russian)](docs/ROADMAP.md) · [Server diagnostics (in Russian)](docs/DIAGNOSTICS.md)

> **Alpha.** Vantun is still in development. If something goes wrong, please report it in [Issues](https://github.com/notzlv/Vantun/issues).

## Site access and latency checks

- **Check sites through a specific server.** Choose from 23 built-in services, including Google, YouTube, ChatGPT, Claude, Discord, GitHub, Gemini, Telegram and Reddit, or add up to six custom HTTPS addresses. Checks run on demand through the selected server. A successful HTTP response does not guarantee sign-in or full functionality.
- **Measure latency four ways.** Choose Via Proxy GET (the default), Via Proxy HEAD, TCP or ICMP in Settings. Vantun remembers the method between launches and keeps measurements from different methods separate. [How the latency checks work (in Russian)](docs/PING-METHODS.md).
- **Smart server selection.** Five quality profiles, manual exclusions and standby candidates. A bounded download sample runs only on request, without switching the active VPN. Auto-selection on connect is opt-in.
- **Manage subscriptions.** Refresh the selected subscription from the server list, search for servers or sort them by latency. Vantun remembers the selected group and sort order.

![Vantun 1.0.11 Alpha main screen with sample servers and site check results](docs/screenshots/vantun-alpha-1.0.11.png)

*The screenshot shows the 1.0.11 Alpha interface. The servers and test results are examples.*


## Features

- **Appearance:** AMOLED (black background), Material You inspired by the Windows accent, Graphite, Fjord and Terracotta. The classic, light, dark and system options remain.

- Supports VLESS, VMess, Shadowsocks, Trojan, Hysteria2, SOCKS, HTTP and WireGuard.
- Supports system proxy mode, TUN and hardware IDs (HWID). TUN is the preferred mode for new profiles and may require administrator privileges.
- Run connection diagnostics from a server's context menu, search the settings or enable automatic reconnection to the same server.
- Russian localization, light and dark themes, service icons and country flags.
- Adaptive dashboard, Basic and Advanced settings, persistent selections and more efficient large server lists.
- Local aggregate connection time and recovery counts; sanitized diagnostics without addresses or keys.

## Requirements and installation

Windows 10 (build 19044 or later) or Windows 11, x64.

Download the installer from [Releases](https://github.com/notzlv/Vantun/releases), install the app and add your own subscription or server link.

## What Vantun adds

- Windows DPAPI protects the settings and server list. The keys stay in your Windows user profile.
- LAN access requires a password and is separate from the local proxy.
- Update notifications take you to Vantun's official GitHub repository. You install updates manually.
- An installer, Russian localization and a compact, self-contained build.

## Updating

Disconnect the VPN and quit Vantun completely. Download the new installer from [Releases](https://github.com/notzlv/Vantun/releases) and install it over the existing version. The installer is not yet digitally signed, so Windows may show a SmartScreen warning. Do not disable Windows security protections.

Vantun does not provide VPN servers. You need your own subscription or configuration. Never post private subscription links, keys or passwords in Issues.

## Building from source

[Build instructions](release/README-SOURCE.md)

## Credits

- [XrayUI-dev](https://github.com/PhoenixNil/XrayUI-dev): the project Vantun is based on.
- [Xray-core](https://github.com/XTLS/Xray-core): the networking engine.
- [WinUI 3](https://github.com/microsoft/microsoft-ui-xaml): the user interface framework.

## License

[Apache-2.0](LICENSE) · [Third-party licenses and notices](release/THIRD-PARTY-NOTICES.txt)
