#region Copyright & License Information
/*
 * Copyright (c) 2026 Sami Saad (S7U76) - OpenRA2 Launcher
 * Source code is licensed under the GNU General Public License v3.0 (see LICENSE).
 * Launcher icon/branding assets (Assets/openra2-icon.*) are All Rights Reserved (see BRANDING.md).
 */
#endregion

using System.Diagnostics;

namespace OpenRA.RA2Launcher;

sealed record DetectedMod(
	string Id,
	string Title,
	string Description,
	string BaseMod,
	string Mode,
	string DirectoryPath,
	string Tags);

static class ModCatalog
{
	public static string GetPrimaryModsFolder(string? rootDir = null)
	{
		var supportDir = Program.GetSupportDir(rootDir ?? AppContext.BaseDirectory);
		return Path.Combine(supportDir, "Content", "mods");
	}

	public static IEnumerable<string> GetModsSearchFolders(string rootDir)
	{
		yield return GetPrimaryModsFolder(rootDir);
		yield return Path.Combine(rootDir, "Content", "mods");
	}

	public static List<DetectedMod> DiscoverMods(string rootDir)
	{
		var mods = new List<DetectedMod>
		{
			new(
				"",
				"Vanilla",
				"Run unmodified Red Alert 2 or Yuri's Revenge.",
				"any",
				"Vanilla",
				GetPrimaryModsFolder(rootDir),
				"BASE")
		};

		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var searchDir in GetModsSearchFolders(rootDir))
		{
			if (!Directory.Exists(searchDir))
				continue;

			string[] dirs;
			try
			{
				dirs = Directory.GetDirectories(searchDir);
			}
			catch
			{
				continue;
			}

			foreach (var dir in dirs)
			{
				var id = Path.GetFileName(dir);
				if (string.IsNullOrWhiteSpace(id) || id.StartsWith('.') || !seen.Add(id))
					continue;

				var detected = InspectMod(dir, id);
				if (detected != null)
					mods.Add(detected);
			}
		}

		return mods;
	}

	public static DetectedMod? FindActive(List<DetectedMod> mods, string? activeId)
	{
		var normalized = activeId?.Trim() ?? "";
		return mods.FirstOrDefault(m => m.Id.Equals(normalized, StringComparison.OrdinalIgnoreCase)) ?? mods.FirstOrDefault();
	}

	public static bool AppliesToGame(DetectedMod? mod, string gameId)
	{
		if (mod == null || string.IsNullOrEmpty(mod.Id))
			return false;

		return mod.BaseMod.Equals("any", StringComparison.OrdinalIgnoreCase)
			|| mod.BaseMod.Equals(gameId, StringComparison.OrdinalIgnoreCase);
	}

	public static string GetBaseCompatibilityNote(DetectedMod mod)
	{
		if (string.IsNullOrEmpty(mod.Id))
			return "Applies to both Red Alert 2 and Yuri's Revenge";

		return mod.BaseMod.Equals("yr", StringComparison.OrdinalIgnoreCase)
			? "YR only — applies to Yuri's Revenge; RA2 stays Vanilla"
			: mod.BaseMod.Equals("ra2", StringComparison.OrdinalIgnoreCase)
				? "RA2 only — applies to Red Alert 2; YR stays Vanilla"
				: "Universal — applies to both Red Alert 2 and Yuri's Revenge";
	}

	static DetectedMod? InspectMod(string dir, string id)
	{
		var metaPath = Path.Combine(dir, "mod-meta.yaml");
		var hasMeta = File.Exists(metaPath);
		var title = id;
		var desc = "";
		var baseMod = "any";
		var mode = "Overlay";

		if (hasMeta)
		{
			try
			{
				foreach (var rawLine in File.ReadAllLines(metaPath))
				{
					var line = rawLine.Trim();
					if (string.IsNullOrEmpty(line) || line.StartsWith('#'))
						continue;
					var colon = line.IndexOf(':');
					if (colon <= 0)
						continue;
					var k = line[..colon].Trim();
					var v = line[(colon + 1)..].Trim();
					if (k.Equals("Title", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(v)) title = v;
					else if (k.Equals("Description", StringComparison.OrdinalIgnoreCase)) desc = v;
					else if (k.Equals("BaseMod", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(v)) baseMod = v.ToLowerInvariant();
					else if (k.Equals("Mode", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(v)) mode = v;
				}
			}
			catch
			{
				// Ignore malformed meta file.
			}
		}

		string[] topFiles;
		try
		{
			topFiles = Directory.GetFiles(dir, "*", SearchOption.TopDirectoryOnly);
		}
		catch
		{
			return null;
		}

		var hasMix = topFiles.Any(f => f.EndsWith(".mix", StringComparison.OrdinalIgnoreCase));
		var hasIni = topFiles.Any(f => f.EndsWith(".ini", StringComparison.OrdinalIgnoreCase));
		var hasCsf = topFiles.Any(f => f.EndsWith(".csf", StringComparison.OrdinalIgnoreCase));
		var hasHd = false;
		try
		{
			hasHd = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
				.Any(f => f.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
					|| f.EndsWith(".dds", StringComparison.OrdinalIgnoreCase)
					|| f.EndsWith(".vxl", StringComparison.OrdinalIgnoreCase)
					|| f.EndsWith(".shp", StringComparison.OrdinalIgnoreCase));
		}
		catch
		{
			// Ignore unreadable subdirectories.
		}

		if (!hasMeta && !hasMix && !hasIni && !hasCsf && !hasHd)
			return null;

		if (baseMod == "any")
		{
			var topNames = topFiles.Select(Path.GetFileName).Where(n => !string.IsNullOrEmpty(n)).ToList();
			var isYrSpecific = topNames.Any(n =>
				(n!.EndsWith(".mix", StringComparison.OrdinalIgnoreCase) && (n.Contains("mo", StringComparison.OrdinalIgnoreCase) || n.Contains("md", StringComparison.OrdinalIgnoreCase)))
				|| (n.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) && (n.Contains("mo", StringComparison.OrdinalIgnoreCase) || n.Contains("md", StringComparison.OrdinalIgnoreCase)))
				|| (n.EndsWith(".csf", StringComparison.OrdinalIgnoreCase) && (n.Contains("mo", StringComparison.OrdinalIgnoreCase) || n.Contains("md", StringComparison.OrdinalIgnoreCase)))
				|| n.Equals("ares.dll", StringComparison.OrdinalIgnoreCase)
				|| n.Equals("phobos.dll", StringComparison.OrdinalIgnoreCase)
				|| n.Equals("syringe.exe", StringComparison.OrdinalIgnoreCase)
				|| n.StartsWith("cncnet5", StringComparison.OrdinalIgnoreCase)
				|| n.StartsWith("gamemd", StringComparison.OrdinalIgnoreCase));

			if (isYrSpecific)
				baseMod = "yr";
		}

		var tags = new List<string>();
		if (hasHd) tags.Add("HD/Assets");
		if (hasMix) tags.Add("MIX");
		if (hasIni) tags.Add("INI");
		if (hasCsf) tags.Add("CSF");
		if (tags.Count == 0) tags.Add("META");

		return new DetectedMod(
			id,
			title,
			string.IsNullOrEmpty(desc) ? $"Folder: {id}" : desc,
			baseMod,
			mode,
			dir,
			string.Join(" · ", tags));
	}

	public static void OpenFolder(string path)
	{
		try
		{
			Directory.CreateDirectory(path);
			if (OperatingSystem.IsWindows())
				Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
			else if (OperatingSystem.IsMacOS())
				Process.Start(new ProcessStartInfo("open", path) { UseShellExecute = false });
			else
				Process.Start(new ProcessStartInfo("xdg-open", path) { UseShellExecute = false });
		}
		catch
		{
			// Ignore shell errors.
		}
	}
}
