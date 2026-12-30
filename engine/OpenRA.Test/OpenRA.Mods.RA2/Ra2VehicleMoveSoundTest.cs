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
using OpenRA.Mods.RA2.Traits;
using OpenRA.Support;

namespace OpenRA.Test
{
	[TestFixture]
	public class Ra2VehicleMoveSoundTest
	{
		static string RepoRoot => Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", ".."));

		[Test]
		public void ContinuousDriveThroughTurnsAndTrafficPausesTriggersOnlyOnce()
		{
			var tracker = default(Ra2VehicleMoveSound.MovementTracker);
			var graceTicks = Ra2VehicleMoveSound.ComputeStopGraceTicks(16);
			Assert.That(graceTicks, Is.GreaterThanOrEqualTo(15));

			// First tick after spawn is ignored (uninitialized Mobile.oldPos guard).
			Assert.That(tracker.Update(hasHorizontal: true, hasTurn: false, hasMoveActivity: false, tick: 1, graceTicks, nowMs: 16), Is.False);
			Assert.That(tracker.IsMoving, Is.False);

			// Rotating in place while idle never fires MoveStart.
			Assert.That(tracker.Update(hasHorizontal: false, hasTurn: true, hasMoveActivity: false, tick: 2, graceTicks, nowMs: 32), Is.False);
			Assert.That(tracker.IsMoving, Is.False);

			// Actual horizontal start fires MoveStart once.
			Assert.That(tracker.Update(hasHorizontal: true, hasTurn: false, hasMoveActivity: true, tick: 3, graceTicks, nowMs: 48), Is.True);
			Assert.That(tracker.IsMoving, Is.True);

			// Turning a 90-degree corner (13 ticks of Turn without Horizontal) must NOT re-trigger.
			for (var t = 4; t <= 16; t++)
				Assert.That(tracker.Update(hasHorizontal: false, hasTurn: true, hasMoveActivity: true, tick: t, graceTicks, nowMs: t * 16), Is.False);

			// Resuming horizontal driving after the corner must NOT re-trigger.
			Assert.That(tracker.Update(hasHorizontal: true, hasTurn: false, hasMoveActivity: true, tick: 17, graceTicks, nowMs: 17 * 16), Is.False);

			// Waiting behind another tank inside an active Move activity (25 ticks) must NOT re-trigger.
			for (var t = 18; t <= 42; t++)
				Assert.That(tracker.Update(hasHorizontal: false, hasTurn: false, hasMoveActivity: true, tick: t, graceTicks, nowMs: t * 16), Is.False);

			Assert.That(tracker.Update(hasHorizontal: true, hasTurn: false, hasMoveActivity: true, tick: 43, graceTicks, nowMs: 43 * 16), Is.False);

			// Full stop beyond stopGraceTicks + cooldown allows a clean re-trigger on a new move order.
			for (var t = 44; t <= 44 + graceTicks + 2; t++)
				Assert.That(tracker.Update(hasHorizontal: false, hasTurn: false, hasMoveActivity: false, tick: t, graceTicks, nowMs: t * 16), Is.False);

			Assert.That(tracker.IsMoving, Is.False);

			var nextStartTick = 44 + graceTicks + 10;
			var afterCooldownMs = 48 + Ra2VehicleMoveSound.ActorRetriggerCooldownMs + 50;
			Assert.That(tracker.Update(hasHorizontal: true, hasTurn: false, hasMoveActivity: true, tick: nextStartTick, graceTicks, nowMs: afterCooldownMs), Is.True);
		}

		[Test]
		public void RapidStopStartMicroSpamIsSuppressedByActorCooldown()
		{
			var tracker = default(Ra2VehicleMoveSound.MovementTracker);
			var graceTicks = Ra2VehicleMoveSound.ComputeStopGraceTicks(40);

			// Observe spawn tick.
			tracker.Update(false, false, false, tick: 1, graceTicks, nowMs: 100);

			// Start moving at t=200ms -> triggers.
			Assert.That(tracker.Update(true, false, true, tick: 2, graceTicks, nowMs: 200), Is.True);

			// Genuine stop for graceTicks + 1 ticks (around 300ms later, still within 1000ms actor cooldown).
			var tick = 3;
			for (var i = 0; i <= graceTicks + 1; i++, tick++)
				tracker.Update(false, false, false, tick, graceTicks, nowMs: 200 + (i + 1) * 40);

			Assert.That(tracker.IsMoving, Is.False);

			// Immediate restart at t=600ms (< 200 + 1000ms) must NOT re-trigger.
			Assert.That(tracker.Update(true, false, true, tick, graceTicks, nowMs: 600), Is.False);
			Assert.That(tracker.IsMoving, Is.True);
		}

		[Test]
		public void ShuffleBagNeverRepeatsConsecutiveSamplesWhenMultipleExist()
		{
			var rng = new MersenneTwister(1006);
			var twoClips = new[] { "vslastaa.wav", "vslastab.wav" };
			var threeClips = new[] { "vgristaa.wav", "vgristab.wav", "vgristac.wav" };
			var fourClips = new[] { "vrhistaa.wav", "vrhistab.wav", "vrhistac.wav", "vrhistad.wav" };

			foreach (var pool in new[] { twoClips, threeClips, fourClips })
			{
				var bag = new Ra2VehicleMoveSounds.SampleShuffleBag();
				string previous = null;
				for (var i = 0; i < 120; i++)
				{
					var picked = bag.Next(pool, rng);
					Assert.That(picked, Is.Not.Null);
					Assert.That(picked, Is.Not.EqualTo(previous), $"Repeated sample '{picked}' back-to-back at iteration {i}.");
					previous = picked;
				}
			}

			var singleBag = new Ra2VehicleMoveSounds.SampleShuffleBag();
			Assert.That(singleBag.Next(new[] { "vmcvstaa.wav" }, rng), Is.EqualTo("vmcvstaa.wav"));
			Assert.That(singleBag.Next(new[] { "vmcvstaa.wav" }, rng), Is.EqualTo("vmcvstaa.wav"));
		}

		[Test]
		public void SimultaneousBurstIsStaggeredAndCappedWithinWindow()
		{
			var rng = new MersenneTwister(2026);
			const long Now = 10_000;
			var lastEvent = long.MinValue;
			var lastGlobal = long.MinValue;
			var scheduled = new System.Collections.Generic.List<long>();

			for (var i = 0; i < 10; i++)
			{
				if (Ra2VehicleMoveSounds.TryComputeScheduledStartTime(
					Now,
					configuredDelay: 400,
					activeSameEventCount: scheduled.Count,
					lastEventSchedule: lastEvent,
					lastGlobalSchedule: lastGlobal,
					random: rng,
					out var start))
				{
					if (scheduled.Count > 0)
						Assert.That(start - scheduled[^1], Is.GreaterThanOrEqualTo(Ra2VehicleMoveSounds.MinEventSpacingMs));

					Assert.That(start - Now, Is.LessThanOrEqualTo(Ra2VehicleMoveSounds.MaxQueuedPredelayMs));
					scheduled.Add(start);
					lastEvent = start;
					lastGlobal = start;
				}
			}

			Assert.That(scheduled.Count, Is.InRange(3, 5));
			Assert.That(Ra2VehicleMoveSounds.GetConcurrentDuckingScale(0), Is.EqualTo(1f));
			Assert.That(Ra2VehicleMoveSounds.GetConcurrentDuckingScale(1), Is.LessThan(1f));
			Assert.That(Ra2VehicleMoveSounds.GetConcurrentDuckingScale(2), Is.LessThan(Ra2VehicleMoveSounds.GetConcurrentDuckingScale(1)));
		}

		[Test]
		public void ComputePitchHandlesNegativeRangesAndZeroShiftLayering()
		{
			var rng = new MersenneTwister(42);

			// DestroyerMoveStart uses PitchShift: -2, -2 (must not throw and returns 0.98f).
			Assert.That(Ra2VehicleMoveSounds.ComputePitch(new int2(-2, -2), 0, rng), Is.EqualTo(0.98f).Within(1e-5f));

			// Zero PitchShift uses exact 1.0f for solo unit and subtle variation when layered.
			Assert.That(Ra2VehicleMoveSounds.ComputePitch(int2.Zero, 0, rng), Is.EqualTo(1f));

			var sawDetune = false;
			for (var i = 0; i < 30; i++)
			{
				var p = Ra2VehicleMoveSounds.ComputePitch(int2.Zero, 1, rng);
				Assert.That(p, Is.InRange(0.96f, 1.04f));
				if (Math.Abs(p - 1f) > 1e-4f)
					sawDetune = true;
			}

			Assert.That(sawDetune, Is.True);
		}

		[Test]
		public void AllYrVehicleMoveSoundsDefineRetailPredelayAndShifts()
		{
			var yrRuleFiles = new[]
			{
				Path.Combine(RepoRoot, "mods", "yr", "rules", "yr-allied-overrides.yaml"),
				Path.Combine(RepoRoot, "mods", "yr", "rules", "yuri-naval.yaml"),
				Path.Combine(RepoRoot, "mods", "yr", "rules", "yuri-vehicles.yaml")
			};

			var checkedEvents = 0;
			foreach (var file in yrRuleFiles)
			{
				var nodes = MiniYaml.FromFile(file);
				foreach (var actor in nodes)
				{
					var moveSound = actor.Value.Nodes.FirstOrDefault(n => n.Key == "Ra2VehicleMoveSound");
					if (moveSound == null)
						continue;

					var fields = moveSound.Value.ToDictionary();
					Assert.That(fields.ContainsKey("Delay"), Is.True, $"{actor.Key} in {Path.GetFileName(file)} is missing Delay.");
					Assert.That(fields["Delay"].Value, Is.EqualTo("400"), $"{actor.Key} should use 400ms predelay.");
					Assert.That(fields.ContainsKey("PitchShift"), Is.True, $"{actor.Key} is missing PitchShift.");
					Assert.That(fields.ContainsKey("VolumeShift"), Is.True, $"{actor.Key} is missing VolumeShift.");
					checkedEvents++;
				}
			}

			Assert.That(checkedEvents, Is.EqualTo(9));
		}
	}
}
