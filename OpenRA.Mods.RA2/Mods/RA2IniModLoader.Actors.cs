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
			foreach (var key in new[] { "Primary", "Secondary", "ElitePrimary", "EliteSecondary", "DeathWeapon" })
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
			RA2SoundIniIndex soundIndex = null)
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
			var openRaArmor = ArmorMap.TryGetValue(rawArmor.Trim(), out var mappedArmor) ? mappedArmor : "None";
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

				var factory = sec.GetValueOrDefault("Factory")?.Trim();
				if (!string.IsNullOrEmpty(factory))
				{
					var produces = factory.ToLowerInvariant() switch
					{
						"infantrytype" => "Infantry",
						"unittype" => "Vehicle",
						"aircrafttype" => "Aircraft",
						"buildingtype" => "Building,Support",
						_ => null
					};
					if (produces != null)
					{
						nodes.Add(new MiniYamlNode("Production", new MiniYaml("", new List<MiniYamlNode>
						{
							new("Produces", produces)
						})));
					}

					if (factory.Equals("InfantryType", StringComparison.OrdinalIgnoreCase))
						nodes.Add(new MiniYamlNode("ProvidesPrerequisite@barracks", new MiniYaml("", new List<MiniYamlNode> { new("Prerequisite", "barracks") })));
					else if (factory.Equals("UnitType", StringComparison.OrdinalIgnoreCase))
						nodes.Add(new MiniYamlNode("ProvidesPrerequisite@factory", new MiniYaml("", new List<MiniYamlNode> { new("Prerequisite", "factory") })));
				}

				if (power > 0)
					nodes.Add(new MiniYamlNode("ProvidesPrerequisite@power", new MiniYaml("", new List<MiniYamlNode> { new("Prerequisite", "power") })));

				if (IsYes(sec.GetValueOrDefault("Refinery")))
					nodes.Add(new MiniYamlNode("ProvidesPrerequisite@refinery", new MiniYaml("", new List<MiniYamlNode> { new("Prerequisite", "refinery") })));

				if (IsYes(sec.GetValueOrDefault("Radar")))
					nodes.Add(new MiniYamlNode("ProvidesPrerequisite@radar", new MiniYaml("", new List<MiniYamlNode> { new("Prerequisite", "radar") })));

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

				nodes.Add(new MiniYamlNode("Buildable", new MiniYaml("", buildNodes)));
			}

			// Armaments & Attack behavior
			var primary = CleanWeaponRef(sec.GetValueOrDefault("Primary"));
			var secondary = CleanWeaponRef(sec.GetValueOrDefault("Secondary"));
			var elitePrimary = CleanWeaponRef(sec.GetValueOrDefault("ElitePrimary"));

			if (primary != null || secondary != null)
			{
				if (hasTurret)
				{
					var rot = Math.Clamp(ParseInt(sec.GetValueOrDefault("ROT"), 5) * 4, 4, 1023);
					nodes.Add(new MiniYamlNode("Turreted", new MiniYaml("", new List<MiniYamlNode>
					{
						new("TurnSpeed", rot.ToString(CultureInfo.InvariantCulture))
					})));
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
					if (elitePrimary != null)
						armNodes.Add(new MiniYamlNode("RequiresCondition", "!rank-elite"));
					nodes.Add(new MiniYamlNode("Armament@primary", new MiniYaml("", armNodes)));
				}

				if (elitePrimary != null)
				{
					var armNodes = new List<MiniYamlNode>
					{
						new("Weapon", elitePrimary),
						new("RequiresCondition", "rank-elite")
					};
					if (art != null && RA2ArtIniIndex.TryConvertFlhToLocalOffset(art.ElitePrimaryFireFLH ?? art.PrimaryFireFLH, out var flh))
						armNodes.Add(new MiniYamlNode("LocalOffset", flh));
					nodes.Add(new MiniYamlNode("Armament@elite", new MiniYaml("", armNodes)));
				}

				if (secondary != null)
				{
					var armNodes = new List<MiniYamlNode> { new("Weapon", secondary) };
					if (art != null && RA2ArtIniIndex.TryConvertFlhToLocalOffset(art.SecondaryFireFLH, out var flh))
						armNodes.Add(new MiniYamlNode("LocalOffset", flh));
					nodes.Add(new MiniYamlNode("Armament@secondary", new MiniYaml("", armNodes)));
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

			// Ares & Phobos actor traits (Shield, EMP, AttachEffect, Interceptor, FactoryPlant, Jammer, Inhibitor, SW.*, etc.)
			RA2AresPhobosCompiler.AppendActorAresPhobosTraits(actorId, sec, mergedRules, strings, nodes, extraWeaponNodes, emittedWeaponKeys, fs, extraSequenceNodes, emittedSwIconKeys, artIndex, soundIndex);

			return new MiniYamlNode(actorId, new MiniYaml("", nodes));
		}
	}
}
