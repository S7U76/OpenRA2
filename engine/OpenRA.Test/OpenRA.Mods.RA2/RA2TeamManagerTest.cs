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
using OpenRA.Mods.RA2.AI;
using OpenRA.Mods.RA2.FileFormats.Mpr;
using OpenRA.Mods.RA2.Mods;

namespace OpenRA.Test
{
	[TestFixture]
	public class RA2TeamManagerTest
	{
		[Test]
		public void EvaluatesAllAiTriggerConditionTypesAndOperators()
		{
			var enemyNuke = new RA2AiTrigger
			{
				ConditionType = RA2AiTriggerConditionType.EnemyOwns,
				ConditionObject = "namisl",
				CompareCount = 1,
				CompareOperator = RA2AiCompareOp.GreaterOrEqual
			};

			Assert.That(RA2TeamManager.EvaluateCondition(enemyNuke, 5000, _ => 0, n => n == "namisl" ? 1 : 0, _ => 0,
				() => false, () => false, () => false, () => false), Is.True);
			Assert.That(RA2TeamManager.EvaluateCondition(enemyNuke, 5000, _ => 0, _ => 0, _ => 0,
				() => false, () => false, () => false, () => false), Is.False);

			var neutralOil = new RA2AiTrigger
			{
				ConditionType = RA2AiTriggerConditionType.NeutralOwns,
				ConditionObject = "caoild",
				CompareCount = 1,
				CompareOperator = RA2AiCompareOp.GreaterOrEqual
			};

			Assert.That(RA2TeamManager.EvaluateCondition(neutralOil, 0, _ => 0, _ => 0, n => n == "caoild" ? 2 : 0,
				() => false, () => false, () => false, () => false), Is.True);

			var moneyPool = new RA2AiTrigger
			{
				ConditionType = RA2AiTriggerConditionType.OwnerHasMoney,
				CompareCount = 0,
				CompareOperator = RA2AiCompareOp.GreaterOrEqual
			};

			Assert.That(RA2TeamManager.EvaluateCondition(moneyPool, 0, _ => 0, _ => 0, _ => 0,
				() => false, () => false, () => false, () => false), Is.True);

			var chronoReady = new RA2AiTrigger
			{
				ConditionType = RA2AiTriggerConditionType.ChronosphereReady
			};

			Assert.That(RA2TeamManager.EvaluateCondition(chronoReady, 0, _ => 0, _ => 0, _ => 0,
				() => false, () => false, () => false, () => true), Is.True);
			Assert.That(RA2TeamManager.EvaluateCondition(chronoReady, 0, _ => 0, _ => 0, _ => 0,
				() => false, () => false, () => false, () => false), Is.False);
		}

		[Test]
		public void WeightedSelectionAndUnitAliasesWorkDeterministically()
		{
			var t1 = new RA2AiTrigger { Id = "T1", Weight = 10 };
			var t2 = new RA2AiTrigger { Id = "T2", Weight = 90 };
			var candidates = new List<(RA2AiTrigger, double)> { (t1, 10.0), (t2, 90.0) };

			Assert.That(RA2TeamManager.PickWeightedTrigger(candidates, _ => 5.0).Id, Is.EqualTo("T1"));
			Assert.That(RA2TeamManager.PickWeightedTrigger(candidates, _ => 50.0).Id, Is.EqualTo("T2"));

			Assert.That(RA2TeamManager.ResolveUnitAlias("ADOG"), Is.EqualTo("dog"));
			Assert.That(RA2TeamManager.ResolveUnitAlias("SENGINEER"), Is.EqualTo("engineer"));
			Assert.That(RA2TeamManager.ResolveUnitAlias("YENGINEER"), Is.EqualTo("yeng"));

			const string AiIni = @"
[TaskForces]
0=TFY

[TFY]
Name=Yuri Oil Capture
0=2,YENGINEER
1=3,BRUTE
";
			var doc = RA2ModAiCompiler.ParseAiIni(new[] { MprIniReader.Parse(AiIni, "aimd.ini") });
			Assert.That(doc.TaskForces["TFY"].Units, Is.EqualTo(new[] { (2, "yeng"), (3, "brute") }));
		}
	}
}
