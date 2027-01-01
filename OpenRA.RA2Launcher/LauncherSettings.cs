#region Copyright & License Information
/*
 * Copyright (c) 2026 Sami Saad (S7U76) - OpenRA2 Launcher
 * Source code is licensed under the GNU General Public License v3.0 (see LICENSE).
 * Launcher icon/branding assets (Assets/openra2-icon.*) are All Rights Reserved (see BRANDING.md).
 */
#endregion

using System.Text.Json;

namespace OpenRA.RA2Launcher;

sealed class LauncherSettings
{
	public bool CloseOnLaunch { get; set; } = true;
	public bool AudioEnabled { get; set; } = true;
	public string WindowMode { get; set; } = "Fullscreen";
	public string ExtraLaunchArgs { get; set; } = "";
	public string ActiveExternalMod { get; set; } = "";
	public string ContentDirectory { get; set; } = "";
	public bool CheckForUpdates { get; set; } = true;
	public string SkippedUpdateVersion { get; set; } = "";

	static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

	public static string GetSettingsPath(string rootDir)
	{
		if (Program.IsStandaloneRelease(rootDir))
			return Path.Combine(Program.GetSupportDir(rootDir), "launcher-settings.json");

		return Path.Combine(rootDir, "OpenRA.RA2Launcher", "launcher-settings.json");
	}

	public static LauncherSettings Load(string rootDir)
	{
		try
		{
			var path = GetSettingsPath(rootDir);
			if (File.Exists(path))
			{
				var json = File.ReadAllText(path);
				var loaded = JsonSerializer.Deserialize<LauncherSettings>(json);
				if (loaded != null)
				{
					if (string.IsNullOrWhiteSpace(loaded.WindowMode))
						loaded.WindowMode = "Fullscreen";
					return loaded;
				}
			}
		}
		catch
		{
			// Fall back to defaults on corrupted or inaccessible settings file.
		}

		return new LauncherSettings();
	}

	public void Save(string rootDir)
	{
		try
		{
			var path = GetSettingsPath(rootDir);
			var dir = Path.GetDirectoryName(path);
			if (!string.IsNullOrEmpty(dir))
				Directory.CreateDirectory(dir);
			File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
		}
		catch
		{
			// Ignore write errors in read-only locations.
		}
	}

	public string[] BuildEngineArgs()
	{
		var result = new List<string>();
		switch (WindowMode)
		{
			case "Fullscreen":
				result.Add("Graphics.Mode=PseudoFullscreen");
				break;
			case "Windowed":
				result.Add("Graphics.Mode=Windowed");
				break;
		}

		result.Add($"Game.ExternalMod={ActiveExternalMod?.Trim() ?? ""}");

		if (!string.IsNullOrWhiteSpace(ExtraLaunchArgs))
		{
			var parts = ExtraLaunchArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			result.AddRange(parts);
		}

		return result.ToArray();
	}
}
