<div align="center">

<p>
  <img src="docs/orbit-banner.png" width="520" alt="ORBIT" />
</p>

# [orbit-zs](https://github.com/orbit-zs) / ORBIT

**Switch between Zapret, Hybrid (Zapret + Proxy), and VPN on Windows.**

[![Build / Release](https://github.com/orbit-zs/orbit/actions/workflows/build.yml/badge.svg?branch=main&event=push)](https://github.com/orbit-zs/orbit/actions/workflows/build.yml)
[![Release 2.0 RC](https://img.shields.io/badge/Release-2.0.0--rc.11-orange)](https://github.com/orbit-zs/orbit/releases/tag/v2.0.0-rc.11)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)

[Download 2.0 RC](https://github.com/orbit-zs/orbit/releases/tag/v2.0.0-rc.11) · [Русский](README.md) · [Report a Bug](https://github.com/orbit-zs/orbit/issues)

</div>

## Why ORBIT

ORBIT switches between **Zapret** (`winws.exe` / `winws2.exe`), **Hybrid** (Zapret + selective local SOCKS5 proxy via PAC without TUN conflicts), and full **VPN**, stops conflicting drivers, and rolls back on failure.

## Quick start

The **Code → Download ZIP** archive includes ready-to-run EXEs in its root: extract the entire archive and run `VpnZapretTray.exe`.

1. Download the [ORBIT 2.0 RC archive or installer](https://github.com/orbit-zs/orbit/releases/tag/v2.0.0-rc.11) and run `VpnZapretTray.exe`.
2. Select Zapret, VPN, or both in the setup wizard. Choose your existing Zapret folder (`winws.exe` or `winws2.exe` with Lua supported) or the official download. After UAC approval, the wizard prepares a protected copy for the service.
3. For VPN or Hybrid proxy routing, point to [v2rayN](https://github.com/2dust/v2rayN/releases), [Happ](https://github.com/Happ-proxy/happ-desktop/releases), [AmneziaVPN](https://github.com/amnezia-vpn/amnezia-client/releases), Cloudflare WARP, Nekoray / Nekobox, Hysteria 2, or your own SOCKS5 port.

> Builds are transparently produced in GitHub Actions with `SHA256SUMS.txt` and `gh attestation verify`.

## Interface

| Element | Controls |
| --- | --- |
| Sphere | Defaults to bottom-right corner. Click to switch modes, double-click or hover to expand. Drag to move. |
| Main window | `OFF — ZAPRET — HYBRID — VPN`, active strategy, and latency. |
| Bottom panel | **Components**, **Hybrid & routing**, **Hotkeys**, **Diagnostics & service check**, **Settings**. |

## Features

- **Hybrid mode**: keeps normal traffic and games direct through Zapret while routing selected presets (AI, Social, Media/Dev) and custom domains through a local SOCKS5 PAC without TUN.
- **Per-App & Telegram**: launch `.exe` apps with SOCKS5, generate `ProxiFyre` config, configure Telegram Desktop proxy in one click, or run `tg-ws-proxy`.
- **Service reachability matrix**: probes YouTube, Discord, Telegram, ChatGPT, Claude, Gemini, Instagram, Spotify, Twitch, and GitHub directly vs. proxy and lets you add blocked domains to Hybrid in one click.
- **ORBIT updates**: **Settings → ORBIT updates** with SHA-256 verification while preserving settings, Zapret build, and strategies.

<details>
<summary><b>Hotkeys</b></summary>

| Action | Default |
| --- | --- |
| Zapret | `Ctrl + Alt + Z` |
| Hybrid | `Ctrl + Alt + H` |
| VPN | `Ctrl + Alt + V` |
| Off | `Ctrl + Alt + X` |
| Show window | `Ctrl + Alt + T` |
| Collapse to sphere | `Esc` |

Shortcuts can be changed in **Hotkeys**.

</details>

<details>
<summary><b>Custom mascot images</b></summary>

Place transparent `off.png`, `zapret.png`, and `vpn.png` in `themes\custom\` next to the EXE or in `%APPDATA%\VpnZapretTray\themes\custom\`.

</details>

<details>
<summary><b>Settings and logs</b></summary>

- Settings: `%APPDATA%\VpnZapretTray\settings.json`
- Logs: `%APPDATA%\VpnZapretTray\logs\app.log`
- [Build from source](DEVELOPMENT.md)

</details>

## Troubleshooting

- **Service unavailable:** use **Components → Install service** or **UAC Portable**.
- **Service rejects the Zapret folder:** open **Settings → Setup wizard** to prepare a protected installation, or use **UAC Portable** for your own folder.
- **v2rayN runs without TUN:** enable full VPN (TUN) in Settings and confirm UAC.
- **WinDivert conflict:** use **Components → WinDivert → Clean up**. Stop third-party GoodbyeDPI separately.
- **Path not found:** run **Auto-detect** in Settings or select the folder manually.

To report a bug, export a ZIP from **Diagnostics**, check it for personal data, and attach it to an [issue](https://github.com/orbit-zs/orbit/issues/new/choose).

License: [MIT](LICENSE).
