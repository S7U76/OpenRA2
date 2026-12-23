# OpenRA2

An independent community project bringing Command & Conquer: Red Alert 2 and Yuri's Revenge to the OpenRA engine, featuring single-player campaigns, skirmish AI, external INI mod support, and a cross-platform Avalonia launcher.

This is an unofficial community fork built on top of [OpenRA](https://www.openra.net/) and [OpenRA/ra2](https://github.com/OpenRA/ra2). It is not affiliated with or endorsed by the OpenRA team or Electronic Arts.

## Project Status

OpenRA2 is playable and under active development.

### What's Working
- **Skirmish & Multiplayer:** Red Alert 2 and Yuri's Revenge skirmish and multiplayer, including the Yuri faction, Skirmish AI, and classic post-match score screen.
- **Campaigns:** Official Red Alert 2, Boot Camp (RA2), and Yuri's Revenge campaign missions with progression unlock saving *(some missions still have issues under active investigation)*.
- **Classic Maps & Mods:** Direct loading of retail `.mpr` / `.yrm` maps and basic external `.ini` mod loading.
- **Cross-Platform Launcher & Asset Importer:** Avalonia launcher (`RA2Launcher`) and local `OpenRA.AssetGenerator` for Windows, Linux, and macOS with zero EA assets in this repository.

### Known Limitations & Work in Progress
- **Campaign Issues:** Campaigns are playable, but several missions still have scripting, trigger, or visual bugs that are being fixed incrementally.
- **External Mod Support (Ares / Phobos):** Support for external `.ini` mods — especially Ares and Phobos extensions — is still limited and not fully working.
- **Mid-Mission Save/Load:** Mission unlock progression is saved between missions, but saving and loading mid-mission game state is not yet implemented.
- **Linux & macOS Releases:** Release archives for Linux (`linux-x64`) and macOS (`osx-arm64`) are built via CI and need broader real-hardware testing alongside the Windows installer.

## Game Assets Requirement

This repository contains code and open-source configuration only. **No original Electronic Arts assets are included.**

To play, you must own an official copy of Red Alert 2 and Yuri's Revenge (for example from Steam, EA App, or original discs). Required sprites, audio, maps, and videos are extracted or generated locally on your machine from your installation.

## Building

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download).

### Windows

```powershell
# Build the engine, mod, and asset generator
dotnet build OpenRA.Mods.RA2.sln -c Release -p:TargetPlatform=win-x64

# Build the cross-platform Avalonia launcher
dotnet build OpenRA.RA2Launcher/OpenRA.RA2Launcher.csproj -c Release

# Run the test suite
dotnet test engine/OpenRA.Test/OpenRA.Test.csproj
```

### Linux / macOS

```bash
# Build the engine, mod, and asset generator
dotnet build OpenRA.Mods.RA2.sln -c Release

# Build the cross-platform Avalonia launcher
dotnet build OpenRA.RA2Launcher/OpenRA.RA2Launcher.csproj -c Release

# Run the test suite
dotnet test engine/OpenRA.Test/OpenRA.Test.csproj
```

## Importing Retail Game Files

You can import your Red Alert 2 / Yuri's Revenge installation in either of two ways:

1. **From the launcher:** Run `RA2Launcher` and click **Import Game Files...** to select your retail game folder.
2. **From the command line:**

```bash
dotnet run --project OpenRA.AssetGenerator/OpenRA.AssetGenerator.csproj -c Release -- --import-game "/path/to/RedAlert2"
```

Generated assets are stored locally in your user support directory (`%LOCALAPPDATA%\OpenRA2` on Windows, `~/.config/openra2` on Linux, `~/Library/Application Support/OpenRA2` on macOS).

## Packaging (Windows / Linux / macOS)

### Windows Installer (requires NSIS `makensis.exe`)
```powershell
.\packaging\windows\Build-WindowsRelease.ps1 -Version "1.0.23"
```

### Linux (`linux-x64`) & macOS (`osx-arm64`) Release Archives
```bash
# Linux x64 (.tar.gz)
./packaging/build-unix-release.sh 1.0.23 linux-x64

# macOS Apple Silicon (.tar.gz)
./packaging/build-unix-release.sh 1.0.23 osx-arm64
```

## Development Notes

OpenRA2 is an open-source C# and YAML project built on the OpenRA engine, aimed at matching the gameplay mechanics, physics, AI, and campaigns of Red Alert 2 and Yuri's Revenge. Portions of the codebase, behavioral parity analysis, and automated tests were developed with AI assistance under human direction, review, and in-game testing.

This repository does not include any original game files or assets; a legitimate copy of Command & Conquer: Red Alert 2 / Yuri's Revenge is required.

## Contributing

Bug reports are welcome via GitHub Issues. Pull requests are accepted on a limited basis (please open an issue to discuss changes first); see [CONTRIBUTING.md](CONTRIBUTING.md) for details.

## Credits & Attribution

OpenRA2 is developed and maintained by Sami Saad (S7U76), building upon the work of the OpenRA Developers and Contributors and the OpenRA/ra2 community. See [mods/ra2/CREDITS](mods/ra2/CREDITS) and [engine/AUTHORS](engine/AUTHORS) for contributors.

## License & Branding Rights

- **Source Code:** Licensed under the GNU General Public License v3.0. See [LICENSE](LICENSE) and [engine/COPYING](engine/COPYING) for details.
- **Launcher Icon & Branding (`OpenRA.RA2Launcher/Assets/openra2-icon.png`, `openra2-icon.ico`):** **Copyright © 2026 Sami Saad (S7U76) — All Rights Reserved.** These icon/branding files are excluded from the GPL v3.0 license; forks and modified distributions must replace them with their own artwork. See [BRANDING.md](BRANDING.md) for details.

Electronic Arts has not endorsed and does not support this product.
