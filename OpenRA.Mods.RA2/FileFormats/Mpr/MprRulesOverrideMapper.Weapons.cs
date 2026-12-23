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
using System.Numerics;

namespace OpenRA.Mods.RA2.FileFormats.Mpr
{
	public static partial class MprRulesOverrideMapper
	{
		static void ApplyBuildTreeOverrides(
			string sectionName,
			MprActorRuleProfile profile,
			MprRulesCatalog catalog,
			ActorOverrideState state,
			PendingBuildTreeState bt,
			string label,
			Action<string> logWarning)
		{
			if (!RequireTrait(profile, "Buildable", sectionName, "Prerequisite/TechLevel", string.Empty, label, logWarning))
				return;

			// Negative TechLevel (e.g. -1) or TechLevel > 10 unconditionally disables production in RA2.
			if (bt.HasTechLevel && (bt.TechLevel < BigInteger.Zero || bt.TechLevel > 10))
			{
				state.SetField("Buildable", "Prerequisites", "~disabled");
				return;
			}

			var prereqs = new List<string>();
			var existingRaw = profile.GetTraitFieldValue("Buildable", "Prerequisites") ?? string.Empty;
			var existingTokens = existingRaw
				.Split(',', StringSplitOptions.RemoveEmptyEntries)
				.Select(t => t.Trim())
				.Where(t => t.Length > 0)
				.ToList();

			if (bt.HasPrerequisiteKey)
			{
				if (!string.IsNullOrWhiteSpace(bt.RawPrerequisite))
				{
					foreach (var part in bt.RawPrerequisite.Split(',', StringSplitOptions.RemoveEmptyEntries))
					{
						var token = part.Trim();
						if (PrerequisiteTokenMap.TryGetValue(token, out var mapped))
						{
							AddUnique(prereqs, mapped);
						}
						else
						{
							var alias = MprMapMapper.NormalizeActorAlias(token);
							if (alias != null && catalog.TryGetActorProfile(alias, out var reqActor))
								AddUnique(prereqs, reqActor.YamlKey);
							else
								logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}] Prerequisite token '{token}' is unknown, skipping token.");
						}
					}
				}

				// Preserve existing faction gate (~structures.*, ~gaweap, ~naweap, ~gapile, etc.) unless Owner/RequiredHouses replaces it.
				if (!bt.HasOwnerKey && !bt.HasRequiredHouses)
				{
					foreach (var existing in existingTokens.Where(t => t.StartsWith("~", StringComparison.Ordinal) && !t.Equals("~disabled", StringComparison.OrdinalIgnoreCase)))
						AddUnique(prereqs, existing);
				}
			}
			else
			{
				foreach (var existing in existingTokens)
				{
					if ((bt.HasOwnerKey || bt.HasRequiredHouses) &&
						(existing.StartsWith("~faction.", StringComparison.OrdinalIgnoreCase) ||
						 existing.StartsWith("~infantry.", StringComparison.OrdinalIgnoreCase) ||
						 existing.StartsWith("~vehicles.", StringComparison.OrdinalIgnoreCase) ||
						 existing.StartsWith("~aircraft.", StringComparison.OrdinalIgnoreCase)))
						continue;

					if (existing.Equals("~disabled", StringComparison.OrdinalIgnoreCase) && bt.HasTechLevel && bt.TechLevel >= 0 && bt.TechLevel <= 10)
						continue;

					AddUnique(prereqs, existing);
				}
			}

			var allowedCountries = ParseCountrySet(bt.HasRequiredHouses ? bt.RawRequiredHouses : bt.HasOwnerKey ? bt.RawOwner : null);
			if (allowedCountries != null && allowedCountries.Count > 0)
			{
				var hasAllAllied = AlliedCountries.All(allowedCountries.Contains);
				var hasAllSoviet = SovietCountries.All(allowedCountries.Contains);
				if (hasAllAllied && !hasAllSoviet && allowedCountries.Count == AlliedCountries.Length)
					AddUnique(prereqs, "~faction.allies");
				else if (hasAllSoviet && !hasAllAllied && allowedCountries.Count == SovietCountries.Length)
					AddUnique(prereqs, "~faction.soviets");
				else if (!(hasAllAllied && hasAllSoviet))
				{
					if (allowedCountries.Count == 1)
						AddUnique(prereqs, "~faction." + allowedCountries.First());
					else
					{
						// Express multi-country subset via !faction.<excluded> on the non-included countries.
						foreach (var c in AlliedCountries.Concat(SovietCountries))
							if (!allowedCountries.Contains(c))
								AddUnique(prereqs, "!faction." + c);
					}
				}
			}

			if (bt.HasForbiddenHouses && !string.IsNullOrWhiteSpace(bt.RawForbiddenHouses))
			{
				var forbidden = ParseCountrySet(bt.RawForbiddenHouses);
				if (forbidden != null)
					foreach (var c in forbidden.OrderBy(x => x, StringComparer.Ordinal))
						AddUnique(prereqs, "!faction." + c);
			}

			if (bt.HasTechLevel && bt.TechLevel >= 1 && bt.TechLevel <= 10)
			{
				var queue = profile.GetTraitFieldValue("Buildable", "Queue") ?? string.Empty;
				string techPrereq;
				if (bt.TechLevel <= 1 && queue.Equals("Infantry", StringComparison.OrdinalIgnoreCase))
					techPrereq = "techlevel.infonly";
				else if (bt.TechLevel <= 3)
					techPrereq = "techlevel.low";
				else if (bt.TechLevel <= 6)
					techPrereq = "techlevel.medium";
				else
					techPrereq = "techlevel.unrestricted";

				AddUnique(prereqs, techPrereq);
			}

			state.SetField("Buildable", "Prerequisites", string.Join(", ", prereqs));
		}

		static void ApplyCrateRulesSection(
			MprIniSection section,
			SortedDictionary<string, SortedDictionary<string, string>> worldTraits,
			string label,
			Action<string> logWarning)
		{
			foreach (var entry in section.Entries)
			{
				if (entry.Key.Equals("CrateMaximum", StringComparison.OrdinalIgnoreCase))
				{
					if (TryParseClampedInt(entry.Value, 0, 255, section.Name, entry.Key, label, logWarning, out var maxCrates))
						SetNestedField(worldTraits, "CrateSpawner", "Maximum", maxCrates.ToString(CultureInfo.InvariantCulture));
				}
				else if (entry.Key.Equals("CrateMinimum", StringComparison.OrdinalIgnoreCase))
				{
					if (TryParseClampedInt(entry.Value, 0, 255, section.Name, entry.Key, label, logWarning, out var minCrates))
						SetNestedField(worldTraits, "CrateSpawner", "Minimum", minCrates.ToString(CultureInfo.InvariantCulture));
				}
				else if (entry.Key.Equals("CrateRegen", StringComparison.OrdinalIgnoreCase))
				{
					if (TryParseClampedDouble(entry.Value, 0.05, 60.0, section.Name, entry.Key, label, logWarning, out var minutes))
					{
						var ticks = Math.Clamp((int)Math.Round(minutes * 1500.0, MidpointRounding.AwayFromZero), 25, 100_000);
						SetNestedField(worldTraits, "CrateSpawner", "SpawnInterval", ticks.ToString(CultureInfo.InvariantCulture));
					}
				}
				else
				{
					logWarning?.Invoke($"[MPR:{label}] Section [{section.Name}] key '{entry.Key}'='{entry.Value}': unsupported CrateRules key, skipping.");
				}
			}
		}

		static void ApplyGeneralSection(
			MprIniSection section,
			SortedDictionary<string, string> basePlayerResourceValues,
			string label,
			Action<string> logWarning)
		{
			foreach (var entry in section.Entries)
			{
				if (entry.Key.Equals("GoldValue", StringComparison.OrdinalIgnoreCase))
				{
					if (TryParseClampedInt(entry.Value, 1, 100_000, section.Name, entry.Key, label, logWarning, out var oreVal))
						basePlayerResourceValues["Ore"] = oreVal.ToString(CultureInfo.InvariantCulture);
				}
				else if (entry.Key.Equals("GemValue", StringComparison.OrdinalIgnoreCase))
				{
					if (TryParseClampedInt(entry.Value, 1, 100_000, section.Name, entry.Key, label, logWarning, out var gemVal))
						basePlayerResourceValues["Gems"] = gemVal.ToString(CultureInfo.InvariantCulture);
				}
				else
				{
					logWarning?.Invoke($"[MPR:{label}] Section [{section.Name}] key '{entry.Key}'='{entry.Value}': unsupported General key, skipping.");
				}
			}
		}

		static void ApplyCombatDamageSection(
			MprIniSection section,
			MprRulesCatalog catalog,
			SortedDictionary<string, WeaponOverrideState> weaponStates,
			string label,
			Action<string> logWarning)
		{
			foreach (var entry in section.Entries)
			{
				if (entry.Key.Equals("AtomDamage", StringComparison.OrdinalIgnoreCase) &&
					catalog != null && catalog.TryGetWeaponProfile("NukePayload", out var nukeProf))
				{
					if (TryParseClampedInt(entry.Value, 0, MaxHitPointsAndCost, section.Name, entry.Key, label, logWarning, out var dmg))
					{
						var ws = GetOrAddWeaponState(weaponStates, nukeProf);
						ws.WarheadFields["Damage"] = dmg.ToString(CultureInfo.InvariantCulture);
					}
				}
				else if (entry.Key.Equals("IvanDamage", StringComparison.OrdinalIgnoreCase) &&
					catalog != null && catalog.TryGetWeaponProfile("IvanBombDetonation", out var ivanProf))
				{
					if (TryParseClampedInt(entry.Value, 0, MaxHitPointsAndCost, section.Name, entry.Key, label, logWarning, out var dmg))
					{
						var ws = GetOrAddWeaponState(weaponStates, ivanProf);
						ws.WarheadFields["Damage"] = dmg.ToString(CultureInfo.InvariantCulture);
					}
				}
				else
				{
					logWarning?.Invoke($"[MPR:{label}] Section [{section.Name}] key '{entry.Key}'='{entry.Value}': unsupported CombatDamage key, skipping.");
				}
			}
		}

		static void ApplyWeaponSection(
			MprIniSection section,
			MprWeaponRuleProfile weaponProfile,
			Dictionary<string, WarheadOverrideData> warheadOverrides,
			SortedDictionary<string, WeaponOverrideState> weaponStates,
			string label,
			Action<string> logWarning)
		{
			var state = GetOrAddWeaponState(weaponStates, weaponProfile);

			foreach (var entry in section.Entries)
			{
				var key = entry.Key;
				var raw = entry.Value;

				if (key.Equals("Damage", StringComparison.OrdinalIgnoreCase))
				{
					if (TryParseClampedInt(raw, -MaxHitPointsAndCost, MaxHitPointsAndCost, section.Name, key, label, logWarning, out var dmg))
						state.WarheadFields["Damage"] = dmg.ToString(CultureInfo.InvariantCulture);
				}
				else if (key.Equals("ROF", StringComparison.OrdinalIgnoreCase))
				{
					if (TryParseClampedInt(raw, 1, 10_000, section.Name, key, label, logWarning, out var rof))
						state.TopFields["ReloadDelay"] = rof.ToString(CultureInfo.InvariantCulture);
				}
				else if (key.Equals("Range", StringComparison.OrdinalIgnoreCase))
				{
					if (TryParseClampedDouble(raw, 0.1, 128.0, section.Name, key, label, logWarning, out var rangeCells))
						state.TopFields["Range"] = FormatCellsAsWDist(rangeCells, 128);
				}
				else if (key.Equals("MinimumRange", StringComparison.OrdinalIgnoreCase))
				{
					if (TryParseClampedDouble(raw, 0.0, 64.0, section.Name, key, label, logWarning, out var minCells))
						state.TopFields["MinRange"] = FormatCellsAsWDist(minCells, 64);
				}
				else if (key.Equals("Burst", StringComparison.OrdinalIgnoreCase))
				{
					if (TryParseClampedInt(raw, 1, 50, section.Name, key, label, logWarning, out var burst))
						state.TopFields["Burst"] = burst.ToString(CultureInfo.InvariantCulture);
				}
				else if (key.Equals("Speed", StringComparison.OrdinalIgnoreCase))
				{
					if (!weaponProfile.HasProjectile)
					{
						logWarning?.Invoke($"[MPR:{label}] Section [{section.Name}] key '{key}'='{raw}': weapon '{weaponProfile.YamlKey}' has no Projectile node, skipping.");
						continue;
					}

					if (TryParseClampedInt(raw, 1, 10_000, section.Name, key, label, logWarning, out var projSpeed))
					{
						var scaledProjSpeed = Math.Clamp(projSpeed * 10, 10, 100_000);
						state.ProjectileFields["Speed"] = scaledProjSpeed.ToString(CultureInfo.InvariantCulture);
					}
				}
				else if (key.Equals("Warhead", StringComparison.OrdinalIgnoreCase))
				{
					var whName = raw?.Trim();
					if (!string.IsNullOrEmpty(whName) && warheadOverrides.TryGetValue(whName, out var whData))
					{
						if (whData.SpreadWDist.HasValue)
							state.WarheadFields["Spread"] = whData.SpreadWDist.Value.ToString(CultureInfo.InvariantCulture);
						if (whData.Versus != null)
							foreach (var kv in whData.Versus)
								state.VersusFields[kv.Key] = kv.Value;
					}
					else
					{
						logWarning?.Invoke($"[MPR:{label}] Section [{section.Name}] key '{key}'='{raw}': warhead reassignment without inline Verses/CellSpread override is unsupported, skipping.");
					}
				}
				else
				{
					logWarning?.Invoke($"[MPR:{label}] Section [{section.Name}] key '{key}'='{raw}': unsupported weapon override key, skipping.");
				}
			}

			if (!state.HasAny)
				weaponStates.Remove(weaponProfile.YamlKey);
		}

		static WeaponOverrideState GetOrAddWeaponState(SortedDictionary<string, WeaponOverrideState> weaponStates, MprWeaponRuleProfile profile)
		{
			if (!weaponStates.TryGetValue(profile.YamlKey, out var state))
			{
				state = new WeaponOverrideState
				{
					DamageWarheadKey = profile.DamageWarheadKey,
					DamageWarheadType = profile.DamageWarheadType,
					ProjectileType = profile.ProjectileType
				};
				weaponStates[profile.YamlKey] = state;
			}

			return state;
		}

		static bool TryResolveWeaponProfile(string rawName, MprRulesCatalog catalog, out MprWeaponRuleProfile profile)
		{
			profile = null;
			if (catalog == null || string.IsNullOrWhiteSpace(rawName))
				return false;

			var trimmed = rawName.Trim();
			if (WeaponAliases.TryGetValue(trimmed, out var alias))
				trimmed = alias;

			return catalog.TryGetWeaponProfile(trimmed, out profile);
		}

		static List<MiniYamlNode> BuildActorYamlNodes(SortedDictionary<string, ActorOverrideState> actorStates)
		{
			if (actorStates.Count == 0)
				return new List<MiniYamlNode>();

			var result = new List<MiniYamlNode>(actorStates.Count);
			foreach (var (actorKey, state) in actorStates)
			{
				if (!state.HasAny)
					continue;

				var children = new List<MiniYamlNode>(state.BareNodes.Count + state.TraitFields.Count);
				foreach (var bare in state.BareNodes)
					children.Add(new MiniYamlNode(bare, new MiniYaml(null)));

				foreach (var (traitKey, fields) in state.TraitFields)
				{
					var fieldNodes = new List<MiniYamlNode>(fields.Count);
					foreach (var (fKey, fVal) in fields)
						fieldNodes.Add(new MiniYamlNode(fKey, fVal));

					children.Add(new MiniYamlNode(traitKey, new MiniYaml(null, fieldNodes)));
				}

				result.Add(new MiniYamlNode(actorKey, new MiniYaml(null, children)));
			}

			return result;
		}

		static List<MiniYamlNode> BuildTraitMapYamlNodes(SortedDictionary<string, SortedDictionary<string, string>> traits)
		{
			if (traits.Count == 0)
				return new List<MiniYamlNode>();

			var nodes = new List<MiniYamlNode>(traits.Count);
			foreach (var (traitKey, fields) in traits)
			{
				var fieldNodes = fields.Select(kv => new MiniYamlNode(kv.Key, kv.Value)).ToList();
				nodes.Add(new MiniYamlNode(traitKey, new MiniYaml(null, fieldNodes)));
			}

			return nodes;
		}

		static List<MiniYamlNode> BuildBasePlayerYamlNodes(SortedDictionary<string, string> resourceValues)
		{
			if (resourceValues.Count == 0)
				return new List<MiniYamlNode>();

			var valNodes = resourceValues.Select(kv => new MiniYamlNode(kv.Key, kv.Value)).ToList();
			return new List<MiniYamlNode>
			{
				new("PlayerResources", new MiniYaml(null, new List<MiniYamlNode>
				{
					new("ResourceValues", new MiniYaml(null, valNodes))
				}))
			};
		}

		static List<MiniYamlNode> BuildWeaponYamlNodes(
			SortedDictionary<string, WeaponOverrideState> weaponStates,
			SortedDictionary<string, SynthesizedWeaponSpec> synthesizedWeapons)
		{
			if (weaponStates.Count == 0 && synthesizedWeapons.Count == 0)
				return new List<MiniYamlNode>();

			var nodes = new List<MiniYamlNode>(weaponStates.Count + synthesizedWeapons.Count);
			foreach (var (weaponKey, state) in weaponStates)
			{
				if (!state.HasAny)
					continue;

				var children = new List<MiniYamlNode>();
				foreach (var (k, v) in state.TopFields)
					children.Add(new MiniYamlNode(k, v));

				if (state.ProjectileFields.Count > 0)
				{
					var projNodes = state.ProjectileFields.Select(kv => new MiniYamlNode(kv.Key, kv.Value)).ToList();
					var projType = string.IsNullOrWhiteSpace(state.ProjectileType) ? "Bullet" : state.ProjectileType;
					children.Add(new MiniYamlNode("Projectile", new MiniYaml(projType, projNodes)));
				}

				if (state.WarheadFields.Count > 0 || state.VersusFields.Count > 0)
				{
					var whChildren = state.WarheadFields.Select(kv => new MiniYamlNode(kv.Key, kv.Value)).ToList();
					if (state.VersusFields.Count > 0)
					{
						var versusChildren = state.VersusFields.Select(kv => new MiniYamlNode(kv.Key, kv.Value)).ToList();
						whChildren.Add(new MiniYamlNode("Versus", new MiniYaml(null, versusChildren)));
					}

					var whType = string.IsNullOrWhiteSpace(state.DamageWarheadType) ? "SpreadDamage" : state.DamageWarheadType;
					children.Add(new MiniYamlNode(state.DamageWarheadKey, new MiniYaml(whType, whChildren)));
				}

				nodes.Add(new MiniYamlNode(weaponKey, new MiniYaml(null, children)));
			}

			foreach (var (synthKey, spec) in synthesizedWeapons)
			{
				var children = new List<MiniYamlNode>
				{
					new("Inherits", spec.BaseWeaponKey)
				};

				var hasExplicitRange = weaponStates.TryGetValue(spec.BaseWeaponKey, out var baseState) && baseState.TopFields.ContainsKey("Range");
				if (!hasExplicitRange && !string.IsNullOrEmpty(spec.Range))
					children.Add(new MiniYamlNode("Range", spec.Range));

				var hasExplicitRof = baseState != null && baseState.TopFields.ContainsKey("ReloadDelay");
				if (!hasExplicitRof && !string.IsNullOrEmpty(spec.ReloadDelay))
					children.Add(new MiniYamlNode("ReloadDelay", spec.ReloadDelay));

				if (!string.IsNullOrEmpty(spec.Report))
					children.Add(new MiniYamlNode("Report", spec.Report));

				if (!string.IsNullOrEmpty(spec.ValidTargets))
					children.Add(new MiniYamlNode("ValidTargets", spec.ValidTargets));

				var projChildren = spec.ProjectileFields.Select(kv => new MiniYamlNode(kv.Key, kv.Value)).ToList();
				children.Add(new MiniYamlNode("Projectile", new MiniYaml(spec.ProjectileType, projChildren)));

				nodes.Add(new MiniYamlNode(synthKey, new MiniYaml(null, children)));
			}

			return nodes;
		}

		static HashSet<string> ParseCountrySet(string raw)
		{
			if (string.IsNullOrWhiteSpace(raw))
				return null;

			var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var token in raw.Split(',', StringSplitOptions.RemoveEmptyEntries))
			{
				var t = token.Trim();
				if (HouseToCountryFaction.TryGetValue(t, out var mapped))
					set.Add(mapped);
			}

			return set;
		}

		static void AddUnique(List<string> list, string item)
		{
			if (!string.IsNullOrEmpty(item) && !list.Contains(item, StringComparer.OrdinalIgnoreCase))
				list.Add(item);
		}

		static void SetNestedField(SortedDictionary<string, SortedDictionary<string, string>> map, string outerKey, string innerKey, string val)
		{
			if (!map.TryGetValue(outerKey, out var inner))
			{
				inner = new SortedDictionary<string, string>(StringComparer.Ordinal);
				map[outerKey] = inner;
			}

			inner[innerKey] = val;
		}

		static string FormatCellsAsWDist(double cells, int maxCells)
		{
			var totalWDist = Math.Clamp((int)Math.Round(cells * 1024.0, MidpointRounding.AwayFromZero), 0, maxCells * 1024);
			return string.Create(CultureInfo.InvariantCulture, $"{totalWDist / 1024}c{totalWDist % 1024}");
		}

		static string FormatDouble(double value) =>
			value.ToString("0.######", CultureInfo.InvariantCulture);

		static bool RequireTrait(
			MprActorRuleProfile profile,
			string traitName,
			string sectionName,
			string key,
			string raw,
			string label,
			Action<string> logWarning)
		{
			if (profile.HasTrait(traitName))
				return true;

			logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}] key '{key}'='{raw}': actor '{profile.YamlKey}' does not have '{traitName}' trait, skipping.");
			return false;
		}

		static bool TryParseIniBool(string raw, string sectionName, string key, string label, Action<string> logWarning, out bool value)
		{
			value = false;
			if (!string.IsNullOrWhiteSpace(raw))
			{
				var v = raw.Trim();
				if (v.Equals("yes", StringComparison.OrdinalIgnoreCase) || v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("1", StringComparison.Ordinal))
				{
					value = true;
					return true;
				}

				if (v.Equals("no", StringComparison.OrdinalIgnoreCase) || v.Equals("false", StringComparison.OrdinalIgnoreCase) || v.Equals("0", StringComparison.Ordinal))
				{
					value = false;
					return true;
				}
			}

			logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}] key '{key}'='{raw}': malformed boolean value, skipping.");
			return false;
		}

		static bool TryParseBigInt(string raw, string sectionName, string key, string label, Action<string> logWarning, out BigInteger value)
		{
			value = BigInteger.Zero;
			if (!string.IsNullOrWhiteSpace(raw) &&
				BigInteger.TryParse(raw.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value))
				return true;

			logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}] key '{key}'='{raw}': malformed integer value, skipping.");
			return false;
		}

		static bool TryParseClampedInt(string raw, int min, int max, string sectionName, string key, string label, Action<string> logWarning, out int result)
		{
			result = 0;
			if (!TryParseBigInt(raw, sectionName, key, label, logWarning, out var big))
				return false;

			if (big < min)
			{
				result = min;
				logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}] key '{key}'='{raw}': unsafe value below minimum {min}, clamped to {result}.");
				return true;
			}

			if (big > max)
			{
				result = max;
				logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}] key '{key}'='{raw}': unsafe value above maximum {max}, clamped to {result}.");
				return true;
			}

			result = (int)big;
			return true;
		}

		static bool TryParseClampedDouble(string raw, double min, double max, string sectionName, string key, string label, Action<string> logWarning, out double result)
		{
			result = 0;
			if (string.IsNullOrWhiteSpace(raw) ||
				!double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ||
				double.IsNaN(parsed))
			{
				logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}] key '{key}'='{raw}': malformed numeric value, skipping.");
				return false;
			}

			if (parsed < min)
			{
				result = min;
				logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}] key '{key}'='{raw}': unsafe value below minimum {min.ToString(CultureInfo.InvariantCulture)}, clamped to {result.ToString(CultureInfo.InvariantCulture)}.");
				return true;
			}

			if (parsed > max)
			{
				result = max;
				logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}] key '{key}'='{raw}': unsafe value above maximum {max.ToString(CultureInfo.InvariantCulture)}, clamped to {result.ToString(CultureInfo.InvariantCulture)}.");
				return true;
			}

			result = parsed;
			return true;
		}

		static HashSet<string> CollectDeclaredHouses(MprIniDocument doc)
		{
			var houses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var listSectionName in new[] { "Houses", "Countries" })
			{
				var sec = doc.GetSectionOrNull(listSectionName);
				if (sec == null)
					continue;

				foreach (var entry in sec.Entries)
					if (!string.IsNullOrWhiteSpace(entry.Value))
						houses.Add(entry.Value.Trim());
			}

			return houses;
		}

		static bool IsMapOrHouseSection(MprIniSection section, HashSet<string> declaredHouses) =>
			StandardMapAndHouseSections.Contains(section.Name) ||
			declaredHouses.Contains(section.Name) ||
			section.TryGetValue("PlayerControl", out _);
	}
}
