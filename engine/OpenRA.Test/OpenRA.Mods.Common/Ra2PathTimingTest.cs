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
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Test
{
	[TestFixture]
	public class Ra2PathTimingTest
	{
		[Test]
		public void BridgeBudgetRequiresAnActualFlatDeck()
		{
			var fixture = new PathReachabilityTest.MovementFixture();
			var from = new CPos(3, 3, CustomMovementLayerType.ElevatedBridge);
			var to = new CPos(3, 4, CustomMovementLayerType.ElevatedBridge);
			var method = typeof(Ra2PathTiming).GetMethod("IsFlatBridge", BindingFlags.Static | BindingFlags.NonPublic);
			bool Flat(CPos a, CPos b) => (bool)method.Invoke(null, new object[] { fixture.World, a, b });
			Assert.That(Flat(from, to), Is.False);
			var layer = (ElevatedBridgeLayer)RuntimeHelpers.GetUninitializedObject(typeof(ElevatedBridgeLayer));
			var centers = new CellLayer<WPos>(fixture.World.Map);
			centers[from] = new WPos(1, 1, 100);
			centers[to] = new WPos(1, 2, 100);
			typeof(ElevatedBridgeLayer).GetField("cellCenters", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(layer, centers);
			fixture.ActorMap.CustomMovementLayers = new ICustomMovementLayer[CustomMovementLayerType.ElevatedBridge + 1];
			fixture.ActorMap.CustomMovementLayers[CustomMovementLayerType.ElevatedBridge] = layer;
			Assert.That(Flat(from, to), Is.True);
			var physical = typeof(Ra2PathTiming).GetMethod("IsFlatBridgePart", BindingFlags.Static | BindingFlags.NonPublic);
			var fromPoint = fixture.World.Map.CenterOfCell(new CPos(3, 3)) + new WVec(0, 0, 100);
			var toPoint = fixture.World.Map.CenterOfCell(new CPos(3, 4)) + new WVec(0, 0, 100);
			Assert.That(physical.Invoke(null, new object[] { fixture.World, fromPoint, toPoint }), Is.True);
			Assert.That(physical.Invoke(null, new object[] { fixture.World, fromPoint, toPoint + new WVec(0, 0, 1) }), Is.False);
			Assert.That(Flat(new CPos(3, 3), to), Is.False);
			Assert.That(Flat(new CPos(3, 3, 1), to), Is.False);
			centers[to] = new WPos(1, 2, 101);
			Assert.That(Flat(from, to), Is.False);
			centers[from] = centers[to] = WPos.Zero;
			Assert.That(Flat(from, to), Is.False);
			Assert.That(Flat(new CPos(3, 3), new CPos(3, 4)), Is.False);
		}

		[TestCase(0, 20, 0)]
		[TestCase(9, 16, 9)]
		[TestCase(60, 16, 60)]
		[TestCase(9, 20, 8)]
		[TestCase(60, 20, 48)]
		[TestCase(120, 20, 96)]
		public void ConvertReferenceFramesWithoutExpiringEarly(int frames, int timestep, int expected)
		{
			Assert.That(Ra2PathTiming.ToTicks(frames, timestep), Is.EqualTo(expected));
		}

		[TestCase(17, false, new[] { 26, 53, 80, 106, 133, 160, 186, 213, 240 })]
		[TestCase(15, true, new[] { 17, 34, 51, 68, 85, 102, 119, 137, 154 })]
		public void BudgetCarriesBetweenFramesAndRoundsTrackPositions(int budget, bool diagonal, int[] expected)
		{
			var type = typeof(Ra2PathTiming).Assembly.GetType("OpenRA.Mods.Common.Pathfinder.Ra2DriveBudget");
			var state = Activator.CreateInstance(type);
			var advance = type.GetMethod("Advance");
			var position = type.GetMethod("StraightPosition");
			var progress = 0;
			var to = diagonal ? new WPos(1448, 0, 0) : new WPos(724, -724, 0);
			foreach (var leptons in expected)
			{
				progress += (int)advance.Invoke(state, new object[] { budget, diagonal });
				var expectedPosition = new WPos((leptons * to.X) >> 8, (leptons * to.Y) >> 8, 0);
				Assert.That(position.Invoke(state, new object[] { WPos.Zero, to, progress, diagonal }), Is.EqualTo(expectedPosition));
			}
		}

		[Test]
		public void ConstructionVehicleBuildsBudgetBeforeMoving()
		{
			var type = typeof(Ra2PathTiming).Assembly.GetType("OpenRA.Mods.Common.Pathfinder.Ra2DriveBudget");
			var state = Activator.CreateInstance(type);
			var accelerate = type.GetMethod("Accelerate");
			foreach (var budget in new[] { 0, 0, 0, 1, 1, 1, 2, 2, 2 })
				Assert.That(accelerate.Invoke(state, new object[] { 10, 10, false }), Is.EqualTo(budget));

			Assert.That(accelerate.Invoke(state, new object[] { 10, 10, true }), Is.EqualTo(3));
		}

		[TestCase("0.03", "0.02", 16, 34, 35)]
		[TestCase("0.03", "0.024", 16, 34, 30)]
		[TestCase("0.03", "0.04", 16, 34, 18)]
		[TestCase("0.009999999776482582", "0.02", 16, 101, 35)]
		[TestCase("0.03", "0.02", 40, 14, 14)]
		[TestCase("0.009999999776482582", "0.02", 40, 41, 14)]
		public void AccelerationReachesTheReferenceLimits(string accel, string decel, int timestep, int upTicks, int downTicks)
		{
			var trait = CreateAcceleration(accel, decel);

			for (var i = 1; i < upTicks; i++)
				Assert.That(Step(trait, timestep, false), Is.LessThan(1_000_000));
			Assert.That(Step(trait, timestep, false), Is.EqualTo(1_000_000));

			for (var i = 1; i < downTicks; i++)
				Assert.That(Step(trait, timestep, true), Is.GreaterThan(300_000));
			Assert.That(Step(trait, timestep, true), Is.EqualTo(300_000));
			Assert.That(Step(trait, timestep, true), Is.EqualTo(300_000));
		}

		[TestCase(16, 18, 14, 481481)]
		[TestCase(40, 8, 6, 444444)]
		public void HoverAccelerationBrakesToHalfSpeedNearTheDestination(int timestep, int upTicks, int brakeTicks, int undershoot)
		{
			var trait = CreateAcceleration("0.055555556797319015", "0.0370370378648794", hover: true);

			for (var i = 1; i < upTicks; i++)
				Assert.That(Step(trait, timestep, false), Is.LessThan(1_000_000));
			Assert.That(Step(trait, timestep, false), Is.EqualTo(1_000_000));

			for (var i = 1; i < brakeTicks; i++)
				Assert.That(Step(trait, timestep, true), Is.GreaterThan(500_000));
			Assert.That(Step(trait, timestep, true), Is.EqualTo(undershoot));
			Assert.That(Step(trait, timestep, true), Is.EqualTo(500_000));
		}

		[TestCase(16, 18)]
		[TestCase(40, 8)]
		public void ReferenceHoverAccelerationReachesFullSpeedAtAnyGameSpeed(int timestep, int upTicks)
		{
			var trait = CreateAcceleration("0.055555556797319015", "0.0370370378648794", hover: true);
			var method = typeof(AccelerationModifier).GetMethod("AdvanceReferenceHover", BindingFlags.Instance | BindingFlags.NonPublic);

			for (var i = 1; i < upTicks; i++)
				Assert.That((int)method.Invoke(trait, new object[] { timestep, 1_000_000, 100 }), Is.LessThan(1_000_000));
			Assert.That((int)method.Invoke(trait, new object[] { timestep, 1_000_000, 100 }), Is.EqualTo(1_000_000));
		}

		[Test]
		public void DriveAccelerationRoundsDownBeforeTruncatingTheMovementBudget()
		{
			var trait = CreateAcceleration("0.03", "0.02");
			for (var tick = 1; tick < 10; tick++)
				Step(trait, 16, false, 10);

			// Native APOC has a speed factor of 0.29999999999999993 after ten steps.
			Assert.That(Step(trait, 16, false, 10), Is.EqualTo(2));
		}

		static AccelerationModifier CreateAcceleration(string accel, string decel, bool hover = false)
		{
			var info = new AccelerationModifierInfo();
			FieldLoader.LoadField(info, "Accel", accel);
			FieldLoader.LoadField(info, "Decel", decel);
			FieldLoader.LoadField(info, "MinimumStartingSpeed", accel);
			FieldLoader.LoadField(info, "ReferenceDriveSpeed", hover ? "0" : "4");
			FieldLoader.LoadField(info, "Hover", hover ? "true" : "false");
			return new AccelerationModifier(info);
		}

		[Test]
		public void StraightDriveTrackWaitsForTheEndMarkerAndRefundsItsRemainder()
		{
			var type = typeof(Ra2PathTiming).Assembly.GetType("OpenRA.Mods.Common.Pathfinder.Ra2StraightDriveTrack", true);
			var track = Activator.CreateInstance(type, 0);
			var advance = type.GetMethod("Advance");
			var position = type.GetProperty("Position");
			var balance = type.GetProperty("Balance");

			Assert.That(advance.Invoke(track, new object[] { 3 }), Is.False);
			Assert.That(position.GetValue(track), Is.EqualTo(4));
			Assert.That(advance.Invoke(track, new object[] { 3 }), Is.False);
			Assert.That(position.GetValue(track), Is.EqualTo(9));
			Assert.That(advance.Invoke(track, new object[] { 156 }), Is.False);
			Assert.That(position.GetValue(track), Is.EqualTo(253));
			Assert.That(advance.Invoke(track, new object[] { 6 }), Is.False);
			Assert.That(position.GetValue(track), Is.EqualTo(253));
			Assert.That(advance.Invoke(track, new object[] { 1 }), Is.True);
			Assert.That(position.GetValue(track), Is.EqualTo(256));
			Assert.That(balance.GetValue(track), Is.EqualTo(6));
		}

		static int Step(AccelerationModifier trait, int timestep, bool near, int amount = 1_000_000)
		{
			const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
			typeof(AccelerationModifier).GetMethod("Advance", Flags).Invoke(trait, new object[] { timestep, 100, near });
			return (int)typeof(AccelerationModifier).GetMethod("Scale", Flags).Invoke(trait, new object[] { amount });
		}
	}
}
