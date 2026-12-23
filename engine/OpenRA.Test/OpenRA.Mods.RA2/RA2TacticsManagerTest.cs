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

using NUnit.Framework;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.AI;
using OpenRA.Mods.RA2.FileFormats.Mpr;
using OpenRA.Traits;

namespace OpenRA.Test
{
	[TestFixture]
	public class RA2TacticsManagerTest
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
		public void SuperweaponTargetScoringMatchesRulesIniPriorities()
		{
			const string Rules = @"
[AI]
BuildConst=GACNST,NACNST,YACNST
BuildPower=GAPOWR,NAPOWR,YAPOWR
BuildRefinery=GAREFN,NAREFN,YAREFN
BuildWeapons=GAWEAP,NAWEAP,YAWEAP
BuildTech=GATECH,NATECH,YATECH
AlliedBaseDefenses=GAPILL,ATESLA,NASAM

[General]
AIIonCannonConYardValue=10,10,10
AIIonCannonWarFactoryValue=100,100,100
AIIonCannonPowerValue=60,100,100
AIIonCannonTechCenterValue=100,100,100
AIIonCannonBaseDefenseValue=35,35,35
";
			var cfg = RA2AiRulesConfig.Parse(MprIniReader.Parse(Rules, "rulesmd.ini"));

			var nukeSilo = MakeActor("namisl", new BuildingInfo());
			var techLab = MakeActor("gatech", new BuildingInfo());
			var warFactory = MakeActor("gaweap", new BuildingInfo());
			var powerPlant = MakeActor("gapowr", new BuildingInfo(), Power(200));
			var defense = MakeActor("atesla", new BuildingInfo());
			var conYard = MakeActor("gacnst", new BuildingInfo());

			var swScore = RA2TacticsManager.ScoreSuperweaponActorValue(nukeSilo, cfg, RA2AiDifficulty.Brutal);
			var techScore = RA2TacticsManager.ScoreSuperweaponActorValue(techLab, cfg, RA2AiDifficulty.Brutal);
			var wfScore = RA2TacticsManager.ScoreSuperweaponActorValue(warFactory, cfg, RA2AiDifficulty.Brutal);
			var powScore = RA2TacticsManager.ScoreSuperweaponActorValue(powerPlant, cfg, RA2AiDifficulty.Brutal);
			var defScore = RA2TacticsManager.ScoreSuperweaponActorValue(defense, cfg, RA2AiDifficulty.Brutal);
			var cyScore = RA2TacticsManager.ScoreSuperweaponActorValue(conYard, cfg, RA2AiDifficulty.Brutal);

			Assert.That(swScore, Is.GreaterThan(techScore));
			Assert.That(techScore, Is.EqualTo(100));
			Assert.That(wfScore, Is.EqualTo(100));
			Assert.That(powScore, Is.EqualTo(60));
			Assert.That(defScore, Is.EqualTo(35));
			Assert.That(cyScore, Is.EqualTo(10));
		}
	}
}
