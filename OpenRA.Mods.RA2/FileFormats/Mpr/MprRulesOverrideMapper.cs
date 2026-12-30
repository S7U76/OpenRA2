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
	/// <summary>
	/// Translates map-embedded Red Alert 2 / TibEd INI overrides (actors, weapons, warheads,
	/// crate rules, and supported global rules) into deterministic OpenRA MiniYaml nodes.
	/// </summary>
	public static partial class MprRulesOverrideMapper
	{
		// Ground/Naval Speed conversion: RA2 rules.ini Speed * 15 = OpenRA Mobile.Speed
		// (verified across RA2 mod rules: E1 4->60, TANY 5->75, HTNK 6->90, MTNK 7->105, ADOG 8->120, FV/DRON 10->150).
		const double GroundSpeedFactor = 15.0;

		// Aircraft Speed conversion: RA2 rules.ini Speed * 10 = OpenRA Aircraft.Speed
		// (verified across RA2 mod rules: ORCA 14->140, SHAD 14->140).
		const double AircraftSpeedFactor = 10.0;

		// Rate of turn conversion: RA2 256-step binary angle -> OpenRA 1024-step WAngle (1024 / 256 = 4).
		const double TurnSpeedFactor = 4.0;

		// Points -> GivesExperience.Experience scale matching ^GainsExperience thresholds in defaults.yaml.
		const int PointsToExperienceFactor = 20;

		const int MinPositiveStat = 1;
		const int MaxHitPointsAndCost = 1_000_000;
		const double MinRawSpeed = 0.1;
		const double MaxRawGroundSpeed = 100.0;
		const double MaxRawAircraftSpeed = 150.0;
		const int MaxConvertedSpeed = 1_500;
		const double MinSightCells = 0.0;
		const double MaxSightCells = 11.0;
		const double MinRawRot = 0.25;
		const double MaxRawRot = 255.0;
		const int MaxTurnSpeedWAngle = 1_023;
		const int MinPowerAmount = -100_000;
		const int MaxPowerAmount = 100_000;
		const int MaxBuildLimit = 1_000;
		const int MaxAmmoCount = 100;
		const int MaxPassengers = 50;

		static readonly string[] ArmorOrder =
		{
			"None", "Flak", "Plate", "Light", "Medium", "Heavy", "Wood", "Steel", "Concrete", "Drone", "Rocket"
		};

		static readonly HashSet<string> StandardMapAndHouseSections = new(StringComparer.OrdinalIgnoreCase)
		{
			"Header", "Basic", "Map", "Preview", "PreviewPack", "IsoMapPack5", "OverlayPack", "OverlayDataPack",
			"Lighting", "Digest", "SpecialFlags", "Ranking",
			"Waypoints", "Structures", "Units", "Infantry", "Aircraft", "Terrain", "Smudge",
			"Triggers", "Tags", "CellTags", "Events", "Actions", "TeamTypes", "TaskForces", "ScriptTypes",
			"AITriggerTypes", "AITriggerTypesEnable", "VariableNames", "Tutorial",
			"Houses", "Countries", "Neutral", "Special", "Civilian", "JP", "GoodGuy", "BadGuy",
			"Multi1", "Multi2", "Multi3", "Multi4", "Multi5", "Multi6", "Multi7", "Multi8",
			"Americans", "Alliance", "French", "Germans", "British",
			"Africans", "Arabs", "Confederation", "Russians", "GDI", "Nod", "YuriCountry"
		};

		static readonly HashSet<string> UnsupportedListSections = new(StringComparer.OrdinalIgnoreCase)
		{
			"AudioVisual", "AI", "IQ", "Radiation", "ElevationModel", "WallModel", "Sides",
			"MultiplayerDialogSettings", "Maximums", "SuperWeaponTypes", "WeaponTypes", "Warheads", "ProjectileTypes",
			"BuildingTypes", "InfantryTypes", "VehicleTypes", "AircraftTypes",
			"Animations", "Particles", "ParticleSystems", "VoxelAnims",
			"OverlayTypes", "SmudgeTypes", "TerrainTypes", "Tiberiums", "Colors"
		};

		static readonly Dictionary<string, string> ArmorTypeMap = new(StringComparer.OrdinalIgnoreCase)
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

		static readonly Dictionary<string, string> WeaponAliases = new(StringComparer.OrdinalIgnoreCase)
		{
			{ "goodteeth", "DogJaw" },
			{ "flaktrackgun", "FlakTrackGround" },
			{ "flaktrackaagun", "FlakTrackAir" }
		};

		static readonly HashSet<string> IgnoredDummyWeapons = new(StringComparer.OrdinalIgnoreCase)
		{
			"none", "<none>", "virtualscanner", "sapper"
		};

		static readonly HashSet<string> ReusableCarrierProjectiles = new(StringComparer.OrdinalIgnoreCase)
		{
			"Missile", "Bullet", "InstantHit", "GravityBomb", "LaserZap", "AreaBeam"
		};

		static readonly Dictionary<string, string> PrerequisiteTokenMap = new(StringComparer.OrdinalIgnoreCase)
		{
			{ "power", "power" },
			{ "gapowr", "power" },
			{ "napowr", "power" },
			{ "nanrct", "power" },
			{ "barracks", "barracks" },
			{ "gapile", "barracks" },
			{ "nahand", "barracks" },
			{ "proc", "refinery" },
			{ "refinery", "refinery" },
			{ "garefn", "refinery" },
			{ "narefn", "refinery" },
			{ "radar", "radar" },
			{ "gaairc", "radar" },
			{ "amradr", "radar" },
			{ "naradr", "radar" },
			{ "weap", "gaweap" },
			{ "tech", "gatech" },
			{ "gacnst", "structures.allies" },
			{ "nacnst", "structures.soviets" }
		};

		static readonly Dictionary<string, string> HouseToCountryFaction = new(StringComparer.OrdinalIgnoreCase)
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
			{ "Russia", "russia" }
		};

		static readonly string[] AlliedCountries = { "america", "england", "france", "germany", "korea" };
		static readonly string[] SovietCountries = { "cuba", "libya", "iraq", "russia" };

		sealed class ActorOverrideState
		{
			public readonly SortedDictionary<string, SortedDictionary<string, string>> TraitFields = new(StringComparer.Ordinal);
			public readonly SortedSet<string> BareNodes = new(StringComparer.Ordinal);

			public bool HasAny => TraitFields.Count > 0 || BareNodes.Count > 0;

			public void SetField(string traitKey, string fieldKey, string value)
			{
				BareNodes.Remove("-" + traitKey);
				if (!TraitFields.TryGetValue(traitKey, out var fields))
				{
					fields = new SortedDictionary<string, string>(StringComparer.Ordinal);
					TraitFields[traitKey] = fields;
				}

				fields[fieldKey] = value;
			}

			public void AddRemoval(string traitKey)
			{
				TraitFields.Remove(traitKey);
				BareNodes.Add("-" + traitKey);
			}
		}

		sealed class WarheadOverrideData
		{
			public int? SpreadWDist;
			public SortedDictionary<string, string> Versus;
		}

		sealed class WeaponOverrideState
		{
			public string DamageWarheadKey = "Warhead@1Dam";
			public string DamageWarheadType = "SpreadDamage";
			public string ProjectileType;
			public readonly SortedDictionary<string, string> TopFields = new(StringComparer.Ordinal);
			public readonly SortedDictionary<string, string> ProjectileFields = new(StringComparer.Ordinal);
			public readonly SortedDictionary<string, string> WarheadFields = new(StringComparer.Ordinal);
			public readonly SortedDictionary<string, string> VersusFields = new(StringComparer.Ordinal);

			public bool HasAny =>
				TopFields.Count > 0 ||
				ProjectileFields.Count > 0 ||
				WarheadFields.Count > 0 ||
				VersusFields.Count > 0;
		}

		sealed class SynthesizedWeaponSpec
		{
			public string BaseWeaponKey;
			public string Range;
			public string ReloadDelay;
			public string Report;
			public string ValidTargets;
			public string ProjectileType;
			public readonly SortedDictionary<string, string> ProjectileFields = new(StringComparer.Ordinal);
		}

		sealed class PendingBuildTreeState
		{
			public bool HasPrerequisiteKey;
			public string RawPrerequisite;
			public bool HasOwnerKey;
			public string RawOwner;
			public bool HasRequiredHouses;
			public string RawRequiredHouses;
			public bool HasForbiddenHouses;
			public string RawForbiddenHouses;
			public bool HasTechLevel;
			public BigInteger TechLevel;
		}

		public static MprMappedRuleOverrides BuildOverrides(
			MprIniDocument doc,
			MprRulesCatalog catalog,
			string sourceName = null,
			Action<string> logWarning = null)
		{
			if (doc == null || doc.Sections.Count == 0)
				return MprMappedRuleOverrides.Empty;

			var label = string.IsNullOrEmpty(sourceName) ? "<memory>" : sourceName;
			var declaredHouses = CollectDeclaredHouses(doc);

			var actorStates = new SortedDictionary<string, ActorOverrideState>(StringComparer.Ordinal);
			var worldTraits = new SortedDictionary<string, SortedDictionary<string, string>>(StringComparer.Ordinal);
			var basePlayerResourceValues = new SortedDictionary<string, string>(StringComparer.Ordinal);
			var weaponStates = new SortedDictionary<string, WeaponOverrideState>(StringComparer.Ordinal);
			var synthesizedWeapons = new SortedDictionary<string, SynthesizedWeaponSpec>(StringComparer.Ordinal);

			// First pass: collect warhead sections (sections defining Verses= or CellSpread= that are not actors/weapons).
			var warheadOverrides = CollectWarheadOverrides(doc, catalog, declaredHouses, label, logWarning);

			foreach (var section in doc.Sections)
			{
				if (section.Entries.Count == 0 || IsMapOrHouseSection(section, declaredHouses))
					continue;

				if (warheadOverrides.ContainsKey(section.Name))
					continue;

				if (section.Name.Equals("CrateRules", StringComparison.OrdinalIgnoreCase))
				{
					ApplyCrateRulesSection(section, worldTraits, label, logWarning);
					continue;
				}

				if (section.Name.Equals("General", StringComparison.OrdinalIgnoreCase))
				{
					ApplyGeneralSection(section, basePlayerResourceValues, label, logWarning);
					continue;
				}

				if (section.Name.Equals("CombatDamage", StringComparison.OrdinalIgnoreCase))
				{
					ApplyCombatDamageSection(section, catalog, weaponStates, label, logWarning);
					continue;
				}

				if (UnsupportedListSections.Contains(section.Name))
				{
					logWarning?.Invoke($"[MPR:{label}] Section [{section.Name}]: global or type-list rule section is unsupported ({section.Entries.Count} key(s) skipped).");
					continue;
				}

				if (catalog == null || !catalog.HasStrictActorCatalog)
				{
					logWarning?.Invoke($"[MPR:{label}] Section [{section.Name}]: rules catalog unavailable to validate overrides ({section.Entries.Count} key(s) skipped).");
					continue;
				}

				// Check if section is a known Actor first.
				var actorAlias = MprMapMapper.NormalizeActorAlias(section.Name);
				if (actorAlias != null && catalog.TryGetActorProfile(actorAlias, out var actorProfile))
				{
					ApplyActorSection(section, actorProfile, catalog, actorStates, synthesizedWeapons, label, logWarning);
					continue;
				}

				// Otherwise check if section is a known Weapon.
				if (TryResolveWeaponProfile(section.Name, catalog, out var weaponProfile))
				{
					ApplyWeaponSection(section, weaponProfile, warheadOverrides, weaponStates, label, logWarning);
					continue;
				}

				logWarning?.Invoke($"[MPR:{label}] Section [{section.Name}]: unknown actor/weapon or unsupported override section ({section.Entries.Count} key(s) skipped).");
			}

			var actorNodes = BuildActorYamlNodes(actorStates);
			var worldNodes = BuildTraitMapYamlNodes(worldTraits);
			var basePlayerNodes = BuildBasePlayerYamlNodes(basePlayerResourceValues);
			var weaponNodes = BuildWeaponYamlNodes(weaponStates, synthesizedWeapons);

			if (actorNodes.Count == 0 && worldNodes.Count == 0 && basePlayerNodes.Count == 0 && weaponNodes.Count == 0)
				return MprMappedRuleOverrides.Empty;

			return new MprMappedRuleOverrides(actorNodes, worldNodes, basePlayerNodes, weaponNodes);
		}

		public static IReadOnlyList<MiniYamlNode> BuildActorOverrideNodes(
			MprIniDocument doc,
			MprRulesCatalog catalog,
			string sourceName = null,
			Action<string> logWarning = null) =>
			BuildOverrides(doc, catalog, sourceName, logWarning).ActorRuleNodes;

		static Dictionary<string, WarheadOverrideData> CollectWarheadOverrides(
			MprIniDocument doc,
			MprRulesCatalog catalog,
			HashSet<string> declaredHouses,
			string label,
			Action<string> logWarning)
		{
			var warheads = new Dictionary<string, WarheadOverrideData>(StringComparer.OrdinalIgnoreCase);
			if (catalog == null || !catalog.HasStrictActorCatalog)
				return warheads;

			foreach (var section in doc.Sections)
			{
				if (section.Entries.Count == 0 || IsMapOrHouseSection(section, declaredHouses) || UnsupportedListSections.Contains(section.Name))
					continue;
				if (section.Name.Equals("CrateRules", StringComparison.OrdinalIgnoreCase) ||
					section.Name.Equals("General", StringComparison.OrdinalIgnoreCase) ||
					section.Name.Equals("CombatDamage", StringComparison.OrdinalIgnoreCase))
					continue;

				var actorAlias = MprMapMapper.NormalizeActorAlias(section.Name);
				if ((actorAlias != null && catalog.TryGetActorProfile(actorAlias, out _)) ||
					TryResolveWeaponProfile(section.Name, catalog, out _))
					continue;

				var hasVerses = section.TryGetValue("Verses", out _);
				var hasCellSpread = section.TryGetValue("CellSpread", out _);
				if (!hasVerses && !hasCellSpread)
					continue;

				var wh = new WarheadOverrideData();
				foreach (var entry in section.Entries)
				{
					if (entry.Key.Equals("Verses", StringComparison.OrdinalIgnoreCase))
					{
						var parts = entry.Value.Split(',');
						if (parts.Length < ArmorOrder.Length)
						{
							logWarning?.Invoke($"[MPR:{label}] Section [{section.Name}] key 'Verses'='{entry.Value}': expected {ArmorOrder.Length} armor percentages, skipping.");
							continue;
						}

						var versusMap = new SortedDictionary<string, string>(StringComparer.Ordinal);
						var validAll = true;
						for (var i = 0; i < ArmorOrder.Length; i++)
						{
							var token = parts[i].Trim().TrimEnd('%');
							if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var pct) || double.IsNaN(pct))
							{
								validAll = false;
								break;
							}

							// Support both "75%" (75) and decimal "0.75" if written without '%'.
							if (!parts[i].Contains('%', StringComparison.Ordinal) && pct > 0 && pct <= 4.0 && token.Contains('.', StringComparison.Ordinal))
								pct *= 100.0;

							var clampedPct = Math.Clamp((int)Math.Round(pct, MidpointRounding.AwayFromZero), 0, 1000);
							versusMap[ArmorOrder[i]] = clampedPct.ToString(CultureInfo.InvariantCulture);
						}

						if (!validAll)
							logWarning?.Invoke($"[MPR:{label}] Section [{section.Name}] key 'Verses'='{entry.Value}': malformed percentage entry, skipping.");
						else
							wh.Versus = versusMap;
					}
					else if (entry.Key.Equals("CellSpread", StringComparison.OrdinalIgnoreCase))
					{
						if (TryParseClampedDouble(entry.Value, 0.05, 16.0, section.Name, entry.Key, label, logWarning, out var cellSpread))
							wh.SpreadWDist = Math.Clamp((int)Math.Round(cellSpread * 512.0, MidpointRounding.AwayFromZero), 16, 8192);
					}
					else
					{
						logWarning?.Invoke($"[MPR:{label}] Section [{section.Name}] key '{entry.Key}'='{entry.Value}': unsupported warhead key, skipping.");
					}
				}

				if (wh.Versus != null || wh.SpreadWDist.HasValue)
					warheads[section.Name] = wh;
			}

			return warheads;
		}

		static void ApplyActorSection(
			MprIniSection section,
			MprActorRuleProfile profile,
			MprRulesCatalog catalog,
			SortedDictionary<string, ActorOverrideState> actorStates,
			SortedDictionary<string, SynthesizedWeaponSpec> synthesizedWeapons,
			string label,
			Action<string> logWarning)
		{
			if (!actorStates.TryGetValue(profile.YamlKey, out var state))
			{
				state = new ActorOverrideState();
				actorStates[profile.YamlKey] = state;
			}

			var hasExplicitElitePrimary = section.TryGetValue("ElitePrimary", out _);
			PendingBuildTreeState buildTree = null;

			foreach (var entry in section.Entries)
			{
				var key = entry.Key;
				var raw = entry.Value;

				if (key.Equals("Strength", StringComparison.OrdinalIgnoreCase))
				{
					if (RequireTrait(profile, "Health", section.Name, key, raw, label, logWarning) &&
						TryParseClampedInt(raw, MinPositiveStat, MaxHitPointsAndCost, section.Name, key, label, logWarning, out var hp))
						state.SetField("Health", "HP", hp.ToString(CultureInfo.InvariantCulture));
					continue;
				}

				if (key.Equals("Cost", StringComparison.OrdinalIgnoreCase))
				{
					if (RequireTrait(profile, "Valued", section.Name, key, raw, label, logWarning) &&
						TryParseClampedInt(raw, MinPositiveStat, MaxHitPointsAndCost, section.Name, key, label, logWarning, out var cost))
						state.SetField("Valued", "Cost", cost.ToString(CultureInfo.InvariantCulture));
					continue;
				}

				if (key.Equals("Speed", StringComparison.OrdinalIgnoreCase))
				{
					ApplySpeedOverride(section, profile, state, key, raw, label, logWarning);
					continue;
				}

				if (key.Equals("Armor", StringComparison.OrdinalIgnoreCase))
				{
					if (!RequireTrait(profile, "Armor", section.Name, key, raw, label, logWarning))
						continue;

					var trimmed = raw?.Trim();
					if (string.IsNullOrEmpty(trimmed) || !ArmorTypeMap.TryGetValue(trimmed, out var mappedArmor))
					{
						logWarning?.Invoke($"[MPR:{label}] Section [{section.Name}] key '{key}'='{raw}': unknown or malformed armor type, skipping.");
						continue;
					}

					state.SetField("Armor", "Type", mappedArmor);
					continue;
				}

				if (key.Equals("Sight", StringComparison.OrdinalIgnoreCase))
				{
					if (RequireTrait(profile, "RevealsShroud", section.Name, key, raw, label, logWarning) &&
						TryParseClampedDouble(raw, MinSightCells, MaxSightCells, section.Name, key, label, logWarning, out var sightCells))
						state.SetField("RevealsShroud", "Range", FormatCellsAsWDist(sightCells, (int)MaxSightCells));
					continue;
				}

				if (key.Equals("ROT", StringComparison.OrdinalIgnoreCase))
				{
					ApplyRotOverride(section.Name, profile, state, key, raw, label, logWarning);
					continue;
				}

				if (key.Equals("Power", StringComparison.OrdinalIgnoreCase))
				{
					if ((profile.HasTrait("Power") || profile.HasTrait("Building")) &&
						TryParseClampedInt(raw, MinPowerAmount, MaxPowerAmount, section.Name, key, label, logWarning, out var power))
						state.SetField("Power", "Amount", power.ToString(CultureInfo.InvariantCulture));
					else if (!profile.HasTrait("Power") && !profile.HasTrait("Building"))
						RequireTrait(profile, "Power", section.Name, key, raw, label, logWarning);
					continue;
				}

				if (key.Equals("BuildLimit", StringComparison.OrdinalIgnoreCase))
				{
					ApplyBuildLimitOverride(section.Name, profile, state, key, raw, label, logWarning);
					continue;
				}

				if (key.Equals("Soylent", StringComparison.OrdinalIgnoreCase))
				{
					if (RequireTrait(profile, "DeliversCash", section.Name, key, raw, label, logWarning) &&
						TryParseClampedInt(raw, MinPositiveStat, MaxHitPointsAndCost, section.Name, key, label, logWarning, out var payload))
						state.SetField("DeliversCash", "Payload", payload.ToString(CultureInfo.InvariantCulture));
					continue;
				}

				if (key.Equals("Ammo", StringComparison.OrdinalIgnoreCase))
				{
					if (RequireTrait(profile, "AmmoPool", section.Name, key, raw, label, logWarning) &&
						TryParseClampedInt(raw, MinPositiveStat, MaxAmmoCount, section.Name, key, label, logWarning, out var ammo))
						state.SetField("AmmoPool", "Ammo", ammo.ToString(CultureInfo.InvariantCulture));
					continue;
				}

				if (key.Equals("Points", StringComparison.OrdinalIgnoreCase))
				{
					if (RequireTrait(profile, "GivesExperience", section.Name, key, raw, label, logWarning) &&
						TryParseClampedInt(raw, 0, 50_000, section.Name, key, label, logWarning, out var points))
					{
						var exp = Math.Clamp(points * PointsToExperienceFactor, 0, MaxHitPointsAndCost);
						state.SetField("GivesExperience", "Experience", exp.ToString(CultureInfo.InvariantCulture));
					}

					continue;
				}

				if (key.Equals("Passengers", StringComparison.OrdinalIgnoreCase))
				{
					ApplyPassengersOverride(section.Name, profile, state, key, raw, label, logWarning);
					continue;
				}

				if (key.Equals("Primary", StringComparison.OrdinalIgnoreCase) ||
					key.Equals("Secondary", StringComparison.OrdinalIgnoreCase) ||
					key.Equals("ElitePrimary", StringComparison.OrdinalIgnoreCase) ||
					key.Equals("EliteSecondary", StringComparison.OrdinalIgnoreCase))
				{
					ApplyArmamentWeaponOverride(section.Name, profile, catalog, state, synthesizedWeapons, key, raw, hasExplicitElitePrimary, label, logWarning);
					continue;
				}

				if (TryApplyJumpjetOverride(section.Name, profile, state, key, raw, label, logWarning))
					continue;

				if (TryApplyImmunityOrFlagOverride(section.Name, profile, state, key, raw, label, logWarning))
					continue;

				if (key.Equals("Prerequisite", StringComparison.OrdinalIgnoreCase))
				{
					buildTree ??= new PendingBuildTreeState();
					buildTree.HasPrerequisiteKey = true;
					buildTree.RawPrerequisite = raw;
					continue;
				}

				if (key.Equals("Owner", StringComparison.OrdinalIgnoreCase))
				{
					buildTree ??= new PendingBuildTreeState();
					buildTree.HasOwnerKey = true;
					buildTree.RawOwner = raw;
					continue;
				}

				if (key.Equals("RequiredHouses", StringComparison.OrdinalIgnoreCase))
				{
					buildTree ??= new PendingBuildTreeState();
					buildTree.HasRequiredHouses = true;
					buildTree.RawRequiredHouses = raw;
					continue;
				}

				if (key.Equals("ForbiddenHouses", StringComparison.OrdinalIgnoreCase))
				{
					buildTree ??= new PendingBuildTreeState();
					buildTree.HasForbiddenHouses = true;
					buildTree.RawForbiddenHouses = raw;
					continue;
				}

				if (key.Equals("TechLevel", StringComparison.OrdinalIgnoreCase))
				{
					if (TryParseBigInt(raw, section.Name, key, label, logWarning, out var tl))
					{
						buildTree ??= new PendingBuildTreeState();
						buildTree.HasTechLevel = true;
						buildTree.TechLevel = tl;
					}

					continue;
				}

				logWarning?.Invoke($"[MPR:{label}] Section [{section.Name}] key '{key}'='{raw}': unsupported override key, skipping.");
			}

			if (buildTree != null)
				ApplyBuildTreeOverrides(section.Name, profile, catalog, state, buildTree, label, logWarning);

			if (!state.HasAny)
				actorStates.Remove(profile.YamlKey);
		}

		static void ApplySpeedOverride(
			MprIniSection section,
			MprActorRuleProfile profile,
			ActorOverrideState state,
			string key,
			string raw,
			string label,
			Action<string> logWarning)
		{
			if (profile.HasTrait("Mobile"))
			{
				if (!TryParseClampedDouble(raw, MinRawSpeed, MaxRawGroundSpeed, section.Name, key, label, logWarning, out var rawSpeed))
					return;

				var mobileSpeed = Math.Clamp((int)Math.Round(rawSpeed * GroundSpeedFactor, MidpointRounding.AwayFromZero), 1, MaxConvertedSpeed);
				state.SetField("Mobile", "Speed", mobileSpeed.ToString(CultureInfo.InvariantCulture));

				var refSpeed = Math.Clamp((int)Math.Round(rawSpeed, MidpointRounding.AwayFromZero), 1, (int)MaxRawGroundSpeed).ToString(CultureInfo.InvariantCulture);
				if (profile.HasTraitField("Mobile", "Ra2DriveSpeed"))
					state.SetField("Mobile", "Ra2DriveSpeed", refSpeed);
				if (profile.HasTraitField("AccelerationModifier", "ReferenceDriveSpeed"))
					state.SetField("AccelerationModifier", "ReferenceDriveSpeed", refSpeed);
				if (profile.HasTraitField("Ra2HoverSteering", "ReferenceSpeed"))
					state.SetField("Ra2HoverSteering", "ReferenceSpeed", refSpeed);
				return;
			}

			if (profile.HasTrait("Aircraft"))
			{
				if (!TryParseClampedDouble(raw, MinRawSpeed, MaxRawAircraftSpeed, section.Name, key, label, logWarning, out var rawAirSpeed))
					return;

				var aircraftSpeed = Math.Clamp((int)Math.Round(rawAirSpeed * AircraftSpeedFactor, MidpointRounding.AwayFromZero), 1, MaxConvertedSpeed);
				state.SetField("Aircraft", "Speed", aircraftSpeed.ToString(CultureInfo.InvariantCulture));
				return;
			}

			if (profile.HasExactTrait("Rocketeer") && !section.TryGetValue("JumpjetSpeed", out _))
			{
				if (TryParseClampedInt(raw, 1, 255, section.Name, key, label, logWarning, out var jjSpeed))
					state.SetField("Rocketeer", "JumpjetSpeed", jjSpeed.ToString(CultureInfo.InvariantCulture));
				return;
			}

			logWarning?.Invoke($"[MPR:{label}] Section [{section.Name}] key '{key}'='{raw}': actor '{profile.YamlKey}' has no Mobile, Aircraft, or Rocketeer movement trait, skipping.");
		}

		static void ApplyRotOverride(
			string sectionName,
			MprActorRuleProfile profile,
			ActorOverrideState state,
			string key,
			string raw,
			string label,
			Action<string> logWarning)
		{
			var hasMobile = profile.HasTrait("Mobile");
			var hasAircraft = !hasMobile && profile.HasTrait("Aircraft");
			var hasTurreted = profile.HasTrait("Turreted");
			var hasRocketeer = !hasMobile && !hasAircraft && profile.HasExactTrait("Rocketeer");

			if (!hasMobile && !hasAircraft && !hasTurreted && !hasRocketeer)
			{
				logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}] key '{key}'='{raw}': actor '{profile.YamlKey}' has no rotatable movement/turret trait, skipping.");
				return;
			}

			if (!TryParseClampedDouble(raw, MinRawRot, MaxRawRot, sectionName, key, label, logWarning, out var rawRot))
				return;

			var turnSpeed = Math.Clamp((int)Math.Round(rawRot * TurnSpeedFactor, MidpointRounding.AwayFromZero), 1, MaxTurnSpeedWAngle).ToString(CultureInfo.InvariantCulture);
			if (hasMobile)
			{
				state.SetField("Mobile", "TurnSpeed", turnSpeed);
				if (profile.HasTraitField("Mobile", "Ra2DriveTurnRate"))
				{
					var driveRot = Math.Clamp((int)Math.Round(rawRot, MidpointRounding.AwayFromZero), 1, 127).ToString(CultureInfo.InvariantCulture);
					state.SetField("Mobile", "Ra2DriveTurnRate", driveRot);
				}
			}
			else if (hasAircraft)
			{
				state.SetField("Aircraft", "TurnSpeed", turnSpeed);
			}
			else if (hasRocketeer)
			{
				var jjTurn = Math.Clamp((int)Math.Round(rawRot, MidpointRounding.AwayFromZero), 1, 127).ToString(CultureInfo.InvariantCulture);
				state.SetField("Rocketeer", "JumpjetTurnRate", jjTurn);
			}

			if (hasTurreted)
				state.SetField("Turreted", "TurnSpeed", turnSpeed);
		}

		static void ApplyBuildLimitOverride(
			string sectionName,
			MprActorRuleProfile profile,
			ActorOverrideState state,
			string key,
			string raw,
			string label,
			Action<string> logWarning)
		{
			if (!RequireTrait(profile, "Buildable", sectionName, key, raw, label, logWarning) ||
				!TryParseBigInt(raw, sectionName, key, label, logWarning, out var rawLimit))
				return;

			if (rawLimit == BigInteger.Zero)
			{
				logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}] key '{key}'='{raw}': BuildLimit=0 is unsupported because 0 means unlimited in OpenRA (use TechLevel=-1 to disable), skipping.");
				return;
			}

			if (rawLimit < BigInteger.Zero)
			{
				state.SetField("Buildable", "BuildLimit", "0");
				return;
			}

			var clampedLimit = rawLimit > MaxBuildLimit ? MaxBuildLimit : (int)rawLimit;
			if (rawLimit > MaxBuildLimit)
				logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}] key '{key}'='{raw}': unsafe value above maximum {MaxBuildLimit}, clamped to {clampedLimit}.");

			state.SetField("Buildable", "BuildLimit", clampedLimit.ToString(CultureInfo.InvariantCulture));
		}

		static void ApplyPassengersOverride(
			string sectionName,
			MprActorRuleProfile profile,
			ActorOverrideState state,
			string key,
			string raw,
			string label,
			Action<string> logWarning)
		{
			if (!RequireTrait(profile, "Cargo", sectionName, key, raw, label, logWarning) ||
				!TryParseBigInt(raw, sectionName, key, label, logWarning, out var count))
				return;

			if (count <= BigInteger.Zero)
			{
				if (count < BigInteger.Zero)
					logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}] key '{key}'='{raw}': negative passenger count clamped to 0 (removing Cargo).");
				if (profile.HasExactTrait("Cargo"))
					state.AddRemoval("Cargo");
				return;
			}

			var clampedPassengers = count > MaxPassengers ? MaxPassengers : (int)count;
			if (count > MaxPassengers)
				logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}] key '{key}'='{raw}': unsafe value above maximum {MaxPassengers}, clamped to {clampedPassengers}.");

			var cargoTypes = profile.GetTraitFieldValue("Cargo", "Types") ?? string.Empty;
			var carriesVehicles = cargoTypes.IndexOf("Vehicle", StringComparison.OrdinalIgnoreCase) >= 0;
			var maxWeight = carriesVehicles ? clampedPassengers * 3 : clampedPassengers;
			state.SetField("Cargo", "MaxWeight", maxWeight.ToString(CultureInfo.InvariantCulture));
		}

		static void ApplyArmamentWeaponOverride(
			string sectionName,
			MprActorRuleProfile profile,
			MprRulesCatalog catalog,
			ActorOverrideState state,
			SortedDictionary<string, SynthesizedWeaponSpec> synthesizedWeapons,
			string key,
			string raw,
			bool hasExplicitElitePrimary,
			string label,
			Action<string> logWarning)
		{
			var trimmed = raw?.Trim();
			if (string.IsNullOrEmpty(trimmed) || IgnoredDummyWeapons.Contains(trimmed))
				return;

			if (!TryResolveWeaponProfile(trimmed, catalog, out var weaponProfile))
			{
				logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}] key '{key}'='{raw}': unknown weapon '{trimmed}', skipping.");
				return;
			}

			if (key.Equals("Primary", StringComparison.OrdinalIgnoreCase))
			{
				var targetTrait = profile.FindTraitKeyIgnoreCase("Armament@primary") ??
					profile.FindTraitKeyIgnoreCase("RocketeerArmament@primary") ??
					profile.FindTraitKeyIgnoreCase("Armament");

				if (targetTrait == null || !profile.HasTrait(targetTrait))
				{
					logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}] key '{key}'='{raw}': actor '{profile.YamlKey}' has no primary Armament trait, skipping.");
					return;
				}

				var fireablePrimary = ResolveFireableWeaponKey(profile, targetTrait, weaponProfile, catalog, synthesizedWeapons);
				state.SetField(targetTrait, "Weapon", fireablePrimary);

				if (!hasExplicitElitePrimary)
				{
					var eliteTrait = profile.FindTraitKeyIgnoreCase("Armament@elite") ??
						profile.FindTraitKeyIgnoreCase("RocketeerArmament@elite") ??
						profile.FindTraitKeyIgnoreCase("Armament@elite-ground");

					if (eliteTrait != null && profile.HasExactTrait(eliteTrait))
					{
						var eliteCandidate = catalog.TryGetWeaponProfile(weaponProfile.YamlKey + "E", out var autoElite)
							? autoElite
							: weaponProfile;
						var fireableElite = ResolveFireableWeaponKey(profile, eliteTrait, eliteCandidate, catalog, synthesizedWeapons);
						state.SetField(eliteTrait, "Weapon", fireableElite);
					}
				}

				return;
			}

			if (key.Equals("Secondary", StringComparison.OrdinalIgnoreCase))
			{
				var secTrait = profile.FindTraitKeyIgnoreCase("Armament@secondary") ??
					profile.FindTraitKeyIgnoreCase("Armament@deployed");

				if (secTrait == null || !profile.HasExactTrait(secTrait))
				{
					logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}] key '{key}'='{raw}': actor '{profile.YamlKey}' has no secondary/deployed Armament trait, skipping.");
					return;
				}

				var fireableSec = ResolveFireableWeaponKey(profile, secTrait, weaponProfile, catalog, synthesizedWeapons);
				state.SetField(secTrait, "Weapon", fireableSec);
				return;
			}

			if (key.Equals("ElitePrimary", StringComparison.OrdinalIgnoreCase))
			{
				var eliteTrait = profile.FindTraitKeyIgnoreCase("Armament@elite") ??
					profile.FindTraitKeyIgnoreCase("RocketeerArmament@elite") ??
					profile.FindTraitKeyIgnoreCase("Armament@elite-ground");

				if (eliteTrait == null || !profile.HasExactTrait(eliteTrait))
				{
					logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}] key '{key}'='{raw}': actor '{profile.YamlKey}' has no elite primary Armament trait, skipping.");
					return;
				}

				var fireableElite = ResolveFireableWeaponKey(profile, eliteTrait, weaponProfile, catalog, synthesizedWeapons);
				state.SetField(eliteTrait, "Weapon", fireableElite);
				return;
			}

			if (key.Equals("EliteSecondary", StringComparison.OrdinalIgnoreCase))
			{
				var eliteSecTrait = profile.FindTraitKeyIgnoreCase("Armament@elite-air") ??
					profile.FindTraitKeyIgnoreCase("Armament@elite-deployed") ??
					profile.FindTraitKeyIgnoreCase("Armament@elite-secondary");

				if (eliteSecTrait == null || !profile.HasExactTrait(eliteSecTrait))
				{
					logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}] key '{key}'='{raw}': actor '{profile.YamlKey}' has no elite secondary Armament trait, skipping.");
					return;
				}

				var fireableEliteSec = ResolveFireableWeaponKey(profile, eliteSecTrait, weaponProfile, catalog, synthesizedWeapons);
				state.SetField(eliteSecTrait, "Weapon", fireableEliteSec);
			}
		}

		static string ResolveFireableWeaponKey(
			MprActorRuleProfile actorProfile,
			string armamentTraitKey,
			MprWeaponRuleProfile targetWeapon,
			MprRulesCatalog catalog,
			SortedDictionary<string, SynthesizedWeaponSpec> synthesizedWeapons)
		{
			if (targetWeapon.HasProjectile)
				return targetWeapon.YamlKey;

			// Target weapon is a detonation/explosion-only definition in OpenRA (e.g. NukePayload, demobomb, atomic)
			// lacking a Projectile and/or Range. Synthesize a deterministic fireable wrapper inheriting targetWeapon
			// and borrowing the carrier delivery parameters from the actor's original armament weapon.
			var origWeaponName = actorProfile.GetTraitFieldValue(armamentTraitKey, "Weapon");
			MprWeaponRuleProfile carrierWeapon = null;
			if (!string.IsNullOrWhiteSpace(origWeaponName))
				TryResolveWeaponProfile(origWeaponName, catalog, out carrierWeapon);

			var isAircraft = actorProfile.HasExactTrait("Aircraft");
			var carrierTag = carrierWeapon != null ? carrierWeapon.YamlKey : (isAircraft ? "aircraft" : "ground");
			var synthKey = $"mpr_fire_{carrierTag}_{targetWeapon.YamlKey}";

			if (!synthesizedWeapons.ContainsKey(synthKey))
			{
				var range = !string.IsNullOrWhiteSpace(targetWeapon.Range) && targetWeapon.Range != "0c0" && targetWeapon.Range != "0"
					? null
					: (!string.IsNullOrWhiteSpace(carrierWeapon?.Range) && carrierWeapon.Range != "0c0" && carrierWeapon.Range != "0"
						? carrierWeapon.Range
						: "6c0");

				var reloadDelay = !string.IsNullOrWhiteSpace(targetWeapon.ReloadDelay)
					? null
					: (!string.IsNullOrWhiteSpace(carrierWeapon?.ReloadDelay) ? carrierWeapon.ReloadDelay : "60");

				var report = string.IsNullOrWhiteSpace(targetWeapon.Report) ? carrierWeapon?.Report : null;
				var validTargets = carrierWeapon?.ValidTargets;

				var spec = new SynthesizedWeaponSpec
				{
					BaseWeaponKey = targetWeapon.YamlKey,
					Range = range,
					ReloadDelay = reloadDelay,
					Report = report,
					ValidTargets = validTargets
				};

				if (carrierWeapon != null &&
					!string.IsNullOrWhiteSpace(carrierWeapon.ProjectileType) &&
					ReusableCarrierProjectiles.Contains(carrierWeapon.ProjectileType))
				{
					spec.ProjectileType = carrierWeapon.ProjectileType;
					foreach (var kv in carrierWeapon.ProjectileFields)
						spec.ProjectileFields[kv.Key] = kv.Value;
				}
				else if (isAircraft)
				{
					spec.ProjectileType = "Missile";
					spec.ProjectileFields["Arm"] = "2";
					spec.ProjectileFields["Blockable"] = "false";
					spec.ProjectileFields["HorizontalRateOfTurn"] = "160";
					spec.ProjectileFields["RangeLimit"] = "12c0";
					spec.ProjectileFields["Speed"] = "373";
					spec.ProjectileFields["VerticalRateOfTurn"] = "160";
				}
				else
				{
					spec.ProjectileType = "InstantHit";
				}

				synthesizedWeapons[synthKey] = spec;
			}

			return synthKey;
		}

		static bool TryApplyJumpjetOverride(
			string sectionName,
			MprActorRuleProfile profile,
			ActorOverrideState state,
			string key,
			string raw,
			string label,
			Action<string> logWarning)
		{
			if (key.Equals("JumpjetSpeed", StringComparison.OrdinalIgnoreCase))
			{
				if (RequireTrait(profile, "Rocketeer", sectionName, key, raw, label, logWarning) &&
					TryParseClampedInt(raw, 1, 255, sectionName, key, label, logWarning, out var val))
					state.SetField("Rocketeer", "JumpjetSpeed", val.ToString(CultureInfo.InvariantCulture));
				return true;
			}

			if (key.Equals("JumpjetTurnRate", StringComparison.OrdinalIgnoreCase))
			{
				if (RequireTrait(profile, "Rocketeer", sectionName, key, raw, label, logWarning) &&
					TryParseClampedInt(raw, 1, 127, sectionName, key, label, logWarning, out var val))
					state.SetField("Rocketeer", "JumpjetTurnRate", val.ToString(CultureInfo.InvariantCulture));
				return true;
			}

			if (key.Equals("JumpjetHeight", StringComparison.OrdinalIgnoreCase))
			{
				if (RequireTrait(profile, "Rocketeer", sectionName, key, raw, label, logWarning) &&
					TryParseClampedInt(raw, 64, 4096, sectionName, key, label, logWarning, out var val))
					state.SetField("Rocketeer", "JumpjetHeight", val.ToString(CultureInfo.InvariantCulture));
				return true;
			}

			if (key.Equals("JumpjetClimb", StringComparison.OrdinalIgnoreCase))
			{
				if (RequireTrait(profile, "Rocketeer", sectionName, key, raw, label, logWarning) &&
					TryParseClampedDouble(raw, 0.5, 200.0, sectionName, key, label, logWarning, out var val))
					state.SetField("Rocketeer", "JumpjetClimb", FormatDouble(val));
				return true;
			}

			if (key.Equals("JumpjetCrash", StringComparison.OrdinalIgnoreCase))
			{
				if (RequireTrait(profile, "Rocketeer", sectionName, key, raw, label, logWarning) &&
					TryParseClampedDouble(raw, 0.5, 200.0, sectionName, key, label, logWarning, out var val))
					state.SetField("Rocketeer", "JumpjetCrash", FormatDouble(val));
				return true;
			}

			if (key.Equals("JumpjetAccel", StringComparison.OrdinalIgnoreCase))
			{
				if (RequireTrait(profile, "Rocketeer", sectionName, key, raw, label, logWarning) &&
					TryParseClampedDouble(raw, 0.1, 100.0, sectionName, key, label, logWarning, out var val))
					state.SetField("Rocketeer", "JumpjetAccel", FormatDouble(val));
				return true;
			}

			if (key.Equals("JumpjetWobbles", StringComparison.OrdinalIgnoreCase))
			{
				if (RequireTrait(profile, "Rocketeer", sectionName, key, raw, label, logWarning) &&
					TryParseClampedDouble(raw, 0.001, 10.0, sectionName, key, label, logWarning, out var val))
					state.SetField("Rocketeer", "JumpjetWobbles", FormatDouble(val));
				return true;
			}

			if (key.Equals("JumpjetDeviation", StringComparison.OrdinalIgnoreCase))
			{
				if (RequireTrait(profile, "Rocketeer", sectionName, key, raw, label, logWarning) &&
					TryParseClampedInt(raw, 0, 256, sectionName, key, label, logWarning, out var val))
					state.SetField("Rocketeer", "JumpjetDeviation", val.ToString(CultureInfo.InvariantCulture));
				return true;
			}

			if (key.Equals("JumpjetNoWobbles", StringComparison.OrdinalIgnoreCase))
			{
				if (RequireTrait(profile, "Rocketeer", sectionName, key, raw, label, logWarning) &&
					TryParseIniBool(raw, sectionName, key, label, logWarning, out var flag))
					state.SetField("Rocketeer", "JumpjetNoWobbles", flag ? "true" : "false");
				return true;
			}

			return false;
		}

		static bool TryApplyImmunityOrFlagOverride(
			string sectionName,
			MprActorRuleProfile profile,
			ActorOverrideState state,
			string key,
			string raw,
			string label,
			Action<string> logWarning)
		{
			if (key.Equals("Immune", StringComparison.OrdinalIgnoreCase))
			{
				if (!TryParseIniBool(raw, sectionName, key, label, logWarning, out var immune))
					return true;

				if (immune)
				{
					state.SetField("DamageMultiplier@MAPIMMUNE", "Modifier", "0");

					// Match retail RA2 1.006 IsImmune: block ACTION_ATTACK cursors, auto-targeting,
					// C4, Ivan bombs, crushing, and splash warheads while keeping capture/repair/infiltrate intact.
					foreach (var tk in profile.TraitKeys)
					{
						var isBaseTargetable = tk.Equals("Targetable", StringComparison.OrdinalIgnoreCase);
						var isTaggedCombatTargetable = tk.StartsWith("Targetable@", StringComparison.OrdinalIgnoreCase) &&
							!tk.Equals("Targetable@REPAIR", StringComparison.OrdinalIgnoreCase) &&
							!tk.Equals("Targetable@RadiationImmunity", StringComparison.OrdinalIgnoreCase) &&
							!tk.Equals("Targetable@PSYCHICIMMUNE", StringComparison.OrdinalIgnoreCase);

						if (!isBaseTargetable && !isTaggedCombatTargetable)
							continue;

						var existingTypes = profile.GetTraitFieldValue(tk, "TargetTypes") ?? string.Empty;
						var preserveSpy = existingTypes.Split(',', StringSplitOptions.RemoveEmptyEntries)
							.Any(t => t.Trim().Equals("SpyInfiltrate", StringComparison.OrdinalIgnoreCase));
						state.SetField(tk, "TargetTypes", preserveSpy ? "ImmuneActor, SpyInfiltrate" : "ImmuneActor");
					}

					foreach (var removable in new[] { "Demolishable", "Ra2IvanBomb", "Crushable", "DamagedByTintedCells" })
						if (profile.HasExactTrait(removable))
							state.AddRemoval(removable);

					state.SetField("Targetable@RadiationImmunity", "TargetTypes", "ImmuneToRadiation");
				}
				else if (profile.HasExactTrait("DamageMultiplier@MAPIMMUNE"))
				{
					state.AddRemoval("DamageMultiplier@MAPIMMUNE");
				}

				return true;
			}

			if (key.Equals("ImmuneToPsionics", StringComparison.OrdinalIgnoreCase))
			{
				if (!TryParseIniBool(raw, sectionName, key, label, logWarning, out var psiImmune))
					return true;

				if (psiImmune)
				{
					foreach (var mcTrait in new[] { "MindControllable", "Targetable@MC", "WithMindControlArc", "WithIdleOverlay@mindcontrol" })
						if (profile.HasExactTrait(mcTrait))
							state.AddRemoval(mcTrait);
				}

				return true;
			}

			if (key.Equals("ImmuneToRadiation", StringComparison.OrdinalIgnoreCase) ||
				key.Equals("IsImmuneToRadiation", StringComparison.OrdinalIgnoreCase))
			{
				if (!TryParseIniBool(raw, sectionName, key, label, logWarning, out var radImmune))
					return true;

				if (radImmune)
				{
					state.SetField("Targetable@RadiationImmunity", "TargetTypes", "ImmuneToRadiation");
					if (profile.HasExactTrait("DamagedByTintedCells"))
						state.AddRemoval("DamagedByTintedCells");
				}

				return true;
			}

			if (key.Equals("Crushable", StringComparison.OrdinalIgnoreCase))
			{
				if (!TryParseIniBool(raw, sectionName, key, label, logWarning, out var crushable))
					return true;

				if (!crushable)
				{
					if (profile.HasExactTrait("Crushable"))
						state.AddRemoval("Crushable");
				}
				else if (!profile.HasExactTrait("Crushable"))
				{
					state.SetField("Crushable", "CrushSound", "igensqua.wav");
				}

				return true;
			}

			if (key.Equals("Crusher", StringComparison.OrdinalIgnoreCase))
			{
				if (!RequireTrait(profile, "Mobile", sectionName, key, raw, label, logWarning) ||
					!TryParseIniBool(raw, sectionName, key, label, logWarning, out var crusher))
					return true;

				var currentLoco = profile.GetTraitFieldValue("Mobile", "Locomotor") ?? string.Empty;
				if (crusher)
				{
					if (string.IsNullOrEmpty(currentLoco) || currentLoco.Equals("wheeled", StringComparison.OrdinalIgnoreCase))
						state.SetField("Mobile", "Locomotor", "tracked");
				}
				else if (currentLoco.Equals("tracked", StringComparison.OrdinalIgnoreCase) ||
					currentLoco.Equals("heavytracked", StringComparison.OrdinalIgnoreCase))
				{
					state.SetField("Mobile", "Locomotor", "wheeled");
				}

				return true;
			}

			if (key.Equals("Capturable", StringComparison.OrdinalIgnoreCase))
			{
				if (!TryParseIniBool(raw, sectionName, key, label, logWarning, out var capturable))
					return true;

				if (!capturable)
				{
					if (profile.HasExactTrait("Capturable"))
						state.AddRemoval("Capturable");
					if (profile.HasExactTrait("CaptureNotification"))
						state.AddRemoval("CaptureNotification");
				}
				else if (profile.HasTrait("CaptureManager"))
				{
					state.SetField("Capturable", "Types", "building");
				}
				else
				{
					logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}] key '{key}'='{raw}': actor '{profile.YamlKey}' lacks CaptureManager, skipping.");
				}

				return true;
			}

			if (key.Equals("TypeImmune", StringComparison.OrdinalIgnoreCase))
			{
				if (!TryParseIniBool(raw, sectionName, key, label, logWarning, out var typeImmune))
					return true;

				if (typeImmune)
					state.BareNodes.Add("TypeImmuneDamageMultiplier");
				else if (profile.HasExactTrait("TypeImmuneDamageMultiplier"))
					state.AddRemoval("TypeImmuneDamageMultiplier");

				return true;
			}

			if (key.Equals("ImmuneToVeins", StringComparison.OrdinalIgnoreCase))
			{
				// Tiberian Sun legacy flag frequently emitted by TibEd; RA2 has no Tiberium veins, so accept as a valid boolean no-op.
				TryParseIniBool(raw, sectionName, key, label, logWarning, out _);
				return true;
			}

			return false;
		}
	}
}
