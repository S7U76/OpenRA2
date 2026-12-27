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
	/// <summary>
	/// Translates Ares &amp; Phobos INI extensions (SW.*, Shield.*, EMP.*, AttachEffect.*, Interceptor,
	/// Crit.*, KillDriver, Abductor, Hijacker, ReverseEngineersVictims, ConvertsTo, FactoryPlant,
	/// RadarJamRadius, InhibitorRange, DigitalDisplay, LaserTrail) into native OpenRA2 MiniYaml traits &amp; warheads.
	/// </summary>
	public static partial class RA2AresPhobosCompiler
	{
		static readonly string[] ReceiverTemplates =
		{
			"^Building", "^Infantry", "^Vehicle", "^Ship", "^Aircraft", "^Plane"
		};

		public static void EmitBaseReceiverTemplates(List<MiniYamlNode> actorNodes)
		{
			foreach (var tpl in ReceiverTemplates)
			{
				var existing = actorNodes.FirstOrDefault(n => n.Key.Equals(tpl, StringComparison.OrdinalIgnoreCase));
				if (existing == null)
				{
					existing = new MiniYamlNode(tpl, new MiniYaml("", new List<MiniYamlNode>()));
					actorNodes.Add(existing);
				}

				if (!existing.Value.Nodes.Any(n => n.Key.Equals("AresEmpDisable", StringComparison.OrdinalIgnoreCase)))
					existing.Value.Nodes.Add(new MiniYamlNode("AresEmpDisable", ""));

				if (!existing.Value.Nodes.Any(n => n.Key.Equals("RA2AttachEffectManager", StringComparison.OrdinalIgnoreCase)))
					existing.Value.Nodes.Add(new MiniYamlNode("RA2AttachEffectManager", ""));
			}
		}

		/// <summary>
		/// Appends all Ares &amp; Phobos traits declared on an actor INI section (works for both Synthesized and Overlay actors).
		/// Returns the number of Ares/Phobos traits synthesized.
		/// </summary>
		public static int AppendActorAresPhobosTraits(
			string actorId,
			MprIniSection sec,
			MprIniDocument mergedRules,
			RA2CsfStringTable strings,
			List<MiniYamlNode> targetTraitNodes,
			List<MiniYamlNode> extraWeaponNodes,
			HashSet<string> emittedWeaponKeys,
			IReadOnlyFileSystem fs = null,
			List<MiniYamlNode> extraSequenceNodes = null,
			HashSet<string> emittedSwIconKeys = null,
			RA2ArtIniIndex artIndex = null,
			RA2SoundIniIndex soundIndex = null,
			HashSet<string> spawnedChildActors = null,
			bool isKnownBaseOverlay = false,
			HashSet<string> baseActorsWithFreeActor = null)
		{
			var count = 0;

			var shieldNode = TryBuildPhobosShieldNode(sec, mergedRules);
			if (shieldNode != null)
			{
				ReplaceOrAddTrait(targetTraitNodes, shieldNode);
				count++;
			}

			if (IsYes(sec.GetValueOrDefault("ImmuneToEMP")) || ParseInt(sec.GetValueOrDefault("EMP.Threshold"), 0) > 0)
			{
				var empChildren = new List<MiniYamlNode>();
				if (IsYes(sec.GetValueOrDefault("ImmuneToEMP")))
					empChildren.Add(new MiniYamlNode("ImmuneToEMP", "true"));
				var threshold = ParseInt(sec.GetValueOrDefault("EMP.Threshold"), 0);
				if (threshold > 0)
					empChildren.Add(new MiniYamlNode("Threshold", threshold.ToString(CultureInfo.InvariantCulture)));
				ReplaceOrAddTrait(targetTraitNodes, new MiniYamlNode("AresEmpDisable", new MiniYaml("", empChildren)));
				count++;
			}

			var passiveAe = TryBuildPassiveAttachEffectNode(sec, mergedRules);
			if (passiveAe != null)
			{
				ReplaceOrAddTrait(targetTraitNodes, passiveAe);
				count++;
			}

			if (IsYes(sec.GetValueOrDefault("Interceptor")))
			{
				var guardRange = Math.Clamp(ParseDouble(sec.GetValueOrDefault("Interceptor.GuardRange"), 8.0), 1.0, 40.0);
				var minRange = Math.Clamp(ParseDouble(sec.GetValueOrDefault("Interceptor.MinimumGuardRange"), 0.0), 0.0, 20.0);
				var reload = Math.Clamp(ParseInt(sec.GetValueOrDefault("Interceptor.ReloadDelay"), 15), 1, 500);
				var chance = Math.Clamp(ParseInt(sec.GetValueOrDefault("Interceptor.Chance"), 100), 1, 100);
				var intChildren = new List<MiniYamlNode>
				{
					new("GuardRange", CellsToWDistString(guardRange)),
					new("MinimumGuardRange", CellsToWDistString(minRange)),
					new("ReloadDelay", reload.ToString(CultureInfo.InvariantCulture)),
					new("InterceptChance", chance.ToString(CultureInfo.InvariantCulture))
				};
				ReplaceOrAddTrait(targetTraitNodes, new MiniYamlNode("PhobosInterceptor", new MiniYaml("", intChildren)));
				count++;
			}

			if (IsYes(sec.GetValueOrDefault("FactoryPlant")))
			{
				var fpChildren = new List<MiniYamlNode>
				{
					new("CostMultiplier", ParseMultiplierToPercent(sec.GetValueOrDefault("FactoryPlant.Cost"), 100)),
					new("BuildTimeMultiplier", ParseMultiplierToPercent(sec.GetValueOrDefault("FactoryPlant.BuildTime"), 100)),
					new("InfantryCostMultiplier", ParseMultiplierToPercent(sec.GetValueOrDefault("FactoryPlant.InfantryCost"), 100)),
					new("UnitsCostMultiplier", ParseMultiplierToPercent(sec.GetValueOrDefault("FactoryPlant.UnitsCost"), 100)),
					new("BuildingsCostMultiplier", ParseMultiplierToPercent(sec.GetValueOrDefault("FactoryPlant.BuildingsCost"), 100)),
					new("AircraftCostMultiplier", ParseMultiplierToPercent(sec.GetValueOrDefault("FactoryPlant.AircraftCost"), 100)),
					new("InfantryTimeMultiplier", ParseMultiplierToPercent(sec.GetValueOrDefault("FactoryPlant.InfantryTime"), 100)),
					new("UnitsTimeMultiplier", ParseMultiplierToPercent(sec.GetValueOrDefault("FactoryPlant.UnitsTime"), 100)),
					new("BuildingsTimeMultiplier", ParseMultiplierToPercent(sec.GetValueOrDefault("FactoryPlant.BuildingsTime"), 100)),
					new("AircraftTimeMultiplier", ParseMultiplierToPercent(sec.GetValueOrDefault("FactoryPlant.AircraftTime"), 100))
				};
				ReplaceOrAddTrait(targetTraitNodes, new MiniYamlNode("AresFactoryPlant", new MiniYaml("", fpChildren)));
				count++;
			}

			var jamRadius = ParseDouble(sec.GetValueOrDefault("RadarJamRadius"), 0.0);
			if (jamRadius > 0.0)
			{
				ReplaceOrAddTrait(targetTraitNodes, new MiniYamlNode("AresRadarJammer", new MiniYaml("", new List<MiniYamlNode>
				{
					new("Radius", CellsToWDistString(Math.Clamp(jamRadius, 1.0, 64.0)))
				})));
				count++;
			}

			var inhibRange = ParseDouble(sec.GetValueOrDefault("InhibitorRange"), 0.0);
			if (inhibRange > 0.0)
			{
				ReplaceOrAddTrait(targetTraitNodes, new MiniYamlNode("AresInhibitor", new MiniYaml("", new List<MiniYamlNode>
				{
					new("Range", CellsToWDistString(Math.Clamp(inhibRange, 1.0, 64.0)))
				})));
				count++;
			}

			if (IsYes(sec.GetValueOrDefault("ReverseEngineersVictims")))
			{
				ReplaceOrAddTrait(targetTraitNodes, new MiniYamlNode("AresReverseEngineer", ""));
				count++;
			}

			var convWater = sec.GetValueOrDefault("Convert.Water")?.Trim();
			var convLand = sec.GetValueOrDefault("Convert.Land")?.Trim();
			var convDmg = (sec.GetValueOrDefault("Convert.Damage") ?? sec.GetValueOrDefault("ConvertsTo"))?.Trim();
			var convDeploy = sec.GetValueOrDefault("Convert.Deploy")?.Trim();
			var convScript = sec.GetValueOrDefault("Convert.Script")?.Trim();
			if (string.IsNullOrEmpty(convDeploy) && IsYes(sec.GetValueOrDefault("DeployToConvert")))
				convDeploy = sec.GetValueOrDefault("DeploysInto")?.Trim();

			if (!string.IsNullOrEmpty(convWater) || !string.IsNullOrEmpty(convLand)
				|| !string.IsNullOrEmpty(convDmg) || !string.IsNullOrEmpty(convDeploy)
				|| !string.IsNullOrEmpty(convScript))
			{
				var convChildren = new List<MiniYamlNode>();
				if (!string.IsNullOrEmpty(convWater))
					convChildren.Add(new MiniYamlNode("ConvertWater", MprMapMapper.NormalizeActorAlias(convWater).ToLowerInvariant()));
				if (!string.IsNullOrEmpty(convLand))
					convChildren.Add(new MiniYamlNode("ConvertLand", MprMapMapper.NormalizeActorAlias(convLand).ToLowerInvariant()));
				if (!string.IsNullOrEmpty(convDmg))
				{
					convChildren.Add(new MiniYamlNode("ConvertOnDamage", MprMapMapper.NormalizeActorAlias(convDmg).ToLowerInvariant()));
					var thresh = Math.Clamp(ParseInt(sec.GetValueOrDefault("Convert.DamageThreshold"), 50), 1, 99);
					convChildren.Add(new MiniYamlNode("DamageThresholdPercent", thresh.ToString(CultureInfo.InvariantCulture)));
				}

				if (!string.IsNullOrEmpty(convDeploy))
					convChildren.Add(new MiniYamlNode("ConvertOnDeploy", MprMapMapper.NormalizeActorAlias(convDeploy).ToLowerInvariant()));
				if (!string.IsNullOrEmpty(convScript))
					convChildren.Add(new MiniYamlNode("ConvertOnScript", MprMapMapper.NormalizeActorAlias(convScript).ToLowerInvariant()));
				if (soundIndex != null)
				{
					var deploySnd = soundIndex.ResolveFirstExistingWav(fs, sec.GetValueOrDefault("Convert.Deploy.Sound"), sec.GetValueOrDefault("DeploySound"));
					if (!string.IsNullOrEmpty(deploySnd))
						convChildren.Add(new MiniYamlNode("DeploySound", deploySnd));
				}

				ReplaceOrAddTrait(targetTraitNodes, new MiniYamlNode("AresConvertsTo", new MiniYaml("", convChildren)));
				count++;
			}

			if (IsYes(sec.GetValueOrDefault("DigitalDisplay")) || IsYes(sec.GetValueOrDefault("DigitalDisplay.Enabled")))
			{
				ReplaceOrAddTrait(targetTraitNodes, new MiniYamlNode("PhobosDigitalDisplay", ""));
				count++;
			}

			var laserTrailNode = TryBuildLaserTrailNode(sec, mergedRules);
			if (laserTrailNode != null)
			{
				ReplaceOrAddTrait(targetTraitNodes, laserTrailNode);
				count++;
			}

			var actorPrimaryWeapon = sec.GetValueOrDefault("Primary")?.Trim();
			foreach (var swKey in new[] { "SuperWeapon", "SuperWeapon2" })
			{
				var swId = sec.GetValueOrDefault(swKey)?.Trim();
				if (string.IsNullOrWhiteSpace(swId) || swId.Equals("none", StringComparison.OrdinalIgnoreCase))
					continue;

				var swNode = TryBuildAresSuperweaponNode(swId, mergedRules, strings, extraWeaponNodes, emittedWeaponKeys, fs, extraSequenceNodes, emittedSwIconKeys, artIndex, actorPrimaryWeapon, soundIndex);
				if (swNode != null)
				{
					ReplaceOrAddTrait(targetTraitNodes, swNode);
					count++;
				}
			}

			count += AppendExtendedActorAresPhobosTraits(actorId, sec, mergedRules, targetTraitNodes, fs, artIndex, spawnedChildActors, isKnownBaseOverlay, baseActorsWithFreeActor);

			return count;
		}

		/// <summary>
		/// Appends Ares &amp; Phobos warhead traits (Crit.*, AffectsAllies/Enemies/Owner, Shield.Penetrate/Break/ModifyStrength,
		/// EMP.Duration/Cap, AttachEffect.*, KillDriver, Abductor, Hijacker) onto a synthesized weapon node.
		/// </summary>
		public static void AppendWarheadAresPhobosEffects(
			string weaponId,
			MprIniSection weaponSec,
			MprIniSection whSec,
			MprIniDocument mergedRules,
			List<MiniYamlNode> weaponChildNodes,
			MiniYamlNode primaryDamageWarheadNode,
			int spreadWDist,
			IReadOnlyFileSystem fs = null,
			RA2ArtIniIndex artIndex = null,
			RA2SoundIniIndex soundIndex = null,
			List<MiniYamlNode> extraWeaponNodes = null,
			HashSet<string> emittedWeaponKeys = null)
		{
			if (whSec == null)
				return;

			var animListRaw = whSec.GetValueOrDefault("AnimList");
			if (!string.IsNullOrWhiteSpace(animListRaw) && !weaponChildNodes.Any(n => n.Key.Equals("Warhead@2Eff", StringComparison.OrdinalIgnoreCase)))
			{
				foreach (var candidate in animListRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
				{
					if (candidate.Equals("none", StringComparison.OrdinalIgnoreCase)
						|| candidate.Equals("dummyanim", StringComparison.OrdinalIgnoreCase))
						continue;

					if (fs != null && artIndex != null && !artIndex.HasValidAnimSprite(fs, candidate))
						continue;

					var effChildren = new List<MiniYamlNode>
					{
						new("Image", candidate.ToLowerInvariant()),
						new("Explosions", "idle"),
						new("ValidTargets", "Ground, Water, Air")
					};

					if (fs != null && artIndex != null && artIndex.TryResolveCustomPalette(fs, candidate, out var palId, out _))
						effChildren.Add(new MiniYamlNode("ExplosionPalette", palId));

					if (soundIndex != null && artIndex != null && artIndex.TryGet(candidate, out var candArt))
					{
						var effWav = soundIndex.ResolveExistingWavList(fs, candArt.Report, candArt.StartSound);
						if (!string.IsNullOrEmpty(effWav))
							effChildren.Add(new MiniYamlNode("ImpactSounds", effWav));
					}

					weaponChildNodes.Add(new MiniYamlNode("Warhead@2Eff", new MiniYaml("CreateEffect", effChildren)));
					break;
				}
			}

			var validRelationships = BuildValidRelationships(whSec);
			if (!string.IsNullOrEmpty(validRelationships) && primaryDamageWarheadNode != null)
				SetOrReplaceChild(primaryDamageWarheadNode.Value.Nodes, "ValidRelationships", validRelationships);

			if (IsYes(whSec.GetValueOrDefault("Shield.Penetrate")) && primaryDamageWarheadNode != null)
				AppendCommaSeparatedChild(primaryDamageWarheadNode.Value.Nodes, "DamageTypes", "ShieldPenetrate");

			var critChance = ParsePercentOrFraction(whSec.GetValueOrDefault("Crit.Chance"), 0);
			if (critChance > 0 && primaryDamageWarheadNode != null)
			{
				primaryDamageWarheadNode.Value.Value = "PhobosCritDamage";
				SetOrReplaceChild(primaryDamageWarheadNode.Value.Nodes, "CritChance", Math.Clamp(critChance, 1, 100).ToString(CultureInfo.InvariantCulture));
				var critExtra = ParseInt(whSec.GetValueOrDefault("Crit.ExtraDamage"), 0);
				if (critExtra > 0)
					SetOrReplaceChild(primaryDamageWarheadNode.Value.Nodes, "CritExtraDamage", critExtra.ToString(CultureInfo.InvariantCulture));
				var critWh = whSec.GetValueOrDefault("Crit.Warhead")?.Trim();
				if (!string.IsNullOrEmpty(critWh) && !critWh.Equals("none", StringComparison.OrdinalIgnoreCase))
				{
					var critWeaponId = $"PhobosCrit_{SanitizeKey(critWh)}_Weapon";
					SetOrReplaceChild(primaryDamageWarheadNode.Value.Nodes, "CritWeapon", critWeaponId);
					if (extraWeaponNodes != null && emittedWeaponKeys != null && emittedWeaponKeys.Add(critWeaponId))
					{
						var critWhSec = mergedRules?.GetSectionOrNull(critWh);
						var cwDmgChildren = new List<MiniYamlNode>
						{
							new("Spread", Math.Max(128, spreadWDist).ToString(CultureInfo.InvariantCulture)),
							new("Damage", Math.Max(1, critExtra > 0 ? critExtra : 50).ToString(CultureInfo.InvariantCulture))
						};
						AppendVersusFromWarhead(critWhSec, cwDmgChildren);
						var cwDmgNode = new MiniYamlNode("Warhead@1Dam", new MiniYaml("SpreadDamage", cwDmgChildren));
						var cwChildren = new List<MiniYamlNode>
						{
							new("Range", "10c0"),
							new("Projectile", new MiniYaml("InstantHit", new List<MiniYamlNode> { new("Blockable", "false") })),
							cwDmgNode
						};
						if (critWhSec != null && !critWh.Equals(whSec.Name, StringComparison.OrdinalIgnoreCase))
							AppendWarheadAresPhobosEffects(critWeaponId, null, critWhSec, mergedRules, cwChildren, cwDmgNode, Math.Max(128, spreadWDist), fs, artIndex, soundIndex, extraWeaponNodes, emittedWeaponKeys);
						extraWeaponNodes.Add(new MiniYamlNode(critWeaponId, new MiniYaml("", cwChildren)));
					}
				}
			}

			var shieldBreak = IsYes(whSec.GetValueOrDefault("Shield.Break"));
			var shieldMod = ParseInt(whSec.GetValueOrDefault("Shield.ModifyStrength"), 0);
			var shieldRespawn = ParseInt(whSec.GetValueOrDefault("Shield.Respawn.Duration"), 0);
			if (shieldBreak || shieldMod != 0)
			{
				var shChildren = new List<MiniYamlNode>
				{
					new("Range", spreadWDist.ToString(CultureInfo.InvariantCulture))
				};
				if (shieldBreak)
					shChildren.Add(new MiniYamlNode("Break", "true"));
				if (shieldMod != 0)
					shChildren.Add(new MiniYamlNode("ModifyStrength", shieldMod.ToString(CultureInfo.InvariantCulture)));
				if (shieldRespawn > 0)
					shChildren.Add(new MiniYamlNode("RespawnDuration", shieldRespawn.ToString(CultureInfo.InvariantCulture)));
				if (!string.IsNullOrEmpty(validRelationships))
					shChildren.Add(new MiniYamlNode("ValidRelationships", validRelationships));

				weaponChildNodes.Add(new MiniYamlNode("Warhead@phobos_shield", new MiniYaml("PhobosShield", shChildren)));
			}

			var empDuration = ParseInt(whSec.GetValueOrDefault("EMP.Duration"), 0);
			if (empDuration != 0)
			{
				var empCap = ParseInt(whSec.GetValueOrDefault("EMP.Cap"), 0);
				var empChildren = new List<MiniYamlNode>
				{
					new("Duration", empDuration.ToString(CultureInfo.InvariantCulture)),
					new("Range", Math.Max(512, spreadWDist).ToString(CultureInfo.InvariantCulture))
				};
				if (empCap > 0)
					empChildren.Add(new MiniYamlNode("Cap", empCap.ToString(CultureInfo.InvariantCulture)));
				if (!string.IsNullOrEmpty(validRelationships))
					empChildren.Add(new MiniYamlNode("ValidRelationships", validRelationships));

				weaponChildNodes.Add(new MiniYamlNode("Warhead@ares_emp", new MiniYaml("AresEmp", empChildren)));
			}

			var aeWarheadNodes = BuildAttachEffectWarheadNodes(weaponId, whSec, mergedRules, spreadWDist, validRelationships);
			foreach (var aeNode in aeWarheadNodes)
				weaponChildNodes.Add(aeNode);

			if (IsYes(whSec.GetValueOrDefault("KillDriver")))
			{
				var kdChildren = new List<MiniYamlNode>
				{
					new("Range", Math.Max(512, spreadWDist).ToString(CultureInfo.InvariantCulture))
				};
				if (!string.IsNullOrEmpty(validRelationships))
					kdChildren.Add(new MiniYamlNode("ValidRelationships", validRelationships));
				weaponChildNodes.Add(new MiniYamlNode("Warhead@ares_killdriver", new MiniYaml("AresKillDriver", kdChildren)));
			}

			if (IsYes(whSec.GetValueOrDefault("Abductor")))
			{
				var abChildren = new List<MiniYamlNode>
				{
					new("Range", Math.Max(512, spreadWDist).ToString(CultureInfo.InvariantCulture))
				};
				if (!string.IsNullOrEmpty(validRelationships))
					abChildren.Add(new MiniYamlNode("ValidRelationships", validRelationships));
				weaponChildNodes.Add(new MiniYamlNode("Warhead@ares_abductor", new MiniYaml("AresAbductor", abChildren)));
			}

			if (IsYes(whSec.GetValueOrDefault("Hijacker")) || IsYes(weaponSec?.GetValueOrDefault("Hijacker")))
			{
				var hjChildren = new List<MiniYamlNode>
				{
					new("Range", Math.Max(512, spreadWDist).ToString(CultureInfo.InvariantCulture))
				};
				if (!string.IsNullOrEmpty(validRelationships))
					hjChildren.Add(new MiniYamlNode("ValidRelationships", validRelationships));
				weaponChildNodes.Add(new MiniYamlNode("Warhead@ares_hijacker", new MiniYaml("AresHijacker", hjChildren)));
			}

			AppendExtendedWarheadAresPhobosEffects(weaponId, weaponSec, whSec, mergedRules, weaponChildNodes, spreadWDist, validRelationships, extraWeaponNodes, emittedWeaponKeys);
		}

		static MiniYamlNode TryBuildPhobosShieldNode(MprIniSection actorSec, MprIniDocument mergedRules)
		{
			var shieldTypeName = actorSec.GetValueOrDefault("ShieldType")?.Trim();
			var typeSec = !string.IsNullOrEmpty(shieldTypeName) && !shieldTypeName.Equals("none", StringComparison.OrdinalIgnoreCase)
				? mergedRules?.GetSectionOrNull(shieldTypeName)
				: null;

			string Get(string prefixedKey, string bareKey = null)
			{
				var v = actorSec.GetValueOrDefault(prefixedKey);
				if (!string.IsNullOrWhiteSpace(v))
					return v.Trim();
				if (typeSec != null)
				{
					v = typeSec.GetValueOrDefault(bareKey ?? prefixedKey) ?? typeSec.GetValueOrDefault(prefixedKey);
					if (!string.IsNullOrWhiteSpace(v))
						return v.Trim();
				}

				return null;
			}

			var strength = ParseInt(Get("Shield.Strength", "Strength"), 0);
			if (strength <= 0)
				return null;

			var children = new List<MiniYamlNode>
			{
				new("Strength", Math.Clamp(strength, 1, 1_000_000).ToString(CultureInfo.InvariantCulture))
			};

			var initStr = ParseInt(Get("Shield.InitialStrength", "InitialStrength"), 0);
			if (initStr > 0)
				children.Add(new MiniYamlNode("InitialStrength", initStr.ToString(CultureInfo.InvariantCulture)));

			var armor = Get("Shield.Armor", "Armor");
			if (!string.IsNullOrEmpty(armor))
				children.Add(new MiniYamlNode("Armor", armor));

			var respawn = ParseInt(Get("Shield.Respawn", "Respawn"), 0);
			if (respawn > 0)
				children.Add(new MiniYamlNode("Respawn", respawn.ToString(CultureInfo.InvariantCulture)));

			var respawnRate = ParseInt(Get("Shield.Respawn.Rate", "Respawn.Rate"), 250);
			if (respawnRate > 0)
				children.Add(new MiniYamlNode("RespawnRate", respawnRate.ToString(CultureInfo.InvariantCulture)));

			var selfHeal = ParseInt(Get("Shield.SelfHealing", "SelfHealing"), 0);
			if (selfHeal != 0)
				children.Add(new MiniYamlNode("SelfHealing", selfHeal.ToString(CultureInfo.InvariantCulture)));

			var selfHealRate = ParseInt(Get("Shield.SelfHealing.Rate", "SelfHealing.Rate"), 25);
			if (selfHealRate > 0)
				children.Add(new MiniYamlNode("SelfHealingRate", selfHealRate.ToString(CultureInfo.InvariantCulture)));

			var absorbPct = ParsePercentOrFraction(Get("Shield.AbsorbPercent", "AbsorbPercent"), 100);
			children.Add(new MiniYamlNode("AbsorbPercent", Math.Clamp(absorbPct, 0, 100).ToString(CultureInfo.InvariantCulture)));

			var passThrough = ParsePercentOrFraction(Get("Shield.PassThrough", "PassThrough"), 0);
			if (passThrough > 0)
				children.Add(new MiniYamlNode("PassThrough", Math.Clamp(passThrough, 0, 100).ToString(CultureInfo.InvariantCulture)));

			if (IsYes(Get("Shield.AbsorbOverDamage", "AbsorbOverDamage")))
				children.Add(new MiniYamlNode("AbsorbOverDamage", "true"));

			var pips = ParseInt(Get("Shield.Pips", "Pips"), 0);
			if (pips > 0)
				children.Add(new MiniYamlNode("Pips", Math.Clamp(pips, 1, 20).ToString(CultureInfo.InvariantCulture)));

			var idleAnim = Get("Shield.IdleAnim", "IdleAnim");
			if (!string.IsNullOrEmpty(idleAnim) && !idleAnim.Equals("none", StringComparison.OrdinalIgnoreCase))
				children.Add(new MiniYamlNode("IdleAnim", idleAnim.ToLowerInvariant()));

			var breakAnim = Get("Shield.BreakAnim", "BreakAnim");
			if (!string.IsNullOrEmpty(breakAnim))
				children.Add(new MiniYamlNode("BreakAnim", breakAnim.ToLowerInvariant()));

			var breakWeapon = Get("Shield.BreakWeapon", "BreakWeapon");
			if (!string.IsNullOrEmpty(breakWeapon))
				children.Add(new MiniYamlNode("BreakWeapon", breakWeapon));

			return new MiniYamlNode("PhobosShield", new MiniYaml("", children));
		}

		static MiniYamlNode TryBuildPassiveAttachEffectNode(MprIniSection sec, MprIniDocument mergedRules)
		{
			var attachTypesRaw = sec.GetValueOrDefault("AttachEffect.AttachTypes") ?? sec.GetValueOrDefault("AttachEffects");
			MprIniSection firstAeSec = null;
			if (!string.IsNullOrWhiteSpace(attachTypesRaw))
			{
				var firstType = attachTypesRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
				if (!string.IsNullOrEmpty(firstType))
					firstAeSec = mergedRules?.GetSectionOrNull(firstType);
			}

			string Get(string key) => sec.GetValueOrDefault("AttachEffect." + key)
				?? sec.GetValueOrDefault("AE." + key)
				?? firstAeSec?.GetValueOrDefault(key)
				?? firstAeSec?.GetValueOrDefault("AttachEffect." + key);

			var spd = Get("SpeedMultiplier");
			var arm = Get("ArmorMultiplier");
			var fp = Get("FirepowerMultiplier");
			var rof = Get("ROFMultiplier");
			var rng = Get("WeaponRangeMultiplier") ?? Get("RangeMultiplier");
			var imm = Get("ImmuneToEMP");
			var anim = Get("Animation");

			if (string.IsNullOrWhiteSpace(spd) && string.IsNullOrWhiteSpace(arm)
				&& string.IsNullOrWhiteSpace(fp) && string.IsNullOrWhiteSpace(rof)
				&& string.IsNullOrWhiteSpace(rng) && string.IsNullOrWhiteSpace(anim)
				&& !IsYes(imm))
				return null;

			var children = new List<MiniYamlNode>();
			if (!string.IsNullOrWhiteSpace(spd))
				children.Add(new MiniYamlNode("InitialSpeedMultiplier", ParseMultiplierToPercent(spd, 100)));
			if (!string.IsNullOrWhiteSpace(arm))
				children.Add(new MiniYamlNode("InitialArmorMultiplier", ParseMultiplierToPercent(arm, 100)));
			if (!string.IsNullOrWhiteSpace(fp))
				children.Add(new MiniYamlNode("InitialFirepowerMultiplier", ParseMultiplierToPercent(fp, 100)));
			if (!string.IsNullOrWhiteSpace(rof))
				children.Add(new MiniYamlNode("InitialROFMultiplier", ParseMultiplierToPercent(rof, 100)));
			if (!string.IsNullOrWhiteSpace(rng))
				children.Add(new MiniYamlNode("InitialRangeMultiplier", ParseMultiplierToPercent(rng, 100)));
			if (IsYes(imm))
				children.Add(new MiniYamlNode("InitialImmuneToEMP", "true"));
			if (!string.IsNullOrWhiteSpace(anim) && !anim.Equals("none", StringComparison.OrdinalIgnoreCase))
				children.Add(new MiniYamlNode("InitialAnimation", anim.ToLowerInvariant()));

			return new MiniYamlNode("RA2AttachEffectManager", new MiniYaml("", children));
		}

		static List<MiniYamlNode> BuildAttachEffectWarheadNodes(
			string weaponId,
			MprIniSection whSec,
			MprIniDocument mergedRules,
			int spreadWDist,
			string validRelationships)
		{
			var results = new List<MiniYamlNode>();

			var removeTypesRaw = whSec.GetValueOrDefault("AttachEffect.RemoveTypes")?.Trim();
			var removeGroupsRaw = whSec.GetValueOrDefault("AttachEffect.RemoveGroups")?.Trim();

			var rawTypes = (whSec.GetValueOrDefault("AttachEffect.AttachTypes")
				?? whSec.GetValueOrDefault("AttachEffects")
				?? whSec.GetValueOrDefault("AttachEffect.Type"))?.Trim();
			var typeRefs = !string.IsNullOrWhiteSpace(rawTypes)
				? rawTypes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				: new[] { "" };

			for (var idx = 0; idx < typeRefs.Length; idx++)
			{
				var aeTypeRef = typeRefs[idx];
				var aeSec = !string.IsNullOrEmpty(aeTypeRef) ? mergedRules?.GetSectionOrNull(aeTypeRef) : null;

				string Get(string key)
				{
					return whSec.GetValueOrDefault("AttachEffect." + key)
						?? whSec.GetValueOrDefault("AE." + key)
						?? aeSec?.GetValueOrDefault(key)
						?? aeSec?.GetValueOrDefault("AttachEffect." + key);
				}

				var duration = ParseInt(Get("Duration"), 0);
				var includeRemoveHere = idx == 0 && (!string.IsNullOrWhiteSpace(removeTypesRaw) || !string.IsNullOrWhiteSpace(removeGroupsRaw));
				if (duration <= 0 && !includeRemoveHere)
					continue;

				var effectId = !string.IsNullOrEmpty(aeTypeRef) ? aeTypeRef.ToLowerInvariant() : $"ae_{weaponId.ToLowerInvariant()}";
				var speedPct = ParseMultiplierToPercent(Get("SpeedMultiplier"), 100);
				var rangePct = ParseMultiplierToPercent(Get("WeaponRangeMultiplier") ?? Get("RangeMultiplier"), 100);
				var children = new List<MiniYamlNode>
				{
					new("EffectId", effectId),
					new("Duration", Math.Max(0, duration).ToString(CultureInfo.InvariantCulture)),
					new("Range", Math.Max(512, spreadWDist).ToString(CultureInfo.InvariantCulture)),
					new("SpeedMultiplier", speedPct),
					new("ArmorMultiplier", ParseMultiplierToPercent(Get("ArmorMultiplier"), 100)),
					new("FirepowerMultiplier", ParseMultiplierToPercent(Get("FirepowerMultiplier"), 100)),
					new("ROFMultiplier", ParseMultiplierToPercent(Get("ROFMultiplier"), 100)),
					new("RangeMultiplier", rangePct)
				};

				var cumRaw = Get("Cumulative")?.Trim();
				if (!string.IsNullOrEmpty(cumRaw) && !IsNo(cumRaw))
				{
					var cumMode = cumRaw.Equals("attacker", StringComparison.OrdinalIgnoreCase)
						? nameof(AttachEffectCumulativeMode.Attacker)
						: nameof(AttachEffectCumulativeMode.Yes);
					children.Add(new MiniYamlNode("Cumulative", "true"));
					children.Add(new MiniYamlNode("CumulativeMode", cumMode));
					var maxStack = Math.Clamp(ParseInt(Get("Cumulative.MaxCount") ?? Get("MaxStack"), 5), 1, 20);
					children.Add(new MiniYamlNode("MaxStack", maxStack.ToString(CultureInfo.InvariantCulture)));
					if (IsYes(Get("Cumulative.RefreshAll")) || IsYes(whSec.GetValueOrDefault("AttachEffect.CumulativeRefreshAll")))
						children.Add(new MiniYamlNode("RefreshAll", "true"));
				}

				var groupsRaw = Get("Groups")?.Trim();
				if (!string.IsNullOrWhiteSpace(groupsRaw))
					children.Add(new MiniYamlNode("Groups", groupsRaw));

				var discardFlags = ParseDiscardOnFlags(Get("DiscardOn"));
				if (!string.IsNullOrEmpty(discardFlags))
					children.Add(new MiniYamlNode("DiscardOn", discardFlags));

				var healRaw = Get("HealPerStep");
				var dmgRaw = Get("DamagePerStep");
				var heal = !string.IsNullOrWhiteSpace(healRaw)
					? ParseInt(healRaw, 0)
					: (!string.IsNullOrWhiteSpace(dmgRaw) ? -Math.Abs(ParseInt(dmgRaw, 0)) : 0);
				if (heal != 0)
					children.Add(new MiniYamlNode("HealPerStep", heal.ToString(CultureInfo.InvariantCulture)));

				if (IsYes(Get("ImmuneToEMP")))
					children.Add(new MiniYamlNode("ImmuneToEMP", "true"));
				if (IsYes(Get("DisableWeapons")))
					children.Add(new MiniYamlNode("DisableWeapons", "true"));
				if (IsYes(Get("DisableMove")) || speedPct == "0")
					children.Add(new MiniYamlNode("DisableMove", "true"));

				var anim = Get("Animation")?.Trim();
				if (!string.IsNullOrWhiteSpace(anim) && !anim.Equals("none", StringComparison.OrdinalIgnoreCase))
					children.Add(new MiniYamlNode("Animation", anim.ToLowerInvariant()));

				var tint = Get("TintColor");
				if (!string.IsNullOrWhiteSpace(tint))
					children.Add(new MiniYamlNode("TintColor", NormalizeColorHex(tint)));
				else if (speedPct == "0")
					children.Add(new MiniYamlNode("TintColor", "70D8FF"));

				if (includeRemoveHere)
				{
					if (!string.IsNullOrWhiteSpace(removeTypesRaw))
						children.Add(new MiniYamlNode("RemoveEffectIds", string.Join(", ", removeTypesRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(s => s.ToLowerInvariant()))));
					if (!string.IsNullOrWhiteSpace(removeGroupsRaw))
						children.Add(new MiniYamlNode("RemoveGroups", removeGroupsRaw));
				}

				if (!string.IsNullOrEmpty(validRelationships))
					children.Add(new MiniYamlNode("ValidRelationships", validRelationships));

				var whKey = idx == 0 ? "Warhead@ares_ae" : $"Warhead@ares_ae_{idx}";
				results.Add(new MiniYamlNode(whKey, new MiniYaml("RA2AttachEffect", children)));
			}

			return results;
		}

		static MiniYamlNode TryBuildLaserTrailNode(MprIniSection actorSec, MprIniDocument mergedRules)
		{
			var typeName = (actorSec.GetValueOrDefault("LaserTrail0.Type") ?? actorSec.GetValueOrDefault("LaserTrail.Type"))?.Trim();
			var typeSec = !string.IsNullOrEmpty(typeName) ? mergedRules?.GetSectionOrNull(typeName) : null;
			var rawColor = actorSec.GetValueOrDefault("LaserTrail.Color") ?? typeSec?.GetValueOrDefault("Color");
			var useHouse = IsYes(actorSec.GetValueOrDefault("LaserTrail.IsHouseColor")) || IsYes(typeSec?.GetValueOrDefault("IsHouseColor"));

			if (typeSec == null && string.IsNullOrWhiteSpace(rawColor) && !useHouse)
				return null;

			var children = new List<MiniYamlNode>();
			if (!string.IsNullOrWhiteSpace(rawColor))
				children.Add(new MiniYamlNode("Color", NormalizeColorHex(rawColor)));
			if (useHouse)
				children.Add(new MiniYamlNode("UseHouseColor", "true"));

			var fade = ParseInt(actorSec.GetValueOrDefault("LaserTrail.FadeDuration") ?? typeSec?.GetValueOrDefault("FadeDuration"), 20);
			children.Add(new MiniYamlNode("FadeDuration", Math.Clamp(fade, 2, 200).ToString(CultureInfo.InvariantCulture)));

			var thick = ParseInt(actorSec.GetValueOrDefault("LaserTrail.Thickness") ?? typeSec?.GetValueOrDefault("Thickness"), 2);
			children.Add(new MiniYamlNode("Thickness", Math.Clamp(thick, 1, 8).ToString(CultureInfo.InvariantCulture)));

			return new MiniYamlNode("PhobosLaserTrail", new MiniYaml("", children));
		}

		static MiniYamlNode TryBuildAresSuperweaponNode(
			string swId,
			MprIniDocument mergedRules,
			RA2CsfStringTable strings,
			List<MiniYamlNode> extraWeaponNodes,
			HashSet<string> emittedWeaponKeys,
			IReadOnlyFileSystem fs = null,
			List<MiniYamlNode> extraSequenceNodes = null,
			HashSet<string> emittedSwIconKeys = null,
			RA2ArtIniIndex artIndex = null,
			string actorPrimaryWeapon = null,
			RA2SoundIniIndex soundIndex = null)
		{
			var swSec = mergedRules?.GetSectionOrNull(swId);
			if (swSec == null || swSec.Entries.Count == 0)
				return null;

			// Skip hidden internal Ares/Mental Omega helper SWs (e.g. SW.ShowCameo=false / SW.AllowPlayer=no like
			// CraneSpecial, FakeChemplugSpawn, ReproCashFix, or Type=ChronoWarp secondary helpers like ChronoWarpSpecial / PostliftSpecial).
			if (IsNo(swSec.GetValueOrDefault("SW.ShowCameo")) || IsNo(swSec.GetValueOrDefault("SW.AllowPlayer")))
				return null;

			var rawType = (swSec.GetValueOrDefault("SW.Type") ?? swSec.GetValueOrDefault("Type") ?? "GenericWarhead").Trim();
			if (rawType.Equals("ChronoWarp", StringComparison.OrdinalIgnoreCase))
				return null;

			var rawSidebarImgCheck = (swSec.GetValueOrDefault("SidebarImage") ?? "").Trim();
			if (string.IsNullOrWhiteSpace(swSec.GetValueOrDefault("SidebarPCX"))
				&& rawSidebarImgCheck.Equals("XXXXICON", StringComparison.OrdinalIgnoreCase))
				return null;

			var swType = MapSuperweaponType(rawType);
			var isEmPulse = rawType.Equals("EMPulse", StringComparison.OrdinalIgnoreCase);
			var actionRaw = (swSec.GetValueOrDefault("Action") ?? "").Trim();
			var generalSec = mergedRules?.GetSectionOrNull("General");

			// Detect Iron Curtain GenericWarhead variants (e.g. OldIronCurtainSpecial: Action=IronCurtain / IronCurtain.Duration=675)
			var preWhRef = swSec.GetValueOrDefault("SW.Warhead")?.Trim();
			var preWhSec = !string.IsNullOrEmpty(preWhRef) ? mergedRules?.GetSectionOrNull(preWhRef) : null;
			var icWhDuration = preWhSec != null ? ParseInt(preWhSec.GetValueOrDefault("IronCurtain.Duration"), 0) : 0;
			if (swType == AresSuperweaponType.GenericWarhead
				&& (actionRaw.Equals("IronCurtain", StringComparison.OrdinalIgnoreCase) || icWhDuration > 0))
			{
				swType = AresSuperweaponType.Protect;
			}

			var rechargeMins = ParseDouble(swSec.GetValueOrDefault("RechargeTime"), 5.0);
			var chargeTicks = Math.Clamp((int)Math.Round(rechargeMins * 1500.0), 25, 100000);

			var uiName = swSec.GetValueOrDefault("UIName");
			var rawName = swSec.GetValueOrDefault("Name") ?? swId;
			var displayName = strings != null ? strings.ResolveUiName(uiName, rawName) : rawName;

			var rangeCells = Math.Clamp(ParseDouble(swSec.GetValueOrDefault("SW.Range") ?? swSec.GetValueOrDefault("Range"), 3.0), 0.5, 32.0);
			var damage = ParseInt(swSec.GetValueOrDefault("SW.Damage")
				?? swSec.GetValueOrDefault("Damage")
				?? swSec.GetValueOrDefault("Lightning.Damage")
				?? swSec.GetValueOrDefault("Dominator.Damage"), 0);
			var initialReady = IsYes(swSec.GetValueOrDefault("SW.InitialReady"));
			var rawMoneyAmt = swSec.GetValueOrDefault("Money.Amount");
			var rawSwCost = swSec.GetValueOrDefault("SW.Cost");
			var moneyAmount = !string.IsNullOrWhiteSpace(rawMoneyAmt)
				? ParseInt(rawMoneyAmt, 0)
				: (!string.IsNullOrWhiteSpace(rawSwCost) ? -Math.Abs(ParseInt(rawSwCost, 0)) : 0);
			var aiMode = MapAITargeting(swSec.GetValueOrDefault("SW.AITargeting"));
			var dominatorCapture = !IsNo(swSec.GetValueOrDefault("Dominator.Capture"));

			// Apply sensible RA2/Ares defaults for native SW types that omit explicit SW.Damage
			if (damage == 0)
			{
				if (swType == AresSuperweaponType.Nuke)
					damage = 600;
				else if (swType == AresSuperweaponType.LightningStorm)
					damage = ParseInt(generalSec?.GetValueOrDefault("LightningDamage"), 250);
				else if (swType == AresSuperweaponType.PsychicDominator)
					damage = 500;
			}
			else if (swType == AresSuperweaponType.PsychicDominator && !dominatorCapture && damage < 300)
			{
				// Non-capturing dominator superweapons (e.g. Foehn Great Tempest) deal storm damage via FirstAnim/SecondAnim
				// in addition to SW.Damage=25; scale up so the final blast has real superweapon impact.
				damage = 450;
			}

			// Resolve EMPulse.Cannons= early so EMPulse SWs without any cannon/weapon (e.g. Geneburst MutationSpecial)
			// can fall back cleanly to GeneticMutator when SW.AITargeting=GeneticMutator.
			string emPulseCannonWeapon = null;
			if (isEmPulse)
			{
				var cannonsRaw = swSec.GetValueOrDefault("EMPulse.Cannons");
				if (!string.IsNullOrWhiteSpace(cannonsRaw))
				{
					foreach (var cid in cannonsRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
					{
						var cSec = mergedRules?.GetSectionOrNull(cid);
						var cp = cSec?.GetValueOrDefault("Primary")?.Trim();
						if (!string.IsNullOrEmpty(cp) && !cp.Equals("none", StringComparison.OrdinalIgnoreCase))
						{
							emPulseCannonWeapon = cp;
							break;
						}
					}
				}

				if (string.IsNullOrEmpty(emPulseCannonWeapon)
					&& string.IsNullOrWhiteSpace(swSec.GetValueOrDefault("EMPulse.Weapon"))
					&& string.IsNullOrWhiteSpace(swSec.GetValueOrDefault("WeaponType"))
					&& string.IsNullOrWhiteSpace(actorPrimaryWeapon)
					&& aiMode == AresAITargetingMode.GeneticMutator)
				{
					swType = AresSuperweaponType.GeneticMutator;
					if (damage == 0)
						damage = 250;
				}
			}

			var swKey = SanitizeKey(swId);
			var swIconImage = $"swicon_{swKey.ToLowerInvariant()}";
			if (extraSequenceNodes != null && emittedSwIconKeys != null && emittedSwIconKeys.Add(swIconImage))
			{
				var sidebarPcx = swSec.GetValueOrDefault("SidebarPCX");
				var sidebarImg = swSec.GetValueOrDefault("SidebarImage");
				var resolvedFile = RA2ArtIniIndex.ResolvePcxOrCameoFile(fs, sidebarPcx, sidebarImg);
				extraSequenceNodes.Add(new MiniYamlNode(swIconImage, new MiniYaml("", new List<MiniYamlNode>
				{
					new("icon", new MiniYaml("", new List<MiniYamlNode>
					{
						new("Filename", resolvedFile),
						new("Offset", "0, 0"),
						new("TilesetFilenames", "")
					}))
				})));
			}

			var children = new List<MiniYamlNode>
			{
				new("OrderName", $"AresSW_{swKey}"),
				new("SWType", swType.ToString()),
				new("Name", SanitizeScalar(displayName)),
				new("IconImage", extraSequenceNodes != null ? swIconImage : "icon"),
				new("Icon", "icon"),
				new("IconPalette", "chrome"),
				new("ChargeInterval", chargeTicks.ToString(CultureInfo.InvariantCulture)),
				new("Range", CellsToWDistString(rangeCells)),
				new("AITargeting", aiMode.ToString())
			};

			if (initialReady)
				children.Add(new MiniYamlNode("StartFullyCharged", "true"));
			if (damage != 0)
				children.Add(new MiniYamlNode("Damage", damage.ToString(CultureInfo.InvariantCulture)));
			if (moneyAmount != 0)
				children.Add(new MiniYamlNode("MoneyAmount", moneyAmount.ToString(CultureInfo.InvariantCulture)));

			var auxBlds = swSec.GetValueOrDefault("SW.AuxBuildings")?.Trim();
			if (!string.IsNullOrWhiteSpace(auxBlds))
			{
				var normAux = NormalizeActorCsv(auxBlds);
				if (!string.IsNullOrEmpty(normAux))
					children.Add(new MiniYamlNode("AuxBuildings", normAux));
				if (IsYes(swSec.GetValueOrDefault("SW.AuxBuildings.RequireAll")))
					children.Add(new MiniYamlNode("AuxBuildingsRequireAll", "true"));
			}

			var negBlds = swSec.GetValueOrDefault("SW.NegBuildings")?.Trim();
			if (!string.IsNullOrWhiteSpace(negBlds))
			{
				var normNeg = NormalizeActorCsv(negBlds);
				if (!string.IsNullOrEmpty(normNeg))
					children.Add(new MiniYamlNode("NegBuildings", normNeg));
			}

			var auxPower = ParseInt(swSec.GetValueOrDefault("SW.AuxPower"), 0);
			if (auxPower != 0)
				children.Add(new MiniYamlNode("AuxPower", Math.Clamp(auxPower, -100000, 100000).ToString(CultureInfo.InvariantCulture)));

			if (IsYes(swSec.GetValueOrDefault("EMPulse.TargetSelf")))
				children.Add(new MiniYamlNode("TargetSelf", "true"));

			if (rawType.Equals("HunterSeeker", StringComparison.OrdinalIgnoreCase)
				&& ParseDouble(swSec.GetValueOrDefault("SW.Range") ?? swSec.GetValueOrDefault("Range"), 0.0) <= 0.0)
				children.Add(new MiniYamlNode("DeliverAtOwner", "true"));

			// DeliverTypes from SW.DeliverTypes / Deliver.Types / DropPod.Types / ParaDrop.Types (+Num) / SpyPlane.Type / HunterSeeker.Type
			var deliveredList = new List<string>();
			var directDeliver = swSec.GetValueOrDefault("SW.DeliverTypes")
				?? swSec.GetValueOrDefault("Deliver.Types")
				?? swSec.GetValueOrDefault("DropPod.Types")
				?? swSec.GetValueOrDefault("HunterSeeker.Type");
			if (!string.IsNullOrWhiteSpace(directDeliver))
			{
				foreach (var t in directDeliver.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
					deliveredList.Add(MprMapMapper.NormalizeActorAlias(t).ToLowerInvariant());
			}
			else
			{
				var paraTypes = swSec.GetValueOrDefault("ParaDrop.Types");
				if (!string.IsNullOrWhiteSpace(paraTypes))
				{
					var typesArr = paraTypes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
					var numsArr = (swSec.GetValueOrDefault("ParaDrop.Num") ?? "")
						.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
					for (var i = 0; i < typesArr.Length; i++)
					{
						var norm = MprMapMapper.NormalizeActorAlias(typesArr[i]).ToLowerInvariant();
						var repeat = i < numsArr.Length ? Math.Clamp(ParseInt(numsArr[i], 1), 1, 12) : 1;
						for (var r = 0; r < repeat; r++)
							deliveredList.Add(norm);
					}
				}
				else
				{
					var spyType = swSec.GetValueOrDefault("SpyPlane.Type");
					if (!string.IsNullOrWhiteSpace(spyType))
					{
						var spyCount = Math.Clamp(ParseInt(swSec.GetValueOrDefault("SpyPlane.Count"), 1), 1, 6);
						var norm = MprMapMapper.NormalizeActorAlias(spyType.Split(',')[0].Trim()).ToLowerInvariant();
						for (var r = 0; r < spyCount; r++)
							deliveredList.Add(norm);
					}
				}
			}

			if (deliveredList.Count > 0)
				children.Add(new MiniYamlNode("DeliverTypes", string.Join(", ", deliveredList)));

			// Country-specific ParaDrop.<Country>.Types / .Num (e.g. ReinfoPadSpecial) and [General] *ParaDropInf (e.g. ParaDropSpecial)
			if (swType == AresSuperweaponType.UnitDelivery && deliveredList.Count == 0)
			{
				var factionDeliverMap = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
				foreach (var entry in swSec.Entries)
				{
					if (!entry.Key.StartsWith("ParaDrop.", StringComparison.OrdinalIgnoreCase)
						|| !entry.Key.EndsWith(".Types", StringComparison.OrdinalIgnoreCase))
						continue;

					var middle = entry.Key.Substring("ParaDrop.".Length, entry.Key.Length - "ParaDrop.".Length - ".Types".Length).Trim();
					if (string.IsNullOrEmpty(middle))
						continue;

					var numKey = $"ParaDrop.{middle}.Num";
					var list = ExpandPairedUnitList(entry.Value, swSec.GetValueOrDefault(numKey));
					if (list.Count > 0)
						factionDeliverMap[middle.ToLowerInvariant()] = list;
				}

				if (factionDeliverMap.Count == 0 && generalSec != null
					&& (rawType.Equals("ParaDrop", StringComparison.OrdinalIgnoreCase)
						|| rawType.Equals("AmerParaDrop", StringComparison.OrdinalIgnoreCase)
						|| rawType.Equals("AmericaParaDrop", StringComparison.OrdinalIgnoreCase)))
				{
					var allyList = ExpandPairedUnitList(generalSec.GetValueOrDefault("AllyParaDropInf"), generalSec.GetValueOrDefault("AllyParaDropNum"));
					var sovList = ExpandPairedUnitList(generalSec.GetValueOrDefault("SovParaDropInf"), generalSec.GetValueOrDefault("SovParaDropNum"));
					var yuriList = ExpandPairedUnitList(generalSec.GetValueOrDefault("YuriParaDropInf"), generalSec.GetValueOrDefault("YuriParaDropNum"));
					var amerList = ExpandPairedUnitList(generalSec.GetValueOrDefault("AmerParaDropInf"), generalSec.GetValueOrDefault("AmerParaDropNum"));
					if (allyList.Count > 0) factionDeliverMap["allies"] = allyList;
					if (sovList.Count > 0) factionDeliverMap["soviets"] = sovList;
					if (yuriList.Count > 0) factionDeliverMap["yuri"] = yuriList;
					if (allyList.Count == 0 && amerList.Count > 0) factionDeliverMap["allies"] = amerList;
				}

				if (factionDeliverMap.Count > 0)
				{
					var fdNodes = new List<MiniYamlNode>();
					foreach (var kv in factionDeliverMap)
						fdNodes.Add(new MiniYamlNode(kv.Key, string.Join(", ", kv.Value)));
					children.Add(new MiniYamlNode("FactionDeliverTypes", new MiniYaml("", fdNodes)));
					// Also populate default DeliverTypes from the first entry as fallback for custom sides (e.g. FourthSide)
					children.Add(new MiniYamlNode("DeliverTypes", string.Join(", ", factionDeliverMap.Values.First())));
				}
			}

			// Battery.Overpower= actors for Ares Type=Battery superweapons (GoldenWindSpecial, PsychicFlashSpecial)
			if (swType == AresSuperweaponType.Battery)
			{
				var overpowerRaw = swSec.GetValueOrDefault("Battery.Overpower");
				if (!string.IsNullOrWhiteSpace(overpowerRaw))
				{
					var opActors = overpowerRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
						.Select(a => MprMapMapper.NormalizeActorAlias(a).ToLowerInvariant())
						.Distinct(StringComparer.OrdinalIgnoreCase)
						.ToList();
					if (opActors.Count > 0)
						children.Add(new MiniYamlNode("OverpowerActors", string.Join(", ", opActors)));
				}
			}

			if (!dominatorCapture)
				children.Add(new MiniYamlNode("Capture", "false"));

			var affectsHouse = MapAffectsHouse(swSec.GetValueOrDefault("SW.AffectsHouse"));
			if (!string.IsNullOrEmpty(affectsHouse))
				children.Add(new MiniYamlNode("AffectsHouse", affectsHouse));

			var affectsTarget = MapAffectsTarget(swSec.GetValueOrDefault("SW.AffectsTarget"));
			if (!string.IsNullOrEmpty(affectsTarget))
				children.Add(new MiniYamlNode("AffectsTarget", affectsTarget));

			var anim = (swSec.GetValueOrDefault("SW.Animation")
				?? swSec.GetValueOrDefault("EMPulse.PulseBall")
				?? swSec.GetValueOrDefault("Dominator.FirstAnim")
				?? swSec.GetValueOrDefault("Dominator.ControlAnim")
				?? swSec.GetValueOrDefault("Lightning.Clouds"))?.Trim();
			var animEmitted = false;
			if (!string.IsNullOrEmpty(anim) && !anim.Equals("none", StringComparison.OrdinalIgnoreCase)
				&& (fs == null || artIndex == null || artIndex.HasValidAnimSprite(fs, anim)))
			{
				children.Add(new MiniYamlNode("Animation", anim.ToLowerInvariant()));
				if (artIndex != null && artIndex.TryResolveCustomPalette(fs, anim, out var palId, out _))
					children.Add(new MiniYamlNode("AnimationPalette", palId));
				animEmitted = true;
			}
			else if (rawType.Equals("ForceShield", StringComparison.OrdinalIgnoreCase)
				&& (fs == null || artIndex == null || artIndex.HasValidAnimSprite(fs, "FORCSHLD")))
			{
				children.Add(new MiniYamlNode("Animation", "forcshld"));
				if (artIndex != null && artIndex.TryResolveCustomPalette(fs, "FORCSHLD", out var fsPal, out _))
					children.Add(new MiniYamlNode("AnimationPalette", fsPal));
				animEmitted = true;
			}
			else if (rawType.Equals("Firestorm", StringComparison.OrdinalIgnoreCase)
				&& (fs == null || artIndex == null || artIndex.HasValidAnimSprite(fs, "FSIDLE")))
			{
				children.Add(new MiniYamlNode("Animation", "fsidle"));
				if (artIndex != null && artIndex.TryResolveCustomPalette(fs, "FSIDLE", out var firePal, out _))
					children.Add(new MiniYamlNode("AnimationPalette", firePal));
				animEmitted = true;
			}
			else if (swType == AresSuperweaponType.LightningStorm
				&& (fs == null || artIndex == null || artIndex.HasValidAnimSprite(fs, "WCCLOUD1")))
			{
				children.Add(new MiniYamlNode("Animation", "wccloud1"));
				if (artIndex != null && artIndex.TryResolveCustomPalette(fs, "WCCLOUD1", out var wcPal, out _))
					children.Add(new MiniYamlNode("AnimationPalette", wcPal));
				animEmitted = true;
			}
			else if (swType == AresSuperweaponType.ChronoSphere)
			{
				var chronoAnim = generalSec?.GetValueOrDefault("ChronoPlacement")?.Trim() ?? "CHRONOAR";
				if (fs == null || artIndex == null || artIndex.HasValidAnimSprite(fs, chronoAnim))
				{
					children.Add(new MiniYamlNode("Animation", chronoAnim.ToLowerInvariant()));
					if (artIndex != null && artIndex.TryResolveCustomPalette(fs, chronoAnim, out var chPal, out _))
						children.Add(new MiniYamlNode("AnimationPalette", chPal));
					animEmitted = true;
				}

				var chronoBeam = generalSec?.GetValueOrDefault("ChronoBeam")?.Trim() ?? "CHRONOBM";
				if (fs == null || artIndex == null || artIndex.HasValidAnimSprite(fs, chronoBeam))
				{
					children.Add(new MiniYamlNode("SecondaryAnimation", chronoBeam.ToLowerInvariant()));
					if (artIndex != null && artIndex.TryResolveCustomPalette(fs, chronoBeam, out var cbPal, out _))
						children.Add(new MiniYamlNode("SecondaryAnimationPalette", cbPal));
				}
			}
			else if (swType == AresSuperweaponType.Battery)
			{
				var batAnim = (fs == null || artIndex == null || artIndex.HasValidAnimSprite(fs, "OVERCHRG")) ? "overchrg"
					: (artIndex.HasValidAnimSprite(fs, "IRONBLST") ? "ironblst" : null);
				if (!string.IsNullOrEmpty(batAnim))
				{
					children.Add(new MiniYamlNode("Animation", batAnim));
					if (artIndex != null && artIndex.TryResolveCustomPalette(fs, batAnim, out var bPal, out _))
						children.Add(new MiniYamlNode("AnimationPalette", bPal));
					animEmitted = true;
				}
			}
			else if (swType == AresSuperweaponType.GeneticMutator)
			{
				var mutAnim = (fs == null || artIndex == null || artIndex.HasValidAnimSprite(fs, "MINDANIMR")) ? "mindanimr" : null;
				if (!string.IsNullOrEmpty(mutAnim))
				{
					children.Add(new MiniYamlNode("Animation", mutAnim));
					if (artIndex != null && artIndex.TryResolveCustomPalette(fs, mutAnim, out var mPal, out _))
						children.Add(new MiniYamlNode("AnimationPalette", mPal));
					animEmitted = true;
				}
			}

			// Dominator.SecondAnim (e.g. Foehn Great Tempest FBLAST played on impact after FVORTEX)
			var domSecondAnim = swSec.GetValueOrDefault("Dominator.SecondAnim")?.Trim();
			if (!string.IsNullOrEmpty(domSecondAnim) && !domSecondAnim.Equals("none", StringComparison.OrdinalIgnoreCase)
				&& (fs == null || artIndex == null || artIndex.HasValidAnimSprite(fs, domSecondAnim)))
			{
				children.Add(new MiniYamlNode(animEmitted ? "SecondaryAnimation" : "Animation", domSecondAnim.ToLowerInvariant()));
				if (artIndex != null && artIndex.TryResolveCustomPalette(fs, domSecondAnim, out var dsPal, out _))
					children.Add(new MiniYamlNode(animEmitted ? "SecondaryAnimationPalette" : "AnimationPalette", dsPal));
				animEmitted = true;
			}

			var animHeight = ParseInt(swSec.GetValueOrDefault("SW.AnimationHeight") ?? swSec.GetValueOrDefault("Dominator.FirstAnimHeight"), 0);
			if (animHeight > 0)
				children.Add(new MiniYamlNode("AnimationHeight", Math.Clamp(animHeight, 0, 2000).ToString(CultureInfo.InvariantCulture)));

			var deferment = ParseInt(swSec.GetValueOrDefault("SW.Deferment"), 0);
			if (deferment > 0)
				children.Add(new MiniYamlNode("ImpactDelay", Math.Clamp(deferment, 1, 150).ToString(CultureInfo.InvariantCulture)));

			var duration = ParseInt(swSec.GetValueOrDefault("Protect.Duration") ?? swSec.GetValueOrDefault("SW.Duration"), 0);
			if (duration == 0 && icWhDuration > 0)
				duration = icWhDuration;
			if (duration == 0 && swType is AresSuperweaponType.Protect or AresSuperweaponType.Battery)
				duration = 450;
			if (duration > 0)
				children.Add(new MiniYamlNode("Duration", duration.ToString(CultureInfo.InvariantCulture)));

			var outage = ParseInt(swSec.GetValueOrDefault("ForceShield.BlackoutDuration"), 0);
			if (outage > 0)
				children.Add(new MiniYamlNode("PowerOutageDuration", outage.ToString(CultureInfo.InvariantCulture)));

			// WeaponType / Nuke.Payload / EMPulse building/cannon primary weapon / SW.Warhead
			// For MultiMissile / Nuke SWs, WeaponType=NukeCarrier is only the upward carrier rocket (no Damage=);
			// resolve Nuke.Payload or [NukePayload] so the nuke deals full payload damage and plays NUKEANIM/NUKEBALL!
			var weaponRef = swType == AresSuperweaponType.Nuke
				? (swSec.GetValueOrDefault("Nuke.Payload") ?? swSec.GetValueOrDefault("WeaponType"))?.Trim()
				: (swSec.GetValueOrDefault("WeaponType")
					?? swSec.GetValueOrDefault("Nuke.Payload")
					?? swSec.GetValueOrDefault("EMPulse.Weapon"))?.Trim();
			if (swType == AresSuperweaponType.Nuke && !string.IsNullOrEmpty(weaponRef))
			{
				var wSec = mergedRules?.GetSectionOrNull(weaponRef);
				var wDmg = wSec != null ? ParseInt(wSec.GetValueOrDefault("Damage"), 0) : 0;
				var wWh = wSec?.GetValueOrDefault("Warhead")?.Trim() ?? "";
				if ((wDmg <= 0 || wWh.Equals("NukeMaker", StringComparison.OrdinalIgnoreCase))
					&& mergedRules?.GetSectionOrNull("NukePayload") != null)
				{
					weaponRef = "NukePayload";
				}
			}

			if (swType == AresSuperweaponType.Nuke && !animEmitted && !string.IsNullOrEmpty(weaponRef))
			{
				var payloadSec = mergedRules?.GetSectionOrNull(weaponRef);
				var payloadWhName = payloadSec?.GetValueOrDefault("Warhead")?.Trim();
				var payloadWhSec = !string.IsNullOrEmpty(payloadWhName) ? mergedRules?.GetSectionOrNull(payloadWhName) : null;
				var nukeAnim = payloadWhSec?.GetValueOrDefault("AnimList")?.Split(',')[0].Trim();
				var preImpact = payloadWhSec?.GetValueOrDefault("PreImpactAnim")?.Trim();
				if (!string.IsNullOrEmpty(nukeAnim) && (fs == null || artIndex == null || artIndex.HasValidAnimSprite(fs, nukeAnim)))
				{
					children.Add(new MiniYamlNode("Animation", nukeAnim.ToLowerInvariant()));
					if (artIndex != null && artIndex.TryResolveCustomPalette(fs, nukeAnim, out var npal, out _))
						children.Add(new MiniYamlNode("AnimationPalette", npal));
					animEmitted = true;
				}

				if (!string.IsNullOrEmpty(preImpact) && (fs == null || artIndex == null || artIndex.HasValidAnimSprite(fs, preImpact)))
				{
					children.Add(new MiniYamlNode(animEmitted ? "SecondaryAnimation" : "Animation", preImpact.ToLowerInvariant()));
					if (artIndex != null && artIndex.TryResolveCustomPalette(fs, preImpact, out var ppal, out _))
						children.Add(new MiniYamlNode(animEmitted ? "SecondaryAnimationPalette" : "AnimationPalette", ppal));
				}
			}

			if (string.IsNullOrEmpty(weaponRef) && isEmPulse)
			{
				if (!string.IsNullOrWhiteSpace(emPulseCannonWeapon))
					weaponRef = emPulseCannonWeapon;
				else if (!string.IsNullOrWhiteSpace(actorPrimaryWeapon) && !actorPrimaryWeapon.Equals("none", StringComparison.OrdinalIgnoreCase))
					weaponRef = actorPrimaryWeapon;
			}

			var whRef = (swSec.GetValueOrDefault("SW.Warhead")
				?? swSec.GetValueOrDefault("Lightning.Warhead")
				?? swSec.GetValueOrDefault("Dominator.Warhead")
				?? (swType == AresSuperweaponType.LightningStorm ? generalSec?.GetValueOrDefault("LightningWarhead") : null))?.Trim();
			if (!string.IsNullOrEmpty(weaponRef) && !weaponRef.Equals("none", StringComparison.OrdinalIgnoreCase))
			{
				children.Add(new MiniYamlNode("Weapon", weaponRef));
			}
			else if (swType != AresSuperweaponType.Protect && !string.IsNullOrEmpty(whRef) && !whRef.Equals("none", StringComparison.OrdinalIgnoreCase))
			{
				var synthWeaponId = $"AresSW_{SanitizeKey(swId)}_Weapon";
				children.Add(new MiniYamlNode("Weapon", synthWeaponId));

				if (extraWeaponNodes != null && emittedWeaponKeys != null && emittedWeaponKeys.Add(synthWeaponId))
				{
					var spreadWDist = Math.Clamp((int)Math.Round(rangeCells * 1024), 256, 16384);
					var whChildren = new List<MiniYamlNode>
					{
						new("Spread", spreadWDist.ToString(CultureInfo.InvariantCulture)),
						new("Damage", Math.Max(0, damage).ToString(CultureInfo.InvariantCulture))
					};
					var whSec = mergedRules?.GetSectionOrNull(whRef);
					AppendVersusFromWarhead(whSec, whChildren);
					var dmgWhNode = new MiniYamlNode("Warhead@1Dam", new MiniYaml("SpreadDamage", whChildren));
					var wChildren = new List<MiniYamlNode>
					{
						new("Range", "10c0"),
						new("Projectile", new MiniYaml("InstantHit", new List<MiniYamlNode> { new("Blockable", "false") })),
						dmgWhNode
					};

					if (whSec != null)
						AppendWarheadAresPhobosEffects(synthWeaponId, null, whSec, mergedRules, wChildren, dmgWhNode, spreadWDist, fs, artIndex, soundIndex, extraWeaponNodes, emittedWeaponKeys);

					extraWeaponNodes.Add(new MiniYamlNode(synthWeaponId, new MiniYaml("", wChildren)));
				}
			}

			// Wire authentic superweapon LaunchSound (UI sound on activate) & ImpactSounds (world sound at target on impact)
			if (soundIndex != null)
			{
				var chosenAnimKey = children.FirstOrDefault(n => n.Key == "Animation")?.Value?.Value;
				var chosenSecAnimKey = children.FirstOrDefault(n => n.Key == "SecondaryAnimation")?.Value?.Value;
				RA2ArtEntry mainAnimArt = null;
				RA2ArtEntry secAnimArt = null;
				if (!string.IsNullOrEmpty(chosenAnimKey))
					artIndex?.TryGet(chosenAnimKey, out mainAnimArt);
				if (!string.IsNullOrEmpty(chosenSecAnimKey))
					artIndex?.TryGet(chosenSecAnimKey, out secAnimArt);
				// Also check raw SW.Animation (e.g. sound-only ZEPHDUM has Report=ZephyrobotStart!)
				RA2ArtEntry rawAnimArt = null;
				var rawSwAnim = swSec.GetValueOrDefault("SW.Animation")?.Trim();
				if (!string.IsNullOrEmpty(rawSwAnim))
					artIndex?.TryGet(rawSwAnim, out rawAnimArt);

				var launchWav = soundIndex.ResolveFirstExistingWav(fs,
					swSec.GetValueOrDefault("SW.ActivationSound"),
					swSec.GetValueOrDefault("StartSound"),
					swSec.GetValueOrDefault("SW.Sound"),
					rawAnimArt?.StartSound,
					rawAnimArt?.Report,
					mainAnimArt?.StartSound,
					mainAnimArt?.Report);
				if (string.IsNullOrEmpty(launchWav) && fs != null)
				{
					if (rawType.Equals("IronCurtain", StringComparison.OrdinalIgnoreCase) && fs.Exists("sironst.wav"))
						launchWav = "sironst.wav";
					else if (rawType.Equals("ForceShield", StringComparison.OrdinalIgnoreCase) && fs.Exists("sforshld.wav"))
						launchWav = "sforshld.wav";
				}
				if (!string.IsNullOrEmpty(launchWav))
					children.Add(new MiniYamlNode("LaunchSound", launchWav));

				var impactWavs = soundIndex.ResolveExistingWavList(fs,
					secAnimArt?.Report,
					secAnimArt?.StartSound,
					mainAnimArt?.Report,
					swSec.GetValueOrDefault("SW.Sound"),
					swSec.GetValueOrDefault("SpecialSound"));
				if (!string.IsNullOrEmpty(impactWavs))
					children.Add(new MiniYamlNode("ImpactSounds", impactWavs));
			}

			return new MiniYamlNode($"AresSuperweaponPower@{SanitizeKey(swId)}", new MiniYaml("", children));
		}

		static AresSuperweaponType MapSuperweaponType(string raw)
		{
			return raw.Trim().ToLowerInvariant() switch
			{
				"unitdelivery" or "americaparadrop" or "amerparadrop" or "paradrop" or "hunterseeker" => AresSuperweaponType.UnitDelivery,
				"droppod" => AresSuperweaponType.DropPod,
				"protect" or "ironcurtain" or "forceshield" or "firestorm" => AresSuperweaponType.Protect,
				"reveal" or "psychicreveal" or "sonarpulse" => AresSuperweaponType.Reveal,
				"spyplane" => AresSuperweaponType.SpyPlane,
				"chronosphere" or "chronowarp" => AresSuperweaponType.ChronoSphere,
				"lightningstorm" => AresSuperweaponType.LightningStorm,
				"multimissile" or "nuke" => AresSuperweaponType.Nuke,
				"geneticmutator" => AresSuperweaponType.GeneticMutator,
				"psychicdominator" => AresSuperweaponType.PsychicDominator,
				"battery" => AresSuperweaponType.Battery,
				_ => AresSuperweaponType.GenericWarhead
			};
		}

		static List<string> ExpandPairedUnitList(string typesRaw, string numsRaw)
		{
			var result = new List<string>();
			if (string.IsNullOrWhiteSpace(typesRaw))
				return result;

			var typesArr = typesRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			var numsArr = (numsRaw ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			for (var i = 0; i < typesArr.Length; i++)
			{
				var norm = MprMapMapper.NormalizeActorAlias(typesArr[i]).ToLowerInvariant();
				var repeat = i < numsArr.Length ? Math.Clamp(ParseInt(numsArr[i], 1), 1, 12) : 1;
				for (var r = 0; r < repeat; r++)
					result.Add(norm);
			}

			return result;
		}

		static AresAITargetingMode MapAITargeting(string raw)
		{
			if (string.IsNullOrWhiteSpace(raw))
				return AresAITargetingMode.Offensive;

			return raw.Trim().ToLowerInvariant() switch
			{
				"none" => AresAITargetingMode.None,
				"stealth" => AresAITargetingMode.Stealth,
				"base" => AresAITargetingMode.Base,
				"self" => AresAITargetingMode.Self,
				"paradrop" => AresAITargetingMode.ParaDrop,
				"ironcurtain" => AresAITargetingMode.IronCurtain,
				"forceshield" => AresAITargetingMode.ForceShield,
				"geneticmutator" => AresAITargetingMode.GeneticMutator,
				"psychicdominator" => AresAITargetingMode.PsychicDominator,
				_ => AresAITargetingMode.Offensive
			};
		}

		static string MapAffectsHouse(string raw)
		{
			if (string.IsNullOrWhiteSpace(raw))
				return null;

			var rels = new List<string>();
			foreach (var tok in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
			{
				switch (tok.ToLowerInvariant())
				{
					case "owner":
					case "self":
					case "allies":
					case "ally":
					case "team":
						if (!rels.Contains("Ally")) rels.Add("Ally");
						break;
					case "enemies":
					case "enemy":
						if (!rels.Contains("Enemy")) rels.Add("Enemy");
						break;
					case "neutral":
						if (!rels.Contains("Neutral")) rels.Add("Neutral");
						break;
					case "all":
						return "Ally, Neutral, Enemy";
				}
			}

			return rels.Count > 0 ? string.Join(", ", rels) : null;
		}

		static string MapAffectsTarget(string raw)
		{
			if (string.IsNullOrWhiteSpace(raw))
				return null;

			var targets = new List<string>();
			foreach (var tok in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
			{
				switch (tok.ToLowerInvariant())
				{
					case "infantry":
						if (!targets.Contains("Infantry")) targets.Add("Infantry");
						break;
					case "units":
					case "unit":
					case "vehicles":
						if (!targets.Contains("Vehicle")) targets.Add("Vehicle");
						break;
					case "buildings":
					case "building":
						if (!targets.Contains("Structure")) targets.Add("Structure");
						break;
					case "air":
					case "aircraft":
						if (!targets.Contains("Air")) targets.Add("Air");
						break;
					case "all":
						return null;
				}
			}

			return targets.Count > 0 ? string.Join(", ", targets) : null;
		}

		static string BuildValidRelationships(MprIniSection whSec)
		{
			var rawOwner = whSec.GetValueOrDefault("AffectsOwner");
			var rawAllies = whSec.GetValueOrDefault("AffectsAllies");
			var rawEnemies = whSec.GetValueOrDefault("AffectsEnemies");

			if (string.IsNullOrWhiteSpace(rawOwner) && string.IsNullOrWhiteSpace(rawAllies) && string.IsNullOrWhiteSpace(rawEnemies))
				return null;

			var allowAlly = !IsNo(rawAllies) && !IsNo(rawOwner);
			var allowEnemy = !IsNo(rawEnemies);
			var rels = new List<string>();
			if (allowAlly) rels.Add("Ally");
			if (allowEnemy)
			{
				rels.Add("Enemy");
				rels.Add("Neutral");
			}

			return rels.Count > 0 ? string.Join(", ", rels) : "None";
		}

		static void ReplaceOrAddTrait(List<MiniYamlNode> list, MiniYamlNode node)
		{
			list.RemoveAll(n => n.Key.Equals(node.Key, StringComparison.OrdinalIgnoreCase));
			list.Add(node);
		}

		static void SetOrReplaceChild(List<MiniYamlNode> list, string key, string value)
		{
			list.RemoveAll(n => n.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
			list.Add(new MiniYamlNode(key, value));
		}

		static void AppendCommaSeparatedChild(List<MiniYamlNode> list, string key, string token)
		{
			var existing = list.FirstOrDefault(n => n.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
			if (existing == null || string.IsNullOrWhiteSpace(existing.Value?.Value))
			{
				SetOrReplaceChild(list, key, token);
				return;
			}

			var items = existing.Value.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
			if (!items.Contains(token, StringComparer.OrdinalIgnoreCase))
				items.Add(token);
			existing.Value.Value = string.Join(", ", items);
		}

		static string CellsToWDistString(double cells)
		{
			var whole = (int)Math.Floor(cells);
			var frac = (int)Math.Round((cells - whole) * 1024);
			if (frac >= 1024)
			{
				whole++;
				frac = 0;
			}
			return $"{whole}c{frac}";
		}

		static string ParseMultiplierToPercent(string raw, int fallbackPercent)
		{
			if (string.IsNullOrWhiteSpace(raw))
				return fallbackPercent.ToString(CultureInfo.InvariantCulture);

			var cleaned = raw.Trim().TrimEnd('%');
			if (!double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
				return fallbackPercent.ToString(CultureInfo.InvariantCulture);

			// RA2/Ares multipliers are floats like 0.75 or 1.25; treat <= 10.0 without '%' as factor, else already percent
			var pct = !raw.Contains('%') && d <= 10.0 ? (int)Math.Round(d * 100.0) : (int)Math.Round(d);
			return Math.Clamp(pct, 0, 1000).ToString(CultureInfo.InvariantCulture);
		}

		static int ParsePercentOrFraction(string raw, int fallback)
		{
			if (string.IsNullOrWhiteSpace(raw))
				return fallback;

			var cleaned = raw.Trim();
			var hadPct = cleaned.EndsWith('%');
			cleaned = cleaned.TrimEnd('%');
			if (!double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
				return fallback;

			if (!hadPct && d > 0.0 && d <= 1.0)
				return (int)Math.Round(d * 100.0);

			return (int)Math.Round(d);
		}

		static string NormalizeColorHex(string raw)
		{
			var t = raw.Trim().TrimStart('#');
			var parts = t.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			if (parts.Length == 3
				&& int.TryParse(parts[0], out var r)
				&& int.TryParse(parts[1], out var g)
				&& int.TryParse(parts[2], out var b))
			{
				return $"{Math.Clamp(r, 0, 255):X2}{Math.Clamp(g, 0, 255):X2}{Math.Clamp(b, 0, 255):X2}";
			}

			return t.Length == 6 || t.Length == 8 ? t.ToUpperInvariant() : "50DCFF";
		}

		static string SanitizeKey(string raw)
		{
			return new string((raw ?? "sw").Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
		}

		static string SanitizeScalar(string raw) => (raw ?? "").Replace("\r", " ").Replace("\n", " ").Trim();

		static bool IsYes(string value) => !string.IsNullOrEmpty(value)
			&& (value.Equals("yes", StringComparison.OrdinalIgnoreCase)
				|| value.Equals("true", StringComparison.OrdinalIgnoreCase)
				|| value == "1");

		static bool IsNo(string value) => !string.IsNullOrEmpty(value)
			&& (value.Equals("no", StringComparison.OrdinalIgnoreCase)
				|| value.Equals("false", StringComparison.OrdinalIgnoreCase)
				|| value == "0");

		static int ParseInt(string raw, int fallback) => !string.IsNullOrWhiteSpace(raw)
			&& int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;

		static double ParseDouble(string raw, double fallback) => !string.IsNullOrWhiteSpace(raw)
			&& double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;
	}
}
