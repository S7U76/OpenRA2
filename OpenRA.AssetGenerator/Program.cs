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

using System.Diagnostics;
using System.Runtime.InteropServices;
using OpenRA;
using OpenRA.Mods.Cnc.FileSystem;
using OpenRA.Mods.RA2;

if (args.Length == 0 || args[0] is "--help" or "-h" or "help")
{
    PrintUsage();
    return 0;
}

var command = args[0];
return command switch
{
    "--import-game" => RunImportGame(args),
    "--import-voices" => RunImportVoices(args),
    "--generate-art" => RunGenerateArt(args),
    "--verify" => RunVerify(args),
    _ => UnknownCommand(command)
};

static int UnknownCommand(string command)
{
    Console.Error.WriteLine($"Unknown command: {command}");
    PrintUsage();
    return 2;
}

static void PrintUsage()
{
    Console.WriteLine("OpenRA.AssetGenerator - Local Zero-EA asset importer and generator for OpenRA2 (RA2 & YR)");
    Console.WriteLine();
    Console.WriteLine("Usage:");
    Console.WriteLine("  OpenRA.AssetGenerator --import-game <game-folder> [--support-dir <dir>] [--runtime <dir>] [--art-id <id>] [--output <dir>] [--manifest <sha256>]");
    Console.WriteLine("  OpenRA.AssetGenerator --import-voices <langmd.mix> [--support-dir <dir>]");
    Console.WriteLine("  OpenRA.AssetGenerator --generate-art <game-folder> <output-dir> [--runtime <dir>] [--manifest <sha256>]");
    Console.WriteLine("  OpenRA.AssetGenerator --verify <art-dir> <manifest-sha256>");
    Console.WriteLine("  OpenRA.AssetGenerator --help");
}

static int RunImportVoices(string[] args)
{
    if (args.Length < 2)
    {
        Console.Error.WriteLine("Usage: OpenRA.AssetGenerator --import-voices <langmd.mix> [--support-dir <dir>]");
        return 2;
    }

    var langmdPath = Path.GetFullPath(args[1]);
    var supportDir = ResolveSupportDir(args, 2);

    Log.AddChannel("debug", null);
    try
    {
        ReleaseVoiceBank.Import(langmdPath, supportDir);
        Console.WriteLine($"[Voices] Imported Yuri's Revenge unit voices into {Path.Combine(supportDir, "Content", "ra2", "yr-voices")}.");
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"[Voices] FAILED: {ex.Message}");
        return 1;
    }
    finally
    {
        Log.Dispose();
    }
}

static int RunImportGame(string[] args)
{
    if (args.Length < 2)
    {
        Console.Error.WriteLine("Usage: OpenRA.AssetGenerator --import-game <game-folder> [--support-dir <dir>] [--runtime <dir>] [--art-id <id>] [--output <dir>] [--manifest <sha256>]");
        return 2;
    }

    var gameDir = Path.GetFullPath(args[1]);
    string? explicitSupport = null;
    string? explicitRuntime = null;
    string? explicitArtId = null;
    string? explicitOutput = null;
    string? manifestPath = null;

    for (var i = 2; i < args.Length; ++i)
    {
        if (args[i] == "--support-dir" && i + 1 < args.Length)
            explicitSupport = Path.GetFullPath(args[++i]);
        else if (args[i].StartsWith("Engine.SupportDir=", StringComparison.Ordinal))
            explicitSupport = Path.GetFullPath(args[i]["Engine.SupportDir=".Length..]);
        else if (args[i] == "--runtime" && i + 1 < args.Length)
            explicitRuntime = Path.GetFullPath(args[++i]);
        else if (args[i] == "--art-id" && i + 1 < args.Length)
            explicitArtId = args[++i];
        else if (args[i] == "--output" && i + 1 < args.Length)
            explicitOutput = Path.GetFullPath(args[++i]);
        else if (args[i] == "--manifest" && i + 1 < args.Length)
            manifestPath = Path.GetFullPath(args[++i]);
    }

    var supportDir = explicitSupport ?? ResolveDefaultSupportDir();
    var runtimeDir = AssetPathHelper.ResolveRuntimeRoot(explicitRuntime);

    string artOutputDir;
    if (!string.IsNullOrWhiteSpace(explicitOutput))
        artOutputDir = explicitOutput;
    else if (!string.IsNullOrWhiteSpace(explicitArtId))
        artOutputDir = ReleaseFiles.ArtDirectory(supportDir, explicitArtId);
    else if (manifestPath != null)
        artOutputDir = ReleaseFiles.ArtDirectory(supportDir, ReleaseFiles.Fingerprint(Path.GetDirectoryName(manifestPath)!, Path.GetFileName(manifestPath))[..16]);
    else
        artOutputDir = ReleaseFiles.ArtDirectory(supportDir, ReleaseFiles.DefaultArtId);

    Log.AddChannel("debug", null);
    Log.AddChannel("perf", null);
    try
    {
        ImportBaseArchivesAndVoices(gameDir, supportDir);

        if (Directory.Exists(artOutputDir))
        {
            if (manifestPath != null)
            {
                try
                {
                    ReleaseFiles.Verify(artOutputDir, manifestPath);
                    Console.WriteLine($"[AssetGenerator] Verified existing generated assets at {artOutputDir}.");
                    return 0;
                }
                catch
                {
                    Directory.Delete(artOutputDir, true);
                }
            }
            else if (File.Exists(Path.Combine(artOutputDir, ".verified")))
            {
                Console.WriteLine($"[AssetGenerator] Existing verified assets found at {artOutputDir}. Replacing with fresh generation.");
                Directory.Delete(artOutputDir, true);
            }
            else
            {
                Directory.Delete(artOutputDir, true);
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(artOutputDir)!);
        GenerateAllAssetsAtomic(gameDir, runtimeDir, artOutputDir, manifestPath);
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"[AssetGenerator] FAILED: {ex.Message}");
        Console.Error.WriteLine(ex.ToString());
        return 1;
    }
    finally
    {
        Log.Dispose();
    }
}

static int RunGenerateArt(string[] args)
{
    if (args.Length < 3)
    {
        Console.Error.WriteLine("Usage: OpenRA.AssetGenerator --generate-art <game-folder> <new-output-dir> [--runtime <dir>] [--manifest <sha256>]");
        return 2;
    }

    var gameDir = Path.GetFullPath(args[1]);
    var outputDir = Path.GetFullPath(args[2]);
    string? explicitRuntime = null;
    string? manifestPath = null;

    for (var i = 3; i < args.Length; ++i)
    {
        if (args[i] == "--runtime" && i + 1 < args.Length)
            explicitRuntime = Path.GetFullPath(args[++i]);
        else if (args[i] == "--manifest" && i + 1 < args.Length)
            manifestPath = Path.GetFullPath(args[++i]);
    }

    var runtimeDir = AssetPathHelper.ResolveRuntimeRoot(explicitRuntime);
    Log.AddChannel("debug", null);
    Log.AddChannel("perf", null);
    try
    {
        if (Directory.Exists(outputDir) || File.Exists(outputDir))
            throw new IOException($"Output directory already exists: {outputDir}");

        Directory.CreateDirectory(Path.GetDirectoryName(outputDir)!);
        GenerateAllAssetsAtomic(gameDir, runtimeDir, outputDir, manifestPath);
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"[AssetGenerator] FAILED: {ex.Message}");
        Console.Error.WriteLine(ex.ToString());
        return 1;
    }
    finally
    {
        Log.Dispose();
    }
}

static int RunVerify(string[] args)
{
    if (args.Length < 3)
    {
        Console.Error.WriteLine("Usage: OpenRA.AssetGenerator --verify <art-dir> <manifest-sha256>");
        return 2;
    }

    try
    {
        ReleaseFiles.Verify(Path.GetFullPath(args[1]), Path.GetFullPath(args[2]));
        Console.WriteLine("[Verify] All generated asset SHA-256 checksums match.");
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"[Verify] FAILED: {ex.Message}");
        return 1;
    }
}

static string ResolveDefaultSupportDir()
{
    if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenRA2");

    return Platform.SupportDir;
}

static string ResolveSupportDir(string[] args, int startIndex)
{
    for (var i = startIndex; i < args.Length; ++i)
    {
        if (args[i] == "--support-dir" && i + 1 < args.Length)
            return Path.GetFullPath(args[i + 1]);
        if (args[i].StartsWith("Engine.SupportDir=", StringComparison.Ordinal))
            return Path.GetFullPath(args[i]["Engine.SupportDir=".Length..]);
    }

    return ResolveDefaultSupportDir();
}

static void ImportBaseArchivesAndVoices(string source, string supportDir)
{
    foreach (var name in new[] { "ra2.mix", "ra2md.mix", "language.mix", "langmd.mix", "expandmd01.mix", "MULTI.MIX", "multimd.mix", "MAPS01.MIX", "MAPS02.MIX", "mapsmd03.mix" })
        AssetPathHelper.ResolveCaseInsensitiveFile(source, name);

    if (AssetPathHelper.TryResolveCaseInsensitiveFile(source, "MOVIES01.MIX") == null &&
        AssetPathHelper.TryResolveCaseInsensitiveFile(source, "MOVIES02.MIX") == null)
        throw new FileNotFoundException("The selected game folder is missing MOVIES01.MIX / MOVIES02.MIX (required for Westwood intro and campaign videos).");

    AssetPathHelper.ResolveCaseInsensitiveDirectory(source, "Taunts");

    ValidateMix(AssetPathHelper.ResolveCaseInsensitiveFile(source, "ra2.mix"), "local.mix");
    ValidateMix(AssetPathHelper.ResolveCaseInsensitiveFile(source, "language.mix"), "audio.mix");
    ValidateMix(AssetPathHelper.ResolveCaseInsensitiveFile(source, "ra2md.mix"), "localmd.mix");
    ValidateMix(AssetPathHelper.ResolveCaseInsensitiveFile(source, "langmd.mix"), "audiomd.mix");

    var destination = Path.Combine(supportDir, "Content", "ra2");
    Directory.CreateDirectory(destination);
    using var importLock = File.Open(Path.Combine(destination, ".game-import.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
    var staging = Path.Combine(destination, ".import-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(staging);
    try
    {
        foreach (var name in new[] { "ra2.mix", "language.mix", "theme.mix", "movies01.mix", "movies02.mix", "ra2md.mix", "langmd.mix", "expandmd01.mix", "thememd.mix", "movmd03.mix" })
        {
            var original = AssetPathHelper.TryResolveCaseInsensitiveFile(source, name);
            if (original != null && !File.Exists(Path.Combine(destination, name)))
                File.Copy(original, Path.Combine(staging, name));
        }

        // Publish the verified voice pair before making the base content available to the game.
        ReleaseVoiceBank.Import(AssetPathHelper.ResolveCaseInsensitiveFile(source, "langmd.mix"), supportDir);
        foreach (var staged in Directory.EnumerateFiles(staging))
            File.Move(staged, Path.Combine(destination, Path.GetFileName(staged)));

        Console.WriteLine($"[Import] Copied base archives and verified voices into {destination}.");
    }
    finally
    {
        if (Directory.Exists(staging))
            Directory.Delete(staging, true);
    }
}

static void ValidateMix(string path, string expectedMember)
{
    using var mix = new MixLoader.MixFile(File.OpenRead(path), Path.GetFileName(path), new[] { expectedMember });
    using var member = mix.GetStream(expectedMember);
    if (member == null || member.Length == 0)
        throw new InvalidDataException($"{Path.GetFileName(path)} does not contain {expectedMember}.");
}

static void GenerateAllAssetsAtomic(string gameDir, string runtimeDir, string outputDir, string? manifestPath)
{
    var work = outputDir + "." + Guid.NewGuid().ToString("N");
    var sw = Stopwatch.StartNew();
    try
    {
        Directory.CreateDirectory(work);

        RetailSprites.Generate(gameDir, work);
        RetailAudio.Generate(gameDir, work);
        RetailMovies.Generate(gameDir, work);
        RetailUi.Generate(gameDir, work);
        RetailVoxels.Generate(gameDir, runtimeDir, work);
        RetailMaps.Generate(gameDir, runtimeDir, work);

        if (manifestPath != null)
            ReleaseFiles.Verify(work, manifestPath);

        File.WriteAllText(Path.Combine(work, ".verified"), "OpenRA2 generated EA assets");
        Directory.Move(work, outputDir);
        Console.WriteLine($"[AssetGenerator] Completed all EA asset generation in {sw.Elapsed.TotalSeconds:F1}s -> {outputDir}");
    }
    finally
    {
        if (Directory.Exists(work))
        {
            try
            {
                Directory.Delete(work, true);
            }
            catch
            {
                // Best-effort cleanup of failed temporary staging folder.
            }
        }
    }
}
