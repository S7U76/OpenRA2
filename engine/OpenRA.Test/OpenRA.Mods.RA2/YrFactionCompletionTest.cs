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

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Mods.RA2.Traits.AresPhobos;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Test
{
	[TestFixture]
	public class YrFactionCompletionTest
	{
		static DirectoryInfo FindRepoRoot()
		{
			var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mods", "yr", "mod.yaml")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "Could not locate repository root containing mods/yr/mod.yaml.");
			return dir;
		}

		[Test]
		public void AllNewYrTraitsSupportDeterministicSyncHashing()
		{
			var hash = typeof(Sync).GetMethod("Hash", BindingFlags.NonPublic | BindingFlags.Static);
			Assert.That(hash, Is.Not.Null);

			Assert.DoesNotThrow(() => hash.Invoke(null, new object[] { new YrDrainable(new YrDrainableInfo()) }));
			Assert.DoesNotThrow(() => hash.Invoke(null, new object[] { new YrBerserkable(new YrBerserkableInfo()) }));
			Assert.DoesNotThrow(() => hash.Invoke(null, new object[] { new YrChaosDeploy(new YrChaosDeployInfo()) }));
			Assert.DoesNotThrow(() => hash.Invoke(null, new object[] { new YrTechSecretLab(null, new YrTechSecretLabInfo()) }));
		}

		[Test]
		public void CloningVatsUsesAuthenticYuriSpritesCameoAndPrerequisites()
		{
			var root = FindRepoRoot();
			var modYaml = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "mod.yaml"));
			var structures = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "rules", "yuri-structures.yaml"));
			var sovietOverrides = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "rules", "yr-soviet-overrides.yaml"));
			var sequences = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "sequences", "yuri-structures.yaml"));
			var theaterSeq = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "sequences", "yr-theater-sequences.yaml"));

			// Explicit YR MIX namespaces prevent RA2 base MIXes from overriding Yuri Cloning Vats art/cameo.
			Assert.That(modYaml, Does.Contain("~cameomd.mix: yrcameo"));
			Assert.That(modYaml, Does.Contain("~genermd.mix: yrgeneric"));
			Assert.That(modYaml, Does.Contain("~isotemmd.mix: yrisotem"));
			Assert.That(modYaml, Does.Contain("~conqmd.mix: yrconquer"));

			// Soviet override no longer strips Buildable from naclon; Yuri structures defines it cleanly.
			Assert.That(sovietOverrides, Does.Not.Contain("naclon:"));
			Assert.That(structures, Does.Contain("naclon:"));
			Assert.That(structures, Does.Contain("Prerequisites: yatech, ~structures.yuri"));
			Assert.That(structures, Does.Contain("RequiresCondition: !lowpower && !power-outage && !build-incomplete"));

			// Authentic purple Yuri Cloning Vats sprites & cameo.
			Assert.That(sequences, Does.Contain("Filename: yrgeneric|ngclon.shp"));
			Assert.That(sequences, Does.Contain("Filename: yrgeneric|ngclon_a.shp"));
			Assert.That(sequences, Does.Contain("Filename: yrcameo|clonicon.shp"));
			Assert.That(sequences, Does.Contain("TEMPERATE: yrisotem|ntclonmk.shp"));
			Assert.That(theaterSeq, Does.Not.Contain("ndclonmk.shp"));
		}

		[Test]
		public void BioReactorAndTankBunkerAreFullyConfigured()
		{
			var root = FindRepoRoot();
			var structures = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "rules", "yuri-structures.yaml"));
			var sequences = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "sequences", "yuri-structures.yaml"));

			// Bio Reactor: 5 infantry cargo + 5x100 extra power (up to 650 total) + animations + entry audio
			Assert.That(structures, Does.Contain("YrBioReactor:"));
			Assert.That(structures, Does.Contain("LoadedCondition: bio-occupant"));
			Assert.That(structures, Does.Contain("Power@bio1:"));
			Assert.That(structures, Does.Contain("Power@bio5:"));
			Assert.That(structures, Does.Contain("EnterSounds: bbioenta.wav"));
			Assert.That(sequences, Does.Contain("Filename: ygpowr_c.shp"));
			Assert.That(sequences, Does.Contain("Filename: ygpowr_b.shp"));

			// Tank Bunker: YrTankBunker firing trait + walls front/back overlays + AutoTarget + bunkerable restrictions
			Assert.That(structures, Does.Contain("YrTankBunker:"));
			Assert.That(structures, Does.Contain("LoadedCondition: bunker-occupied"));
			Assert.That(structures, Does.Contain("DisallowedPassengers: amcv, smcv, pcv"));
			Assert.That(structures, Does.Contain("WithIdleOverlay@walls-front:"));
			Assert.That(structures, Does.Contain("WithIdleOverlay@walls-back:"));
			Assert.That(sequences, Does.Contain("Filename: ngtbnk_a.shp"));
			Assert.That(sequences, Does.Contain("Filename: ngtbnk_b.shp"));
		}

		[Test]
		public void MagnetronFloatingDiscChaosDroneVirusAndYuriPrimeAreConfigured()
		{
			var root = FindRepoRoot();
			var defaults = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "rules", "yuri-defaults.yaml"));
			var vehicles = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "rules", "yuri-vehicles.yaml"));
			var infantry = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "rules", "yuri-infantry.yaml"));
			var naval = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "rules", "yuri-naval.yaml"));
			var structures = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "rules", "yuri-structures.yaml"));
			var balance = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "rules", "yr-balance-overrides.yaml"));
			var weapons = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "weapons", "yuri-weapons.yaml"));
			var balanceWeapons = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "weapons", "yr-balance-weapons.yaml"));
			var voices = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "audio", "yuri-voices.yaml"));
			var miscSeq = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "sequences", "yuri-misc.yaml"));

			// Magnetron lift/pull/drop + elite pull
			Assert.That(defaults, Does.Contain("YrMagnetronVictim:"));
			Assert.That(defaults, Does.Contain("PauseOnCondition: chronodisable || magnetron-lifted"));
			Assert.That(vehicles, Does.Contain("YrMagnetronBeam:"));
			Assert.That(vehicles, Does.Contain("Weapon: YrMagneticBeamE"));
			Assert.That(weapons, Does.Contain("YrMagneticBeamE:"));

			// Floating Disc drain + beam + voice + elite laser
			Assert.That(vehicles, Does.Contain("YrFloatingDiscDrain:"));
			Assert.That(vehicles, Does.Contain("DrainVoice: Drain"));
			Assert.That(voices, Does.Contain("Drain: vflosta, vflostb, vflostd, vfloste, vflostf"));
			Assert.That(miscSeq, Does.Contain("Filename: yrconquer|diskray.shp"));
			Assert.That(balance, Does.Contain("DrainType: Power"));
			Assert.That(balance, Does.Contain("DrainType: Cash"));
			Assert.That(balance, Does.Contain("DrainType: Disable"));
			Assert.That(balance, Does.Contain("DrainType: Superweapon"));
			Assert.That(weapons, Does.Contain("YrDiskLaserE:"));
			Assert.That(weapons, Does.Contain("Damage: 120"));

			// Chaos Drone Berserk + deploy + immune
			Assert.That(defaults, Does.Contain("YrBerserkable:"));
			Assert.That(defaults, Does.Contain("RejectsOrders@BERSERK:"));
			Assert.That(vehicles, Does.Contain("-YrBerserkable:"));
			Assert.That(vehicles, Does.Contain("YrChaosDeploy:"));
			Assert.That(weapons, Does.Contain("Warhead@1Berserk: YrBerserk"));
			Assert.That(miscSeq, Does.Contain("Filename: yrconquer|cdgas.shp"));

			// Virus poison cloud + immune Virus
			Assert.That(defaults, Does.Contain("YrVirusVictim:"));
			Assert.That(infantry, Does.Contain("-YrVirusVictim:"));
			Assert.That(infantry, Does.Contain("TargetTypes: PoisonImmune"));
			Assert.That(weapons, Does.Contain("VirusDeath"));
			Assert.That(miscSeq, Does.Contain("Filename: yrconquer|virusd.shp"));
			Assert.That(miscSeq, Does.Contain("Filename: yrconquer|txgasg.shp"));

			// Yuri Prime building Mind Control + SuperPsiWave + Slave Miner immunity + Elite upgrades
			Assert.That(defaults, Does.Contain("TargetTypes: MindControlBuilding"));
			Assert.That(structures, Does.Contain("-MindControllable:"));
			Assert.That(structures, Does.Contain("-Targetable@MCB:"));
			Assert.That(balance, Does.Contain("Weapon: SuperPsiWave"));
			Assert.That(balance, Does.Contain("ValidTargets: MindControl, MindControlBuilding"));
			Assert.That(balanceWeapons, Does.Contain("SuperPsiWave:"));
			Assert.That(balanceWeapons, Does.Contain("ValidTargets: MindControl, MindControlBuilding"));
			Assert.That(naval, Does.Contain("Weapon: YrBoomerTorpedoE"));
			Assert.That(naval, Does.Contain("DetectCloaked:"));
			Assert.That(weapons, Does.Contain("Yr20mmRapidE:"));
			Assert.That(weapons, Does.Contain("YrBoomerTorpedoE:"));
			Assert.That(weapons, Does.Contain("Damage: 130"));
		}

		[Test]
		public void SpyInfiltrationAndSellSurvivorsCoverAllYuriBuildings()
		{
			var root = FindRepoRoot();
			var structures = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "rules", "yuri-structures.yaml"));
			var defaults = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "rules", "yuri-defaults.yaml"));
			var infantry = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "rules", "yuri-infantry.yaml"));
			var vehicles = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "rules", "yuri-vehicles.yaml"));

			Assert.That(structures, Does.Contain("InfiltrateForPowerOutage:"));
			Assert.That(structures, Does.Contain("Proxy: barracks.infiltrated"));
			Assert.That(structures, Does.Contain("Proxy: warfactory.infiltrated"));
			Assert.That(structures, Does.Contain("InfiltrateForExploration:"));
			Assert.That(structures, Does.Contain("InfiltrateForCash:"));
			Assert.That(structures, Does.Contain("InfiltrateForSupportPowerReset:"));
			Assert.That(defaults, Does.Contain("SpawnActorsOnSell@yuri:"));
			Assert.That(infantry, Does.Contain("Prerequisites: barracks.infiltrated"));
			Assert.That(vehicles, Does.Contain("Prerequisites: warfactory.infiltrated"));
		}

		[Test]
		public void TechSecretLabExposesPrerequisitesAndAresAltPrereqsParsesSemicolonBranches()
		{
			var labInfo = (ITechTreePrerequisiteInfo)new YrTechSecretLabInfo();
			var prereqs = labInfo.Prerequisites(null).ToList();
			Assert.That(prereqs, Does.Contain("secretlab.snipe"));
			Assert.That(prereqs, Does.Contain("secretlab.deso"));
			Assert.That(prereqs, Does.Contain("secretlab.yuriclone"));
			Assert.That(prereqs, Does.Contain("secretlab.gtgcan"));
			Assert.That(prereqs.Count, Is.EqualTo(8));

			// Verify AresAlternativePrerequisites correctly splits FieldLoader's comma-split string[]
			// back into semicolon-separated OR-branches with comma-separated AND-terms.
			var altInfo = new AresAlternativePrerequisitesInfo();
			typeof(AresAlternativePrerequisitesInfo).GetField("Prerequisite").SetValue(altInfo, "secretlab.or.snipe");
			typeof(AresAlternativePrerequisitesInfo).GetField("Branches").SetValue(
				altInfo,
				new[] { "radar", "infantry.england; barracks", "secretlab.snipe" });

			var dummyActor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			var altTrait = new AresAlternativePrerequisites(dummyActor, altInfo);
			var parsed = (string[][])typeof(AresAlternativePrerequisites)
				.GetField("parsedBranches", BindingFlags.Instance | BindingFlags.NonPublic)
				.GetValue(altTrait);

			Assert.That(parsed, Is.Not.Null);
			Assert.That(parsed.Length, Is.EqualTo(2));
			Assert.That(parsed[0], Is.EqualTo(new[] { "radar", "infantry.england" }));
			Assert.That(parsed[1], Is.EqualTo(new[] { "barracks", "secretlab.snipe" }));

			var infoPrereqs = ((ITechTreePrerequisiteInfo)altInfo).Prerequisites(null).ToList();
			Assert.That(infoPrereqs, Is.EqualTo(new[] { "secretlab.or.snipe" }));
		}

		[Test]
		public void YuriVisualPolishBeamsGrinderCitadelWallDominatorAndCosmonautAreConfigured()
		{
			var root = FindRepoRoot();
			var modYaml = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "mod.yaml"));
			var structures = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "rules", "yuri-structures.yaml"));
			var structSeq = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "sequences", "yuri-structures.yaml"));
			var miscSeq = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "sequences", "yuri-misc.yaml"));
			var weapons = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "weapons", "yuri-weapons.yaml"));
			var balanceWeapons = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "weapons", "yr-balance-weapons.yaml"));
			var overrideWeapons = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "weapons", "yr-weapons-overrides.yaml"));
			var ra2MiscWeapons = File.ReadAllText(Path.Combine(root.FullName, "mods", "ra2", "weapons", "misc.yaml"));
			var campaignActors = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "rules", "yr-campaign-actors.yaml"));
			var campaignSeq = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "sequences", "yr-campaign-actors.yaml"));

			// 1. Citadel Wall uses authentic YR genermd/snowmd sprites instead of RA2 purple Firestorm placeholder.
			Assert.That(modYaml, Does.Contain("~snowmd.mix: yrsnow"));
			Assert.That(structSeq, Does.Contain("Filename: yrgeneric|ggfwll.shp"));
			Assert.That(structSeq, Does.Contain("SNOW: yrsnow|gafwll.shp"));

			// 2. Grinder displays stationary idle hooks & crane when not grinding.
			Assert.That(structSeq, Does.Contain("idle-hooks:"));
			Assert.That(structSeq, Does.Contain("idle-crane:"));
			Assert.That(structures, Does.Contain("WithIdleOverlay@idle-hooks:"));
			Assert.That(structures, Does.Contain("WithIdleOverlay@idle-crane:"));

			// 3. Yuri War Factory opens roof for Kirov (zep) & helicopters (shad, schp).
			Assert.That(structures, Does.Contain("GrantConditionOnProduction@zeppelins:"));
			Assert.That(structures, Does.Contain("Actors: zep"));
			Assert.That(structures, Does.Contain("Actors: shad, schp"));

			// 4. Chaos Drone gas ring & Psychic Dominator blast ring render flat above ground (ZRamp: 1 + depth offset).
			Assert.That(miscSeq, Does.Contain("Offset: 0, 0, 128"));
			Assert.That(miscSeq, Does.Contain("ZRamp: 1"));

			// 5. Psychic Dominator uses retail CellSpread: 7 Ra2AreaDamage and no duplicate LaunchSound.
			Assert.That(weapons, Does.Contain("Warhead@1Dam: Ra2AreaDamage"));
			Assert.That(weapons, Does.Contain("CellSpread: 7"));
			Assert.That(weapons, Does.Contain("ArmorPercentages: 0, 0, 0, 0, 0, 0, 100, 100, 6, 0, 0"));
			Assert.That(structures, Does.Not.Contain("LaunchSound: spsydom.wav"));

			// 6. Prism-style glowing beams: MindControl (Yuri Clone/Prime/Mastermind/Psychic Tower), Magnetron, Cosmonaut.
			Assert.That(ra2MiscWeapons, Does.Contain("Duration: 20"));
			Assert.That(weapons, Does.Contain("WaveAmplitude: 180"));
			Assert.That(overrideWeapons, Does.Contain("Projectile: PrismLaser"));
			Assert.That(overrideWeapons, Does.Contain("ReloadDelay: 45"));

			// 7. Yuri Clone (7c0) vs Yuri Prime (10c0) mind control range distinction.
			Assert.That(ra2MiscWeapons, Does.Contain("Range: 7c0"));
			Assert.That(balanceWeapons, Does.Contain("Range: 10c0"));

			// 8. Cosmonaut (lunr) uses RocketeerSequence flight frames (fly: 292, shoot-air: 370) & LUNR flight stats.
			Assert.That(campaignActors, Does.Contain("JumpjetTurnRate: 10"));
			Assert.That(campaignActors, Does.Contain("JumpjetAccel: 10"));
			Assert.That(campaignSeq, Does.Contain("Start: 292"));
			Assert.That(campaignSeq, Does.Contain("Start: 370"));

			// 9. Ra2GlowingBeamRenderable (Magnetron) and Ra2SmoothArcRenderable (Mind Control) construct cleanly.
			var smoothArc = new Ra2SmoothArcRenderable(
				WPos.Zero, new WPos(2048, 0, 0), new WAngle(64), 20,
				Color.Purple, 1.9f, 0.8f, 1.0f, 2047, WDist.Zero, aboveShroud: true);
			var wave = Ra2GlowingBeamRenderable.CreateMagnetronWave(
				WPos.Zero, new WPos(3072, 1024, 512), 12, 180, 24, 0.0,
				Color.FromArgb(255, 255, 184, 255), 3, true, 0, 30, 2048, WDist.Zero);
			Assert.That(smoothArc, Is.InstanceOf<OpenRA.Graphics.IFinalizedRenderable>());
			Assert.That(wave, Is.InstanceOf<OpenRA.Graphics.IWorldPixelBlendRenderable>());
			// 10. Magnetron ClampToMap must use isometric map.CellContaining/map.Contains (never map.Bounds * 1024).
			var magnetronCode = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Traits", "Yuri", "YrMagnetron.cs"));
			Assert.That(magnetronCode, Does.Contain("map.CellContaining(new WPos(x, y, 0))"));
			Assert.That(magnetronCode, Does.Not.Contain("bounds.Left * 1024"));
		}
	}
}
