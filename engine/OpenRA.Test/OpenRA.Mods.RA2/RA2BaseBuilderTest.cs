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
using OpenRA.Traits;

namespace OpenRA.Test
{
	[TestFixture]
	public class RA2BaseBuilderTest
	{
		static ActorInfo MakeSimpleActor(string name, params TraitInfo[] traits)
		{
			return new ActorInfo(name, traits);
		}

		static RA2AiRulesConfig MakeYrRules()
		{
			const string Rules = @"
[AI]
BuildConst=GACNST,NACNST,YACNST
BuildPower=NAPOWR,GAPOWR,YAPOWR
BuildRefinery=NAREFN,GAREFN,YAREFN
BuildBarracks=NAHAND,GAPILE,YABRCK
BuildTech=NATECH,GATECH,YATECH
BuildWeapons=GAWEAP,NAWEAP,YAWEAP
BuildDefense=TESLA,ATESLA
BuildAA=NASAM,NAFLAK
BuildRadar=GAAIRC,NARADR,AMRADR,NAPSIS
BuildNavalYard=NAYARD,GAYARD,YAYARD
BuildDummy=GAPILL,NALASR,YAGGUN
AlliedBaseDefenses=GAPILL,ATESLA,NASAM
SovietBaseDefenses=NALASR,NABNKR,TESLA,NAFLAK
ThirdBaseDefenses=YAGGUN,YAPSYT,NATBNK
PowerSurplus=50
RefineryLimit=4
WarLimit=2
BarracksLimit=2
DefenseRatio=.4
AALimit=10
TeslaLimit=10

[General]
AIExtraRefineries=2,1,0
AIAlternateProductionCreditCutoff=1000
AlliedBaseDefenseCounts=25,20,6
SovietBaseDefenseCounts=25,22,6
ThirdBaseDefenseCounts=25,22,6
";
			return RA2AiRulesConfig.Parse(MprIniReader.Parse(Rules, "rulesmd.ini"));
		}

		static PowerInfo Power(int amount)
		{
			var info = new PowerInfo();
			FieldLoader.LoadField(info, "Amount", amount.ToString());
			info.RulesetLoaded(null, null);
			return info;
		}

		static ValuedInfo Valued(int cost)
		{
			var info = new ValuedInfo();
			FieldLoader.LoadField(info, "Cost", cost.ToString());
			return info;
		}

		[Test]
		public void OpeningBuildOrderFollowsPowerRefineryBarracksWarFactoryForYuri()
		{
			var rules = MakeYrRules();
			var yacnst = MakeSimpleActor("yacnst", Power(0));
			var yapowr = MakeSimpleActor("yapowr", Power(150), Valued(600));
			var yarefn = MakeSimpleActor("yarefn", Power(-50), Valued(1750));
			var yabrck = MakeSimpleActor("yabrck", Power(-10), Valued(500));
			var yaweap = MakeSimpleActor("yaweap", Power(-25), Valued(2000));
			var yapsis = MakeSimpleActor("yapsis", Power(-50), Valued(1000));
			var yatech = MakeSimpleActor("yatech", Power(-100), Valued(2000));
			var yayard = MakeSimpleActor("yayard", Power(-20), Valued(1000));

			var buildables = new List<ActorInfo> { yapowr, yarefn, yabrck, yaweap, yapsis, yatech, yayard };
			var owned = new List<ActorInfo> { yacnst };

			var step1 = RA2BaseBuilder.ChooseNextPrimaryBuilding(rules, buildables, owned, excessPower: 0, totalMoney: 10000, RA2AiDifficulty.Brutal, _ => false);
			Assert.That(step1.Name, Is.EqualTo("yapowr"));
			owned.Add(yapowr);

			var step2 = RA2BaseBuilder.ChooseNextPrimaryBuilding(rules, buildables, owned, excessPower: 150, totalMoney: 9400, RA2AiDifficulty.Brutal, _ => false);
			Assert.That(step2.Name, Is.EqualTo("yarefn"));
			owned.Add(yarefn);

			var step3 = RA2BaseBuilder.ChooseNextPrimaryBuilding(rules, buildables, owned, excessPower: 100, totalMoney: 7650, RA2AiDifficulty.Brutal, _ => false);
			Assert.That(step3.Name, Is.EqualTo("yabrck"));
			owned.Add(yabrck);

			var step4 = RA2BaseBuilder.ChooseNextPrimaryBuilding(rules, buildables, owned, excessPower: 90, totalMoney: 7150, RA2AiDifficulty.Brutal, _ => false);
			Assert.That(step4.Name, Is.EqualTo("yaweap"));
			owned.Add(yaweap);

			var step5 = RA2BaseBuilder.ChooseNextPrimaryBuilding(rules, buildables, owned, excessPower: 65, totalMoney: 5150, RA2AiDifficulty.Brutal, _ => false);
			Assert.That(step5.Name, Is.EqualTo("yapowr"));
			owned.Add(yapowr);

			var step6 = RA2BaseBuilder.ChooseNextPrimaryBuilding(rules, buildables, owned, excessPower: 215, totalMoney: 4550, RA2AiDifficulty.Brutal, _ => false);
			Assert.That(step6.Name, Is.EqualTo("yarefn"));
			owned.Add(yarefn);

			var step7 = RA2BaseBuilder.ChooseNextPrimaryBuilding(rules, buildables, owned, excessPower: 165, totalMoney: 2800, RA2AiDifficulty.Brutal, _ => false);
			Assert.That(step7.Name, Is.EqualTo("yapsis"));
			owned.Add(yapsis);

			var step8a = RA2BaseBuilder.ChooseNextPrimaryBuilding(rules, buildables, owned, excessPower: 115, totalMoney: 2800, RA2AiDifficulty.Brutal, _ => false);
			Assert.That(step8a.Name, Is.EqualTo("yapowr"));
			owned.Add(yapowr);

			var step8b = RA2BaseBuilder.ChooseNextPrimaryBuilding(rules, buildables, owned, excessPower: 265, totalMoney: 2800, RA2AiDifficulty.Brutal, _ => false);
			Assert.That(step8b.Name, Is.EqualTo("yatech"));
			owned.Add(yatech);

			var step9 = RA2BaseBuilder.ChooseNextPrimaryBuilding(rules, buildables, owned, excessPower: 165, totalMoney: 2800, RA2AiDifficulty.Brutal, _ => false);
			Assert.That(step9.Name, Is.EqualTo("yarefn"));
		}

		[Test]
		public void SupportQueueSkipsWallsAndRespectsDifficultyDefenseCaps()
		{
			var rules = MakeYrRules();
			var gawall = MakeSimpleActor("gawall", Power(0), Valued(100));
			var gapill = MakeSimpleActor("gapill", Power(0), Valued(500));
			var nasam = MakeSimpleActor("nasam", Power(-50), Valued(1000));
			var atesla = MakeSimpleActor("atesla", Power(-75), Valued(1500));
			var gaweat = MakeSimpleActor("gaweat", Power(-200), Valued(5000));

			var buildables = new List<ActorInfo> { gawall, gapill, nasam, atesla, gaweat };
			var owned = new List<ActorInfo>();
			for (var i = 0; i < 10; i++)
				owned.Add(MakeSimpleActor("gapowr", Power(200)));

			// Brutal prioritizes unlocked superweapon when power is sufficient
			var sw = RA2BaseBuilder.ChooseNextSupportBuilding(rules, buildables, owned, excessPower: 300, totalMoney: 6000, sideIndex: 1, RA2AiDifficulty.Brutal);
			Assert.That(sw.Name, Is.EqualTo("gaweat"));
			owned.Add(gaweat);

			// Next picks ground defense (never walls)
			var def1 = RA2BaseBuilder.ChooseNextSupportBuilding(rules, buildables, owned, excessPower: 200, totalMoney: 3000, sideIndex: 1, RA2AiDifficulty.Brutal);
			Assert.That(def1.Name, Is.EqualTo("gapill"));
			owned.Add(gapill);

			// Alternating heavy defense (Prism Tower)
			var def2 = RA2BaseBuilder.ChooseNextSupportBuilding(rules, buildables, owned, excessPower: 200, totalMoney: 3000, sideIndex: 1, RA2AiDifficulty.Brutal);
			Assert.That(def2.Name, Is.EqualTo("atesla"));
			owned.Add(atesla);

			// AA balance kicks in once >= 2 defenses exist with 0 AA
			var def3 = RA2BaseBuilder.ChooseNextSupportBuilding(rules, buildables, owned, excessPower: 200, totalMoney: 3000, sideIndex: 1, RA2AiDifficulty.Brutal);
			Assert.That(def3.Name, Is.EqualTo("nasam"));

			// Easy caps at 6 defenses even with 30 buildings
			var easyOwned = new List<ActorInfo>();
			for (var i = 0; i < 30; i++)
				easyOwned.Add(MakeSimpleActor("gapowr", Power(200)));
			for (var i = 0; i < 6; i++)
				easyOwned.Add(gapill);

			var easyNext = RA2BaseBuilder.ChooseNextSupportBuilding(rules, new List<ActorInfo> { gawall, gapill, nasam, atesla }, easyOwned, excessPower: 300, totalMoney: 3000, sideIndex: 1, RA2AiDifficulty.Easy);
			Assert.That(easyNext, Is.Null);
		}
	}
}
