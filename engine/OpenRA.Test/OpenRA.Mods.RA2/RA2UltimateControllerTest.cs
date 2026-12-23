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
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Test
{
	[TestFixture]
	public class RA2UltimateControllerTest
	{
		static ActorInfo MakeUnit(string name, int cost, bool hasAttack = true)
		{
			var valued = CreateValued(cost);
			return hasAttack
				? new ActorInfo(name, valued, new AttackFrontalInfo())
				: new ActorInfo(name, valued);
		}

		[Test]
		public void UltimateDifficultyMapsToBrutalRulesIndexAndRecognizesBotType()
		{
			Assert.That(RA2AiDifficultyExts.TryFromBotType("ra2_ultimate", out var diff), Is.True);
			Assert.That(diff, Is.EqualTo(RA2AiDifficulty.Ultimate));
			Assert.That(diff.IsUltimate(), Is.True);
			Assert.That(diff.ToRulesIndex(), Is.EqualTo(0));
			Assert.That(diff.Select(new[] { 2000, 2500, 3500 }, 999), Is.EqualTo(2000));
		}

		[Test]
		public void ChooseCounterVehicleCountersEnemyAirAndTurretWalls()
		{
			var fv = MakeUnit("fv", 600);
			var mtnk = MakeUnit("mtnk", 700);
			var sref = MakeUnit("sref", 1200);
			var bfrt = MakeUnit("bfrt", 2000);
			var buildables = new[] { fv, mtnk, sref, bfrt };
			var owned = new Dictionary<string, int>();

			// Enemy air threat with low AA -> must pick IFV (fv).
			var airThreats = new RA2EnemyThreatProfile(airUnits: 4, heavyArmor: 2, infantry: 5, baseDefenses: 2, superweapons: 0, harvesters: 2);
			var airCounter = RA2UltimateController.ChooseCounterVehicle(buildables, airThreats, owned, currentAntiAir: 1, cash: 5000, _ => 0);
			Assert.That(airCounter.Name, Is.EqualTo("fv"));

			// Enemy heavy defense wall with no air threat -> picks siege unit (sref) when roll < 45.
			var turtleThreats = new RA2EnemyThreatProfile(airUnits: 0, heavyArmor: 2, infantry: 4, baseDefenses: 8, superweapons: 1, harvesters: 2);
			var siegeCounter = RA2UltimateController.ChooseCounterVehicle(buildables, turtleThreats, owned, currentAntiAir: 4, cash: 5000, _ => 0);
			Assert.That(siegeCounter.Name, Is.EqualTo("sref"));

			// Open armor battle -> picks top-tier elite armor (bfrt).
			var armorThreats = new RA2EnemyThreatProfile(airUnits: 0, heavyArmor: 8, infantry: 4, baseDefenses: 2, superweapons: 0, harvesters: 2);
			var armorCounter = RA2UltimateController.ChooseCounterVehicle(buildables, armorThreats, owned, currentAntiAir: 4, cash: 5000, _ => 0);
			Assert.That(armorCounter.Name, Is.EqualTo("bfrt"));
		}

		[Test]
		public void UltimateBaseBuilderScalesToFourRefineriesAndFourWarFactories()
		{
			var rules = new RA2AiRulesConfig();
			var power = new ActorInfo("gapowr", new BuildingInfo(), CreatePower(200), CreateValued(800));
			var refn = new ActorInfo("garefn", new BuildingInfo(), CreatePower(-50), CreateValued(2000));
			var bar = new ActorInfo("gapile", new BuildingInfo(), CreatePower(-10), CreateValued(500));
			var wf = new ActorInfo("gaweap", new BuildingInfo(), CreatePower(-25), CreateValued(2000));
			var radar = new ActorInfo("amradr", new BuildingInfo(), CreatePower(-50), CreateValued(1000));
			var tech = new ActorInfo("gatech", new BuildingInfo(), CreatePower(-100), CreateValued(2000));

			var buildables = new[] { power, refn, bar, wf, radar, tech };
			var owned = new[] { power, power, power, refn, refn, refn, refn, bar, wf, wf, wf, radar, tech };

			// With 3 War Factories and $8000 cash, Ultimate builds a 4th War Factory; Brutal stops at 2.
			var ultPick = RA2BaseBuilder.ChooseNextPrimaryBuilding(rules, buildables, owned, excessPower: 400, totalMoney: 8000, RA2AiDifficulty.Ultimate);
			var brutalPick = RA2BaseBuilder.ChooseNextPrimaryBuilding(rules, buildables, owned, excessPower: 400, totalMoney: 8000, RA2AiDifficulty.Brutal);

			Assert.That(ultPick?.Name, Is.EqualTo("gaweap"));
			Assert.That(brutalPick?.Name, Is.Not.EqualTo("gaweap"));
		}

		[Test]
		public void ComputeWeakestFlankWaypointAvoidsHeavilyTurretedFront()
		{
			var ownBase = new CPos(20, 50);
			var enemyBase = new CPos(80, 50);

			// Heavy turret wall on the West (front facing ownBase), North, and South; East side is undefended.
			var defenses = new[]
			{
				new CPos(66, 50), new CPos(67, 48), new CPos(67, 52), // West front wall
				new CPos(80, 36), new CPos(82, 37), // North wall
				new CPos(80, 64), new CPos(78, 63), // South wall
			};

			var flank = RA2UltimateController.ComputeWeakestFlankWaypoint(ownBase, enemyBase, defenses, _ => true);

			// Must choose the undefended East flank (94, 50).
			Assert.That(flank, Is.EqualTo(new CPos(94, 50)));
		}

		[Test]
		public void ComputeDodgeEscapeCellMovesRadiallyOutOfBlastZone()
		{
			var dangerCenter = new CPos(50, 50);
			var unitCell = new CPos(54, 50);

			var escape = RA2UltimateController.ComputeDodgeEscapeCell(unitCell, dangerCenter, safeDistance: 13, _ => true);
			Assert.That(escape.HasValue, Is.True);
			Assert.That((escape.Value - dangerCenter).LengthSquared, Is.GreaterThanOrEqualTo(160));
			Assert.That(escape.Value.X, Is.GreaterThan(unitCell.X));
		}

		[Test]
		public void FlankAndDodgeNeverSelectCellsOutsidePlayableBounds()
		{
			// Playable box: X in [10..90], Y in [10..90]. Enemy base sits near the East map edge at (85, 50).
			static bool IsInsidePlayable(CPos c) => c.X >= 10 && c.X <= 90 && c.Y >= 10 && c.Y <= 90;

			// Even though the East side (99, 50) has zero turrets, it is outside playable bounds and MUST be rejected.
			var defenses = new[] { new CPos(71, 50), new CPos(85, 36), new CPos(85, 64) };
			var flank = RA2UltimateController.ComputeWeakestFlankWaypoint(new CPos(20, 50), new CPos(85, 50), defenses, IsInsidePlayable);
			Assert.That(IsInsidePlayable(flank), Is.True);

			// Superweapon dodge near the East edge must pick a rotated in-bounds cell rather than pushing units off-map.
			var escape = RA2UltimateController.ComputeDodgeEscapeCell(new CPos(86, 50), new CPos(82, 50), safeDistance: 13, IsInsidePlayable);
			Assert.That(escape.HasValue, Is.True);
			Assert.That(IsInsidePlayable(escape.Value), Is.True);
		}

		[Test]
		public void UltimateSuperweaponPrioritizesSuperweaponsConYardAndPowerGrid()
		{
			var rules = new RA2AiRulesConfig();
			var nukeSilo = new ActorInfo("namisl", new BuildingInfo());
			var conYard = new ActorInfo("nacnst", new BuildingInfo());
			var power = new ActorInfo("napowr", new BuildingInfo());
			var defense = new ActorInfo("nalasr", new BuildingInfo());

			var swScore = RA2TacticsManager.ScoreSuperweaponActorValue(nukeSilo, rules, RA2AiDifficulty.Ultimate);
			var cyScore = RA2TacticsManager.ScoreSuperweaponActorValue(conYard, rules, RA2AiDifficulty.Ultimate);
			var powScore = RA2TacticsManager.ScoreSuperweaponActorValue(power, rules, RA2AiDifficulty.Ultimate);
			var defScore = RA2TacticsManager.ScoreSuperweaponActorValue(defense, rules, RA2AiDifficulty.Ultimate);

			Assert.That(swScore, Is.GreaterThan(cyScore));
			Assert.That(cyScore, Is.GreaterThan(powScore));
			Assert.That(powScore, Is.GreaterThan(defScore));
		}

		[Test]
		public void ChronoLegionnaireDetectedForTeleportMovementAndYrAliasesResolved()
		{
			var cleg = MakeUnit("cleg", 1500);
			var mtnk = MakeUnit("mtnk", 700);
			Assert.That(RA2ScriptRunner.UsesChronoTeleportMovement(cleg), Is.True);
			Assert.That(RA2ScriptRunner.UsesChronoTeleportMovement(mtnk), Is.False);
			Assert.That(global::OpenRA.Mods.RA2.Traits.RocketeerTargetRules.ResolveNativeName("yuriprime"), Is.EqualTo("YURIPR"));
			Assert.That(global::OpenRA.Mods.RA2.Traits.RocketeerTargetRules.ResolveNativeName("yeng"), Is.EqualTo("YENGINEER"));
		}

		[Test]
		public void Phase4AlliedPushEarlyRushAndTransportPassengerScoringWork()
		{
			// Allied synchronized push: joins when ally is attacking, own base is safe, and staging >= 6.
			Assert.That(RA2UltimateController.ShouldJoinAlliedPush(ownStagingCount: 6, ownBaseUnderAttack: false, allyAttacking: true), Is.True);
			Assert.That(RA2UltimateController.ShouldJoinAlliedPush(ownStagingCount: 5, ownBaseUnderAttack: false, allyAttacking: true), Is.False);
			Assert.That(RA2UltimateController.ShouldJoinAlliedPush(ownStagingCount: 8, ownBaseUnderAttack: true, allyAttacking: true), Is.False);
			Assert.That(RA2UltimateController.ShouldJoinAlliedPush(ownStagingCount: 8, ownBaseUnderAttack: false, allyAttacking: false), Is.False);

			// Minute 2-3 Early Rush: triggers once inside the tick window on land-reachable maps when base is safe.
			Assert.That(RA2UltimateController.ShouldLaunchEarlyRush(worldTick: 5000, alreadyLaunched: false, ownBaseUnderAttack: false, enemyLandUnreachable: false, fastUnitCount: 4), Is.True);
			Assert.That(RA2UltimateController.ShouldLaunchEarlyRush(worldTick: 5000, alreadyLaunched: true, ownBaseUnderAttack: false, enemyLandUnreachable: false, fastUnitCount: 4), Is.False);
			Assert.That(RA2UltimateController.ShouldLaunchEarlyRush(worldTick: 5000, alreadyLaunched: false, ownBaseUnderAttack: false, enemyLandUnreachable: true, fastUnitCount: 6), Is.False);
			Assert.That(RA2UltimateController.ShouldLaunchEarlyRush(worldTick: 1500, alreadyLaunched: false, ownBaseUnderAttack: false, enemyLandUnreachable: false, fastUnitCount: 6), Is.False);

			// Battle Fortress (bfrt) prefers Chrono Legionnaire / GGI / Sniper and rejects dogs/engineers.
			Assert.That(RA2UltimateController.ScoreCombatTransportPassenger("bfrt", "cleg"), Is.GreaterThan(RA2UltimateController.ScoreCombatTransportPassenger("bfrt", "e1")));
			Assert.That(RA2UltimateController.ScoreCombatTransportPassenger("bfrt", "ggi"), Is.GreaterThan(0));
			Assert.That(RA2UltimateController.ScoreCombatTransportPassenger("bfrt", "engineer"), Is.EqualTo(0));
			Assert.That(RA2UltimateController.ScoreCombatTransportPassenger("bfrt", "dog"), Is.EqualTo(0));

			// IFV (fv) prefers Sniper / Chrono / GGI and accepts Engineer for repair mode.
			Assert.That(RA2UltimateController.ScoreCombatTransportPassenger("fv", "snipe"), Is.GreaterThan(RA2UltimateController.ScoreCombatTransportPassenger("fv", "engineer")));
			Assert.That(RA2UltimateController.ScoreCombatTransportPassenger("fv", "engineer"), Is.GreaterThan(0));

			// Amphibious transport recognition across all 3 factions (Allies/Soviets/Yuri).
			Assert.That(RA2UltimateController.IsAmphibiousTransport("lcrf"), Is.True);
			Assert.That(RA2UltimateController.IsAmphibiousTransport("sapc"), Is.True);
			Assert.That(RA2UltimateController.IsAmphibiousTransport("yhvr"), Is.True);
			Assert.That(RA2UltimateController.IsAmphibiousTransport("mtnk"), Is.False);
		}

		static PowerInfo CreatePower(int amount)
		{
			var p = new PowerInfo();
			typeof(PowerInfo).GetField(nameof(PowerInfo.Amount)).SetValue(p, amount);
			p.RulesetLoaded(null, null);
			return p;
		}

		static ValuedInfo CreateValued(int cost)
		{
			var v = new ValuedInfo();
			typeof(ValuedInfo).GetField(nameof(ValuedInfo.Cost)).SetValue(v, cost);
			return v;
		}
	}
}
