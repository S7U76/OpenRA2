<div align="center">

<img src="OpenRA.RA2Launcher/Assets/openra2-icon.png" alt="OpenRA2 Icon" width="104" />

# OpenRA2

**An independent, open-source Command & Conquer: Red Alert 2 & Yuri's Revenge project built on the OpenRA engine (.NET 10).**

[![Latest Release](https://img.shields.io/github/v/release/S7U76/OpenRA2?style=flat-square&color=c62828&label=Release)](https://github.com/S7U76/OpenRA2/releases/latest)
[![CI](https://img.shields.io/github/actions/workflow/status/S7U76/OpenRA2/ci.yml?branch=main&style=flat-square&label=CI)](https://github.com/S7U76/OpenRA2/actions/workflows/ci.yml)
[![Discord](https://img.shields.io/badge/Discord-Join%20Server-5865F2?style=flat-square&logo=discord&logoColor=white)](https://discord.gg/NNzSWsTbzq)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg?style=flat-square)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?style=flat-square)](https://dotnet.microsoft.com/download)
[![Platforms](https://img.shields.io/badge/Platforms-Windows%20%7C%20Linux%20%7C%20macOS-333333?style=flat-square)](https://github.com/S7U76/OpenRA2/releases/latest)

[![English](https://img.shields.io/badge/English-c62828?style=flat-square)](README.md)
[![العربية](https://img.shields.io/badge/%D8%A7%D9%84%D8%B9%D8%B1%D8%A8%D9%8A%D8%A9-2b3137?style=flat-square)](docs/i18n/README.ar.md)
[![中文](https://img.shields.io/badge/%E4%B8%AD%E6%96%87-2b3137?style=flat-square)](docs/i18n/README.zh-CN.md)
[![Русский](https://img.shields.io/badge/%D0%A0%D1%83%D1%81%D1%81%D0%BA%D0%B8%D0%B9-2b3137?style=flat-square)](docs/i18n/README.ru.md)
[![Türkçe](https://img.shields.io/badge/T%C3%BCrk%C3%A7e-2b3137?style=flat-square)](docs/i18n/README.tr.md)
[![한국어](https://img.shields.io/badge/%ED%95%9C%EA%B5%AD%EC%96%B4-2b3137?style=flat-square)](docs/i18n/README.ko.md)
[![Français](https://img.shields.io/badge/Fran%C3%A7ais-2b3137?style=flat-square)](docs/i18n/README.fr.md)
[![Italiano](https://img.shields.io/badge/Italiano-2b3137?style=flat-square)](docs/i18n/README.it.md)
[![Deutsch](https://img.shields.io/badge/Deutsch-2b3137?style=flat-square)](docs/i18n/README.de.md)
[![Español](https://img.shields.io/badge/Espa%C3%B1ol-2b3137?style=flat-square)](docs/i18n/README.es.md)

[Download Latest Release](https://github.com/S7U76/OpenRA2/releases/latest) · [Join Discord](https://discord.gg/NNzSWsTbzq) · [Screenshots](#screenshots) · [Project Status](#project-status) · [Quick Start](#quick-start) · [Building from Source](#building-from-source) · [Report a Bug](https://github.com/S7U76/OpenRA2/issues)

</div>

---

OpenRA2 is an unofficial community fork built on top of [OpenRA](https://www.openra.net/) and [OpenRA/ra2](https://github.com/OpenRA/ra2), featuring both **Red Alert 2** and **Yuri's Revenge**, custom RA2 pathfinding and movement physics, single-player campaigns, skirmish AI, classic post-match score screens, and a cross-platform Avalonia launcher.

It is not affiliated with or endorsed by the OpenRA team or Electronic Arts.

> [!IMPORTANT]
> **Zero-EA Repository Policy:** This repository contains open-source code and configuration only — **no original Electronic Arts game files or assets are included.** You must own a legitimate copy of *Red Alert 2* and *Yuri's Revenge* (Steam, EA App, or original discs). Required sprites, audio, maps, and videos are extracted or generated locally on your machine.

---

## Screenshots

<table>
  <tr>
    <td align="center" width="50%">
      <img src="https://github.com/user-attachments/assets/6462b85f-1cac-4199-967f-3fd9821ca65e" alt="OpenRA2 Dual Launcher" width="100%" /><br />
      <sub><strong>Cross-Platform Avalonia Launcher</strong> (Red Alert 2 &amp; Yuri's Revenge)</sub>
    </td>
    <td align="center" width="50%">
      <img src="https://github.com/user-attachments/assets/f180cb9b-c62f-4dcf-9c25-9b3041cd3c7d" alt="OpenRA2 In-Game Battle" width="100%" /><br />
      <sub><strong>Skirmish &amp; Yuri's Revenge Gameplay</strong></sub>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <img src="https://github.com/user-attachments/assets/6cf278ab-0716-4739-bd75-b7dde3ae37ba" alt="OpenRA2 Campaign Browser" width="100%" /><br />
      <sub><strong>Campaign Browser &amp; Progression Tracking</strong></sub>
    </td>
    <td align="center" width="50%">
      <img src="https://github.com/user-attachments/assets/245d2fd4-3d3d-46b4-8893-de9151819994" alt="OpenRA2 Classic Score Screen" width="100%" /><br />
      <sub><strong>Classic Post-Match Score Screen</strong></sub>
    </td>
  </tr>
</table>

---

## Quick Start

1. Download the latest release for your OS from [**GitHub Releases**](https://github.com/S7U76/OpenRA2/releases/latest):
   - **Windows (x64):** `OpenRA2-Setup-<version>.exe` (supports clean in-place upgrades)
   - **Linux (x64):** `OpenRA2-<version>-linux-x64.AppImage` or portable `.tar.gz`
   - **macOS (Apple Silicon):** `OpenRA2-<version>-osx-arm64.dmg` or portable `.tar.gz`
   - **macOS (Intel):** `OpenRA2-<version>-osx-x64.dmg` or portable `.tar.gz`
2. Import your official Red Alert 2 & Yuri's Revenge installation folder:
   - **Windows Installer:** Select your game folder during setup when prompted.
   - **Launcher:** Open `RA2Launcher` and click **Import Game Files...**
   - **Command Line:**
     ```bash
     OpenRA.AssetGenerator --import-game "/path/to/RedAlert2"
     ```
3. Launch **Red Alert 2** or **Yuri's Revenge** from `RA2Launcher`.

Generated assets are stored locally in your user support directory:
- **Windows:** `%LOCALAPPDATA%\OpenRA2`
- **Linux:** `~/.config/openra2`
- **macOS:** `~/Library/Application Support/OpenRA2`

---

## Project Status

OpenRA2 is playable and under active development.

| Area | Status | Notes |
| :--- | :--- | :--- |
| **Skirmish & Multiplayer (RA2 & YR)** | Working | Includes Allies, Soviets, Yuri faction, Skirmish AI, and classic post-match score screen. |
| **RA2 Pathfinding & Movement** | Working | Custom RA2 pathfinder, vehicle drive/acceleration physics, classic Chronoshift and combat rules. |
| **Campaigns (RA2, Boot Camp & YR)** | Playable (WIP) | Mission unlock progression saving included; several missions still have scripting, trigger, or visual bugs being fixed incrementally. |
| **Classic Retail Maps (`.mpr` / `.yrm`)** | Working | Direct loading of retail and custom RA2/YR maps. |
| **External Mods (`.ini` / Ares / Phobos)** | Limited (WIP) | Basic external `.ini` mod loading works, but Ares/Phobos extension support is still limited and not fully working. |
| **Mid-Mission Save / Load** | Not Yet Implemented | Mission unlock progression is saved between missions; mid-mission game state saves are planned. |
| **Linux & macOS Packages** | Preview (CI Built) | Built automatically via CI (`linux-x64` `.AppImage`/`.tar.gz`, `osx-arm64` & `osx-x64` `.dmg`/`.tar.gz`) and needs broader real-hardware testing. |

---

## Building from Source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download).

<details>
<summary><strong>Windows build &amp; test commands</strong></summary>

```powershell
# Build the engine, mod, and asset generator
dotnet build OpenRA.Mods.RA2.sln -c Release -p:TargetPlatform=win-x64

# Build the cross-platform Avalonia launcher
dotnet build OpenRA.RA2Launcher/OpenRA.RA2Launcher.csproj -c Release

# Run the test suite
dotnet test engine/OpenRA.Test/OpenRA.Test.csproj

# Import retail game files from the command line
dotnet run --project OpenRA.AssetGenerator/OpenRA.AssetGenerator.csproj -c Release -- --import-game "C:\Path\To\RedAlert2"
```

</details>

<details>
<summary><strong>Linux / macOS build &amp; test commands</strong></summary>

```bash
# Build the engine, mod, and asset generator
dotnet build OpenRA.Mods.RA2.sln -c Release

# Build the cross-platform Avalonia launcher
dotnet build OpenRA.RA2Launcher/OpenRA.RA2Launcher.csproj -c Release

# Run the test suite
dotnet test engine/OpenRA.Test/OpenRA.Test.csproj

# Import retail game files from the command line
dotnet run --project OpenRA.AssetGenerator/OpenRA.AssetGenerator.csproj -c Release -- --import-game "/path/to/RedAlert2"
```

</details>

<details>
<summary><strong>Packaging standalone releases (Windows / Linux / macOS)</strong></summary>

**Windows Installer** (requires NSIS `makensis.exe`):
```powershell
.\packaging\windows\Build-WindowsRelease.ps1 -Version "1.0.23"
```

**Linux (`linux-x64`) & macOS (`osx-arm64` / `osx-x64`) Packages (`.AppImage`, `.dmg`, `.tar.gz`):**
```bash
./packaging/build-unix-release.sh 1.0.23 linux-x64
./packaging/build-unix-release.sh 1.0.23 osx-arm64
./packaging/build-unix-release.sh 1.0.23 osx-x64
```

</details>

---

## Development Notes

OpenRA2 is an open-source C# and YAML project built on the OpenRA engine, aimed at matching the gameplay mechanics, physics, AI, and campaigns of Red Alert 2 and Yuri's Revenge. Portions of the codebase, behavioral parity analysis, and automated tests were developed with AI assistance under human direction, review, and in-game testing.

This repository does not include any original game files or assets; a legitimate copy of Command & Conquer: Red Alert 2 / Yuri's Revenge is required.

## Contributing

Bug reports are welcome via [GitHub Issues](https://github.com/S7U76/OpenRA2/issues) or in `#bug-reports` on our [Discord server](https://discord.gg/NNzSWsTbzq) (any language is welcome for bug reports and install help!). Pull requests are accepted on a limited basis (please open an issue to discuss changes first); see [CONTRIBUTING.md](CONTRIBUTING.md) for details.

## Credits & Attribution

OpenRA2 is developed and maintained by **Sami Saad (S7U76)**, building upon the work of the OpenRA Developers and Contributors and the OpenRA/ra2 community. See [mods/ra2/CREDITS](mods/ra2/CREDITS) and [engine/AUTHORS](engine/AUTHORS) for contributors.

## License & Branding Rights

- **Source Code:** Licensed under the GNU General Public License v3.0. See [LICENSE](LICENSE) and [engine/COPYING](engine/COPYING) for details.
- **Launcher Icon & Branding (`OpenRA.RA2Launcher/Assets/openra2-icon.png`, `openra2-icon.ico`):** **Copyright © 2026 Sami Saad (S7U76) — All Rights Reserved.** These icon/branding files are excluded from the GPL v3.0 license; forks and modified distributions must replace them with their own artwork. See [BRANDING.md](BRANDING.md) for details.

Electronic Arts has not endorsed and does not support this product.
