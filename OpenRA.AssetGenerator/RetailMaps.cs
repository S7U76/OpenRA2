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

using System.IO.Compression;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenRA;
using OpenRA.Mods.Cnc.FileSystem;
using OpenRA.Mods.RA2.FileFormats;
using OpenRA.Mods.RA2.FileFormats.Mpr;

static class RetailMaps
{
    sealed record MapInput(string Map, string Archive, string Member, string SourceSha256, bool DustbowlPreviewWorkaround);
    sealed record CampaignInput(string Map, string Archive, string Member, string Title, string NextMission);

    public static void Generate(string gameDir, string runtimeDir, string outputDir)
    {
        var recipesPath = Path.Combine(runtimeDir, "mods", "ra2", "installer", "map-inputs.json");
        var metadataDir = Path.Combine(runtimeDir, "mods", "ra2", "installer", "map-metadata");
        if (!File.Exists(recipesPath))
            throw new FileNotFoundException($"Missing map recipes: {recipesPath}");
        if (!Directory.Exists(metadataDir))
            throw new DirectoryNotFoundException($"Missing map metadata: {metadataDir}");

        var maps = JsonSerializer.Deserialize<MapInput[]>(File.ReadAllText(recipesPath),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException("Map recipes are empty.");

        var work = Path.Combine(outputDir, ".maps-" + Guid.NewGuid().ToString("N"));
        var originalWorkingDirectory = Directory.GetCurrentDirectory();
        ModData? mod = null;
        try
        {
            var engineDir = AssetPathHelper.ResolveEngineDir(runtimeDir);
            AssemblyLoadContext.Default.Resolving += (context, name) =>
            {
                foreach (var baseDir in new[] { runtimeDir, Path.Combine(engineDir, "bin"), AppContext.BaseDirectory })
                {
                    var path = Path.Combine(baseDir, name.Name + ".dll");
                    if (File.Exists(path))
                        return context.LoadFromAssemblyPath(path);
                }
                return null;
            };

            var support = Path.Combine(work, "Support");
            var content = Path.Combine(support, "Content", "ra2");
            Directory.CreateDirectory(content);
            foreach (var file in new[] { "ra2.mix", "language.mix" })
                File.Copy(AssetPathHelper.ResolveCaseInsensitiveFile(gameDir, file), Path.Combine(content, file));

            Platform.OverrideEngineDir(engineDir);
            Platform.OverrideSupportDir(support);
            Game.InitializeSettings(Arguments.Empty);
            var modSearchPaths = string.Equals(engineDir, runtimeDir, StringComparison.OrdinalIgnoreCase)
                ? new[] { Path.Combine(runtimeDir, "mods") }
                : new[] { Path.Combine(runtimeDir, "mods"), Path.Combine(engineDir, "mods") };
            var mods = new InstalledMods(modSearchPaths, Array.Empty<string>());
            mod = new ModData(mods["ra2"], mods);
            var utility = new Utility(mod, mods);
            var commands = mod.ObjectCreator.GetTypesImplementing<IUtilityCommand>()
                .Select(type => (IUtilityCommand)Activator.CreateInstance(type)!)
                .ToList();
            var importer = commands.Single(command => command.Name == "--import-ra2-map");

            var importDir = Path.Combine(work, "import");
            Directory.CreateDirectory(importDir);
            Directory.SetCurrentDirectory(importDir);

            foreach (var archiveGroup in maps.GroupBy(m => m.Archive))
            {
                var archivePath = AssetPathHelper.ResolveCaseInsensitiveFile(gameDir, archiveGroup.Key);

                using var mix = new MixLoader.MixFile(File.OpenRead(archivePath), archiveGroup.Key,
                    archiveGroup.Select(m => m.Member).Distinct().ToArray());
                foreach (var map in archiveGroup)
                {
                    using var member = mix.GetStream(map.Member)
                        ?? throw new InvalidDataException($"{archiveGroup.Key} is missing {map.Member}.");
                    using var copy = new MemoryStream();
                    member.CopyTo(copy);
                    var original = copy.ToArray();
                    if (!HasHash(original, map.SourceSha256))
                        throw new InvalidDataException($"Unexpected source SHA-256 for {map.Map}.");

                    if (map.DustbowlPreviewWorkaround)
                    {
                        var text = Encoding.Latin1.GetString(original);
                        const string search = "(?m)^LocalSize=2,8,65,62(?=\\r?$)";
                        if (Regex.Matches(text, search).Count != 1)
                            throw new InvalidDataException("Unexpected Dustbowl map bounds.");
                        original = Encoding.Latin1.GetBytes(Regex.Replace(text, search, "LocalSize=2,8,65,59"));
                    }

                    var input = Path.Combine(importDir, map.Map + ".map");
                    File.WriteAllBytes(input, original);
                    Game.CosmeticRandom = new OpenRA.Support.MersenneTwister(1337);
                    importer.Run(utility, new[] { importer.Name, input });

                    using var converted = ZipFile.OpenRead(Path.ChangeExtension(input, ".oramap"));
                    var target = Path.Combine(outputDir, "maps", map.Map);
                    Directory.CreateDirectory(target);

                    ExtractEntry(converted, "map.bin", Path.Combine(target, "map.bin"));
                    ExtractEntry(converted, "map.png", Path.Combine(target, "map.png"));
                    File.Copy(Path.Combine(metadataDir, map.Map, "map.yaml"), Path.Combine(target, "map.yaml"), true);
                }
            }

            Console.WriteLine($"[Maps] Converted {maps.Length} official maps (map.bin + map.png) from retail EA archives.");

            var campaignRecipesPath = Path.Combine(runtimeDir, "mods", "ra2", "installer", "campaign-inputs.json");
            var campaignMetaDir = Path.Combine(runtimeDir, "mods", "ra2", "installer", "campaign-metadata");
            var campaignImporter = commands.FirstOrDefault(command => command.Name == "--import-ra2-campaign-map");
            if (campaignImporter != null && File.Exists(campaignRecipesPath) && Directory.Exists(campaignMetaDir))
                GenerateCampaignMaps(gameDir, campaignRecipesPath, campaignMetaDir, importDir, outputDir, utility, campaignImporter, isYr: false);

            var ra2MprRecipesPath = Path.Combine(runtimeDir, "mods", "ra2", "installer", "ra2-mpr-inputs.json");
            if (File.Exists(ra2MprRecipesPath))
                ExtractNativeRetailMaps(gameDir, ra2MprRecipesPath, Path.Combine(outputDir, "maps"), isYr: false);

            var yrYrmRecipesPath = Path.Combine(runtimeDir, "mods", "yr", "installer", "yr-yrm-inputs.json");
            if (File.Exists(yrYrmRecipesPath))
                ExtractNativeRetailMaps(gameDir, yrYrmRecipesPath, Path.Combine(outputDir, "yr", "maps"), isYr: true);

            // Convert official YR story campaign missions using the YR mod context (all 6 tilesets + YR actors).
            var yrCampaignRecipesPath = Path.Combine(runtimeDir, "mods", "yr", "installer", "yr-campaign-inputs.json");
            var yrCampaignMetaDir = Path.Combine(runtimeDir, "mods", "yr", "installer", "campaign-metadata");
            if (mods.ContainsKey("yr") && File.Exists(yrCampaignRecipesPath) && Directory.Exists(yrCampaignMetaDir))
            {
                mod.ModFiles.UnmountAll();
                mod.Dispose();
                mod = null;
                Game.ModData = null;

                foreach (var file in new[] { "ra2md.mix", "langmd.mix", "expandmd01.mix" })
                    File.Copy(AssetPathHelper.ResolveCaseInsensitiveFile(gameDir, file), Path.Combine(content, file), true);

                mod = new ModData(mods["yr"], mods);
                var yrUtility = new Utility(mod, mods);
                var yrCampaignImporter = mod.ObjectCreator.GetTypesImplementing<IUtilityCommand>()
                    .Select(type => (IUtilityCommand)Activator.CreateInstance(type)!)
                    .FirstOrDefault(command => command.Name == "--import-ra2-campaign-map");
                if (yrCampaignImporter != null)
                {
                    var yrImportDir = Path.Combine(work, "import-yr");
                    Directory.CreateDirectory(yrImportDir);
                    Directory.SetCurrentDirectory(yrImportDir);
                    GenerateCampaignMaps(gameDir, yrCampaignRecipesPath, yrCampaignMetaDir, yrImportDir, Path.Combine(outputDir, "yr"), yrUtility, yrCampaignImporter, isYr: true);
                }
            }
        }
        finally
        {
            Directory.SetCurrentDirectory(originalWorkingDirectory);
            mod?.ModFiles.UnmountAll();
            mod?.Dispose();
            Game.ModData = null;
            if (Directory.Exists(work))
                Directory.Delete(work, true);
        }
    }

    static void GenerateCampaignMaps(
        string gameDir, string recipesPath, string metadataDir, string importDir, string outputDir,
        Utility utility, IUtilityCommand campaignImporter, bool isYr)
    {
        var missions = JsonSerializer.Deserialize<CampaignInput[]>(File.ReadAllText(recipesPath),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException("Campaign recipes are empty.");

        var sharedMeta = BuildSharedCampaignMeta(gameDir, isYr);
        var houseBaseIndex = isYr ? 14 : 13;

        // For YR 1.001, expandmd01.mix overrides patched campaign maps (e.g. all02umd.map).
        MixLoader.MixFile? expandMd = null;
        var expandMdPath = isYr ? AssetPathHelper.TryResolveCaseInsensitiveFile(gameDir, "expandmd01.mix") : null;
        if (expandMdPath != null)
            expandMd = new MixLoader.MixFile(File.OpenRead(expandMdPath), "expandmd01.mix",
                missions.Select(m => m.Member).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
        try
        {
            foreach (var archiveGroup in missions.GroupBy(m => m.Archive, StringComparer.OrdinalIgnoreCase))
            {
                var archivePath = AssetPathHelper.ResolveCaseInsensitiveFile(gameDir, archiveGroup.Key);

                using var mix = new MixLoader.MixFile(File.OpenRead(archivePath), archiveGroup.Key,
                    archiveGroup.Select(m => m.Member).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());

                foreach (var mission in archiveGroup)
                {
                    using var member = (expandMd?.Contains(mission.Member) == true ? expandMd.GetStream(mission.Member) : null)
                        ?? mix.GetStream(mission.Member)
                        ?? throw new InvalidDataException($"{archiveGroup.Key} is missing {mission.Member}.");
                    var mapPath = Path.Combine(importDir, mission.Member);
                    using (var fs = File.Create(mapPath))
                        member.CopyTo(fs);

                    var target = Path.Combine(outputDir, "maps", mission.Map);
                    Directory.CreateDirectory(target);

                    // Copy free OpenRA campaign scripts/rules BEFORE running importer so optional weapons.yaml is wired into map.yaml.
                    var srcMetaDir = Path.Combine(metadataDir, mission.Map);
                    if (!Directory.Exists(srcMetaDir))
                        throw new DirectoryNotFoundException($"Missing campaign metadata folder: {srcMetaDir}");
                    foreach (var srcFile in Directory.GetFiles(srcMetaDir))
                        File.Copy(srcFile, Path.Combine(target, Path.GetFileName(srcFile)), true);

                    var metaPath = Path.Combine(importDir, mission.Map + ".meta.ini");
                    var sb = new StringBuilder(sharedMeta.Length + 256);
                    sb.AppendLine("[CampaignMeta]");
                    sb.AppendLine($"Title={mission.Title}");
                    sb.AppendLine($"HouseBaseIndex={houseBaseIndex}");
                    sb.AppendLine($"NextMission={mission.NextMission}");
                    sb.AppendLine();
                    sb.Append(sharedMeta);
                    File.WriteAllText(metaPath, sb.ToString(), new UTF8Encoding(false));

                    Game.CosmeticRandom = new OpenRA.Support.MersenneTwister(1337);
                    campaignImporter.Run(utility, new[] { campaignImporter.Name, mapPath, metaPath, target });
                }
            }
        }
        finally
        {
            expandMd?.Dispose();
        }

        Console.WriteLine($"[Campaign] Converted {missions.Length} official {(isYr ? "YR" : "RA2")} campaign missions from retail EA archives.");
    }

    static void ExtractNativeRetailMaps(string gameDir, string recipesPath, string destDir, bool isYr)
    {
        var mapIds = JsonSerializer.Deserialize<string[]>(File.ReadAllText(recipesPath))
            ?? throw new InvalidDataException($"Empty map list: {recipesPath}");
        Directory.CreateDirectory(destDir);

        MprIniDocument pkt;
        IReadOnlyDictionary<string, string> csf;
        if (isYr)
        {
            using var langMd = new MixLoader.MixFile(AssetPathHelper.OpenReadCaseInsensitive(gameDir, "langmd.mix"), "langmd.mix", new[] { "missionsmd.pkt", "ra2md.csf" });
            pkt = MprIniReader.Parse(ReadStreamText(langMd, "missionsmd.pkt"));
            csf = LoadCsf(langMd, "ra2md.csf");
        }
        else
        {
            using var ra2 = new MixLoader.MixFile(AssetPathHelper.OpenReadCaseInsensitive(gameDir, "ra2.mix"), "ra2.mix", new[] { "local.mix" });
            using var local = new MixLoader.MixFile(ra2.GetStream("local.mix") ?? throw new InvalidDataException("ra2.mix is missing local.mix."),
                "local.mix", new[] { "missions.pkt" });
            pkt = MprIniReader.Parse(ReadStreamText(local, "missions.pkt"));
            using var lang = new MixLoader.MixFile(AssetPathHelper.OpenReadCaseInsensitive(gameDir, "language.mix"), "language.mix", new[] { "ra2.csf" });
            csf = LoadCsf(lang, "ra2.csf");
        }

        var ext = isYr ? ".yrm" : ".mpr";
        var candidates = mapIds.SelectMany(id => new[] { id + ".map", id + ext }).ToArray();
        var archives = isYr
            ? new[] { "expandmd01.mix", "multimd.mix" }
            : new[] { "MULTI.MIX" };

        var opened = new List<MixLoader.MixFile>();
        try
        {
            foreach (var arch in archives)
            {
                var archPath = AssetPathHelper.ResolveCaseInsensitiveFile(gameDir, arch);
                opened.Add(new MixLoader.MixFile(File.OpenRead(archPath), arch, candidates));
            }

            foreach (var id in mapIds)
            {
                Stream? stream = null;
                foreach (var mix in opened)
                {
                    stream = mix.GetStream(id + ".map") ?? mix.GetStream(id + ext);
                    if (stream != null)
                        break;
                }

                if (stream == null)
                    throw new InvalidDataException($"Retail archive is missing map {id}.");

                string text;
                using (stream)
                using (var reader = new StreamReader(stream, Encoding.Latin1))
                    text = reader.ReadToEnd();

                if (pkt.TryGetSection(id, out var pktSec))
                {
                    var descKey = pktSec.GetValueOrDefault("Description", "");
                    var resolvedName = !string.IsNullOrEmpty(descKey) && csf.TryGetValue(descKey, out var csfVal) ? csfVal : "";
                    var gameMode = pktSec.GetValueOrDefault("GameMode", "");
                    text = PatchBasicSection(text, resolvedName, gameMode);
                }

                File.WriteAllText(Path.Combine(destDir, id + ext), text, Encoding.Latin1);
            }
        }
        finally
        {
            foreach (var mix in opened)
                mix.Dispose();
        }

        Console.WriteLine($"[Maps] Extracted {mapIds.Length} official {(isYr ? "YR (.yrm)" : "RA2 (.mpr)")} skirmish maps from retail EA archives.");
    }

    static string PatchBasicSection(string mapText, string name, string gameMode)
    {
        if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(gameMode))
            return mapText;

        var lines = mapText.Replace("\r\n", "\n").Split('\n').ToList();
        var basicStart = lines.FindIndex(l => l.Trim().Equals("[Basic]", StringComparison.OrdinalIgnoreCase));
        if (basicStart < 0)
            return mapText;

        var basicEnd = basicStart + 1;
        while (basicEnd < lines.Count && !lines[basicEnd].TrimStart().StartsWith('['))
            basicEnd++;

        if (!string.IsNullOrEmpty(name))
        {
            var nameIdx = -1;
            for (var i = basicStart + 1; i < basicEnd; ++i)
                if (lines[i].TrimStart().StartsWith("Name=", StringComparison.OrdinalIgnoreCase))
                { nameIdx = i; break; }
            if (nameIdx >= 0) lines[nameIdx] = $"Name={name}";
            else { lines.Insert(basicStart + 1, $"Name={name}"); basicEnd++; }
        }

        if (!string.IsNullOrEmpty(gameMode))
        {
            var gmIdx = -1;
            for (var i = basicStart + 1; i < basicEnd; ++i)
                if (lines[i].TrimStart().StartsWith("GameMode=", StringComparison.OrdinalIgnoreCase))
                { gmIdx = i; break; }
            if (gmIdx >= 0) lines[gmIdx] = $"GameMode={gameMode}";
            else lines.Insert(basicStart + 1, $"GameMode={gameMode}");
        }

        return string.Join("\r\n", lines);
    }

    static string BuildSharedCampaignMeta(string gameDir, bool isYr)
    {
        MprIniDocument rules;
        MprIniDocument sound;
        MprIniDocument eva;
        MprIniDocument? theme = null;
        IReadOnlyDictionary<string, string> csf;

        if (isYr)
        {
            using var ra2md = new MixLoader.MixFile(AssetPathHelper.OpenReadCaseInsensitive(gameDir, "ra2md.mix"), "ra2md.mix", new[] { "localmd.mix" });
            using var localMd = new MixLoader.MixFile(ra2md.GetStream("localmd.mix") ?? throw new InvalidDataException("ra2md.mix is missing localmd.mix."),
                "localmd.mix", new[] { "rulesmd.ini", "soundmd.ini", "evamd.ini", "thememd.ini" });

            var rulesText = ReadStreamText(localMd, "rulesmd.ini");
            var soundText = ReadStreamText(localMd, "soundmd.ini");
            var expPath = AssetPathHelper.TryResolveCaseInsensitiveFile(gameDir, "expandmd01.mix");
            if (expPath != null)
            {
                using var exp = new MixLoader.MixFile(File.OpenRead(expPath), "expandmd01.mix", new[] { "rulesmd.ini", "soundmd.ini", "thememd.ini" });
                if (exp.Contains("rulesmd.ini")) rulesText = ReadStreamText(exp, "rulesmd.ini");
                if (exp.Contains("soundmd.ini")) soundText = ReadStreamText(exp, "soundmd.ini");
                if (exp.Contains("thememd.ini")) theme = MprIniReader.Parse(ReadStreamText(exp, "thememd.ini"));
            }

            rules = MprIniReader.Parse(rulesText);
            sound = MprIniReader.Parse(soundText);
            eva = MprIniReader.Parse(ReadStreamText(localMd, "evamd.ini"));
            if (theme == null && localMd.Contains("thememd.ini"))
                theme = MprIniReader.Parse(ReadStreamText(localMd, "thememd.ini"));

            using var langMd = new MixLoader.MixFile(AssetPathHelper.OpenReadCaseInsensitive(gameDir, "langmd.mix"), "langmd.mix", new[] { "ra2md.csf" });
            csf = LoadCsf(langMd, "ra2md.csf");
        }
        else
        {
            using var ra2 = new MixLoader.MixFile(AssetPathHelper.OpenReadCaseInsensitive(gameDir, "ra2.mix"), "ra2.mix", new[] { "local.mix" });
            using var local = new MixLoader.MixFile(ra2.GetStream("local.mix") ?? throw new InvalidDataException("ra2.mix is missing local.mix."),
                "local.mix", new[] { "rules.ini", "sound.ini", "eva.ini", "theme.ini" });

            rules = MprIniReader.Parse(ReadStreamText(local, "rules.ini"));
            sound = MprIniReader.Parse(ReadStreamText(local, "sound.ini"));
            eva = MprIniReader.Parse(ReadStreamText(local, "eva.ini"));
            if (local.Contains("theme.ini"))
                theme = MprIniReader.Parse(ReadStreamText(local, "theme.ini"));

            using var lang = new MixLoader.MixFile(AssetPathHelper.OpenReadCaseInsensitive(gameDir, "language.mix"), "language.mix", new[] { "ra2.csf" });
            csf = LoadCsf(lang, "ra2.csf");
        }

        var sb = new StringBuilder(64 * 1024);

        AppendDifficulty(sb, "DifficultyEasy", rules, "Easy");
        AppendDifficulty(sb, "DifficultyNormal", rules, "Normal");
        AppendDifficulty(sb, "DifficultyHard", rules, "Difficult");

        AppendIndexedTable(sb, "BuildingTypesTable", rules, "BuildingTypes");
        AppendIndexedTable(sb, "VehicleTypesTable", rules, "VehicleTypes");
        AppendIndexedTable(sb, "InfantryTypesTable", rules, "InfantryTypes");
        AppendIndexedTable(sb, "AircraftTypesTable", rules, "AircraftTypes");
        AppendObjectTechLevels(sb, rules);
        AppendIndexedTable(sb, "AnimationsTable", rules, "Animations");
        AppendIndexedTable(sb, "WeaponsTable", rules, "Weapons");
        AppendIndexedTable(sb, "SuperWeaponTypesTable", rules, "SuperWeaponTypes");
        AppendIndexedTable(sb, "ParticleSystemsTable", rules, "ParticleSystems");
        if (theme != null)
            AppendIndexedTable(sb, "ThemesTable", theme, "Themes");
        AppendIndexedTable(sb, "SoundIndexTable", sound, "SoundList");

        sb.AppendLine("[CsfStrings]");
        foreach (var (key, value) in csf.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (key.StartsWith("MISSION:", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("Name:", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("Brief:", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("LoadBrief:", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("LoadMsg:", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("Theme:", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("MSG:", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("TXT_", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("EVA:", StringComparison.OrdinalIgnoreCase))
            {
                var flat = value.Replace("\r\n", "\\n").Replace("\n", "\\n").Replace("\r", "");
                sb.AppendLine($"{key}={flat}");
            }
        }
        sb.AppendLine();

        sb.AppendLine("[EvaAudio]");
        if (eva.TryGetSection("DialogList", out var dialogList))
        {
            foreach (var entry in dialogList.Entries)
            {
                var dialogKey = entry.Value;
                if (string.IsNullOrWhiteSpace(dialogKey) || !eva.TryGetSection(dialogKey, out var dSec))
                    continue;
                var allied = dSec.GetValueOrDefault("Allied", "");
                var russian = dSec.GetValueOrDefault("Russian", "");
                var yuri = dSec.GetValueOrDefault("Yuri", "");
                if (string.IsNullOrEmpty(allied)) allied = russian;
                if (string.IsNullOrEmpty(russian)) russian = allied;
                if (string.IsNullOrEmpty(yuri)) yuri = russian;
                if (!string.IsNullOrEmpty(allied) || !string.IsNullOrEmpty(russian) || !string.IsNullOrEmpty(yuri))
                    sb.AppendLine($"{dialogKey}={allied},{russian},{yuri}");
            }
        }
        sb.AppendLine();

        sb.AppendLine("[SoundAudio]");
        if (sound.TryGetSection("SoundList", out var soundList))
        {
            foreach (var entry in soundList.Entries)
            {
                var soundKey = entry.Value;
                if (string.IsNullOrWhiteSpace(soundKey) || !sound.TryGetSection(soundKey, out var sSec))
                    continue;
                var files = sSec.GetValueOrDefault("Sounds", "");
                if (string.IsNullOrEmpty(files))
                    continue;
                var control = sSec.GetValueOrDefault("Control", "");
                var volume = sSec.GetValueOrDefault("Volume", "");
                if (string.IsNullOrEmpty(volume)) volume = "100";
                sb.AppendLine($"{soundKey}={files}|{control}|{volume}");
            }
        }
        sb.AppendLine();

        return sb.ToString();
    }

    static void AppendDifficulty(StringBuilder sb, string outSec, MprIniDocument ini, string srcSec)
    {
        sb.AppendLine($"[{outSec}]");
        if (ini.TryGetSection(srcSec, out var sec))
        {
            foreach (var key in new[] { "BuildTime", "Armor", "ROF", "Firepower", "Groundspeed", "Airspeed", "Cost" })
            {
                var v = sec.GetValueOrDefault(key, "");
                if (!string.IsNullOrEmpty(v))
                    sb.AppendLine($"{key}={v}");
            }
        }
        sb.AppendLine();
    }

    static void AppendObjectTechLevels(StringBuilder sb, MprIniDocument rules)
    {
        var techLevels = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var typeList in new[] { "BuildingTypes", "VehicleTypes", "InfantryTypes", "AircraftTypes" })
        {
            if (!rules.TryGetSection(typeList, out var listSec))
                continue;

            foreach (var entry in listSec.Entries)
            {
                var objName = entry.Value?.Trim();
                if (string.IsNullOrWhiteSpace(objName) || !rules.TryGetSection(objName, out var objSec))
                    continue;

                var rawTl = objSec.GetValueOrDefault("TechLevel", "");
                if (int.TryParse(rawTl.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var tl))
                    techLevels[objName] = tl;
            }
        }

        sb.AppendLine("[ObjectTechLevels]");
        foreach (var (k, v) in techLevels)
            sb.AppendLine($"{k}={v.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        sb.AppendLine();
    }

    static void AppendIndexedTable(StringBuilder sb, string outSec, MprIniDocument ini, string srcSec)
    {
        sb.AppendLine($"[{outSec}]");
        if (ini.TryGetSection(srcSec, out var sec))
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var idx = 0;
            foreach (var entry in sec.Entries)
            {
                var val = entry.Value?.Trim();
                if (string.IsNullOrWhiteSpace(val) || !seen.Add(val))
                    continue;
                sb.AppendLine($"{idx++}={val}");
            }
        }
        sb.AppendLine();
    }

    static IReadOnlyDictionary<string, string> LoadCsf(MixLoader.MixFile mix, string name)
    {
        using var s = mix.GetStream(name) ?? throw new InvalidDataException($"Missing {name} in MIX.");
        return new CsfFile(s).Entries;
    }

    static string ReadStreamText(MixLoader.MixFile mix, string name)
    {
        using var s = mix.GetStream(name) ?? throw new InvalidDataException($"Missing {name} in MIX.");
        using var r = new StreamReader(s, Encoding.Latin1);
        return r.ReadToEnd();
    }

    static void ExtractEntry(ZipArchive archive, string entryName, string destPath)
    {
        var entry = archive.GetEntry(entryName)
            ?? throw new InvalidDataException($"Converted map is missing {entryName}.");
        using var src = entry.Open();
        using var dst = File.Create(destPath);
        src.CopyTo(dst);
    }

    static bool HasHash(byte[] bytes, string expected) =>
        string.Equals(expected, Convert.ToHexString(SHA256.HashData(bytes)), StringComparison.OrdinalIgnoreCase);
}
