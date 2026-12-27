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
using OpenRA.FileSystem;
using OpenRA.Mods.RA2.FileFormats;
using OpenRA.Mods.RA2.FileFormats.Mpr;
using OpenRA.Mods.RA2.Traits.AresPhobos;

namespace OpenRA.Mods.RA2.Mods
{
	public static partial class RA2AresPhobosCompiler
	{
		static readonly string[] ArmorOrder =
		{
			"None", "Flak", "Plate", "Light", "Medium", "Heavy", "Wood", "Steel", "Concrete", "Drone", "Rocket"
		};

		public static string NormalizeColorHexPublic(string raw) => NormalizeColorHex(raw);

		/// <summary>
		/// Appends extended Ares &amp; Phobos actor traits (Trench/UC.*, FreeUnit, AlphaImage, Spotlight,
		/// AutoDeath, Ammo/EmptyReload/ManualReload/AddOnDeploy, PassengerExperience, MindControlRangeLimit/Size,
		/// Spawner parent/child) onto an actor node.
		/// </summary>
		static int AppendExtendedActorAresPhobosTraits(
			string actorId,
			MprIniSection sec,
			MprIniDocument mergedRules,
			List<MiniYamlNode> targetTraitNodes,
			IReadOnlyFileSystem fs,
			RA2ArtIniIndex artIndex,
			HashSet<string> spawnedChildActors,
			bool isKnownBaseOverlay = false,
			HashSet<string> baseActorsWithFreeActor = null)
		{
			var count = 0;

			// 1. Ares Trench & Urban Combat (Trench.Kind, UC.PassThrough, UC.FatalRate, UC.DamageMultiplier)
			var trenchKind = sec.GetValueOrDefault("Trench.Kind")?.Trim();
			var ucPass = ParsePercentOrFraction(sec.GetValueOrDefault("UC.PassThrough"), 0);
			var ucFatal = ParsePercentOrFraction(sec.GetValueOrDefault("UC.FatalRate"), 0);
			var ucDmgMult = ParseMultiplierToPercent(sec.GetValueOrDefault("UC.DamageMultiplier"), 100);
			if (!string.IsNullOrEmpty(trenchKind) || ucPass > 0 || ucFatal > 0)
			{
				var trChildren = new List<MiniYamlNode>();
				if (!string.IsNullOrEmpty(trenchKind))
					trChildren.Add(new MiniYamlNode("TrenchKind", SanitizeScalar(trenchKind)));
				if (ucPass > 0)
					trChildren.Add(new MiniYamlNode("PassThrough", Math.Clamp(ucPass, 0, 100).ToString(CultureInfo.InvariantCulture)));
				if (ucFatal > 0)
					trChildren.Add(new MiniYamlNode("FatalRate", Math.Clamp(ucFatal, 0, 100).ToString(CultureInfo.InvariantCulture)));
				if (ucDmgMult != "100")
					trChildren.Add(new MiniYamlNode("DamageMultiplier", ucDmgMult));

				ReplaceOrAddTrait(targetTraitNodes, new MiniYamlNode("AresTrench", new MiniYaml("", trChildren)));
				count++;
			}

			// 2. Ares/RA2 FreeUnit= (skip vanilla Overlay refineries that already carry FreeActor in base YAML so we never spawn 2 harvesters!)
			var freeUnit = sec.GetValueOrDefault("FreeUnit")?.Trim();
			var alreadyHasBaseFreeActor = isKnownBaseOverlay && baseActorsWithFreeActor != null && baseActorsWithFreeActor.Contains(actorId);
			if (!alreadyHasBaseFreeActor && !string.IsNullOrWhiteSpace(freeUnit) && !freeUnit.Equals("none", StringComparison.OrdinalIgnoreCase))
			{
				ReplaceOrAddTrait(targetTraitNodes, new MiniYamlNode("AresFreeUnit", new MiniYaml("", new List<MiniYamlNode>
				{
					new("Actor", MprMapMapper.NormalizeActorAlias(freeUnit).ToLowerInvariant())
				})));
				count++;
			}

			// 3. Ares AlphaImage= (from art*.ini)
			var artKey = sec.GetValueOrDefault("Image") ?? actorId;
			RA2ArtEntry art = null;
			artIndex?.TryGet(artKey, out art);
			if (art == null && !artKey.Equals(actorId, StringComparison.OrdinalIgnoreCase))
				artIndex?.TryGet(actorId, out art);

			var alphaImg = (sec.GetValueOrDefault("AlphaImage") ?? art?.AlphaImage)?.Trim();
			if (!string.IsNullOrWhiteSpace(alphaImg) && !alphaImg.Equals("none", StringComparison.OrdinalIgnoreCase))
			{
				ReplaceOrAddTrait(targetTraitNodes, new MiniYamlNode("AresAlphaImage", new MiniYaml("", new List<MiniYamlNode>
				{
					new("Image", alphaImg.ToLowerInvariant()),
					new("Sequence", "idle")
				})));
				count++;
			}

			// 4. Ares Spotlight / HasSpotlight
			var spotlightRaw = sec.GetValueOrDefault("Spotlight")?.Trim();
			var hasSpotlight = IsYes(sec.GetValueOrDefault("HasSpotlight")) || !string.IsNullOrWhiteSpace(spotlightRaw);
			if (hasSpotlight)
			{
				var mode = ParseInt(spotlightRaw, 1) switch
				{
					2 => nameof(AresSpotlightMode.Circle),
					3 => nameof(AresSpotlightMode.Follow),
					4 => nameof(AresSpotlightMode.GroundGlow),
					_ => nameof(AresSpotlightMode.Sweep)
				};
				var spChildren = new List<MiniYamlNode> { new("Mode", mode) };
				var spDist = ParseDouble(sec.GetValueOrDefault("Spotlight.Distance") ?? sec.GetValueOrDefault("Spotlights.Distance"), 0.0);
				if (spDist > 0.0)
					spChildren.Add(new MiniYamlNode("Distance", CellsToWDistString(Math.Clamp(spDist, 1.0, 24.0))));
				var spRad = ParseDouble(sec.GetValueOrDefault("Spotlight.Radius") ?? sec.GetValueOrDefault("Spotlights.Radius"), 0.0);
				if (spRad > 0.0)
					spChildren.Add(new MiniYamlNode("Radius", CellsToWDistString(Math.Clamp(spRad, 0.5, 16.0))));
				var spColor = sec.GetValueOrDefault("Spotlight.Color") ?? sec.GetValueOrDefault("Spotlights.Color");
				if (!string.IsNullOrWhiteSpace(spColor))
					spChildren.Add(new MiniYamlNode("Color", NormalizeColorHex(spColor) + "48"));

				ReplaceOrAddTrait(targetTraitNodes, new MiniYamlNode("AresSpotlight", new MiniYaml("", spChildren)));
				count++;
			}

			// 5. Phobos AutoDeath.*
			var adBehavior = sec.GetValueOrDefault("AutoDeath.Behavior")?.Trim();
			var adDelay = ParseInt(sec.GetValueOrDefault("AutoDeath.AfterDelay"), 0);
			var adAmmo = IsYes(sec.GetValueOrDefault("AutoDeath.OnAmmoDepletion"));
			var adDontExist = sec.GetValueOrDefault("AutoDeath.TechsDontExist")?.Trim();
			var adExist = sec.GetValueOrDefault("AutoDeath.TechsExist")?.Trim();
			if (!string.IsNullOrEmpty(adBehavior) || adDelay > 0 || adAmmo || !string.IsNullOrEmpty(adDontExist) || !string.IsNullOrEmpty(adExist))
			{
				var mappedBehavior = (adBehavior ?? "kill").ToLowerInvariant() switch
				{
					"vanish" => nameof(PhobosAutoDeathBehavior.Vanish),
					"sell" => nameof(PhobosAutoDeathBehavior.Sell),
					_ => nameof(PhobosAutoDeathBehavior.Kill)
				};
				var adChildren = new List<MiniYamlNode> { new("Behavior", mappedBehavior) };
				if (adDelay > 0)
					adChildren.Add(new MiniYamlNode("AfterDelay", Math.Clamp(adDelay, 1, 1_000_000).ToString(CultureInfo.InvariantCulture)));
				if (adAmmo)
					adChildren.Add(new MiniYamlNode("OnAmmoDepletion", "true"));
				var vanishAnim = sec.GetValueOrDefault("AutoDeath.VanishAnimation")?.Trim();
				if (!string.IsNullOrEmpty(vanishAnim) && !vanishAnim.Equals("none", StringComparison.OrdinalIgnoreCase))
					adChildren.Add(new MiniYamlNode("VanishAnimation", vanishAnim.ToLowerInvariant()));
				if (!string.IsNullOrEmpty(adDontExist))
					adChildren.Add(new MiniYamlNode("TechsDontExist", NormalizeActorCsv(adDontExist)));
				if (!string.IsNullOrEmpty(adExist))
					adChildren.Add(new MiniYamlNode("TechsExist", NormalizeActorCsv(adExist)));

				ReplaceOrAddTrait(targetTraitNodes, new MiniYamlNode("PhobosAutoDeath", new MiniYaml("", adChildren)));
				count++;
			}

			// 6. Phobos Full Ammo System (Ammo, InitialAmmo, Reload, EmptyReload, ManualReload, Ammo.AddOnDeploy)
			var ammoMax = ParseInt(sec.GetValueOrDefault("Ammo"), 0);
			var initAmmo = ParseInt(sec.GetValueOrDefault("InitialAmmo"), -1);
			var reloadDelay = ParseInt(sec.GetValueOrDefault("Reload"), 0);
			var emptyReload = ParseInt(sec.GetValueOrDefault("EmptyReload"), 0);
			var manualReload = IsYes(sec.GetValueOrDefault("ManualReload"));
			var addOnDeploy = ParseInt(sec.GetValueOrDefault("Ammo.AddOnDeploy"), 0);
			if (ammoMax > 0)
			{
				var poolChildren = new List<MiniYamlNode>
				{
					new("Ammo", Math.Clamp(ammoMax, 1, 1000).ToString(CultureInfo.InvariantCulture)),
					new("AmmoCondition", "ammo")
				};
				if (initAmmo >= 0)
					poolChildren.Add(new MiniYamlNode("InitialAmmo", Math.Clamp(initAmmo, 0, ammoMax).ToString(CultureInfo.InvariantCulture)));
				if (reloadDelay > 0)
					poolChildren.Add(new MiniYamlNode("ReloadDelay", Math.Clamp(reloadDelay, 1, 5000).ToString(CultureInfo.InvariantCulture)));

				ReplaceOrAddTrait(targetTraitNodes, new MiniYamlNode("AmmoPool", new MiniYaml("", poolChildren)));
				count++;

				if (reloadDelay > 0 || emptyReload > 0 || manualReload || addOnDeploy != 0)
				{
					var reloadChildren = new List<MiniYamlNode>
					{
						new("Delay", Math.Clamp(reloadDelay > 0 ? reloadDelay : 50, 1, 5000).ToString(CultureInfo.InvariantCulture))
					};
					if (emptyReload > 0)
						reloadChildren.Add(new MiniYamlNode("EmptyReload", Math.Clamp(emptyReload, 1, 10000).ToString(CultureInfo.InvariantCulture)));
					if (manualReload)
						reloadChildren.Add(new MiniYamlNode("ManualReload", "true"));
					if (addOnDeploy != 0)
						reloadChildren.Add(new MiniYamlNode("AddOnDeploy", Math.Clamp(addOnDeploy, -100, 100).ToString(CultureInfo.InvariantCulture)));

					ReplaceOrAddTrait(targetTraitNodes, new MiniYamlNode("PhobosAmmoReload", new MiniYaml("", reloadChildren)));
					count++;
				}

				if (!targetTraitNodes.Any(n => n.Key.Equals("RA2AmmoPips", StringComparison.OrdinalIgnoreCase)))
					targetTraitNodes.Add(new MiniYamlNode("RA2AmmoPips", ""));
			}

			// 7. Phobos Experience.FromPassengers & Promote.IncludePassengers
			var xpFromPax = IsYes(sec.GetValueOrDefault("Experience.FromPassengers"));
			var promotePax = IsYes(sec.GetValueOrDefault("Promote.IncludePassengers"));
			if (xpFromPax || promotePax)
			{
				var paxChildren = new List<MiniYamlNode>();
				if (xpFromPax)
					paxChildren.Add(new MiniYamlNode("ExperienceFromPassengers", "true"));
				var paxMult = ParseMultiplierToPercent(sec.GetValueOrDefault("Experience.FromPassengers.Multiplier"), 100);
				if (paxMult != "100")
					paxChildren.Add(new MiniYamlNode("PassengerExperiencePercent", paxMult));
				if (promotePax)
					paxChildren.Add(new MiniYamlNode("PromoteIncludePassengers", "true"));

				ReplaceOrAddTrait(targetTraitNodes, new MiniYamlNode("PhobosPassengerExperience", new MiniYaml("", paxChildren)));
				count++;
			}

			// 8. Phobos MindControlRangeLimit & MindControl.Size
			var mcRangeLimit = ParseDouble(sec.GetValueOrDefault("MindControlRangeLimit"), 0.0);
			if (mcRangeLimit > 0.0)
			{
				var mcNode = targetTraitNodes.FirstOrDefault(n => n.Key.Equals("MindController", StringComparison.OrdinalIgnoreCase));
				if (mcNode == null)
				{
					mcNode = new MiniYamlNode("MindController", new MiniYaml("", new List<MiniYamlNode>()));
					targetTraitNodes.Add(mcNode);
				}
				SetOrReplaceChild(mcNode.Value.Nodes, "MindControlRangeLimit", CellsToWDistString(Math.Clamp(mcRangeLimit, 1.0, 64.0)));
				count++;
			}

			var mcSize = ParseInt(sec.GetValueOrDefault("MindControl.Size"), 0);
			if (mcSize > 1)
			{
				var mcbNode = targetTraitNodes.FirstOrDefault(n => n.Key.Equals("MindControllable", StringComparison.OrdinalIgnoreCase));
				if (mcbNode == null)
				{
					mcbNode = new MiniYamlNode("MindControllable", new MiniYaml("", new List<MiniYamlNode>()));
					targetTraitNodes.Add(mcbNode);
				}
				SetOrReplaceChild(mcbNode.Value.Nodes, "Size", Math.Clamp(mcSize, 1, 100).ToString(CultureInfo.InvariantCulture));
				count++;
			}

			// 9. Phobos Generic Spawner (Spawns, SpawnsNumber, SpawnRegenRate, SpawnReloadRate, NoSpawnAlt)
			// Skip injecting CarrierParent/CarrierChild onto vanilla Overlay actors (v3, dred, dest, carrier, bsub, v3rocket, dmisl, asw, hornet)
			// because they already carry native OpenRA2 spawner/missile/voxel traits in base YAML.
			var spawnsRaw = sec.GetValueOrDefault("Spawns")?.Trim();
			if (!isKnownBaseOverlay && !string.IsNullOrWhiteSpace(spawnsRaw) && !spawnsRaw.Equals("none", StringComparison.OrdinalIgnoreCase))
			{
				var childId = MprMapMapper.NormalizeActorAlias(spawnsRaw).ToLowerInvariant();
				var spawnsNum = Math.Clamp(ParseInt(sec.GetValueOrDefault("SpawnsNumber"), 3), 1, 20);
				var regenRate = Math.Clamp(ParseInt(sec.GetValueOrDefault("SpawnRegenRate"), 200), 10, 10000);
				var reloadRate = Math.Clamp(ParseInt(sec.GetValueOrDefault("SpawnReloadRate"), 150), 10, 10000);

				var cpChildren = new List<MiniYamlNode>
				{
					new("Actors", string.Join(", ", Enumerable.Repeat(childId, spawnsNum))),
					new("RespawnTicks", regenRate.ToString(CultureInfo.InvariantCulture)),
					new("RearmTicks", reloadRate.ToString(CultureInfo.InvariantCulture)),
					new("LoadedCondition", "loaded")
				};
				ReplaceOrAddTrait(targetTraitNodes, new MiniYamlNode("CarrierParent", new MiniYaml("", cpChildren)));
				if (!targetTraitNodes.Any(n => n.Key.Equals("WithCarrierParentPipsDecoration", StringComparison.OrdinalIgnoreCase)))
				{
					targetTraitNodes.Add(new MiniYamlNode("WithCarrierParentPipsDecoration", new MiniYaml("", new List<MiniYamlNode>
					{
						new("Position", "BottomLeft"),
						new("Palette", "pips")
					})));
				}
				if (!targetTraitNodes.Any(n => n.Key.Equals("Exit", StringComparison.OrdinalIgnoreCase)))
					targetTraitNodes.Add(new MiniYamlNode("Exit", new MiniYaml("", new List<MiniYamlNode> { new("SpawnOffset", "0,0,256") })));

				if (IsYes(sec.GetValueOrDefault("NoSpawnAlt")))
				{
					var vxlStem = artIndex != null ? artIndex.ResolveArtImageStem(actorId, sec.GetValueOrDefault("Image")) : actorId.ToLowerInvariant();
					if (fs == null || fs.Exists(vxlStem + "wo.vxl"))
					{
						targetTraitNodes.RemoveAll(n => n.Key.Equals("WithRa2VoxelUnit", StringComparison.OrdinalIgnoreCase));
						ReplaceOrAddTrait(targetTraitNodes, new MiniYamlNode("WithRa2VoxelUnit@FULL", new MiniYaml("", new List<MiniYamlNode>
						{
							new("Body", vxlStem),
							new("RequiresCondition", "loaded")
						})));
						ReplaceOrAddTrait(targetTraitNodes, new MiniYamlNode("WithRa2VoxelUnit@EMPTY", new MiniYaml("", new List<MiniYamlNode>
						{
							new("Body", vxlStem + "wo"),
							new("RequiresCondition", "!loaded")
						})));
					}
				}

				count++;
			}

			if (!isKnownBaseOverlay && spawnedChildActors != null && spawnedChildActors.Contains(actorId))
			{
				if (!targetTraitNodes.Any(n => n.Key.Equals("CarrierChild", StringComparison.OrdinalIgnoreCase)))
					targetTraitNodes.Add(new MiniYamlNode("CarrierChild", ""));
				count++;
			}

			return count;
		}

		/// <summary>
		/// Appends extended Ares &amp; Phobos warhead effects: DetonateOnAllMapObjects, MindControl.Permanent,
		/// custom RadType, LaunchSW, TransactMoney, RemoveMindControl, RemoveDisguise, GiveExperience,
		/// and multi-type AttachEffect.AttachTypes / RemoveTypes / RemoveGroups.
		/// </summary>
		static void AppendExtendedWarheadAresPhobosEffects(
			string weaponId,
			MprIniSection weaponSec,
			MprIniSection whSec,
			MprIniDocument mergedRules,
			List<MiniYamlNode> weaponChildNodes,
			int spreadWDist,
			string validRelationships,
			List<MiniYamlNode> extraWeaponNodes,
			HashSet<string> emittedWeaponKeys)
		{
			// 1. Ares MindControl.Permanent=yes (or warhead MindControl=yes)
			if (IsYes(whSec.GetValueOrDefault("MindControl.Permanent")) || IsYes(whSec.GetValueOrDefault("MindControl")))
			{
				var mcChildren = new List<MiniYamlNode>
				{
					new("Range", Math.Max(512, spreadWDist).ToString(CultureInfo.InvariantCulture))
				};
				if (!string.IsNullOrEmpty(validRelationships))
					mcChildren.Add(new MiniYamlNode("ValidRelationships", validRelationships));
				weaponChildNodes.Add(new MiniYamlNode("Warhead@ares_mc_perm", new MiniYaml("AresPermanentMindControl", mcChildren)));
			}

			// 2. Ares Custom Radiation (RadType / Radiation.Type + RadLevel)
			var radType = (whSec.GetValueOrDefault("RadType") ?? whSec.GetValueOrDefault("Radiation.Type") ?? weaponSec?.GetValueOrDefault("RadType"))?.Trim();
			var radLevel = ParseInt(weaponSec?.GetValueOrDefault("RadLevel") ?? whSec.GetValueOrDefault("RadLevel"), 0);
			if (!string.IsNullOrWhiteSpace(radType) && radLevel > 0)
			{
				var cellSpread = Math.Clamp((int)Math.Round(spreadWDist / 1024.0), 1, 16);
				weaponChildNodes.Add(new MiniYamlNode("Warhead@ares_rad", new MiniYaml("AresCreateRadiation", new List<MiniYamlNode>
				{
					new("RadType", radType.ToLowerInvariant()),
					new("RadLevel", Math.Clamp(radLevel, 1, 5000).ToString(CultureInfo.InvariantCulture)),
					new("CellSpread", cellSpread.ToString(CultureInfo.InvariantCulture))
				})));
			}

			// 3. Phobos LaunchSW
			var launchSwRaw = whSec.GetValueOrDefault("LaunchSW")?.Trim();
			if (!string.IsNullOrWhiteSpace(launchSwRaw) && !launchSwRaw.Equals("none", StringComparison.OrdinalIgnoreCase))
			{
				var swKeys = launchSwRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
					.Select(s => $"AresSW_{SanitizeKey(s)}")
					.ToList();
				if (swKeys.Count > 0)
				{
					var lswChildren = new List<MiniYamlNode>
					{
						new("SuperWeapons", string.Join(", ", swKeys))
					};
					if (IsYes(whSec.GetValueOrDefault("LaunchSW.RealLaunch")))
						lswChildren.Add(new MiniYamlNode("RealLaunch", "true"));
					if (IsYes(whSec.GetValueOrDefault("LaunchSW.IgnoreInhibitors")))
						lswChildren.Add(new MiniYamlNode("IgnoreInhibitors", "true"));

					weaponChildNodes.Add(new MiniYamlNode("Warhead@phobos_launchsw", new MiniYaml("PhobosLaunchSW", lswChildren)));
				}
			}

			// 4. Phobos TransactMoney
			var transactMoney = ParseInt(whSec.GetValueOrDefault("TransactMoney"), 0);
			if (transactMoney != 0)
			{
				var tmChildren = new List<MiniYamlNode>
				{
					new("Amount", Math.Clamp(transactMoney, -1_000_000, 1_000_000).ToString(CultureInfo.InvariantCulture))
				};
				if (IsNo(whSec.GetValueOrDefault("TransactMoney.Display")))
					tmChildren.Add(new MiniYamlNode("Display", "false"));
				if (IsYes(whSec.GetValueOrDefault("TransactMoney.Display.AtFirer")))
					tmChildren.Add(new MiniYamlNode("DisplayAtFirer", "true"));

				weaponChildNodes.Add(new MiniYamlNode("Warhead@phobos_money", new MiniYaml("PhobosTransactMoney", tmChildren)));
			}

			// 5. Phobos RemoveMindControl
			if (IsYes(whSec.GetValueOrDefault("RemoveMindControl")))
			{
				var rmcChildren = new List<MiniYamlNode>
				{
					new("Range", Math.Max(512, spreadWDist).ToString(CultureInfo.InvariantCulture))
				};
				if (!string.IsNullOrEmpty(validRelationships))
					rmcChildren.Add(new MiniYamlNode("ValidRelationships", validRelationships));
				weaponChildNodes.Add(new MiniYamlNode("Warhead@phobos_rmmc", new MiniYaml("PhobosRemoveMindControl", rmcChildren)));
			}

			// 6. Phobos RemoveDisguise
			if (IsYes(whSec.GetValueOrDefault("RemoveDisguise")))
			{
				var rdgChildren = new List<MiniYamlNode>
				{
					new("Range", Math.Max(512, spreadWDist).ToString(CultureInfo.InvariantCulture))
				};
				if (!string.IsNullOrEmpty(validRelationships))
					rdgChildren.Add(new MiniYamlNode("ValidRelationships", validRelationships));
				weaponChildNodes.Add(new MiniYamlNode("Warhead@phobos_rmdisguise", new MiniYaml("PhobosRemoveDisguise", rdgChildren)));
			}

			// 7. Phobos GiveExperience
			var giveXp = ParseInt(whSec.GetValueOrDefault("GiveExperience"), 0);
			var giveLevels = ParseInt(whSec.GetValueOrDefault("GiveLevels"), 0);
			if (giveXp > 0 || giveLevels > 0)
			{
				var gxChildren = new List<MiniYamlNode>
				{
					new("Range", Math.Max(512, spreadWDist).ToString(CultureInfo.InvariantCulture))
				};
				if (giveXp > 0)
					gxChildren.Add(new MiniYamlNode("Experience", Math.Clamp(giveXp, 1, 100_000).ToString(CultureInfo.InvariantCulture)));
				if (giveLevels > 0)
					gxChildren.Add(new MiniYamlNode("Levels", Math.Clamp(giveLevels, 1, 10).ToString(CultureInfo.InvariantCulture)));
				if (!string.IsNullOrEmpty(validRelationships))
					gxChildren.Add(new MiniYamlNode("ValidRelationships", validRelationships));
				weaponChildNodes.Add(new MiniYamlNode("Warhead@phobos_givexp", new MiniYaml("PhobosGiveExperience", gxChildren)));
			}

			// 8. Ares DetonateOnAllMapObjects=yes
			if (IsYes(whSec.GetValueOrDefault("DetonateOnAllMapObjects")))
			{
				var payloadId = $"AresDetAll_{SanitizeKey(weaponId)}_Payload";
				var detChildren = new List<MiniYamlNode>
				{
					new("PayloadWeapon", payloadId)
				};
				var affectHouses = MapAffectsHouse(whSec.GetValueOrDefault("DetonateOnAllMapObjects.AffectHouses"));
				if (!string.IsNullOrEmpty(affectHouses))
					detChildren.Add(new MiniYamlNode("ValidRelationships", affectHouses));
				else if (!string.IsNullOrEmpty(validRelationships))
					detChildren.Add(new MiniYamlNode("ValidRelationships", validRelationships));

				var affectTargets = MapAffectsTarget(whSec.GetValueOrDefault("DetonateOnAllMapObjects.AffectTargets"));
				if (!string.IsNullOrEmpty(affectTargets))
					detChildren.Add(new MiniYamlNode("ValidTargets", affectTargets));

				var affectTypes = whSec.GetValueOrDefault("DetonateOnAllMapObjects.AffectTypes")?.Trim();
				if (!string.IsNullOrEmpty(affectTypes))
					detChildren.Add(new MiniYamlNode("AffectTypes", NormalizeActorCsv(affectTypes)));

				var ignoreTypes = whSec.GetValueOrDefault("DetonateOnAllMapObjects.IgnoreTypes")?.Trim();
				if (!string.IsNullOrEmpty(ignoreTypes))
					detChildren.Add(new MiniYamlNode("IgnoreTypes", NormalizeActorCsv(ignoreTypes)));

				if (extraWeaponNodes != null && emittedWeaponKeys != null && emittedWeaponKeys.Add(payloadId))
				{
					var payloadChildren = new List<MiniYamlNode>
					{
						new("Range", "10c0"),
						new("Projectile", new MiniYaml("InstantHit", new List<MiniYamlNode> { new("Blockable", "false") }))
					};
					foreach (var existingWh in weaponChildNodes)
					{
						if (existingWh.Key.StartsWith("Warhead", StringComparison.OrdinalIgnoreCase)
							&& !existingWh.Key.Equals("Warhead@ares_detall", StringComparison.OrdinalIgnoreCase))
							payloadChildren.Add(existingWh);
					}
					extraWeaponNodes.Add(new MiniYamlNode(payloadId, new MiniYaml("", payloadChildren)));
				}

				weaponChildNodes.Add(new MiniYamlNode("Warhead@ares_detall", new MiniYaml("AresDetonateAll", detChildren)));
			}
		}

		/// <summary>
		/// Compiles Ares [RadiationTypes] sections into World AresRadiationTypeLayer traits and helper weapons.
		/// </summary>
		public static void EmitCustomRadiationWorldLayers(
			MprIniDocument mergedRules,
			List<MiniYamlNode> worldTraitNodes,
			List<MiniYamlNode> extraWeaponNodes,
			HashSet<string> emittedWeaponKeys)
		{
			var radTypesSec = mergedRules?.GetSectionOrNull("RadiationTypes");
			if (radTypesSec == null || radTypesSec.Entries.Count == 0)
				return;

			var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var entry in radTypesSec.Entries)
			{
				var radId = entry.Value?.Trim();
				if (string.IsNullOrWhiteSpace(radId) || !seen.Add(radId))
					continue;

				var sec = mergedRules.GetSectionOrNull(radId);
				if (sec == null)
					continue;

				var key = SanitizeKey(radId).ToLowerInvariant();
				var children = new List<MiniYamlNode>
				{
					new("Name", radId.ToLowerInvariant())
				};

				var color = sec.GetValueOrDefault("RadSiteColor");
				if (!string.IsNullOrWhiteSpace(color))
					children.Add(new MiniYamlNode("Color", NormalizeColorHex(color)));

				var maxLevel = ParseInt(sec.GetValueOrDefault("RadLevelMax"), 500);
				children.Add(new MiniYamlNode("MaxLevel", Math.Clamp(maxLevel, 10, 10000).ToString(CultureInfo.InvariantCulture)));

				var decayDelay = ParseInt(sec.GetValueOrDefault("RadLevelDelay"), 90);
				children.Add(new MiniYamlNode("DecayDelay", Math.Clamp(decayDelay, 1, 2000).ToString(CultureInfo.InvariantCulture)));

				var factor = ParseDouble(sec.GetValueOrDefault("RadLevelFactor"), 0.2);
				children.Add(new MiniYamlNode("LevelFactorPercent", Math.Clamp((int)Math.Round(factor * 100.0), 1, 1000).ToString(CultureInfo.InvariantCulture)));

				var appDelay = ParseInt(sec.GetValueOrDefault("RadApplicationDelay"), 16);
				children.Add(new MiniYamlNode("ApplicationDelay", Math.Clamp(appDelay, 1, 1000).ToString(CultureInfo.InvariantCulture)));

				var bldDelay = ParseInt(sec.GetValueOrDefault("RadApplicationDelay.Building"), 0);
				if (bldDelay > 0)
					children.Add(new MiniYamlNode("BuildingApplicationDelay", Math.Clamp(bldDelay, 1, 1000).ToString(CultureInfo.InvariantCulture)));

				if (IsYes(sec.GetValueOrDefault("RadHasOwner")) || IsYes(sec.GetValueOrDefault("RadHasInvoker")))
					children.Add(new MiniYamlNode("HasOwner", "true"));

				var siteWh = sec.GetValueOrDefault("RadSiteWarhead")?.Trim();
				if (!string.IsNullOrWhiteSpace(siteWh) && !siteWh.Equals("none", StringComparison.OrdinalIgnoreCase))
				{
					var synthWeaponId = $"AresRad_{key}_Weapon";
					children.Add(new MiniYamlNode("SiteWeapon", synthWeaponId));
					if (extraWeaponNodes != null && emittedWeaponKeys != null && emittedWeaponKeys.Add(synthWeaponId))
					{
						var whSec = mergedRules.GetSectionOrNull(siteWh);
						var dmgWhChildren = new List<MiniYamlNode>
						{
							new("Spread", "128"),
							new("Damage", Math.Clamp((int)Math.Round(factor * 100.0), 1, 5000).ToString(CultureInfo.InvariantCulture))
						};
						AppendVersusFromWarhead(whSec, dmgWhChildren);
						var dmgWhNode = new MiniYamlNode("Warhead@1Dam", new MiniYaml("SpreadDamage", dmgWhChildren));
						var wChildren = new List<MiniYamlNode>
						{
							new("Range", "10c0"),
							new("Projectile", new MiniYaml("InstantHit", new List<MiniYamlNode> { new("Blockable", "false") })),
							dmgWhNode
						};
						if (whSec != null)
							AppendWarheadAresPhobosEffects(synthWeaponId, null, whSec, mergedRules, wChildren, dmgWhNode, 128, null, null, null, extraWeaponNodes, emittedWeaponKeys);
						extraWeaponNodes.Add(new MiniYamlNode(synthWeaponId, new MiniYaml("", wChildren)));
					}
				}

				worldTraitNodes.Add(new MiniYamlNode($"AresRadiationTypeLayer@{key}", new MiniYaml("", children)));
			}
		}

		/// <summary>
		/// Appends Ares BuildLimitGroup.* and Factory.ExplicitOnly fields onto an actor's Buildable MiniYamlNode.
		/// </summary>
		public static void AppendBuildLimitGroupAndExplicitFactories(
			MprIniSection sec,
			List<MiniYamlNode> buildableChildren,
			HashSet<string> explicitOnlyFactories)
		{
			if (sec == null || buildableChildren == null)
				return;

			var groupTypesRaw = sec.GetValueOrDefault("BuildLimitGroup.Types")?.Trim();
			var groupNumsRaw = sec.GetValueOrDefault("BuildLimitGroup.Nums")?.Trim();
			if (!string.IsNullOrWhiteSpace(groupTypesRaw) && !string.IsNullOrWhiteSpace(groupNumsRaw))
			{
				var normTypes = NormalizeActorCsv(groupTypesRaw);
				if (!string.IsNullOrEmpty(normTypes))
				{
					SetOrReplaceChild(buildableChildren, "BuildLimitGroupTypes", normTypes);
					SetOrReplaceChild(buildableChildren, "BuildLimitGroupLimits", groupNumsRaw);

					var factor = ParseInt(sec.GetValueOrDefault("BuildLimitGroup.Factor"), 1);
					if (factor > 1)
						SetOrReplaceChild(buildableChildren, "BuildLimitGroupFactor", Math.Clamp(factor, 1, 100).ToString(CultureInfo.InvariantCulture));
					if (IsYes(sec.GetValueOrDefault("BuildLimitGroup.ContentIfAnyMatch")))
						SetOrReplaceChild(buildableChildren, "BuildLimitGroupContentIfAnyMatch", "true");
					if (IsNo(sec.GetValueOrDefault("BuildLimitGroup.NotBuildableIfQueueMatch")))
						SetOrReplaceChild(buildableChildren, "BuildLimitGroupNotBuildableIfQueueMatch", "false");
				}
			}

			if (explicitOnlyFactories != null && explicitOnlyFactories.Count > 0)
			{
				var rawPrereqs = sec.GetValueOrDefault("PrerequisiteOverride") ?? sec.GetValueOrDefault("Prerequisite");
				if (!string.IsNullOrWhiteSpace(rawPrereqs))
				{
					var matchedFactories = new List<string>();
					foreach (var tok in rawPrereqs.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
					{
						var norm = MprMapMapper.NormalizeActorAlias(tok).ToLowerInvariant();
						if (explicitOnlyFactories.Contains(norm) && !matchedFactories.Contains(norm, StringComparer.OrdinalIgnoreCase))
							matchedFactories.Add(norm);
					}

					if (matchedFactories.Count > 0)
						SetOrReplaceChild(buildableChildren, "ExplicitFactories", string.Join(", ", matchedFactories));
				}
			}
		}

		/// <summary>
		/// Compiles Ares PowersUpBuilding + PowersUpToLevel upgrade relationships into Plug + Pluggable traits
		/// with conditional Power, ProvidesPrerequisite (including GenericPrerequisites), SuperWeapons, Armament,
		/// and ProvidesRadar grants on host structures.
		/// </summary>
		public static void EmitBuildingUpgrades(
			MprIniDocument mergedRules,
			List<MiniYamlNode> actorNodes,
			IReadOnlyList<string> buildingTypes,
			Dictionary<string, List<string>> genericPrerequisiteProviders = null,
			RA2CsfStringTable strings = null,
			List<MiniYamlNode> extraWeaponNodes = null,
			HashSet<string> emittedWeaponKeys = null,
			IReadOnlyFileSystem fs = null,
			List<MiniYamlNode> extraSequenceNodes = null,
			HashSet<string> emittedSwIconKeys = null,
			RA2ArtIniIndex artIndex = null,
			RA2SoundIniIndex soundIndex = null)
		{
			if (mergedRules == null || actorNodes == null || buildingTypes == null)
				return;

			var actorByKey = new Dictionary<string, MiniYamlNode>(StringComparer.OrdinalIgnoreCase);
			foreach (var an in actorNodes)
				actorByKey[an.Key] = an;

			MiniYamlNode GetOrAddActorNode(string id)
			{
				if (!actorByKey.TryGetValue(id, out var node))
				{
					node = new MiniYamlNode(id, new MiniYaml("", new List<MiniYamlNode>()));
					actorNodes.Add(node);
					actorByKey[id] = node;
				}
				return node;
			}

			var hostSlotIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

			foreach (var rawId in buildingTypes)
			{
				var upgSec = mergedRules.GetSectionOrNull(rawId);
				if (upgSec == null)
					continue;

				var hostsRaw = upgSec.GetValueOrDefault("PowersUpBuilding")?.Trim();
				if (string.IsNullOrWhiteSpace(hostsRaw) || hostsRaw.Equals("none", StringComparison.OrdinalIgnoreCase))
					continue;

				var upgId = MprMapMapper.NormalizeActorAlias(rawId).ToLowerInvariant();
				var rawLvl = ParseInt(upgSec.GetValueOrDefault("PowersUpToLevel"), 1);
				var upgLevel = rawLvl <= 0 ? 1 : Math.Clamp(rawLvl, 1, 5);
				var upgPower = ParseInt(upgSec.GetValueOrDefault("Power"), 0);
				var upgPrimary = upgSec.GetValueOrDefault("Primary")?.Trim();
				var hasRadar = IsYes(upgSec.GetValueOrDefault("Radar"));

				// Upgrade actor: 1x1 Building + Plug
				var upgNode = GetOrAddActorNode(upgId);
				ReplaceOrAddTrait(upgNode.Value.Nodes, new MiniYamlNode("Building", new MiniYaml("", new List<MiniYamlNode>
				{
					new("Dimensions", "1,1"),
					new("Footprint", "x")
				})));
				ReplaceOrAddTrait(upgNode.Value.Nodes, new MiniYamlNode("Plug", new MiniYaml("", new List<MiniYamlNode>
				{
					new("Type", upgId)
				})));

				foreach (var rawHost in hostsRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
				{
					var hostId = MprMapMapper.NormalizeActorAlias(rawHost).ToLowerInvariant();
					if (string.IsNullOrEmpty(hostId))
						continue;

					var hostSec = mergedRules.GetSectionOrNull(rawHost);
					var maxUpgrades = Math.Clamp(ParseInt(hostSec?.GetValueOrDefault("Upgrades"), 3), 1, 5);
					var hostNode = GetOrAddActorNode(hostId);

					hostSlotIndex.TryGetValue(hostId, out var slotIdx);
					var slotsToAdd = Math.Min(upgLevel, maxUpgrades);
					for (var lv = 1; lv <= slotsToAdd; lv++)
					{
						var cond = $"plug_{upgId}_{lv}";
						var plugKey = $"Pluggable@{upgId}_{lv}";
						var reqExpr = lv > 1 ? $"plug_{upgId}_{lv - 1} && !{cond}" : $"!{cond}";
						var plugChildren = new List<MiniYamlNode>
						{
							new("Conditions", new MiniYaml("", new List<MiniYamlNode>
							{
								new(upgId, cond)
							})),
							new("Requirements", new MiniYaml("", new List<MiniYamlNode>
							{
								new(upgId, reqExpr)
							}))
						};

						ReplaceOrAddTrait(hostNode.Value.Nodes, new MiniYamlNode(plugKey, new MiniYaml("", plugChildren)));

						ReplaceOrAddTrait(hostNode.Value.Nodes, new MiniYamlNode($"ProvidesPrerequisite@upg_{upgId}_{lv}", new MiniYaml("", new List<MiniYamlNode>
						{
							new("Prerequisite", upgId),
							new("RequiresCondition", cond)
						})));

						// Forward any [GenericPrerequisites] provided by this plug (e.g. ANYPLUG, TWOPLUG, FOETECH) onto the host!
						if (lv == 1 && genericPrerequisiteProviders != null
							&& genericPrerequisiteProviders.TryGetValue(upgId, out var genTokens))
						{
							foreach (var gt in genTokens)
							{
								ReplaceOrAddTrait(hostNode.Value.Nodes, new MiniYamlNode($"ProvidesPrerequisite@upg_{upgId}_{gt.Replace('.', '_')}", new MiniYaml("", new List<MiniYamlNode>
								{
									new("Prerequisite", gt),
									new("RequiresCondition", cond)
								})));
							}
						}

						// Forward SuperWeapon / SuperWeapon2 declared on the plug (e.g. YAGVLT, YAPVLT, YACVLT, FACYBR_B, FACLDP_B, FANANO_B, GAAIRC_D, FABARR_B)
						// onto the host building gated by RequiresCondition: <cond>!
						if (lv == 1)
						{
							foreach (var swKey in new[] { "SuperWeapon", "SuperWeapon2" })
							{
								var swId = upgSec.GetValueOrDefault(swKey)?.Trim();
								if (string.IsNullOrWhiteSpace(swId) || swId.Equals("none", StringComparison.OrdinalIgnoreCase))
									continue;

								var swNode = TryBuildAresSuperweaponNode(swId, mergedRules, strings, extraWeaponNodes, emittedWeaponKeys, fs, extraSequenceNodes, emittedSwIconKeys, artIndex, upgPrimary, soundIndex);
								if (swNode != null)
								{
									SetOrReplaceChild(swNode.Value.Nodes, "RequiresCondition", cond);
									ReplaceOrAddTrait(hostNode.Value.Nodes, swNode);
								}
							}
						}

						if (upgPower != 0)
						{
							ReplaceOrAddTrait(hostNode.Value.Nodes, new MiniYamlNode($"Power@upg_{upgId}_{lv}", new MiniYaml("", new List<MiniYamlNode>
							{
								new("Amount", upgPower.ToString(CultureInfo.InvariantCulture)),
								new("RequiresCondition", cond)
							})));
						}

						if (lv == 1 && hasRadar)
						{
							ReplaceOrAddTrait(hostNode.Value.Nodes, new MiniYamlNode($"ProvidesRadar@upg_{upgId}", new MiniYaml("", new List<MiniYamlNode>
							{
								new("RequiresCondition", cond)
							})));
						}

						if (lv == 1 && !string.IsNullOrWhiteSpace(upgPrimary) && !upgPrimary.Equals("none", StringComparison.OrdinalIgnoreCase))
						{
							ReplaceOrAddTrait(hostNode.Value.Nodes, new MiniYamlNode($"Armament@upg_{upgId}", new MiniYaml("", new List<MiniYamlNode>
							{
								new("Weapon", upgPrimary),
								new("RequiresCondition", cond)
							})));
						}

						slotIdx++;
					}

					hostSlotIndex[hostId] = slotIdx;
				}
			}
		}

		static void AppendVersusFromWarhead(MprIniSection whSec, List<MiniYamlNode> whChildren)
		{
			var versesRaw = whSec?.GetValueOrDefault("Verses");
			if (string.IsNullOrWhiteSpace(versesRaw))
				return;

			var tokens = versesRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			var versusNodes = new List<MiniYamlNode>();
			for (var i = 0; i < Math.Min(tokens.Length, ArmorOrder.Length); i++)
			{
				var pctStr = tokens[i].TrimEnd('%');
				if (int.TryParse(pctStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pct))
					versusNodes.Add(new MiniYamlNode(ArmorOrder[i], Math.Clamp(pct, 0, 1000).ToString(CultureInfo.InvariantCulture)));
			}

			if (versusNodes.Count > 0)
				whChildren.Add(new MiniYamlNode("Versus", new MiniYaml("", versusNodes)));
		}

		static string NormalizeActorCsv(string csv)
		{
			if (string.IsNullOrWhiteSpace(csv))
				return "";

			return string.Join(", ", csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				.Select(t => MprMapMapper.NormalizeActorAlias(t).ToLowerInvariant())
				.Distinct(StringComparer.OrdinalIgnoreCase));
		}

		static string ParseDiscardOnFlags(string raw)
		{
			if (string.IsNullOrWhiteSpace(raw))
				return null;

			var flags = new List<string>();
			foreach (var tok in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
			{
				var mapped = tok.ToLowerInvariant() switch
				{
					"entry" => nameof(AttachEffectDiscardOn.Entry),
					"move" => nameof(AttachEffectDiscardOn.Move),
					"stationary" => nameof(AttachEffectDiscardOn.Stationary),
					"firing" or "fire" => nameof(AttachEffectDiscardOn.Firing),
					"damaged" or "damage" => nameof(AttachEffectDiscardOn.Damaged),
					_ => null
				};
				if (mapped != null && !flags.Contains(mapped))
					flags.Add(mapped);
			}

			return flags.Count > 0 ? string.Join(", ", flags) : null;
		}
	}
}
