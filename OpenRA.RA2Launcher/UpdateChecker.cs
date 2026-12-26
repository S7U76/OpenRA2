#region Copyright & License Information
/*
 * Copyright (c) 2026 Sami Saad (S7U76) - OpenRA2 Launcher
 * Source code is licensed under the GNU General Public License v3.0 (see LICENSE).
 * Launcher icon/branding assets (Assets/openra2-icon.*) are All Rights Reserved (see BRANDING.md).
 */
#endregion

using System.Diagnostics;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace OpenRA.RA2Launcher;

sealed record UpdateInfo(
	Version CurrentVersion,
	Version LatestVersion,
	string TagName,
	string ReleaseUrl,
	string? AssetName,
	string? AssetDownloadUrl,
	long AssetSizeBytes,
	string ReleaseNotes)
{
	public bool IsUpdateAvailable => LatestVersion > CurrentVersion;

	public bool CanRunInstallerDirectly =>
		OperatingSystem.IsWindows()
		&& !string.IsNullOrWhiteSpace(AssetDownloadUrl)
		&& (AssetName?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ?? false);
}

static class UpdateChecker
{
	const string LatestReleaseApiUrl = "https://api.github.com/repos/S7U76/OpenRA2/releases/latest";
	const string ReleasesPageUrl = "https://github.com/S7U76/OpenRA2/releases/latest";

	static readonly Version DefaultDevVersion = new(1, 0, 0, 0);
	static readonly HttpClient Http = CreateHttpClient();

	static HttpClient CreateHttpClient()
	{
		var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
		client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("OpenRA2-Launcher", "1.0"));
		client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
		return client;
	}

	public static Version? GetCurrentVersion(string rootDir)
	{
		var asm = Assembly.GetExecutingAssembly();
		var infoVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
		if (TryParseVersion(infoVer, out var parsed) && parsed > DefaultDevVersion)
			return parsed;

		var asmVer = asm.GetName().Version;
		if (asmVer != null)
		{
			var normalized = NormalizeVersion(asmVer);
			if (normalized > DefaultDevVersion)
				return normalized;
		}

		var modYaml = Path.Combine(rootDir, "mods", "ra2", "mod.yaml");
		if (File.Exists(modYaml))
		{
			try
			{
				foreach (var line in File.ReadLines(modYaml).Take(20))
				{
					var trimmed = line.Trim();
					if (!trimmed.StartsWith("Version:", StringComparison.OrdinalIgnoreCase))
						continue;

					var raw = trimmed["Version:".Length..].Trim();
					if (TryParseVersion(raw, out var yamlVer))
						return yamlVer;
					break;
				}
			}
			catch
			{
				// Ignore unreadable manifest.
			}
		}

		return null;
	}

	public static string GetCurrentVersionLabel(string rootDir)
	{
		var ver = GetCurrentVersion(rootDir);
		return ver != null ? $"v{FormatVersion(ver)}" : "Dev Build";
	}

	public static async Task<UpdateInfo?> CheckForUpdateAsync(string rootDir, CancellationToken ct)
	{
		var current = GetCurrentVersion(rootDir) ?? new Version(0, 0, 0, 0);

		using var response = await Http.GetAsync(LatestReleaseApiUrl, ct);
		response.EnsureSuccessStatusCode();

		await using var stream = await response.Content.ReadAsStreamAsync(ct);
		using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
		var root = doc.RootElement;

		if (root.TryGetProperty("draft", out var draftProp) && draftProp.GetBoolean())
			return null;

		var tagName = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() ?? "" : "";
		if (!TryParseVersion(tagName, out var latest))
			return null;

		var htmlUrl = root.TryGetProperty("html_url", out var urlProp) ? urlProp.GetString() ?? ReleasesPageUrl : ReleasesPageUrl;
		if (!IsSafeHttpsUrl(htmlUrl))
			htmlUrl = ReleasesPageUrl;

		var notes = root.TryGetProperty("body", out var bodyProp) ? bodyProp.GetString() ?? "" : "";

		string? assetName = null;
		string? assetUrl = null;
		long assetSize = 0;
		var bestPriority = 0;

		if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
		{
			foreach (var asset in assetsProp.EnumerateArray())
			{
				var name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
				var dl = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
				if (string.IsNullOrWhiteSpace(name) || !IsSafeHttpsUrl(dl))
					continue;

				var priority = GetPlatformAssetPriority(name);
				if (priority <= bestPriority)
					continue;

				bestPriority = priority;
				assetName = name;
				assetUrl = dl;
				assetSize = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var bytes) ? bytes : 0;
			}
		}

		return new UpdateInfo(current, latest, tagName, htmlUrl, assetName, assetUrl, assetSize, notes);
	}

	public static async Task<string> DownloadInstallerAsync(UpdateInfo update, IProgress<double>? progress, CancellationToken ct)
	{
		if (!IsSafeHttpsUrl(update.AssetDownloadUrl) || string.IsNullOrWhiteSpace(update.AssetName))
			throw new InvalidOperationException("No downloadable installer asset for this platform.");

		var tempDir = Path.Combine(Path.GetTempPath(), "OpenRA2-Updates");
		Directory.CreateDirectory(tempDir);

		var finalPath = Path.Combine(tempDir, Path.GetFileName(update.AssetName));
		var partPath = finalPath + ".part";

		try
		{
			using var downloadClient = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
			downloadClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("OpenRA2-Launcher", "1.0"));

			using var response = await downloadClient.GetAsync(update.AssetDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
			response.EnsureSuccessStatusCode();

			var totalBytes = response.Content.Headers.ContentLength ?? update.AssetSizeBytes;
			await using (var remote = await response.Content.ReadAsStreamAsync(ct))
			await using (var local = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
			{
				var buffer = new byte[81920];
				long downloaded = 0;
				int read;
				while ((read = await remote.ReadAsync(buffer, ct)) > 0)
				{
					await local.WriteAsync(buffer.AsMemory(0, read), ct);
					downloaded += read;
					if (totalBytes > 0)
						progress?.Report(Math.Clamp((double)downloaded / totalBytes, 0.0, 1.0));
				}
			}

			File.Move(partPath, finalPath, overwrite: true);
			return finalPath;
		}
		catch
		{
			try
			{
				if (File.Exists(partPath))
					File.Delete(partPath);
			}
			catch
			{
				// Ignore temp cleanup failures.
			}

			throw;
		}
	}

	public static void OpenUrl(string url)
	{
		if (!IsSafeHttpsUrl(url))
			return;

		try
		{
			if (OperatingSystem.IsWindows())
				Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
			else if (OperatingSystem.IsMacOS())
				Process.Start("open", url);
			else
				Process.Start("xdg-open", url);
		}
		catch
		{
			// Ignore browser launch errors.
		}
	}

	static bool IsSafeHttpsUrl(string? url) =>
		Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

	static int GetPlatformAssetPriority(string fileName)
	{
		if (OperatingSystem.IsWindows())
		{
			return fileName.StartsWith("OpenRA2-Setup-", StringComparison.OrdinalIgnoreCase)
				&& fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
				? 2
				: 0;
		}

		if (OperatingSystem.IsMacOS())
		{
			var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64";
			if (!fileName.Contains(arch, StringComparison.OrdinalIgnoreCase))
				return 0;

			if (fileName.EndsWith(".dmg", StringComparison.OrdinalIgnoreCase))
				return 2;

			if (fileName.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
				return 1;

			return 0;
		}

		if (!fileName.Contains("linux-x64", StringComparison.OrdinalIgnoreCase))
			return 0;

		if (fileName.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase))
			return 2;

		if (fileName.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase))
			return 1;

		return 0;
	}

	public static bool TryParseVersion(string? raw, out Version version)
	{
		version = new Version(0, 0, 0, 0);
		if (string.IsNullOrWhiteSpace(raw))
			return false;

		var s = raw.Trim();
		if (s.StartsWith('v') || s.StartsWith('V'))
			s = s[1..];

		var cut = s.IndexOfAny(['+', '-']);
		if (cut >= 0)
			s = s[..cut];

		if (!Version.TryParse(s, out var parsed) || parsed == null)
			return false;

		version = NormalizeVersion(parsed);
		return true;
	}

	static Version NormalizeVersion(Version v) =>
		new(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build), Math.Max(0, v.Revision));

	public static string FormatVersion(Version v) =>
		v.Revision > 0 ? $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}" : $"{v.Major}.{v.Minor}.{v.Build}";
}
