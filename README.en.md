[Русский](README.md) · **English**

<h1 align="center">
  <picture>
    <source media="(prefers-reduced-motion: no-preference) and (prefers-color-scheme: dark)" srcset="docs/readme/motion/hero-en-dark.svg"/>
    <source media="(prefers-reduced-motion: no-preference) and (prefers-color-scheme: light)" srcset="docs/readme/motion/hero-en-light.svg"/>
    <source media="(prefers-color-scheme: dark)" srcset="docs/readme/hero-en-dark.svg"/>
    <img src="docs/readme/hero-en-light.svg" alt="Vantun Beta 2. A Windows VPN client powered by Xray-core." width="1040"/>
  </picture>
</h1>

<p align="center">
  <a href="https://github.com/notzlv/Vantun/releases/download/v1.1.0-beta.2/Vantun-1.1.0-beta.2-win-x64-Setup.exe"><img src="docs/readme/download-en.svg" width="214" height="40" alt="Download for Windows x64"/></a>
  <a href="https://t.me/notzlvv"><img src="docs/readme/telegram.svg" width="132" height="40" alt="Telegram channel"/></a>
</p>

<p align="center"><a href="https://github.com/notzlv/Vantun/releases/tag/v1.1.0-beta.2">Beta 2 release notes</a> · <a href="https://github.com/notzlv/Vantun/releases">All releases</a></p>

Import your own subscription or server link. Vantun shows which sites respond through that server and helps you compare latency before connecting. No servers or subscriptions are included.

## A look at Vantun

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/readme/frame-en-dark.png"/>
  <img src="docs/readme/frame-en-glass.png" alt="Vantun dashboard: the server list is on the left; connection details, latency and service checks are on the right." width="1024"/>
</picture>

The dashboard with sample servers and results: [dark theme](docs/readme/screen-en-dark.png) · [light Liquid Glass](docs/readme/screen-en-glass.png).

## What you can do

<p align="center">
  <picture><source media="(prefers-reduced-motion: no-preference)" srcset="docs/readme/motion/card-sites-en.svg"/><img src="docs/readme/card-sites-en.svg" width="384" alt="23 services: + custom HTTPS addresses"/></picture>
  <picture><source media="(prefers-reduced-motion: no-preference)" srcset="docs/readme/motion/card-ping-en.svg"/><img src="docs/readme/card-ping-en.svg" width="384" alt="4 methods: GET / HEAD / TCP / ICMP"/></picture>
</p>

<p align="center">
  <picture><source media="(prefers-reduced-motion: no-preference)" srcset="docs/readme/motion/card-routes-en.svg"/><img src="docs/readme/card-routes-en.svg" width="384" alt="5 profiles: Compare your nodes"/></picture>
  <picture><source media="(prefers-reduced-motion: no-preference)" srcset="docs/readme/motion/card-subs-en.svg"/><img src="docs/readme/card-subs-en.svg" width="384" alt="Subscriptions: Refresh from the list"/></picture>
</p>

<details>
<summary><strong>Features in detail</strong></summary>

- **Check the sites you use.** Choose from 23 services or add up to six HTTPS addresses of your own. Select a card to see what the response means and what to try next.
- **Measure latency four ways.** GET and HEAD measure the route through your proxy. TCP and ICMP test the node itself. Each method keeps its own results.
- **Compare servers.** Five quality profiles help you compare nodes by latency and stability. Exclude a server from recommendations without deleting it from your list.
- **Manage subscriptions.** Refresh the selected subscription from the server list. Keep favorites close; Vantun remembers your group and sort order.

</details>

**Profiles:** VLESS, VMess, Shadowsocks, Trojan, Hysteria2, SOCKS, HTTP and WireGuard.

**Appearance.** Choose Liquid Glass, AMOLED, Windows-accented Material You, Graphite, Fjord or Terracotta. Reduce motion in Settings if you prefer.

## Installation

**Windows 10 (build 19044 or later) or Windows 11, x64.**

1. Download the [Beta 2 installer](https://github.com/notzlv/Vantun/releases/download/v1.1.0-beta.2/Vantun-1.1.0-beta.2-win-x64-Setup.exe). If you are updating, disconnect the VPN and quit Vantun, including its system tray icon.
2. Run the installer. To update an existing installation, install the new version over the old one.
3. Under **Add**, import your subscription or server link. Select a server and choose **Connect**.

> The installer is not digitally signed yet. Windows SmartScreen may show a warning. Download it from the official [Releases](https://github.com/notzlv/Vantun/releases); there is no need to disable Windows security.

## Common questions

<details>
<summary><strong>What do “Unconfirmed”, “Redirect” and “Restricted” mean?</strong></summary>

“Unconfirmed” means access could not be verified. For example, Gemini’s start page can respond without confirming that chat works. “Redirect” means the site sent the request elsewhere; Vantun did not check the destination. “Restricted” means the site denied the request or asked for sign-in or a browser check. Select the card for the explanation specific to that response. To check chat or sign-in, open the service in a browser through the same server.

</details>

<details>
<summary><strong>Which latency test should I use?</strong></summary>

Start with GET: it times a response from a test site through the proxy. A low TCP or ICMP result alone does not prove a site will open. [Latency methods in detail (Russian)](docs/PING-METHODS.md).

</details>

<details>
<summary><strong>How does TUN differ from system proxy mode?</strong></summary>

System proxy mode works with apps that follow Windows proxy settings. TUN routes traffic through a virtual network adapter, including traffic from apps that ignore the system proxy. TUN may require administrator privileges.

</details>

## Project

Vantun is based on [XrayUI-dev](https://github.com/PhoenixNil/XrayUI-dev), with [Xray-core](https://github.com/XTLS/Xray-core) for networking and [WinUI 3](https://github.com/microsoft/microsoft-ui-xaml) for the interface.

[All releases](https://github.com/notzlv/Vantun/releases) · [Build from source](release/README-SOURCE.md) · [Report an issue](https://github.com/notzlv/Vantun/issues) · [Roadmap to 1.1.0 (Russian)](docs/ROADMAP.md)

[Apache-2.0](LICENSE) · [Third-party notices](release/THIRD-PARTY-NOTICES.txt). Never include subscription links, keys or passwords in Issues.
