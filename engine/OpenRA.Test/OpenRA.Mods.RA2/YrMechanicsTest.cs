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

using System.IO;
using NUnit.Framework;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Test
{
	[TestFixture]
	public class YrMechanicsTest
	{
		[Test]
		public void GattlingSpinUpAndStageTransitions()
		{
			var thresholds = new[] { 0, 120, 240 };
			Assert.That(YrGattling.ComputeStage(0, thresholds), Is.EqualTo(0));
			Assert.That(YrGattling.ComputeStage(119, thresholds), Is.EqualTo(0));
			Assert.That(YrGattling.ComputeStage(120, thresholds), Is.EqualTo(1));
			Assert.That(YrGattling.ComputeStage(239, thresholds), Is.EqualTo(1));
			Assert.That(YrGattling.ComputeStage(240, thresholds), Is.EqualTo(2));
			Assert.That(YrGattling.ComputeStage(360, thresholds), Is.EqualTo(2));

			var charge = 0;
			for (var i = 0; i < 400; i++)
				charge = YrGattling.StepCharge(charge, true, 1, 1, 360);
			Assert.That(charge, Is.EqualTo(360));

			for (var i = 0; i < 400; i++)
				charge = YrGattling.StepCharge(charge, false, 1, 2, 360);
			Assert.That(charge, Is.EqualTo(0));
		}

		[Test]
		public void GrinderRefundMath()
		{
			Assert.That(YrGrinder.CalculateRefund(1000, 100), Is.EqualTo(1000));
			Assert.That(YrGrinder.CalculateRefund(900, 50), Is.EqualTo(450));
			Assert.That(YrGrinder.CalculateRefund(0, 100), Is.EqualTo(0));
			Assert.That(YrGrinder.CalculateRefund(500, 0), Is.EqualTo(0));
		}

		[Test]
		public void GeneticMutatorEligibilityRules()
		{
			var infantry = new BitSet<TargetableType>("Infantry");
			var vehicle = new BitSet<TargetableType>("Vehicle");
			var cyborgInfantry = new BitSet<TargetableType>("Infantry", "Cyborg");
			var immune = new BitSet<TargetableType>("Cyborg");
			var all = PlayerRelationship.Ally | PlayerRelationship.Neutral | PlayerRelationship.Enemy;

			Assert.That(YrGeneticMutatorPower.IsEligible(PlayerRelationship.Enemy, all, infantry, infantry, immune), Is.True);
			Assert.That(YrGeneticMutatorPower.IsEligible(PlayerRelationship.Ally, all, infantry, infantry, immune), Is.True);
			Assert.That(YrGeneticMutatorPower.IsEligible(PlayerRelationship.Enemy, all, vehicle, infantry, immune), Is.False);
			Assert.That(YrGeneticMutatorPower.IsEligible(PlayerRelationship.Enemy, all, cyborgInfantry, infantry, immune), Is.False);
		}

		[Test]
		public void PsychicDominatorControlEligibilityRules()
		{
			var valid = PlayerRelationship.Enemy | PlayerRelationship.Neutral;
			var immune = new BitSet<TargetableType>("Building", "Aircraft");
			var ground = new BitSet<TargetableType>("Ground", "Vehicle");
			var building = new BitSet<TargetableType>("Building");

			Assert.That(YrPsychicDominatorPower.CanPermanentlyControl(PlayerRelationship.Enemy, valid, true, true, ground, immune), Is.True);
			Assert.That(YrPsychicDominatorPower.CanPermanentlyControl(PlayerRelationship.Ally, valid, true, true, ground, immune), Is.False);
			Assert.That(YrPsychicDominatorPower.CanPermanentlyControl(PlayerRelationship.Enemy, valid, false, true, ground, immune), Is.False);
			Assert.That(YrPsychicDominatorPower.CanPermanentlyControl(PlayerRelationship.Enemy, valid, true, true, building, immune), Is.False);
		}

		[Test]
		public void BattleFortressAndForceShieldTraitsExposeExpectedDefaults()
		{
			var bf = new YrBattleFortressInfo();
			Assert.That(bf.FireWhileMoving, Is.True);

			var fs = new YrForceShieldPowerInfo();
			Assert.That(fs.PowerOutageDuration, Is.GreaterThan(0));

			var sm = new YrSlaveMinerInfo();
			Assert.That(sm.SlaveCount, Is.EqualTo(5));
			Assert.That(sm.FreeSlavesOnDeath, Is.True);
		}

		[Test]
		public void SyncTraitsCompileHashFunctionsWithoutError()
		{
			var hash = typeof(Sync).GetMethod("Hash", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
			Assert.That(hash, Is.Not.Null);
			Assert.DoesNotThrow(() => hash.Invoke(null, new object[] { new YrGattling(new YrGattlingInfo()) }));
			Assert.DoesNotThrow(() => hash.Invoke(null, new object[] { new YrGrinder(new YrGrinderInfo()) }));
			Assert.DoesNotThrow(() => hash.Invoke(null, new object[] { new YrSlaveMiner(new YrSlaveMinerInfo()) }));
			Assert.DoesNotThrow(() => hash.Invoke(null, new object[] { new YrSlaveHarvester(new YrSlaveHarvesterInfo()) }));
		}

		[Test]
		public void RobotControlLinkOfflineRules()
		{
			Assert.That(YrRobotControlLink.ShouldBeOffline(hasPoweredControlBuilding: true, PowerState.Normal, requireNormalPower: true), Is.False);
			Assert.That(YrRobotControlLink.ShouldBeOffline(hasPoweredControlBuilding: false, PowerState.Normal, requireNormalPower: true), Is.True);
			Assert.That(YrRobotControlLink.ShouldBeOffline(hasPoweredControlBuilding: true, PowerState.Low, requireNormalPower: true), Is.True);
			Assert.That(YrRobotControlLink.ShouldBeOffline(hasPoweredControlBuilding: true, PowerState.Critical, requireNormalPower: true), Is.True);
			Assert.That(YrRobotControlLink.ShouldBeOffline(hasPoweredControlBuilding: true, PowerState.Low, requireNormalPower: false), Is.False);
		}

		[Test]
		public void YrAlliedAndSovietAdvancedMechanicsAreConfigured()
		{
			var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
			while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "mods", "yr")))
				dir = dir.Parent;

			if (dir == null)
				Assert.Ignore("Repository root not found.");

			var allies = File.ReadAllText(Path.Combine(dir.FullName, "mods", "yr", "rules", "yr-allied-overrides.yaml"));
			var soviets = File.ReadAllText(Path.Combine(dir.FullName, "mods", "yr", "rules", "yr-soviet-overrides.yaml"));
			var weapons = File.ReadAllText(Path.Combine(dir.FullName, "mods", "yr", "weapons", "yr-weapons-overrides.yaml"));

			// Tanya vehicle C4
			Assert.That(allies, Does.Contain("Weapon: YrTanyaC4"));
			Assert.That(weapons, Does.Contain("YrTanyaC4:"));
			Assert.That(weapons, Does.Contain("ValidTargets: Ship, Vehicle"));

			// Robot Control Center link
			Assert.That(allies, Does.Contain("YrRobotControlLink:"));
			Assert.That(allies, Does.Contain("PauseOnCondition: chronodisable || robot-offline"));
			Assert.That(allies, Does.Contain("AffectedByPowerOutage:"));

			// Boris MiG airstrike
			Assert.That(soviets, Does.Contain("YrBorisAirstrike@normal:"));
			Assert.That(soviets, Does.Contain("YrBorisAirstrike@elite:"));
			Assert.That(soviets, Does.Contain("bpln:"));
			Assert.That(weapons, Does.Contain("YrMigMaverick:"));

			// Siege Chopper land-and-deploy artillery with schd/schdtur
			Assert.That(soviets, Does.Contain("YrSiegeChopperDeploy:"));
			Assert.That(soviets, Does.Contain("Body: schd"));
			Assert.That(soviets, Does.Contain("Turret: schdtur"));
			Assert.That(soviets, Does.Contain("AttackTurreted@artillery:"));
		}

		[Test]
		public void AttackFollowActivityUsesExplicitTraitInstanceForMultiAttackActorsLikeSiegeChopper()
		{
			// Regression guard: Siege Chopper (schp) has both AttackAircraft and AttackTurreted@artillery
			// (both inherit AttackFollow). AttackActivity must bind the calling AttackFollow instance directly
			// rather than calling self.Trait<AttackFollow>() (which throws InvalidOperationException).
			var activityType = typeof(AttackFollow).GetNestedType("AttackActivity", System.Reflection.BindingFlags.NonPublic);
			Assert.That(activityType, Is.Not.Null);
			var ctors = activityType.GetConstructors(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
			Assert.That(System.Linq.Enumerable.Any(ctors, c => System.Linq.Enumerable.Any(c.GetParameters(), p => p.ParameterType == typeof(AttackFollow))), Is.True);
		}
	}
}
