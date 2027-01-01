<div align="center">

<img src="../../OpenRA.RA2Launcher/Assets/openra2-icon.png" alt="OpenRA2 Icon" width="104" />

# OpenRA2

**Ein unabhängiges Open-Source-Projekt für Command & Conquer: Alarmstufe Rot 2 & Yuris Rache auf Basis der OpenRA-Engine (.NET 10).**

[![Latest Release](https://img.shields.io/github/v/release/S7U76/OpenRA2?style=flat-square&color=c62828&label=Release)](https://github.com/S7U76/OpenRA2/releases/latest)
[![CI](https://img.shields.io/github/actions/workflow/status/S7U76/OpenRA2/ci.yml?branch=main&style=flat-square&label=CI)](https://github.com/S7U76/OpenRA2/actions/workflows/ci.yml)
[![Discord](https://img.shields.io/badge/Discord-Join%20Server-5865F2?style=flat-square&logo=discord&logoColor=white)](https://discord.gg/NNzSWsTbzq)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg?style=flat-square)](../../LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?style=flat-square)](https://dotnet.microsoft.com/download)
[![Platforms](https://img.shields.io/badge/Platforms-Windows%20%7C%20Linux%20%7C%20macOS-333333?style=flat-square)](https://github.com/S7U76/OpenRA2/releases/latest)

[![English](https://img.shields.io/badge/English-2b3137?style=flat-square)](../../README.md)
[![العربية](https://img.shields.io/badge/%D8%A7%D9%84%D8%B9%D8%B1%D8%A8%D9%8A%D8%A9-2b3137?style=flat-square)](README.ar.md)
[![中文](https://img.shields.io/badge/%E4%B8%AD%E6%96%87-2b3137?style=flat-square)](README.zh-CN.md)
[![Русский](https://img.shields.io/badge/%D0%A0%D1%83%D1%81%D1%81%D0%BA%D0%B8%D0%B9-2b3137?style=flat-square)](README.ru.md)
[![Türkçe](https://img.shields.io/badge/T%C3%BCrk%C3%A7e-2b3137?style=flat-square)](README.tr.md)
[![한국어](https://img.shields.io/badge/%ED%95%9C%EA%B5%AD%EC%96%B4-2b3137?style=flat-square)](README.ko.md)
[![Français](https://img.shields.io/badge/Fran%C3%A7ais-2b3137?style=flat-square)](README.fr.md)
[![Italiano](https://img.shields.io/badge/Italiano-2b3137?style=flat-square)](README.it.md)
[![Deutsch](https://img.shields.io/badge/Deutsch-c62828?style=flat-square)](README.de.md)
[![Español](https://img.shields.io/badge/Espa%C3%B1ol-2b3137?style=flat-square)](README.es.md)

[Neueste Version herunterladen](https://github.com/S7U76/OpenRA2/releases/latest) · [Discord beitreten](https://discord.gg/NNzSWsTbzq) · [Schnellstart](#schnellstart) · [Projektstatus](#projektstatus) · [Bug melden](https://github.com/S7U76/OpenRA2/issues)

</div>

---

OpenRA2 ist ein inoffizieller Community-Fork auf Basis von [OpenRA](https://www.openra.net/) und [OpenRA/ra2](https://github.com/OpenRA/ra2) mit **Red Alert 2** und **Yuri's Revenge**, eigenem RA2-Pathfinding und Bewegungsphysik, Einzelspieler-Kampagnen, Gefechts-KI (Skirmish), klassischen End-of-Match-Auswertungen sowie einem plattformübergreifenden Avalonia-Launcher.

Das Projekt steht in keiner Verbindung zum OpenRA-Team oder Electronic Arts.

> [!IMPORTANT]
> **Zero-EA-Richtlinie:** Dieses Repository enthält ausschließlich Open-Source-Code und Konfigurationsdateien — **keine originalen Electronic-Arts-Spieldateien oder Assets.** Du benötigst eine legale Kopie von *Red Alert 2* und *Yuri's Revenge* (Steam, EA App oder Original-CDs). Sprites, Audio, Karten und Videos werden lokal auf deinem Rechner extrahiert oder erzeugt.

---

## Schnellstart

1. Lade die neueste Version für dein Betriebssystem von [**GitHub Releases**](https://github.com/S7U76/OpenRA2/releases/latest) herunter:
   - **Windows (x64):** `OpenRA2-Setup-<version>.exe` (unterstützt saubere In-Place-Upgrades)
   - **Linux (x64):** `OpenRA2-<version>-linux-x64.AppImage` oder portables `.tar.gz`
   - **macOS (Apple Silicon):** `OpenRA2-<version>-osx-arm64.dmg` oder `.tar.gz`
   - **macOS (Intel):** `OpenRA2-<version>-osx-x64.dmg` oder `.tar.gz`
2. Importiere deinen offiziellen Installationsordner von Red Alert 2 & Yuri's Revenge:
   - **Windows-Installer:** Wähle deinen Spielordner aus, wenn du im Setup gefragt wirst.
   - **Launcher:** Öffne `RA2Launcher` und klicke auf **Import Game Files...**
   - **Kommandozeile:**
     ```bash
     OpenRA.AssetGenerator --import-game "/path/to/RedAlert2"
     ```
3. Starte **Red Alert 2** oder **Yuri's Revenge** über `RA2Launcher`.

Generierte Assets werden lokal im Benutzerverzeichnis gespeichert:
- **Windows:** `%LOCALAPPDATA%\OpenRA2`
- **Linux:** `~/.config/openra2`
- **macOS:** `~/Library/Application Support/OpenRA2`

---

## Projektstatus

| Bereich | Status | Hinweise |
| :--- | :--- | :--- |
| **Skirmish & Mehrspieler (RA2 & YR)** | Funktioniert | Enthält Alliierte, Sowjets, Yuri-Fraktion, Skirmish-KI und klassische Punkteübersicht. |
| **RA2-Pathfinding & Physik** | Funktioniert | Eigenes RA2-Pathfinding, Fahrzeug-Beschleunigungsphysik, klassische Chronosphäre und Kampfregeln. |
| **Kampagnen (RA2, Boot Camp & YR)** | Spielbar (WIP) | Fortschritt freigeschalteter Missionen wird gespeichert; einzelne Skript- und Trigger-Fehler werden fortlaufend behoben. |
| **Klassische Karten (`.mpr` / `.yrm`)** | Funktioniert | Direktes Laden originaler und benutzerdefinierter RA2/YR-Karten. |
| **Externe Mods (`.ini` / Ares / Phobos)** | Begrenzt (WIP) | Grundlegendes Laden externer `.ini`-Mods funktioniert; Ares/Phobos-Unterstützung befindet sich noch im Aufbau. |
| **Speichern / Laden in Missionen** | Noch nicht implementiert | Missionsfortschritt wird zwischen Missionen gespeichert; In-Mission-Spielstände sind geplant. |
| **Linux- & macOS-Pakete** | Vorschau (CI) | Automatisch via CI gebaut; breitere Tests auf echter Hardware sind willkommen. |

---

## Community & Mitwirken

- **Discord:** Tritt unserem offiziellen [Discord-Server](https://discord.gg/NNzSWsTbzq) bei! In `#bug-reports` und `#install-help` **kannst du gerne auf Deutsch schreiben** — wir übersetzen deine Nachricht.
- **Fehlerberichte & Code:** Fehler können auch über [GitHub Issues](https://github.com/S7U76/OpenRA2/issues) gemeldet werden. Details zu Pull Requests findest du in [CONTRIBUTING.md](../../CONTRIBUTING.md).

## Lizenz & Markenrechte

- **Quellcode:** Lizenziert unter der GNU GPL v3.0 ([LICENSE](../../LICENSE), [engine/COPYING](../../engine/COPYING)).
- **Launcher-Icon & Branding:** Copyright © 2026 **Sami Saad (S7U76)** — Alle Rechte vorbehalten ([BRANDING.md](../../BRANDING.md)).

Electronic Arts hat dieses Produkt weder unterstützt noch genehmigt.
