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
using System.Linq;
using System.Runtime.CompilerServices;
using OpenRA.FileSystem;
using OpenRA.Primitives;

namespace OpenRA.Mods.RA2.FileFormats.Mpr
{
	public sealed class MprTilesetInfo
	{
		readonly Dictionary<ushort, Color[]> templates = new();
		public string Id { get; }
		public Color DefaultColor { get; }
		public Color OreColor { get; }

		public MprTilesetInfo(string id, Color defaultColor, Color oreColor, Dictionary<ushort, Color[]> templates)
		{
			Id = id;
			DefaultColor = defaultColor;
			OreColor = oreColor;
			this.templates = templates;
		}

		public bool IsValidTile(ushort templateId, byte subTile) =>
			templates.TryGetValue(templateId, out var tiles) && subTile < tiles.Length && tiles[subTile].A > 0;

		public Color GetTileColor(ushort templateId, byte subTile)
		{
			if (templates.TryGetValue(templateId, out var tiles) && subTile < tiles.Length && tiles[subTile].A > 0)
				return tiles[subTile];

			return DefaultColor;
		}
	}

	public sealed class MprActorRuleProfile
	{
		readonly Dictionary<string, Dictionary<string, string>> fieldsByTrait;

		public string YamlKey { get; }
		public IReadOnlyCollection<string> TraitKeys =>
			fieldsByTrait != null ? fieldsByTrait.Keys : Array.Empty<string>();

		public MprActorRuleProfile(string yamlKey, Dictionary<string, Dictionary<string, string>> fieldsByTrait = null)
		{
			YamlKey = yamlKey;
			if (fieldsByTrait != null)
				this.fieldsByTrait = new Dictionary<string, Dictionary<string, string>>(fieldsByTrait, StringComparer.Ordinal);
		}

		public bool HasTrait(string traitNodeKey) =>
			fieldsByTrait == null || fieldsByTrait.ContainsKey(traitNodeKey);

		public bool HasExactTrait(string traitNodeKey) =>
			fieldsByTrait != null && fieldsByTrait.ContainsKey(traitNodeKey);

		public string FindTraitKeyIgnoreCase(string traitNodeKey)
		{
			if (fieldsByTrait == null)
				return traitNodeKey;

			if (fieldsByTrait.ContainsKey(traitNodeKey))
				return traitNodeKey;

			foreach (var key in fieldsByTrait.Keys)
				if (key.Equals(traitNodeKey, StringComparison.OrdinalIgnoreCase))
					return key;

			return null;
		}

		public bool HasTraitField(string traitNodeKey, string fieldKey) =>
			fieldsByTrait != null &&
			fieldsByTrait.TryGetValue(traitNodeKey, out var fields) &&
			fields.ContainsKey(fieldKey);

		public string GetTraitFieldValue(string traitNodeKey, string fieldKey) =>
			fieldsByTrait != null &&
			fieldsByTrait.TryGetValue(traitNodeKey, out var fields) &&
			fields.TryGetValue(fieldKey, out var val)
				? val
				: null;
	}

	public sealed class MprWeaponRuleProfile
	{
		static readonly IReadOnlyDictionary<string, string> EmptyFields = new Dictionary<string, string>();

		public string YamlKey { get; }
		public string DamageWarheadKey { get; }
		public string DamageWarheadType { get; }
		public bool HasProjectile { get; }
		public string Range { get; }
		public string ReloadDelay { get; }
		public string Report { get; }
		public string ValidTargets { get; }
		public string ProjectileType { get; }
		public IReadOnlyDictionary<string, string> ProjectileFields { get; }

		public MprWeaponRuleProfile(
			string yamlKey,
			string damageWarheadKey = "Warhead@1Dam",
			bool hasProjectile = true,
			string range = null,
			string reloadDelay = null,
			string report = null,
			string validTargets = null,
			string projectileType = null,
			IReadOnlyDictionary<string, string> projectileFields = null,
			string damageWarheadType = "SpreadDamage")
		{
			YamlKey = yamlKey;
			DamageWarheadKey = damageWarheadKey;
			DamageWarheadType = string.IsNullOrWhiteSpace(damageWarheadType) ? "SpreadDamage" : damageWarheadType;
			HasProjectile = hasProjectile;
			Range = range;
			ReloadDelay = reloadDelay;
			Report = report;
			ValidTargets = validTargets;
			ProjectileType = projectileType;
			ProjectileFields = projectileFields ?? EmptyFields;
		}
	}

	/// <summary>
	/// Lazily loads and caches valid actor profiles, weapon profiles, and tileset template/color tables per <see cref="IReadOnlyFileSystem"/>.
	/// </summary>
	public sealed class MprRulesCatalog
	{
		static readonly ConditionalWeakTable<IReadOnlyFileSystem, MprRulesCatalog> Cache = new();
		static readonly HashSet<string> ExcludedActorKeys = new(StringComparer.OrdinalIgnoreCase)
		{
			"World", "Player", "EditorWorld", "EditorPlayer"
		};

		readonly IReadOnlyFileSystem fileSystem;
		readonly object sync = new();
		readonly Dictionary<string, string> tilesetPathsById = new(StringComparer.OrdinalIgnoreCase);
		readonly Dictionary<string, MprTilesetInfo> loadedTilesets = new(StringComparer.OrdinalIgnoreCase);
		HashSet<string> knownActors;
		Dictionary<string, MprActorRuleProfile> actorProfiles;
		Dictionary<string, MprWeaponRuleProfile> weaponProfiles;
		bool manifestLoaded;

		MprRulesCatalog(IReadOnlyFileSystem fileSystem)
		{
			this.fileSystem = fileSystem;
		}

		public MprRulesCatalog(
			IEnumerable<string> knownActors,
			IEnumerable<MprTilesetInfo> tilesets,
			IDictionary<string, MprActorRuleProfile> actorProfiles = null,
			IDictionary<string, MprWeaponRuleProfile> weaponProfiles = null)
		{
			manifestLoaded = true;
			this.knownActors = new HashSet<string>(knownActors ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
			this.actorProfiles = new Dictionary<string, MprActorRuleProfile>(StringComparer.OrdinalIgnoreCase);
			if (actorProfiles != null)
				foreach (var kv in actorProfiles)
					this.actorProfiles[kv.Key] = kv.Value;

			foreach (var actor in this.knownActors)
				if (!this.actorProfiles.ContainsKey(actor))
					this.actorProfiles[actor] = new MprActorRuleProfile(actor);

			this.weaponProfiles = new Dictionary<string, MprWeaponRuleProfile>(StringComparer.OrdinalIgnoreCase);
			if (weaponProfiles != null)
				foreach (var kv in weaponProfiles)
					this.weaponProfiles[kv.Key] = kv.Value;

			if (tilesets != null)
				foreach (var ts in tilesets)
					loadedTilesets[ts.Id] = ts;
		}

		public static MprRulesCatalog ForFileSystem(IReadOnlyFileSystem context)
		{
			if (context == null)
				return null;

			return Cache.GetValue(context, fs => new MprRulesCatalog(fs));
		}

		public bool IsKnownActor(string actorName)
		{
			if (string.IsNullOrEmpty(actorName))
				return false;

			EnsureManifestAndActors();
			return knownActors == null || knownActors.Count == 0 || knownActors.Contains(actorName);
		}

		public bool HasStrictActorCatalog
		{
			get
			{
				EnsureManifestAndActors();
				return actorProfiles != null && actorProfiles.Count > 0;
			}
		}

		public bool TryGetActorProfile(string actorName, out MprActorRuleProfile profile)
		{
			profile = null;
			EnsureManifestAndActors();
			return !string.IsNullOrEmpty(actorName) && actorProfiles != null && actorProfiles.TryGetValue(actorName, out profile);
		}

		public bool TryGetWeaponProfile(string weaponName, out MprWeaponRuleProfile profile)
		{
			profile = null;
			EnsureManifestAndActors();
			return !string.IsNullOrEmpty(weaponName) && weaponProfiles != null && weaponProfiles.TryGetValue(weaponName, out profile);
		}

		public bool HasTileset(string tilesetId)
		{
			if (string.IsNullOrEmpty(tilesetId))
				return false;

			EnsureManifestAndActors();
			lock (sync)
			{
				if (loadedTilesets.ContainsKey(tilesetId))
					return true;

				return tilesetPathsById.TryGetValue(tilesetId, out var path) && fileSystem != null && fileSystem.Exists(path);
			}
		}

		public MprTilesetInfo GetTileset(string tilesetId)
		{
			if (string.IsNullOrEmpty(tilesetId))
				return null;

			EnsureManifestAndActors();
			lock (sync)
			{
				if (loadedTilesets.TryGetValue(tilesetId, out var cached))
					return cached;

				if (!tilesetPathsById.TryGetValue(tilesetId, out var path) || fileSystem == null || !fileSystem.Exists(path))
					return null;

				var loaded = ParseTileset(fileSystem, path, tilesetId);
				if (loaded != null)
					loadedTilesets[tilesetId] = loaded;

				return loaded;
			}
		}

		void EnsureManifestAndActors()
		{
			if (manifestLoaded)
				return;

			lock (sync)
			{
				if (manifestLoaded)
					return;

				knownActors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				actorProfiles = new Dictionary<string, MprActorRuleProfile>(StringComparer.OrdinalIgnoreCase);
				weaponProfiles = new Dictionary<string, MprWeaponRuleProfile>(StringComparer.OrdinalIgnoreCase);

				if (fileSystem != null)
				{
					var modYamlPath = fileSystem.Exists("yr|mod.yaml") ? "yr|mod.yaml" :
						fileSystem.Exists("ra2|mod.yaml") ? "ra2|mod.yaml" :
						fileSystem.Exists("mod.yaml") ? "mod.yaml" : null;

					if (modYamlPath != null)
					{
						try
						{
							using var modStream = fileSystem.Open(modYamlPath);
							var modNodes = MiniYaml.FromStream(modStream, modYamlPath).ToDictionary(n => n.Key, n => n.Value);

							if (modNodes.TryGetValue("Rules", out var rulesYaml))
								LoadActorCatalog(rulesYaml);

							if (modNodes.TryGetValue("Weapons", out var weaponsYaml))
								LoadWeaponCatalog(weaponsYaml);

							if (modNodes.TryGetValue("TileSets", out var tilesetsYaml))
							{
								foreach (var tsEntry in tilesetsYaml.Nodes)
								{
									var path = tsEntry.Key;
									if (path.IndexOf("temperat", StringComparison.OrdinalIgnoreCase) >= 0)
										tilesetPathsById["TEMPERATE"] = path;
									else if (path.IndexOf("snow", StringComparison.OrdinalIgnoreCase) >= 0)
										tilesetPathsById["SNOW"] = path;
									else if (path.IndexOf("newurban", StringComparison.OrdinalIgnoreCase) >= 0)
										tilesetPathsById["NEWURBAN"] = path;
									else if (path.IndexOf("urban", StringComparison.OrdinalIgnoreCase) >= 0)
										tilesetPathsById["URBAN"] = path;
									else if (path.IndexOf("desert", StringComparison.OrdinalIgnoreCase) >= 0)
										tilesetPathsById["DESERT"] = path;
									else if (path.IndexOf("lunar", StringComparison.OrdinalIgnoreCase) >= 0)
										tilesetPathsById["LUNAR"] = path;
								}
							}
						}
						catch
						{
							// Fall back to permissive mode if test/mock filesystem has partial mod files.
						}
					}
				}

				if (tilesetPathsById.Count == 0 && fileSystem != null)
				{
					if (fileSystem.Exists("ra2|tilesets/temperat.yaml"))
						tilesetPathsById["TEMPERATE"] = "ra2|tilesets/temperat.yaml";
					if (fileSystem.Exists("ra2|tilesets/snow.yaml"))
						tilesetPathsById["SNOW"] = "ra2|tilesets/snow.yaml";
					if (fileSystem.Exists("ra2|tilesets/urban.yaml"))
						tilesetPathsById["URBAN"] = "ra2|tilesets/urban.yaml";
					if (fileSystem.Exists("yr|tilesets/desert.yaml"))
						tilesetPathsById["DESERT"] = "yr|tilesets/desert.yaml";
					if (fileSystem.Exists("yr|tilesets/lunar.yaml"))
						tilesetPathsById["LUNAR"] = "yr|tilesets/lunar.yaml";
					if (fileSystem.Exists("yr|tilesets/newurban.yaml"))
						tilesetPathsById["NEWURBAN"] = "yr|tilesets/newurban.yaml";
				}

				manifestLoaded = true;
			}
		}

		void LoadActorCatalog(MiniYaml rulesYaml)
		{
			var ruleSources = new List<List<MiniYamlNode>>();
			foreach (var ruleEntry in rulesYaml.Nodes)
			{
				if (!fileSystem.Exists(ruleEntry.Key))
					continue;

				using var ruleStream = fileSystem.Open(ruleEntry.Key);
				var parsed = MiniYaml.FromStream(ruleStream, ruleEntry.Key);
				ruleSources.Add(parsed);

				foreach (var actorNode in parsed)
				{
					var key = actorNode.Key;
					if (string.IsNullOrEmpty(key) || key[0] == '^')
						continue;

					if (key[0] == '-')
					{
						knownActors.Remove(key[1..]);
						actorProfiles.Remove(key[1..]);
						continue;
					}

					if (!ExcludedActorKeys.Contains(key))
					{
						knownActors.Add(key);
						actorProfiles[key] = new MprActorRuleProfile(key);
					}
				}
			}

			if (ruleSources.Count == 0)
				return;

			try
			{
				foreach (var mergedActor in MiniYaml.Merge(ruleSources))
				{
					var key = mergedActor.Key;
					if (string.IsNullOrEmpty(key) || key[0] == '^' || ExcludedActorKeys.Contains(key))
						continue;

					var fieldsByTrait = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
					foreach (var traitNode in mergedActor.Value.Nodes)
					{
						if (string.IsNullOrEmpty(traitNode.Key))
							continue;

						var fields = new Dictionary<string, string>(StringComparer.Ordinal);
						foreach (var f in traitNode.Value.Nodes)
							if (!string.IsNullOrEmpty(f.Key))
								fields[f.Key] = f.Value?.Value;

						fieldsByTrait[traitNode.Key] = fields;
					}

					knownActors.Add(key);
					actorProfiles[key] = new MprActorRuleProfile(key, fieldsByTrait);
				}
			}
			catch
			{
				// Keep raw top-level actor entries if partial rules fail full inheritance resolution.
			}
		}

		void LoadWeaponCatalog(MiniYaml weaponsYaml)
		{
			var weaponSources = new List<List<MiniYamlNode>>();
			foreach (var weaponEntry in weaponsYaml.Nodes)
			{
				if (!fileSystem.Exists(weaponEntry.Key))
					continue;

				using var weaponStream = fileSystem.Open(weaponEntry.Key);
				var parsed = MiniYaml.FromStream(weaponStream, weaponEntry.Key);
				weaponSources.Add(parsed);

				foreach (var node in parsed)
				{
					var key = node.Key;
					if (string.IsNullOrEmpty(key) || key[0] == '^')
						continue;
					if (key[0] == '-')
					{
						weaponProfiles.Remove(key[1..]);
						continue;
					}

					weaponProfiles[key] = new MprWeaponRuleProfile(key);
				}
			}

			if (weaponSources.Count == 0)
				return;

			try
			{
				foreach (var mergedWeapon in MiniYaml.Merge(weaponSources))
				{
					var key = mergedWeapon.Key;
					if (string.IsNullOrEmpty(key) || key[0] == '^')
						continue;

					var hasProjectile = false;
					string damageWarheadKey = null;
					string damageWarheadType = null;
					string range = null;
					string reloadDelay = null;
					string report = null;
					string validTargets = null;
					string projectileType = null;
					Dictionary<string, string> projectileFields = null;

					foreach (var child in mergedWeapon.Value.Nodes)
					{
						if (string.IsNullOrEmpty(child.Key))
							continue;

						if (child.Key == "Range")
							range = child.Value?.Value;
						else if (child.Key == "ReloadDelay")
							reloadDelay = child.Value?.Value;
						else if (child.Key == "Report")
							report = child.Value?.Value;
						else if (child.Key == "ValidTargets")
							validTargets = child.Value?.Value;
						else if (child.Key == "Projectile")
						{
							hasProjectile = !string.IsNullOrWhiteSpace(child.Value?.Value);
							projectileType = child.Value?.Value;
							if (child.Value.Nodes.Count > 0)
							{
								projectileFields = new Dictionary<string, string>(StringComparer.Ordinal);
								foreach (var pf in child.Value.Nodes)
									if (!string.IsNullOrEmpty(pf.Key) && pf.Value?.Value != null)
										projectileFields[pf.Key] = pf.Value.Value;
							}
						}

						if (child.Key == "Warhead" || child.Key.StartsWith("Warhead@", StringComparison.Ordinal))
						{
							var isSpread = string.Equals(child.Value?.Value, "SpreadDamage", StringComparison.OrdinalIgnoreCase) ||
								child.Value.Nodes.Any(n => n.Key == "Damage");
							if (isSpread && damageWarheadKey == null)
							{
								damageWarheadKey = child.Key;
								damageWarheadType = child.Value?.Value;
							}
						}
					}

					weaponProfiles[key] = new MprWeaponRuleProfile(
						key,
						damageWarheadKey ?? "Warhead@1Dam",
						hasProjectile,
						range,
						reloadDelay,
						report,
						validTargets,
						projectileType,
						projectileFields,
						damageWarheadType ?? "SpreadDamage");
				}
			}
			catch
			{
				// Keep unmerged weapon keys as fallback.
			}
		}

		static MprTilesetInfo ParseTileset(IReadOnlyFileSystem fs, string path, string fallbackId)
		{
			try
			{
				using var stream = fs.Open(path);
				var root = MiniYaml.FromStream(stream, path).ToDictionary(n => n.Key, n => n.Value);

				var id = fallbackId;
				if (root.TryGetValue("General", out var generalNode))
				{
					var genDict = generalNode.ToDictionary();
					if (genDict.TryGetValue("Id", out var idNode) && !string.IsNullOrEmpty(idNode.Value))
						id = idNode.Value;
				}

				var terrainColors = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);
				var defaultColor = Color.FromArgb(255, 0x74, 0x55, 0x37);
				var oreColor = Color.FromArgb(255, 0xAA, 0xAA, 0x82);

				if (root.TryGetValue("Terrain", out var terrainNode))
				{
					foreach (var tt in terrainNode.Nodes)
					{
						var dict = tt.Value.ToDictionary();
						if (dict.TryGetValue("Type", out var typeNode) &&
							dict.TryGetValue("Color", out var colorNode) &&
							TryParseHexColor(colorNode.Value, out var color))
						{
							terrainColors[typeNode.Value] = color;
							if (string.Equals(typeNode.Value, "Clear", StringComparison.OrdinalIgnoreCase))
								defaultColor = color;
							else if (string.Equals(typeNode.Value, "Ore", StringComparison.OrdinalIgnoreCase))
								oreColor = color;
						}
					}
				}

				var templates = new Dictionary<ushort, Color[]>();
				if (root.TryGetValue("Templates", out var templatesNode))
				{
					foreach (var tplNode in templatesNode.Nodes)
					{
						var tplDict = tplNode.Value.ToDictionary();
						if (!tplDict.TryGetValue("Id", out var tplIdNode) ||
							!ushort.TryParse(tplIdNode.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tplId) ||
							!tplDict.TryGetValue("Tiles", out var tilesNode))
							continue;

						var maxIndex = -1;
						foreach (var tileEntry in tilesNode.Nodes)
							if (int.TryParse(tileEntry.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx) && idx > maxIndex)
								maxIndex = idx;

						if (maxIndex < 0 || maxIndex > byte.MaxValue)
							continue;

						var tileColors = new Color[maxIndex + 1];
						foreach (var tileEntry in tilesNode.Nodes)
						{
							if (!int.TryParse(tileEntry.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx) || idx < 0 || idx >= tileColors.Length)
								continue;

							var tileColor = defaultColor;
							if (!string.IsNullOrEmpty(tileEntry.Value.Value) && terrainColors.TryGetValue(tileEntry.Value.Value, out var tc))
								tileColor = tc;

							var tileDict = tileEntry.Value.ToDictionary();
							if (tileDict.TryGetValue("MinColor", out var minColorNode) && TryParseHexColor(minColorNode.Value, out var minC))
								tileColor = minC;

							tileColors[idx] = Color.FromArgb(255, tileColor.R, tileColor.G, tileColor.B);
						}

						templates[tplId] = tileColors;
					}
				}

				return new MprTilesetInfo(id, defaultColor, oreColor, templates);
			}
			catch
			{
				return null;
			}
		}

		static bool TryParseHexColor(string text, out Color color)
		{
			color = default;
			if (string.IsNullOrWhiteSpace(text))
				return false;

			var span = text.AsSpan().Trim();
			if (span.Length != 6 && span.Length != 8)
				return false;

			if (!byte.TryParse(span.Slice(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r) ||
				!byte.TryParse(span.Slice(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g) ||
				!byte.TryParse(span.Slice(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
				return false;

			byte a = 255;
			if (span.Length == 8 && !byte.TryParse(span.Slice(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out a))
				return false;

			color = Color.FromArgb(a, r, g, b);
			return true;
		}
	}
}
