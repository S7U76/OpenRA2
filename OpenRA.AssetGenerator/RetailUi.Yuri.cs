#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System.Buffers.Binary;
using OpenRA.FileFormats;
using OpenRA.Graphics;
using OpenRA.Mods.Cnc.FileSystem;

static partial class RetailUi
{
    static void BuildYrBattleControls(MixLoader.MixFile localMd, MixLoader.MixFile local, string outputPath)
    {
        var atlas = new Canvas(128, 128);
        var mdArrows = new[] { (0, "uparrowr.pcx"), (20, "uparrowp.pcx"), (40, "dnarrowr.pcx"), (60, "dnarrowp.pcx") };
        foreach (var (x, name) in mdArrows)
            atlas.Blit(DecodePcx(ReadBytes(localMd, name), maskMagenta: true), x, 0);
        atlas.Blit(DecodePcx(ReadBytes(local, "guparrowr.pcx"), maskMagenta: true), 80, 0);
        atlas.Blit(DecodePcx(ReadBytes(local, "gdnarrowr.pcx"), maskMagenta: true), 100, 0);
        var grips = new[] { (24, "sbgript.pcx"), (26, "sbgripm.pcx"), (56, "sbgripb.pcx") };
        foreach (var (y, name) in grips)
            atlas.Blit(DecodePcx(ReadBytes(localMd, name), maskMagenta: true), 0, y);

        atlas.DrawRectOutline(24, 24, 3, 3, 166, 183, 198, 255);
        atlas.SetPixel(25, 25, 0, 0, 0, 0);
        atlas.FillRect(28, 24, 3, 3, 255, 0, 0, 255);
        atlas.SavePng(outputPath);
    }

    static void BuildYrSkirmishMain(
        Canvas yrBg, Canvas sdtpPreview, Canvas sdbtm, Canvas sdbtnbkgd, Canvas bottomTrim,
        byte[] sdmpbtnBytes, byte[] shellPal,
        Canvas btnNormal, Canvas btnPressed, Canvas btnDisabled, MixLoader.MixFile local, MixLoader.MixFile localMd, byte[] fontBytes, string outputPath)
    {
        var atlas = new Canvas(1024, 1024);
        atlas.FillRect(0, 0, 800, 600, 0, 0, 0, 255);
        atlas.Blit(yrBg, 0, 0);
        atlas.Blit(bottomTrim, 0, 568, 0, 0, Math.Min(632, bottomTrim.Width), Math.Min(32, bottomTrim.Height));

        atlas.FillRect(632, 0, 168, 600, 0, 0, 0, 255);
        atlas.Blit(sdtpPreview, 632, 0, 0, 0, 168, 157, alphaBlend: true);
        DrawGameFontCentered(atlas, fontBytes, "Skirmish Game", 716, 2, 255, 255, 0);

        atlas.Blit(sdbtnbkgd, 632, 157, alphaBlend: true);
        atlas.Blit(sdbtnbkgd, 632, 199, alphaBlend: true);
        atlas.Blit(DecodeShp(sdmpbtnBytes, shellPal, 0, true), 644, 157, alphaBlend: true);

        for (var row = 0; row < 8; ++row)
            atlas.Blit(sdbtnbkgd, 632, 241 + row * 42, alphaBlend: true);
        atlas.Blit(sdbtm, 632, 577, 0, 0, 168, 23, alphaBlend: true);

        var skButtons = new[] { (0, 652, "Start Game"), (1, 694, "Customize Battle"), (7, 736, "Back") };
        foreach (var (slot, y, label) in skButtons)
        {
            var normalTile = MakeMenuButtonTile(sdbtnbkgd, btnNormal, fontBytes, label, 255, 255, 0);
            var pressedTile = MakeMenuButtonTile(sdbtnbkgd, btnPressed, fontBytes, "", 255, 255, 0);
            var disabledTile = MakeMenuButtonTile(sdbtnbkgd, btnDisabled, fontBytes, label, 180, 0, 0);

            atlas.Blit(normalTile, 632, 241 + slot * 42);
            atlas.Blit(normalTile, 0, y);
            atlas.Blit(pressedTile, 336, y);
            atlas.Blit(disabledTile, 504, y);
        }

        atlas.Blit(DecodePcx(ReadBytes(localMd, "dnarrowr.pcx"), maskMagenta: true), 2, 600);
        atlas.Blit(DecodePcx(ReadBytes(localMd, "dnarrowp.pcx"), maskMagenta: true), 22, 600);

        var checkedBox = DecodePcx(ReadBytes(localMd, "cce_i.pcx"), maskMagenta: true);
        var uncheckedBox = DecodePcx(ReadBytes(localMd, "cue_i.pcx"), maskMagenta: true);
        atlas.Blit(checkedBox, 40, 600);
        atlas.Blit(uncheckedBox, 60, 600);
        atlas.Blit(checkedBox.CloneDimmed(0.55f), 80, 600);
        atlas.Blit(uncheckedBox.CloneDimmed(0.55f), 100, 600);

        // Silver metallic borders matching YR lobby theme
        atlas.DrawRectOutline(124, 600, 3, 3, 166, 183, 198, 255);
        atlas.SetPixel(125, 601, 0, 0, 0, 0);
        atlas.DrawRectOutline(128, 600, 3, 3, 120, 134, 148, 255);
        atlas.SetPixel(129, 601, 0, 0, 0, 0);

        // Retail Yuri's Revenge silver metallic slider thumb (localmd.mix -> trakgrip.pcx, 12x22) at (132, 601)
        atlas.Blit(DecodePcx(ReadBytes(localMd, "trakgrip.pcx"), maskMagenta: true), 132, 601);

        // Yuri's Revenge silver-framed dark crimson value box at (146, 600, 52x26), matching localmd.mix cue_i/cce_i
        byte[] bevelR = { 24, 33, 49, 66, 82, 90 };
        for (var vy = 0; vy < 26; ++vy)
        {
            for (var vx = 0; vx < 52; ++vx)
            {
                if (vy == 0 || vy == 25 || vx == 0 || vx == 51)
                {
                    atlas.SetPixel(146 + vx, 600 + vy, 166, 183, 198, 255);
                    continue;
                }
                var dist = Math.Min(Math.Min(vx - 1, 50 - vx), Math.Min(vy - 1, 24 - vy));
                var r = bevelR[Math.Min(dist, bevelR.Length - 1)];
                atlas.SetPixel(146 + vx, 600 + vy, r, 0, 0, 255);
            }
        }

        var flagFiles = new[] { "usai.pcx", "geri.pcx", "gbri.pcx", "frai.pcx", "japi.pcx", "lati.pcx", "djbi.pcx", "arbi.pcx", "rusi.pcx", "rani.pcx" };
        for (var i = 0; i < flagFiles.Length; ++i)
            atlas.Blit(DecodePcx(ReadBytes(local, flagFiles[i]), maskMagenta: true), i * 48, 626);
        atlas.Blit(DecodePcx(ReadBytes(localMd, "yrii.pcx"), maskMagenta: true), 10 * 48, 626);

        for (var i = 0; i < 7; ++i)
        {
            var cx = (i % 4) * 156;
            var cy = i < 4 ? 780 : 864;
            atlas.Blit(DecodeShp(sdmpbtnBytes, shellPal, i, true), cx, cy);
        }

        atlas.SavePng(outputPath);
    }

    static byte[] RemapSovietSidebarPaletteToYuri(byte[] sovietPal)
    {
        var pal = new byte[sovietPal.Length];
        for (var i = 0; i + 2 < sovietPal.Length; i += 3)
        {
            var r = sovietPal[i];
            var g = sovietPal[i + 1];
            var b = sovietPal[i + 2];
            if (r > g + 6 && r > b + 6 && g <= 26)
            {
                // Shift crimson accents to Yuri purple/violet
                pal[i] = (byte)Math.Clamp((int)(r * 0.62f + b * 0.15f), 0, 63);
                pal[i + 1] = (byte)Math.Clamp((int)(g * 0.45f), 0, 63);
                pal[i + 2] = (byte)Math.Clamp((int)(r * 0.88f + b * 0.12f), 0, 63);
            }
            else if (r > 28 && g > 20 && b < 22)
            {
                // Keep golden highlights warm gold
                pal[i] = r;
                pal[i + 1] = (byte)Math.Clamp((int)(g * 0.96f), 0, 63);
                pal[i + 2] = (byte)Math.Clamp((int)(b * 0.80f), 0, 63);
            }
            else
            {
                pal[i] = r;
                pal[i + 1] = g;
                pal[i + 2] = b;
            }
        }
        return pal;
    }

    static void BuildYuriIngameAndSidebar(
        MixLoader.MixFile side2, MixLoader.MixFile sideYuri, MixLoader.MixFile localMd,
        string ingamePath, string sidebarPath, string tabsPath)
    {
        var yuriPal = RemapSovietSidebarPaletteToYuri(ReadBytes(side2, "sidebar.pal"));
        var uibkgdPal = ReadBytes(sideYuri, "uibkgdy.pal");
        var dialogYPal = ReadBytes(localMd, "dialogy.pal");
        var radarYPal = ReadBytes(sideYuri, "radaryuri.pal");

        // 1. In-game Yuri UI atlas (2048x1024)
        var ingame = new Canvas(2048, 1024);
        ingame.Blit(DecodeShp(ReadBytes(sideYuri, "bkgdlgy.shp"), uibkgdPal, 0, true), 0, 0);
        ingame.Blit(DecodeShp(ReadBytes(sideYuri, "bkgdmdy.shp"), uibkgdPal, 0, true), 1024, 0);
        ingame.Blit(DecodeShp(ReadBytes(sideYuri, "bkgdsmy.shp"), uibkgdPal, 0, true), 1024, 568);
        ingame.Blit(DecodeShp(ReadBytes(localMd, "pudlgbgy.shp"), dialogYPal, 0, true), 1500, 568);

        var optBytes = ReadBytes(side2, "optbtn.shp");
        var diploBytes = ReadBytes(side2, "diplobtn.shp");
        for (var state = 0; state < 2; ++state)
        {
            ingame.Blit(DecodeShp(optBytes, yuriPal, state, true), state * 72, 736);
            ingame.Blit(DecodeShp(diploBytes, yuriPal, state, true), 144 + state * 72, 736);
        }

        var sideBtnBytes = ReadBytes(side2, "sidebttn.shp");
        for (var state = 0; state < 3; ++state)
        {
            var img = DecodeShp(sideBtnBytes, yuriPal, state, true);
            ingame.Blit(img, state * 125, 760);
            ingame.Blit(img, state * 25, 800, 0, 0, 12, 25);
            ingame.Blit(img, state * 25 + 12, 800, 62, 0, 1, 25);
            ingame.Blit(img, state * 25 + 13, 800, 113, 0, 12, 25);
        }

        ingame.Blit(DecodeShp(ReadBytes(side2, "side2b.shp"), yuriPal, 0, true), 400, 736);
        ingame.Blit(DecodeShp(ReadBytes(side2, "side3.shp"), yuriPal, 0, true), 568, 736);
        ingame.Blit(DecodeShp(ReadBytes(side2, "addon.shp"), yuriPal, 0, true), 736, 736);
        ingame.SavePng(ingamePath);

        // 2. Yuri sidebar (512x512) & production tabs (512x256)
        var sidebar = new Canvas(512, 512);
        var tabs = new Canvas(512, 256);

        sidebar.Blit(DecodeShp(ReadBytes(side2, "credits.shp"), yuriPal, 0, true), 0, 0);
        sidebar.Blit(DecodeShp(ReadBytes(side2, "top.shp"), yuriPal, 0, true), 0, 16);
        sidebar.Blit(DecodeShp(ReadBytes(side2, "radar.shp"), yuriPal, 0, true), 0, 48);
        sidebar.FillRect(12, 48, 142, 110, 0, 0, 0, 255);
        sidebar.Blit(DecodeShp(ReadBytes(side2, "side1.shp"), yuriPal, 0, true), 0, 158);
        sidebar.Blit(DecodeShp(ReadBytes(side2, "side2.shp"), yuriPal, 0, true), 0, 227);
        sidebar.Blit(DecodeShp(ReadBytes(side2, "side3.shp"), yuriPal, 0, true), 0, 277);
        sidebar.Blit(DecodeShp(ReadBytes(side2, "addon.shp"), yuriPal, 0, true), 0, 303);
        sidebar.Blit(DecodeShp(ReadBytes(sideYuri, "radary.shp"), radarYPal, 0, true), 0, 366);

        // Yuri shares Soviet 52x32 repair/sell geometry at screen X=33,85 inside the 65/64px slots (dx=13,1).
        var repair = ReadBytes(side2, "repair.shp");
        var sell = ReadBytes(side2, "sell.shp");
        sidebar.Blit(DecodeShp(repair, yuriPal, 0, true), 172 + 13, 124);
        sidebar.Blit(DecodeShp(repair, yuriPal, 1, true), 242 + 13, 124);
        sidebar.Blit(DecodeShp(sell, yuriPal, 0, true), 172 + 1, 158);
        sidebar.Blit(DecodeShp(sell, yuriPal, 1, true), 242 + 1, 158);

        var rup = ReadBytes(side2, "r-up.shp");
        var rdn = ReadBytes(side2, "r-dn.shp");
        for (var f = 0; f < 3; ++f)
        {
            sidebar.Blit(DecodeShp(rup, yuriPal, f, true), 172 + f * 48, 192);
            sidebar.Blit(DecodeShp(rdn, yuriPal, f, true), 172 + f * 48, 221);
        }

        sidebar.Blit(DecodeShp(diploBytes, yuriPal, 0, true), 172, 300);
        sidebar.Blit(DecodeShp(diploBytes, yuriPal, 1, true), 250, 300);
        sidebar.Blit(DecodeShp(optBytes, yuriPal, 0, true), 172, 325);
        sidebar.Blit(DecodeShp(optBytes, yuriPal, 1, true), 250, 325);

        var cmdButtons = new[] { "button00.shp", "button01.shp", "button03.shp", "button04.shp", "button06.shp", "button09.shp" };
        for (var b = 0; b < cmdButtons.Length; ++b)
        {
            var btnBytes = ReadBytes(side2, cmdButtons[b]);
            sidebar.Blit(DecodeShp(btnBytes, yuriPal, 0, true), 172 + b * 54, 350);
            sidebar.Blit(DecodeShp(btnBytes, yuriPal, 1, true), 172 + b * 54, 384);
        }
        var btn6 = ReadBytes(side2, "button07.shp");
        var btn6Normal = DecodeShp(btn6, yuriPal, 0, true);
        sidebar.Blit(btn6Normal, 380, 420);
        sidebar.Blit(DecodeShp(btn6, yuriPal, 1, true), 434, 420);
        sidebar.Blit(btn6Normal.CloneDimmed(0.55f), 380, 454);

        var lspacer = DecodeShp(ReadBytes(side2, "lspacer.shp"), yuriPal, 0, true);
        sidebar.Blit(lspacer, 172, 418, 0, 0, 32, 32);
        var lendcap = ReadBytes(side2, "lendcap.shp");
        sidebar.Blit(DecodeShp(lendcap, yuriPal, 0, true), 206, 418);
        sidebar.Blit(DecodeShp(lendcap, yuriPal, 1, true), 236, 418);
        sidebar.Blit(DecodeShp(lendcap, yuriPal, 2, true), 266, 418);
        sidebar.Blit(DecodeShp(ReadBytes(side2, "rendcap.shp"), yuriPal, 0, true), 296, 418);
        sidebar.Blit(DecodeShp(ReadBytes(side2, "bttnbkgd.shp"), yuriPal, 0, true), 326, 418);

        // Yuri shares Soviet 32x28 contiguous tab geometry at screen X=20,52,84,116 inside widget slots (20,34),(52,32),(84,32),(113,35).
        var tabOffsets = new[] { 0, 0, 0, 3 };
        for (var t = 0; t < 4; ++t)
        {
            var dx = tabOffsets[t];
            var tabBytes = ReadBytes(side2, $"tab0{t}.shp");
            for (var f = 0; f < 4; ++f)
            {
                var tx = 172 + f * 36;
                var ty = t * 30;
                tabs.Blit(DecodeShp(tabBytes, yuriPal, f, true), tx + dx, ty, alphaBlend: true);
            }
        }

        sidebar.SavePng(sidebarPath);
        tabs.SavePng(tabsPath);
    }

    static void BuildYrSkirmish(
        Canvas mpyscrnl, Canvas mnscrnl, Canvas sdtpPreview, Canvas sdbtm, Canvas sdbtnbkgd,
        Canvas bottomTrim, byte[] sdmpbtnBytes, byte[] shellPal, byte[] fontBytes, string outputPath, string versionCaption)
    {
        var left = new Canvas(632, 568);
        left.Blit(mpyscrnl, 0, 0);
        left.Blit(mnscrnl, 8, 8, 8, 8, 616, 552);

        var bg = new Canvas(1024, 1024);
        bg.FillRect(0, 0, 800, 600, 0, 0, 0, 255);
        bg.Blit(left, 0, 0);
        bg.Blit(bottomTrim, 0, 568, 0, 0, Math.Min(632, bottomTrim.Width), Math.Min(32, bottomTrim.Height));

        bg.FillRect(632, 0, 168, 600, 0, 0, 0, 255);
        bg.Blit(sdtpPreview, 632, 0, 0, 0, 168, 157, alphaBlend: true);
        DrawGameFontCentered(bg, fontBytes, "Skirmish Game", 716, 2, 255, 255, 0);
        bg.Blit(sdbtnbkgd, 632, 157, alphaBlend: true);
        bg.Blit(sdbtnbkgd, 632, 199, alphaBlend: true);
        bg.Blit(DecodeShp(sdmpbtnBytes, shellPal, 0, true), 644, 157, alphaBlend: true);
        DrawGameFontCentered(bg, fontBytes, "Battle", 716, 162, 255, 255, 0);
        for (var row = 0; row < 8; ++row)
            bg.Blit(sdbtnbkgd, 632, 241 + row * 42, alphaBlend: true);
        bg.Blit(sdbtm, 632, 577, 0, 0, 168, 23, alphaBlend: true);
        DrawGameFontCentered(bg, fontBytes, versionCaption, 717, 584, 255, 255, 0);
        bg.SavePng(outputPath);
    }

    static void BuildYrControls(MixLoader.MixFile local, string outputPath)
    {
        var atlas = new Canvas(128, 128);
        atlas.DrawRectOutline(0, 0, 3, 3, 166, 183, 198, 255);
        atlas.SetPixel(1, 1, 0, 0, 0, 0);
        atlas.FillRect(4, 0, 3, 3, 22, 15, 34, 248);
        atlas.DrawRectOutline(4, 0, 3, 3, 166, 183, 198, 255);
        atlas.FillRect(8, 0, 3, 3, 102, 12, 15, 255);
        atlas.DrawRectOutline(8, 0, 3, 3, 235, 235, 235, 255);

        atlas.Blit(DecodePcx(ReadBytes(local, "dnarrowr.pcx"), maskMagenta: true), 16, 0, 0, 0, 17, 22);
        atlas.Blit(DecodePcx(ReadBytes(local, "cce_i.pcx"), maskMagenta: true), 36, 0);
        atlas.Blit(DecodePcx(ReadBytes(local, "cue_i.pcx"), maskMagenta: true), 56, 0);
        atlas.FillRect(80, 0, 5, 22, 186, 196, 208, 255);
        atlas.DrawRectOutline(80, 0, 5, 22, 235, 240, 248, 255);
        atlas.SavePng(outputPath);
    }
}
