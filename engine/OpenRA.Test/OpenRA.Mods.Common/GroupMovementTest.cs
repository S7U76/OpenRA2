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
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using OpenRA.Mods.Common.Orders;

namespace OpenRA.Test
{
	[TestFixture]
	public class GroupMovementTest
	{
		[TestCase(TestName = "DistributeDestinations handles empty actor list")]
		public void EmptyList()
		{
			var result = GroupMovement.DistributeDestinations(null, new List<Actor>(), new CPos(10, 10));
			Assert.That(result, Is.Not.Null);
			Assert.That(result.Count, Is.EqualTo(0));
		}

		[TestCase(TestName = "DistributeDestinations handles null actor list")]
		public void NullList()
		{
			var result = GroupMovement.DistributeDestinations(null, null, new CPos(10, 10));
			Assert.That(result, Is.Not.Null);
			Assert.That(result.Count, Is.EqualTo(0));
		}

		[TestCase(5, 1, TestName = "5 tanks gather compactly within Chebyshev radius 1")]
		[TestCase(15, 2, TestName = "15 tanks gather compactly within Chebyshev radius 2")]
		[TestCase(30, 3, TestName = "30 tanks gather compactly within Chebyshev radius 3")]
		[TestCase(50, 4, TestName = "50 tanks gather compactly within Chebyshev radius 4")]
		public void LargeGroupCompactGathering(int tankCount, int expectedMaxChebyshevRadius)
		{
			var target = new CPos(50, 50);
			var units = new List<(string Id, CPos StartLocation, int MaxCapacity)>(tankCount);

			// Dispersed starting positions spread across various angles and distances (30 to 80 tiles away)
			for (var i = 0; i < tankCount; i++)
			{
				var angle = i * (2.0 * System.Math.PI / tankCount);
				var dist = 30 + (i % 5) * 10;
				var startX = 50 + (int)(System.Math.Cos(angle) * dist);
				var startY = 50 + (int)(System.Math.Sin(angle) * dist);
				units.Add(($"Tank_{i}", new CPos(startX, startY), 1));
			}

			var assignments = GroupMovement.DistributePositions(target, units);

			Assert.That(assignments.Count, Is.EqualTo(tankCount), "Every tank must receive a destination cell");

			// 1. All vehicles must receive unique destination cells (no destination fighting/overlapping)
			var assignedCells = new HashSet<CPos>();
			foreach (var kvp in assignments)
			{
				Assert.That(assignedCells.Add(kvp.Value), Is.True, $"Cell {kvp.Value} was assigned to multiple tanks");
			}

			// 2. All destination cells must gather compactly around the commanded target point
			var maxChebyshevObserved = 0;
			foreach (var kvp in assignments)
			{
				var dx = System.Math.Abs(kvp.Value.X - target.X);
				var dy = System.Math.Abs(kvp.Value.Y - target.Y);
				var chebyshev = System.Math.Max(dx, dy);
				if (chebyshev > maxChebyshevObserved)
					maxChebyshevObserved = chebyshev;
			}

			Assert.That(maxChebyshevObserved, Is.LessThanOrEqualTo(expectedMaxChebyshevRadius),
				$"Max Chebyshev distance from commanded destination was {maxChebyshevObserved}, expected <= {expectedMaxChebyshevRadius}");
		}

		[Test]
		public void NativeRadialProbeKeepsTheLastReservedSlotAfterSixAttempts()
		{
			var target = new CPos(50, 50);
			var reserved = new HashSet<CPos>();
			for (var x = 51; x <= 56; x++)
				reserved.Add(new CPos(x, 50));

			Assert.That(FindRa2Slot(target, reserved, _ => true, _ => true, _ => true), Is.EqualTo(new CPos(56, 50)));
		}

		[TestCase(false)]
		[TestCase(true)]
		public void NativeRadialProbeKeepsItsFallbackAfterRejection(bool rejectedByArea)
		{
			var target = new CPos(50, 50);
			var reserved = new HashSet<CPos> { new(51, 50) };
			Assert.That(FindRa2Slot(target, reserved, c => !rejectedByArea || c.X != 52, _ => true, c => rejectedByArea || c.X != 52),
				Is.EqualTo(new CPos(51, 50)));
		}

		[TestCase(true, 52)]
		[TestCase(false, 51)]
		public void NativeRadialProbeUsesFirstFreeSlotWithinHeightBand(bool heightAllowed, int expectedX)
		{
			var target = new CPos(50, 50);
			var reserved = new HashSet<CPos> { new(51, 50) };
			Assert.That(FindRa2Slot(target, reserved, _ => true, _ => heightAllowed, _ => true),
				Is.EqualTo(new CPos(expectedX, 50)));
		}

		static CPos FindRa2Slot(CPos target, HashSet<CPos> reserved,
			Func<CPos, bool> sameArea, Func<CPos, bool> heightAllowed, Func<CPos, bool> canEnter)
		{
			var method = typeof(GroupMovement).GetMethod("FindRa2GroupSlot", BindingFlags.Static | BindingFlags.NonPublic);
			Assert.That(method, Is.Not.Null);
			return (CPos)method.Invoke(null, new object[] { target, new CVec(1, 0), reserved, (Func<CPos, bool>)(_ => true),
				sameArea, heightAllowed, canEnter });
		}

		[Test]
		public void ApproachAngleAlignmentPreserved()
		{
			var target = new CPos(50, 50);
			var units = new List<(string Id, CPos StartLocation, int MaxCapacity)>
			{
				("WestTank", new CPos(20, 50), 1),
				("EastTank", new CPos(80, 50), 1),
				("NorthTank", new CPos(50, 20), 1),
				("SouthTank", new CPos(50, 80), 1),
			};

			var assignments = GroupMovement.DistributePositions(target, units);

			// Units should receive slots on their respective sides of the target
			Assert.That(assignments["WestTank"].X, Is.LessThanOrEqualTo(target.X));
			Assert.That(assignments["EastTank"].X, Is.GreaterThanOrEqualTo(target.X));
			Assert.That(assignments["NorthTank"].Y, Is.LessThanOrEqualTo(target.Y));
			Assert.That(assignments["SouthTank"].Y, Is.GreaterThanOrEqualTo(target.Y));
		}

		[Test]
		public void RespectsObstaclePassability()
		{
			var target = new CPos(50, 50);
			var units = new List<(string Id, CPos StartLocation, int MaxCapacity)>
			{
				("Tank_0", new CPos(40, 50), 1),
				("Tank_1", new CPos(42, 50), 1),
				("Tank_2", new CPos(44, 50), 1),
			};

			// Suppose target and (49, 50) have buildings or cliffs
			var blockedCells = new HashSet<CPos> { target, new CPos(49, 50) };

			var assignments = GroupMovement.DistributePositions(target, units, (id, c) => !blockedCells.Contains(c));

			foreach (var kvp in assignments)
			{
				Assert.That(blockedCells.Contains(kvp.Value), Is.False, $"Tank {kvp.Key} was assigned to blocked cell {kvp.Value}");
			}
		}

		[Test]
		public void MixedVehiclesAndInfantryDoNotShareDestinationCells()
		{
			var target = new CPos(50, 50);
			var units = new List<(string Id, CPos StartLocation, int MaxCapacity)>
			{
				("Tank_0", new CPos(45, 50), 1),
				("Tank_1", new CPos(44, 50), 1),
				("Tank_2", new CPos(43, 50), 1),
				("GI_0", new CPos(42, 50), 4),
				("GI_1", new CPos(41, 50), 4),
				("GI_2", new CPos(40, 50), 4),
				("GI_3", new CPos(39, 50), 4),
			};

			var assignments = GroupMovement.DistributePositions(target, units);

			var tankCells = new HashSet<CPos>
			{
				assignments["Tank_0"],
				assignments["Tank_1"],
				assignments["Tank_2"],
			};

			Assert.That(tankCells.Count, Is.EqualTo(3), "Every vehicle must keep a unique destination cell");

			foreach (var gi in new[] { "GI_0", "GI_1", "GI_2", "GI_3" })
				Assert.That(tankCells.Contains(assignments[gi]), Is.False, $"{gi} was assigned to vehicle cell {assignments[gi]}");
		}
	}
}
