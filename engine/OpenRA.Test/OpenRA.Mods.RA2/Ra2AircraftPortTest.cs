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
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Projectiles;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Test
{
	[TestFixture]
	public class Ra2AircraftPortTest
	{
		static string RepoRoot => Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", ".."));
		static string Ra2ModRoot => Path.Combine(RepoRoot, "mods", "ra2");
		static string YrModRoot => Path.Combine(RepoRoot, "mods", "yr");

		[Test]
		public void PlaneCrashPhysicsMatchesRa21006GravityAndTumble()
		{
			var rng = new MersenneTwister(1006);
			for (var i = 0; i < 100; i++)
			{
				var sample = new RA2PlaneCrashMotion();
				sample.InitTumble(rng);
				Assert.That(Math.Abs(sample.RollSpeedRad), Is.InRange(RA2PlaneCrashMotion.MinRollSpeedRad, RA2PlaneCrashMotion.MinRollSpeedRad + RA2PlaneCrashMotion.RollSpeedRangeRad));
				Assert.That(sample.PitchSpeedRad, Is.InRange(0.0, RA2PlaneCrashMotion.MaxPitchSpeedRad));
			}

			// Harrier / Black Eagle cruise altitude = 10442 WDist = 1500 RA2 leptons.
			// RA2 1.006 (20 leptons/tick) + (+1 lepton/tick^2):
			// sum_{t=1..37} (20 + t) = 1443 < 1500; at t=38: 1501 >= 1500 -> ground impact on tick 38.
			var motion = new RA2PlaneCrashMotion();
			motion.SetTumbleSpeeds(0.15, 0.05);
			var heightLeptons = RA2PlaneCrashMotion.ToHeightLeptons(10442);
			Assert.That(heightLeptons, Is.EqualTo(1500));

			var ticks = 0;
			while (heightLeptons > 0 && ticks < 100)
			{
				heightLeptons = motion.Step(heightLeptons);
				ticks++;
			}

			Assert.That(ticks, Is.EqualTo(38), "Crashing plane from 1500 leptons should impact ground on exact tick 38.");
			Assert.That(motion.AngleXRad, Is.EqualTo(0.15 * 38).Within(1e-9));
			Assert.That(motion.AngleYRad, Is.EqualTo(0.05 * 38).Within(1e-9));
			Assert.That(motion.OpenRaRoll, Is.EqualTo(RA2PlaneCrashMotion.RadToWAngle(motion.AngleXRad)));
			Assert.That(motion.OpenRaPitch, Is.EqualTo(RA2PlaneCrashMotion.RadToWAngle(-motion.AngleYRad)));
		}

		[Test]
		public void AirToGroundMissileDivesDirectlyAndImpactsTarget()
		{
			// Harrier at CruiseAltitude (1500 leptons) firing at building 6 cells (1536 leptons) and elite 9 cells (2304 leptons) away.
			foreach (var rangeLeptons in new[] { 1536, 2304 })
			{
				var launch = new JumpjetPosition(10000, 10000, 1500);
				var target = new JumpjetPosition(10000 + rangeLeptons, 10000, 0);
				var facingEast = 16384; // Native RA2 East (+X)

				var (vx, vy, vz) = Ra2AirToGroundMissileMotion.LaunchVector(launch, target, facingEast);
				Assert.That(vz, Is.LessThan(0.0), "AirToGroundMissile must launch downward toward target, never straight up.");

				var missile = new Ra2AirToGroundMissileMotion(launch, vx, vy, vz, maximumSpeed: 70, rateOfTurn: 100, fuseTarget: target, arm: 2);
				var ticks = 0;
				while (!missile.Detonated && ticks < Ra2AirToGroundMissileMotion.MaxFlightTicks)
				{
					missile.Tick(ticks, id: 1, target: target, floorHeight: _ => 0);
					ticks++;
				}

				Assert.That(missile.Detonated, Is.True, $"Missile failed to impact target at range {rangeLeptons}.");
				Assert.That(ticks, Is.InRange(15, 65), $"Unexpected flight time {ticks} for range {rangeLeptons}.");

				var dx = missile.Position.X - target.X;
				var dy = missile.Position.Y - target.Y;
				var dz = missile.Position.Z - target.Z;
				var impactError = Math.Sqrt((double)dx * dx + (double)dy * dy + (double)dz * dz);
				Assert.That(impactError, Is.LessThan(128.0), $"Missile detonated too far from target ({impactError} leptons).");
			}
		}

		[Test]
		public void FighterBreakawayIsStrictlyBoundedAndStopsAtMapEdge()
		{
			// While ammo remains, fighter must keep attacking and never lock into breakaway.
			var state = new Ra2FighterBreakawayState(maxBreakawayTicks: 10);
			for (var i = 0; i < 50; i++)
			{
				Assert.That(state.Evaluate(hasAmmo: true, atLandAltitude: false, nearMapEdge: false),
					Is.EqualTo(Ra2FighterDecision.ContinueAttack));
				Assert.That(state.InBreakaway, Is.False);
			}

			// Once ammo hits 0 in mid-air: exactly 10 FlyBreakaway ticks, then ReturnToBase.
			var breakawayCount = 0;
			Ra2FighterDecision lastDecision = Ra2FighterDecision.ContinueAttack;
			for (var i = 0; i < 25; i++)
			{
				lastDecision = state.Evaluate(hasAmmo: false, atLandAltitude: false, nearMapEdge: false);
				if (lastDecision == Ra2FighterDecision.FlyBreakaway)
					breakawayCount++;
				else
					break;
			}

			Assert.That(breakawayCount, Is.EqualTo(10));
			Assert.That(lastDecision, Is.EqualTo(Ra2FighterDecision.ReturnToBase));

			// Near map edge: immediately breaks off to ReturnToBase (never flies off-map).
			var edgeState = new Ra2FighterBreakawayState(maxBreakawayTicks: 10);
			Assert.That(edgeState.Evaluate(hasAmmo: false, atLandAltitude: false, nearMapEdge: true),
				Is.EqualTo(Ra2FighterDecision.ReturnToBase));

			// Mid-breakaway reaching map edge: immediately aborts breakaway and returns to base.
			var midEdgeState = new Ra2FighterBreakawayState(maxBreakawayTicks: 10);
			Assert.That(midEdgeState.Evaluate(hasAmmo: false, atLandAltitude: false, nearMapEdge: false),
				Is.EqualTo(Ra2FighterDecision.FlyBreakaway));
			Assert.That(midEdgeState.Evaluate(hasAmmo: false, atLandAltitude: false, nearMapEdge: true),
				Is.EqualTo(Ra2FighterDecision.ReturnToBase));

			// Landed with 0 ammo: immediate ReturnToBase (no pointless takeoff breakaway).
			var landedState = new Ra2FighterBreakawayState(maxBreakawayTicks: 10);
			Assert.That(landedState.Evaluate(hasAmmo: false, atLandAltitude: true, nearMapEdge: false),
				Is.EqualTo(Ra2FighterDecision.ReturnToBase));
		}

		[Test]
		public void MaverickBurstDelaysAreStrictlyLessThanReloadDelayAndDepleteAmmo()
		{
			// Regression test for Armament.cs:259 (if ticksSinceLastShot >= ReloadDelay, Burst resets -> infinite firing!).
			var missilesYaml = MiniYaml.FromFile(Path.Combine(Ra2ModRoot, "weapons", "missiles.yaml"));
			var maverickNode = missilesYaml.Single(n => n.Key == "Maverick");
			var maverickDict = maverickNode.Value.ToDictionary();

			var reloadDelay = int.Parse(maverickDict["ReloadDelay"].Value);
			var burst = int.Parse(maverickDict["Burst"].Value);
			var burstDelay = int.Parse(maverickDict["BurstDelays"].Value);

			Assert.That(burst, Is.EqualTo(2));
			Assert.That(burstDelay, Is.LessThan(reloadDelay),
				"Maverick BurstDelays MUST be strictly less than ReloadDelay or Armament.cs:259 resets Burst infinitely!");

			// Simulate exact Armament.cs:259 + UpdateBurst + AmmoPool (ConsumeAmmoPerBurst=true) for Burst=1 (YR), Burst=2 (RA2), Burst=4 (RA2 Elite).
			foreach (var testBurst in new[] { 1, 2, 4 })
			{
				var ammo = 1;
				var currentBurst = testBurst;
				var fireDelay = 0;
				var ticksSinceLastShot = reloadDelay;
				var shotsFired = 0;

				for (var tick = 0; tick < 200 && ammo > 0; tick++)
				{
					if (fireDelay > 0)
						fireDelay--;

					ticksSinceLastShot++;

					if (fireDelay == 0)
					{
						// Exact Armament.cs:259 check:
						if (ticksSinceLastShot >= reloadDelay)
							currentBurst = testBurst;

						ticksSinceLastShot = 0;
						shotsFired++;

						if (--currentBurst > 0)
							fireDelay = burstDelay;
						else
						{
							fireDelay = reloadDelay;
							currentBurst = testBurst;
							ammo--; // AmmoPool.FiredBurst (ConsumeAmmoPerBurst: true)
						}
					}
				}

				Assert.That(ammo, Is.EqualTo(0), $"Ammo failed to deplete for Burst={testBurst}!");
				Assert.That(shotsFired, Is.EqualTo(testBurst), $"Expected exactly {testBurst} missiles per sortie, fired {shotsFired}!");
			}

			// Also verify YR YrMigMaverick BurstDelays < ReloadDelay.
			var yrWeaponsYaml = MiniYaml.FromFile(Path.Combine(YrModRoot, "weapons", "yr-weapons-overrides.yaml"));
			var migNode = yrWeaponsYaml.Single(n => n.Key == "YrMigMaverick");
			var migDict = migNode.Value.ToDictionary();
			Assert.That(int.Parse(migDict["BurstDelays"].Value), Is.LessThan(int.Parse(migDict["ReloadDelay"].Value)));
		}

		[Test]
		public void AirPadsImplementsSellDestroyCaptureAndFreeRepair()
		{
			Assert.That(typeof(INotifySold).IsAssignableFrom(typeof(AirPads)), Is.True);
			Assert.That(typeof(INotifyKilled).IsAssignableFrom(typeof(AirPads)), Is.True);
			Assert.That(typeof(INotifyOwnerChanged).IsAssignableFrom(typeof(AirPads)), Is.True);
			Assert.That(typeof(ITick).IsAssignableFrom(typeof(AirPads)), Is.True);

			var info = new AirPadsInfo();
			Assert.That(info.RepairStep, Is.EqualTo(8));
			Assert.That(info.RepairInterval, Is.EqualTo(15));
		}

		[Test]
		public void AircraftRulesAudioAndFlatFlightAreFaithfulToRa21006()
		{
			// Normal flight for Harrier/Black Eagle stays flat (PitchSpeed=1.1 in rules.ini disables banking).
			var dynamicsSource = File.ReadAllText(Path.Combine(RepoRoot, "OpenRA.Mods.RA2", "Traits", "RA2PlaneDynamics.cs"));
			Assert.That(dynamicsSource, Does.Contain("aircraft.Pitch = WAngle.Zero;"));
			Assert.That(dynamicsSource, Does.Contain("aircraft.Roll = WAngle.Zero;"));

			var aircraftNodes = MiniYaml.FromFile(Path.Combine(Ra2ModRoot, "rules", "aircraft.yaml")).ToDictionary(n => n.Key, n => n.Value);
			var defaultsNodes = MiniYaml.FromFile(Path.Combine(Ra2ModRoot, "rules", "defaults.yaml")).ToDictionary(n => n.Key, n => n.Value);
			var explosionsNodes = MiniYaml.FromFile(Path.Combine(Ra2ModRoot, "weapons", "explosions.yaml")).ToDictionary(n => n.Key, n => n.Value);
			var yrNodes = MiniYaml.FromFile(Path.Combine(YrModRoot, "rules", "yr-soviet-overrides.yaml")).ToDictionary(n => n.Key, n => n.Value);

			// ^PlaneHusk uses RA2PlaneCrash, not FallsToEarth.
			var planeHusk = defaultsNodes["^PlaneHusk"].ToDictionary();
			Assert.That(planeHusk.ContainsKey("-FallsToEarth"), Is.True);
			Assert.That(planeHusk.ContainsKey("RA2PlaneCrash"), Is.True);

			// PlaneCrashExplode has no gexp14a.wav drowning out GenAircraftCrash, and uses exact
			// classic RA2 Fire_Death_Weapon ORCAAP CellSpread=0.4
			// so a crashing Harrier/Black Eagle hits at most 1 building cell (never 90% multi-cell splash!).
			var crashExplodeText = string.Join("\n", explosionsNodes["PlaneCrashExplode"].Nodes.ToLines());
			Assert.That(crashExplodeText, Does.Not.Contain("gexp14"));

			var planeCrashDam = explosionsNodes["PlaneCrashExplode"].ToDictionary()["Warhead@2Dam"].ToDictionary();
			var cellSpread = float.Parse(planeCrashDam["CellSpread"].Value, System.Globalization.CultureInfo.InvariantCulture);
			Assert.That(cellSpread, Is.EqualTo(0.4f).Within(1e-5f));
			Assert.That((int)(cellSpread * 256), Is.LessThan(128), "CellSpread=0.4 (102 leptons) must be < half-cell (128) so multi-cell buildings take at most 1 hit.");
			Assert.That(int.Parse(planeCrashDam["Damage"].Value), Is.EqualTo(150));

			var beagCrashDam = explosionsNodes["PlaneCrashExplodeBeag"].ToDictionary()["Warhead@2Dam"].ToDictionary();
			Assert.That(int.Parse(beagCrashDam["Damage"].Value), Is.EqualTo(200));

			var pdplaneCrashDam = explosionsNodes["PlaneCrashExplodeLarge"].ToDictionary()["Warhead@2Dam"].ToDictionary();
			Assert.That(float.Parse(pdplaneCrashDam["CellSpread"].Value, System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(1.0f).Within(1e-5f));
			Assert.That(int.Parse(pdplaneCrashDam["Damage"].Value), Is.EqualTo(60));

			Assert.That(explosionsNodes["SpypCrashExplode"].ToDictionary().ContainsKey("Warhead@2Dam"), Is.False);

			// orca has AttackRa2Fighter, HoldFire, and 30% pad sounds; beag removes pad sounds; zep keeps normal AutoTarget.
			var orca = aircraftNodes["orca"].ToDictionary();
			Assert.That(orca.ContainsKey("AttackRa2Fighter"), Is.True);
			Assert.That(orca["AutoTarget"].ToDictionary()["InitialStance"].Value, Is.EqualTo("HoldFire"));
			Assert.That(orca["RA2AircraftPadSound"].ToDictionary()["TakeoffVolume"].Value, Is.EqualTo("0.30"));

			var beag = aircraftNodes["beag"].ToDictionary();
			Assert.That(beag.ContainsKey("-RA2AircraftPadSound"), Is.True);

			var zep = aircraftNodes["zep"].ToDictionary();
			Assert.That(zep.ContainsKey("AttackRa2Fighter"), Is.False);
			Assert.That(zep["AutoTarget"].ToDictionary().ContainsKey("InitialStance"), Is.False);

			// Hornet spawns hornethusk on death.
			var hornet = aircraftNodes["hornet"].ToDictionary();
			Assert.That(hornet["SpawnActorOnDeath"].ToDictionary()["Actor"].Value, Is.EqualTo("hornethusk"));

			// Authentic sound.ini CrashingSound volumes on husks.
			Assert.That(aircraftNodes["orcahusk"].ToDictionary()["RA2PlaneCrash"].ToDictionary()["CrashingSoundVolume"].Value, Is.EqualTo("0.50"));
			Assert.That(aircraftNodes["beaghusk"].ToDictionary()["RA2PlaneCrash"].ToDictionary()["CrashingSoundVolume"].Value, Is.EqualTo("0.50"));
			Assert.That(aircraftNodes["hornethusk"].ToDictionary()["RA2PlaneCrash"].ToDictionary()["CrashingSoundVolume"].Value, Is.EqualTo("0.60"));
			Assert.That(aircraftNodes["aswhusk"].ToDictionary()["RA2PlaneCrash"].ToDictionary()["CrashingSoundVolume"].Value, Is.EqualTo("0.50"));
			Assert.That(aircraftNodes["pdplanehusk"].ToDictionary()["RA2PlaneCrash"].ToDictionary()["CrashingSoundVolume"].Value, Is.EqualTo("0.45"));
			Assert.That(aircraftNodes["shadhusk"].ToDictionary()["RA2HuskAudio"].ToDictionary()["CrashingSoundVolume"].Value, Is.EqualTo("0.55"));
			Assert.That(aircraftNodes["zephusk"].ToDictionary()["RA2HuskAudio"].ToDictionary()["CrashingSoundVolume"].Value, Is.EqualTo("0.90"));

			// YR MiG, Spy Plane, Siege Chopper, and Floating Disc wired.
			Assert.That(yrNodes["bpln"].ToDictionary()["SpawnActorOnDeath"].ToDictionary()["Actor"].Value, Is.EqualTo("bplnhusk"));
			Assert.That(yrNodes["spyp"].ToDictionary()["SpawnActorOnDeath"].ToDictionary()["Actor"].Value, Is.EqualTo("spyphusk"));
			Assert.That(yrNodes["schp"].ToDictionary()["SpawnActorOnDeath"].ToDictionary()["Actor"].Value, Is.EqualTo("schphusk"));
			Assert.That(yrNodes.ContainsKey("bplnhusk"), Is.True);
			Assert.That(yrNodes.ContainsKey("spyphusk"), Is.True);
			Assert.That(yrNodes.ContainsKey("schphusk"), Is.True);
			Assert.That(yrNodes["schphusk"].ToDictionary()["RA2HuskAudio"].ToDictionary()["CrashingSoundVolume"].Value, Is.EqualTo("0.80"));

			var yuriVehicles = MiniYaml.FromFile(Path.Combine(YrModRoot, "rules", "yuri-vehicles.yaml")).ToDictionary(n => n.Key, n => n.Value);
			var disk = yuriVehicles["disk"].ToDictionary();
			Assert.That(disk.ContainsKey("Explodes"), Is.True);
			Assert.That(disk.ContainsKey("RA2DeathDebris"), Is.True);
			Assert.That(disk["RA2AircraftMoveSound"].ToDictionary()["Volume"].Value, Is.EqualTo("0.40"));

			// Nighthawk airborne explosion, Hornet/Osprey Is_Strafe, Throttle handoff, and MoveSound loops.
			Assert.That(aircraftNodes["shad"].ToDictionary().ContainsKey("Explodes"), Is.True);
			Assert.That(aircraftNodes["shad"].ToDictionary()["RA2AircraftMoveSound"].ToDictionary()["Volume"].Value, Is.EqualTo("0.50"));
			Assert.That(aircraftNodes["orca"].ToDictionary()["RA2AircraftMoveSound"].ToDictionary()["Volume"].Value, Is.EqualTo("0.20"));
			Assert.That(aircraftNodes["zep"].ToDictionary()["RA2AircraftMoveSound"].ToDictionary()["Volume"].Value, Is.EqualTo("0.40"));
			Assert.That(aircraftNodes["pdplane"].ToDictionary()["RA2AircraftMoveSound"].ToDictionary()["Volume"].Value, Is.EqualTo("0.35"));
			Assert.That(aircraftNodes["hornet"].ToDictionary().ContainsKey("AttackRa2Strafe"), Is.True);
			Assert.That(aircraftNodes["asw"].ToDictionary().ContainsKey("AttackRa2Strafe"), Is.True);
			Assert.That(typeof(IDeathActorInitModifier).IsAssignableFrom(typeof(RA2PlaneDynamics)), Is.True);
		}
	}
}
