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

static class AssetPathHelper
{
    public static string? TryResolveCaseInsensitiveFile(string directory, string fileName)
    {
        var exact = Path.Combine(directory, fileName);
        if (File.Exists(exact))
            return exact;

        if (!Directory.Exists(directory))
            return null;

        foreach (var candidate in Directory.EnumerateFiles(directory))
        {
            if (string.Equals(Path.GetFileName(candidate), fileName, StringComparison.OrdinalIgnoreCase))
                return candidate;
        }

        return null;
    }

    public static string ResolveCaseInsensitiveFile(string directory, string fileName) =>
        TryResolveCaseInsensitiveFile(directory, fileName)
        ?? throw new FileNotFoundException($"The selected game folder is missing {fileName}.", Path.Combine(directory, fileName));

    public static string? TryResolveCaseInsensitiveDirectory(string directory, string subDirName)
    {
        var exact = Path.Combine(directory, subDirName);
        if (Directory.Exists(exact))
            return exact;

        if (!Directory.Exists(directory))
            return null;

        foreach (var candidate in Directory.EnumerateDirectories(directory))
        {
            if (string.Equals(Path.GetFileName(candidate), subDirName, StringComparison.OrdinalIgnoreCase))
                return candidate;
        }

        return null;
    }

    public static string ResolveCaseInsensitiveDirectory(string directory, string subDirName) =>
        TryResolveCaseInsensitiveDirectory(directory, subDirName)
        ?? throw new DirectoryNotFoundException($"The selected game folder is missing the {subDirName} directory.");

    public static FileStream OpenReadCaseInsensitive(string directory, string fileName) =>
        File.OpenRead(ResolveCaseInsensitiveFile(directory, fileName));

    public static string ResolveRuntimeRoot(string? explicitRuntimeDir)
    {
        if (!string.IsNullOrWhiteSpace(explicitRuntimeDir))
            return Path.GetFullPath(explicitRuntimeDir);

        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            var dir = start;
            for (var i = 0; i < 8 && !string.IsNullOrEmpty(dir); ++i)
            {
                if (File.Exists(Path.Combine(dir, "mods", "ra2", "installer", "map-inputs.json")))
                    return dir;

                dir = Directory.GetParent(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))?.FullName;
            }
        }

        return Path.GetFullPath(AppContext.BaseDirectory);
    }

    public static string ResolveEngineDir(string runtimeDir)
    {
        var bundledEngine = Path.Combine(runtimeDir, "engine");
        if (Directory.Exists(Path.Combine(bundledEngine, "mods", "common")) &&
            File.Exists(Path.Combine(bundledEngine, "VERSION")))
            return bundledEngine;

        return runtimeDir;
    }
}
