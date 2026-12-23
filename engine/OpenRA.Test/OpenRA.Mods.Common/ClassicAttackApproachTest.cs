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
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Activities;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Test
{
	[TestFixture]
	public class ClassicAttackApproachTest
	{
		static readonly Func<WPos, WPos, WDist, WDist, IEnumerable<WPos>> Positions =
			(Func<WPos, WPos, WDist, WDist, IEnumerable<WPos>>)typeof(MoveWithinRange)
				.GetMethod("ClassicApproachPositions", BindingFlags.Static | BindingFlags.NonPublic)
				.CreateDelegate(typeof(Func<WPos, WPos, WDist, WDist, IEnumerable<WPos>>));

		sealed class RecordingPathFinder : IPathFinder
		{
			public int Searches;
			public CPos Destination;
			public bool PathExistsForLocomotor(Locomotor locomotor, CPos source, CPos target) => true;
			public List<CPos> FindPathToTargetCell(Actor self, IEnumerable<CPos> sources, CPos target, BlockedByActor check,
				Func<CPos, int> customCost = null, Actor ignoreActor = null, bool laneBias = true)
			{
				Searches++;
				Destination = target;
				return new List<CPos> { target, sources.First() };
			}

			public List<CPos> FindPathToTargetCells(Actor self, CPos source, IEnumerable<CPos> targets, BlockedByActor check,
				Func<CPos, int> customCost = null, Actor ignoreActor = null, bool laneBias = true) => throw new InvalidOperationException("Full-ring search");
			public List<CPos> FindPathToTargetCellByPredicate(Actor self, IEnumerable<CPos> sources, Func<CPos, bool> targetPredicate,
				BlockedByActor check, Func<CPos, int> customCost = null, Actor ignoreActor = null, bool laneBias = true) => throw new InvalidOperationException();
		}

		static void SetField(object instance, string name, object value)
		{
			for (var type = instance.GetType(); type != null; type = type.BaseType)
			{
				var field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
				if (field == null)
					continue;
				field.SetValue(instance, value);
				return;
			}
			throw new MissingFieldException(name);
		}

		[TestCase(false)]
		[TestCase(true)]
		public void GroundAttackSelectsOneNearSideDestinationAndDoesNotUseTheFreeBackOfTheTarget(bool frontBlocked)
		{
			var fixture = new PathReachabilityTest.MovementFixture(24);
			var map = fixture.World.Map;
			SetField(map.Grid, "SubCellOffsets", Array.Empty<WVec>());
			var source = new CPos(18, 10);
			var targetCell = new CPos(10, 10);
			if (frontBlocked)
				for (var y = 0; y < 24; y++)
					for (var x = 9; x < 24; x++)
						fixture.Costs[new CPos(x, y)] = short.MaxValue;

			var self = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			SetField(self, "World", fixture.World);
			SetField(self, "<Owner>k__BackingField", (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player)));
			var mobile = (Mobile)RuntimeHelpers.GetUninitializedObject(typeof(Mobile));
			var info = new MobileInfo();
			SetField(info, "locomotor", fixture.Locomotor);
			SetField(mobile, "Info", info);
			SetField(mobile, "self", self);
			SetField(mobile, "<Locomotor>k__BackingField", fixture.Locomotor);
			SetField(mobile, "<ToCell>k__BackingField", source);
			SetField(mobile, "<CenterPosition>k__BackingField", map.CenterOfCell(source));
			SetField(mobile, "FromSubCell", SubCell.FullCell);
			SetField(mobile, "ToSubCell", SubCell.FullCell);
			var pathFinder = new RecordingPathFinder();
			SetField(mobile, "<PathFinder>k__BackingField", pathFinder);
			SetField(self, "<OccupiesSpace>k__BackingField", mobile);
			var activity = (MoveWithinRange)RuntimeHelpers.GetUninitializedObject(typeof(MoveWithinRange));
			SetField(activity, "Mobile", mobile);
			SetField(activity, "target", Target.FromPos(map.CenterOfCell(targetCell)));
			SetField(activity, "map", map);
			SetField(activity, "maxRange", WDist.FromCells(5));
			SetField(activity, "useClassicApproach", true);
			SetField(activity, "searchCellsTick", -1);
			SetField(activity, "SearchCells", new List<CPos>());
			var path = (List<CPos>)typeof(MoveWithinRange).GetMethod("CalculatePathToTarget", BindingFlags.Instance | BindingFlags.NonPublic)
				.Invoke(activity, new object[] { self, BlockedByActor.All });
			Assert.That(pathFinder.Searches, Is.EqualTo(frontBlocked ? 0 : 1));
			Assert.That(path.Count, Is.EqualTo(frontBlocked ? 0 : 2));
			if (!frontBlocked)
			{
				Assert.That(pathFinder.Destination.X, Is.GreaterThan(targetCell.X));
				Assert.That(pathFinder.Destination.Y, Is.EqualTo(targetCell.Y));
				SetField(mobile, "<CenterPosition>k__BackingField", map.CenterOfCell(targetCell) + new WVec(5 * 1024, 0, 0));
				Assert.That(typeof(MoveWithinRange).GetMethod("ShouldStop", BindingFlags.Instance | BindingFlags.NonPublic)
					.Invoke(activity, new object[] { self }), Is.False,
					"RA2 1.006 (DriveLocomotion): vehicles drive into their NavCom approach cell rather than stopping at the outer edge of weapon range.");
			}
		}

		[TestCase(0)]
		[TestCase(128)]
		[TestCase(256)]
		[TestCase(384)]
		[TestCase(512)]
		[TestCase(640)]
		[TestCase(768)]
		[TestCase(896)]
		public void SearchStartsOnTheApproachingSideAndNeverSearchesAroundTheBack(int direction)
		{
			var angle = new WAngle(direction);
			var target = new WPos(20000, 20000, 512);
			var approach = new WVec(-angle.Sin() * 10, -angle.Cos() * 10, 0);
			var positions = Positions(target + approach, target, WDist.Zero, WDist.FromCells(5)).ToArray();
			Assert.That(positions, Is.Not.Empty);
			Assert.That((positions[0] - target).Yaw, Is.EqualTo(angle));
			foreach (var position in positions)
			{
				var offset = position - target;
				Assert.That((long)offset.X * approach.X + (long)offset.Y * approach.Y, Is.GreaterThanOrEqualTo(0));
				Assert.That(offset.HorizontalLength, Is.LessThanOrEqualTo(5 * 1024));
				Assert.That(position.Z, Is.EqualTo(target.Z));
			}
		}

		[Test]
		public void CandidateOrderMatchesTheOriginalRA2AngleTableAndInwardSteps()
		{
			var positions = Positions(new WPos(20000, 0, 0), WPos.Zero, WDist.Zero, WDist.FromCells(5)).ToArray();
			// classic RA2 1.006: 256 leptons/cell, range 5 -> approach radius 972 leptons.
			Assert.That(positions[0], Is.EqualTo(new WPos(3888, 0, 0)));
			Assert.That(positions.Length, Is.EqualTo(75));
			var offsets = new[] { 0, 1, -1, 2, -2, 3, -3, 4, -4, 5, -5, 6, -6, 8, -8, 16, -16, 24, -24, 32, -32, 48, -48, 64, -64 };
			for (var i = 0; i < offsets.Length; i++)
			{
				var expected = WAngle.FromFacing(192 + offsets[i]);
				var difference = (positions[i] - WPos.Zero).Yaw.Angle - expected.Angle;
				Assert.That(Math.Min(Math.Abs(difference), 1024 - Math.Abs(difference)), Is.LessThanOrEqualTo(1));
			}

			Assert.That(positions[25], Is.EqualTo(new WPos(2864, 0, 0)));
			Assert.That(positions[50], Is.EqualTo(new WPos(1840, 0, 0)));
		}

		[Test]
		public void MinimumWeaponRangeStopsTheInwardSearch()
		{
			var positions = Positions(new WPos(20000, 0, 0), WPos.Zero, WDist.FromCells(3), WDist.FromCells(5)).ToArray();
			Assert.That(positions.Length, Is.EqualTo(25));
			Assert.That(positions.All(position => (position - WPos.Zero).HorizontalLength > 3 * 1024), Is.True);
		}

		[Test]
		public void BuildingApproachAddsWidthPlusHeightTimes64Leptons()
		{
			var withBonus = (Func<WPos, WPos, WDist, WDist, int, IEnumerable<WPos>>)typeof(MoveWithinRange)
				.GetMethod("ClassicApproachPositionsWithBonus", BindingFlags.Static | BindingFlags.NonPublic)
				.CreateDelegate(typeof(Func<WPos, WPos, WDist, WDist, int, IEnumerable<WPos>>));
			// 4x4 building (e.g. gacnst): (4 + 4) * 64 = 512 leptons = 2048 WDist added to Rhino 5.75c approach radius.
			var unitPositions = withBonus(new WPos(20000, 0, 0), WPos.Zero, WDist.Zero, new WDist(5888), 0).ToArray();
			var buildingPositions = withBonus(new WPos(20000, 0, 0), WPos.Zero, WDist.Zero, new WDist(5888), 512).ToArray();
			Assert.That(buildingPositions[0].X - unitPositions[0].X, Is.EqualTo(512 * 4));
		}

		[Test]
		public void ClassicShouldRepathRespectsApproachTargetResetMultiplier()
		{
			var fixture = new PathReachabilityTest.MovementFixture(32);
			var map = fixture.World.Map;
			var self = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			SetField(self, "World", fixture.World);
			SetField(self, "<Owner>k__BackingField", (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player)));
			var mobile = (Mobile)RuntimeHelpers.GetUninitializedObject(typeof(Mobile));
			SetField(mobile, "<CenterPosition>k__BackingField", map.CenterOfCell(new CPos(24, 10)));
			SetField(self, "<OccupiesSpace>k__BackingField", mobile);

			var activity = (MoveWithinRange)RuntimeHelpers.GetUninitializedObject(typeof(MoveWithinRange));
			SetField(activity, "Mobile", mobile);
			SetField(activity, "map", map);
			SetField(activity, "maxRange", WDist.FromCells(5));
			SetField(activity, "useClassicApproach", true);
			SetField(activity, "classicDestination", new CPos(15, 10));

			var shouldRepath = typeof(MoveWithinRange).GetMethod("ShouldRepath", BindingFlags.Instance | BindingFlags.NonPublic);
			// Target moved 1 cell away from original (distance from NavCom = 6 cells <= 1.5 * 5 = 7.5 cells): keep NavCom!
			SetField(activity, "target", Target.FromPos(map.CenterOfCell(new CPos(9, 10))));
			Assert.That(shouldRepath.Invoke(activity, new object[] { self, new CPos(10, 10) }), Is.False);

			// Target moved 9 cells away from NavCom (> 1.5 * 5 = 7.5 cells): reset NavCom!
			SetField(activity, "target", Target.FromPos(map.CenterOfCell(new CPos(6, 10))));
			Assert.That(shouldRepath.Invoke(activity, new object[] { self, new CPos(10, 10) }), Is.True);
		}

		[Test]
		public void ScatterableAttackQueuesChildMoveWithoutCancelingAttack()
		{
			// RA2 1.006 UnitClass::Scatter:
			// scattering a stationary firing tank queues a move without dropping TarCom.
			var attack = (Attack)RuntimeHelpers.GetUninitializedObject(typeof(Attack));
			var scatterMove = (Activity)RuntimeHelpers.GetUninitializedObject(typeof(Wait));
			var scatterInterface = typeof(Attack).Assembly.GetType("OpenRA.Mods.Common.Activities.IRa2ScatterableAttack", true);
			var tryQueue = scatterInterface.GetMethod("TryQueueScatterMove", BindingFlags.Instance | BindingFlags.Public);

			Assert.That(scatterInterface.IsInstanceOfType(attack), Is.True);
			Assert.That(tryQueue.Invoke(attack, new object[] { null, scatterMove }), Is.True);
			Assert.That(attack.IsCanceling, Is.False);
			// A second scatter while already moving must be rejected.
			Assert.That(tryQueue.Invoke(attack, new object[] { null, scatterMove }), Is.False);
		}

		[Test]
		public void ClassicMoveWithinRangeDoesNotCrashWhenTargetBecomesInvalidAcrossTicks()
		{
			var fixture = new PathReachabilityTest.MovementFixture(32);
			var map = fixture.World.Map;
			var self = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			SetField(self, "World", fixture.World);
			SetField(self, "<Owner>k__BackingField", (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player)));
			var mobile = (Mobile)RuntimeHelpers.GetUninitializedObject(typeof(Mobile));
			SetField(mobile, "<CenterPosition>k__BackingField", map.CenterOfCell(new CPos(24, 10)));
			SetField(self, "<OccupiesSpace>k__BackingField", mobile);

			var activity = (MoveWithinRange)RuntimeHelpers.GetUninitializedObject(typeof(MoveWithinRange));
			SetField(activity, "Mobile", mobile);
			SetField(activity, "map", map);
			SetField(activity, "maxRange", WDist.FromCells(10));
			SetField(activity, "useClassicApproach", true);
			SetField(activity, "classicDestination", new CPos(15, 10));
			SetField(activity, "target", Target.Invalid);
			SetField(activity, "lastVisibleTarget", Target.FromPos(map.CenterOfCell(new CPos(5, 10))));
			SetField(activity, "lastVisibleTargetLocation", new CPos(5, 10));

			// Tick 1: target is Target.Invalid -> switches to lastVisibleTarget.
			Assert.DoesNotThrow(() => activity.Tick(self));
			// Tick 2: previously evaluated Target.IsValidFor(self) against lastVisibleTarget,
			// cleared useLastVisibleTarget back to false, and crashed in CreateMoveActivity on Target.Invalid.
			Assert.DoesNotThrow(() => activity.Tick(self));
			var useLastVisible = (bool)typeof(MoveAdjacentTo).GetField("useLastVisibleTarget", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(activity);
			Assert.That(useLastVisible, Is.True);

			// Direct CreateMoveActivity with Target.Invalid must also return null safely.
			SetField(activity, "useLastVisibleTarget", false);
			var createMove = typeof(MoveWithinRange).GetMethod("CreateMoveActivity", BindingFlags.Instance | BindingFlags.NonPublic);
			Assert.That(createMove.Invoke(activity, new object[] { self }), Is.Null);
		}
	}
}
