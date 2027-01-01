<div align="center">

<img src="../../OpenRA.RA2Launcher/Assets/openra2-icon.png" alt="OpenRA2 Icon" width="104" />

# OpenRA2

**基于 OpenRA 引擎（.NET 10）构建的独立开源《命令与征服：红色警戒 2》与《尤里的复仇》项目。**

[![Latest Release](https://img.shields.io/github/v/release/S7U76/OpenRA2?style=flat-square&color=c62828&label=Release)](https://github.com/S7U76/OpenRA2/releases/latest)
[![CI](https://img.shields.io/github/actions/workflow/status/S7U76/OpenRA2/ci.yml?branch=main&style=flat-square&label=CI)](https://github.com/S7U76/OpenRA2/actions/workflows/ci.yml)
[![Discord](https://img.shields.io/badge/Discord-Join%20Server-5865F2?style=flat-square&logo=discord&logoColor=white)](https://discord.gg/NNzSWsTbzq)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg?style=flat-square)](../../LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?style=flat-square)](https://dotnet.microsoft.com/download)
[![Platforms](https://img.shields.io/badge/Platforms-Windows%20%7C%20Linux%20%7C%20macOS-333333?style=flat-square)](https://github.com/S7U76/OpenRA2/releases/latest)

[![English](https://img.shields.io/badge/English-2b3137?style=flat-square)](../../README.md)
[![العربية](https://img.shields.io/badge/%D8%A7%D9%84%D8%B9%D8%B1%D8%A8%D9%8A%D8%A9-2b3137?style=flat-square)](README.ar.md)
[![中文](https://img.shields.io/badge/%E4%B8%AD%E6%96%87-c62828?style=flat-square)](README.zh-CN.md)
[![Русский](https://img.shields.io/badge/%D0%A0%D1%83%D1%81%D1%81%D0%BA%D0%B8%D0%B9-2b3137?style=flat-square)](README.ru.md)
[![Türkçe](https://img.shields.io/badge/T%C3%BCrk%C3%A7e-2b3137?style=flat-square)](README.tr.md)
[![한국어](https://img.shields.io/badge/%ED%95%9C%EA%B5%AD%EC%96%B4-2b3137?style=flat-square)](README.ko.md)
[![Français](https://img.shields.io/badge/Fran%C3%A7ais-2b3137?style=flat-square)](README.fr.md)
[![Italiano](https://img.shields.io/badge/Italiano-2b3137?style=flat-square)](README.it.md)
[![Deutsch](https://img.shields.io/badge/Deutsch-2b3137?style=flat-square)](README.de.md)
[![Español](https://img.shields.io/badge/Espa%C3%B1ol-2b3137?style=flat-square)](README.es.md)

[下载最新版本](https://github.com/S7U76/OpenRA2/releases/latest) · [加入 Discord](https://discord.gg/NNzSWsTbzq) · [快速开始](#快速开始) · [项目状态](#项目状态) · [反馈 Bug](https://github.com/S7U76/OpenRA2/issues)

</div>

---

OpenRA2 是一个基于 [OpenRA](https://www.openra.net/) 和 [OpenRA/ra2](https://github.com/OpenRA/ra2) 开发的非官方社区分支，完整支持**红色警戒 2**与**尤里的复仇**，包含定制的 RA2 寻路与移动物理、单人战役、遭遇战 AI、经典战后结算界面以及跨平台 Avalonia 启动器。

本项目与 OpenRA 官方团队及 Electronic Arts（EA）无隶属或背书关系。

> [!IMPORTANT]
> **Zero-EA 仓库策略：** 本仓库仅包含开源代码与配置文件——**不包含任何 Electronic Arts 原版游戏文件或素材。** 您必须拥有正版《红色警戒 2》与《尤里的复仇》（Steam、EA App 或原版光盘）。所需的图像、音频、地图与过场动画会在您的电脑上本地提取或生成。

---

## 快速开始

1. 从 [**GitHub Releases**](https://github.com/S7U76/OpenRA2/releases/latest) 下载适用于您系统的最新版本：
   - **Windows (x64)：** `OpenRA2-Setup-<version>.exe`（支持直接覆盖升级）
   - **Linux (x64)：** `OpenRA2-<version>-linux-x64.AppImage` 或便携版 `.tar.gz`
   - **macOS (Apple Silicon)：** `OpenRA2-<version>-osx-arm64.dmg` 或便携版 `.tar.gz`
   - **macOS (Intel)：** `OpenRA2-<version>-osx-x64.dmg` 或便携版 `.tar.gz`
2. 导入您的正版《红色警戒 2》和《尤里的复仇》安装目录：
   - **Windows 安装程序：** 在安装向导提示时选择游戏目录。
   - **启动器：** 打开 `RA2Launcher` 并点击 **Import Game Files...**
   - **命令行：**
     ```bash
     OpenRA.AssetGenerator --import-game "/path/to/RedAlert2"
     ```
3. 在 `RA2Launcher` 中启动 **Red Alert 2** 或 **Yuri's Revenge**。

生成的资源保存在本地用户目录中：
- **Windows：** `%LOCALAPPDATA%\OpenRA2`
- **Linux：** `~/.config/openra2`
- **macOS：** `~/Library/Application Support/OpenRA2`

---

## 项目状态

| 模块 | 状态 | 说明 |
| :--- | :--- | :--- |
| **遭遇战与多人联机（RA2 & YR）** | 可用 | 包含盟军、苏联、尤里阵营、遭遇战 AI 及经典战后结算界面。 |
| **RA2 寻路与移动物理** | 可用 | 定制 RA2 寻路、载具加减速物理、经典超时空传送与战斗规则。 |
| **单人战役（RA2、新手教程与 YR）** | 可玩（开发中） | 支持任务解锁进度保存；部分关卡脚本、触发器或视觉问题仍在持续修复。 |
| **原版与自定义地图（`.mpr` / `.yrm`）** | 可用 | 支持直接加载原版和自定义 RA2/YR 地图。 |
| **外部 Mod（`.ini` / Ares / Phobos）** | 有限支持（开发中） | 基础外部 `.ini` Mod 可加载，Ares/Phobos 扩展仍在完善中。 |
| **任务中途存档 / 读档** | 尚未实现 | 目前支持关卡间解锁进度保存，任务中途存档已列入计划。 |
| **Linux 与 macOS 安装包** | 预览版（CI 构建） | 由 CI 自动构建，欢迎更多真机测试反馈。 |

---

## 社区与反馈

- **Discord：** 欢迎加入官方 [Discord 服务器](https://discord.gg/NNzSWsTbzq)！在 `#bug-reports` 和 `#install-help` 频道中**可以直接使用中文**反馈 Bug 或寻求安装帮助，我们会为您翻译处理。
- **问题反馈与贡献：** 欢迎通过 [GitHub Issues](https://github.com/S7U76/OpenRA2/issues) 提交问题。提交 Pull Request 前请先阅读 [CONTRIBUTING.md](../../CONTRIBUTING.md)。

## 许可证与品牌权利

- **源代码：** 采用 GNU General Public License v3.0 开源许可（详见 [LICENSE](../../LICENSE) 与 [engine/COPYING](../../engine/COPYING)）。
- **启动器图标与品牌素材：** 版权所有 © 2026 **Sami Saad (S7U76)**，保留所有权利（详见 [BRANDING.md](../../BRANDING.md)）。

Electronic Arts 未认可亦不支持本产品。
