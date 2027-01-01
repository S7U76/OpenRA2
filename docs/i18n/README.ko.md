<div align="center">

<img src="../../OpenRA.RA2Launcher/Assets/openra2-icon.png" alt="OpenRA2 Icon" width="104" />

# OpenRA2

**OpenRA 엔진(.NET 10)을 기반으로 구축된 독립 오픈소스 Command & Conquer: Red Alert 2 및 Yuri's Revenge 프로젝트입니다.**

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
[![한국어](https://img.shields.io/badge/%ED%95%9C%EA%B5%AD%EC%96%B4-c62828?style=flat-square)](README.ko.md)
[![Français](https://img.shields.io/badge/Fran%C3%A7ais-2b3137?style=flat-square)](README.fr.md)
[![Italiano](https://img.shields.io/badge/Italiano-2b3137?style=flat-square)](README.it.md)
[![Deutsch](https://img.shields.io/badge/Deutsch-2b3137?style=flat-square)](README.de.md)
[![Español](https://img.shields.io/badge/Espa%C3%B1ol-2b3137?style=flat-square)](README.es.md)

[최신 버전 다운로드](https://github.com/S7U76/OpenRA2/releases/latest) · [Discord 참여](https://discord.gg/NNzSWsTbzq) · [빠른 시작](#빠른-시작) · [프로젝트 현황](#프로젝트-현황) · [버그 제보](https://github.com/S7U76/OpenRA2/issues)

</div>

---

OpenRA2는 [OpenRA](https://www.openra.net/)와 [OpenRA/ra2](https://github.com/OpenRA/ra2)를 기반으로 한 비공식 커뮤니티 포크로, **레드 얼럿 2**와 **유리의 복수**를 모두 지원하며 RA2 전용 길찾기 및 이동 물리, 싱글 플레이어 캠페인, 스커미시 AI, 클래식 경기 결과 화면, 크로스 플랫폼 Avalonia 런처를 제공합니다.

본 프로젝트는 OpenRA 팀 또는 Electronic Arts와 제휴하거나 공식적으로 승인받은 프로젝트가 아닙니다.

> [!IMPORTANT]
> **Zero-EA 저장소 정책:** 이 저장소에는 오픈소스 코드와 설정 파일만 포함되어 있으며 **Electronic Arts의 원본 게임 파일이나 에셋은 전혀 포함되어 있지 않습니다.** 정품 *Red Alert 2* 및 *Yuri's Revenge*(Steam, EA App 또는 원본 디스크)를 보유하고 있어야 합니다. 필요한 스프라이트, 오디오, 맵, 영상은 사용자의 PC에서 로컬로 추출되거나 생성됩니다.

---

## 빠른 시작

1. [**GitHub Releases**](https://github.com/S7U76/OpenRA2/releases/latest)에서 운영체제에 맞는 최신 버전을 다운로드하세요:
   - **Windows (x64):** `OpenRA2-Setup-<version>.exe` (기존 설치 위 깔끔한 업그레이드 지원)
   - **Linux (x64):** `OpenRA2-<version>-linux-x64.AppImage` 또는 포터블 `.tar.gz`
   - **macOS (Apple Silicon):** `OpenRA2-<version>-osx-arm64.dmg` 또는 `.tar.gz`
   - **macOS (Intel):** `OpenRA2-<version>-osx-x64.dmg` 또는 `.tar.gz`
2. 정품 Red Alert 2 및 Yuri's Revenge 설치 폴더를 가져옵니다:
   - **Windows 설치 프로그램:** 설치 중 안내에 따라 게임 폴더를 선택하세요.
   - **런처:** `RA2Launcher`를 열고 **Import Game Files...**를 클릭하세요.
   - **명령줄:**
     ```bash
     OpenRA.AssetGenerator --import-game "/path/to/RedAlert2"
     ```
3. `RA2Launcher`에서 **Red Alert 2** 또는 **Yuri's Revenge**를 실행하세요.

생성된 에셋은 로컬 사용자 지원 디렉터리에 저장됩니다:
- **Windows:** `%LOCALAPPDATA%\OpenRA2`
- **Linux:** `~/.config/openra2`
- **macOS:** `~/Library/Application Support/OpenRA2`

---

## 프로젝트 현황

| 영역 | 상태 | 비고 |
| :--- | :--- | :--- |
| **스커미시 & 멀티플레이어 (RA2 & YR)** | 정상 작동 | 연합군, 소련군, 유리 진영, 스커미시 AI 및 클래식 경기 결과 화면 포함. |
| **RA2 길찾기 & 이동 물리** | 정상 작동 | 커스텀 RA2 길찾기, 차량 가감속 물리, 클래식 크로노시프트 및 전투 규칙 지원. |
| **캠페인 (RA2, 훈련소 & YR)** | 플레이 가능 (개발 중) | 미션 해금 진행도 저장 포함; 일부 미션의 스크립트·트리거·시각적 버그를 순차 수정 중. |
| **클래식 맵 (`.mpr` / `.yrm`)** | 정상 작동 | 원본 및 커스텀 RA2/YR 맵 직접 로드. |
| **외부 모드 (`.ini` / Ares / Phobos)** | 제한적 (개발 중) | 기본 `.ini` 모드 로드 지원, Ares/Phobos 확장은 계속 개발 중. |
| **미션 도중 저장 / 불러오기** | 미구현 | 미션 간 해금 진행도는 저장되며, 미션 도중 저장 기능은 추후 예정입니다. |
| **Linux & macOS 패키지** | 프리뷰 (CI 빌드) | CI에서 자동 빌드되며 더 많은 실기기 테스트가 필요합니다. |

---

## 커뮤니티 및 기여

- **Discord:** 공식 [Discord 서버](https://discord.gg/NNzSWsTbzq)에 참여하세요! `#bug-reports` 및 `#install-help` 채널에서는 **한국어로 편하게 작성**하셔도 됩니다 — 저희가 직접 번역하여 확인합니다.
- **버그 제보 및 코드 기여:** [GitHub Issues](https://github.com/S7U76/OpenRA2/issues)에서도 제보할 수 있습니다. Pull Request 안내는 [CONTRIBUTING.md](../../CONTRIBUTING.md)를 참고하세요.

## 라이선스 및 브랜드 권리

- **소스 코드:** GNU GPL v3.0 라이선스 적용 ([LICENSE](../../LICENSE), [engine/COPYING](../../engine/COPYING)).
- **런처 아이콘 및 브랜딩:** Copyright © 2026 **Sami Saad (S7U76)** — All Rights Reserved ([BRANDING.md](../../BRANDING.md)).

Electronic Arts는 본 제품을 승인하거나 지원하지 않습니다.
