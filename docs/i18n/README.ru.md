<div align="center">

<img src="../../OpenRA.RA2Launcher/Assets/openra2-icon.png" alt="OpenRA2 Icon" width="104" />

# OpenRA2

**Независимый open-source проект Command & Conquer: Red Alert 2 и Yuri's Revenge на базе движка OpenRA (.NET 10).**

[![Latest Release](https://img.shields.io/github/v/release/S7U76/OpenRA2?style=flat-square&color=c62828&label=Release)](https://github.com/S7U76/OpenRA2/releases/latest)
[![CI](https://img.shields.io/github/actions/workflow/status/S7U76/OpenRA2/ci.yml?branch=main&style=flat-square&label=CI)](https://github.com/S7U76/OpenRA2/actions/workflows/ci.yml)
[![Discord](https://img.shields.io/badge/Discord-Join%20Server-5865F2?style=flat-square&logo=discord&logoColor=white)](https://discord.gg/NNzSWsTbzq)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg?style=flat-square)](../../LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?style=flat-square)](https://dotnet.microsoft.com/download)
[![Platforms](https://img.shields.io/badge/Platforms-Windows%20%7C%20Linux%20%7C%20macOS-333333?style=flat-square)](https://github.com/S7U76/OpenRA2/releases/latest)

[![English](https://img.shields.io/badge/English-2b3137?style=flat-square)](../../README.md)
[![العربية](https://img.shields.io/badge/%D8%A7%D9%84%D8%B9%D8%B1%D8%A8%D9%8A%D8%A9-2b3137?style=flat-square)](README.ar.md)
[![中文](https://img.shields.io/badge/%E4%B8%AD%E6%96%87-2b3137?style=flat-square)](README.zh-CN.md)
[![Русский](https://img.shields.io/badge/%D0%A0%D1%83%D1%81%D1%81%D0%BA%D0%B8%D0%B9-c62828?style=flat-square)](README.ru.md)
[![Türkçe](https://img.shields.io/badge/T%C3%BCrk%C3%A7e-2b3137?style=flat-square)](README.tr.md)
[![한국어](https://img.shields.io/badge/%ED%95%9C%EA%B5%AD%EC%96%B4-2b3137?style=flat-square)](README.ko.md)
[![Français](https://img.shields.io/badge/Fran%C3%A7ais-2b3137?style=flat-square)](README.fr.md)
[![Italiano](https://img.shields.io/badge/Italiano-2b3137?style=flat-square)](README.it.md)
[![Deutsch](https://img.shields.io/badge/Deutsch-2b3137?style=flat-square)](README.de.md)
[![Español](https://img.shields.io/badge/Espa%C3%B1ol-2b3137?style=flat-square)](README.es.md)

[Скачать последний релиз](https://github.com/S7U76/OpenRA2/releases/latest) · [Discord-сервер](https://discord.gg/NNzSWsTbzq) · [Быстрый старт](#быстрый-старт) · [Статус проекта](#статус-проекта) · [Сообщить об ошибке](https://github.com/S7U76/OpenRA2/issues)

</div>

---

OpenRA2 — это неофициальный форк сообщества на базе [OpenRA](https://www.openra.net/) и [OpenRA/ra2](https://github.com/OpenRA/ra2), включающий **Red Alert 2** и **Yuri's Revenge**, собственный поиск пути и физику движения RA2, одиночные кампании, ИИ для сражений (Skirmish), классический экран статистики после матча и кроссплатформенный лаунчер на Avalonia.

Проект не связан с командой OpenRA или Electronic Arts и не поддерживается ими.

> [!IMPORTANT]
> **Политика Zero-EA:** Этот репозиторий содержит только открытый исходный код и конфигурации — **оригинальные файлы и ресурсы Electronic Arts не включены.** Вам необходима лицензионная копия *Red Alert 2* и *Yuri's Revenge* (Steam, EA App или оригинальные диски). Спрайты, звук, карты и видео извлекаются или генерируются локально на вашем компьютере.

---

## Быстрый старт

1. Скачайте последний релиз для вашей ОС в [**GitHub Releases**](https://github.com/S7U76/OpenRA2/releases/latest):
   - **Windows (x64):** `OpenRA2-Setup-<version>.exe` (поддерживает чистое обновление поверх установленной версии)
   - **Linux (x64):** `OpenRA2-<version>-linux-x64.AppImage` или портативный `.tar.gz`
   - **macOS (Apple Silicon):** `OpenRA2-<version>-osx-arm64.dmg` или `.tar.gz`
   - **macOS (Intel):** `OpenRA2-<version>-osx-x64.dmg` или `.tar.gz`
2. Импортируйте папку с официальной установкой Red Alert 2 и Yuri's Revenge:
   - **Установщик Windows:** выберите папку игры во время установки.
   - **Лаунчер:** откройте `RA2Launcher` и нажмите **Import Game Files...**
   - **Командная строка:**
     ```bash
     OpenRA.AssetGenerator --import-game "/path/to/RedAlert2"
     ```
3. Запустите **Red Alert 2** или **Yuri's Revenge** из `RA2Launcher`.

Сгенерированные ресурсы хранятся локально в каталоге поддержки пользователя:
- **Windows:** `%LOCALAPPDATA%\OpenRA2`
- **Linux:** `~/.config/openra2`
- **macOS:** `~/Library/Application Support/OpenRA2`

---

## Статус проекта

| Область | Статус | Примечания |
| :--- | :--- | :--- |
| **Сражение (Skirmish) и мультиплеер (RA2 & YR)** | Работает | Альянс, СССР, фракция Юрия, ИИ и классический экран счёта после матча. |
| **Поиск пути и физика RA2** | Работает | Кастомный поиск пути RA2, физика разгона/движения техники, классический Хроносдвиг и боевые правила. |
| **Кампании (RA2, Boot Camp и YR)** | Играбельно (в разработке) | Сохранение прогресса открытия миссий работает; отдельные баги скриптов и триггеров исправляются постепенно. |
| **Классические карты (`.mpr` / `.yrm`)** | Работает | Прямая загрузка оригинальных и пользовательских карт RA2/YR. |
| **Внешние моды (`.ini` / Ares / Phobos)** | Ограниченно (в разработке) | Базовая загрузка `.ini`-модов работает, поддержка расширений Ares/Phobos в процессе. |
| **Сохранение / загрузка внутри миссии** | Пока не реализовано | Сохраняется прогресс между миссиями; сохранения внутри миссий запланированы. |
| **Сборки Linux и macOS** | Превью (CI) | Собираются автоматически через CI и требуют дополнительного тестирования на реальном железе. |

---

## Сообщество и вклад

- **Discord:** Присоединяйтесь к нашему [Discord-серверу](https://discord.gg/NNzSWsTbzq)! В каналах `#bug-reports` и `#install-help` **можно писать на русском языке** — мы сами переведём ваше сообщение.
- **Баг-репорты и код:** Сообщайте об ошибках в [GitHub Issues](https://github.com/S7U76/OpenRA2/issues). Подробности о Pull Request — в [CONTRIBUTING.md](../../CONTRIBUTING.md).

## Лицензия и права на бренд

- **Исходный код:** Распространяется по лицензии GNU GPL v3.0 ([LICENSE](../../LICENSE), [engine/COPYING](../../engine/COPYING)).
- **Иконка и брендинг лаунчера:** Copyright © 2026 **Sami Saad (S7U76)** — Все права защищены ([BRANDING.md](../../BRANDING.md)).

Electronic Arts не одобряет и не поддерживает этот продукт.
