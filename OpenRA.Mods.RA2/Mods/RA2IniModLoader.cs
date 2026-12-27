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
using System.Text;
using OpenRA.FileSystem;
using OpenRA.Mods.RA2.FileFormats;
using OpenRA.Mods.RA2.FileFormats.Mpr;

namespace OpenRA.Mods.RA2.Mods
{
	public sealed class RA2IniCompilationOptions
	{
		public string BaseModId { get; init; } = "yr";
		public RA2ExternalModMode Mode { get; init; } = RA2ExternalModMode.Overlay;
		public bool EnableCache { get; init; } = true;
		public string CustomCacheRoot { get; init; }
		public Action<string> LogWarning { get; init; }
	}

	/// <summary>
	/// Full in-memory RA2 / Yuri's Revenge INI mod compiler (rules*.ini + art*.ini + sound*.ini -> OpenRA MiniYamlNode).
	/// Extends MprRulesOverrideMapper with full type-list parsing, Actor/Weapon/Projectile/Warhead synthesis,
	/// Overlay and Standalone modes, and deterministic SHA-256 caching.
	/// </summary>
	public static partial class RA2IniModLoader
	{
		static readonly string[] ArmorOrder =
		{
			"None", "Flak", "Plate", "Light", "Medium", "Heavy", "Wood", "Steel", "Concrete", "Drone", "Rocket"
		};

		static readonly Dictionary<string, string> ArmorMap = new(StringComparer.OrdinalIgnoreCase)
		{
			{ "none", "None" },
			{ "flak", "Flak" },
			{ "plate", "Plate" },
			{ "light", "Light" },
			{ "medium", "Medium" },
			{ "heavy", "Heavy" },
			{ "wood", "Wood" },
			{ "steel", "Steel" },
			{ "concrete", "Concrete" },
			{ "special_1", "Drone" },
			{ "drone", "Drone" },
			{ "special_2", "Rocket" },
			{ "rocket", "Rocket" }
		};

		static readonly Dictionary<string, string> PrerequisiteMap = new(StringComparer.OrdinalIgnoreCase)
		{
			{ "power", "power" },
			{ "barracks", "barracks" },
			{ "proc", "refinery" },
			{ "refinery", "refinery" },
			{ "radar", "radar" },
			{ "factory", "factory" },
			{ "weap", "factory" },
			{ "tech", "gatech" },
			{ "gacnst", "structures.allies" },
			{ "nacnst", "structures.soviets" },
			{ "yacnst", "structures.yuri" }
		};

		static readonly Dictionary<string, string> OwnerFactionMap = new(StringComparer.OrdinalIgnoreCase)
		{
			{ "Americans", "america" },
			{ "America", "america" },
			{ "British", "england" },
			{ "England", "england" },
			{ "French", "france" },
			{ "France", "france" },
			{ "Germans", "germany" },
			{ "Germany", "germany" },
			{ "Alliance", "korea" },
			{ "Korea", "korea" },
			{ "Confederation", "cuba" },
			{ "Cuba", "cuba" },
			{ "Africans", "libya" },
			{ "Libya", "libya" },
			{ "Arabs", "iraq" },
			{ "Iraq", "iraq" },
			{ "Russians", "russia" },
			{ "Russia", "russia" },
			{ "YuriCountry", "yuri" },
			{ "Yuri", "yuri" }
		};

		// Core base YAML files retained even in Standalone (Total Conversion) mode so World/Player/Templates remain valid.
		static readonly HashSet<string> StandaloneCoreRulesFiles = new(StringComparer.OrdinalIgnoreCase)
		{
			"proxy-actors.yaml",
			"misc.yaml",
			"ai.yaml",
			"player.yaml",
			"world.yaml",
			"yuri-world.yaml",
			"palettes.yaml",
			"yuri-palettes.yaml",
			"defaults.yaml",
			"yuri-defaults.yaml",
			"bridges.yaml",
			"trees.yaml",
			"civilian-props.yaml"
		};

		static readonly HashSet<string> StandaloneCoreSequenceFiles = new(StringComparer.OrdinalIgnoreCase)
		{
			"defaults.yaml",
			"misc.yaml",
			"yuri-misc.yaml",
			"bridges.yaml",
			"trees.yaml",
			"civilian-props.yaml"
		};

		static readonly HashSet<string> StandaloneCoreWeaponFiles = new(StringComparer.OrdinalIgnoreCase)
		{
			"defaults.yaml"
		};

		public static RA2CompiledIniBundle LastCompiledBundle { get; private set; }

		public static void Reset()
		{
			LastCompiledBundle = null;
			RA2SideRegistry.Reset();
		}

		/// <summary>
		/// Compiles the active external mod's INI files (if any), mounts the compiled virtual YAML package onto
		/// ModData.ModFiles, and registers the compiled layers on ModData.Manifest before Ruleset.LoadDefaults runs.
		/// </summary>
		public static RA2CompiledIniBundle CompileAndApplyExternalMod(
			ModData modData,
			RA2ExternalModInfo mod,
			RA2CsfStringTable strings = null,
			string customCacheRoot = null,
			Action<string> logWarning = null)
		{
			if (modData == null || mod == null || (!mod.HasIniRules && !mod.HasMixArchives))
				return null;

			var inputs = CollectExternalModIniInputs(modData.DefaultFileSystem, mod);
			if (inputs.RulesDocs.Count == 0 && inputs.ArtDocs.Count == 0 && inputs.SoundDocs.Count == 0 && inputs.AiDocs.Count == 0)
				return null;

			var options = new RA2IniCompilationOptions
			{
				BaseModId = modData.Manifest.Id,
				Mode = mod.Mode,
				EnableCache = true,
				CustomCacheRoot = customCacheRoot,
				LogWarning = logWarning ?? (msg => Log.Write("debug", msg))
			};

			var bundle = CompileDocuments(
				modData,
				inputs.RulesDocs,
				inputs.ArtDocs,
				inputs.SoundDocs,
				inputs.RawInputsForHash,
				strings ?? RA2ExternalModManager.ActiveStrings,
				options,
				inputs.AiDocs);

			if (bundle == null)
				return null;

			if (bundle.FromCache && inputs.AiDocs.Count > 0)
				RA2ModAiCompiler.ParseAiIni(inputs.AiDocs);

			ApplyCompiledBundleToModData(modData, bundle);
			LastCompiledBundle = bundle;
			return bundle;
		}

		public static void ApplyCompiledBundleToModData(ModData modData, RA2CompiledIniBundle bundle)
		{
			if (modData == null || bundle == null)
				return;

			if (bundle.FactionsYaml is { Length: > 0 })
				RA2SideRegistry.RegisterCompiledFactions(RA2CompiledFactionData.DeserializeFromBytes(bundle.FactionsYaml));
			else
				RA2SideRegistry.Reset();

			var entries = bundle.ToPackageEntries();
			if (entries.Count == 0)
				return;

			var pkg = new RA2CompiledModPackage($"ra2-compiled-mod-{bundle.ContentHash[..Math.Min(12, bundle.ContentHash.Length)]}", entries);
			modData.ModFiles.Mount(pkg);

			var m = modData.Manifest;
			string[] MergeList(string[] baseList, string virtualFile, HashSet<string> standaloneCoreWhitelist)
			{
				var hasVirtual = entries.ContainsKey(virtualFile);
				if (bundle.Mode == RA2ExternalModMode.Overlay)
				{
					if (!hasVirtual)
						return baseList;

					return baseList.Where(x => !x.Equals(virtualFile, StringComparison.OrdinalIgnoreCase))
						.Append(virtualFile)
						.ToArray();
				}

				// Standalone mode: retain only core templates/world/palettes + append compiled mod definitions
				var kept = standaloneCoreWhitelist != null
					? baseList.Where(p => standaloneCoreWhitelist.Contains(Path.GetFileName(p))).ToList()
					: new List<string>();

				if (hasVirtual)
					kept.Add(virtualFile);

				return kept.ToArray();
			}

			m.ApplyCompiledModLayers(
				MergeList(m.Rules, RA2CompiledIniBundle.RulesVirtualPath, StandaloneCoreRulesFiles),
				MergeList(m.Weapons, RA2CompiledIniBundle.WeaponsVirtualPath, StandaloneCoreWeaponFiles),
				MergeList(m.Sequences, RA2CompiledIniBundle.SequencesVirtualPath, StandaloneCoreSequenceFiles),
				MergeList(m.ModelSequences, RA2CompiledIniBundle.ModelSequencesVirtualPath, null),
				MergeList(m.Voices, RA2CompiledIniBundle.VoicesVirtualPath, null),
				MergeList(m.Notifications, RA2CompiledIniBundle.NotificationsVirtualPath, null));
		}

		sealed class CollectedIniInputs
		{
			public List<MprIniDocument> RulesDocs { get; } = new();
			public List<MprIniDocument> ArtDocs { get; } = new();
			public List<MprIniDocument> SoundDocs { get; } = new();
			public List<MprIniDocument> AiDocs { get; } = new();
			public List<(string Name, byte[] Bytes)> RawInputsForHash { get; } = new();
		}

		static readonly string[] KnownMixRulesIni = { "rules.ini", "rulesmd.ini", "rulesmo.ini" };
		static readonly string[] KnownMixArtIni = { "art.ini", "artmd.ini", "artmo.ini" };
		static readonly string[] KnownMixSoundIni = { "sound.ini", "soundmd.ini", "soundmo.ini" };
		static readonly string[] KnownMixAiIni = { "ai.ini", "aimd.ini", "aimo.ini" };

		static CollectedIniInputs CollectExternalModIniInputs(IReadOnlyFileSystem fs, RA2ExternalModInfo mod)
		{
			var result = new CollectedIniInputs();

			// Discover INI files packed inside mounted external mod .mix archives (works even for hash-only MIX without XCC database!)
			var modPackages = RA2ExternalModManager.ActiveModPackages;
			void LoadFromModPackages(string[] probeNames, string filePrefix, List<MprIniDocument> target, string categoryPrefix)
			{
				// Map filename -> highest-priority mod package bytes (later packages override earlier)
				var winningBytes = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
				foreach (var pkg in modPackages)
				{
					// Skip raw Folder packages here; loose files in mod root are loaded in Step 2 with highest priority
					if (pkg is Folder)
						continue;

					var candidates = new HashSet<string>(
						pkg.Contents.Where(c => c.StartsWith(filePrefix, StringComparison.OrdinalIgnoreCase) && c.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)),
						StringComparer.OrdinalIgnoreCase);

					foreach (var probe in probeNames)
						if (pkg.Contains(probe))
							candidates.Add(probe);

					foreach (var name in candidates)
					{
						using var s = pkg.GetStream(name);
						if (s == null)
							continue;
						var data = s.ReadAllBytes();
						if (data.Length > 0)
							winningBytes[name] = data;
					}
				}

				foreach (var kv in winningBytes.OrderBy(k => GetIniPriorityKey(k.Key)))
				{
					result.RawInputsForHash.Add(($"{categoryPrefix}:mix:{kv.Key}", kv.Value));
					using var ms = new MemoryStream(kv.Value, writable: false);
					var doc = ParseIniWithIncludes(ms, mod.DirectoryPath, fs, result.RawInputsForHash, categoryPrefix, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { kv.Key });
					target.Add(doc);
				}
			}

			LoadFromModPackages(KnownMixRulesIni, "rules", result.RulesDocs, "rules");
			LoadFromModPackages(KnownMixArtIni, "art", result.ArtDocs, "art");
			LoadFromModPackages(KnownMixSoundIni, "sound", result.SoundDocs, "sound");
			LoadFromModPackages(KnownMixAiIni, "ai", result.AiDocs, "ai");

			void LoadOrderedIniFiles(IEnumerable<string> paths, List<MprIniDocument> target, string categoryPrefix)
			{
				if (paths == null)
					return;

				foreach (var path in paths.OrderBy(p => GetIniPriorityKey(Path.GetFileName(p))))
				{
					if (!File.Exists(path))
						continue;

					var bytes = File.ReadAllBytes(path);
					var name = Path.GetFileName(path);
					result.RawInputsForHash.Add(($"{categoryPrefix}:{name}", bytes));
					using var ms = new MemoryStream(bytes, writable: false);
					var doc = ParseIniWithIncludes(ms, Path.GetDirectoryName(path), fs, result.RawInputsForHash, categoryPrefix, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name });
					target.Add(doc);
				}
			}

			LoadOrderedIniFiles(mod.RulesIniFiles, result.RulesDocs, "rules");
			LoadOrderedIniFiles(mod.ArtIniFiles, result.ArtDocs, "art");
			LoadOrderedIniFiles(mod.SoundIniFiles, result.SoundDocs, "sound");
			LoadOrderedIniFiles(mod.AiIniFiles, result.AiDocs, "ai");

			return result;
		}

		static (int Tier, string Name) GetIniPriorityKey(string filename)
		{
			var n = (filename ?? "").ToLowerInvariant();
			if (n is "rules.ini" or "art.ini" or "sound.ini")
				return (1, n);
			if (n is "rulesmd.ini" or "artmd.ini" or "soundmd.ini")
				return (2, n);
			if (n is "rulesmo.ini" or "artmo.ini" or "soundmo.ini")
				return (3, n);
			return (4, n);
		}

		/// <summary>
		/// Parses an INI stream and resolves Ares/Mental Omega [#include] sections recursively.
		/// </summary>
		public static MprIniDocument ParseIniWithIncludes(
			Stream stream,
			string baseDirectory,
			IReadOnlyFileSystem fs,
			List<(string Name, byte[] Bytes)> hashCollector = null,
			string hashPrefix = "inc",
			HashSet<string> visited = null)
		{
			visited ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var doc = MprIniReader.Parse(stream);
			var includeSec = doc.GetSectionOrNull("#include");
			if (includeSec == null || includeSec.Entries.Count == 0)
				return doc;

			var merged = new List<MprIniDocument> { doc };
			foreach (var entry in includeSec.Entries)
			{
				var incFile = entry.Value?.Trim();
				if (string.IsNullOrWhiteSpace(incFile) || !visited.Add(incFile))
					continue;

				byte[] bytes = null;
				if (!string.IsNullOrEmpty(baseDirectory))
				{
					var diskPath = Path.Combine(baseDirectory, incFile);
					if (File.Exists(diskPath))
						bytes = File.ReadAllBytes(diskPath);
				}

				if (bytes == null && fs != null && fs.TryOpen(incFile, out var vfsStream))
				{
					using (vfsStream)
						bytes = vfsStream.ReadAllBytes();
				}

				if (bytes == null)
					continue;

				hashCollector?.Add(($"{hashPrefix}:{incFile}", bytes));
				using var ms = new MemoryStream(bytes, writable: false);
				merged.Add(ParseIniWithIncludes(ms, baseDirectory, fs, hashCollector, hashPrefix, visited));
			}

			return MergeIniDocuments(merged);
		}

		public static MprIniDocument MergeIniDocuments(IReadOnlyList<MprIniDocument> docs)
		{
			if (docs == null || docs.Count == 0)
				return new MprIniDocument();
			if (docs.Count == 1)
				return docs[0];

			var merged = new MprIniDocument();
			foreach (var doc in docs)
			{
				if (doc == null)
					continue;

				foreach (var sec in doc.Sections)
				{
					var target = merged.GetOrAddSection(sec.Name);
					foreach (var entry in sec.Entries)
						target.Add(entry.Key, entry.Value, entry.LineNumber);
				}
			}

			return merged;
		}

		/// <summary>
		/// Compiles rules/art/sound INI documents into deterministic OpenRA MiniYaml byte buffers (with SHA-256 caching).
		/// </summary>
		public static RA2CompiledIniBundle CompileDocuments(
			ModData modData,
			IReadOnlyList<MprIniDocument> rulesDocs,
			IReadOnlyList<MprIniDocument> artDocs,
			IReadOnlyList<MprIniDocument> soundDocs,
			IReadOnlyList<(string Name, byte[] Bytes)> rawHashInputs,
			RA2CsfStringTable strings,
			RA2IniCompilationOptions options,
			IReadOnlyList<MprIniDocument> aiDocs = null)
		{
			options ??= new RA2IniCompilationOptions();
			var hashInputs = new List<(string Name, byte[] Bytes)>(rawHashInputs ?? Array.Empty<(string, byte[])>());
			var fsForHash = modData?.DefaultFileSystem;
			if (fsForHash != null && modData.Manifest != null)
			{
				foreach (var baseFile in (modData.Manifest.Rules ?? Array.Empty<string>())
					.Concat(modData.Manifest.Weapons ?? Array.Empty<string>()))
				{
					if (string.IsNullOrWhiteSpace(baseFile)
						|| baseFile.Equals(RA2CompiledIniBundle.RulesVirtualPath, StringComparison.OrdinalIgnoreCase)
						|| baseFile.Equals(RA2CompiledIniBundle.WeaponsVirtualPath, StringComparison.OrdinalIgnoreCase))
						continue;

					if (fsForHash.TryOpen(baseFile, out var bs))
					{
						using (bs)
							hashInputs.Add(("__base__:" + baseFile, bs.ReadAllBytes()));
					}
				}
			}

			var contentHash = RA2IniModCache.ComputeInputHash(
				options.BaseModId,
				options.Mode,
				hashInputs);

			if (options.EnableCache && RA2IniModCache.TryLoad(contentHash, options.Mode, out var cached, options.CustomCacheRoot))
			{
				options.LogWarning?.Invoke($"[IniModLoader] Loaded compiled INI bundle from SHA-256 cache ({contentHash[..12]}).");
				return cached;
			}

			var fs = modData.DefaultFileSystem;
			var catalog = MprRulesCatalog.ForFileSystem(fs);
			var mergedRules = MergeIniDocuments(rulesDocs);
			var artIndex = RA2ArtIniIndex.Parse(artDocs);
			var soundIndex = RA2SoundIniIndex.Parse(soundDocs);

			// Collect existing YAML keys so Overlay mode only synthesizes truly new definitions and never collides.
			var existingSequences = CollectTopLevelYamlKeys(fs, modData.Manifest.Sequences);
			var existingSequenceIcons = CollectSequenceIconFilenames(fs, modData.Manifest.Sequences);
			var existingModels = CollectTopLevelYamlKeys(fs, modData.Manifest.ModelSequences);
			var existingVoices = CollectTopLevelYamlKeys(fs, modData.Manifest.Voices);
			var mergedBaseRules = LoadMergedBaseRules(fs, modData.Manifest.Rules);
			var baseActorRenderImages = CollectBaseActorRenderImages(mergedBaseRules);
			var baseActorsWithBuildable = CollectActorsWithTrait(mergedBaseRules, "Buildable");
			var baseActorsWithFreeActor = CollectActorsWithTrait(mergedBaseRules, "FreeActor");
			var baseSupportPowerTraitsByActor = CollectBaseSupportPowerTraits(mergedBaseRules);
			var baseBuildingDimensions = CollectBaseBuildingDimensions(mergedBaseRules);
			var baseOverlayTraitsByActor = CollectBaseOverlayTraits(mergedBaseRules);
			var baseFactionKeysByInternal = CollectBaseFactionKeys(mergedBaseRules);
			var baseActorsWithIdleOverlay = CollectActorsWithTrait(mergedBaseRules, "WithIdleOverlay");
			foreach (var a in CollectActorsWithTrait(mergedBaseRules, "WithActiveAnimation"))
				baseActorsWithIdleOverlay.Add(a);
			foreach (var a in CollectActorsWithTrait(mergedBaseRules, "WithSuperweaponAnimation"))
				baseActorsWithIdleOverlay.Add(a);
			var baseVoxelTurretBuildings = CollectActorsWithTrait(mergedBaseRules, "WithVoxelTurret");
			var baseBuildings = CollectActorsWithTrait(mergedBaseRules, "Building");
			foreach (var a in CollectActorsWithTrait(mergedBaseRules, "WithRa2VoxelUnit"))
				if (baseBuildings.Contains(a))
					baseVoxelTurretBuildings.Add(a);
			foreach (var a in baseVoxelTurretBuildings)
				baseActorsWithIdleOverlay.Add(a);
			foreach (var a in CollectActorsWithTrait(mergedBaseRules, "WithRa2AimedTurret"))
				baseActorsWithIdleOverlay.Add(a);

			var infantryTypes = ReadTypeList(mergedRules, "InfantryTypes");
			var vehicleTypes = ReadTypeList(mergedRules, "VehicleTypes");
			var buildingTypes = ReadTypeList(mergedRules, "BuildingTypes");
			var aircraftTypes = ReadTypeList(mergedRules, "AircraftTypes");
			var superWeaponTypes = ReadTypeList(mergedRules, "SuperWeaponTypes");
			var animationTypes = ReadTypeList(mergedRules, "Animations");
			var warheadTypes = ReadTypeList(mergedRules, "Warheads");
			var weaponListTypes = ReadTypeList(mergedRules, "Weapons")
				.Concat(ReadTypeList(mergedRules, "WeaponTypes"))
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.ToList();

			var isFullRulesetMod = buildingTypes.Count >= 100
				&& infantryTypes.Count >= 30
				&& vehicleTypes.Count >= 30
				&& mergedRules.GetSectionOrNull("GACNST") != null
				&& mergedRules.GetSectionOrNull("GAPOWR") != null;

			var customArmorMap = BuildCustomArmorMap(mergedRules);
			var factionCtx = ParseDynamicFactions(mergedRules, strings, options.BaseModId);

			// Parse Ares [GenericPrerequisites] section (e.g. POWER=GAPOWR,NAPOWR,YAPOWR,FAPOWR)
			var genPrereqSec = mergedRules.GetSectionOrNull("GenericPrerequisites");
			if (genPrereqSec != null)
			{
				foreach (var entry in genPrereqSec.Entries)
				{
					var gpKey = entry.Key?.Trim();
					if (string.IsNullOrWhiteSpace(gpKey) || string.IsNullOrWhiteSpace(entry.Value))
						continue;

					var prereqToken = $"genprereq.{gpKey.ToLowerInvariant()}";
					factionCtx.GenericPrerequisites[gpKey] = prereqToken;
					foreach (var bld in entry.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
					{
						var normBld = MprMapMapper.NormalizeActorAlias(bld).ToLowerInvariant();
						if (!factionCtx.GenericPrerequisiteProviders.TryGetValue(normBld, out var list))
						{
							list = new List<string>();
							factionCtx.GenericPrerequisiteProviders[normBld] = list;
						}
						if (!list.Contains(prereqToken, StringComparer.OrdinalIgnoreCase))
							list.Add(prereqToken);
					}
				}
			}

			// Pre-scan Factory.ExplicitOnly=yes buildings and Spawns=<child> targets across all actor types
			var explicitOnlyFactories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var spawnedChildActors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var rawId in buildingTypes)
			{
				var bSec = mergedRules.GetSectionOrNull(rawId);
				if (bSec != null && IsYes(bSec.GetValueOrDefault("Factory.ExplicitOnly")))
					explicitOnlyFactories.Add(MprMapMapper.NormalizeActorAlias(rawId).ToLowerInvariant());
			}
			foreach (var rawId in infantryTypes.Concat(vehicleTypes).Concat(buildingTypes).Concat(aircraftTypes))
			{
				var aSec = mergedRules.GetSectionOrNull(rawId);
				var sp = aSec?.GetValueOrDefault("Spawns")?.Trim();
				if (!string.IsNullOrWhiteSpace(sp) && !sp.Equals("none", StringComparison.OrdinalIgnoreCase))
					spawnedChildActors.Add(MprMapMapper.NormalizeActorAlias(sp).ToLowerInvariant());
			}

			var actorNodes = new List<MiniYamlNode>();
			var weaponNodes = new List<MiniYamlNode>();
			var baseWorldTraitNodes = new List<MiniYamlNode>();
			var worldTraitNodes = new List<MiniYamlNode>();
			var playerTraitNodes = new List<MiniYamlNode>();
			var emittedActorKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var emittedWeaponKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var overriddenActorsCount = 0;

			if (options.Mode == RA2ExternalModMode.Overlay && mergedRules.Sections.Count > 0)
			{
				var overrides = MprRulesOverrideMapper.BuildOverrides(mergedRules, catalog, "external-mod-rules", options.LogWarning);
				foreach (var n in overrides.ActorRuleNodes)
				{
					actorNodes.Add(n);
					emittedActorKeys.Add(n.Key);
					overriddenActorsCount++;
				}

				if (overrides.WorldTraitNodes.Count > 0)
					worldTraitNodes.AddRange(overrides.WorldTraitNodes);

				if (overrides.BasePlayerTraitNodes.Count > 0)
					playerTraitNodes.AddRange(overrides.BasePlayerTraitNodes);

				foreach (var w in overrides.WeaponNodes)
				{
					weaponNodes.Add(w);
					emittedWeaponKeys.Add(w.Key);
				}
			}

			var compileHints = new List<RA2ActorCompileHint>();
			var voiceRequests = new List<RA2VoiceCompileRequest>();
			var aiProfiles = new List<RA2ModAiActorProfile>();
			var swIconSeqNodes = new List<MiniYamlNode>();
			var emittedSwIconKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var referencedWeapons = new HashSet<string>(weaponListTypes, StringComparer.OrdinalIgnoreCase);
			var synthesizedActorsCount = 0;

			void ProcessActorCategory(IEnumerable<string> rawIds, RA2ActorCategory defaultCategory)
			{
				var paletteOrder = 1000;
				foreach (var rawId in rawIds)
				{
					if (string.IsNullOrWhiteSpace(rawId))
						continue;

					var sec = mergedRules.GetSectionOrNull(rawId);
					if (sec == null || sec.Entries.Count == 0)
						continue;

					var normalizedId = MprMapMapper.NormalizeActorAlias(rawId).ToLowerInvariant();
					var isKnownBase = catalog.IsKnownActor(normalizedId);

					var category = defaultCategory;
					if (category == RA2ActorCategory.Vehicle && (IsYes(sec.GetValueOrDefault("Naval"))
						|| (sec.GetValueOrDefault("MovementZone") ?? "").Contains("Water", StringComparison.OrdinalIgnoreCase)))
					{
						category = RA2ActorCategory.Ship;
					}

					var hasTurret = IsYes(sec.GetValueOrDefault("Turret"));
					var isCivilian = IsYes(sec.GetValueOrDefault("Civilian"));
					var isWall = IsYes(sec.GetValueOrDefault("Wall"));
					var imageOverride = sec.GetValueOrDefault("Image");

					// Record AIBasePlanningSide= and AllowedToStartInMultiplayer= metadata for dynamic sides
					RecordActorFactionMetadata(normalizedId, sec, category, factionCtx);

					// Record AI build/combat profile for dynamic mod AI generation
					var factoryStr = (sec.GetValueOrDefault("Factory") ?? "").Trim();
					var swIdForAi = sec.GetValueOrDefault("SuperWeapon")?.Trim();
					var swSecForAi = !string.IsNullOrWhiteSpace(swIdForAi) ? mergedRules.GetSectionOrNull(swIdForAi) : null;
					var swOrderForAi = swSecForAi != null
						? $"AresSW_{new string(swIdForAi.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray())}"
						: null;
					aiProfiles.Add(new RA2ModAiActorProfile
					{
						ActorId = normalizedId,
						Category = category,
						Cost = ParseInt(sec.GetValueOrDefault("Cost"), 0),
						TechLevel = ParseInt(sec.GetValueOrDefault("TechLevel"), -1),
						BuildLimit = ParseInt(sec.GetValueOrDefault("BuildLimit"), 0),
						IsCivilian = isCivilian,
						IsConstructionYard = IsYes(sec.GetValueOrDefault("ConstructionYard")) || factionCtx.TryGetSideByConstructionYard(normalizedId, out _),
						IsRefinery = IsYes(sec.GetValueOrDefault("Refinery")),
						IsPowerPlant = ParseInt(sec.GetValueOrDefault("Power"), 0) > 0,
						IsBarracks = factoryStr.Equals("InfantryType", StringComparison.OrdinalIgnoreCase),
						IsVehicleFactory = factoryStr.Equals("UnitType", StringComparison.OrdinalIgnoreCase) && !IsYes(sec.GetValueOrDefault("Naval")),
						IsNavalFactory = factoryStr.Equals("UnitType", StringComparison.OrdinalIgnoreCase) && IsYes(sec.GetValueOrDefault("Naval")),
						IsAirFactory = factoryStr.Equals("AircraftType", StringComparison.OrdinalIgnoreCase),
						IsDefense = category == RA2ActorCategory.Building && (sec.GetValueOrDefault("BuildCat") ?? "").Equals("Combat", StringComparison.OrdinalIgnoreCase),
						IsTechBuilding = category == RA2ActorCategory.Building && ParseInt(sec.GetValueOrDefault("TechLevel"), -1) >= 4 && string.IsNullOrEmpty(factoryStr),
						IsMcv = !string.IsNullOrWhiteSpace(sec.GetValueOrDefault("DeploysInto")),
						IsHarvester = IsYes(sec.GetValueOrDefault("Harvester")),
						IsKnownBase = isKnownBase,
						SuperWeaponOrderName = swOrderForAi,
						SuperWeaponAITargeting = swSecForAi?.GetValueOrDefault("SW.AITargeting") ?? "Offensive"
					});

					var compileHint = new RA2ActorCompileHint
					{
						ActorId = normalizedId,
						Category = category,
						ArtImageOverride = imageOverride,
						HasTurret = hasTurret,
						IsCivilian = isCivilian,
						IsWall = isWall,
						IsGate = IsYes(sec.GetValueOrDefault("Gate")),
						IsUpgrade = !string.IsNullOrWhiteSpace(sec.GetValueOrDefault("PowersUpBuilding")),
						TurretAnim = sec.GetValueOrDefault("TurretAnim")?.Trim(),
						TurretAnimIsVoxel = IsYes(sec.GetValueOrDefault("TurretAnimIsVoxel"))
					};
					compileHints.Add(compileHint);

					// Collect weapon references even for base actors so newly assigned custom weapons get synthesized!
					CollectWeaponRefs(sec, referencedWeapons);

					// In Overlay mode, skip full synthesis for known base actors, but still apply tech-tree, custom weapons,
					// custom [ArmorTypes], redesigned art/foundation/voxels, vanilla SW deduplication, and Ares/Phobos traits!
					if (options.Mode == RA2ExternalModMode.Overlay && isKnownBase)
					{
						ApplyOverlayTechTreeRestrictions(normalizedId, sec, category, factionCtx, baseActorsWithBuildable, actorNodes, playerTraitNodes);
						var overlayTraits = new List<MiniYamlNode>();

						// 1. Eliminate duplicate superweapons: strip vanilla SupportPower traits from known base actors whenever
						//    this is a full-ruleset mod OR the actor overrides SuperWeapon/SuperWeapon2 in INI.
						var hasIniSw = !string.IsNullOrWhiteSpace(sec.GetValueOrDefault("SuperWeapon"))
							|| !string.IsNullOrWhiteSpace(sec.GetValueOrDefault("SuperWeapon2"));
						if ((isFullRulesetMod || hasIniSw)
							&& baseSupportPowerTraitsByActor.TryGetValue(normalizedId, out var baseSwTraits))
						{
							foreach (var oldSwTrait in baseSwTraits)
								overlayTraits.Add(new MiniYamlNode("-" + oldSwTrait, ""));
						}

						// 2. Recompute exact Buildable.Prerequisites for Overlay actors when mod uses [GenericPrerequisites] or custom factions
						//    (MprRulesOverrideMapper cannot resolve [GenericPrerequisites] like SOVTECH/ALLWEAP/SOVWEAP/ANYPLUG/ALLT2).
						if ((isFullRulesetMod || factionCtx.HasExplicitSidesOrCountries || factionCtx.GenericPrerequisites.Count > 0)
							&& baseActorsWithBuildable.Contains(normalizedId))
						{
							var tl = ParseInt(sec.GetValueOrDefault("TechLevel"), -1);
							var costVal = ParseInt(sec.GetValueOrDefault("Cost"), 0);
							var explUnbuild = IsNo(sec.GetValueOrDefault("Buildable"));
							if (tl >= 1 && tl <= 10 && costVal > 0 && !isCivilian && !explUnbuild)
							{
								var fullPrereqs = BuildPrerequisiteList(normalizedId, sec, category, tl, factionCtx, playerTraitNodes);
								var existingActorNode = actorNodes.FirstOrDefault(n => n.Key.Equals(normalizedId, StringComparison.OrdinalIgnoreCase));
								var existingBuildable = existingActorNode?.Value?.Nodes?.FirstOrDefault(n => n.Key.Equals("Buildable", StringComparison.OrdinalIgnoreCase));
								var bChildren = existingBuildable?.Value?.Nodes != null
									? new List<MiniYamlNode>(existingBuildable.Value.Nodes)
									: new List<MiniYamlNode>();

								if (fullPrereqs.Count > 0)
								{
									bChildren.RemoveAll(n => n.Key.Equals("Prerequisites", StringComparison.OrdinalIgnoreCase));
									bChildren.Add(new MiniYamlNode("Prerequisites", string.Join(", ", fullPrereqs)));
								}

								if (category == RA2ActorCategory.Building)
								{
									var bc = sec.GetValueOrDefault("BuildCat")?.Trim();
									if (!string.IsNullOrWhiteSpace(bc))
									{
										var q = bc.Equals("Combat", StringComparison.OrdinalIgnoreCase) ? "Support" : "Building";
										bChildren.RemoveAll(n => n.Key.Equals("Queue", StringComparison.OrdinalIgnoreCase));
										bChildren.Add(new MiniYamlNode("Queue", q));
									}
								}

								if (bChildren.Count > 0)
									overlayTraits.Add(new MiniYamlNode("Buildable", new MiniYaml("", bChildren)));
							}
						}

						// 3. Resolve custom [ArmorTypes] on Overlay actors (e.g. Mental Omega's 170+ custom armors)
						var rawOvArmor = sec.GetValueOrDefault("Armor")?.Trim();
						if (!string.IsNullOrEmpty(rawOvArmor))
						{
							var resolvedOvArmor = ResolveArmorType(rawOvArmor, customArmorMap);
							overlayTraits.Add(new MiniYamlNode("Armor", new MiniYaml("", new List<MiniYamlNode> { new("Type", resolvedOvArmor) })));
						}

						// 4. Handle redesigned vanilla buildings (changed Foundation or Image= pointing to a new mod SHP,
						//    e.g. GAAIRC 3x5 ggairf.shp, NARADR 2x3 ngpris.shp, NANRCT Custom, CAAIRP 3x5 cgairf.shp, NACLON ygclon.shp)
						var ovArtKey = !string.IsNullOrWhiteSpace(imageOverride) ? imageOverride.Trim() : normalizedId;
						artIndex.TryGet(ovArtKey, out var ovArt);
						if (ovArt == null && !ovArtKey.Equals(normalizedId, StringComparison.OrdinalIgnoreCase))
							artIndex.TryGet(normalizedId, out ovArt);

						if (category == RA2ActorCategory.Building && !isWall && ovArt != null)
						{
							var foundationChanged = false;
							if (ovArt.IsCustomFoundation)
							{
								foundationChanged = true;
							}
							else if (ovArt.FoundationRaw != null
								&& baseBuildingDimensions.TryGetValue(normalizedId, out var baseDim)
								&& (ovArt.FoundationW != baseDim.W || ovArt.FoundationH != baseDim.H))
							{
								foundationChanged = true;
							}

							var imgStemOv = artIndex.ResolveArtImageStem(normalizedId, imageOverride);
							var explicitNewImg = !string.IsNullOrWhiteSpace(imageOverride)
								&& !imageOverride.Trim().Equals(normalizedId, StringComparison.OrdinalIgnoreCase)
								&& !baseActorRenderImages.TryGetValue(normalizedId, out _);
							var newImgInExternalMod = explicitNewImg && fs != null
								&& ((fs.TryGetPackageContaining(imgStemOv + ".shp", out var p1, out _) && RA2ExternalModManager.IsExternalModPackage(p1))
									|| (imgStemOv.Length >= 3 && fs.TryGetPackageContaining($"{imgStemOv[0]}g{imgStemOv[2..]}.shp", out var p2, out _) && RA2ExternalModManager.IsExternalModPackage(p2)));

							if (foundationChanged)
							{
								var bw = ovArt.FoundationW;
								var bh = ovArt.FoundationH;
								overlayTraits.Add(new MiniYamlNode("Building", new MiniYaml("", new List<MiniYamlNode>
								{
									new("Dimensions", $"{bw},{bh}"),
									new("Footprint", ovArt.BuildOpenRaFootprint())
								})));
							}

							if (foundationChanged || newImgInExternalMod)
							{
								compileHint.ForceRebuildSequence = true;
								baseActorsWithIdleOverlay.Remove(normalizedId);
								if (baseActorRenderImages.TryGetValue(normalizedId, out var prevRenderImg)
									&& !prevRenderImg.Equals(normalizedId, StringComparison.OrdinalIgnoreCase))
								{
									overlayTraits.Add(new MiniYamlNode("RenderSprites", new MiniYaml("", new List<MiniYamlNode> { new("Image", normalizedId) })));
								}
								if (baseOverlayTraitsByActor.TryGetValue(normalizedId, out var oldOverlays))
								{
									foreach (var oldOv in oldOverlays)
										overlayTraits.Add(new MiniYamlNode("-" + oldOv, ""));
								}
							}
						}
						else if (category is RA2ActorCategory.Vehicle or RA2ActorCategory.Ship or RA2ActorCategory.Aircraft)
						{
							// 5. Handle redesigned vanilla voxel units (e.g. APOC -> cata.vxl, MTNK -> gtnk.vxl, SAPC -> trs.vxl)
							var vxlStemOv = artIndex.ResolveArtImageStem(normalizedId, imageOverride);
							var imageChangedToModVxl = !string.IsNullOrWhiteSpace(imageOverride)
								&& !imageOverride.Trim().Equals(normalizedId, StringComparison.OrdinalIgnoreCase)
								&& fs != null
								&& fs.TryGetPackageContaining(vxlStemOv + ".vxl", out var vp, out _)
								&& RA2ExternalModManager.IsExternalModPackage(vp);

							if (imageChangedToModVxl && !baseActorsWithIdleOverlay.Contains(normalizedId))
							{
								var vxlOvChildren = new List<MiniYamlNode>
								{
									new("Body", vxlStemOv)
								};
								if (hasTurret)
								{
									if (fs.Exists(vxlStemOv + "tur.vxl"))
										vxlOvChildren.Add(new MiniYamlNode("Turret", vxlStemOv + "tur"));
									if (fs.Exists(vxlStemOv + "barl.vxl"))
										vxlOvChildren.Add(new MiniYamlNode("Barrel", vxlStemOv + "barl"));
									if (ovArt != null && ovArt.TurretOffset != 0)
										vxlOvChildren.Add(new MiniYamlNode("TurretOffset", ovArt.TurretOffset.ToString(CultureInfo.InvariantCulture)));
								}
								overlayTraits.Add(new MiniYamlNode("WithRa2VoxelUnit", new MiniYaml("", vxlOvChildren)));
							}
						}
						else if (category == RA2ActorCategory.Infantry
							&& !normalizedId.Equals("jumpjet", StringComparison.OrdinalIgnoreCase)
							&& !string.IsNullOrWhiteSpace(imageOverride)
							&& !imageOverride.Trim().Equals(normalizedId, StringComparison.OrdinalIgnoreCase))
						{
							// 6. Handle redesigned vanilla infantry (e.g. TANY -> tanyc.shp, SNIPE -> sniped.shp, IVAN -> trst.shp)
							var infStemOv = artIndex.ResolveArtImageStem(normalizedId, imageOverride);
							if (fs != null && fs.TryGetPackageContaining(infStemOv + ".shp", out var ip, out _)
								&& RA2ExternalModManager.IsExternalModPackage(ip))
							{
								compileHint.ForceRebuildSequence = true;
							}
						}

						// Ensure every Overlay building (e.g. gapowr, napowr, nanrct, naindp, naclon) satisfies Prerequisite=<its own ID>
						if (category == RA2ActorCategory.Building && !isWall && !isCivilian)
						{
							overlayTraits.Add(new MiniYamlNode("ProvidesPrerequisite@self", new MiniYaml("", new List<MiniYamlNode>
							{
								new("Prerequisite", normalizedId)
							})));
						}

						// Apply Factory.ExplicitOnly on vanilla factories & custom Primary/Secondary weapon reassignments on vanilla actors
						if (category == RA2ActorCategory.Building && IsYes(sec.GetValueOrDefault("Factory.ExplicitOnly")))
						{
							overlayTraits.Add(new MiniYamlNode("Production", new MiniYaml("", new List<MiniYamlNode> { new("ExplicitOnly", "true") })));
						}
						if (category == RA2ActorCategory.Building && IsNo(sec.GetValueOrDefault("Refinery.UseStorage")))
						{
							overlayTraits.Add(new MiniYamlNode("Refinery", new MiniYaml("", new List<MiniYamlNode> { new("UseStorage", "false") })));
						}
						if (IsNo(sec.GetValueOrDefault("Harvester.Counted")))
						{
							overlayTraits.Add(new MiniYamlNode("Harvester", new MiniYaml("", new List<MiniYamlNode> { new("Counted", "false") })));
						}

						var customPrimary = CleanWeaponRef(sec.GetValueOrDefault("Primary"));
						if (customPrimary != null && !catalog.TryGetWeaponProfile(customPrimary, out _) && mergedRules.GetSectionOrNull(customPrimary) != null)
						{
							overlayTraits.Add(new MiniYamlNode("Armament@primary", new MiniYaml("", new List<MiniYamlNode> { new("Weapon", customPrimary) })));
						}

						var customSecondary = CleanWeaponRef(sec.GetValueOrDefault("Secondary"));
						if (customSecondary != null && !catalog.TryGetWeaponProfile(customSecondary, out _) && mergedRules.GetSectionOrNull(customSecondary) != null)
						{
							overlayTraits.Add(new MiniYamlNode("Armament@secondary", new MiniYaml("", new List<MiniYamlNode> { new("Weapon", customSecondary) })));
						}

						RA2AresPhobosCompiler.AppendActorAresPhobosTraits(normalizedId, sec, mergedRules, strings, overlayTraits, weaponNodes, emittedWeaponKeys, fs, swIconSeqNodes, emittedSwIconKeys, artIndex, soundIndex, spawnedChildActors, isKnownBaseOverlay: true, baseActorsWithFreeActor: baseActorsWithFreeActor);

						if (overlayTraits.Count > 0)
						{
							var targetNode = actorNodes.FirstOrDefault(n => n.Key.Equals(normalizedId, StringComparison.OrdinalIgnoreCase));
							if (targetNode == null)
							{
								targetNode = new MiniYamlNode(normalizedId, new MiniYaml("", overlayTraits));
								actorNodes.Add(targetNode);
							}
							else
							{
								foreach (var t in overlayTraits)
								{
									targetNode.Value.Nodes.RemoveAll(n => n.Key.Equals(t.Key, StringComparison.OrdinalIgnoreCase));
									targetNode.Value.Nodes.Add(t);
								}
							}
						}
						continue;
					}

					if (!emittedActorKeys.Add(normalizedId))
						continue;

					var voiceSetName = BuildVoiceRequestIfPresent(sec, normalizedId, category == RA2ActorCategory.Infantry, voiceRequests);
					var synthNode = SynthesizeActorNode(
						normalizedId,
						sec,
						category,
						artIndex,
						strings,
						voiceSetName,
						paletteOrder++,
						factionCtx,
						playerTraitNodes,
						mergedRules,
						weaponNodes,
						emittedWeaponKeys,
						fs,
						swIconSeqNodes,
						emittedSwIconKeys,
						soundIndex,
						explicitOnlyFactories,
						spawnedChildActors,
						customArmorMap,
						catalog);

					if (synthNode != null)
					{
						actorNodes.Add(synthNode);
						synthesizedActorsCount++;
					}
				}
			}

			ProcessActorCategory(infantryTypes, RA2ActorCategory.Infantry);
			ProcessActorCategory(vehicleTypes, RA2ActorCategory.Vehicle);
			ProcessActorCategory(buildingTypes, RA2ActorCategory.Building);
			ProcessActorCategory(aircraftTypes, RA2ActorCategory.Aircraft);

			// Hide buildable actors that were completely removed from the mod's rules*.ini (e.g. gadept, garobo, gaspysat,
			// natech, nadept, yarefn) so removed vanilla buildings/units don't leak into the sidebar with broken cameos.
			if (options.Mode == RA2ExternalModMode.Overlay && isFullRulesetMod)
			{
				var activeModActorIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				foreach (var hint in compileHints)
					activeModActorIds.Add(hint.ActorId);
				foreach (var sec in mergedRules.Sections)
				{
					if (sec.Entries.Count > 0 && !string.IsNullOrWhiteSpace(sec.Name))
					{
						activeModActorIds.Add(sec.Name);
						activeModActorIds.Add(MprMapMapper.NormalizeActorAlias(sec.Name));
					}
				}

				foreach (var vanillaActor in baseActorsWithBuildable)
				{
					if (activeModActorIds.Contains(vanillaActor))
						continue;

					var targetNode = actorNodes.FirstOrDefault(n => n.Key.Equals(vanillaActor, StringComparison.OrdinalIgnoreCase));
					if (targetNode == null)
					{
						targetNode = new MiniYamlNode(vanillaActor, new MiniYaml("", new List<MiniYamlNode>()));
						actorNodes.Add(targetNode);
					}

					targetNode.Value.Nodes.RemoveAll(n => n.Key.Equals("Buildable", StringComparison.OrdinalIgnoreCase));
					if (!targetNode.Value.Nodes.Any(n => n.Key.Equals("-Buildable", StringComparison.OrdinalIgnoreCase)))
						targetNode.Value.Nodes.Add(new MiniYamlNode("-Buildable", ""));
				}
			}

			RA2AresPhobosCompiler.EmitBaseReceiverTemplates(actorNodes);
			RA2AresPhobosCompiler.EmitCustomRadiationWorldLayers(mergedRules, worldTraitNodes, weaponNodes, emittedWeaponKeys);
			RA2AresPhobosCompiler.EmitBuildingUpgrades(
				mergedRules,
				actorNodes,
				buildingTypes,
				factionCtx.GenericPrerequisiteProviders,
				strings,
				weaponNodes,
				emittedWeaponKeys,
				fs,
				swIconSeqNodes,
				emittedSwIconKeys,
				artIndex,
				soundIndex);

			// Emit ProvidesPrerequisite@gen_* on every actor listed under [GenericPrerequisites]
			foreach (var (providerActor, genTokens) in factionCtx.GenericPrerequisiteProviders)
			{
				var an = actorNodes.FirstOrDefault(n => n.Key.Equals(providerActor, StringComparison.OrdinalIgnoreCase));
				if (an == null)
				{
					an = new MiniYamlNode(providerActor, new MiniYaml("", new List<MiniYamlNode>()));
					actorNodes.Add(an);
				}

				foreach (var gt in genTokens)
				{
					var traitKey = $"ProvidesPrerequisite@{gt.Replace('.', '_')}";
					if (!an.Value.Nodes.Any(n => n.Key.Equals(traitKey, StringComparison.OrdinalIgnoreCase)))
						an.Value.Nodes.Add(new MiniYamlNode(traitKey, new MiniYaml("", new List<MiniYamlNode> { new("Prerequisite", gt) })));
				}
			}

			FinalizeAndEmitDynamicFactions(factionCtx, options, baseWorldTraitNodes, worldTraitNodes, playerTraitNodes, baseFactionKeysByInternal);

			var parsedAiDoc = RA2ModAiCompiler.ParseAiIni(aiDocs);
			RA2ModAiCompiler.EmitModAiPlayerTraits(aiProfiles, parsedAiDoc, options.Mode, options.BaseModId, playerTraitNodes);

			if (baseWorldTraitNodes.Count > 0)
				actorNodes.Add(new MiniYamlNode("^BaseWorld", new MiniYaml("", baseWorldTraitNodes)));
			if (worldTraitNodes.Count > 0)
				actorNodes.Add(new MiniYamlNode("World", new MiniYaml("", worldTraitNodes)));
			if (playerTraitNodes.Count > 0)
				actorNodes.Add(new MiniYamlNode("Player", new MiniYaml("", playerTraitNodes)));

			EnsureArmamentDependencies(actorNodes, mergedBaseRules);

			// Canonicalize Overlay actor keys to match exact base YAML casing (e.g. INORANLAMP, NEGLAMP, TREE01)
			// so MiniYaml.Merge merges into the base definition instead of creating a case-variant duplicate key.
			if (options.Mode == RA2ExternalModMode.Overlay)
			{
				CanonicalizeOverlayActorNodes(actorNodes, mergedBaseRules);
				SanitizeOverlayRemovals(fs, modData.Manifest.Rules, actorNodes);
			}

			foreach (var swId in superWeaponTypes)
			{
				var swSec = mergedRules.GetSectionOrNull(swId);
				if (swSec == null)
					continue;
				foreach (var wk in new[] { "WeaponType", "Nuke.Payload", "EMPulse.Weapon" })
				{
					var wv = swSec.GetValueOrDefault(wk)?.Trim();
					if (!string.IsNullOrEmpty(wv) && !wv.Equals("none", StringComparison.OrdinalIgnoreCase))
						referencedWeapons.Add(wv);
				}

				var cannonsRaw = swSec.GetValueOrDefault("EMPulse.Cannons");
				if (!string.IsNullOrWhiteSpace(cannonsRaw))
				{
					foreach (var cid in cannonsRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
					{
						var cp = mergedRules.GetSectionOrNull(cid)?.GetValueOrDefault("Primary")?.Trim();
						if (!string.IsNullOrEmpty(cp) && !cp.Equals("none", StringComparison.OrdinalIgnoreCase))
							referencedWeapons.Add(cp);
					}
				}
			}

			var synthesizedWeaponsCount = 0;
			foreach (var rawWeapon in referencedWeapons.OrderBy(w => w, StringComparer.OrdinalIgnoreCase))
			{
				if (string.IsNullOrWhiteSpace(rawWeapon)
					|| rawWeapon.Equals("none", StringComparison.OrdinalIgnoreCase)
					|| rawWeapon.Equals("<none>", StringComparison.OrdinalIgnoreCase))
					continue;

				var weaponSec = mergedRules.GetSectionOrNull(rawWeapon);
				if (weaponSec == null || weaponSec.Entries.Count == 0)
					continue;

				if (options.Mode == RA2ExternalModMode.Overlay && catalog.TryGetWeaponProfile(rawWeapon, out var existingProfile))
				{
					// Even for vanilla weapons in Overlay mode, append any Ares/Phobos warhead effects or firing overrides declared in INI!
					var whIdOv = weaponSec.GetValueOrDefault("Warhead")?.Trim();
					var whSecOv = !string.IsNullOrEmpty(whIdOv) ? mergedRules.GetSectionOrNull(whIdOv) : null;
					var extraEffects = new List<MiniYamlNode>();
					if (whSecOv != null)
					{
						var spreadOv = Math.Clamp((int)Math.Round(ParseDouble(whSecOv.GetValueOrDefault("CellSpread"), 0.5) * 1024), 64, 8192);
						RA2AresPhobosCompiler.AppendWarheadAresPhobosEffects(rawWeapon, weaponSec, whSecOv, mergedRules, extraEffects, null, spreadOv, fs, artIndex, soundIndex, weaponNodes, emittedWeaponKeys);
					}
					if (IsYes(weaponSec.GetValueOrDefault("OmniFire")))
						extraEffects.Add(new MiniYamlNode("OmniFire", "true"));

					if (extraEffects.Count > 0)
					{
						var targetWNode = weaponNodes.FirstOrDefault(w => w.Key.Equals(existingProfile.YamlKey, StringComparison.OrdinalIgnoreCase));
						if (targetWNode == null)
						{
							targetWNode = new MiniYamlNode(existingProfile.YamlKey, new MiniYaml("", extraEffects));
							weaponNodes.Add(targetWNode);
							emittedWeaponKeys.Add(existingProfile.YamlKey);
						}
						else
						{
							foreach (var ef in extraEffects)
							{
								targetWNode.Value.Nodes.RemoveAll(n => n.Key.Equals(ef.Key, StringComparison.OrdinalIgnoreCase));
								targetWNode.Value.Nodes.Add(ef);
							}
						}
					}

					continue;
				}

				if (!emittedWeaponKeys.Add(rawWeapon))
					continue;

				var wNode = SynthesizeWeaponNode(rawWeapon, weaponSec, mergedRules, soundIndex, fs, artIndex, weaponNodes, emittedWeaponKeys);
				if (wNode != null)
				{
					weaponNodes.Add(wNode);
					synthesizedWeaponsCount++;
				}
			}

			// PERF: Only compile animations actually referenced by synthesized actors, weapons/warheads, or superweapons
			// instead of dumping 2,500+ unused [Animations] entries into GPU sprite sheets on every map load.
			var referencedAnims = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var wn in weaponNodes)
			{
				foreach (var child in wn.Value.Nodes)
				{
					foreach (var sub in child.Value.Nodes)
					{
						if (sub.Key is "Explosion" or "Image" or "Animation" && !string.IsNullOrWhiteSpace(sub.Value?.Value))
							referencedAnims.Add(sub.Value.Value.Trim());
					}
				}
			}

			foreach (var an in actorNodes)
			{
				foreach (var child in an.Value.Nodes)
				{
					foreach (var sub in child.Value.Nodes)
					{
						if (sub.Key is "Animation" or "SecondaryAnimation" or "Explosion" or "MakeAnimation" or "BreakAnim" or "IdleAnim" or "InitialAnimation" or "VanishAnimation" or "Image" && !string.IsNullOrWhiteSpace(sub.Value?.Value))
							referencedAnims.Add(sub.Value.Value.Trim());
					}
				}
			}

			// Also ensure any Animation referenced by compiled rules/weapons that isn't in [Animations] (e.g. FORCSHLD, NUKEANIM)
			// still gets compiled by appending referencedAnims not yet in filteredAnims.
			var filteredAnims = options.Mode == RA2ExternalModMode.Overlay && animationTypes.Count > 250
				? animationTypes.Where(referencedAnims.Contains).ToList()
				: new List<string>(animationTypes);
			var filteredSet = new HashSet<string>(filteredAnims, StringComparer.OrdinalIgnoreCase);
			foreach (var ra in referencedAnims)
			{
				if (filteredSet.Add(ra))
					filteredAnims.Add(ra);
			}

			var artResult = artIndex.Compile(
				fs,
				compileHints,
				filteredAnims,
				existingSequences,
				existingModels,
				options.Mode,
				existingSequenceIcons,
				baseActorsWithIdleOverlay);

			// onto both synthesized AND vanilla Overlay buildings (e.g. Gap Generator gagap spinning head).
			if (artResult.BuildingOverlaySequences is { Count: > 0 } || artResult.ActorsWithTurretSequence is { Count: > 0 })
			{
				var actorByKey = new Dictionary<string, MiniYamlNode>(StringComparer.OrdinalIgnoreCase);
				foreach (var an in actorNodes)
					actorByKey[an.Key] = an;

				if (artResult.BuildingOverlaySequences != null)
				{
					foreach (var (actorKey, overlays) in artResult.BuildingOverlaySequences)
					{
						// Guard: if a base actor renders via a different RenderSprites.Image (e.g. cathosp -> cahosp),
						// avoid attaching WithIdleOverlay@overlay-* unless that effective image also defines those overlay sequences.
						if (baseActorRenderImages.TryGetValue(actorKey, out var effectiveImage)
							&& !effectiveImage.Equals(actorKey, StringComparison.OrdinalIgnoreCase))
						{
							var hasExplicitOwnImage = actorByKey.TryGetValue(actorKey, out var existingNode)
								&& existingNode.Value?.Nodes != null
								&& existingNode.Value.Nodes.Any(n =>
									n.Key.Equals("RenderSprites", StringComparison.OrdinalIgnoreCase)
									&& n.Value?.Nodes != null
									&& n.Value.Nodes.Any(c =>
										c.Key.Equals("Image", StringComparison.OrdinalIgnoreCase)
										&& string.Equals(c.Value?.Value?.Trim(), actorKey, StringComparison.OrdinalIgnoreCase)));

							if (!hasExplicitOwnImage)
							{
								var imageHasAllOverlays = artResult.BuildingOverlaySequences.TryGetValue(effectiveImage, out var imgOverlays)
									&& overlays.All(ov => imgOverlays.Any(io => io.Sequence.Equals(ov.Sequence, StringComparison.OrdinalIgnoreCase)));
								if (!imageHasAllOverlays)
									continue;
							}
						}

						if (!actorByKey.TryGetValue(actorKey, out var an) || an.Value?.Nodes == null)
						{
							an = new MiniYamlNode(actorKey, new MiniYaml("", new List<MiniYamlNode>()));
							actorNodes.Add(an);
							actorByKey[actorKey] = an;
						}

						foreach (var ov in overlays)
						{
							var traitKey = $"WithIdleOverlay@{ov.Sequence}";
							if (an.Value.Nodes.Any(n => n.Key.Equals(traitKey, StringComparison.OrdinalIgnoreCase)))
								continue;

							var ovChildren = new List<MiniYamlNode>
							{
								new("Sequence", ov.Sequence)
							};
							if (!string.IsNullOrEmpty(ov.Palette))
								ovChildren.Add(new MiniYamlNode("Palette", ov.Palette));
							if (!ov.Sequence.Equals("bib", StringComparison.OrdinalIgnoreCase))
								ovChildren.Add(new MiniYamlNode("RequiresCondition", "!build-incomplete"));

							an.Value.Nodes.Add(new MiniYamlNode(traitKey, new MiniYaml("", ovChildren)));
						}
					}
				}

				if (artResult.ActorsWithTurretSequence != null)
				{
					foreach (var actorKey in artResult.ActorsWithTurretSequence)
					{
						if (!actorByKey.TryGetValue(actorKey, out var an) || an.Value?.Nodes == null)
							continue;

						var hasTurreted = an.Value.Nodes.Any(n => n.Key.Equals("Turreted", StringComparison.OrdinalIgnoreCase));
						var hasArmament = an.Value.Nodes.Any(n => n.Key.StartsWith("Armament", StringComparison.OrdinalIgnoreCase));
						if (!hasTurreted || !hasArmament)
							continue;

						if (!an.Value.Nodes.Any(n => n.Key.Equals("BodyOrientation", StringComparison.OrdinalIgnoreCase)))
						{
							an.Value.Nodes.Add(new MiniYamlNode("BodyOrientation", new MiniYaml("", new List<MiniYamlNode>
							{
								new("QuantizedFacings", "32")
							})));
						}

						if (!an.Value.Nodes.Any(n => n.Key.Equals("WithSpriteTurret", StringComparison.OrdinalIgnoreCase)))
						{
							an.Value.Nodes.Add(new MiniYamlNode("WithSpriteTurret", new MiniYaml("", new List<MiniYamlNode>
							{
								new("Sequence", "turret"),
								new("RequiresCondition", "!build-incomplete")
							})));
						}
					}
				}
			}

			// 5b2. Align WithVoxelTurret buildings whose modded .vxl already has built-in vertical elevation (MinBounds.Z >= 12),
			// e.g. Mental Omega yaggun.vxl (MinBounds.Z = 22.5), so vanilla Turreted.Offset (0,0,512) doesn't float the turret detached in mid-air!
			if (options.Mode == RA2ExternalModMode.Overlay && fs != null && baseVoxelTurretBuildings.Count > 0)
			{
				foreach (var vtActor in baseVoxelTurretBuildings)
				{
					var vxlFile = vtActor.ToLowerInvariant() + ".vxl";
					if (!fs.TryGetPackageContaining(vxlFile, out var pkg, out _) || !RA2ExternalModManager.IsExternalModPackage(pkg))
						continue;

					if (!fs.TryOpen(vxlFile, out var vs))
						continue;

					var hasBuiltInElevation = false;
					using (vs)
					{
						try
						{
							var vxl = new Graphics.Ra2VxlFile(vs);
							hasBuiltInElevation = vxl.Limbs.Length > 0 && vxl.Limbs[0].MinBounds.Z >= 12f;
						}
						catch
						{
							// Ignore malformed voxels
						}
					}

					if (!hasBuiltInElevation)
						continue;

					var an = actorNodes.FirstOrDefault(n => n.Key.Equals(vtActor, StringComparison.OrdinalIgnoreCase));
					if (an == null)
					{
						an = new MiniYamlNode(vtActor, new MiniYaml("", new List<MiniYamlNode>()));
						actorNodes.Add(an);
					}

					var turNode = an.Value.Nodes.FirstOrDefault(n => n.Key.Equals("Turreted", StringComparison.OrdinalIgnoreCase));
					if (turNode == null)
					{
						turNode = new MiniYamlNode("Turreted", new MiniYaml("", new List<MiniYamlNode>()));
						an.Value.Nodes.Add(turNode);
					}

					turNode.Value.Nodes.RemoveAll(n => n.Key.Equals("Offset", StringComparison.OrdinalIgnoreCase));
					turNode.Value.Nodes.Add(new MiniYamlNode("Offset", "0,0,0"));
				}
			}

			// domwave.pal, handshld.pal) on ^BaseWorld so superweapon & explosion effects render with their exact colors.
			if (artResult.CustomPalettes is { Count: > 0 })
			{
				var bwNode = actorNodes.FirstOrDefault(n => n.Key.Equals("^BaseWorld", StringComparison.OrdinalIgnoreCase));
				if (bwNode == null)
				{
					bwNode = new MiniYamlNode("^BaseWorld", new MiniYaml("", new List<MiniYamlNode>()));
					actorNodes.Add(bwNode);
				}

				foreach (var (palId, palFile) in artResult.CustomPalettes.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
				{
					var traitKey = $"RA2PaletteFromFile@{palId}";
					if (bwNode.Value.Nodes.Any(n => n.Key.Equals(traitKey, StringComparison.OrdinalIgnoreCase)))
						continue;

					bwNode.Value.Nodes.Add(new MiniYamlNode(traitKey, new MiniYaml("", new List<MiniYamlNode>
					{
						new("Name", palId),
						new("Filename", palFile),
						new("AllowModifiers", "false")
					})));
				}
			}

			if (options.Mode == RA2ExternalModMode.Overlay)
				CanonicalizeOverlayActorNodes(actorNodes, mergedBaseRules);

			var allSequenceNodes = swIconSeqNodes.Count > 0
				? artResult.SequenceNodes.Concat(swIconSeqNodes).ToList()
				: artResult.SequenceNodes;

			var audioResult = soundIndex.Compile(
				voiceRequests,
				existingVoices,
				options.Mode);

			var compiledFactionData = factionCtx.ToCompiledData();
			var factionsBytes = compiledFactionData.SerializeToBytes();

			var bundle = new RA2CompiledIniBundle
			{
				ContentHash = contentHash,
				FromCache = false,
				Mode = options.Mode,
				RulesYaml = SerializeNodes(actorNodes),
				WeaponsYaml = SerializeNodes(weaponNodes),
				SequencesYaml = SerializeNodes(allSequenceNodes),
				ModelSequencesYaml = SerializeNodes(artResult.ModelSequenceNodes),
				VoicesYaml = SerializeNodes(audioResult.VoiceNodes),
				NotificationsYaml = SerializeNodes(audioResult.NotificationNodes),
				FactionsYaml = factionsBytes,
				SynthesizedActors = synthesizedActorsCount,
				OverriddenActors = overriddenActorsCount,
				SynthesizedWeapons = synthesizedWeaponsCount,
				SynthesizedSequences = allSequenceNodes.Count,
				SynthesizedModelSequences = artResult.ModelSequenceNodes.Count,
				SynthesizedVoices = audioResult.VoiceNodes.Count,
				SynthesizedNotifications = audioResult.NotificationNodes.Count,
				SuperWeaponsFound = superWeaponTypes.Count,
				CompiledSides = compiledFactionData.Sides.Count,
				CompiledCountries = compiledFactionData.Countries.Count(c => c.Multiplay && !c.MultiplayPassive)
			};

			if (options.EnableCache)
				RA2IniModCache.Save(bundle, options.CustomCacheRoot);

			return bundle;
		}

		static string CleanWeaponRef(string raw)
		{
			if (string.IsNullOrWhiteSpace(raw))
				return null;
			var t = raw.Trim();
			if (t.Equals("none", StringComparison.OrdinalIgnoreCase) || t.Equals("<none>", StringComparison.OrdinalIgnoreCase))
				return null;
			return t;
		}

		static bool IsAttackBaseTraitKey(string traitKey)
		{
			if (string.IsNullOrEmpty(traitKey))
				return false;

			var at = traitKey.IndexOf('@');
			var name = at >= 0 ? traitKey[..at] : traitKey;
			return name.Equals("AttackOmni", StringComparison.OrdinalIgnoreCase)
				|| name.Equals("AttackTurreted", StringComparison.OrdinalIgnoreCase)
				|| name.Equals("AttackFrontal", StringComparison.OrdinalIgnoreCase)
				|| name.Equals("AttackAircraft", StringComparison.OrdinalIgnoreCase)
				|| name.Equals("AttackFollow", StringComparison.OrdinalIgnoreCase)
				|| name.Equals("AttackTesla", StringComparison.OrdinalIgnoreCase)
				|| name.Equals("AttackPrism", StringComparison.OrdinalIgnoreCase)
				|| name.Equals("AttackCharges", StringComparison.OrdinalIgnoreCase)
				|| name.Equals("AttackLeap", StringComparison.OrdinalIgnoreCase)
				|| name.Equals("AttackSwallow", StringComparison.OrdinalIgnoreCase)
				|| name.Equals("AttackPopUp", StringComparison.OrdinalIgnoreCase)
				|| name.Equals("AttackGarrisoned", StringComparison.OrdinalIgnoreCase)
				|| name.Equals("AttackBomber", StringComparison.OrdinalIgnoreCase)
				|| name.Equals("AttackMedic", StringComparison.OrdinalIgnoreCase)
				|| name.Equals("RocketeerAttack", StringComparison.OrdinalIgnoreCase);
		}

		static void EnsureArmamentDependencies(List<MiniYamlNode> actorNodes, IReadOnlyList<MiniYamlNode> mergedBaseRules)
		{
			if (actorNodes == null || actorNodes.Count == 0)
				return;

			var baseTraitsByActor = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
			if (mergedBaseRules != null)
			{
				foreach (var baseNode in mergedBaseRules)
				{
					if (string.IsNullOrEmpty(baseNode.Key) || baseNode.Key.StartsWith('^') || baseNode.Value?.Nodes == null)
						continue;
					baseTraitsByActor[baseNode.Key] = new HashSet<string>(
						baseNode.Value.Nodes.Select(n => n.Key),
						StringComparer.OrdinalIgnoreCase);
				}
			}

			foreach (var node in actorNodes)
			{
				if (string.IsNullOrEmpty(node.Key) || node.Key.StartsWith('^')
					|| node.Key.Equals("World", StringComparison.OrdinalIgnoreCase)
					|| node.Key.Equals("Player", StringComparison.OrdinalIgnoreCase)
					|| node.Value?.Nodes == null)
					continue;

				var children = node.Value.Nodes;
				var hasArmament = children.Any(c =>
					c.Key.Equals("Armament", StringComparison.OrdinalIgnoreCase)
					|| c.Key.StartsWith("Armament@", StringComparison.OrdinalIgnoreCase));
				if (!hasArmament)
					continue;

				baseTraitsByActor.TryGetValue(node.Key, out var baseTraits);
				var hasAttackBase = children.Any(c => IsAttackBaseTraitKey(c.Key))
					|| (baseTraits != null && baseTraits.Any(IsAttackBaseTraitKey));
				if (hasAttackBase)
					continue;

				var isAircraft = children.Any(c => c.Key.Equals("Aircraft", StringComparison.OrdinalIgnoreCase))
					|| (baseTraits != null && baseTraits.Contains("Aircraft"));
				var isBuilding = children.Any(c =>
						c.Key.Equals("Building", StringComparison.OrdinalIgnoreCase)
						|| (c.Key.StartsWith("Inherits", StringComparison.OrdinalIgnoreCase)
							&& (c.Value?.Value?.Contains("Building", StringComparison.OrdinalIgnoreCase) ?? false)))
					|| (baseTraits != null && baseTraits.Contains("Building"));
				var hasTurreted = children.Any(c =>
						c.Key.Equals("Turreted", StringComparison.OrdinalIgnoreCase)
						|| c.Key.StartsWith("Turreted@", StringComparison.OrdinalIgnoreCase))
					|| (baseTraits != null && baseTraits.Any(t => t.Equals("Turreted", StringComparison.OrdinalIgnoreCase) || t.StartsWith("Turreted@", StringComparison.OrdinalIgnoreCase)));

				var attackTrait = isAircraft
					? "AttackAircraft"
					: hasTurreted
						? "AttackTurreted"
						: isBuilding
							? "AttackOmni"
							: "AttackFrontal";
				children.Add(new MiniYamlNode(attackTrait, ""));
			}
		}

		static void CanonicalizeOverlayActorNodes(List<MiniYamlNode> actorNodes, IReadOnlyList<MiniYamlNode> mergedBaseRules)
		{
			if (actorNodes == null || actorNodes.Count == 0)
				return;

			var baseCanonicalKeys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			if (mergedBaseRules != null)
			{
				foreach (var baseNode in mergedBaseRules)
				{
					if (!string.IsNullOrEmpty(baseNode.Key) && !baseCanonicalKeys.ContainsKey(baseNode.Key))
						baseCanonicalKeys[baseNode.Key] = baseNode.Key;
				}
			}

			var merged = new List<MiniYamlNode>(actorNodes.Count);
			var byKey = new Dictionary<string, MiniYamlNode>(StringComparer.OrdinalIgnoreCase);
			foreach (var node in actorNodes)
			{
				if (string.IsNullOrEmpty(node.Key))
					continue;

				var canonKey = baseCanonicalKeys.TryGetValue(node.Key, out var baseKey) ? baseKey : node.Key;
				if (!byKey.TryGetValue(canonKey, out var target))
				{
					var cloned = canonKey == node.Key
						? node
						: new MiniYamlNode(canonKey, node.Value ?? new MiniYaml("", new List<MiniYamlNode>()));
					merged.Add(cloned);
					byKey[canonKey] = cloned;
				}
				else if (node.Value?.Nodes != null)
				{
					var targetChildren = target.Value?.Nodes ?? new List<MiniYamlNode>();
					foreach (var child in node.Value.Nodes)
					{
						targetChildren.RemoveAll(n => n.Key.Equals(child.Key, StringComparison.OrdinalIgnoreCase));
						targetChildren.Add(child);
					}
				}
			}

			actorNodes.Clear();
			actorNodes.AddRange(merged);
		}

		static void SanitizeOverlayRemovals(IReadOnlyFileSystem fs, string[] baseRulesFiles, List<MiniYamlNode> actorNodes)
		{
			if (fs == null || baseRulesFiles == null || baseRulesFiles.Length == 0 || actorNodes == null)
				return;

			var hasAnyRemoval = actorNodes.Any(a => a.Value?.Nodes != null && a.Value.Nodes.Any(t => t.Key.StartsWith('-')));
			if (!hasAnyRemoval)
				return;

			try
			{
				// Collect base inheritance graph (e.g. pcv -> smcv) so we never emit duplicate -Trait on both parent and child
				var parentsByActor = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
				foreach (var file in baseRulesFiles)
				{
					if (!fs.TryOpen(file, out var stream))
						continue;

					using (stream)
					{
						foreach (var node in MiniYaml.FromStream(stream, file))
						{
							if (string.IsNullOrEmpty(node.Key) || node.Value?.Nodes == null)
								continue;

							foreach (var child in node.Value.Nodes)
							{
								if ((child.Key.Equals("Inherits", StringComparison.OrdinalIgnoreCase)
									|| child.Key.StartsWith("Inherits@", StringComparison.OrdinalIgnoreCase))
									&& !string.IsNullOrWhiteSpace(child.Value?.Value))
								{
									if (!parentsByActor.TryGetValue(node.Key, out var list))
									{
										list = new List<string>();
										parentsByActor[node.Key] = list;
									}
									list.Add(child.Value.Value.Trim());
								}
							}
						}
					}
				}

				var mergedBase = MiniYaml.Load(fs, baseRulesFiles, null);
				var traitsByActor = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
				foreach (var node in mergedBase)
				{
					if (string.IsNullOrEmpty(node.Key) || node.Value?.Nodes == null)
						continue;

					traitsByActor[node.Key] = new HashSet<string>(
						node.Value.Nodes.Select(n => n.Key),
						StringComparer.OrdinalIgnoreCase);
				}

				var removalsByActor = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
				foreach (var actorNode in actorNodes)
				{
					if (actorNode.Value?.Nodes == null || actorNode.Key.StartsWith('^'))
						continue;

					traitsByActor.TryGetValue(actorNode.Key, out var existingTraits);
					actorNode.Value.Nodes.RemoveAll(t =>
						t.Key.StartsWith('-')
						&& (existingTraits == null || !existingTraits.Contains(t.Key[1..])));

					var remSet = new HashSet<string>(
						actorNode.Value.Nodes.Where(t => t.Key.StartsWith('-')).Select(t => t.Key[1..]),
						StringComparer.OrdinalIgnoreCase);
					if (remSet.Count > 0)
						removalsByActor[actorNode.Key] = remSet;
				}

				bool AncestorRemovesTrait(string actorKey, string traitName)
				{
					var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { actorKey };
					var queue = new Queue<string>();
					if (parentsByActor.TryGetValue(actorKey, out var direct))
						foreach (var p in direct)
							queue.Enqueue(p);

					while (queue.Count > 0)
					{
						var cur = queue.Dequeue();
						if (!visited.Add(cur))
							continue;

						if (removalsByActor.TryGetValue(cur, out var rem) && rem.Contains(traitName))
							return true;

						if (parentsByActor.TryGetValue(cur, out var next))
							foreach (var n in next)
								queue.Enqueue(n);
					}

					return false;
				}

				foreach (var actorNode in actorNodes)
				{
					if (actorNode.Value?.Nodes == null || actorNode.Key.StartsWith('^'))
						continue;

					actorNode.Value.Nodes.RemoveAll(t =>
						t.Key.StartsWith('-') && AncestorRemovesTrait(actorNode.Key, t.Key[1..]));
				}
			}
			catch (Exception ex)
			{
				Log.Write("debug", $"[IniModLoader] SanitizeOverlayRemovals skipped: {ex.Message}");
			}
		}

		static List<MiniYamlNode> LoadMergedBaseRules(IReadOnlyFileSystem fs, string[] yamlFiles)
		{
			if (fs == null || yamlFiles == null || yamlFiles.Length == 0)
				return new List<MiniYamlNode>();

			try
			{
				var validFiles = yamlFiles
					.Where(f => !string.IsNullOrWhiteSpace(f)
						&& !f.Equals(RA2CompiledIniBundle.RulesVirtualPath, StringComparison.OrdinalIgnoreCase)
						&& fs.Exists(f))
					.ToList();

				if (validFiles.Count == 0)
					return new List<MiniYamlNode>();

				return MiniYaml.Load(fs, validFiles, null);
			}
			catch (Exception ex)
			{
				Log.Write("debug", $"[IniModLoader] LoadMergedBaseRules fallback to raw scan: {ex.Message}");
				var raw = new List<MiniYamlNode>();
				foreach (var file in yamlFiles)
				{
					if (!fs.TryOpen(file, out var stream))
						continue;
					using (stream)
						raw.AddRange(MiniYaml.FromStream(stream, file));
				}

				return raw;
			}
		}

		static Dictionary<string, string> CollectBaseActorRenderImages(IReadOnlyList<MiniYamlNode> mergedRules)
		{
			var images = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			if (mergedRules == null)
				return images;

			foreach (var node in mergedRules)
			{
				if (string.IsNullOrEmpty(node.Key) || node.Key.StartsWith('^') || node.Value?.Nodes == null)
					continue;

				var rsNode = node.Value.Nodes.FirstOrDefault(c => c.Key.Equals("RenderSprites", StringComparison.OrdinalIgnoreCase));
				var imgNode = rsNode?.Value?.Nodes?.FirstOrDefault(c => c.Key.Equals("Image", StringComparison.OrdinalIgnoreCase));
				var img = imgNode?.Value?.Value?.Trim();
				if (!string.IsNullOrEmpty(img))
					images[node.Key] = img;
			}

			return images;
		}

		static readonly string[] BaseSupportPowerTraitPrefixes =
		{
			"WeatherControlSupportPower",
			"ChronoshiftPower",
			"GrantExternalConditionPower",
			"Ra2NukePower",
			"NukePower",
			"YrGeneticMutatorPower",
			"YrPsychicDominatorPower",
			"YrForceShieldPower",
			"AirstrikePower",
			"SpawnActorPower",
			"ParatroopersPower"
		};

		static Dictionary<string, List<string>> CollectBaseSupportPowerTraits(IReadOnlyList<MiniYamlNode> mergedRules)
		{
			var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
			if (mergedRules == null)
				return map;

			foreach (var node in mergedRules)
			{
				if (string.IsNullOrEmpty(node.Key) || node.Key.StartsWith('^') || node.Value?.Nodes == null)
					continue;

				foreach (var trait in node.Value.Nodes)
				{
					var tk = trait.Key ?? "";
					var matched = false;
					foreach (var prefix in BaseSupportPowerTraitPrefixes)
					{
						if (tk.Equals(prefix, StringComparison.OrdinalIgnoreCase)
							|| tk.StartsWith(prefix + "@", StringComparison.OrdinalIgnoreCase))
						{
							matched = true;
							break;
						}
					}

					if (!matched)
						continue;

					if (!map.TryGetValue(node.Key, out var list))
					{
						list = new List<string>();
						map[node.Key] = list;
					}
					if (!list.Contains(tk, StringComparer.OrdinalIgnoreCase))
						list.Add(tk);
				}
			}

			return map;
		}

		static Dictionary<string, (int W, int H)> CollectBaseBuildingDimensions(IReadOnlyList<MiniYamlNode> mergedRules)
		{
			var map = new Dictionary<string, (int W, int H)>(StringComparer.OrdinalIgnoreCase);
			if (mergedRules == null)
				return map;

			foreach (var node in mergedRules)
			{
				if (string.IsNullOrEmpty(node.Key) || node.Key.StartsWith('^') || node.Value?.Nodes == null)
					continue;

				var bld = node.Value.Nodes.FirstOrDefault(n => n.Key.Equals("Building", StringComparison.OrdinalIgnoreCase));
				var dimVal = bld?.Value?.Nodes?.FirstOrDefault(c => c.Key.Equals("Dimensions", StringComparison.OrdinalIgnoreCase))?.Value?.Value;
				if (string.IsNullOrWhiteSpace(dimVal))
					continue;

				var parts = dimVal.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
				if (parts.Length == 2
					&& int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var w)
					&& int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var h))
				{
					map[node.Key] = (w, h);
				}
			}

			return map;
		}

		static Dictionary<string, List<string>> CollectBaseOverlayTraits(IReadOnlyList<MiniYamlNode> mergedRules)
		{
			var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
			if (mergedRules == null)
				return map;

			foreach (var node in mergedRules)
			{
				if (string.IsNullOrEmpty(node.Key) || node.Key.StartsWith('^') || node.Value?.Nodes == null)
					continue;

				foreach (var trait in node.Value.Nodes)
				{
					var tk = trait.Key ?? "";
					if (tk.Equals("WithIdleOverlay", StringComparison.OrdinalIgnoreCase)
						|| tk.StartsWith("WithIdleOverlay@", StringComparison.OrdinalIgnoreCase)
						|| tk.Equals("WithActiveAnimation", StringComparison.OrdinalIgnoreCase)
						|| tk.StartsWith("WithActiveAnimation@", StringComparison.OrdinalIgnoreCase)
						|| tk.Equals("WithSuperweaponAnimation", StringComparison.OrdinalIgnoreCase)
						|| tk.StartsWith("WithSuperweaponAnimation@", StringComparison.OrdinalIgnoreCase))
					{
						if (!map.TryGetValue(node.Key, out var list))
						{
							list = new List<string>();
							map[node.Key] = list;
						}
						if (!list.Contains(tk, StringComparer.OrdinalIgnoreCase))
							list.Add(tk);
					}
				}
			}

			return map;
		}

		static Dictionary<string, string> CollectBaseFactionKeys(IReadOnlyList<MiniYamlNode> mergedRules)
		{
			var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			if (mergedRules == null)
				return map;

			var bw = mergedRules.FirstOrDefault(n => n.Key.Equals("^BaseWorld", StringComparison.OrdinalIgnoreCase));
			if (bw?.Value?.Nodes == null)
				return map;

			foreach (var trait in bw.Value.Nodes)
			{
				if (!trait.Key.StartsWith("Faction@", StringComparison.OrdinalIgnoreCase) || trait.Value?.Nodes == null)
					continue;

				var internalName = trait.Value.Nodes
					.FirstOrDefault(c => c.Key.Equals("InternalName", StringComparison.OrdinalIgnoreCase))
					?.Value?.Value?.Trim();
				if (!string.IsNullOrEmpty(internalName))
					map[internalName] = trait.Key;
			}

			return map;
		}

		static Dictionary<string, string> BuildCustomArmorMap(MprIniDocument mergedRules)
		{
			var raw = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			var sec = mergedRules?.GetSectionOrNull("ArmorTypes");
			if (sec == null)
				return raw;

			foreach (var entry in sec.Entries)
			{
				var k = entry.Key?.Trim();
				var v = entry.Value?.Trim();
				if (!string.IsNullOrEmpty(k) && !string.IsNullOrEmpty(v))
					raw[k] = v;
			}

			var resolved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (var key in raw.Keys)
			{
				var cur = key;
				for (var depth = 0; depth < 8; depth++)
				{
					if (ArmorMap.TryGetValue(cur, out var canonical))
					{
						resolved[key] = canonical;
						break;
					}

					if (!raw.TryGetValue(cur, out var next) || string.IsNullOrEmpty(next))
						break;

					if (next.EndsWith('%'))
					{
						resolved[key] = "Concrete";
						break;
					}

					cur = next;
				}
			}

			return resolved;
		}

		static string ResolveArmorType(string rawArmor, Dictionary<string, string> customArmorMap)
		{
			if (string.IsNullOrWhiteSpace(rawArmor))
				return "None";

			var trimmed = rawArmor.Trim();
			if (ArmorMap.TryGetValue(trimmed, out var canonical))
				return canonical;

			if (customArmorMap != null && customArmorMap.TryGetValue(trimmed, out var mapped))
				return mapped;

			return "None";
		}

		static HashSet<string> CollectActorsWithTrait(IReadOnlyList<MiniYamlNode> mergedRules, string traitName)
		{
			var actors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			if (mergedRules == null || string.IsNullOrEmpty(traitName))
				return actors;

			var prefix = traitName + "@";
			foreach (var node in mergedRules)
			{
				if (string.IsNullOrEmpty(node.Key) || node.Key.StartsWith('^') || node.Value?.Nodes == null)
					continue;

				if (node.Value.Nodes.Any(c =>
					c.Key.Equals(traitName, StringComparison.OrdinalIgnoreCase)
					|| c.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
					actors.Add(node.Key);
			}

			return actors;
		}

		static Dictionary<string, string> CollectSequenceIconFilenames(IReadOnlyFileSystem fs, string[] yamlFiles)
		{
			var icons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			if (fs == null || yamlFiles == null)
				return icons;

			foreach (var file in yamlFiles)
			{
				if (!fs.TryOpen(file, out var stream))
					continue;

				using (stream)
				{
					foreach (var node in MiniYaml.FromStream(stream, file))
					{
						if (string.IsNullOrEmpty(node.Key) || node.Key.StartsWith('^') || node.Value?.Nodes == null)
							continue;

						var iconNode = node.Value.Nodes.FirstOrDefault(c => c.Key.Equals("icon", StringComparison.OrdinalIgnoreCase));
						var fnNode = iconNode?.Value?.Nodes?.FirstOrDefault(c => c.Key.Equals("Filename", StringComparison.OrdinalIgnoreCase));
						var fn = fnNode?.Value?.Value?.Trim();
						if (!string.IsNullOrEmpty(fn))
							icons[node.Key] = fn;
					}
				}
			}

			return icons;
		}

		static HashSet<string> CollectTopLevelYamlKeys(IReadOnlyFileSystem fs, string[] yamlFiles)
		{
			var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			if (fs == null || yamlFiles == null)
				return keys;

			foreach (var file in yamlFiles)
			{
				if (!fs.TryOpen(file, out var stream))
					continue;

				using (stream)
				{
					foreach (var node in MiniYaml.FromStream(stream, file))
						if (!string.IsNullOrEmpty(node.Key))
							keys.Add(node.Key);
				}
			}

			return keys;
		}

		static byte[] SerializeNodes(IReadOnlyList<MiniYamlNode> nodes)
		{
			if (nodes == null || nodes.Count == 0)
				return Array.Empty<byte>();

			var list = nodes as List<MiniYamlNode> ?? nodes.ToList();
			var text = list.WriteToString();
			return new UTF8Encoding(false).GetBytes(text);
		}

		static string SanitizeYamlScalar(string value)
		{
			return (value ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
		}

		static bool IsYes(string value)
		{
			return !string.IsNullOrEmpty(value) && (value.Equals("yes", StringComparison.OrdinalIgnoreCase)
				|| value.Equals("true", StringComparison.OrdinalIgnoreCase)
				|| value == "1");
		}

		static bool IsNo(string value)
		{
			return !string.IsNullOrEmpty(value) && (value.Equals("no", StringComparison.OrdinalIgnoreCase)
				|| value.Equals("false", StringComparison.OrdinalIgnoreCase)
				|| value == "0");
		}

		static int ParseInt(string raw, int fallback)
		{
			if (string.IsNullOrWhiteSpace(raw))
				return fallback;
			return int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;
		}

		static double ParseDouble(string raw, double fallback)
		{
			if (string.IsNullOrWhiteSpace(raw))
				return fallback;
			return double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;
		}
	}
}
