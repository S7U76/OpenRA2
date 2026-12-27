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
	public static partial class RA2IniModLoader
	{
		static List<string> ReadTypeList(MprIniDocument doc, string sectionName)
		{
			var list = new List<string>();
			var sec = doc.GetSectionOrNull(sectionName);
			if (sec == null)
				return list;

			var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var e in sec.Entries)
			{
				var val = e.Value?.Trim();
				if (!string.IsNullOrEmpty(val) && seen.Add(val))
					list.Add(val);
			}

			return list;
		}

		static void CollectWeaponRefs(MprIniSection sec, HashSet<string> target)
		{
			foreach (var key in new[] { "Primary", "Secondary", "ElitePrimary", "EliteSecondary", "DeathWeapon", "Weapon1", "Weapon2", "Weapon3", "Weapon4", "EliteWeapon1", "EliteWeapon2", "EliteWeapon3", "EliteWeapon4" })
			{
				var val = sec.GetValueOrDefault(key)?.Trim();
				if (!string.IsNullOrEmpty(val)
					&& !val.Equals("none", StringComparison.OrdinalIgnoreCase)
					&& !val.Equals("<none>", StringComparison.OrdinalIgnoreCase))
				{
					target.Add(val);
				}
			}
		}

		static string BuildVoiceRequestIfPresent(MprIniSection sec, string actorId, bool isInfantry, List<RA2VoiceCompileRequest> requests)
		{
			var sel = sec.GetValueOrDefault("VoiceSelect");
			var mov = sec.GetValueOrDefault("VoiceMove");
			var atk = sec.GetValueOrDefault("VoiceAttack");
			var fb = sec.GetValueOrDefault("VoiceFeedback");
			var sp = sec.GetValueOrDefault("VoiceSpecialAttack");
			var harv = sec.GetValueOrDefault("VoiceHarvest");
			var die = sec.GetValueOrDefault("DieSound");

			if (string.IsNullOrWhiteSpace(sel) && string.IsNullOrWhiteSpace(mov)
				&& string.IsNullOrWhiteSpace(atk) && string.IsNullOrWhiteSpace(die))
				return null;

			var voiceSet = $"Ini_{actorId}_Voice";
			requests.Add(new RA2VoiceCompileRequest
			{
				VoiceSetName = voiceSet,
				IsInfantry = isInfantry,
				VoiceSelect = sel,
				VoiceMove = mov,
				VoiceAttack = atk,
				VoiceFeedback = fb,
				VoiceSpecialAttack = sp,
				VoiceHarvest = harv,
				DieSound = die
			});

			return voiceSet;
		}

		static MiniYamlNode SynthesizeActorNode(
			string actorId,
			MprIniSection sec,
			RA2ActorCategory category,
			RA2ArtIniIndex artIndex,
			RA2CsfStringTable strings,
			string voiceSetName,
			int paletteOrder,
			FactionCompileContext factionCtx,
			List<MiniYamlNode> playerTraitNodes,
			MprIniDocument mergedRules,
			List<MiniYamlNode> extraWeaponNodes,
			HashSet<string> emittedWeaponKeys,
			IReadOnlyFileSystem fs = null,
			List<MiniYamlNode> extraSequenceNodes = null,
			HashSet<string> emittedSwIconKeys = null,
			RA2SoundIniIndex soundIndex = null,
			HashSet<string> explicitOnlyFactories = null,
			HashSet<string> spawnedChildActors = null,
			Dictionary<string, string> customArmorMap = null,
			MprRulesCatalog catalog = null)
		{
			var nodes = new List<MiniYamlNode>();

			var isCivilian = IsYes(sec.GetValueOrDefault("Civilian"));
			var isWall = IsYes(sec.GetValueOrDefault("Wall"));
			var isCapturable = IsYes(sec.GetValueOrDefault("Capturable"));
			var isConstructionYard = category == RA2ActorCategory.Building
				&& (IsYes(sec.GetValueOrDefault("ConstructionYard")) || factionCtx.TryGetSideByConstructionYard(actorId, out _));
			var techLevel = ParseInt(sec.GetValueOrDefault("TechLevel"), -1);
			var hasTurret = IsYes(sec.GetValueOrDefault("Turret"));
			var artKey = sec.GetValueOrDefault("Image") ?? actorId;
			artIndex.TryGet(artKey, out var art);
			if (art == null && !artKey.Equals(actorId, StringComparison.OrdinalIgnoreCase))
				artIndex.TryGet(actorId, out art);

			var baseTemplate = category switch
			{
				RA2ActorCategory.Infantry => isCivilian ? "^CivilianInfantry" : "^Infantry",
				RA2ActorCategory.Ship => "^Ship",
				RA2ActorCategory.Vehicle => isCivilian ? "^CivVehicle" : "^Vehicle",
				RA2ActorCategory.Aircraft => IsYes(sec.GetValueOrDefault("Fighter")) || IsYes(sec.GetValueOrDefault("AirportBound"))
					? "^Plane" : "^Aircraft",
				RA2ActorCategory.Building => isWall ? "^Wall"
					: ((techLevel >= 0 || isConstructionYard) ? "^BaseBuilding" : (isCapturable ? "^TechBuilding" : "^CivBuilding")),
				_ => "^Vehicle"
			};
			nodes.Add(new MiniYamlNode("Inherits", baseTemplate));

			// Tooltip name from CSF UIName= or Name=
			var uiName = sec.GetValueOrDefault("UIName");
			var rawName = sec.GetValueOrDefault("Name") ?? actorId.ToUpperInvariant();
			var displayName = strings != null ? strings.ResolveUiName(uiName, rawName) : rawName;
			nodes.Add(new MiniYamlNode("Tooltip", new MiniYaml("", new List<MiniYamlNode>
			{
				new("Name", SanitizeYamlScalar(displayName))
			})));

			// Health & Armor
			var hp = Math.Clamp(ParseInt(sec.GetValueOrDefault("Strength"), 100), 1, 1_000_000);
			nodes.Add(new MiniYamlNode("Health", new MiniYaml("", new List<MiniYamlNode>
			{
				new("HP", hp.ToString(CultureInfo.InvariantCulture))
			})));

			var rawArmor = sec.GetValueOrDefault("Armor") ?? "none";
			var openRaArmor = ResolveArmorType(rawArmor, customArmorMap);
			nodes.Add(new MiniYamlNode("Armor", new MiniYaml("", new List<MiniYamlNode>
			{
				new("Type", openRaArmor)
			})));

			// Cost / Valued
			var cost = Math.Clamp(ParseInt(sec.GetValueOrDefault("Cost"), 0), 0, 1_000_000);
			if (cost > 0)
			{
				nodes.Add(new MiniYamlNode("Valued", new MiniYaml("", new List<MiniYamlNode>
				{
					new("Cost", cost.ToString(CultureInfo.InvariantCulture))
				})));
			}

			// Sight -> RevealsShroud
			var sight = Math.Clamp(ParseInt(sec.GetValueOrDefault("Sight"), 4), 1, 32);
			nodes.Add(new MiniYamlNode("RevealsShroud", new MiniYaml("", new List<MiniYamlNode>
			{
				new("Range", $"{sight}c0")
			})));

			// Category-specific movement / geometry / visuals
			if (category == RA2ActorCategory.Building)
			{
				var w = art?.FoundationW ?? 2;
				var h = art?.FoundationH ?? 2;
				var footprint = art != null
					? art.BuildOpenRaFootprint()
					: string.Join(" ", Enumerable.Repeat(new string('x', w), h));
				nodes.Add(new MiniYamlNode("Building", new MiniYaml("", new List<MiniYamlNode>
				{
					new("Dimensions", $"{w},{h}"),
					new("Footprint", footprint)
				})));

				var power = ParseInt(sec.GetValueOrDefault("Power"), 0);
				if (power != 0)
				{
					nodes.Add(new MiniYamlNode("Power", new MiniYaml("", new List<MiniYamlNode>
					{
						new("Amount", power.ToString(CultureInfo.InvariantCulture))
					})));
				}

				// Every building in RA2/YR/Ares naturally satisfies Prerequisite=<its own INI ID> (e.g. fabarr, fanano, facybr, gascea)
				if (!isWall)
				{
					nodes.Add(new MiniYamlNode("ProvidesPrerequisite@self", new MiniYaml("", new List<MiniYamlNode>
					{
						new("Prerequisite", actorId)
					})));
				}

				var factory = sec.GetValueOrDefault("Factory")?.Trim();
				if (!string.IsNullOrEmpty(factory))
				{
					var isNavalFactory = IsYes(sec.GetValueOrDefault("Naval"));
					var produces = factory.ToLowerInvariant() switch
					{
						"infantrytype" => "Infantry",
						"unittype" => isNavalFactory ? "Ship" : "Vehicle",
						"aircrafttype" => "Aircraft",
						"buildingtype" => "Building,Support",
						_ => null
					};
					if (produces != null)
					{
						var prodChildren = new List<MiniYamlNode> { new("Produces", produces) };
						if (IsYes(sec.GetValueOrDefault("Factory.ExplicitOnly")))
							prodChildren.Add(new MiniYamlNode("ExplicitOnly", "true"));
						nodes.Add(new MiniYamlNode("Production", new MiniYaml("", prodChildren)));

						// Every unit-producing factory (Infantry/Vehicle/Ship/Aircraft) MUST have Exit + RallyPoint + PrimaryBuilding
						// so OpenRA can spawn produced units out of synthesized factories (e.g. Foehn fabarr/faweap/fayard)!
						if (!produces.Contains(','))
						{
							var ew = art?.FoundationW ?? 2;
							var eh = art?.FoundationH ?? 2;
							nodes.Add(new MiniYamlNode("Exit@south", new MiniYaml("", new List<MiniYamlNode>
							{
								new("SpawnOffset", "0,0,0"),
								new("ExitCell", $"{ew / 2},{eh}")
							})));
							nodes.Add(new MiniYamlNode("Exit@east", new MiniYaml("", new List<MiniYamlNode>
							{
								new("SpawnOffset", "0,0,0"),
								new("ExitCell", $"{ew},{eh / 2}")
							})));
							nodes.Add(new MiniYamlNode("Exit@north", new MiniYaml("", new List<MiniYamlNode>
							{
								new("SpawnOffset", "0,0,0"),
								new("ExitCell", $"{ew / 2},-1")
							})));
							nodes.Add(new MiniYamlNode("Exit@west", new MiniYaml("", new List<MiniYamlNode>
							{
								new("SpawnOffset", "0,0,0"),
								new("ExitCell", $"-1,{eh / 2}")
							})));
							nodes.Add(new MiniYamlNode("RallyPoint", new MiniYaml("", new List<MiniYamlNode>
							{
								new("Cursor", "move"),
								new("Image", ""),
								new("LineWidth", "0"),
								new("Notification", "NewRallyPointEstablished")
							})));
							nodes.Add(new MiniYamlNode("WithRa2RallyPointLines", ""));
							nodes.Add(new MiniYamlNode("PrimaryBuilding", ""));
							nodes.Add(new MiniYamlNode("ProductionBar", new MiniYaml("", new List<MiniYamlNode>
							{
								new("ProductionType", produces)
							})));
						}
					}

					if (factory.Equals("InfantryType", StringComparison.OrdinalIgnoreCase))
						nodes.Add(new MiniYamlNode("ProvidesPrerequisite@barracks", new MiniYaml("", new List<MiniYamlNode> { new("Prerequisite", "barracks") })));
					else if (factory.Equals("UnitType", StringComparison.OrdinalIgnoreCase))
						nodes.Add(new MiniYamlNode(isNavalFactory ? "ProvidesPrerequisite@naval" : "ProvidesPrerequisite@factory", new MiniYaml("", new List<MiniYamlNode> { new("Prerequisite", isNavalFactory ? "gayard" : "factory") })));
				}

				if (power > 0)
					nodes.Add(new MiniYamlNode("ProvidesPrerequisite@power", new MiniYaml("", new List<MiniYamlNode> { new("Prerequisite", "power") })));

				if (IsYes(sec.GetValueOrDefault("Refinery")))
				{
					nodes.Add(new MiniYamlNode("ProvidesPrerequisite@refinery", new MiniYaml("", new List<MiniYamlNode> { new("Prerequisite", "refinery") })));
					var useStorage = !IsNo(sec.GetValueOrDefault("Refinery.UseStorage"));
					nodes.Add(new MiniYamlNode("Refinery", new MiniYaml("", new List<MiniYamlNode>
					{
						new("UseStorage", useStorage ? "true" : "false"),
						new("DockOffset", "1,2")
					})));
				}

				if (IsYes(sec.GetValueOrDefault("Radar")))
					nodes.Add(new MiniYamlNode("ProvidesPrerequisite@radar", new MiniYaml("", new List<MiniYamlNode> { new("Prerequisite", "radar") })));

				if (hasTurret && IsYes(sec.GetValueOrDefault("TurretAnimIsVoxel")))
				{
					var vxlTurStem = (sec.GetValueOrDefault("TurretAnim") ?? artIndex.ResolveArtImageStem(actorId, sec.GetValueOrDefault("Image")) + "tur").Trim().ToLowerInvariant();
					var bldVxl = new List<MiniYamlNode>
					{
						new("SkipBody", "true"),
						new("Turret", vxlTurStem),
						new("Facings", "32")
					};
					if (fs != null && fs.Exists(vxlTurStem + "barl.vxl"))
						bldVxl.Add(new MiniYamlNode("Barrel", vxlTurStem + "barl"));
					nodes.Add(new MiniYamlNode("WithRa2VoxelUnit", new MiniYaml("", bldVxl)));
				}

				if (IsYes(sec.GetValueOrDefault("CanBeOccupied")))
				{
					var maxOcc = Math.Clamp(ParseInt(sec.GetValueOrDefault("MaxNumberOccupants"), 5), 1, 20);
					nodes.Add(new MiniYamlNode("Inherits@garrison", "^CivGarrisonBuilding"));
					if (maxOcc != 10)
					{
						nodes.Add(new MiniYamlNode("Cargo", new MiniYaml("", new List<MiniYamlNode>
						{
							new("MaxWeight", maxOcc.ToString(CultureInfo.InvariantCulture))
						})));
					}
				}

				if (isConstructionYard)
				{
					var sideName = factionCtx.TryGetSideByConstructionYard(actorId, out var matchedSide)
						? matchedSide.Id
						: InferSingleOwnerSide(sec, factionCtx);
					if (!string.IsNullOrWhiteSpace(sideName))
					{
						nodes.Add(new MiniYamlNode("ProvidesPrerequisite@structures", new MiniYaml("", new List<MiniYamlNode>
						{
							new("Prerequisite", $"structures.{sideName.ToLowerInvariant()}")
						})));
					}

					nodes.Add(new MiniYamlNode("MustBeDestroyed", new MiniYaml("", new List<MiniYamlNode>
					{
						new("RequiredForShortGame", "true")
					})));
					nodes.Add(new MiniYamlNode("BaseBuilding", ""));
					nodes.Add(new MiniYamlNode("BaseProvider", new MiniYaml("", new List<MiniYamlNode>
					{
						new("Range", "12c0")
					})));
					if (string.IsNullOrEmpty(factory))
					{
						nodes.Add(new MiniYamlNode("Production", new MiniYaml("", new List<MiniYamlNode>
						{
							new("Produces", "Building,Support")
						})));
					}

					var undeploysInto = sec.GetValueOrDefault("UndeploysInto")?.Trim();
					if (!string.IsNullOrWhiteSpace(undeploysInto) && !undeploysInto.Equals("none", StringComparison.OrdinalIgnoreCase))
					{
						nodes.Add(new MiniYamlNode("Transforms", new MiniYaml("", new List<MiniYamlNode>
						{
							new("IntoActor", MprMapMapper.NormalizeActorAlias(undeploysInto).ToLowerInvariant()),
							new("Offset", "1,1")
						})));
					}
				}
			}
			else if (category == RA2ActorCategory.Aircraft)
			{
				var speed = Math.Clamp(ParseInt(sec.GetValueOrDefault("Speed"), 10) * 10, 20, 1500);
				var rot = Math.Clamp(ParseInt(sec.GetValueOrDefault("ROT"), 5) * 4, 4, 1023);
				nodes.Add(new MiniYamlNode("Aircraft", new MiniYaml("", new List<MiniYamlNode>
				{
					new("Speed", speed.ToString(CultureInfo.InvariantCulture)),
					new("TurnSpeed", rot.ToString(CultureInfo.InvariantCulture))
				})));
				nodes.Add(new MiniYamlNode("HitShape", ""));
				nodes.Add(new MiniYamlNode("RenderSprites", ""));
				var airVxlStem = artIndex.ResolveArtImageStem(actorId, sec.GetValueOrDefault("Image"));
				var hasAirVxl = fs != null && fs.Exists(airVxlStem + ".vxl");
				if ((art?.IsVoxel ?? hasAirVxl) && (hasAirVxl || fs == null))
				{
					nodes.Add(new MiniYamlNode("WithRa2VoxelUnit", new MiniYaml("", new List<MiniYamlNode>
					{
						new("Body", airVxlStem),
						new("Facings", "32"),
						new("UseActorPitchRoll", "true")
					})));
				}
				else
				{
					nodes.Add(new MiniYamlNode("WithSpriteBody", ""));
				}
			}
			else
			{
				var speed = Math.Clamp(ParseInt(sec.GetValueOrDefault("Speed"), category == RA2ActorCategory.Infantry ? 4 : 6) * 15, 15, 1500);
				var rot = Math.Clamp(ParseInt(sec.GetValueOrDefault("ROT"), 5) * 4, 4, 1023);
				var locomotor = InferLocomotor(sec, category);
				var mobileChildren = new List<MiniYamlNode>
				{
					new("Speed", speed.ToString(CultureInfo.InvariantCulture)),
					new("Locomotor", locomotor)
				};
				if (category != RA2ActorCategory.Infantry)
					mobileChildren.Add(new MiniYamlNode("TurnSpeed", rot.ToString(CultureInfo.InvariantCulture)));

				nodes.Add(new MiniYamlNode("Mobile", new MiniYaml("", mobileChildren)));

				if (locomotor == "subterranean")
				{
					nodes.Add(new MiniYamlNode("GrantConditionOnSubterraneanLayer", new MiniYaml("", new List<MiniYamlNode>
					{
						new("Condition", "subterranean")
					})));
					nodes.Add(new MiniYamlNode("AresSubterraneanRipple", new MiniYaml("", new List<MiniYamlNode>
					{
						new("RequiresCondition", "subterranean")
					})));
				}

				if (IsYes(sec.GetValueOrDefault("Harvester")))
				{
					var harvCounted = !IsNo(sec.GetValueOrDefault("Harvester.Counted"));
					var harvChildren = new List<MiniYamlNode>
					{
						new("Resources", "Ore, Gems"),
						new("Counted", harvCounted ? "true" : "false")
					};
					var storage = ParseInt(sec.GetValueOrDefault("Storage"), 0);
					if (storage > 0)
						harvChildren.Add(new MiniYamlNode("Capacity", Math.Clamp(storage, 1, 200).ToString(CultureInfo.InvariantCulture)));
					nodes.Add(new MiniYamlNode("Harvester", new MiniYaml("", harvChildren)));
				}

				if (category is RA2ActorCategory.Vehicle or RA2ActorCategory.Ship)
				{
					nodes.Add(new MiniYamlNode("HitShape", ""));
					nodes.Add(new MiniYamlNode("RenderSprites", ""));
					var vxlStem = artIndex.ResolveArtImageStem(actorId, sec.GetValueOrDefault("Image"));
					var hasBodyVxl = fs != null && fs.Exists(vxlStem + ".vxl");
					if ((art?.IsVoxel ?? hasBodyVxl) && (hasBodyVxl || fs == null))
					{
						var voxelChildren = new List<MiniYamlNode>
						{
							new("Body", vxlStem),
							new("Facings", "32")
						};

						if (hasTurret && fs != null)
						{
							if (fs.Exists(vxlStem + "tur.vxl"))
								voxelChildren.Add(new MiniYamlNode("Turret", vxlStem + "tur"));
							else if (fs.Exists(actorId + "tur.vxl"))
								voxelChildren.Add(new MiniYamlNode("Turret", actorId + "tur"));

							if (fs.Exists(vxlStem + "barl.vxl"))
								voxelChildren.Add(new MiniYamlNode("Barrel", vxlStem + "barl"));
							else if (fs.Exists(actorId + "barl.vxl"))
								voxelChildren.Add(new MiniYamlNode("Barrel", actorId + "barl"));

							if (art != null && art.TurretOffset != 0)
								voxelChildren.Add(new MiniYamlNode("TurretOffset", art.TurretOffset.ToString(CultureInfo.InvariantCulture)));
						}

						nodes.Add(new MiniYamlNode("WithRa2VoxelUnit", new MiniYaml("", voxelChildren)));
					}
					else
					{
						nodes.Add(new MiniYamlNode("WithSpriteBody", ""));
					}

					// Synthesized MCVs (e.g. Foehn fmcv) MUST carry RequiredForShortGame + BaseBuilding + Transforms
					// so Short Game doesn't declare instant defeat on tick 1 and the MCV can deploy into its Construction Yard!
					var deploysInto = sec.GetValueOrDefault("DeploysInto")?.Trim();
					var isSideBaseUnit = factionCtx.SidesById.Values.Any(s =>
						!string.IsNullOrEmpty(s.BaseUnit) && s.BaseUnit.Equals(actorId, StringComparison.OrdinalIgnoreCase));
					var hasDeploysInto = !string.IsNullOrWhiteSpace(deploysInto) && !deploysInto.Equals("none", StringComparison.OrdinalIgnoreCase);
					if (isSideBaseUnit || hasDeploysInto)
					{
						nodes.Add(new MiniYamlNode("MustBeDestroyed", new MiniYaml("", new List<MiniYamlNode>
						{
							new("RequiredForShortGame", "true")
						})));
						nodes.Add(new MiniYamlNode("BaseBuilding", ""));
						if (hasDeploysInto)
						{
							nodes.Add(new MiniYamlNode("Transforms", new MiniYaml("", new List<MiniYamlNode>
							{
								new("Voice", "Move"),
								new("IntoActor", MprMapMapper.NormalizeActorAlias(deploysInto).ToLowerInvariant()),
								new("Offset", "-1,-1")
							})));
						}
					}
				}
			}

			// Buildable & Prerequisites (when TechLevel in 1..10 and cost > 0; TechLevel < 0 or >= 11 is unbuildable)
			var buildableRaw = sec.GetValueOrDefault("Buildable");
			var explicitlyUnbuildable = !string.IsNullOrWhiteSpace(buildableRaw)
				&& (buildableRaw.Equals("no", StringComparison.OrdinalIgnoreCase)
					|| buildableRaw.Equals("false", StringComparison.OrdinalIgnoreCase)
					|| buildableRaw == "0");
			var hasOwnerOrHouses = !string.IsNullOrWhiteSpace(sec.GetValueOrDefault("Owner"))
				|| !string.IsNullOrWhiteSpace(sec.GetValueOrDefault("RequiredHouses"));
			var requireOwner = factionCtx.HasExplicitSidesOrCountries;
			if (techLevel >= 1 && techLevel <= 10 && cost > 0 && !isCivilian && !explicitlyUnbuildable && (!requireOwner || hasOwnerOrHouses))
			{
				var queue = category switch
				{
					RA2ActorCategory.Infantry => "Infantry",
					RA2ActorCategory.Vehicle => "Vehicle",
					RA2ActorCategory.Ship => "Ship",
					RA2ActorCategory.Aircraft => "Aircraft",
					RA2ActorCategory.Building => IsYes(sec.GetValueOrDefault("BuildCat")?.Equals("Combat", StringComparison.OrdinalIgnoreCase) == true ? "yes" : "no")
						? "Support" : "Building",
					_ => "Vehicle"
				};

				var prereqs = BuildPrerequisiteList(actorId, sec, category, techLevel, factionCtx, playerTraitNodes);
				var buildNodes = new List<MiniYamlNode>
				{
					new("Queue", queue),
					new("BuildPaletteOrder", paletteOrder.ToString(CultureInfo.InvariantCulture)),
					new("TechLevel", techLevel.ToString(CultureInfo.InvariantCulture))
				};
				if (prereqs.Count > 0)
					buildNodes.Add(new MiniYamlNode("Prerequisites", string.Join(", ", prereqs)));

				var buildLimit = ParseInt(sec.GetValueOrDefault("BuildLimit"), 0);
				if (buildLimit > 0 && buildLimit <= 1000)
					buildNodes.Add(new MiniYamlNode("BuildLimit", buildLimit.ToString(CultureInfo.InvariantCulture)));

				RA2AresPhobosCompiler.AppendBuildLimitGroupAndExplicitFactories(sec, buildNodes, explicitOnlyFactories);

				nodes.Add(new MiniYamlNode("Buildable", new MiniYaml("", buildNodes)));
			}

			// Armaments & Attack behavior (including Phobos TurretCount / Turret0..N & EliteSecondary)
			string ResolveExistingWeapon(string raw)
			{
				var w = CleanWeaponRef(raw);
				if (w == null)
					return null;
				if (mergedRules?.GetSectionOrNull(w) != null)
					return w;
				if (catalog != null && catalog.TryGetWeaponProfile(w, out var prof))
					return prof.YamlKey;
				if (emittedWeaponKeys != null && emittedWeaponKeys.Contains(w))
					return w;
				return null;
			}

			var primary = ResolveExistingWeapon(sec.GetValueOrDefault("Primary")) ?? ResolveExistingWeapon(sec.GetValueOrDefault("Weapon1"));
			var secondary = ResolveExistingWeapon(sec.GetValueOrDefault("Secondary")) ?? ResolveExistingWeapon(sec.GetValueOrDefault("Weapon2"));
			var elitePrimary = ResolveExistingWeapon(sec.GetValueOrDefault("ElitePrimary")) ?? ResolveExistingWeapon(sec.GetValueOrDefault("EliteWeapon1"));
			var eliteSecondary = ResolveExistingWeapon(sec.GetValueOrDefault("EliteSecondary")) ?? ResolveExistingWeapon(sec.GetValueOrDefault("EliteWeapon2"));
			var turretCount = Math.Clamp(ParseInt(sec.GetValueOrDefault("TurretCount"), hasTurret ? 1 : 0), 0, 8);
			var usesAmmo = ParseInt(sec.GetValueOrDefault("Ammo"), 0) > 0;

			if (primary != null || secondary != null)
			{
				if (hasTurret || turretCount > 0)
				{
					var rot = Math.Clamp(ParseInt(sec.GetValueOrDefault("ROT"), 5) * 4, 4, 1023);
					nodes.Add(new MiniYamlNode("Turreted", new MiniYaml("", new List<MiniYamlNode>
					{
						new("TurnSpeed", rot.ToString(CultureInfo.InvariantCulture))
					})));

					// Phobos multi-turret support (TurretCount > 1 / Turret1..N)
					var baseVxlStem = artIndex.ResolveArtImageStem(actorId, sec.GetValueOrDefault("Image"));
					for (var ti = 1; ti < turretCount; ti++)
					{
						var tName = $"turret{ti}";
						nodes.Add(new MiniYamlNode($"Turreted@{tName}", new MiniYaml("", new List<MiniYamlNode>
						{
							new("Turret", tName),
							new("TurnSpeed", rot.ToString(CultureInfo.InvariantCulture))
						})));

						var extraTurVxl = $"{baseVxlStem}tur{ti}";
						if (fs == null || fs.Exists(extraTurVxl + ".vxl"))
						{
							var extraVxlChildren = new List<MiniYamlNode>
							{
								new("SkipBody", "true"),
								new("TurretName", tName),
								new("Turret", extraTurVxl),
								new("Facings", "32")
							};
							if (fs != null && fs.Exists($"{baseVxlStem}barl{ti}.vxl"))
								extraVxlChildren.Add(new MiniYamlNode("Barrel", $"{baseVxlStem}barl{ti}"));
							nodes.Add(new MiniYamlNode($"WithRa2VoxelUnit@{tName}", new MiniYaml("", extraVxlChildren)));
						}
					}

					nodes.Add(new MiniYamlNode("AttackTurreted", ""));
				}
				else if (category == RA2ActorCategory.Aircraft)
				{
					nodes.Add(new MiniYamlNode("AttackAircraft", ""));
				}
				else if (category == RA2ActorCategory.Building)
				{
					nodes.Add(new MiniYamlNode("AttackOmni", ""));
				}
				else
				{
					nodes.Add(new MiniYamlNode("AttackFrontal", ""));
				}

				nodes.Add(new MiniYamlNode("AutoTarget", ""));

				if (primary != null)
				{
					var armNodes = new List<MiniYamlNode> { new("Weapon", primary) };
					if (art != null && RA2ArtIniIndex.TryConvertFlhToLocalOffset(art.PrimaryFireFLH, out var flh))
						armNodes.Add(new MiniYamlNode("LocalOffset", flh));
					var cond = elitePrimary != null
						? (usesAmmo ? "!rank-elite && ammo" : "!rank-elite")
						: (usesAmmo ? "ammo" : null);
					if (cond != null)
						armNodes.Add(new MiniYamlNode("RequiresCondition", cond));
					nodes.Add(new MiniYamlNode("Armament@primary", new MiniYaml("", armNodes)));
				}

				if (elitePrimary != null)
				{
					var armNodes = new List<MiniYamlNode>
					{
						new("Weapon", elitePrimary),
						new("RequiresCondition", usesAmmo ? "rank-elite && ammo" : "rank-elite")
					};
					if (art != null && RA2ArtIniIndex.TryConvertFlhToLocalOffset(art.ElitePrimaryFireFLH ?? art.PrimaryFireFLH, out var flh))
						armNodes.Add(new MiniYamlNode("LocalOffset", flh));
					nodes.Add(new MiniYamlNode("Armament@elite", new MiniYaml("", armNodes)));
				}

				if (secondary != null)
				{
					var armNodes = new List<MiniYamlNode> { new("Weapon", secondary) };
					if (turretCount > 1)
						armNodes.Add(new MiniYamlNode("Turret", "turret1"));
					if (art != null && RA2ArtIniIndex.TryConvertFlhToLocalOffset(art.SecondaryFireFLH, out var flh))
						armNodes.Add(new MiniYamlNode("LocalOffset", flh));
					var cond = eliteSecondary != null
						? (usesAmmo ? "!rank-elite && ammo" : "!rank-elite")
						: (usesAmmo ? "ammo" : null);
					if (cond != null)
						armNodes.Add(new MiniYamlNode("RequiresCondition", cond));
					nodes.Add(new MiniYamlNode("Armament@secondary", new MiniYaml("", armNodes)));
				}

				if (eliteSecondary != null)
				{
					var armNodes = new List<MiniYamlNode>
					{
						new("Weapon", eliteSecondary),
						new("RequiresCondition", usesAmmo ? "rank-elite && ammo" : "rank-elite")
					};
					if (turretCount > 1)
						armNodes.Add(new MiniYamlNode("Turret", "turret1"));
					if (art != null && RA2ArtIniIndex.TryConvertFlhToLocalOffset(art.EliteSecondaryFireFLH ?? art.SecondaryFireFLH, out var flh))
						armNodes.Add(new MiniYamlNode("LocalOffset", flh));
					nodes.Add(new MiniYamlNode("Armament@elitesecondary", new MiniYaml("", armNodes)));
				}
			}

			// Voice binding
			if (!string.IsNullOrWhiteSpace(voiceSetName))
			{
				nodes.Add(new MiniYamlNode("Voiced", new MiniYaml("", new List<MiniYamlNode>
				{
					new("VoiceSet", voiceSetName)
				})));
			}

			// Ares & Phobos actor traits (Shield, EMP, AttachEffect, Interceptor, FactoryPlant, Jammer, Inhibitor, SW.*, Trench, AutoDeath, Ammo, Spawner, etc.)
			RA2AresPhobosCompiler.AppendActorAresPhobosTraits(actorId, sec, mergedRules, strings, nodes, extraWeaponNodes, emittedWeaponKeys, fs, extraSequenceNodes, emittedSwIconKeys, artIndex, soundIndex, spawnedChildActors);

			return new MiniYamlNode(actorId, new MiniYaml("", nodes));
		}
	}
}
