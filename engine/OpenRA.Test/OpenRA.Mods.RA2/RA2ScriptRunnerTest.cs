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
using NUnit.Framework;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.AI;
using OpenRA.Mods.RA2.FileFormats.Mpr;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Traits;

namespace OpenRA.Test
{
	[TestFixture]
	public class RA2ScriptRunnerTest
	{
		static ActorInfo MakeActor(string name, params TraitInfo[] traits) => new(name, traits);

		static PowerInfo Power(int amount)
		{
			var info = new PowerInfo();
			FieldLoader.LoadField(info, "Amount", amount.ToString());
			info.RulesetLoaded(null, null);
			return info;
		}

		[Test]
		public void ResolvesBuildingTypeIndicesFromRulesIniWithHighModeBitsStripped()
		{
			const string Rules = @"
[BuildingTypes]
0=GAPOWR
1=GAREFN
2=GACNST
3=GAPILE
4=GASAND
5=GADEPT
6=GATECH
7=GAWEAP
";
			var cfg = RA2AiRulesConfig.Parse(MprIniReader.Parse(Rules, "rulesmd.ini"));

			Assert.That(cfg.ResolveBuildingTypeIndex(0), Is.EqualTo("gapowr"));
			Assert.That(cfg.ResolveBuildingTypeIndex(1), Is.EqualTo("garefn"));
			Assert.That(cfg.ResolveBuildingTypeIndex(2), Is.EqualTo("gacnst"));

			// (mode=2 << 16) | idx=6 -> 131078 -> gatech
			Assert.That(cfg.ResolveBuildingTypeIndex(131078), Is.EqualTo("gatech"));

			// (mode=3 << 16) | idx=1 -> 196609 -> garefn
			Assert.That(cfg.ResolveBuildingTypeIndex(196609), Is.EqualTo("garefn"));
			Assert.That(cfg.ResolveBuildingTypeIndex(999), Is.EqualTo(""));
		}

		[Test]
		public void MatchesAttackCategoriesForStructuresFactoriesPowerDefensesAndTech()
		{
			const string Rules = @"
[AI]
BuildConst=GACNST,NACNST,YACNST
BuildPower=GAPOWR,NAPOWR,YAPOWR
BuildRefinery=GAREFN,NAREFN,YAREFN
BuildBarracks=GAPILE,NAHAND,YABRCK
BuildWeapons=GAWEAP,NAWEAP,YAWEAP
BuildDefense=ATESLA,TESLA
AlliedBaseDefenses=GAPILL,ATESLA,NASAM
NeutralTechBuildings=CAAIRP,CAOILD
";
			var cfg = RA2AiRulesConfig.Parse(MprIniReader.Parse(Rules, "rulesmd.ini"));

			var powerPlant = MakeActor("gapowr", new BuildingInfo(), Power(200));
			var warFactory = MakeActor("gaweap", new BuildingInfo());
			var prismTower = MakeActor("atesla", new BuildingInfo());
			var oilDerrick = MakeActor("caoild", new BuildingInfo());
			var harvester = MakeActor("cmin", new MobileInfo());

			Assert.That(RA2ScriptRunner.MatchesAttackCategory(powerPlant, 9, cfg), Is.True);
			Assert.That(RA2ScriptRunner.MatchesAttackCategory(warFactory, 6, cfg), Is.True);
			Assert.That(RA2ScriptRunner.MatchesAttackCategory(warFactory, 9, cfg), Is.False);
			Assert.That(RA2ScriptRunner.MatchesAttackCategory(prismTower, 7, cfg), Is.True);
			Assert.That(RA2ScriptRunner.MatchesAttackCategory(oilDerrick, 11, cfg), Is.True);
			Assert.That(RA2ScriptRunner.MatchesAttackCategory(harvester, 3, cfg), Is.True);
			Assert.That(RA2ScriptRunner.MatchesAttackCategory(harvester, 2, cfg), Is.False);
		}

		[Test]
		public void SupportsAttackMoveRequiresAttackMoveTraitAndResolveDeployOrderHandlesSpecialUnits()
		{
			// Units without AttackMoveInfo (e.g. yuri, mind, v3, dron, dog, dtruck, terror, ivan, aegis, carrier, dred)
			// must NOT be treated as supporting AttackMove even though they have AttackBaseInfo + MobileInfo.
			var yuriWithoutAttackMove = MakeActor("yuri", new MobileInfo(), new AttackFrontalInfo());
			var v3WithoutAttackMove = MakeActor("v3", new MobileInfo(), new AttackFrontalInfo());
			Assert.That(RA2ScriptRunner.SupportsAttackMove(yuriWithoutAttackMove), Is.False);
			Assert.That(RA2ScriptRunner.SupportsAttackMove(v3WithoutAttackMove), Is.False);

			// Real AttackMoveInfo present -> supported.
			var attackMoveType = typeof(MobileInfo).Assembly.GetType("OpenRA.Mods.Common.Traits.AttackMoveInfo");
			var attackMoveInfo = (TraitInfo)System.Activator.CreateInstance(attackMoveType);
			var tankWithAttackMove = MakeActor("mtnk", new MobileInfo(), new AttackTurretedInfo(), attackMoveInfo);
			Assert.That(RA2ScriptRunner.SupportsAttackMove(tankWithAttackMove), Is.True);

			// Deploy orders for special units: Siege Chopper, Yuri Timed Deploy, MCV, GI/GGI/Deso, and suicide exclusion.
			var schp = MakeActor("schp", new YrSiegeChopperDeployInfo());
			var yuriTimed = MakeActor("yuri", new GrantTimedConditionOnDeployInfo());
			var mcv = MakeActor("amcv", new TransformsInfo());
			var ggi = MakeActor("ggi", new GrantConditionOnDeployInfo());

			var killsSelfType = typeof(MobileInfo).Assembly.GetType("OpenRA.Mods.Common.Traits.KillsSelfInfo");
			var killsSelfInfo = (TraitInfo)System.Activator.CreateInstance(killsSelfType);
			var terror = MakeActor("terror", new GrantConditionOnDeployInfo(), killsSelfInfo);
			var dtruck = MakeActor("dtruck", new GrantConditionOnDeployInfo(), killsSelfInfo);

			Assert.That(RA2ScriptRunner.ResolveDeployOrder(schp), Is.EqualTo("YrSiegeDeploy"));
			Assert.That(RA2ScriptRunner.ResolveDeployOrder(yuriTimed), Is.EqualTo("GrantTimedConditionOnDeploy"));
			Assert.That(RA2ScriptRunner.ResolveDeployOrder(mcv), Is.EqualTo("DeployTransform"));
			Assert.That(RA2ScriptRunner.ResolveDeployOrder(ggi), Is.EqualTo("GrantConditionOnDeploy"));
			Assert.That(RA2ScriptRunner.ResolveDeployOrder(terror), Is.Null);
			Assert.That(RA2ScriptRunner.ResolveDeployOrder(dtruck), Is.Null);

			// Chrono teleport movement detection via PortableChronoInfo.TeleportOnMove for ccomand and civan.
			var portableChronoType = typeof(OpenRA.Mods.Cnc.Traits.ChronoshiftableInfo).Assembly.GetType("OpenRA.Mods.Cnc.Traits.PortableChronoInfo");
			var chronoOnMove = (TraitInfo)System.Activator.CreateInstance(portableChronoType);
			portableChronoType.GetField("TeleportOnMove").SetValue(chronoOnMove, true);
			var chronoManual = (TraitInfo)System.Activator.CreateInstance(portableChronoType);
			portableChronoType.GetField("TeleportOnMove").SetValue(chronoManual, false);

			var ccomand = MakeActor("ccomand", new MobileInfo(), chronoOnMove);
			var civan = MakeActor("civan", new MobileInfo(), chronoOnMove);
			var manualChrono = MakeActor("ctnk", new MobileInfo(), chronoManual);

			Assert.That(RA2ScriptRunner.UsesChronoTeleportMovement(ccomand), Is.True);
			Assert.That(RA2ScriptRunner.UsesChronoTeleportMovement(civan), Is.True);
			Assert.That(RA2ScriptRunner.UsesChronoTeleportMovement(manualChrono), Is.False);
		}

		[Test]
		public void ClampUvToUsableBoundsKeepsAllEdgesAndOddRowsStrictlyPlayable()
		{
			// Typical isometric UsableBounds (e.g. DEFCON 6: Left=2, Top=8, Width=102, Height=204 -> Right=104, Bottom=212).
			var usable = new Primitives.Rectangle(2, 8, 102, 204);

			// Top storage margin (V=3 < Top=8) clamps inward to Top=8.
			Assert.That(RA2ScriptRunner.ClampUvToUsableBounds(50, 3, usable), Is.EqualTo((50, 8)));

			// Bottom storage margin (V=215 >= Bottom=212) clamps inward to Bottom-1=211.
			Assert.That(RA2ScriptRunner.ClampUvToUsableBounds(50, 215, usable), Is.EqualTo((50, 211)));

			// Left margin (U=0 < Left=2) clamps to Left=2.
			Assert.That(RA2ScriptRunner.ClampUvToUsableBounds(0, 40, usable), Is.EqualTo((2, 40)));

			// Right margin on even row (V=40): 2*u + 0 < 2*104 - 1 = 207 -> max U is 103 (Right - 1).
			Assert.That(RA2ScriptRunner.ClampUvToUsableBounds(110, 40, usable), Is.EqualTo((103, 40)));

			// Right margin on odd row (V=41): 2*u + 1 < 2*104 - 1 = 207 -> max U is 102 (Right - 2).
			Assert.That(RA2ScriptRunner.ClampUvToUsableBounds(103, 41, usable), Is.EqualTo((102, 41)));

			// Interior cell remains unchanged.
			Assert.That(RA2ScriptRunner.ClampUvToUsableBounds(50, 100, usable), Is.EqualTo((50, 100)));
		}
	}
}
