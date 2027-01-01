<div align="center" dir="rtl">

<img src="../../OpenRA.RA2Launcher/Assets/openra2-icon.png" alt="OpenRA2 Icon" width="104" />

# OpenRA2

**مشروع مستقل ومفتوح المصدر للعبتي Command & Conquer: Red Alert 2 و Yuri's Revenge مبني على محرك OpenRA (`.NET 10`).**

[![Latest Release](https://img.shields.io/github/v/release/S7U76/OpenRA2?style=flat-square&color=c62828&label=Release)](https://github.com/S7U76/OpenRA2/releases/latest)
[![CI](https://img.shields.io/github/actions/workflow/status/S7U76/OpenRA2/ci.yml?branch=main&style=flat-square&label=CI)](https://github.com/S7U76/OpenRA2/actions/workflows/ci.yml)
[![Discord](https://img.shields.io/badge/Discord-Join%20Server-5865F2?style=flat-square&logo=discord&logoColor=white)](https://discord.gg/NNzSWsTbzq)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg?style=flat-square)](../../LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?style=flat-square)](https://dotnet.microsoft.com/download)
[![Platforms](https://img.shields.io/badge/Platforms-Windows%20%7C%20Linux%20%7C%20macOS-333333?style=flat-square)](https://github.com/S7U76/OpenRA2/releases/latest)

[![English](https://img.shields.io/badge/English-2b3137?style=flat-square)](../../README.md)
[![العربية](https://img.shields.io/badge/%D8%A7%D9%84%D8%B9%D8%B1%D8%A8%D9%8A%D8%A9-c62828?style=flat-square)](README.ar.md)
[![中文](https://img.shields.io/badge/%E4%B8%AD%E6%96%87-2b3137?style=flat-square)](README.zh-CN.md)
[![Русский](https://img.shields.io/badge/%D0%A0%D1%83%D1%81%D1%81%D0%BA%D0%B8%D0%B9-2b3137?style=flat-square)](README.ru.md)
[![Türkçe](https://img.shields.io/badge/T%C3%BCrk%C3%A7e-2b3137?style=flat-square)](README.tr.md)
[![한국어](https://img.shields.io/badge/%ED%95%9C%EA%B5%AD%EC%96%B4-2b3137?style=flat-square)](README.ko.md)
[![Français](https://img.shields.io/badge/Fran%C3%A7ais-2b3137?style=flat-square)](README.fr.md)
[![Italiano](https://img.shields.io/badge/Italiano-2b3137?style=flat-square)](README.it.md)
[![Deutsch](https://img.shields.io/badge/Deutsch-2b3137?style=flat-square)](README.de.md)
[![Español](https://img.shields.io/badge/Espa%C3%B1ol-2b3137?style=flat-square)](README.es.md)

[تحميل أحدث إصدار](https://github.com/S7U76/OpenRA2/releases/latest) · [انضم إلى Discord](https://discord.gg/NNzSWsTbzq) · [البدء السريع](#البدء-السريع) · [حالة المشروع](#حالة-المشروع) · [الإبلاغ عن خطأ](https://github.com/S7U76/OpenRA2/issues)

</div>

---

<div dir="rtl">

**OpenRA2** هو مشروع مجتمعي غير رسمي مبني على [OpenRA](https://www.openra.net/) و[OpenRA/ra2](https://github.com/OpenRA/ra2)، ويدعم كلاً من **Red Alert 2** و**Yuri's Revenge** مع نظام حركة وإيجاد مسار مخصص لـ RA2، وحملات اللعب الفردي، والذكاء الاصطناعي في Skirmish، وشاشات النتائج الكلاسيكية بعد المباراة، ولانشر Avalonia متعدد المنصات.

المشروع غير تابع أو مدعوم من فريق OpenRA أو شركة Electronic Arts.

> [!IMPORTANT]
> **سياسة Zero-EA:** يحتوي هذا المستودع على الكود المصدري والإعدادات مفتوحة المصدر فقط — **ولا يتضمن أي ملفات أو أصول أصلية تابعة لشركة Electronic Arts.** يجب أن تمتلك نسخة قانونية من *Red Alert 2* و*Yuri's Revenge* (عبر Steam أو EA App أو الأقراص الأصلية). يتم استخراج أو توليد الرسوم والأصوات والخرائط والفيديوهات محلياً على جهازك.

---

## البدء السريع

1. حمّل أحدث إصدار لنظامك من [**GitHub Releases**](https://github.com/S7U76/OpenRA2/releases/latest):
   - **Windows (x64):** `OpenRA2-Setup-<version>.exe` (يدعم الترقية المباشرة النظيفة)
   - **Linux (x64):** `OpenRA2-<version>-linux-x64.AppImage` أو الأرشيف المحمول `.tar.gz`
   - **macOS (Apple Silicon):** `OpenRA2-<version>-osx-arm64.dmg` أو `.tar.gz`
   - **macOS (Intel):** `OpenRA2-<version>-osx-x64.dmg` أو `.tar.gz`
2. استورد مجلد التثبيت الرسمي لـ Red Alert 2 و Yuri's Revenge:
   - **مثبّت Windows:** اختر مجلد اللعبة أثناء التثبيت عند الطلب.
   - **اللانشر:** افتح `RA2Launcher` واضغط **Import Game Files...**
   - **سطر الأوامر:**
     ```bash
     OpenRA.AssetGenerator --import-game "/path/to/RedAlert2"
     ```
3. شغّل **Red Alert 2** أو **Yuri's Revenge** من `RA2Launcher`.

يتم حفظ الملفات المولّدة محلياً في مجلد دعم المستخدم:
- **Windows:** `%LOCALAPPDATA%\OpenRA2`
- **Linux:** `~/.config/openra2`
- **macOS:** `~/Library/Application Support/OpenRA2`

---

## حالة المشروع

OpenRA2 قابل للعب وتحت التطوير النشط:

| القسم | الحالة | ملاحظات |
| :--- | :--- | :--- |
| **Skirmish واللعب الجماعي (RA2 & YR)** | يعمل | يشمل الحلفاء والسوفييت وفصيل يوري، والذكاء الاصطناعي، وشاشة النتائج الكلاسيكية. |
| **إيجاد المسار والحركة (RA2)** | يعمل | نظام إيجاد مسار وفيزياء حركة وتسارع مخصصة لـ RA2، مع Chronoshift وقواعد القتال الكلاسيكية. |
| **الحملات (RA2 و Boot Camp و YR)** | قابلة للعب (قيد التطوير) | تشمل حفظ تقدم فتح المهام؛ بعض المهام لا تزال قيد التحسين لإصلاح أخطاء السكربتات أو المؤثرات. |
| **الخرائط الكلاسيكية (`.mpr` / `.yrm`)** | يعمل | تحميل مباشر لخرائط RA2/YR الأصلية والمخصصة. |
| **المودات الخارجية (`.ini` / Ares / Phobos)** | محدود (قيد التطوير) | يعمل تحميل مودات `.ini` الأساسية، لكن دعم إضافات Ares/Phobos لا يزال قيد التوسعة. |
| **الحفظ/التحميل وسط المهمة** | غير متوفر بعد | يتم حفظ تقدم فتح المهام بين المهمات؛ الحفظ وسط المهمة مخطط له لاحقاً. |
| **حزم Linux و macOS** | معاينة (CI) | تُبنى تلقائياً عبر CI وتحتاج لمزيد من التجربة على الأجهزة الفعلية. |

---

## المجتمع والمساهمة

- **Discord:** انضم إلى سيرفرنا الرسمي [OpenRA2 Discord](https://discord.gg/NNzSWsTbzq) — يمكنك الإبلاغ عن أي خطأ أو طلب مساعدة التثبيت **بأي لغة** في `#bug-reports` و`#install-help`!
- **البلاغات والكود:** نرحب ببلاغات الأخطاء عبر [GitHub Issues](https://github.com/S7U76/OpenRA2/issues). راجع [CONTRIBUTING.md](../../CONTRIBUTING.md) لتفاصيل المساهمة.

## الترخيص وحقوق العلامة التجارية

- **الكود المصدري:** مرخّص بموجب **GNU GPL v3.0** ([LICENSE](../../LICENSE) و[engine/COPYING](../../engine/COPYING)).
- **أيقونة وهوية اللانشر:** حقوق النشر © 2026 **Sami Saad (S7U76)** — جميع الحقوق محفوظة ([BRANDING.md](../../BRANDING.md)).

شركة Electronic Arts لم تعتمد ولا تدعم هذا المنتج.

</div>
