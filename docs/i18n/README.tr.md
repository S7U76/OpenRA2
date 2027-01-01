<div align="center">

<img src="../../OpenRA.RA2Launcher/Assets/openra2-icon.png" alt="OpenRA2 Icon" width="104" />

# OpenRA2

**OpenRA motoru (.NET 10) üzerine kurulu, bağımsız ve açık kaynaklı Command & Conquer: Red Alert 2 ve Yuri's Revenge projesi.**

[![Latest Release](https://img.shields.io/github/v/release/S7U76/OpenRA2?style=flat-square&color=c62828&label=Release)](https://github.com/S7U76/OpenRA2/releases/latest)
[![CI](https://img.shields.io/github/actions/workflow/status/S7U76/OpenRA2/ci.yml?branch=main&style=flat-square&label=CI)](https://github.com/S7U76/OpenRA2/actions/workflows/ci.yml)
[![Discord](https://img.shields.io/badge/Discord-Join%20Server-5865F2?style=flat-square&logo=discord&logoColor=white)](https://discord.gg/NNzSWsTbzq)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg?style=flat-square)](../../LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?style=flat-square)](https://dotnet.microsoft.com/download)
[![Platforms](https://img.shields.io/badge/Platforms-Windows%20%7C%20Linux%20%7C%20macOS-333333?style=flat-square)](https://github.com/S7U76/OpenRA2/releases/latest)

[English](../../README.md) · [العربية](README.ar.md) · [中文](README.zh-CN.md) · [Русский](README.ru.md) · **Türkçe** · [한국어](README.ko.md) · [Français](README.fr.md) · [Italiano](README.it.md) · [Deutsch](README.de.md) · [Español](README.es.md)

[Son Sürümü İndir](https://github.com/S7U76/OpenRA2/releases/latest) · [Discord'a Katıl](https://discord.gg/NNzSWsTbzq) · [Hızlı Başlangıç](#hızlı-başlangıç) · [Proje Durumu](#proje-durumu) · [Hata Bildir](https://github.com/S7U76/OpenRA2/issues)

</div>

---

OpenRA2; [OpenRA](https://www.openra.net/) ve [OpenRA/ra2](https://github.com/OpenRA/ra2) üzerine inşa edilmiş, hem **Red Alert 2** hem de **Yuri's Revenge** içeren, özel RA2 yol bulma ve hareket fiziğine, tek oyunculu hikâye görevlerine (Campaign), Skirmish yapay zekâsına, klasik maç sonu skor ekranına ve çok platformlu Avalonia başlatıcısına sahip resmi olmayan bir topluluk projesidir.

OpenRA ekibi veya Electronic Arts ile resmi bir bağlantısı yoktur.

> [!IMPORTANT]
> **Zero-EA Deposu Politikası:** Bu depo yalnızca açık kaynaklı kod ve yapılandırma dosyalarını içerir — **hiçbir orijinal Electronic Arts oyun dosyası veya varlığı dahil edilmemiştir.** *Red Alert 2* ve *Yuri's Revenge*'in yasal bir kopyasına (Steam, EA App veya orijinal diskler) sahip olmanız gerekir. Gerekli grafikler, sesler, haritalar ve videolar kendi bilgisayarınızda yerel olarak çıkarılır veya oluşturulur.

---

## Hızlı Başlangıç

1. İşletim sisteminize uygun en son sürümü [**GitHub Releases**](https://github.com/S7U76/OpenRA2/releases/latest) sayfasından indirin:
   - **Windows (x64):** `OpenRA2-Setup-<version>.exe` (temiz yerinde yükseltme destekler)
   - **Linux (x64):** `OpenRA2-<version>-linux-x64.AppImage` veya taşınabilir `.tar.gz`
   - **macOS (Apple Silicon):** `OpenRA2-<version>-osx-arm64.dmg` veya `.tar.gz`
   - **macOS (Intel):** `OpenRA2-<version>-osx-x64.dmg` veya `.tar.gz`
2. Resmi Red Alert 2 ve Yuri's Revenge kurulum klasörünüzü içe aktarın:
   - **Windows Kurulumu:** Kurulum sırasında sorulduğunda oyun klasörünüzü seçin.
   - **Başlatıcı (Launcher):** `RA2Launcher`'ı açın ve **Import Game Files...** düğmesine tıklayın.
   - **Komut Satırı:**
     ```bash
     OpenRA.AssetGenerator --import-game "/path/to/RedAlert2"
     ```
3. `RA2Launcher` üzerinden **Red Alert 2** veya **Yuri's Revenge**'i başlatın.

Oluşturulan dosyalar kullanıcı destek klasöründe yerel olarak saklanır:
- **Windows:** `%LOCALAPPDATA%\OpenRA2`
- **Linux:** `~/.config/openra2`
- **macOS:** `~/Library/Application Support/OpenRA2`

---

## Proje Durumu

| Alan | Durum | Notlar |
| :--- | :--- | :--- |
| **Skirmish ve Çok Oyunculu (RA2 & YR)** | Çalışıyor | Müttefikler, Sovyetler, Yuri grubu, Skirmish YZ ve klasik maç sonu skor ekranı dahil. |
| **RA2 Yol Bulma ve Hareket Fiziği** | Çalışıyor | Özel RA2 yol bulma, araç hızlanma/sürüş fiziği, klasik Chronoshift ve savaş kuralları. |
| **Senaryolar (RA2, Boot Camp ve YR)** | Oynanabilir (Geliştirme Aşamasında) | Görev ilerleme kaydı çalışır; bazı görevlerdeki betik ve görsel hatalar aşamalı olarak düzeltilmektedir. |
| **Klasik Haritalar (`.mpr` / `.yrm`)** | Çalışıyor | Orijinal ve özel RA2/YR haritalarını doğrudan yükler. |
| **Harici Modlar (`.ini` / Ares / Phobos)** | Sınırlı (Geliştirme Aşamasında) | Temel `.ini` modları yüklenir; Ares/Phobos uzantı desteği geliştirilmektedir. |
| **Görev İçi Kaydet / Yükle** | Henüz Eklenmedi | Görevler arası ilerleme kaydedilir; görev içi kayıt sistemi planlanmaktadır. |
| **Linux ve macOS Paketleri** | Önizleme (CI) | CI ile otomatik derlenir ve daha fazla gerçek donanım testine ihtiyaç duyar. |

---

## Topluluk ve Katkı

- **Discord:** Resmi [Discord sunucumuza](https://discord.gg/NNzSWsTbzq) katılın! `#bug-reports` ve `#install-help` kanallarında **doğrudan Türkçe yazabilirsiniz** — mesajınızı biz çevirip yardımcı oluyoruz.
- **Hata Bildirimi:** [GitHub Issues](https://github.com/S7U76/OpenRA2/issues) üzerinden de hata bildirebilirsiniz. Katkı kuralları için [CONTRIBUTING.md](../../CONTRIBUTING.md) dosyasına bakın.

## Lisans ve Marka Hakları

- **Kaynak Kodu:** GNU GPL v3.0 lisansı altındadır ([LICENSE](../../LICENSE), [engine/COPYING](../../engine/COPYING)).
- **Başlatıcı Simgesi ve Marka Varlıkları:** Telif Hakkı © 2026 **Sami Saad (S7U76)** — Tüm Hakları Saklıdır ([BRANDING.md](../../BRANDING.md)).

Electronic Arts bu ürünü onaylamamış ve desteklememektedir.
