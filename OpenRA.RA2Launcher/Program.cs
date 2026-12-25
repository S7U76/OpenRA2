#region Copyright & License Information
/*
 * Copyright (c) 2026 Sami Saad (S7U76) - OpenRA2 Launcher
 * Source code is licensed under the GNU General Public License v3.0 (see LICENSE).
 * Launcher icon/branding assets (Assets/openra2-icon.*) are All Rights Reserved (see BRANDING.md).
 */
#endregion

using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;

namespace OpenRA.RA2Launcher;

static class Program
{
	internal static string RootDir { get; private set; } = "";

	[STAThread]
	public static void Main(string[] args)
	{
		RootDir = ResolveRootDir();

		if (args.Length > 0 && args[0] is "ra2" or "yr")
		{
			if (!LaunchMod(RootDir, args[0], args.Skip(1).ToArray(), out var error) && !string.IsNullOrEmpty(error))
				Console.Error.WriteLine(error);
			return;
		}

		if (args.Length >= 2 && args[0].Equals("--verify-music", StringComparison.OrdinalIgnoreCase))
		{
			using var music = new LauncherMusicPlayer(RootDir, enabled: true);
			music.SetHoverTheme(LauncherMusicPlayer.ActiveTheme.RedAlert2);
			var deadline = DateTime.UtcNow.AddSeconds(5);
			while (DateTime.UtcNow < deadline && (!music.HasRa2Track || !music.HasYrTrack || music.BuffersWritten < 5))
				Thread.Sleep(40);
			File.WriteAllText(args[1], $"RA2={music.HasRa2Track};YR={music.HasYrTrack};Open={music.LastOpenResult};Write={music.LastWriteResult};Buffers={music.BuffersWritten}");
			return;
		}

		BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
	}

	public static AppBuilder BuildAvaloniaApp()
		=> AppBuilder.Configure<App>()
			.UsePlatformDetect()
			.WithInterFont()
			.LogToTrace();

	internal static bool IsStandaloneRelease(string rootDir)
	{
		var hasStandaloneBinary =
			File.Exists(Path.Combine(rootDir, "OpenRA2.exe")) ||
			File.Exists(Path.Combine(rootDir, "OpenRA2")) ||
			(File.Exists(Path.Combine(rootDir, "OpenRA.dll")) && !Directory.Exists(Path.Combine(rootDir, "engine")));

		var hasDevEngine =
			File.Exists(Path.Combine(rootDir, "engine", "bin", "OpenRA.exe")) ||
			File.Exists(Path.Combine(rootDir, "engine", "bin", "OpenRA")) ||
			File.Exists(Path.Combine(rootDir, "engine", "bin", "OpenRA.dll"));

		return hasStandaloneBinary && !hasDevEngine;
	}

	internal static bool IsEngineReady(string rootDir)
	{
		if (IsStandaloneRelease(rootDir))
			return true;

		return File.Exists(Path.Combine(rootDir, "engine", "bin", "OpenRA.exe"))
			|| File.Exists(Path.Combine(rootDir, "engine", "bin", "OpenRA"))
			|| File.Exists(Path.Combine(rootDir, "engine", "bin", "OpenRA.dll"));
	}

	internal static string GetSupportDir(string rootDir)
	{
		var standalone = IsStandaloneRelease(rootDir);
		if (OperatingSystem.IsWindows())
		{
			return standalone
				? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenRA2")
				: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenRA");
		}

		if (OperatingSystem.IsMacOS())
		{
			var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			return Path.Combine(home, "Library", "Application Support", standalone ? "OpenRA2" : "OpenRA");
		}

		var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
		var configRoot = !string.IsNullOrWhiteSpace(xdg)
			? xdg
			: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
		return Path.Combine(configRoot, standalone ? "openra2" : "openra");
	}

	internal static string GetDefaultStandaloneSupportDir()
	{
		if (OperatingSystem.IsWindows())
			return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenRA2");

		if (OperatingSystem.IsMacOS())
			return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "OpenRA2");

		var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
		var configRoot = !string.IsNullOrWhiteSpace(xdg)
			? xdg
			: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
		return Path.Combine(configRoot, "openra2");
	}

	internal static string ResolveActiveSupportDir(string rootDir)
	{
		var supportDir = GetSupportDir(rootDir);
		if (File.Exists(Path.Combine(supportDir, "Content", "ReleaseArt", "current", "uibits", "ra2-skirmish.png")))
			return supportDir;

		var standaloneDir = GetDefaultStandaloneSupportDir();
		if (File.Exists(Path.Combine(standaloneDir, "Content", "ReleaseArt", "current", "uibits", "ra2-skirmish.png")))
			return standaloneDir;

		return supportDir;
	}

	internal static bool HasImportedAssets(string rootDir)
	{
		var supportDir = GetSupportDir(rootDir);
		var standaloneDir = GetDefaultStandaloneSupportDir();
		return File.Exists(Path.Combine(supportDir, "Content", "ReleaseArt", "current", "uibits", "ra2-skirmish.png"))
			|| File.Exists(Path.Combine(standaloneDir, "Content", "ReleaseArt", "current", "uibits", "ra2-skirmish.png"));
	}

	static string ResolveRootDir()
	{
		var dir = AppContext.BaseDirectory;
		for (var i = 0; i < 6 && !string.IsNullOrEmpty(dir); i++)
		{
			if (Directory.Exists(Path.Combine(dir, "mods")) &&
				(File.Exists(Path.Combine(dir, "OpenRA2.exe")) ||
				 File.Exists(Path.Combine(dir, "OpenRA2")) ||
				 File.Exists(Path.Combine(dir, "OpenRA.dll")) ||
				 Directory.Exists(Path.Combine(dir, "engine"))))
				return dir;
			dir = Directory.GetParent(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))?.FullName ?? "";
		}

		return Environment.CurrentDirectory;
	}

	internal static bool LaunchMod(string rootDir, string modId, string[]? extraArgs, out string error)
	{
		error = "";
		var modYaml = Path.Combine(rootDir, "mods", modId, "mod.yaml");
		if (!File.Exists(modYaml))
		{
			error = $"Mod '{modId}' was not found at:\n{modYaml}";
			return false;
		}

		if (IsStandaloneRelease(rootDir))
		{
			var standalonePsi = CreateStandaloneEngineProcess(rootDir, out error);
			if (standalonePsi == null)
				return false;

			standalonePsi.ArgumentList.Add($"Game.Mod={modId}");
			standalonePsi.ArgumentList.Add($"Engine.SupportDir={GetSupportDir(rootDir)}");
			if (extraArgs != null)
				foreach (var arg in extraArgs)
					standalonePsi.ArgumentList.Add(arg);

			try
			{
				Process.Start(standalonePsi);
				return true;
			}
			catch (Exception ex)
			{
				error = $"Failed to start game: {ex.Message}";
				return false;
			}
		}

		var engineDir = Path.Combine(rootDir, "engine");
		var devPsi = CreateDevEngineProcess(engineDir, out error);
		if (devPsi == null)
			return false;

		var modsPath = Path.Combine(rootDir, "mods");
		var launchScript = OperatingSystem.IsWindows() ? "launch-game.cmd" : "launch-game.sh";
		var launchPath = Path.Combine(rootDir, launchScript);

		devPsi.ArgumentList.Add($"Game.Mod={modId}");
		devPsi.ArgumentList.Add("Engine.EngineDir=..");
		devPsi.ArgumentList.Add($"Engine.SupportDir={ResolveActiveSupportDir(rootDir)}");
		if (File.Exists(launchPath))
			devPsi.ArgumentList.Add($"Engine.LaunchPath={launchPath}");
		devPsi.ArgumentList.Add($"Engine.ModSearchPaths={modsPath},./mods");
		if (extraArgs != null)
			foreach (var arg in extraArgs)
				devPsi.ArgumentList.Add(arg);

		try
		{
			Process.Start(devPsi);
			return true;
		}
		catch (Exception ex)
		{
			error = $"Failed to start game: {ex.Message}";
			return false;
		}
	}

	static ProcessStartInfo? CreateStandaloneEngineProcess(string rootDir, out string error)
	{
		error = "";
		var exeName = OperatingSystem.IsWindows() ? "OpenRA2.exe" : "OpenRA2";
		var exePath = Path.Combine(rootDir, exeName);
		if (File.Exists(exePath))
		{
			return new ProcessStartInfo
			{
				FileName = exePath,
				WorkingDirectory = rootDir,
				UseShellExecute = false
			};
		}

		var dllPath = Path.Combine(rootDir, "OpenRA.dll");
		if (File.Exists(dllPath))
		{
			var psi = new ProcessStartInfo
			{
				FileName = "dotnet",
				WorkingDirectory = rootDir,
				UseShellExecute = false
			};
			psi.ArgumentList.Add(dllPath);
			return psi;
		}

		error = $"Engine executable was not found in:\n{rootDir}";
		return null;
	}

	static ProcessStartInfo? CreateDevEngineProcess(string engineDir, out string error)
	{
		error = "";
		var binDir = Path.Combine(engineDir, "bin");
		var exeName = OperatingSystem.IsWindows() ? "OpenRA.exe" : "OpenRA";
		var exePath = Path.Combine(binDir, exeName);
		if (File.Exists(exePath))
		{
			return new ProcessStartInfo
			{
				FileName = exePath,
				WorkingDirectory = engineDir,
				UseShellExecute = false
			};
		}

		var dllPath = Path.Combine(binDir, "OpenRA.dll");
		if (File.Exists(dllPath))
		{
			var psi = new ProcessStartInfo
			{
				FileName = "dotnet",
				WorkingDirectory = engineDir,
				UseShellExecute = false
			};
			psi.ArgumentList.Add(dllPath);
			return psi;
		}

		error = $"Engine binary was not found in:\n{binDir}\n\nBuild the project first.";
		return null;
	}

	internal static (string FileName, string? DllArg)? FindAssetGenerator(string rootDir)
	{
		var exeName = OperatingSystem.IsWindows() ? "OpenRA.AssetGenerator.exe" : "OpenRA.AssetGenerator";
		string[] exeCandidates =
		[
			Path.Combine(rootDir, exeName),
			Path.Combine(AppContext.BaseDirectory, exeName),
			Path.Combine(rootDir, "OpenRA.AssetGenerator", "bin", "Release", "net10.0", exeName),
			Path.Combine(rootDir, "OpenRA.AssetGenerator", "bin", "Debug", "net10.0", exeName)
		];

		var exe = exeCandidates.FirstOrDefault(File.Exists);
		if (exe != null)
			return (exe, null);

		string[] dllCandidates =
		[
			Path.Combine(rootDir, "OpenRA.AssetGenerator.dll"),
			Path.Combine(AppContext.BaseDirectory, "OpenRA.AssetGenerator.dll"),
			Path.Combine(rootDir, "OpenRA.AssetGenerator", "bin", "Release", "net10.0", "OpenRA.AssetGenerator.dll"),
			Path.Combine(rootDir, "OpenRA.AssetGenerator", "bin", "Debug", "net10.0", "OpenRA.AssetGenerator.dll")
		];

		var dll = dllCandidates.FirstOrDefault(File.Exists);
		return dll != null ? ("dotnet", dll) : null;
	}

	internal static async Task<(bool Success, string Message)> RunAssetImportAsync(string rootDir, string gameFolder)
	{
		var generator = FindAssetGenerator(rootDir);
		if (generator == null)
			return (false, "OpenRA.AssetGenerator was not found. Build the project first.");

		var psi = new ProcessStartInfo(generator.Value.FileName)
		{
			WorkingDirectory = rootDir,
			UseShellExecute = false,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			CreateNoWindow = true
		};

		if (!string.IsNullOrEmpty(generator.Value.DllArg))
			psi.ArgumentList.Add(generator.Value.DllArg);

		psi.ArgumentList.Add("--import-game");
		psi.ArgumentList.Add(gameFolder);
		psi.ArgumentList.Add("--support-dir");
		psi.ArgumentList.Add(GetSupportDir(rootDir));

		try
		{
			using var proc = Process.Start(psi);
			if (proc == null)
				return (false, "Failed to start OpenRA.AssetGenerator.");

			var stdoutTask = proc.StandardOutput.ReadToEndAsync();
			var stderrTask = proc.StandardError.ReadToEndAsync();
			await proc.WaitForExitAsync();

			var stderr = (await stderrTask).Trim();
			var stdout = (await stdoutTask).Trim();
			if (proc.ExitCode != 0)
			{
				var msg = !string.IsNullOrWhiteSpace(stderr)
					? stderr
					: (!string.IsNullOrWhiteSpace(stdout) ? stdout : $"Asset import failed (exit {proc.ExitCode}).");
				return (false, msg);
			}

			return (true, "Game files imported successfully.");
		}
		catch (Exception ex)
		{
			return (false, $"Asset import error: {ex.Message}");
		}
	}

	internal static string? ResolveCaseInsensitiveFile(string dir, string fileName)
	{
		var direct = Path.Combine(dir, fileName);
		if (File.Exists(direct))
			return direct;

		if (!Directory.Exists(dir))
			return null;

		try
		{
			foreach (var candidate in Directory.EnumerateFiles(dir))
			{
				if (Path.GetFileName(candidate).Equals(fileName, StringComparison.OrdinalIgnoreCase))
					return candidate;
			}
		}
		catch
		{
			// Ignore inaccessible directories.
		}

		return null;
	}

	internal static string GetDisplayPath(string windowsLabel, string unixLabel) =>
		RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? windowsLabel : unixLabel;
}
