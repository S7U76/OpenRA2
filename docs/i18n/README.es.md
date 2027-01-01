<div align="center">

<img src="../../OpenRA.RA2Launcher/Assets/openra2-icon.png" alt="OpenRA2 Icon" width="104" />

# OpenRA2

**Un proyecto independiente y de código abierto de Command & Conquer: Red Alert 2 y Yuri's Revenge construido sobre el motor OpenRA (.NET 10).**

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
[![Deutsch](https://img.shields.io/badge/Deutsch-2b3137?style=flat-square)](README.de.md)
[![Español](https://img.shields.io/badge/Espa%C3%B1ol-c62828?style=flat-square)](README.es.md)

[Descargar última versión](https://github.com/S7U76/OpenRA2/releases/latest) · [Unirse a Discord](https://discord.gg/NNzSWsTbzq) · [Inicio rápido](#inicio-rápido) · [Estado del proyecto](#estado-del-proyecto) · [Reportar un error](https://github.com/S7U76/OpenRA2/issues)

</div>

---

OpenRA2 es un fork comunitario no oficial basado en [OpenRA](https://www.openra.net/) y [OpenRA/ra2](https://github.com/OpenRA/ra2), que incluye **Red Alert 2** y **Yuri's Revenge**, búsqueda de rutas y física de movimiento personalizadas para RA2, campañas para un jugador, IA de escaramuza (Skirmish), pantallas clásicas de puntuación al final de la partida y un lanzador multiplataforma en Avalonia.

No está afiliado ni respaldado por el equipo de OpenRA ni por Electronic Arts.

> [!IMPORTANT]
> **Política Zero-EA:** Este repositorio contiene únicamente código de código abierto y archivos de configuración — **no se incluye ningún archivo ni recurso original de Electronic Arts.** Debes poseer una copia legítima de *Red Alert 2* y *Yuri's Revenge* (Steam, EA App o discos originales). Los sprites, sonidos, mapas y vídeos se extraen o generan localmente en tu equipo.

---

## Inicio rápido

1. Descarga la última versión para tu sistema operativo desde [**GitHub Releases**](https://github.com/S7U76/OpenRA2/releases/latest):
   - **Windows (x64):** `OpenRA2-Setup-<version>.exe` (admite actualizaciones limpias sobre instalaciones previas)
   - **Linux (x64):** `OpenRA2-<version>-linux-x64.AppImage` o `.tar.gz` portátil
   - **macOS (Apple Silicon):** `OpenRA2-<version>-osx-arm64.dmg` o `.tar.gz`
   - **macOS (Intel):** `OpenRA2-<version>-osx-x64.dmg` o `.tar.gz`
2. Importa tu carpeta de instalación oficial de Red Alert 2 y Yuri's Revenge:
   - **Instalador de Windows:** selecciona tu carpeta del juego cuando se te solicite durante la instalación.
   - **Lanzador:** abre `RA2Launcher` y haz clic en **Import Game Files...**
   - **Línea de comandos:**
     ```bash
     OpenRA.AssetGenerator --import-game "/path/to/RedAlert2"
     ```
3. Inicia **Red Alert 2** o **Yuri's Revenge** desde `RA2Launcher`.

Los recursos generados se guardan localmente en tu directorio de soporte de usuario:
- **Windows:** `%LOCALAPPDATA%\OpenRA2`
- **Linux:** `~/.config/openra2`
- **macOS:** `~/Library/Application Support/OpenRA2`

---

## Estado del proyecto

| Área | Estado | Notas |
| :--- | :--- | :--- |
| **Escaramuza y Multijugador (RA2 & YR)** | Funcional | Incluye Aliados, Soviéticos, facción de Yuri, IA de escaramuza y pantalla clásica de puntuación. |
| **Pathfinding y Física de RA2** | Funcional | Búsqueda de rutas RA2 personalizada, física de aceleración de vehículos, Cronoesfera y reglas de combate clásicas. |
| **Campañas (RA2, Boot Camp y YR)** | Jugable (WIP) | Incluye guardado del progreso de misiones desbloqueadas; algunos errores de scripts y disparadores siguen corrigiéndose. |
| **Mapas clásicos (`.mpr` / `.yrm`)** | Funcional | Carga directa de mapas RA2/YR originales y personalizados. |
| **Mods externos (`.ini` / Ares / Phobos)** | Limitado (WIP) | La carga básica de mods `.ini` funciona; el soporte para extensiones de Ares/Phobos sigue en desarrollo. |
| **Guardar / Cargar durante misiones** | Pendiente | El progreso entre misiones se guarda; los guardados en mitad de misión están planificados. |
| **Paquetes de Linux y macOS** | Vista previa (CI) | Compilados automáticamente mediante CI; requieren más pruebas en hardware real. |

---

## Comunidad y Contribuciones

- **Discord:** ¡Únete a nuestro [servidor oficial de Discord](https://discord.gg/NNzSWsTbzq)! En `#bug-reports` e `#install-help` **puedes escribir directamente en español** — nosotros lo traducimos.
- **Reportes y Código:** También puedes reportar fallos en [GitHub Issues](https://github.com/S7U76/OpenRA2/issues). Consulta [CONTRIBUTING.md](../../CONTRIBUTING.md) para contribuir.

## Licencia y Derechos de marca

- **Código fuente:** Bajo licencia GNU GPL v3.0 ([LICENSE](../../LICENSE), [engine/COPYING](../../engine/COPYING)).
- **Icono y marca del lanzador:** Copyright © 2026 **Sami Saad (S7U76)** — Todos los derechos reservados ([BRANDING.md](../../BRANDING.md)).

Electronic Arts no respalda ni ofrece soporte para este producto.
