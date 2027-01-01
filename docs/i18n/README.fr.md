<div align="center">

<img src="../../OpenRA.RA2Launcher/Assets/openra2-icon.png" alt="OpenRA2 Icon" width="104" />

# OpenRA2

**Un projet indépendant et open-source de Command & Conquer: Red Alert 2 et Yuri's Revenge basé sur le moteur OpenRA (.NET 10).**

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
[![Français](https://img.shields.io/badge/Fran%C3%A7ais-c62828?style=flat-square)](README.fr.md)
[![Italiano](https://img.shields.io/badge/Italiano-2b3137?style=flat-square)](README.it.md)
[![Deutsch](https://img.shields.io/badge/Deutsch-2b3137?style=flat-square)](README.de.md)
[![Español](https://img.shields.io/badge/Espa%C3%B1ol-2b3137?style=flat-square)](README.es.md)

[Télécharger la dernière version](https://github.com/S7U76/OpenRA2/releases/latest) · [Rejoindre Discord](https://discord.gg/NNzSWsTbzq) · [Démarrage rapide](#démarrage-rapide) · [État du projet](#état-du-projet) · [Signaler un bug](https://github.com/S7U76/OpenRA2/issues)

</div>

---

OpenRA2 est un fork communautaire non officiel construit sur [OpenRA](https://www.openra.net/) et [OpenRA/ra2](https://github.com/OpenRA/ra2), incluant **Alerte Rouge 2** et **La Revanche de Yuri**, un pathfinding et une physique de déplacement fidèles à RA2, des campagnes solo, une IA d'escarmouche, les écrans de score classiques de fin de partie et un lanceur Avalonia multiplateforme.

Ce projet n'est ni affilié ni approuvé par l'équipe OpenRA ou Electronic Arts.

> [!IMPORTANT]
> **Politique Zero-EA :** Ce dépôt contient uniquement du code open-source et des fichiers de configuration — **aucun fichier ou asset original d'Electronic Arts n'est inclus.** Vous devez posséder une copie légale de *Red Alert 2* et *Yuri's Revenge* (Steam, EA App ou disques originaux). Les sprites, sons, cartes et vidéos sont extraits ou générés localement sur votre machine.

---

## Démarrage rapide

1. Téléchargez la dernière version pour votre système depuis [**GitHub Releases**](https://github.com/S7U76/OpenRA2/releases/latest) :
   - **Windows (x64) :** `OpenRA2-Setup-<version>.exe` (prend en charge la mise à jour propre)
   - **Linux (x64) :** `OpenRA2-<version>-linux-x64.AppImage` ou `.tar.gz` portable
   - **macOS (Apple Silicon) :** `OpenRA2-<version>-osx-arm64.dmg` ou `.tar.gz`
   - **macOS (Intel) :** `OpenRA2-<version>-osx-x64.dmg` ou `.tar.gz`
2. Importez votre dossier d'installation officiel de Red Alert 2 et Yuri's Revenge :
   - **Installateur Windows :** sélectionnez le dossier du jeu lorsqu'on vous le demande.
   - **Lanceur :** ouvrez `RA2Launcher` et cliquez sur **Import Game Files...**
   - **Ligne de commande :**
     ```bash
     OpenRA.AssetGenerator --import-game "/path/to/RedAlert2"
     ```
3. Lancez **Red Alert 2** ou **Yuri's Revenge** depuis `RA2Launcher`.

Les fichiers générés sont stockés localement dans votre dossier utilisateur :
- **Windows :** `%LOCALAPPDATA%\OpenRA2`
- **Linux :** `~/.config/openra2`
- **macOS :** `~/Library/Application Support/OpenRA2`

---

## État du projet

| Domaine | Statut | Notes |
| :--- | :--- | :--- |
| **Escarmouche & Multijoueur (RA2 & YR)** | Fonctionnel | Inclut Alliés, Soviétiques, faction de Yuri, IA d'escarmouche et écran de score classique. |
| **Pathfinding & Physique RA2** | Fonctionnel | Pathfinding RA2 personnalisé, physique d'accélération des véhicules, Chronosphère et règles de combat classiques. |
| **Campagnes (RA2, Boot Camp & YR)** | Jouable (WIP) | Progression de déblocage des missions sauvegardée ; certains bugs de scripts et déclencheurs sont corrigés progressivement. |
| **Cartes classiques (`.mpr` / `.yrm`)** | Fonctionnel | Chargement direct des cartes RA2/YR officielles et personnalisées. |
| **Mods externes (`.ini` / Ares / Phobos)** | Limité (WIP) | Le chargement de base des mods `.ini` fonctionne ; le support d'Ares/Phobos est encore en cours. |
| **Sauvegarde / Chargement en mission** | Pas encore implémenté | La progression entre missions est sauvegardée ; les sauvegardes en cours de mission sont prévues. |
| **Paquets Linux & macOS** | Aperçu (CI) | Compilés automatiquement par CI, nécessitent davantage de tests sur matériel réel. |

---

## Communauté & Contribution

- **Discord :** Rejoignez notre [serveur Discord](https://discord.gg/NNzSWsTbzq) ! Dans `#bug-reports` et `#install-help`, **vous pouvez écrire en français** — nous traduirons votre message.
- **Bugs & Code :** Les signalements sont également bienvenus sur [GitHub Issues](https://github.com/S7U76/OpenRA2/issues). Consultez [CONTRIBUTING.md](../../CONTRIBUTING.md) pour les contributions.

## Licence & Droits de marque

- **Code source :** Sous licence GNU GPL v3.0 ([LICENSE](../../LICENSE), [engine/COPYING](../../engine/COPYING)).
- **Icône et branding du lanceur :** Copyright © 2026 **Sami Saad (S7U76)** — Tous droits réservés ([BRANDING.md](../../BRANDING.md)).

Electronic Arts n'a pas approuvé et ne prend pas en charge ce produit.
