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

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using OpenRA.FileSystem;
using OpenRA.Mods.Cnc.FileSystem;
using OpenRA.Mods.RA2.FileFormats;
using OpenRA.Mods.RA2.FileSystem;

namespace OpenRA.Mods.RA2.Mods
{
	public enum RA2ExternalModMode
	{
		Overlay,
		Standalone
	}

	public sealed class RA2ExternalModInfo
	{
		public string Id { get; init; }
		public string DirectoryPath { get; init; }
		public string Title { get; init; }
		public string Description { get; init; }
		public string Author { get; init; }
		public string Version { get; init; }
		public string BaseMod { get; init; } // "ra2", "yr", or "any"
		public RA2ExternalModMode Mode { get; init; }
		public float? HdScaleOverride { get; init; }
		public bool HasMetaYaml { get; init; }
		public bool HasIniRules { get; init; }
		public bool HasMixArchives { get; init; }
		public bool HasCsfStrings { get; init; }
		public bool HasHdAssets { get; init; }
		public IReadOnlyList<string> MixFiles { get; init; }
		public IReadOnlyList<string> CsfFiles { get; init; }
		public IReadOnlyList<string> RulesIniFiles { get; init; }
		public IReadOnlyList<string> ArtIniFiles { get; init; }
		public IReadOnlyList<string> SoundIniFiles { get; init; }
		public IReadOnlyList<string> AiIniFiles { get; init; }

		public bool SupportsBaseMod(string modId)
		{
			if (string.IsNullOrWhiteSpace(BaseMod) || BaseMod.Equals("any", StringComparison.OrdinalIgnoreCase))
				return true;

			return BaseMod.Equals(modId, StringComparison.OrdinalIgnoreCase);
		}
	}

	public sealed class RA2ExternalModMountReport
	{
		public RA2ExternalModInfo Mod { get; init; }
		public IReadOnlyList<string> MountedPackages { get; init; }
		public IReadOnlyList<string> LoadedCsfSources { get; init; }
		public int TotalCsfStrings { get; init; }
	}

	/// <summary>
	/// Discovers external mods under Content/mods/&lt;ModName&gt;/, mounts MIX/loose packages in RA2/YR/Ares priority order,
	/// and loads layered CSF string tables.
	/// </summary>
	public static class RA2ExternalModManager
	{
		static readonly Regex ExpandMixPattern = new(@"^expand([a-z]*)(\d*)\.mix$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
		static readonly Regex EcacheMixPattern = new(@"^ecache([a-z]*)(\d*)\.mix$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
		static readonly Regex ElocalMixPattern = new(@"^elocal([a-z]*)(\d*)\.mix$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

		static readonly HashSet<string> HdAssetExtensions = new(StringComparer.OrdinalIgnoreCase)
		{
			".png", ".dds", ".vxl", ".hva", ".shp", ".tem", ".sno", ".urb", ".des", ".lun", ".ubn", ".wav", ".aud"
		};

		static readonly string[] LooseAssetSubdirectories =
		{
			"bits",
			"bits/cameos",
			"bits/structures",
			"bits/animations",
			"bits/projectiles",
			"cameos",
			"uibits",
			"sprites",
			"hd",
			"tiles",
			"voxels",
			"audio",
			"sounds",
			"themes"
		};

		static readonly string[] NestedMixCandidates =
		{
			"language.mix",
			"langmd.mix",
			"langmo.mix",
			"conquer.mix",
			"conqmd.mix",
			"conqmo.mix",
			"generic.mix",
			"genermd.mix",
			"neutral.mix",
			"ntrlmd.mix",
			"cameo.mix",
			"cameomd.mix",
			"cameomo.mix",
			"cache.mix",
			"cachemd.mix",
			"cachemo.mix",
			"local.mix",
			"localmd.mix",
			"localmo.mix",
			"load.mix",
			"loadmd.mix",
			"loadmo.mix",
			"multi.mix",
			"multimd.mix",
			"audio.mix",
			"audiomd.mix",
			"audiomo.mix",
			"audio.bag",
			"audiomd.bag",
			"audiomo.bag",
			"sound.bag",
			"soundmd.bag",
			"soundmo.bag",
			"theme.mix",
			"thememd.mix",
			"thememo.mix",
			"isogen.mix",
			"isogenmd.mix",
			"isotemp.mix",
			"isotemmd.mix",
			"isosnow.mix",
			"isosnomd.mix",
			"isourb.mix",
			"isourbmd.mix",
			"isodes.mix",
			"isodesmd.mix",
			"isolun.mix",
			"isolunmd.mix",
			"isoubn.mix",
			"isoubnmd.mix",
			"temperat.mix",
			"snow.mix",
			"urban.mix",
			"desert.mix",
			"lunar.mix",
			"urbann.mix",
			"tem.mix",
			"sno.mix",
			"urb.mix",
			"des.mix",
			"lun.mix",
			"ubn.mix"
		};

		static ModData appliedModData;
		static readonly List<IReadOnlyPackage> activeModPackagesOrdered = new();
		static readonly HashSet<IReadOnlyPackage> activeModPackages = new();
		static readonly HashSet<string> activeModHdRasterFiles = new(StringComparer.OrdinalIgnoreCase);

		public static IReadOnlyList<IReadOnlyPackage> ActiveModPackages => activeModPackagesOrdered;
		public static bool HasActiveModHdRasterFiles => activeModHdRasterFiles.Count > 0;
		public static bool ContainsActiveModHdRasterFile(string filename)
		{
			if (string.IsNullOrEmpty(filename) || activeModHdRasterFiles.Count == 0)
				return false;
			return activeModHdRasterFiles.Contains(filename)
				|| activeModHdRasterFiles.Contains(Path.GetFileName(filename));
		}

		public static RA2ExternalModInfo ActiveMod { get; private set; }
		public static string ActiveModFingerprint { get; private set; } = "";
		public static RA2ExternalModMountReport LastMountReport { get; private set; }
		public static RA2CsfStringTable ActiveStrings { get; private set; } = new();

		public static string GetActiveModSummary()
		{
			if (ActiveMod == null)
				return "Vanilla";

			var shortHash = ActiveModFingerprint.Length >= 8 ? ActiveModFingerprint[..8] : ActiveModFingerprint;
			return string.IsNullOrEmpty(shortHash) ? ActiveMod.Title : $"{ActiveMod.Title} [{shortHash}]";
		}

		public static IReadOnlyList<string> GetModSearchDirectories()
		{
			var dirs = new List<string>();
			var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

			void TryAdd(string path)
			{
				if (string.IsNullOrWhiteSpace(path))
					return;

				try
				{
					var full = Path.GetFullPath(path);
					if (seen.Add(full))
						dirs.Add(full);
				}
				catch
				{
					// Ignore malformed paths.
				}
			}

			// Primary canonical location: ^SupportDir|Content/mods
			TryAdd(Path.Combine(Platform.SupportDir, "Content", "mods"));

			// Secondary local repo/install location: <GameRoot>/Content/mods
			var engineParent = Directory.GetParent(Platform.EngineDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))?.FullName;
			if (!string.IsNullOrEmpty(engineParent))
				TryAdd(Path.Combine(engineParent, "Content", "mods"));

			TryAdd(Path.Combine(Platform.EngineDir, "Content", "mods"));
			return dirs;
		}

		public static string GetPrimaryModsDirectory()
		{
			var primary = Path.Combine(Platform.SupportDir, "Content", "mods");
			try
			{
				Directory.CreateDirectory(primary);
			}
			catch
			{
				// Ignore if read-only.
			}

			return primary;
		}

		public static IReadOnlyList<RA2ExternalModInfo> DiscoverMods(IEnumerable<string> customSearchDirs = null)
		{
			var searchDirs = customSearchDirs ?? GetModSearchDirectories();
			var byId = new Dictionary<string, RA2ExternalModInfo>(StringComparer.OrdinalIgnoreCase);

			foreach (var root in searchDirs)
			{
				if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
					continue;

				string[] subDirs;
				try
				{
					subDirs = Directory.GetDirectories(root);
				}
				catch
				{
					continue;
				}

				foreach (var dir in subDirs)
				{
					var id = Path.GetFileName(dir);
					if (string.IsNullOrWhiteSpace(id) || id.StartsWith('.') || byId.ContainsKey(id))
						continue;

					var info = InspectModDirectory(dir);
					if (info != null)
						byId[id] = info;
				}
			}

			return byId.Values
				.OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase)
				.ToList();
		}

		public static RA2ExternalModInfo InspectModDirectory(string modDirectory)
		{
			if (string.IsNullOrWhiteSpace(modDirectory) || !Directory.Exists(modDirectory))
				return null;

			var id = Path.GetFileName(modDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
			var metaPath = Path.Combine(modDirectory, "mod-meta.yaml");
			var hasMeta = File.Exists(metaPath);

			var title = id;
			var description = "";
			var author = "";
			var version = "";
			var baseMod = "any";
			var mode = RA2ExternalModMode.Overlay;
			float? hdScaleOverride = null;

			if (hasMeta)
			{
				try
				{
					var nodes = MiniYaml.FromFile(metaPath);
					var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
					foreach (var n in nodes)
						map[n.Key] = n.Value?.Value ?? "";

					if (map.TryGetValue("Title", out var t) && !string.IsNullOrWhiteSpace(t))
						title = t.Trim();
					if (map.TryGetValue("Description", out var d))
						description = d.Trim();
					if (map.TryGetValue("Author", out var a))
						author = a.Trim();
					if (map.TryGetValue("Version", out var v))
						version = v.Trim();
					if (map.TryGetValue("BaseMod", out var bm) && !string.IsNullOrWhiteSpace(bm))
						baseMod = bm.Trim().ToLowerInvariant();
					if (map.TryGetValue("Mode", out var m) && m.Equals("Standalone", StringComparison.OrdinalIgnoreCase))
						mode = RA2ExternalModMode.Standalone;
					if (map.TryGetValue("HdScale", out var sc)
						&& float.TryParse(sc, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedScale)
						&& parsedScale > 0f)
						hdScaleOverride = parsedScale;
				}
				catch (Exception ex)
				{
					Log.Write("debug", $"[ExternalMod] Failed to parse '{metaPath}': {ex.Message}");
				}
			}

			var topFiles = Directory.GetFiles(modDirectory, "*", SearchOption.TopDirectoryOnly);
			var mixFiles = topFiles
				.Where(f => f.EndsWith(".mix", StringComparison.OrdinalIgnoreCase))
				.OrderBy(f => GetMixPriorityKey(Path.GetFileName(f)))
				.ToList();

			var csfFiles = topFiles
				.Where(f => f.EndsWith(".csf", StringComparison.OrdinalIgnoreCase))
				.OrderBy(f => GetCsfPriorityKey(Path.GetFileName(f)))
				.ToList();

			var rulesIni = topFiles
				.Where(f => Path.GetFileName(f).StartsWith("rules", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
				.OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
				.ToList();

			var artIni = topFiles
				.Where(f => Path.GetFileName(f).StartsWith("art", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
				.OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
				.ToList();

			var soundIni = topFiles
				.Where(f => Path.GetFileName(f).StartsWith("sound", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
				.OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
				.ToList();

			var aiIni = topFiles
				.Where(f => Path.GetFileName(f).StartsWith("ai", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
				.OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
				.ToList();

			var hasHdAssets = HasAnyLooseAsset(modDirectory);
			var hasIni = rulesIni.Count > 0 || artIni.Count > 0 || soundIni.Count > 0 || aiIni.Count > 0;
			var hasMix = mixFiles.Count > 0;
			var hasCsf = csfFiles.Count > 0;

			if (!hasMeta && !hasIni && !hasMix && !hasCsf && !hasHdAssets)
				return null;

			// Auto-infer BaseMod if not specified in mod-meta.yaml
			if (!hasMeta || baseMod == "any")
			{
				var topFileNames = Directory.GetFiles(modDirectory, "*", SearchOption.TopDirectoryOnly)
					.Select(Path.GetFileName)
					.Where(n => !string.IsNullOrEmpty(n))
					.ToList();

				var isYrSpecific = rulesIni.Any(f => Path.GetFileName(f).Contains("mo", StringComparison.OrdinalIgnoreCase)
						|| Path.GetFileName(f).Contains("md", StringComparison.OrdinalIgnoreCase))
					|| mixFiles.Any(f => Path.GetFileName(f).Contains("mo", StringComparison.OrdinalIgnoreCase)
						|| Path.GetFileName(f).Contains("md", StringComparison.OrdinalIgnoreCase))
					|| csfFiles.Any(f => Path.GetFileName(f).Contains("mo", StringComparison.OrdinalIgnoreCase)
						|| Path.GetFileName(f).Contains("md", StringComparison.OrdinalIgnoreCase))
					|| topFileNames.Any(n => n.Equals("ares.dll", StringComparison.OrdinalIgnoreCase)
						|| n.Equals("phobos.dll", StringComparison.OrdinalIgnoreCase)
						|| n.Equals("syringe.exe", StringComparison.OrdinalIgnoreCase)
						|| n.StartsWith("cncnet5", StringComparison.OrdinalIgnoreCase)
						|| n.StartsWith("gamemd", StringComparison.OrdinalIgnoreCase));

				if (isYrSpecific)
					baseMod = "yr";
			}

			return new RA2ExternalModInfo
			{
				Id = id,
				DirectoryPath = modDirectory,
				Title = title,
				Description = description,
				Author = author,
				Version = version,
				BaseMod = baseMod,
				Mode = mode,
				HdScaleOverride = hdScaleOverride,
				HasMetaYaml = hasMeta,
				HasIniRules = hasIni,
				HasMixArchives = hasMix,
				HasCsfStrings = hasCsf,
				HasHdAssets = hasHdAssets,
				MixFiles = mixFiles,
				CsfFiles = csfFiles,
				RulesIniFiles = rulesIni,
				ArtIniFiles = artIni,
				SoundIniFiles = soundIni,
				AiIniFiles = aiIni
			};
		}

		static bool HasAnyLooseAsset(string modDirectory)
		{
			try
			{
				foreach (var file in Directory.EnumerateFiles(modDirectory, "*", SearchOption.AllDirectories))
				{
					var ext = Path.GetExtension(file);
					if (HdAssetExtensions.Contains(ext))
						return true;
				}
			}
			catch
			{
				// Ignore inaccessible subdirs.
			}

			return false;
		}

		/// <summary>
		/// Returns a sort tuple so lower-priority MIX files mount FIRST and higher-priority MIX files mount LAST
		/// (matching OpenRA FileSystem.GetFromCache LastOrDefault semantics and RA2/YR/Ares priority order).
		/// </summary>
		public static (int Tier, int SubTier, int Number, string Name) GetMixPriorityKey(string filename)
		{
			var name = (filename ?? "").ToLowerInvariant();

			var expandMatch = ExpandMixPattern.Match(name);
			if (expandMatch.Success)
			{
				var tag = expandMatch.Groups[1].Value;
				var num = int.TryParse(expandMatch.Groups[2].Value, out var n) ? n : 0;
				var subTier = tag switch
				{
					"" => 1,      // expand01..99
					"md" => 2,    // expandmd01..99
					_ => 3        // expandmo01..99 or other mod expand archives
				};

				return (4, subTier, num, name);
			}

			var elocalMatch = ElocalMixPattern.Match(name);
			if (elocalMatch.Success)
			{
				var num = int.TryParse(elocalMatch.Groups[2].Value, out var n) ? n : 0;
				return (3, 0, num, name);
			}

			var ecacheMatch = EcacheMixPattern.Match(name);
			if (ecacheMatch.Success)
			{
				var num = int.TryParse(ecacheMatch.Groups[2].Value, out var n) ? n : 0;
				return (2, 0, num, name);
			}

			return (1, 0, 0, name);
		}

		static (int Tier, string Name) GetCsfPriorityKey(string filename)
		{
			var name = (filename ?? "").ToLowerInvariant();
			if (name == "ra2.csf")
				return (1, name);
			if (name == "ra2md.csf")
				return (2, name);
			if (name.Contains("mo"))
				return (4, name);
			return (3, name);
		}

		public static bool IsExternalModPackage(IReadOnlyPackage package)
		{
			return package != null && activeModPackages.Contains(package);
		}

		public static void Reset()
		{
			appliedModData = null;
			ActiveMod = null;
			ActiveModFingerprint = "";
			RA2SideRegistry.Reset();
			RA2ModAiCompiler.Reset();
			LastMountReport = null;
			activeModPackagesOrdered.Clear();
			activeModPackages.Clear();
			ActiveStrings = new RA2CsfStringTable();
			RA2IniModLoader.Reset();
		}

		/// <summary>
		/// Applies the currently selected external mod (from Game.Settings.Game.ExternalMod) onto ModData.ModFiles
		/// and builds the layered CSF string table. Idempotent per ModData instance.
		/// </summary>
		public static RA2ExternalModMountReport ApplyActiveMod(ModData modData, string explicitModId = null)
		{
			if (modData == null)
				return null;

			if (ReferenceEquals(appliedModData, modData) && explicitModId == null)
				return LastMountReport;

			appliedModData = modData;
			activeModPackagesOrdered.Clear();
			activeModPackages.Clear();
			activeModHdRasterFiles.Clear();
			ActiveMod = null;

			var requestedId = explicitModId ?? Game.Settings?.Game?.ExternalMod;
			RA2ExternalModInfo targetMod = null;

			if (!string.IsNullOrWhiteSpace(requestedId))
			{
				if (Directory.Exists(requestedId))
					targetMod = InspectModDirectory(requestedId);
				else
					targetMod = DiscoverMods().FirstOrDefault(m => m.Id.Equals(requestedId.Trim(), StringComparison.OrdinalIgnoreCase));

				if (targetMod == null)
				{
					Log.Write("debug", $"[ExternalMod] Requested external mod '{requestedId}' was not found in Content/mods/. Falling back to base game.");
				}
				else if (!targetMod.SupportsBaseMod(modData.Manifest.Id))
				{
					Log.Write("debug", $"[ExternalMod] Skipping external mod '{targetMod.Id}' (BaseMod={targetMod.BaseMod}) because active game is '{modData.Manifest.Id}'. Running vanilla '{modData.Manifest.Id}'.");
					targetMod = null;
				}
			}

			var report = targetMod != null
				? MountExternalMod(modData, targetMod)
				: BuildBaseOnlyReport(modData);

			LastMountReport = report;
			return report;
		}

		static RA2ExternalModMountReport BuildBaseOnlyReport(ModData modData)
		{
			ActiveModFingerprint = "";
			RA2SideRegistry.Reset();
			RA2ModAiCompiler.Reset();
			modData?.Manifest?.SetExternalModIdentity("", "");
			modData?.RefreshIntegrity();
			var loadedCsf = new List<string>();
			ActiveStrings = LoadLayeredCsfStrings(modData.DefaultFileSystem, null, loadedCsf);
			return new RA2ExternalModMountReport
			{
				Mod = null,
				MountedPackages = Array.Empty<string>(),
				LoadedCsfSources = loadedCsf,
				TotalCsfStrings = ActiveStrings.Count
			};
		}

		static void TrackActivePackage(IReadOnlyPackage pkg)
		{
			if (pkg != null && activeModPackages.Add(pkg))
			{
				activeModPackagesOrdered.Add(pkg);

				// Pre-index any HD .png/.dds raster files in non-MIX packages once at mount time
				// so SequenceSet / DefaultTileCache never waste millions of MIX CRC probes on non-HD mods.
				var pkgName = pkg.Name ?? "";
				if (!pkgName.EndsWith(".mix", StringComparison.OrdinalIgnoreCase)
					&& !pkgName.StartsWith("compiled-ini", StringComparison.OrdinalIgnoreCase))
				{
					try
					{
						foreach (var entry in pkg.Contents)
						{
							if (entry.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
								|| entry.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
							{
								activeModHdRasterFiles.Add(entry.Replace('\\', '/'));
								activeModHdRasterFiles.Add(Path.GetFileName(entry));
							}
						}
					}
					catch
					{
						// Ignore unreadable package enumerations
					}
				}
			}
		}

		public static RA2ExternalModMountReport MountExternalMod(ModData modData, RA2ExternalModInfo mod)
		{
			if (modData == null)
				throw new ArgumentNullException(nameof(modData));
			if (mod == null)
				throw new ArgumentNullException(nameof(mod));

			var fs = modData.ModFiles;
			var mountedNames = new List<string>();
			activeModPackagesOrdered.Clear();
			activeModPackages.Clear();
			activeModHdRasterFiles.Clear();

			var orderedMixes = mod.MixFiles
				.OrderBy(f => GetMixPriorityKey(Path.GetFileName(f)))
				.ToList();

			var mixParentFolder = new Folder(mod.DirectoryPath);
			foreach (var mixPath in orderedMixes)
			{
				try
				{
					var mixName = Path.GetFileName(mixPath);
					var ownedPkg = mixParentFolder.OpenPackage(mixName, fs);
					if (ownedPkg == null)
					{
						Log.Write("debug", $"[ExternalMod] Skipping unsupported archive '{mixPath}'.");
						continue;
					}

					fs.Mount(ownedPkg);
					TrackActivePackage(ownedPkg);
					mountedNames.Add(mixName);

					// Mount known nested MIX sub-archives inside this mod MIX (e.g. localmo.mix, cameomo.mix, etc.)
					MountNestedMixes(fs, ownedPkg, mixName, mountedNames);
				}
				catch (Exception ex)
				{
					Log.Write("debug", $"[ExternalMod] Failed to mount archive '{mixPath}': {ex.Message}");
				}
			}

			foreach (var relSub in LooseAssetSubdirectories)
			{
				var subPath = Path.Combine(mod.DirectoryPath, relSub.Replace('/', Path.DirectorySeparatorChar));
				if (!Directory.Exists(subPath))
					continue;

				var subFolder = new Folder(subPath);
				fs.Mount(subFolder);
				TrackActivePackage(subFolder);
				mountedNames.Add($"{mod.Id}/{relSub}/");
			}

			var rootFolder = new Folder(mod.DirectoryPath);
			fs.Mount(rootFolder);
			TrackActivePackage(rootFolder);
			mountedNames.Add($"{mod.Id}/");
			foreach (var bagFile in Directory.EnumerateFiles(mod.DirectoryPath, "*.bag", SearchOption.TopDirectoryOnly))
			{
				var bagName = Path.GetFileName(bagFile);
				try
				{
					var bagPkg = rootFolder.OpenPackage(bagName, fs);
					if (bagPkg != null)
					{
						fs.Mount(bagPkg);
						TrackActivePackage(bagPkg);
						mountedNames.Add($"{mod.Id}/{bagName}");
					}
				}
				catch { }
			}

			ActiveMod = mod;

			var loadedCsf = new List<string>();
			ActiveStrings = LoadLayeredCsfStrings(fs, mod, loadedCsf);

			RA2CompiledIniBundle compiled = null;
			if (mod.HasIniRules || mod.HasMixArchives)
			{
				compiled = RA2IniModLoader.CompileAndApplyExternalMod(modData, mod, ActiveStrings);
				if (compiled != null)
					mountedNames.Add($"compiled-ini[{compiled.Mode}:{(compiled.FromCache ? "cache" : "fresh")}:{compiled.ContentHash[..8]}]");
			}

			ActiveModFingerprint = ComputeExternalModFingerprint(mod, compiled);
			modData.Manifest.SetExternalModIdentity(mod.Id, ActiveModFingerprint);
			modData.RefreshIntegrity();

			Log.Write("debug", $"[ExternalMod] Mounted '{mod.Title}' ({mod.Id}) [hash={ActiveModFingerprint[..Math.Min(12, ActiveModFingerprint.Length)]}]: {mountedNames.Count} package(s), {ActiveStrings.Count} CSF string(s).");

			return new RA2ExternalModMountReport
			{
				Mod = mod,
				MountedPackages = mountedNames,
				LoadedCsfSources = loadedCsf,
				TotalCsfStrings = ActiveStrings.Count
			};
		}

		public static string ComputeExternalModFingerprint(RA2ExternalModInfo mod, RA2CompiledIniBundle compiled = null)
		{
			if (mod == null)
				return "";

			using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
			void Feed(string s)
			{
				var b = Encoding.UTF8.GetBytes(s ?? "");
				sha.AppendData(BitConverter.GetBytes(b.Length));
				sha.AppendData(b);
			}

			Feed("ra2-extmod-v1");
			Feed(mod.Id.ToLowerInvariant());
			Feed(mod.Mode.ToString());
			Feed(compiled?.ContentHash ?? "");

			// Include deterministic MIX + CSF file fingerprints so non-INI HD/data mods also verify identically in multiplayer
			foreach (var mixPath in (mod.MixFiles ?? Array.Empty<string>()).OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase))
			{
				var fi = new FileInfo(mixPath);
				Feed($"mix:{fi.Name.ToLowerInvariant()}:{(fi.Exists ? fi.Length : 0)}");
			}

			foreach (var csfPath in (mod.CsfFiles ?? Array.Empty<string>()).OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase))
			{
				if (File.Exists(csfPath))
				{
					Feed($"csf:{Path.GetFileName(csfPath).ToLowerInvariant()}");
					sha.AppendData(File.ReadAllBytes(csfPath));
				}
			}

			return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
		}

		static void MountNestedMixes(OpenRA.FileSystem.FileSystem fs, IReadOnlyPackage parentMix, string parentName, List<string> mountedNames, int depth = 0)
		{
			if (depth > 2)
				return;

			var candidates = new List<string>(NestedMixCandidates);
			var seen = new HashSet<string>(candidates, StringComparer.OrdinalIgnoreCase);
			foreach (var content in parentMix.Contents)
			{
				if ((content.EndsWith(".bag", StringComparison.OrdinalIgnoreCase)
					|| content.EndsWith(".mix", StringComparison.OrdinalIgnoreCase))
					&& seen.Add(content))
				{
					candidates.Add(content);
				}
			}

			foreach (var nestedName in candidates)
			{
				if (!parentMix.Contains(nestedName))
					continue;

				try
				{
					var nestedPkg = parentMix.OpenPackage(nestedName, fs);
					if (nestedPkg == null)
						continue;

					fs.Mount(nestedPkg);
					TrackActivePackage(nestedPkg);
					mountedNames.Add($"{parentName}|{nestedName}");

					if (nestedName.EndsWith(".mix", StringComparison.OrdinalIgnoreCase))
						MountNestedMixes(fs, nestedPkg, $"{parentName}|{nestedName}", mountedNames, depth + 1);
				}
				catch (Exception ex)
				{
					Log.Write("debug", $"[ExternalMod] Failed to mount nested archive '{parentName}|{nestedName}': {ex.Message}");
				}
			}

			// Auto-discover & mount embedded Westwood AudioBag (.bag + GABA .idx) archives inside external mod MIX files
			// (e.g. Mental Omega's 4,961 custom voices/weapons/superweapon sounds inside expandmo96.mix & expandmo97.mix!).
			if (parentMix is MixLoader.MixFile mixFile)
			{
				try
				{
					foreach (var (bagStream, idxStream, debugName) in mixFile.FindEmbeddedAudioBags())
					{
						var bagPkg = AudioBagLoader.CreatePackageFromStreams(bagStream, idxStream, $"{parentName}|{debugName}");
						if (bagPkg != null)
						{
							fs.Mount(bagPkg);
							TrackActivePackage(bagPkg);
							mountedNames.Add($"{parentName}|{debugName}");
						}
					}
				}
				catch (Exception ex)
				{
					Log.Write("debug", $"[ExternalMod] Failed to mount embedded AudioBags in '{parentName}': {ex.Message}");
				}
			}
		}

		static RA2CsfStringTable LoadLayeredCsfStrings(IReadOnlyFileSystem fs, RA2ExternalModInfo mod, List<string> loadedSources)
		{
			var table = new RA2CsfStringTable();

			// Base RA2 then YR (later overwrites earlier)
			foreach (var baseCsf in new[] { "ra2.csf", "ra2md.csf", "ra2mo.csf" })
			{
				if (table.TryLoadFromFileSystem(fs, baseCsf, overwrite: true))
					loadedSources.Add(baseCsf);
			}

			// Any .csf inside mounted mod packages (both Contents-listed AND hash-only MIX lookup for ra2mo.csf/ra2md.csf/stringtable*.csf)
			var knownModCsfNames = new[] { "ra2.csf", "ra2md.csf", "ra2mo.csf", "stringtable00.csf", "stringtable01.csf", "stringtable02.csf" };
			foreach (var pkg in activeModPackagesOrdered)
			{
				var csfSet = new HashSet<string>(
					pkg.Contents.Where(c => c.EndsWith(".csf", StringComparison.OrdinalIgnoreCase)),
					StringComparer.OrdinalIgnoreCase);

				foreach (var probe in knownModCsfNames)
					if (pkg.Contains(probe))
						csfSet.Add(probe);

				foreach (var csfName in csfSet.OrderBy(GetCsfPriorityKey))
				{
					using var s = pkg.GetStream(csfName);
					if (s != null && table.TryLoadFromStream(s, overwrite: true))
						loadedSources.Add($"{pkg.Name}|{csfName}");
				}
			}

			// Loose .csf files in mod root take final priority
			if (mod != null)
			{
				foreach (var csfPath in mod.CsfFiles)
				{
					if (table.TryLoadFromDisk(csfPath, overwrite: true))
						loadedSources.Add(Path.GetFileName(csfPath));
				}
			}

			// Built-in fallbacks when YR langmd.mix is absent
			table.SetFallback("Name:YuriCountry", "Yuri");
			table.SetFallback("Name:YURIPR", "Yuri Prime");
			table.SetFallback("LoadBrief:YuriCountry", "Yuri uses mind-control and genetic mutation to corrupt the battlefield. His special units can seize the forces and structures of his enemies.");

			return table;
		}
	}
}
