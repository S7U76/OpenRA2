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
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.GameRules;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.FileFormats.Mpr;
using OpenRA.Mods.RA2.Mods;
using OpenRA.Mods.RA2.Projectiles;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Mods.RA2.Traits.AresPhobos;
using OpenRA.Primitives;

namespace OpenRA.Test
{
	[TestFixture]
	public class RA2AresPhobosTest
	{
		static DirectoryInfo FindRepoRoot()
		{
			var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mods", "ra2", "mod.yaml")))
				dir = dir.Parent;
			Assert.That(dir, Is.Not.Null, "Could not locate repository root containing mods/ra2/mod.yaml.");
			return dir;
		}

		[Test]
		public void AresConvertDeployScriptAndBuildLimitGroupCompileCorrectly()
		{
			const string Ini = """
[HEROFACTORY]
Factory=InfantryType
Factory.ExplicitOnly=yes

[HERO1]
Cost=1500
Prerequisite=HEROFACTORY
Convert.Deploy=HERO1D
Convert.Script=HERO1S
Convert.Damage=HERO1DMG
Convert.DamageThreshold=40
BuildLimitGroup.Types=HERO1,HERO2
BuildLimitGroup.Nums=1,2
BuildLimitGroup.Factor=2
BuildLimitGroup.ContentIfAnyMatch=yes
BuildLimitGroup.NotBuildableIfQueueMatch=no
""";
			var doc = MprIniReader.Parse(Ini);
			var heroSec = doc.GetSectionOrNull("HERO1");
			var traitNodes = new List<MiniYamlNode>();
			var extraWeapons = new List<MiniYamlNode>();
			var emittedWeapons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

			var added = RA2AresPhobosCompiler.AppendActorAresPhobosTraits(
				"hero1", heroSec, doc, null, traitNodes, extraWeapons, emittedWeapons);
			Assert.That(added, Is.GreaterThanOrEqualTo(1));

			var convNode = traitNodes.Single(n => n.Key == "AresConvertsTo").Value.ToDictionary();
			Assert.That(convNode["ConvertOnDeploy"].Value, Is.EqualTo("hero1d"));
			Assert.That(convNode["ConvertOnScript"].Value, Is.EqualTo("hero1s"));
			Assert.That(convNode["ConvertOnDamage"].Value, Is.EqualTo("hero1dmg"));
			Assert.That(convNode["DamageThresholdPercent"].Value, Is.EqualTo("40"));

			var buildableChildren = new List<MiniYamlNode>();
			var explicitFactories = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "herofactory" };
			RA2AresPhobosCompiler.AppendBuildLimitGroupAndExplicitFactories(heroSec, buildableChildren, explicitFactories);
			var bMap = buildableChildren.ToDictionary(n => n.Key, n => n.Value.Value);
			Assert.That(bMap["BuildLimitGroupTypes"], Is.EqualTo("hero1, hero2"));
			Assert.That(bMap["BuildLimitGroupLimits"], Is.EqualTo("1,2"));
			Assert.That(bMap["BuildLimitGroupFactor"], Is.EqualTo("2"));
			Assert.That(bMap["BuildLimitGroupContentIfAnyMatch"], Is.EqualTo("true"));
			Assert.That(bMap["BuildLimitGroupNotBuildableIfQueueMatch"], Is.EqualTo("false"));
			Assert.That(bMap["ExplicitFactories"], Is.EqualTo("herofactory"));

			Assert.That(AresConvertsTo.DeployOrderName, Is.EqualTo("AresConvertDeploy"));
		}

		[Test]
		public void AresSuperweaponAuxNegBuildingsPowerAndNegativeCostCompileProperly()
		{
			const string Ini = """
[SuperWeaponTypes]
0=CustomStrikeSW

[CustomStrikeSW]
Type=GenericWarhead
UIName=Custom Strike
RechargeTime=3
SW.Cost=2500
SW.Damage=500
SW.Range=4
SW.Warhead=StrikeWH
SW.AuxBuildings=GATECH,GAAIRC
SW.AuxBuildings.RequireAll=yes
SW.NegBuildings=NAIRON
SW.AuxPower=200

[StrikeWH]
Verses=100%,80%,60%,50%,40%,30%,75%,50%,25%,100%,100%

[SWBLDG]
SuperWeapon=CustomStrikeSW
""";
			var doc = MprIniReader.Parse(Ini);
			var bldgSec = doc.GetSectionOrNull("SWBLDG");
			var traitNodes = new List<MiniYamlNode>();
			var extraWeapons = new List<MiniYamlNode>();
			var emittedWeapons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

			RA2AresPhobosCompiler.AppendActorAresPhobosTraits(
				"swbldg", bldgSec, doc, null, traitNodes, extraWeapons, emittedWeapons);

			var swNode = traitNodes.Single(n => n.Key.StartsWith("AresSuperweaponPower@", StringComparison.Ordinal)).Value.ToDictionary();
			Assert.That(swNode["MoneyAmount"].Value, Is.EqualTo("-2500"), "SW.Cost must deduct cash (negative MoneyAmount).");
			Assert.That(swNode["AuxBuildings"].Value, Is.EqualTo("gatech, gaairc"));
			Assert.That(swNode["AuxBuildingsRequireAll"].Value, Is.EqualTo("true"));
			Assert.That(swNode["NegBuildings"].Value, Is.EqualTo("nairon"));
			Assert.That(swNode["AuxPower"].Value, Is.EqualTo("200"));

			var synthWeapon = extraWeapons.Single(n => n.Key.StartsWith("AresSW_", StringComparison.Ordinal));
			var dmgWh = synthWeapon.Value.ToDictionary()["Warhead@1Dam"].ToDictionary();
			Assert.That(dmgWh.ContainsKey("Versus"), Is.True, "Synthetic SW weapon must inherit Versus from SW.Warhead.");
		}

		[Test]
		public void AresSubterraneanTilesetsWorldAndActorLayerAreConfigured()
		{
			var root = FindRepoRoot();
			var worldYaml = File.ReadAllText(Path.Combine(root.FullName, "mods", "ra2", "rules", "world.yaml"));
			Assert.That(worldYaml, Does.Contain("SubterraneanActorLayer:"));
			Assert.That(worldYaml, Does.Contain("SubterraneanLocomotor@SUBTERRANEAN:"));

			var tilesetPaths = new[]
			{
				Path.Combine(root.FullName, "mods", "ra2", "tilesets", "temperat.yaml"),
				Path.Combine(root.FullName, "mods", "ra2", "tilesets", "snow.yaml"),
				Path.Combine(root.FullName, "mods", "ra2", "tilesets", "urban.yaml"),
				Path.Combine(root.FullName, "mods", "yr", "tilesets", "desert.yaml"),
				Path.Combine(root.FullName, "mods", "yr", "tilesets", "lunar.yaml"),
				Path.Combine(root.FullName, "mods", "yr", "tilesets", "newurban.yaml")
			};

			foreach (var tsPath in tilesetPaths)
			{
				var content = File.ReadAllText(tsPath);
				Assert.That(content, Does.Contain("TerrainType@Subterranean:"), Path.GetFileName(tsPath));
			}

			var factionsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Mods", "RA2IniModLoader.Factions.cs"));
			Assert.That(factionsSrc, Does.Contain("4A582743-9839-11d1-B709-00A024DDAFD1"));
		}

		[Test]
		public void AresUpgradesTrenchRadiationAlphaSpotlightAndGenericPrerequisitesCompile()
		{
			const string Ini = """
[RadiationTypes]
0=AcidRad

[AcidRad]
RadSiteColor=0,255,64
RadLevelMax=800
RadLevelDelay=60
RadLevelFactor=0.35
RadApplicationDelay=12
RadHasOwner=yes
RadSiteWarhead=AcidWH

[AcidWH]
Verses=100%,100%,100%,50%,50%,50%,25%,25%,25%,100%,100%

[TRENCHBLDG]
Trench.Kind=Bunker
UC.PassThrough=35%
UC.FatalRate=25%
UC.DamageMultiplier=0.75
FreeUnit=E1
AlphaImage=ALPHAGLOW
Spotlight=2
Spotlight.Distance=8
Spotlight.Radius=3
Spotlight.Color=255,200,100
Upgrades=2

[UPG1]
PowersUpBuilding=TRENCHBLDG
PowersUpToLevel=1

[UPG2]
PowersUpBuilding=TRENCHBLDG
PowersUpToLevel=2
""";
			var doc = MprIniReader.Parse(Ini);
			var traitNodes = new List<MiniYamlNode>();
			var extraWeapons = new List<MiniYamlNode>();
			var emittedWeapons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

			RA2AresPhobosCompiler.AppendActorAresPhobosTraits(
				"trenchbldg", doc.GetSectionOrNull("TRENCHBLDG"), doc, null, traitNodes, extraWeapons, emittedWeapons);

			var tMap = traitNodes.ToDictionary(n => n.Key, n => n.Value.ToDictionary());
			Assert.That(tMap["AresTrench"]["TrenchKind"].Value, Is.EqualTo("Bunker"));
			Assert.That(tMap["AresTrench"]["PassThrough"].Value, Is.EqualTo("35"));
			Assert.That(tMap["AresTrench"]["FatalRate"].Value, Is.EqualTo("25"));
			Assert.That(tMap["AresTrench"]["DamageMultiplier"].Value, Is.EqualTo("75"));
			Assert.That(tMap["AresFreeUnit"]["Actor"].Value, Is.EqualTo("e1"));
			Assert.That(tMap["AresAlphaImage"]["Image"].Value, Is.EqualTo("alphaglow"));
			Assert.That(tMap["AresSpotlight"]["Mode"].Value, Is.EqualTo(nameof(AresSpotlightMode.Circle)));

			var worldTraits = new List<MiniYamlNode>();
			RA2AresPhobosCompiler.EmitCustomRadiationWorldLayers(doc, worldTraits, extraWeapons, emittedWeapons);
			var radLayer = worldTraits.Single(n => n.Key == "AresRadiationTypeLayer@acidrad").Value.ToDictionary();
			Assert.That(radLayer["MaxLevel"].Value, Is.EqualTo("800"));
			Assert.That(radLayer["HasOwner"].Value, Is.EqualTo("true"));
			Assert.That(radLayer["SiteWeapon"].Value, Is.EqualTo("AresRad_acidrad_Weapon"));

			var actorNodes = new List<MiniYamlNode>
			{
				new("trenchbldg", new MiniYaml("", new List<MiniYamlNode>())),
				new("upg1", new MiniYaml("", new List<MiniYamlNode>())),
				new("upg2", new MiniYaml("", new List<MiniYamlNode>()))
			};
			RA2AresPhobosCompiler.EmitBuildingUpgrades(doc, actorNodes, new[] { "TRENCHBLDG", "UPG1", "UPG2" });
			var hostTraits = actorNodes[0].Value.ToDictionary();
			var upg1Traits = actorNodes[1].Value.ToDictionary();
			var upg2Traits = actorNodes[2].Value.ToDictionary();
			Assert.That(hostTraits.Keys.Any(k => k.StartsWith("Pluggable@", StringComparison.Ordinal)), Is.True);
			Assert.That(upg1Traits.ContainsKey("Plug"), Is.True);
			Assert.That(upg2Traits.ContainsKey("Plug"), Is.True);
		}

		[Test]
		public void PhobosWarheadsSpawnerAutoDeathAmmoAndPassengerExperienceCompile()
		{
			const string Ini = """
[DRONECARRIER]
Spawns=MINIDRONE
SpawnsNumber=4
SpawnRegenRate=180
SpawnReloadRate=90
Ammo=6
InitialAmmo=3
Reload=40
EmptyReload=120
ManualReload=yes
Ammo.AddOnDeploy=2
AutoDeath.Behavior=Vanish
AutoDeath.AfterDelay=300
AutoDeath.OnAmmoDepletion=yes
Experience.FromPassengers=yes
Experience.FromPassengers.Multiplier=0.5
Promote.IncludePassengers=yes
MindControlRangeLimit=12
MindControl.Size=3

[MINIDRONE]
Strength=100

[SuperGun]
Damage=100
ROF=30
Range=8
RadLevel=250
Warhead=PhobosWH

[PhobosWH]
Verses=100%,100%,100%,100%,100%,100%,100%,100%,100%,100%,100%
MindControl.Permanent=yes
DetonateOnAllMapObjects=yes
DetonateOnAllMapObjects.AffectHouses=enemies
RadType=AcidRad
LaunchSW=CustomSW
LaunchSW.RealLaunch=yes
TransactMoney=350
RemoveMindControl=yes
RemoveDisguise=yes
GiveExperience=100
GiveLevels=1
Shield.Penetrate=yes
Crit.Chance=25%
Crit.ExtraDamage=150
Crit.Warhead=CritWH

[CritWH]
Verses=100%,100%,100%,100%,100%,100%,100%,100%,100%,100%,100%
""";
			var doc = MprIniReader.Parse(Ini);
			var spawned = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "minidrone" };
			var carrierTraits = new List<MiniYamlNode>();
			var extraWeapons = new List<MiniYamlNode>();
			var emittedWeapons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

			RA2AresPhobosCompiler.AppendActorAresPhobosTraits(
				"dronecarrier", doc.GetSectionOrNull("DRONECARRIER"), doc, null, carrierTraits, extraWeapons, emittedWeapons, spawnedChildActors: spawned);

			var cMap = carrierTraits.ToDictionary(n => n.Key, n => n.Value.ToDictionary());
			Assert.That(cMap["CarrierParent"]["Actors"].Value, Is.EqualTo("minidrone, minidrone, minidrone, minidrone"));
			Assert.That(cMap["AmmoPool"]["Ammo"].Value, Is.EqualTo("6"));
			Assert.That(cMap["AmmoPool"]["InitialAmmo"].Value, Is.EqualTo("3"));
			Assert.That(cMap["PhobosAmmoReload"]["EmptyReload"].Value, Is.EqualTo("120"));
			Assert.That(cMap["PhobosAmmoReload"]["ManualReload"].Value, Is.EqualTo("true"));
			Assert.That(cMap["PhobosAmmoReload"]["AddOnDeploy"].Value, Is.EqualTo("2"));
			Assert.That(cMap["PhobosAutoDeath"]["Behavior"].Value, Is.EqualTo(nameof(PhobosAutoDeathBehavior.Vanish)));
			Assert.That(cMap["PhobosAutoDeath"]["AfterDelay"].Value, Is.EqualTo("300"));
			Assert.That(cMap["PhobosAutoDeath"]["OnAmmoDepletion"].Value, Is.EqualTo("true"));
			Assert.That(cMap["PhobosPassengerExperience"]["ExperienceFromPassengers"].Value, Is.EqualTo("true"));
			Assert.That(cMap["PhobosPassengerExperience"]["PassengerExperiencePercent"].Value, Is.EqualTo("50"));
			Assert.That(cMap["PhobosPassengerExperience"]["PromoteIncludePassengers"].Value, Is.EqualTo("true"));
			Assert.That(cMap["MindController"]["MindControlRangeLimit"].Value, Is.EqualTo("12c0"));
			Assert.That(cMap["MindControllable"]["Size"].Value, Is.EqualTo("3"));

			var childTraits = new List<MiniYamlNode>();
			RA2AresPhobosCompiler.AppendActorAresPhobosTraits(
				"minidrone", doc.GetSectionOrNull("MINIDRONE"), doc, null, childTraits, extraWeapons, emittedWeapons, spawnedChildActors: spawned);
			Assert.That(childTraits.Any(n => n.Key == "CarrierChild"), Is.True);

			var weaponChildren = new List<MiniYamlNode>();
			var dmgNode = new MiniYamlNode("Warhead@1Dam", new MiniYaml("SpreadDamage", new List<MiniYamlNode>
			{
				new("Damage", "100"),
				new("DamageTypes", "DefaultDeath")
			}));
			weaponChildren.Add(dmgNode);
			RA2AresPhobosCompiler.AppendWarheadAresPhobosEffects(
				"SuperGun", doc.GetSectionOrNull("SuperGun"), doc.GetSectionOrNull("PhobosWH"), doc,
				weaponChildren, dmgNode, 512, null, null, null, extraWeapons, emittedWeapons);

			var wKeys = weaponChildren.Select(n => n.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
			Assert.That(wKeys, Does.Contain("Warhead@ares_mc_perm"));
			Assert.That(wKeys, Does.Contain("Warhead@ares_rad"));
			Assert.That(wKeys, Does.Contain("Warhead@phobos_launchsw"));
			Assert.That(wKeys, Does.Contain("Warhead@phobos_money"));
			Assert.That(wKeys, Does.Contain("Warhead@phobos_rmmc"));
			Assert.That(wKeys, Does.Contain("Warhead@phobos_rmdisguise"));
			Assert.That(wKeys, Does.Contain("Warhead@phobos_givexp"));
			Assert.That(wKeys, Does.Contain("Warhead@ares_detall"));
			Assert.That(dmgNode.Value.Value, Is.EqualTo("PhobosCritDamage"));

			// Shield.Penetrate must append without overwriting existing DamageTypes
			var dmgTypes = dmgNode.Value.ToDictionary()["DamageTypes"].Value;
			Assert.That(dmgTypes, Does.Contain("DefaultDeath"));
			Assert.That(dmgTypes, Does.Contain("ShieldPenetrate"));

			// Crit.Warhead and DetonateOnAllMapObjects must synthesize helper payload weapons
			Assert.That(extraWeapons.Any(n => n.Key == "PhobosCrit_CritWH_Weapon"), Is.True);
			Assert.That(extraWeapons.Any(n => n.Key == "AresDetAll_SuperGun_Payload"), Is.True);
		}

		[Test]
		public void EngineHooksForEmpInhibitorAttachEffectFactoryPlantAndTrajectoriesAreWired()
		{
			// Verify interfaces & runtime trait contracts directly
			Assert.That(typeof(IWeaponDisableModifier).IsAssignableFrom(typeof(AresEmpDisable)), Is.True);
			Assert.That(typeof(ISupportPowerBlocker).IsAssignableFrom(typeof(AresEmpDisable)), Is.True);
			Assert.That(typeof(ISupportPowerInhibitor).IsAssignableFrom(typeof(AresInhibitor)), Is.True);
			Assert.That(typeof(IRangeModifier).IsAssignableFrom(typeof(RA2AttachEffectManager)), Is.True);
			Assert.That(typeof(IWeaponDisableModifier).IsAssignableFrom(typeof(RA2AttachEffectManager)), Is.True);

			// Verify WeaponInfo has OmniFire & ReloadDelayRandom, ProductionInfo has ExplicitOnly, HarvesterInfo has Counted
			Assert.That(typeof(WeaponInfo).GetField(nameof(WeaponInfo.OmniFire)), Is.Not.Null);
			Assert.That(typeof(WeaponInfo).GetField(nameof(WeaponInfo.ReloadDelayRandom)), Is.Not.Null);
			Assert.That(typeof(ProductionInfo).GetField(nameof(ProductionInfo.ExplicitOnly)), Is.Not.Null);
			Assert.That(typeof(HarvesterInfo).GetField(nameof(HarvesterInfo.Counted)), Is.Not.Null);
			Assert.That(typeof(BuildableInfo).GetField(nameof(BuildableInfo.BuildLimitGroupTypes)), Is.Not.Null);
			Assert.That(typeof(BuildableInfo).GetField(nameof(BuildableInfo.ExplicitFactories)), Is.Not.Null);

			// Verify PhobosTrajectoryProjectile supports all 4 trajectory modes
			Assert.That(Enum.GetNames<PhobosTrajectoryType>(), Is.EquivalentTo(new[] { "Straight", "Bombard", "Meteor", "Parabola" }));

			// Verify AttachEffectManager runtime stacking, range multiplier, groups, and HasActiveEffect
			var aeMgr = new RA2AttachEffectManager(null, new RA2AttachEffectManagerInfo());
			aeMgr.Attach(new RA2AttachEffectSpec
			{
				Id = "boost",
				Duration = 100,
				RangeMultiplier = 150,
				DisableWeapons = true,
				Groups = new[] { "buffs" }
			});
			Assert.That(aeMgr.ActiveEffectCount, Is.EqualTo(1));
			Assert.That(aeMgr.HasActiveEffect("boost"), Is.True);
			Assert.That(aeMgr.ComputeRangeModifier(), Is.EqualTo(150));
			Assert.That(aeMgr.WeaponsDisabled, Is.True);

			aeMgr.RemoveByGroup("buffs");
			Assert.That(aeMgr.ActiveEffectCount, Is.EqualTo(0));
			Assert.That(aeMgr.WeaponsDisabled, Is.False);

			// Verify SharedProductionQueue queries IActorProductionTimeModifier (AresFactoryPlant) & Radar checks AresRadarJammer
			var root = FindRepoRoot();
			var spqSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Traits", "SharedProductionQueue.cs"));
			Assert.That(spqSrc, Does.Contain("IActorProductionTimeModifier"));
			Assert.That(spqSrc, Does.Contain("AresEmpDisable"));

			var radarSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Widgets", "Logic", "RA2RadarDisplayLogic.cs"));
			Assert.That(radarSrc, Does.Contain("AresRadarJammer.IsRadarJammedAt"));
		}

		[Test]
		public void MentalOmegaOverlayFixesPreventDuplicateSuperweaponsAndPlugOrArmorCrashes()
		{
			const string Ini = """
[General]
Name=MentalOmegaRegression

[ArmorTypes]
f_heavy=heavy
f_super=f_heavy
wood_b=wood
0%=concrete

[GenericPrerequisites]
ANYPLUG=YAGVLT,YAPVLT
FOETECH=FACYBR_B

[BuildingTypes]
0=YATECH
1=YAGVLT
2=FABARR
3=FABARR_B

[SuperWeaponTypes]
0=KineticBarrierSpecial
1=ChronoWarpSpecial

[KineticBarrierSpecial]
UIName=Name:KineticBarrier
Name=Kinetic Barrier
RechargeTime=5
Type=Protect
Range=3

[ChronoWarpSpecial]
Name=ChronoWarp
Type=ChronoWarp
SidebarImage=XXXXICON

[YATECH]
Name=Epsilon Tech
Strength=1000
Armor=wood_b
Cost=2000
TechLevel=5
Owner=PsiCorps
Prerequisite=YACNST

[YAGVLT]
Name=Tech Expansion
Strength=500
Armor=wood_b
Cost=1500
TechLevel=5
PowersUpBuilding=YATECH
PowersUpToLevel=-1
SuperWeapon=KineticBarrierSpecial
Power=-100

[FABARR]
Name=Foehn Barracks
Strength=950
Armor=wood_b
Cost=600
TechLevel=1

[FABARR_B]
Name=Knightfall Upgrade
Strength=500
Armor=f_super
Cost=1500
TechLevel=5
PowersUpBuilding=FABARR
PowersUpToLevel=-1
Primary=NotAKnightfall

[NotAKnightfall]
Damage=10
ROF=30
Range=5
Warhead=TestWH

[TestWH]
Verses=100%,100%,100%,100%,100%,100%,100%,100%,100%,100%,100%

[V3]
Spawns=V3ROCKET
SpawnsNumber=1
""";
			var doc = MprIniReader.Parse(Ini);
			var weaponNodes = new List<MiniYamlNode>();
			var emittedWeapons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

			// 1. Dummy ChronoWarp / XXXXICON helper SWs must never be emitted
			var dummyTraits = new List<MiniYamlNode>();
			var dummySec = MprIniReader.Parse("[GADUMY]\nSuperWeapon=ChronoWarpSpecial\n").GetSectionOrNull("GADUMY");
			RA2AresPhobosCompiler.AppendActorAresPhobosTraits("gadumy", dummySec, doc, null, dummyTraits, weaponNodes, emittedWeapons);
			Assert.That(dummyTraits.Any(t => t.Key.StartsWith("AresSuperweaponPower", StringComparison.OrdinalIgnoreCase)), Is.False);

			// 2. Known base Overlay spawners (v3) must NOT have CarrierParent injected; new spawners MUST include Palette: pips
			var v3OverlayTraits = new List<MiniYamlNode>();
			RA2AresPhobosCompiler.AppendActorAresPhobosTraits("v3", doc.GetSectionOrNull("V3"), doc, null, v3OverlayTraits, weaponNodes, emittedWeapons, isKnownBaseOverlay: true);
			Assert.That(v3OverlayTraits.Any(t => t.Key == "CarrierParent"), Is.False);

			var newCarrierTraits = new List<MiniYamlNode>();
			RA2AresPhobosCompiler.AppendActorAresPhobosTraits("customv3", doc.GetSectionOrNull("V3"), doc, null, newCarrierTraits, weaponNodes, emittedWeapons, isKnownBaseOverlay: false);
			var pipsNode = newCarrierTraits.FirstOrDefault(t => t.Key == "WithCarrierParentPipsDecoration");
			Assert.That(pipsNode, Is.Not.Null);
			Assert.That(pipsNode.Value.ToDictionary()["Palette"].Value, Is.EqualTo("pips"));

			// 3. EmitBuildingUpgrades must use Dictionary child node for Pluggable.Requirements, normalize PowersUpToLevel=-1 -> 1,
			//    and forward both GenericPrerequisites (ANYPLUG) and plug SuperWeapon (KineticBarrierSpecial) onto host!
			var actorNodes = new List<MiniYamlNode>
			{
				new("yatech", new MiniYaml("", new List<MiniYamlNode>())),
				new("yagvlt", new MiniYaml("", new List<MiniYamlNode>())),
				new("fabarr", new MiniYaml("", new List<MiniYamlNode>())),
				new("fabarr_b", new MiniYaml("", new List<MiniYamlNode>()))
			};
			var genProviders = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase)
			{
				["yagvlt"] = new() { "genprereq.anyplug" }
			};
			RA2AresPhobosCompiler.EmitBuildingUpgrades(
				doc, actorNodes, new[] { "YATECH", "YAGVLT", "FABARR", "FABARR_B" },
				genProviders, null, weaponNodes, emittedWeapons);

			var yatechNode = actorNodes.First(n => n.Key == "yatech");
			var pluggable = yatechNode.Value.Nodes.FirstOrDefault(n => n.Key == "Pluggable@yagvlt_1");
			Assert.That(pluggable, Is.Not.Null);
			var reqNode = pluggable.Value.Nodes.FirstOrDefault(n => n.Key == "Requirements");
			Assert.That(reqNode, Is.Not.Null);
			Assert.That(reqNode.Value.Value, Is.Empty);
			Assert.That(reqNode.Value.Nodes.Any(c => c.Key == "yagvlt" && c.Value.Value == "!plug_yagvlt_1"), Is.True);
			Assert.That(yatechNode.Value.Nodes.Any(n => n.Key == "ProvidesPrerequisite@upg_yagvlt_genprereq_anyplug"), Is.True);
			Assert.That(yatechNode.Value.Nodes.Any(n => n.Key == "AresSuperweaponPower@KineticBarrierSpecial"), Is.True);

			// 4. RocketeerTargetRules.ResolveArmorIndex must gracefully resolve custom mod armors without throwing
			Assert.That(RocketeerTargetRules.ResolveArmorIndex("drone"), Is.EqualTo(3));
			Assert.That(RocketeerTargetRules.ResolveArmorIndex("f_heavy"), Is.EqualTo(5));
			Assert.That(RocketeerTargetRules.ResolveArmorIndex("wood_b"), Is.EqualTo(6));
			Assert.That(RocketeerTargetRules.ResolveArmorIndex("unknown_custom_armor"), Is.EqualTo(0));
		}

		[Test]
		public void MindControllerDiscardOldestEvictionTerminatesAndUnlinksSynchronously()
		{
			// Yuri Clone (Capacity=1, DiscardOldest=true): capturing a 2nd size-1 unit must evict exactly 1 oldest slave.
			Assert.That(MindController.CountOldestToEvict(new[] { 1, 1 }, capacity: 1, s => s), Is.EqualTo(1));

			// Capacity=3 with [1, 1, 1] + newly captured size-2 unit -> total 5 > 3 -> evict oldest 2, leaving [1, 2].
			Assert.That(MindController.CountOldestToEvict(new[] { 1, 1, 1, 2 }, capacity: 3, s => s), Is.EqualTo(2));

			// Never evict the newly captured last slave even if its size exceeds capacity.
			Assert.That(MindController.CountOldestToEvict(new[] { 1, 2, 5 }, capacity: 3, s => s), Is.EqualTo(2));

			// Within capacity or infinite capacity (<= 0) -> evict 0.
			Assert.That(MindController.CountOldestToEvict(new[] { 1, 2 }, capacity: 3, s => s), Is.EqualTo(0));
			Assert.That(MindController.CountOldestToEvict(new[] { 1, 1, 1 }, capacity: 0, s => s), Is.EqualTo(0));

			// Guard against regression back to calling RevokeMindControl in a while loop without synchronously unlinking slaves[0]
			// (RevokeMindControl defers UnlinkSlave to FrameEndTask, which previously caused an infinite freeze on YR Mission 4).
			var root = FindRepoRoot();
			var src = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Traits", "MindController.cs"));
			Assert.That(src, Does.Not.Contain("while (slaves.Count > 1 && TotalUsedSize() > Info.Capacity)"));
			Assert.That(src, Does.Contain("UnlinkSlave(self, oldest);"));
		}
	}
}
