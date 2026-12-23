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

using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.RA2.AI;
using OpenRA.Mods.RA2.FileFormats.Mpr;
using OpenRA.Mods.RA2.Mods;

namespace OpenRA.Test
{
	[TestFixture]
	public class RA2SkirmishAiDataTest
	{
		[Test]
		public void DifficultyMapsBotTypesAndSelectsTripleOrder()
		{
			Assert.That(RA2AiDifficultyExts.TryFromBotType("ra2_brutal", out var brutal), Is.True);
			Assert.That(brutal, Is.EqualTo(RA2AiDifficulty.Brutal));
			Assert.That((int)brutal, Is.EqualTo(0));

			Assert.That(RA2AiDifficultyExts.TryFromBotType("ra2_medium", out var medium), Is.True);
			Assert.That(medium, Is.EqualTo(RA2AiDifficulty.Medium));
			Assert.That((int)medium, Is.EqualTo(1));

			Assert.That(RA2AiDifficultyExts.TryFromBotType("ra2_easy", out var easy), Is.True);
			Assert.That(easy, Is.EqualTo(RA2AiDifficulty.Easy));
			Assert.That((int)easy, Is.EqualTo(2));

			Assert.That(RA2AiDifficultyExts.TryFromBotType("unknown", out _), Is.False);

			var delays = new[] { 2000, 2500, 3500 };
			Assert.That(RA2AiDifficulty.Brutal.Select(delays, 0), Is.EqualTo(2000));
			Assert.That(RA2AiDifficulty.Medium.Select(delays, 0), Is.EqualTo(2500));
			Assert.That(RA2AiDifficulty.Easy.Select(delays, 0), Is.EqualTo(3500));
		}

		[Test]
		public void ParsesFullAiIniTeamsScriptsAnd18ColumnTriggers()
		{
			const string AiIni = @"
[TaskForces]
0=TF1

[TF1]
Name=3 GIs, 3 Guards
0=3,E1
1=3,GGI
Group=-1

[ScriptTypes]
0=SC1

[SC1]
Name=Allied Refinery Guard
0=58,1
1=5,10
2=6,1

[TeamTypes]
0=TM1

[TM1]
Name=Allied Base Guard - Refine
VeteranLevel=2
MindControlDecision=1
Loadable=no
Full=yes
Annoyance=no
GuardSlower=no
House=<none>
Recruiter=yes
Autocreate=yes
Prebuild=no
Reinforce=yes
Whiner=yes
Aggressive=yes
Priority=12
Max=3
TechLevel=4
Group=-1
AvoidThreats=yes
TransportsReturnOnUnload=yes
AreTeamMembersRecruitable=no
IsBaseDefense=yes
OnlyTargetHouseEnemy=yes
Script=SC1
TaskForce=TF1

[AITriggerTypes]
0CAD0DCC-G=Allied Anti-Nuke 1 ,TM1,<all>,9,0,NAMISL,0100000003000000000000000000000000000000000000000000000000000000,70.000000,10.000000,75.000000,1,0,1,0,TM2,0,1,1
0CA6621C-G=Allied Base Guard - Basic,TM1,<all>,2,4,<none>,0500000002000000000000000000000000000000000000000000000000000000,40.000000,10.000000,40.000000,1,0,1,1,<none>,1,1,1
";

			var doc = MprIniReader.Parse(AiIni, "aimd.ini");
			var parsed = RA2ModAiCompiler.ParseAiIni(new[] { doc });

			Assert.That(parsed.TaskForces.ContainsKey("TF1"), Is.True);
			Assert.That(parsed.TaskForces["TF1"].Units, Is.EqualTo(new[] { (3, "e1"), (3, "ggi") }));

			Assert.That(parsed.ScriptTypes.ContainsKey("SC1"), Is.True);
			Assert.That(parsed.ScriptTypes["SC1"].Steps, Is.EqualTo(new[] { (58, 1), (5, 10), (6, 1) }));

			Assert.That(parsed.TeamTypes.ContainsKey("TM1"), Is.True);
			var tm = parsed.TeamTypes["TM1"];
			Assert.That(tm.VeteranLevel, Is.EqualTo(2));
			Assert.That(tm.MindControlDecision, Is.EqualTo(1));
			Assert.That(tm.Priority, Is.EqualTo(12));
			Assert.That(tm.Max, Is.EqualTo(3));
			Assert.That(tm.TechLevel, Is.EqualTo(4));
			Assert.That(tm.Full, Is.True);
			Assert.That(tm.Recruiter, Is.True);
			Assert.That(tm.AvoidThreats, Is.True);
			Assert.That(tm.TransportsReturnOnUnload, Is.True);
			Assert.That(tm.IsBaseDefense, Is.True);
			Assert.That(tm.OnlyTargetHouseEnemy, Is.True);
			Assert.That(tm.AreTeamMembersRecruitable, Is.False);

			Assert.That(parsed.AITriggers.Count, Is.EqualTo(2));

			var antiNuke = parsed.AITriggers[0];
			Assert.That(antiNuke.Id, Is.EqualTo("0CAD0DCC-G"));
			Assert.That(antiNuke.Team1Id, Is.EqualTo("TM1"));
			Assert.That(antiNuke.Team2Id, Is.EqualTo("TM2"));
			Assert.That(antiNuke.TechLevel, Is.EqualTo(9));
			Assert.That(antiNuke.ConditionType, Is.EqualTo(RA2AiTriggerConditionType.EnemyOwns));
			Assert.That(antiNuke.ConditionObject, Is.EqualTo("namisl"));
			Assert.That(antiNuke.CompareCount, Is.EqualTo(1));
			Assert.That(antiNuke.CompareOperator, Is.EqualTo(RA2AiCompareOp.GreaterOrEqual));
			Assert.That(antiNuke.Weight, Is.EqualTo(70.0));
			Assert.That(antiNuke.MinWeight, Is.EqualTo(10.0));
			Assert.That(antiNuke.MaxWeight, Is.EqualTo(75.0));
			Assert.That(antiNuke.Side, Is.EqualTo(1));
			Assert.That(antiNuke.IsBaseDefense, Is.False);
			Assert.That(antiNuke.Easy, Is.False);
			Assert.That(antiNuke.Medium, Is.True);
			Assert.That(antiNuke.Hard, Is.True);

			var basicGuard = parsed.AITriggers[1];
			Assert.That(basicGuard.ConditionType, Is.EqualTo(RA2AiTriggerConditionType.OwnerHasMoney));
			Assert.That(basicGuard.ConditionObject, Is.EqualTo(""));
			Assert.That(basicGuard.CompareCount, Is.EqualTo(5));
			Assert.That(basicGuard.CompareOperator, Is.EqualTo(RA2AiCompareOp.Equal));
			Assert.That(basicGuard.Team2Id, Is.EqualTo(""));
			Assert.That(basicGuard.IsBaseDefense, Is.True);
			Assert.That(basicGuard.Easy, Is.True);

			var dataset = new RA2SkirmishAiDataset("yr", new RA2AiRulesConfig(), parsed);
			Assert.That(dataset.GetEligibleTriggers(1, RA2AiDifficulty.Easy).Select(t => t.Id).ToArray(), Is.EqualTo(new[] { "0CA6621C-G" }));
			Assert.That(dataset.GetEligibleTriggers(1, RA2AiDifficulty.Brutal).Count(), Is.EqualTo(2));
			Assert.That(dataset.GetEligibleTriggers(2, RA2AiDifficulty.Brutal).Count(), Is.EqualTo(0));
		}

		[Test]
		public void ParsesRulesIniAiGeneralAndIqSections()
		{
			const string RulesIni = @"
[AI]
BuildConst=GACNST,NACNST,YACNST
BuildPower=NAPOWR,GAPOWR,YAPOWR
BuildRefinery=NAREFN,GAREFN,YAREFN
PowerSurplus=50
PowerEmergency=75%
AIForcePredictionFudge=5,25,80
RefineryLimit=4

[General]
TeamDelays=2000,2500,3500
AIHateDelays=30,50,70
MultiplayerAICM=400,0,0
AIVirtualPurifiers=4,2,0
PurifierBonus=.25
HarvestersPerRefinery=2
AlliedBaseDefenseCounts=25,20,6
SovietBaseDefenseCounts=25,22,6
ThirdBaseDefenseCounts=25,22,6
AIAutoDeployFrameDelay=15,25,100
AITriggerSuccessWeightDelta=20
AITriggerFailureWeightDelta=-50

[IQ]
MaxIQLevels=5
SuperWeapons=4
Production=5
";

			var doc = MprIniReader.Parse(RulesIni, "rulesmd.ini");
			var cfg = RA2AiRulesConfig.Parse(doc);

			Assert.That(cfg.BuildConst, Is.EqualTo(new[] { "gacnst", "nacnst", "yacnst" }));
			Assert.That(cfg.BuildPower, Is.EqualTo(new[] { "napowr", "gapowr", "yapowr" }));
			Assert.That(cfg.PowerEmergency, Is.EqualTo(0.75).Within(0.0001));
			Assert.That(cfg.TeamDelays, Is.EqualTo(new[] { 2000, 2500, 3500 }));
			Assert.That(cfg.AIForcePredictionFudge, Is.EqualTo(new[] { 5, 25, 80 }));
			Assert.That(cfg.HarvestersPerRefinery, Is.EqualTo(new[] { 2, 2, 2 }));
			Assert.That(cfg.GetVirtualPurifierBonusPercent(RA2AiDifficulty.Brutal), Is.EqualTo(100));
			Assert.That(cfg.GetVirtualPurifierBonusPercent(RA2AiDifficulty.Medium), Is.EqualTo(50));
			Assert.That(cfg.GetVirtualPurifierBonusPercent(RA2AiDifficulty.Easy), Is.EqualTo(0));
			Assert.That(cfg.GetBaseDefenseCount(1, RA2AiDifficulty.Easy), Is.EqualTo(6));
			Assert.That(cfg.GetBaseDefenseCount(2, RA2AiDifficulty.Medium), Is.EqualTo(22));
			Assert.That(cfg.GetBaseDefenseCount(3, RA2AiDifficulty.Brutal), Is.EqualTo(25));
			Assert.That(cfg.IQSuperWeapons, Is.EqualTo(4));
		}
	}
}
