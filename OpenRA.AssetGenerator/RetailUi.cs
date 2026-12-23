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
    public static void Generate(string gameDir, string outputDir)
    {
        var uiDir = Path.Combine(outputDir, "uibits");
        Directory.CreateDirectory(uiDir);

        using var ra2 = OpenMix(gameDir, "ra2.mix", new[] { "neutral.mix", "cache.mix", "local.mix", "sidec01.mix", "sidec02.mix" });
        using var neutral = OpenChild(ra2, "neutral.mix", new[]
        {
            "sdbtnanm.shp", "sdwrntmp.shp", "sdtp.shp", "sdbtm.shp", "sdbtnbkgd.shp", "sdwrnanm.shp",
            "sdbtnanm.pal", "mnscrnl.shp", "lwscrnl.shp", "bkgdmd.pcx", "sdmpbtn.shp"
        });
        using var cache = OpenChild(ra2, "cache.mix", new[] { "shell.pal", "shell2.pal" });
        using var local = OpenChild(ra2, "local.mix", new[]
        {
            "game.fnt", "dialog.pal", "mainbttn.pal", "pudlgbga.shp", "pudlgbgs.shp", "pudlgbgn.shp", "mnbttn.shp",
            "uparrowr.pcx", "uparrowp.pcx", "dnarrowr.pcx", "dnarrowp.pcx", "guparrowr.pcx", "gdnarrowr.pcx",
            "sbgript.pcx", "sbgripm.pcx", "sbgripb.pcx", "shellbttnon.pcx", "leftbar.pcx",
            "cce_i.pcx", "cue_i.pcx",
            "usai.pcx", "geri.pcx", "gbri.pcx", "frai.pcx", "japi.pcx", "lati.pcx", "djbi.pcx", "arbi.pcx", "rusi.pcx", "rani.pcx"
        });
        using var side1 = OpenChild(ra2, "sidec01.mix", SideMembers());
        using var side2 = OpenChild(ra2, "sidec02.mix", SideMembers());
        using var ra2md = OpenMix(gameDir, "ra2md.mix", new[] { "localmd.mix", "ntrlmd.mix", "sidec02md.mix" });
        using var localMd = OpenChild(ra2md, "localmd.mix", new[]
        {
            "mpyscrnl.shp", "mpyscrn.pal", "pudlgbgy.shp", "dialogy.pal", "mnbttn.shp", "yrii.pcx",
            "uparrowr.pcx", "uparrowp.pcx", "dnarrowr.pcx", "dnarrowp.pcx",
            "sbgript.pcx", "sbgripm.pcx", "sbgripb.pcx", "trakgrip.pcx", "cce_i.pcx", "cue_i.pcx"
        });
        using var ntrlMd = OpenChild(ra2md, "ntrlmd.mix", new[] { "mnscrnlcoopgamesetup.shp", "mnscrnlcoopgamesetup.pal" });
        using var sideYuri = OpenChild(ra2md, "sidec02md.mix", new[] { "bkgdlgy.shp", "bkgdmdy.shp", "bkgdsmy.shp", "radary.shp", "radaryuri.pal", "uibkgdy.pal" });
        using var expandMd = OpenMix(gameDir, "expandmd01.mix", new[] { "pudlgbgn.shp", "dialogn.pal" });

        var shellPal = ReadBytes(cache, "shell.pal");
        var shell2Pal = ReadBytes(cache, "shell2.pal");
        var btnAnPal = ReadBytes(neutral, "sdbtnanm.pal");
        var dialogPal = ReadBytes(local, "dialog.pal");
        var mainBtnPal = ReadBytes(local, "mainbttn.pal");
        var fontBytes = ReadBytes(local, "game.fnt");

        // 1 & 2. Menu transition and warning atlases (118 SHP frames)
        BuildTransitionsAndWarning(neutral, shellPal, shell2Pal, btnAnPal, uiDir);

        // 3 & 4. In-game faction UI atlases (Allies + Soviets)
        BuildIngameFactionAtlas(side1, local, dialogPal, "pudlgbga.shp", Path.Combine(uiDir, "ra2-ingame-allies.png"));
        BuildIngameFactionAtlas(side2, local, dialogPal, "pudlgbgs.shp", Path.Combine(uiDir, "ra2-ingame-soviets.png"));

        // 5. Exit dialog atlas (pudlgbgn.shp + mnbttn.shp 3 states)
        BuildExitDialog(local, dialogPal, mainBtnPal, Path.Combine(uiDir, "ra2-exit-dialog.png"));

        // 6. Battle controls atlas (arrows + scrollbar grips + frame)
        BuildBattleControls(local, Path.Combine(uiDir, "ra2-battle-controls.png"));

        // 7, 8, 9. Main menu shell, buttons, and menu panel
        // sdtp[0] = complete Main Menu header (warning display + ribbed metal casing)
        // sdtp[1] = complete Skirmish / Customize Battle map-preview header
        var sdtpBytes = ReadBytes(neutral, "sdtp.shp");
        var sdtpMain = DecodeShp(sdtpBytes, shellPal, 0, true);
        var sdtpPreview = DecodeShp(sdtpBytes, shellPal, 1, true);
        var sdbtm = DecodeShp(ReadBytes(neutral, "sdbtm.shp"), shellPal, 0, true);
        var sdbtnbkgd = DecodeShp(ReadBytes(neutral, "sdbtnbkgd.shp"), shell2Pal, 0, true);
        var btnAnBytes = ReadBytes(neutral, "sdbtnanm.shp");
        var btnShutter = DecodeShp(btnAnBytes, btnAnPal, 0, true).CloneRgb565();
        var btnDisabled = DecodeShp(btnAnBytes, btnAnPal, 1, true).CloneRgb565();
        var btnNormal = DecodeShp(btnAnBytes, btnAnPal, 2, true).CloneRgb565();
        var btnHover = DecodeShp(btnAnBytes, btnAnPal, 3, true).CloneRgb565();
        var btnPressed = DecodeShp(btnAnBytes, btnAnPal, 4, true).CloneRgb565();
        var bottomTrim = DecodeShp(ReadBytes(neutral, "lwscrnl.shp"), shellPal, 0, false);

        BuildMainMenuAndPanel(sdtpMain, sdbtm, sdbtnbkgd, btnNormal, btnHover, btnPressed, btnDisabled, btnShutter, bottomTrim, fontBytes, uiDir,
            Path.Combine(outputDir, "yr", "uibits"));

        // 10. Customize Battle screen
        var mnscrnl = DecodeShp(ReadBytes(neutral, "mnscrnl.shp"), shellPal, 0, false);
        SaveCroppedLauncherBackground(mnscrnl, Path.Combine(uiDir, "launcher-ra2-bg.png"));
        BuildCustomizeBattle(mnscrnl, sdtpPreview, sdbtm, sdbtnbkgd, bottomTrim, Path.Combine(uiDir, "ra2-customize-battle.png"));

        // 11. RA2 Skirmish screen + transparent flags + checkboxes + buttons + 7 sdmpbtn map cards
        var sdmpbtnBytes = ReadBytes(neutral, "sdmpbtn.shp");
        BuildRa2Skirmish(mnscrnl, sdtpPreview, sdbtm, sdbtnbkgd, bottomTrim, sdmpbtnBytes, shellPal,
            btnNormal, btnPressed, btnDisabled, local, fontBytes, Path.Combine(uiDir, "ra2-skirmish.png"));

        // 12 & 13. Yuri's Revenge skirmish + silver controls
        var mpyscrnl = DecodeShp(ReadBytes(localMd, "mpyscrnl.shp"), ReadBytes(localMd, "mpyscrn.pal"), 0, false);
        BuildYrSkirmish(mpyscrnl, mnscrnl, sdtpPreview, sdbtm, sdbtnbkgd, bottomTrim, sdmpbtnBytes, shellPal, fontBytes, Path.Combine(uiDir, "yr-skirmish.png"), "Version 1.006");
        BuildYrControls(local, Path.Combine(uiDir, "yr-controls.png"));

        // 14 & 15. Production tabs + full sidebar (Allies + Soviets)
        BuildSidebarAndTabs(side1, side2, Path.Combine(uiDir, "sidebar-ra2.png"), Path.Combine(uiDir, "ra2-production-tabs.png"));

        // 16 & 17. Real BG + Real UI
        BuildRealBgAndUi(neutral, local, Path.Combine(uiDir, "ra2-real-bg.png"), Path.Combine(uiDir, "ra2-real-ui.png"));

        // 18. Yuri's Revenge UI atlases (yr/uibits)
        var yrUiDir = Path.Combine(outputDir, "yr", "uibits");
        Directory.CreateDirectory(yrUiDir);
        var yrBg = DecodeShp(ReadBytes(ntrlMd, "mnscrnlcoopgamesetup.shp"), ReadBytes(ntrlMd, "mnscrnlcoopgamesetup.pal"), 0, false);
        SaveCroppedLauncherBackground(yrBg, Path.Combine(yrUiDir, "launcher-yr-bg.png"));
        BuildExitDialog(expandMd, ReadBytes(expandMd, "dialogn.pal"), mainBtnPal, Path.Combine(yrUiDir, "ra2-exit-dialog.png"), localMd);
        BuildCustomizeBattle(yrBg, sdtpPreview, sdbtm, sdbtnbkgd, bottomTrim, Path.Combine(yrUiDir, "ra2-customize-battle.png"));
        BuildYrBattleControls(localMd, local, Path.Combine(yrUiDir, "ra2-battle-controls.png"));
        BuildYrSkirmishMain(yrBg, sdtpPreview, sdbtm, sdbtnbkgd, bottomTrim, sdmpbtnBytes, shellPal,
            btnNormal, btnPressed, btnDisabled, local, localMd, fontBytes, Path.Combine(yrUiDir, "ra2-skirmish.png"));
        BuildYrSkirmish(yrBg, yrBg, sdtpPreview, sdbtm, sdbtnbkgd, bottomTrim, sdmpbtnBytes, shellPal, fontBytes, Path.Combine(yrUiDir, "yr-skirmish.png"), "Version 1.001");
        BuildYuriIngameAndSidebar(side2, sideYuri, localMd,
            Path.Combine(yrUiDir, "ra2-ingame-yuri.png"),
            Path.Combine(yrUiDir, "sidebar-yuri.png"),
            Path.Combine(yrUiDir, "ra2-production-tabs-yuri.png"));

        Console.WriteLine("[UI] Generated all RA2 and YR EA-derived UI atlases from retail MIX files.");
    }

    static void SaveCroppedLauncherBackground(Canvas src, string outputPath)
    {
        // Strip the 10px silver metallic dialog bevel around retail 632x568 menu backdrops.
        const int inset = 10;
        if (src.Width <= inset * 2 || src.Height <= inset * 2)
        {
            src.SavePng(outputPath);
            return;
        }

        var cropped = new Canvas(src.Width - inset * 2, src.Height - inset * 2);
        cropped.Blit(src, 0, 0, inset, inset, cropped.Width, cropped.Height);
        cropped.SavePng(outputPath);
    }

    static string[] SideMembers() => new[]
    {
        "sidebar.pal", "uibkgd.pal",
        "bkgdlg.shp", "bkgdmd.shp", "bkgdsm.shp",
        "optbtn.shp", "diplobtn.shp", "sidebttn.shp",
        "top.shp", "credits.shp", "side1.shp", "side2.shp", "side2b.shp", "side3.shp", "addon.shp", "radar.shp",
        "repair.shp", "sell.shp", "r-up.shp", "r-dn.shp", "radar01.shp", "radar02.shp",
        "bttnbkgd.shp", "lendcap.shp", "rendcap.shp", "lspacer.shp",
        "button00.shp", "button01.shp", "button03.shp", "button04.shp", "button06.shp", "button07.shp", "button09.shp",
        "tab00.shp", "tab01.shp", "tab02.shp", "tab03.shp"
    };

    static void BuildTransitionsAndWarning(MixLoader.MixFile neutral, byte[] shellPal, byte[] shell2Pal, byte[] btnAnPal, string uiDir)
    {
        var transition = new Canvas(1024, 512);
        var warning = new Canvas(1024, 1024);

        PackShpGrid(neutral, "sdbtnanm.shp", btnAnPal, 17, i => (i % 6 * 156, i / 6 * 42), true, transition, shiftOnly: true);
        PackShpGrid(neutral, "sdwrntmp.shp", shellPal, 6, i => (i * 168, 126), true, transition, shiftOnly: true);
        PackShpGrid(neutral, "sdtp.shp", shellPal, 2, i => (i * 168, 303), true, transition, shiftOnly: true);
        PackShpGrid(neutral, "sdbtm.shp", shellPal, 1, _ => (336, 303), true, transition, shiftOnly: true);
        PackShpGrid(neutral, "sdbtnbkgd.shp", shell2Pal, 1, _ => (504, 303), true, transition, shiftOnly: true);
        PackShpGrid(neutral, "sdwrnanm.shp", shell2Pal, 91, i => (i % 10 * 92, i / 10 * 53), false, warning, shiftOnly: true);

        transition.SavePng(Path.Combine(uiDir, "ra2-menu-transitions.png"));
        warning.SavePng(Path.Combine(uiDir, "ra2-menu-warning.png"));
    }

    static void PackShpGrid(MixLoader.MixFile mix, string name, byte[] pal, int frames, Func<int, (int X, int Y)> place, bool transparentZero, Canvas atlas, bool shiftOnly)
    {
        var data = ReadBytes(mix, name);
        for (var i = 0; i < frames; ++i)
        {
            var frame = DecodeShp(data, pal, i, transparentZero, shiftOnly);
            var (x, y) = place(i);
            atlas.Blit(frame, x, y);
        }
    }

    static void BuildIngameFactionAtlas(MixLoader.MixFile side, MixLoader.MixFile local, byte[] dialogPal, string pudlg, string outputPath)
    {
        var palette = ReadBytes(side, "sidebar.pal");
        var uibkgdPal = ReadBytes(side, "uibkgd.pal");
        var atlas = new Canvas(2048, 1024);

        atlas.Blit(DecodeShp(ReadBytes(side, "bkgdlg.shp"), uibkgdPal, 0, true), 0, 0);
        atlas.Blit(DecodeShp(ReadBytes(side, "bkgdmd.shp"), uibkgdPal, 0, true), 1024, 0);
        atlas.Blit(DecodeShp(ReadBytes(side, "bkgdsm.shp"), uibkgdPal, 0, true), 1024, 568);
        atlas.Blit(DecodeShp(ReadBytes(local, pudlg), dialogPal, 0, true), 1500, 568);

        var optBytes = ReadBytes(side, "optbtn.shp");
        var diploBytes = ReadBytes(side, "diplobtn.shp");
        for (var state = 0; state < 2; ++state)
        {
            atlas.Blit(DecodeShp(optBytes, palette, state, true), state * 72, 736);
            atlas.Blit(DecodeShp(diploBytes, palette, state, true), 144 + state * 72, 736);
        }

        var sideBtnBytes = ReadBytes(side, "sidebttn.shp");
        for (var state = 0; state < 3; ++state)
        {
            var img = DecodeShp(sideBtnBytes, palette, state, true);
            atlas.Blit(img, state * 125, 760);
            atlas.Blit(img, state * 25, 800, 0, 0, 12, 25);
            atlas.Blit(img, state * 25 + 12, 800, 62, 0, 1, 25);
            atlas.Blit(img, state * 25 + 13, 800, 113, 0, 12, 25);
        }

        atlas.Blit(DecodeShp(ReadBytes(side, "side2b.shp"), palette, 0, true), 400, 736);
        atlas.Blit(DecodeShp(ReadBytes(side, "side3.shp"), palette, 0, true), 568, 736);
        atlas.Blit(DecodeShp(ReadBytes(side, "addon.shp"), palette, 0, true), 736, 736);
        atlas.SavePng(outputPath);
    }

    static void BuildExitDialog(MixLoader.MixFile bgMix, byte[] dialogPal, byte[] mainBtnPal, string outputPath, MixLoader.MixFile? btnMix = null)
    {
        var atlas = new Canvas(512, 512);
        atlas.Blit(DecodeShp(ReadBytes(bgMix, "pudlgbgn.shp"), dialogPal, 0, true), 0, 0);
        var btnBytes = ReadBytes(btnMix ?? bgMix, "mnbttn.shp");
        for (var state = 0; state < 3; ++state)
            atlas.Blit(DecodeShp(btnBytes, mainBtnPal, state, true), state * 126, 326);
        atlas.SavePng(outputPath);
    }

    static void BuildBattleControls(MixLoader.MixFile local, string outputPath)
    {
        var atlas = new Canvas(128, 128);
        var arrows = new[] { (0, "uparrowr.pcx"), (20, "uparrowp.pcx"), (40, "dnarrowr.pcx"), (60, "dnarrowp.pcx"), (80, "guparrowr.pcx"), (100, "gdnarrowr.pcx") };
        foreach (var (x, name) in arrows)
            atlas.Blit(DecodePcx(ReadBytes(local, name), maskMagenta: true), x, 0);
        var grips = new[] { (24, "sbgript.pcx"), (26, "sbgripm.pcx"), (56, "sbgripb.pcx") };
        foreach (var (y, name) in grips)
            atlas.Blit(DecodePcx(ReadBytes(local, name), maskMagenta: true), 0, y);

        atlas.DrawRectOutline(24, 24, 3, 3, 132, 0, 0, 255);
        atlas.SetPixel(25, 25, 0, 0, 0, 0);
        atlas.FillRect(28, 24, 3, 3, 255, 0, 0, 255);
        atlas.SavePng(outputPath);
    }

    static void ComposeSidebarColumn(Canvas dst, int x, Canvas sdtp, Canvas sdbtnbkgd, Canvas sdbtm)
    {
        dst.FillRect(x, 0, 168, 600, 0, 0, 0, 255);
        dst.Blit(sdtp, x, 0, alphaBlend: true);
        for (var row = 0; row < 9; ++row)
            dst.Blit(sdbtnbkgd, x, 199 + row * 42, alphaBlend: true);
        dst.Blit(sdbtm, x, 577, 0, 0, 168, 23, alphaBlend: true);
    }

    static void BuildMainMenuAndPanel(
        Canvas sdtpMain, Canvas sdbtm, Canvas sdbtnbkgd,
        Canvas btnNormal, Canvas btnHover, Canvas btnPressed, Canvas btnDisabled, Canvas btnShutter,
        Canvas bottomTrim, byte[] fontBytes, string uiDir, string yrUiDir)
    {
        var bg = new Canvas(1024, 1024);
        bg.FillRect(0, 0, 632, 600, 0, 0, 0, 255);
        bg.Blit(bottomTrim, 0, 568, 0, 0, Math.Min(632, bottomTrim.Width), Math.Min(32, bottomTrim.Height));
        ComposeSidebarColumn(bg, 632, sdtpMain, sdbtnbkgd, sdbtm);
        DrawGameFontCentered(bg, fontBytes, "Main Menu", 716, 8, 255, 255, 0);
        // The version caption (y=584) is drawn at the end so RA2 and YR atlases share every other pixel.

        // Movies & Credits blank sidebar at (800, 0)
        ComposeSidebarColumn(bg, 800, sdtpMain, sdbtnbkgd, sdbtm);
        DrawGameFontCentered(bg, fontBytes, "Movies & Credits", 884, 8, 255, 255, 0);

        // Options header at (0, 600) and bottom trim at (168, 600)
        bg.Blit(sdtpMain, 0, 600, 0, 0, 168, 36);
        DrawGameFontCentered(bg, fontBytes, "Options", 84, 608, 255, 255, 0);
        bg.Blit(bottomTrim, 168, 600, 0, 0, Math.Min(632, bottomTrim.Width), Math.Min(32, bottomTrim.Height));

        var labels = new[]
        {
            (0, "Single Player"),
            (1, "Internet"),
            (2, "Network"),
            (3, "Movies & Credits"),
            (4, "Options"),
            (8, "Exit Game"),
        };

        var buttons = new Canvas(512, 512);
        for (var row = 0; row < labels.Length; ++row)
        {
            var (slot, caption) = labels[row];
            var normalTile = MakeMenuButtonTile(sdbtnbkgd, btnNormal, fontBytes, caption, 255, 255, 0);
            var pressedTile = MakeMenuButtonTile(sdbtnbkgd, btnPressed, fontBytes, caption, 255, 255, 0);

            bg.Blit(normalTile, 632, 199 + slot * 42);
            buttons.Blit(normalTile, 0, row * 42);
            buttons.Blit(normalTile, 168, row * 42);
            buttons.Blit(pressedTile, 336, row * 42);
        }

        // Blank retail button row at y=252 and shutter/hover at y=294
        buttons.Blit(MakeMenuButtonTile(sdbtnbkgd, btnNormal, fontBytes, "", 255, 255, 0), 0, 252);
        buttons.Blit(MakeMenuButtonTile(sdbtnbkgd, btnNormal, fontBytes, "", 255, 255, 0), 168, 252);
        buttons.Blit(MakeMenuButtonTile(sdbtnbkgd, btnPressed, fontBytes, "", 255, 255, 0), 336, 252);
        buttons.Blit(MakeMenuButtonTile(sdbtnbkgd, btnShutter, fontBytes, "", 160, 160, 160), 0, 294);
        buttons.Blit(MakeMenuButtonTile(sdbtnbkgd, btnHover, fontBytes, "", 255, 255, 0), 168, 294);

        // Retail main menu captions: RA2 shows "Version 1.006", Yuri's Revenge shows "Version 1.001".
        var yrMenu = new Canvas(bg.Width, bg.Height);
        Buffer.BlockCopy(bg.Data, 0, yrMenu.Data, 0, bg.Data.Length);
        DrawGameFontCentered(bg, fontBytes, "Version 1.006", 717, 584, 255, 255, 0);
        DrawGameFontCentered(yrMenu, fontBytes, "Version 1.001", 717, 584, 255, 255, 0);
        bg.SavePng(Path.Combine(uiDir, "ra2-mainmenu.png"));
        Directory.CreateDirectory(yrUiDir);
        yrMenu.SavePng(Path.Combine(yrUiDir, "ra2-mainmenu.png"));
        buttons.SavePng(Path.Combine(uiDir, "ra2-mainmenu-buttons.png"));

        // Menu panel atlas (256x512)
        var panel = new Canvas(256, 512);
        panel.Blit(sdtpMain, 0, 0);
        panel.Blit(sdbtm, 0, 200, 0, 0, 168, 23);
        panel.Blit(MakeMenuButtonTile(sdbtnbkgd, btnNormal, fontBytes, "", 255, 255, 0), 0, 224);
        panel.Blit(MakeMenuButtonTile(sdbtnbkgd, btnHover, fontBytes, "", 255, 255, 0), 0, 266);
        panel.Blit(MakeMenuButtonTile(sdbtnbkgd, btnPressed, fontBytes, "", 255, 255, 0), 0, 308);
        panel.Blit(MakeMenuButtonTile(sdbtnbkgd, btnDisabled, fontBytes, "", 160, 160, 160), 0, 350);
        panel.Blit(sdbtnbkgd, 0, 392);
        panel.SavePng(Path.Combine(uiDir, "ra2-menu-panel.png"));
    }

    static Canvas MakeMenuButtonTile(Canvas bg, Canvas face, byte[] fontBytes, string caption, byte r, byte g, byte b)
    {
        var tile = new Canvas(168, 42);
        tile.Blit(bg, 0, 0);
        tile.Blit(face, 12, 0, alphaBlend: true);
        if (!string.IsNullOrEmpty(caption))
            DrawGameFontCentered(tile, fontBytes, caption, 90, 12, r, g, b);
        return tile;
    }

    static void BuildCustomizeBattle(Canvas mnscrnl, Canvas sdtpPreview, Canvas sdbtm, Canvas sdbtnbkgd, Canvas bottomTrim, string outputPath)
    {
        var bg = new Canvas(1024, 1024);
        bg.FillRect(0, 0, 800, 600, 0, 0, 0, 255);
        bg.Blit(mnscrnl, 0, 0);
        bg.Blit(bottomTrim, 0, 568, 0, 0, Math.Min(632, bottomTrim.Width), Math.Min(32, bottomTrim.Height));
        ComposeSidebarColumn(bg, 632, sdtpPreview, sdbtnbkgd, sdbtm);
        bg.SavePng(outputPath);
    }

    static void BuildRa2Skirmish(
        Canvas mnscrnl, Canvas sdtpPreview, Canvas sdbtm, Canvas sdbtnbkgd, Canvas bottomTrim,
        byte[] sdmpbtnBytes, byte[] shellPal,
        Canvas btnNormal, Canvas btnPressed, Canvas btnDisabled, MixLoader.MixFile local, byte[] fontBytes, string outputPath)
    {
        var atlas = new Canvas(1024, 1024);
        atlas.FillRect(0, 0, 800, 600, 0, 0, 0, 255);
        atlas.Blit(mnscrnl, 0, 0);
        atlas.Blit(bottomTrim, 0, 568, 0, 0, Math.Min(632, bottomTrim.Width), Math.Min(32, bottomTrim.Height));

        // Right sidebar for Skirmish / Host Screen:
        // y=0..157: top of sdtpPreview (map preview bezel)
        // y=157..241: 2x sdbtnbkgd + sdmpbtn[0] (156x84 map-title card)
        // y=241..577: 8 button slots (Start Game, Customize Battle, 5 blank, Back)
        // y=577..600: sdbtm (23px)
        atlas.FillRect(632, 0, 168, 600, 0, 0, 0, 255);
        atlas.Blit(sdtpPreview, 632, 0, 0, 0, 168, 157, alphaBlend: true);
        DrawGameFontCentered(atlas, fontBytes, "Skirmish Game", 716, 2, 255, 255, 0);

        atlas.Blit(sdbtnbkgd, 632, 157, alphaBlend: true);
        atlas.Blit(sdbtnbkgd, 632, 199, alphaBlend: true);
        var mapCard0 = DecodeShp(sdmpbtnBytes, shellPal, 0, true);
        atlas.Blit(mapCard0, 644, 157, alphaBlend: true);

        for (var row = 0; row < 8; ++row)
            atlas.Blit(sdbtnbkgd, 632, 241 + row * 42, alphaBlend: true);
        atlas.Blit(sdbtm, 632, 577, 0, 0, 168, 23, alphaBlend: true);

        // Pre-draw normal Start Game, Customize Battle, Back on background slots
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

        // Dropdown arrow markers at (0, 600) & (20, 600) (2px left transparent margin + 18x22 arrow)
        atlas.Blit(DecodePcx(ReadBytes(local, "dnarrowr.pcx"), maskMagenta: true), 2, 600);
        atlas.Blit(DecodePcx(ReadBytes(local, "dnarrowp.pcx"), maskMagenta: true), 22, 600);

        // Checkboxes at (40..118, 600)
        var checkedBox = DecodePcx(ReadBytes(local, "cce_i.pcx"), maskMagenta: true);
        var uncheckedBox = DecodePcx(ReadBytes(local, "cue_i.pcx"), maskMagenta: true);
        atlas.Blit(checkedBox, 40, 600);
        atlas.Blit(uncheckedBox, 60, 600);
        atlas.Blit(checkedBox.CloneDimmed(0.55f), 80, 600);
        atlas.Blit(uncheckedBox.CloneDimmed(0.55f), 100, 600);

        // Input frames at (124, 600, 3x3) & (128, 600, 3x3) with transparent interiors
        atlas.DrawRectOutline(124, 600, 3, 3, 255, 0, 0, 255);
        atlas.SetPixel(125, 601, 0, 0, 0, 0);
        atlas.DrawRectOutline(128, 600, 3, 3, 156, 0, 0, 255);
        atlas.SetPixel(129, 601, 0, 0, 0, 0);

        // Glossy crimson 3D slider thumb at (132, 600, 12x24) built from retail sbgript/sbgripm/sbgripb PCX (1px top/bottom transparent)
        var gripTop = DecodePcx(ReadBytes(local, "sbgript.pcx"), maskMagenta: true);
        var gripMid = DecodePcx(ReadBytes(local, "sbgripm.pcx"), maskMagenta: true);
        var gripBot = DecodePcx(ReadBytes(local, "sbgripb.pcx"), maskMagenta: true);
        var gripFull = new Canvas(18, 22);
        gripFull.Blit(gripTop, 0, 0, 0, 0, 18, 2);
        gripFull.Blit(gripMid, 0, 2, 0, 0, 18, 18);
        gripFull.Blit(gripBot, 0, 20, 0, 0, 18, 2);
        for (var ty = 0; ty < 22; ++ty)
        {
            for (var tx = 0; tx < 12; ++tx)
            {
                if (tx == 0 || tx == 11 || ty == 0 || ty == 21)
                {
                    atlas.SetPixel(132 + tx, 601 + ty, 165, 0, 0, 255);
                    continue;
                }
                var sx = 1 + (tx - 1) * 16 / 10;
                var off = (ty * gripFull.Width + sx) * 4;
                var red = (byte)Math.Min(255, gripFull.Data[off] * 11 / 10);
                atlas.SetPixel(132 + tx, 601 + ty, red, 0, 0, 255);
            }
        }

        // Value box at (146, 600, 52x26): 1px bright red border + smooth dark crimson inset bevel
        byte[] bevelR = { 24, 33, 49, 66, 82, 90 };
        for (var vy = 0; vy < 26; ++vy)
        {
            for (var vx = 0; vx < 52; ++vx)
            {
                if (vy == 0 || vy == 25 || vx == 0 || vx == 51)
                {
                    atlas.SetPixel(146 + vx, 600 + vy, 255, 0, 0, 255);
                    continue;
                }
                var dist = Math.Min(Math.Min(vx - 1, 50 - vx), Math.Min(vy - 1, 24 - vy));
                var r = bevelR[Math.Min(dist, bevelR.Length - 1)];
                atlas.SetPixel(146 + vx, 600 + vy, r, 0, 0, 255);
            }
        }

        // Country flags at y=626 (47x23 each, step 48) with magenta colorkey masked to transparent!
        var flagFiles = new[] { "usai.pcx", "geri.pcx", "gbri.pcx", "frai.pcx", "japi.pcx", "lati.pcx", "djbi.pcx", "arbi.pcx", "rusi.pcx", "rani.pcx" };
        for (var i = 0; i < flagFiles.Length; ++i)
            atlas.Blit(DecodePcx(ReadBytes(local, flagFiles[i]), maskMagenta: true), i * 48, 626);

        // Animated map cards 0..6 (156x84) from sdmpbtn.shp frames 0..6 at y=780 and y=864
        for (var i = 0; i < 7; ++i)
        {
            var cx = (i % 4) * 156;
            var cy = i < 4 ? 780 : 864;
            var cardFrame = DecodeShp(sdmpbtnBytes, shellPal, i, true);
            atlas.Blit(cardFrame, cx, cy);
        }

        atlas.SavePng(outputPath);
    }

    static void BuildSidebarAndTabs(MixLoader.MixFile side1, MixLoader.MixFile side2, string sidebarPath, string tabsPath)
    {
        var sidebar = new Canvas(512, 1024);
        var tabs = new Canvas(512, 1024);
        var factions = new[] { (side1, 0), (side2, 480) };

        foreach (var (side, yOff) in factions)
        {
            var pal = ReadBytes(side, "sidebar.pal");
            var credits = DecodeShp(ReadBytes(side, "credits.shp"), pal, 0, true);
            var top = DecodeShp(ReadBytes(side, "top.shp"), pal, 0, true);
            var radar = DecodeShp(ReadBytes(side, "radar.shp"), pal, 0, true);
            var side1Img = DecodeShp(ReadBytes(side, "side1.shp"), pal, 0, true);
            var side2Img = DecodeShp(ReadBytes(side, "side2.shp"), pal, 0, true);
            var side3Img = DecodeShp(ReadBytes(side, "side3.shp"), pal, 0, true);
            var addon = DecodeShp(ReadBytes(side, "addon.shp"), pal, 0, true);

            sidebar.Blit(credits, 0, yOff);
            sidebar.Blit(top, 0, yOff + 16);
            sidebar.Blit(radar, 0, yOff + 48);
            sidebar.FillRect(12, yOff + 48, 142, 110, 0, 0, 0, 255);
            sidebar.Blit(side1Img, 0, yOff + 158);
            sidebar.Blit(side2Img, 0, yOff + 227);
            sidebar.Blit(side3Img, 0, yOff + 277);
            sidebar.Blit(addon, 0, yOff + 303);
            sidebar.Blit(radar, 0, yOff + 366);

            // Repair & Sell buttons
            // Allies repair/sell are 64x31 at X=20,84 (dx=0,0). Soviets are 52x32 at X=33,85 inside the 65/64px slots (dx=13,1).
            var repairDx = yOff == 0 ? 0 : 13;
            var sellDx = yOff == 0 ? 0 : 1;
            var repair = ReadBytes(side, "repair.shp");
            var sell = ReadBytes(side, "sell.shp");
            sidebar.Blit(DecodeShp(repair, pal, 0, true), 172 + repairDx, yOff + 124);
            sidebar.Blit(DecodeShp(repair, pal, 1, true), 242 + repairDx, yOff + 124);
            sidebar.Blit(DecodeShp(sell, pal, 0, true), 172 + sellDx, yOff + 158);
            sidebar.Blit(DecodeShp(sell, pal, 1, true), 242 + sellDx, yOff + 158);

            // Scroll up / down buttons
            var rup = ReadBytes(side, "r-up.shp");
            var rdn = ReadBytes(side, "r-dn.shp");
            for (var f = 0; f < 3; ++f)
            {
                sidebar.Blit(DecodeShp(rup, pal, f, true), 172 + f * 48, yOff + 192);
                sidebar.Blit(DecodeShp(rdn, pal, f, true), 172 + f * 48, yOff + 221);
            }

            // Options / Diplomacy buttons (original layout places diplobtn at yOff+300 and optbtn at yOff+325)
            var opt = ReadBytes(side, "optbtn.shp");
            var diplo = ReadBytes(side, "diplobtn.shp");
            sidebar.Blit(DecodeShp(diplo, pal, 0, true), 172, yOff + 300);
            sidebar.Blit(DecodeShp(diplo, pal, 1, true), 250, yOff + 300);
            sidebar.Blit(DecodeShp(opt, pal, 0, true), 172, yOff + 325);
            sidebar.Blit(DecodeShp(opt, pal, 1, true), 250, yOff + 325);

            // Command bar buttons: Team1(00), Team2(01), TypeSelect(03), Deploy(04), Guard(06), Waypoint(09), Beacon(07)
            var cmdButtons = new[] { "button00.shp", "button01.shp", "button03.shp", "button04.shp", "button06.shp", "button09.shp" };
            for (var b = 0; b < cmdButtons.Length; ++b)
            {
                var btnBytes = ReadBytes(side, cmdButtons[b]);
                sidebar.Blit(DecodeShp(btnBytes, pal, 0, true), 172 + b * 54, yOff + 350);
                sidebar.Blit(DecodeShp(btnBytes, pal, 1, true), 172 + b * 54, yOff + 384);
            }
            var btn6 = ReadBytes(side, "button07.shp");
            var btn6Normal = DecodeShp(btn6, pal, 0, true);
            sidebar.Blit(btn6Normal, 380, yOff + 420);
            sidebar.Blit(DecodeShp(btn6, pal, 1, true), 434, yOff + 420);
            sidebar.Blit(btn6Normal.CloneDimmed(0.55f), 380, yOff + 454);

            // Command bar strip, endcaps, body
            var lspacer = DecodeShp(ReadBytes(side, "lspacer.shp"), pal, 0, true);
            sidebar.Blit(lspacer, 172, yOff + 418, 0, 0, 32, 32);
            var lendcap = ReadBytes(side, "lendcap.shp");
            sidebar.Blit(DecodeShp(lendcap, pal, 0, true), 206, yOff + 418);
            sidebar.Blit(DecodeShp(lendcap, pal, 1, true), 236, yOff + 418);
            sidebar.Blit(DecodeShp(lendcap, pal, 2, true), 266, yOff + 418);
            sidebar.Blit(DecodeShp(ReadBytes(side, "rendcap.shp"), pal, 0, true), 296, yOff + 418);
            sidebar.Blit(DecodeShp(ReadBytes(side, "bttnbkgd.shp"), pal, 0, true), 326, yOff + 418);

            // Production tabs (tab00..03.shp, 4 frames each across x=172, 208, 244, 280 on transparent canvas).
            // Widget X/W are (20,34), (52,32), (84,32), (113,35).
            // Allies tabs are 28x27 at screen X=26,55,84,113 (dx=6,3,0,0).
            // Soviets tabs are 32x28 contiguous at screen X=20,52,84,116 (dx=0,0,0,3).
            var tabOffsets = yOff == 0 ? new[] { 6, 3, 0, 0 } : new[] { 0, 0, 0, 3 };
            for (var t = 0; t < 4; ++t)
            {
                var dx = tabOffsets[t];
                var tabBytes = ReadBytes(side, $"tab0{t}.shp");
                for (var f = 0; f < 4; ++f)
                {
                    var tx = 172 + f * 36;
                    var ty = yOff + t * 30;
                    tabs.Blit(DecodeShp(tabBytes, pal, f, true), tx + dx, ty, alphaBlend: true);
                }
            }
        }

        sidebar.SavePng(sidebarPath);
        tabs.SavePng(tabsPath);
    }

    static void BuildRealBgAndUi(MixLoader.MixFile neutral, MixLoader.MixFile local, string bgPath, string uiPath)
    {
        var bg = new Canvas(1024, 512);
        bg.FillRect(0, 0, 640, 480, 0, 0, 0, 255);
        var bkgd = DecodePcx(ReadBytes(neutral, "bkgdmd.pcx"));
        bg.Blit(bkgd, 4, 0, 0, 0, Math.Min(632, bkgd.Width), Math.Min(480, bkgd.Height));
        bg.SavePng(bgPath);

        var ui = new Canvas(256, 512);
        ui.Blit(DecodePcx(ReadBytes(local, "shellbttnon.pcx"), maskMagenta: true), 0, 0);
        ui.Blit(DecodePcx(ReadBytes(local, "leftbar.pcx"), maskMagenta: true), 0, 40);
        ui.SavePng(uiPath);
    }
}
