<div align="center">

<img src="../../OpenRA.RA2Launcher/Assets/openra2-icon.png" alt="OpenRA2 Icon" width="104" />

# OpenRA2

**Un progetto indipendente e open-source di Command & Conquer: Red Alert 2 e Yuri's Revenge basato sul motore OpenRA (.NET 10).**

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
[![Italiano](https://img.shields.io/badge/Italiano-c62828?style=flat-square)](README.it.md)
[![Deutsch](https://img.shields.io/badge/Deutsch-2b3137?style=flat-square)](README.de.md)
[![Español](https://img.shields.io/badge/Espa%C3%B1ol-2b3137?style=flat-square)](README.es.md)

[Scarica l'ultima versione](https://github.com/S7U76/OpenRA2/releases/latest) · [Unisciti a Discord](https://discord.gg/NNzSWsTbzq) · [Avvio rapido](#avvio-rapido) · [Stato del progetto](#stato-del-progetto) · [Segnala un bug](https://github.com/S7U76/OpenRA2/issues)

</div>

---

OpenRA2 è un fork comunitario non ufficiale basato su [OpenRA](https://www.openra.net/) e [OpenRA/ra2](https://github.com/OpenRA/ra2), che include sia **Red Alert 2** che **Yuri's Revenge**, con pathfinding e fisica di movimento dedicati a RA2, campagne single-player, IA per schermaglia (Skirmish), schermate punteggio classiche e un launcher multipiattaforma in Avalonia.

Non è affiliato né supportato dal team OpenRA o da Electronic Arts.

> [!IMPORTANT]
> **Politica Zero-EA:** Questo repository contiene esclusivamente codice open-source e file di configurazione — **non è incluso alcun file o asset originale di Electronic Arts.** Devi possedere una copia legittima di *Red Alert 2* e *Yuri's Revenge* (Steam, EA App o dischi originali). Sprite, audio, mappe e video vengono estratti o generati localmente sul tuo computer.

---

## Avvio rapido

1. Scarica l'ultima versione per il tuo sistema operativo da [**GitHub Releases**](https://github.com/S7U76/OpenRA2/releases/latest):
   - **Windows (x64):** `OpenRA2-Setup-<version>.exe` (supporta l'aggiornamento diretto)
   - **Linux (x64):** `OpenRA2-<version>-linux-x64.AppImage` o `.tar.gz` portatile
   - **macOS (Apple Silicon):** `OpenRA2-<version>-osx-arm64.dmg` o `.tar.gz`
   - **macOS (Intel):** `OpenRA2-<version>-osx-x64.dmg` o `.tar.gz`
2. Importa la cartella di installazione ufficiale di Red Alert 2 e Yuri's Revenge:
   - **Installer Windows:** seleziona la cartella del gioco quando richiesto durante l'installazione.
   - **Launcher:** apri `RA2Launcher` e clicca su **Import Game Files...**
   - **Riga di comando:**
     ```bash
     OpenRA.AssetGenerator --import-game "/path/to/RedAlert2"
     ```
3. Avvia **Red Alert 2** o **Yuri's Revenge** da `RA2Launcher`.

Gli asset generati vengono salvati localmente nella cartella di supporto utente:
- **Windows:** `%LOCALAPPDATA%\OpenRA2`
- **Linux:** `~/.config/openra2`
- **macOS:** `~/Library/Application Support/OpenRA2`

---

## Stato del progetto

| Area | Stato | Note |
| :--- | :--- | :--- |
| **Skirmish & Multigiocatore (RA2 & YR)** | Funzionante | Include Alleati, Sovietici, fazione di Yuri, IA Skirmish e schermata punteggio classica. |
| **Pathfinding & Fisica RA2** | Funzionante | Pathfinding RA2 personalizzato, fisica di accelerazione dei veicoli, Cronosfera e regole di combattimento classiche. |
| **Campagne (RA2, Boot Camp & YR)** | Giocabile (WIP) | Salvataggio progressione missioni incluso; vari bug di script e trigger vengono corretti progressivamente. |
| **Mappe classiche (`.mpr` / `.yrm`)** | Funzionante | Caricamento diretto di mappe RA2/YR originali e personalizzate. |
| **Mod esterne (`.ini` / Ares / Phobos)** | Limitato (WIP) | Il caricamento base di mod `.ini` funziona; il supporto alle estensioni Ares/Phobos è ancora in sviluppo. |
| **Salvataggio / Caricamento in missione** | Non ancora implementato | La progressione tra missioni è salvata; i salvataggi in partita sono pianificati. |
| **Pacchetti Linux & macOS** | Anteprima (CI) | Compilati automaticamente via CI e necessitano di test su hardware reale più estesi. |

---

## Community e Contributi

- **Discord:** Unisciti al nostro [server Discord](https://discord.gg/NNzSWsTbzq)! Nei canali `#bug-reports` e `#install-help` **puoi scrivere in italiano** — tradurremo noi il tuo messaggio.
- **Segnalazioni e Codice:** Puoi segnalare bug anche su [GitHub Issues](https://github.com/S7U76/OpenRA2/issues). Consulta [CONTRIBUTING.md](../../CONTRIBUTING.md) per i dettagli sui contributi.

## Licenza e Diritti sul marchio

- **Codice sorgente:** Distribuito sotto licenza GNU GPL v3.0 ([LICENSE](../../LICENSE), [engine/COPYING](../../engine/COPYING)).
- **Icona e branding del launcher:** Copyright © 2026 **Sami Saad (S7U76)** — Tutti i diritti riservati ([BRANDING.md](../../BRANDING.md)).

Electronic Arts non ha approvato e non supporta questo prodotto.
