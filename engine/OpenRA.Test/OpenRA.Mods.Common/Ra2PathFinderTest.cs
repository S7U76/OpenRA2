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
using System.Text.Json;
using NUnit.Framework;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Test
{
	[TestFixture]
	public class Ra2PathFinderTest
	{
		static readonly CVec[] NativeDirections =
		{
			new(0, -1), new(1, -1), new(1, 0), new(1, 1),
			new(0, 1), new(-1, 1), new(-1, 0), new(-1, -1)
		};

		static CPos ReadCell(JsonElement element) => new(element[0].GetInt32(), element[1].GetInt32());

		static void SetField(object instance, string name, object value)
		{
			instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).SetValue(instance, value);
		}

		public static IEnumerable<TestCaseData> NativeCases()
		{
			using var stream = typeof(Ra2PathFinderTest).Assembly.GetManifestResourceStream("Ra2NativePaths");
			using var fixture = JsonDocument.Parse(stream);
			foreach (var test in fixture.RootElement.GetProperty("ra2-1.006").GetProperty("cases").EnumerateArray())
				yield return new TestCaseData(test.Clone()).SetName("NativeLocalSearch_" + test.GetProperty("name").GetString());
		}

		[TestCaseSource(nameof(NativeCases))]
		public void MatchesRawAndFinalizedNativeRoutes(JsonElement test)
		{
			var source = ReadCell(test.GetProperty("start"));
			var target = ReadCell(test.GetProperty("target"));
			var raw = test.GetProperty("raw_path").EnumerateArray().Select(ReadCell).Reverse().ToArray();
			var limit = test.GetProperty("loop_limit").GetInt32();
			var entries = test.GetProperty("entry_results").EnumerateArray()
				.ToDictionary(ReadCell, value => (Ra2CellEntry)value[2].GetInt32());

			Ra2CellEntry Enter(CPos from, CPos cell)
			{
				if (cell.X < 1 || cell.X > 12 || cell.Y < 1 || cell.Y > 12)
					return Ra2CellEntry.Outside;

				return entries.TryGetValue(cell, out var entry) ? entry : Ra2CellEntry.Ok;
			}

			var directions = test.GetProperty("final_directions").EnumerateArray().Select(d => d.GetInt32()).ToArray();
			var finalized = new List<CPos>();
			if (directions.Length != 0)
			{
				finalized.Add(source);
				foreach (var direction in directions.SkipLast(1))
					finalized.Add(finalized[^1] + NativeDirections[direction]);

				finalized.Reverse();
			}

			Assert.That(Ra2PathSearch.Find(source, target, Enter, limit, false), Is.EqualTo(raw));
			Assert.That(Ra2PathSearch.Find(source, target, Enter, limit), Is.EqualTo(finalized));
		}

		[Test]
		public void PricedCellsRepeatTheNativeEntryChecksBeforeSelection()
		{
			using var stream = typeof(Ra2PathFinderTest).Assembly.GetManifestResourceStream("Ra2RevisitPaths");
			using var json = JsonDocument.Parse(stream);
			var test = json.RootElement.GetProperty("ra2-1.006").GetProperty("cases")[0];
			var entries = test.GetProperty("entry_results").EnumerateArray()
				.ToDictionary(ReadCell, e => (Ra2CellEntry)e[2].GetInt32());
			var calls = new List<CPos>();
			Ra2CellEntry Enter(CPos _, CPos cell)
			{
				if (cell.X < 1 || cell.X > 12 || cell.Y < 1 || cell.Y > 12)
					return Ra2CellEntry.Outside;
				calls.Add(cell);
				return entries.TryGetValue(cell, out var value) ? value : Ra2CellEntry.Ok;
			}
			var path = Ra2PathSearch.Find(ReadCell(test.GetProperty("start")), ReadCell(test.GetProperty("target")),
				Enter, rewriteDirections: false);
			Assert.That(path, Is.EqualTo(test.GetProperty("raw_path").EnumerateArray().Select(ReadCell).Reverse()));
			Assert.That(calls, Is.EqualTo(test.GetProperty("entry_calls").EnumerateArray().Select(ReadCell)));
		}

		[Test]
		public void FailedZoneSearchRepairsTheNextEdgeFromTheLastAdmittedRegion()
		{
			var zoneRouteType = typeof(Ra2PathSearch).Assembly.GetType("OpenRA.Mods.Common.Pathfinder.Ra2ZoneRoute", true);
			var source = new CPos(0, 0);
			var checkpoint = new CPos(1, 0);
			var blocked = new CPos(2, 0);
			var target = new CPos(3, 0);
			var outside = new CPos(1, 1);
			int? ZoneAt(int _, CPos cell) => cell.Y == 0 && cell.X >= 0 && cell.X <= 3 ? Math.Min(3, cell.X + 1) : null;
			IEnumerable<CPos> ZoneCells(int _, int zone) => zone == 3 ? new[] { blocked, target } : new[] { new CPos(zone - 1, 0) };
			IEnumerable<int> Neighbors(int _, int zone) => zone == 2 ? new[] { 1, 3 } : new[] { 2 };
			var route = Activator.CreateInstance(zoneRouteType, source, new[] { new[] { 1, 2, 3 } },
				(Func<int, CPos, int?>)ZoneAt, (Func<int, int, IEnumerable<CPos>>)ZoneCells,
				(Func<int, int, IEnumerable<int>>)Neighbors);
			var allows = zoneRouteType.GetMethod("Contains").CreateDelegate<Func<CPos, bool>>(route);
			var accept = zoneRouteType.GetMethod("Accept").CreateDelegate<Action<CPos>>(route);
			Assert.That(allows(outside), Is.False);
			Assert.That(allows(checkpoint), Is.True);
			Ra2CellEntry Enter(CPos _, CPos cell)
			{
				Assert.That(allows(cell), Is.True);
				return cell == blocked ? Ra2CellEntry.No : Ra2CellEntry.Ok;
			}

			var search = typeof(Ra2PathSearch).GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
				.Single(method => method.Name == "Find" && method.GetParameters().Any(p => p.Name == "accept"));
			var args = new object[] { source, target, (Func<CPos, CPos, Ra2CellEntry>)Enter, null, null, 8, false, 1, null, allows, false, null, accept };
			Assert.That(search.Invoke(null, args), Is.Empty);
			Assert.That(args[4], Is.False);

			var exclusions = new List<(int Level, int From, int To)>();
			var repair = zoneRouteType.GetMethod("Repair")
				.CreateDelegate<Func<Func<CPos, CPos, Ra2CellEntry>, Action<int, int, int>, bool>>(route);
			Assert.That(repair(Enter, (level, from, to) => exclusions.Add((level, from, to))), Is.True);
			Assert.That(exclusions, Is.EqualTo(new[] { (0, 2, 3) }));
		}

		[Test]
		public void NestedLocalSearchKeepsTheOuterRoute()
		{
			var source = new CPos(4, 4);
			var target = new CPos(12, 12);
			var innerTarget = new CPos(12, 4);
			var expected = Ra2PathSearch.Find(source, target, (_, _) => Ra2CellEntry.Ok);
			var expectedInner = Ra2PathSearch.Find(source, innerTarget, (_, _) => Ra2CellEntry.Ok);
			var calls = 0;
			var actual = Ra2PathSearch.Find(source, target, (_, _) =>
			{
				if (++calls == 16)
					Assert.That(Ra2PathSearch.Find(source, innerTarget, (_, _) => Ra2CellEntry.Ok), Is.EqualTo(expectedInner));

				return Ra2CellEntry.Ok;
			});

			Assert.That(calls, Is.GreaterThanOrEqualTo(16));
			Assert.That(actual, Is.EqualTo(expected));
		}

		sealed class ProbeMove : Move
		{
			public ProbeMove(Actor self, Func<BlockedByActor, List<CPos>> find)
				: base(self, find) { }

			public ProbeMove(Actor self, CPos destination)
				: base(self, destination) { }

			public CPos NextCell => path[^1];
			public void Start(Actor self) => OnFirstRun(self);
			public (CPos Cell, SubCell SubCell)? TryStep(Actor self) => PopPath(self);
		}

		static Actor MovementActor(PathReachabilityTest.MovementFixture fixture, CPos from, CPos to)
		{
			var actor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			var mobile = (Mobile)RuntimeHelpers.GetUninitializedObject(typeof(Mobile));
			var info = new MobileInfo();
			SetField(info, "locomotor", fixture.Locomotor);
			typeof(Mobile).GetField("Info").SetValue(mobile, info);
			SetField(actor, "World", fixture.World);
			SetField(actor, "<Owner>k__BackingField", RuntimeHelpers.GetUninitializedObject(typeof(Player)));
			SetField(actor, "<OccupiesSpace>k__BackingField", mobile);
			SetField(mobile, "<Locomotor>k__BackingField", fixture.Locomotor);
			SetField(mobile, "self", actor);
			SetField(mobile, "<FromCell>k__BackingField", from);
			SetField(mobile, "<ToCell>k__BackingField", to);
			SetField(mobile, "<PathFinder>k__BackingField", new Ra2PathFinder(actor));
			return actor;
		}

		[TestCase(896, 640, 12, 875)]
		[TestCase(896, 512, 19, 876)]
		[TestCase(896, 877, 0, 896)]
		[TestCase(896, 384, 25, 917)]
		public void NativeDriveTurnUsesWholeFrames(int start, int target, int frames, int firstFacing)
		{
			var mobile = (Mobile)RuntimeHelpers.GetUninitializedObject(typeof(Mobile));
			mobile.Facing = new WAngle(start);
			var turn = (Turn)Activator.CreateInstance(typeof(Turn), BindingFlags.Instance | BindingFlags.NonPublic, null,
				new object[] { mobile, new WAngle(target), 5 }, null);
			var hasFrames = typeof(Turn).GetProperty("HasRa2TurnFrames", BindingFlags.Instance | BindingFlags.NonPublic);
			Assert.That(hasFrames.GetValue(turn), Is.EqualTo(frames > 0));
			for (var i = 0; i < frames; i++)
			{
				Assert.That(turn.Tick(null), Is.False);
				if (i == 0)
					Assert.That(mobile.Facing.Angle, Is.EqualTo(firstFacing));
			}

			if (frames > 0)
				Assert.That(turn.Tick(null), Is.True);

			Assert.That(mobile.Facing.Angle, Is.EqualTo(frames > 0 ? target : start));
		}

		static void AddOccupant(PathReachabilityTest.MovementFixture fixture, Actor actor, CPos cell, bool keepExisting = false)
		{
			var nodeType = typeof(ActorMap).GetNestedType("InfluenceNode", BindingFlags.NonPublic);
			var field = typeof(ActorMap).GetField("influence", BindingFlags.Instance | BindingFlags.NonPublic);
			var layers = (Array)field.GetValue(fixture.ActorMap);
			if (layers == null)
			{
				var layerType = typeof(CellLayer<>).MakeGenericType(nodeType);
				layers = Array.CreateInstance(layerType, 1);
				var size = fixture.World.Map.MapSize;
				layers.SetValue(Activator.CreateInstance(layerType, MapGridType.Rectangular, new Size(size.X, size.Y)), 0);
				field.SetValue(fixture.ActorMap, layers);
				SetField(fixture.ActorMap, "map", fixture.World.Map);
			}

			var node = Activator.CreateInstance(nodeType);
			SetField(node, "Actor", actor);
			var layer = layers.GetValue(0);
			var indexer = layer.GetType().GetProperty("Item", new[] { typeof(CPos) });
			var coordinates = new object[] { cell };
			if (keepExisting)
				SetField(node, "Next", indexer.GetValue(layer, coordinates));
			indexer.SetValue(layer, node, coordinates);
			fixture.Block(cell);
		}

		[TestCase(false)]
		[TestCase(true)]
		public void GroundBlockerTieUsesActorIdInsteadOfInfluenceOrder(bool lowerIdFirst)
		{
			var fixture = new PathReachabilityTest.MovementFixture();
			var source = new CPos(3, 3);
			var cell = new CPos(4, 3);
			var self = MovementActor(fixture, source, source);
			var lower = MovementActor(fixture, cell, cell);
			var higher = MovementActor(fixture, cell, cell);
			SetField(lower, "ActorID", 11u);
			SetField(higher, "ActorID", 17u);
			AddOccupant(fixture, lowerIdFirst ? higher : lower, cell);
			AddOccupant(fixture, lowerIdFirst ? lower : higher, cell, keepExisting: true);

			var select = typeof(Move).GetMethod("FirstMobileBlocker", BindingFlags.Instance | BindingFlags.NonPublic);
			var move = new ProbeMove(self, cell);
			Assert.That(select.Invoke(move, new object[] { self, cell, false }), Is.SameAs(lower));

			SetField((Mobile)self.OccupiesSpace, "<PathFinder>k__BackingField", new PathFinder(self));
			Assert.That(select.Invoke(move, new object[] { self, cell, false }), Is.SameAs(lowerIdFirst ? lower : higher));
		}

		[TestCase(1, false, false, false)]
		[TestCase(1, true, false, true)]
		[TestCase(1, false, true, false)]
		[TestCase(-1, false, false, false)]
		[TestCase(-1, false, true, true)]
		[TestCase(-1, true, false, false)]
		public void GroundHeightChangeNeedsTheRampOnTheLowerCell(int difference, bool sourceRamp, bool targetRamp, bool expected)
		{
			var fixture = new PathReachabilityTest.MovementFixture();
			var source = new CPos(3, 3);
			var target = new CPos(4, 3);
			SetField(fixture.World.Map, "<Ramp>k__BackingField", new CellLayer<byte>(fixture.World.Map));
			fixture.World.Map.Height[source] = 3;
			fixture.World.Map.Height[target] = (byte)(3 + difference);
			fixture.World.Map.Ramp[source] = sourceRamp ? (byte)1 : (byte)0;
			fixture.World.Map.Ramp[target] = targetRamp ? (byte)1 : (byte)0;
			var self = MovementActor(fixture, source, source);
			var mobile = (Mobile)self.OccupiesSpace;
			var cost = fixture.Locomotor.MovementCostToEnterCell(self, source, target, BlockedByActor.None, null);
			Assert.That(cost != PathGraph.MovementCostForUnreachableCell, Is.EqualTo(expected));
			Assert.That(mobile.CanEnterCell(target, check: BlockedByActor.None), Is.EqualTo(expected));
			SetField(mobile, "<PathFinder>k__BackingField", new PathFinder(self));
			Assert.That(fixture.Locomotor.MovementCostToEnterCell(self, source, target, BlockedByActor.None, null),
				Is.Not.EqualTo(PathGraph.MovementCostForUnreachableCell));
		}

		[TestCase(true)]
		[TestCase(false)]
		public void IncomingReservationIsSearchableButASettledOccupantBlocks(bool incoming)
		{
			var fixture = new PathReachabilityTest.MovementFixture();
			var source = new CPos(4, 4);
			var target = new CPos(5, 4);
			var self = MovementActor(fixture, source, source);
			var blocker = MovementActor(fixture, incoming ? new CPos(6, 4) : target, target);
			AddOccupant(fixture, blocker, target);

			var path = ((Mobile)self.OccupiesSpace).PathFinder.FindPathToTargetCell(self, new[] { source }, target, BlockedByActor.All);
			Assert.That(path, Is.EqualTo(incoming ? new[] { target, source } : Array.Empty<CPos>()));
		}

		[TestCase(true, true, true)]
		[TestCase(false, true, false)]
		[TestCase(true, false, false)]
		public void RecordedIdleFriendlyBlockerIsPricedForSearchButStillBlocksMovement(bool enabled, bool sameOwner, bool priced)
		{
			var fixture = new PathReachabilityTest.MovementFixture();
			var source = new CPos(4, 4);
			var target = new CPos(5, 4);
			var self = MovementActor(fixture, source, source);
			var mobile = (Mobile)self.OccupiesSpace;
			SetField(mobile.Info, "Ra2DriveSpeed", (byte)6);
			var blocker = MovementActor(fixture, target, target);
			SetField(((Mobile)blocker.OccupiesSpace).Info, "Ra2IdleDriveBlocker", enabled);
			if (sameOwner)
				SetField(blocker, "<Owner>k__BackingField", self.Owner);
			AddOccupant(fixture, blocker, target);
			var path = mobile.PathFinder.FindPathToTargetCell(self, new[] { source }, target, BlockedByActor.All);
			Assert.That(path, Is.EqualTo(priced ? new[] { target, source } : Array.Empty<CPos>()));
			Assert.That(mobile.CanEnterCell(target), Is.False);
			SetField(mobile, "<PathFinder>k__BackingField", new PathFinder(self));
			Assert.That(fixture.FullSearch(new[] { source }, target), Is.Empty);
		}

		[Test]
		public void TankWaitsForConstructionVehicleToReserveTheNextCell()
		{
			var fixture = new PathReachabilityTest.MovementFixture();
			var source = new CPos(4, 4);
			var target = new CPos(5, 4);
			var self = MovementActor(fixture, source, source);
			var blocker = MovementActor(fixture, target, target);
			SetField(fixture.World.Map, "<Ramp>k__BackingField", new CellLayer<byte>(fixture.World.Map));
			var mobile = (Mobile)self.OccupiesSpace;
			var leader = (Mobile)blocker.OccupiesSpace;
			SetField(blocker, "<Owner>k__BackingField", self.Owner);
			SetField(fixture.World, "Timestep", 16);
			SetField(mobile.Info, "Ra2DriveSpeed", (byte)6);
			SetField(leader.Info, "Ra2DriveAccelerates", true);
			SetField(leader, "movementTypes", MovementType.Horizontal);
			leader.Facing = fixture.World.Map.FacingBetween(source, target, WAngle.Zero);
			AddOccupant(fixture, blocker, target);

			var move = new ProbeMove(self, target);
			move.Start(self);
			for (var tick = 56; tick < 75; tick++)
			{
				SetField(fixture.World, "<WorldTick>k__BackingField", tick);
				Assert.That(move.TryStep(self), Is.Null, $"tick {tick}");
			}

			SetField(leader, "<ToCell>k__BackingField", new CPos(6, 4));
			SetField(fixture.World, "<WorldTick>k__BackingField", 75);
			var findLeader = typeof(Move).GetMethod("Ra2DriveLeader", BindingFlags.Instance | BindingFlags.NonPublic);
			var arguments = new object[] { self, target };
			Assert.That(findLeader.Invoke(move, arguments), Is.SameAs(leader));
			SetField(leader, "<ToCell>k__BackingField", new CPos(6, 5));
			Assert.That(findLeader.Invoke(move, arguments), Is.Null);
			SetField(leader, "<ToCell>k__BackingField", new CPos(6, 4));
			SetField(mobile.Info, "Ra2DriveSpeed", (byte)0);
			Assert.That(findLeader.Invoke(move, arguments), Is.Null);
			SetField(mobile.Info, "Ra2DriveSpeed", (byte)6);
			SetField(mobile, "<PathFinder>k__BackingField", new PathFinder(self));
			Assert.That(findLeader.Invoke(move, arguments), Is.Null);
			SetField(mobile, "<PathFinder>k__BackingField", new Ra2PathFinder(self));
			Assert.That(move.TryStep(self), Is.EqualTo((target, SubCell.FullCell)));
		}

		[TestCase(true, false, 4, true, true, true)]
		[TestCase(false, true, 4, true, true, true)]
		[TestCase(true, true, 4, true, true, true)]
		[TestCase(false, false, 4, true, true, true)]
		[TestCase(true, false, 5, true, true, false)]
		[TestCase(true, false, 4, false, true, false)]
		[TestCase(true, false, 4, true, false, false)]
		public void DiagonalDriveFollowingRequiresMatchingSpeedAndStraightFriendlyDeparture(
			bool followerAccelerates, bool leaderAccelerates, byte leaderSpeed, bool sameOwner, bool straight, bool allowed)
		{
			var fixture = new PathReachabilityTest.MovementFixture();
			var source = new CPos(3, 3);
			var cell = new CPos(4, 4);
			var onward = straight ? new CPos(5, 5) : new CPos(5, 4);
			var follower = MovementActor(fixture, source, source);
			var leader = MovementActor(fixture, cell, onward);
			var mobile = (Mobile)follower.OccupiesSpace;
			var next = (Mobile)leader.OccupiesSpace;
			SetField(fixture.World, "Timestep", 16);
			SetField(fixture.World.Map, "<Ramp>k__BackingField", new CellLayer<byte>(fixture.World.Map));
			SetField(fixture.Locomotor, "terrainInfos", new[] { new LocomotorInfo.TerrainInfo(100, 100) });
			SetField(mobile.Info, "Ra2DriveSpeed", (byte)4);
			SetField(next.Info, "Ra2DriveSpeed", leaderSpeed);
			SetField(mobile.Info, "Ra2DriveAccelerates", followerAccelerates);
			SetField(next.Info, "Ra2DriveAccelerates", leaderAccelerates);
			SetField(mobile, "speedModifiers", Array.Empty<ISpeedModifier>());
			SetField(next, "speedModifiers", Array.Empty<ISpeedModifier>());
			if (sameOwner)
				SetField(leader, "<Owner>k__BackingField", follower.Owner);

			SetField(leader, "currentActivity", new Move(leader, onward));
			AddOccupant(fixture, leader, cell);
			var move = new Move(follower, cell);
			var findLeader = typeof(Move).GetMethod("Ra2DriveLeader", BindingFlags.Instance | BindingFlags.NonPublic);
			Assert.That(findLeader.Invoke(move, new object[] { follower, cell }), Is.SameAs(allowed ? next : null));
		}

		[TestCase(16, 60, 8)]
		[TestCase(20, 48, 7)]
		public void MovingReservationRetriesRespectTheShortPathDelay(int timestep, int duration, int retryDelay)
		{
			var fixture = new PathReachabilityTest.MovementFixture();
			var source = new CPos(4, 4);
			var target = new CPos(5, 4);
			var self = MovementActor(fixture, source, source);
			AddOccupant(fixture, MovementActor(fixture, new CPos(6, 4), target), target);
			SetField(fixture.World, "Timestep", timestep);
			SetField(fixture.World, "<WorldTick>k__BackingField", 100);

			var queries = new List<int>();
			var move = new ProbeMove(self, _ =>
			{
				queries.Add(fixture.World.WorldTick);
				return new List<CPos> { target, source };
			});
			move.Start(self);
			for (var tick = 100; tick <= 100 + duration + retryDelay; tick++)
			{
				SetField(fixture.World, "<WorldTick>k__BackingField", tick);
				move.TryStep(self);
			}

			var expected = Enumerable.Range(0, (duration + retryDelay) / retryDelay + 1)
				.Select(i => 100 + i * retryDelay);
			Assert.That(queries, Is.EqualTo(expected));
		}

		[TestCase(16, 164)]
		[TestCase(20, 149)]
		public void ExpiredReservationCostSwitchesTheActualMoveToADetour(int timestep, int firstExpiredRetry)
		{
			var fixture = new PathReachabilityTest.MovementFixture(12);
			var source = new CPos(5, 6);
			var target = new CPos(7, 6);
			var reserved = new CPos(6, 6);
			for (var y = 1; y <= 10; y++)
				if (y != reserved.Y)
					fixture.Costs[new CPos(reserved.X, y)] = PathGraph.MovementCostForUnreachableCell;

			var self = MovementActor(fixture, source, source);
			AddOccupant(fixture, MovementActor(fixture, new CPos(6, 5), reserved), reserved);
			SetField(fixture.World, "Timestep", timestep);
			SetField(fixture.World, "<WorldTick>k__BackingField", 100);
			var move = new ProbeMove(self, target);
			move.Start(self);

			for (var tick = 100; tick < firstExpiredRetry; tick++)
			{
				SetField(fixture.World, "<WorldTick>k__BackingField", tick);
				move.TryStep(self);
				Assert.That(move.NextCell, Is.EqualTo(reserved), $"tick {tick}");
			}

			SetField(fixture.World, "<WorldTick>k__BackingField", firstExpiredRetry);
			move.TryStep(self);
			Assert.That(move.NextCell, Is.Not.EqualTo(reserved));
		}

		[Test]
		public void MovingReservationSearchModeCanFavorADetour()
		{
			var source = new CPos(2, 2);
			var target = new CPos(4, 2);
			var reserved = new CPos(3, 2);
			Ra2CellEntry Enter(CPos from, CPos cell)
			{
				if (cell.X < 1 || cell.Y < 1 || cell.X > 6 || cell.Y > 6)
					return Ra2CellEntry.Outside;

				return cell == reserved ? Ra2CellEntry.MovingBlock : Ra2CellEntry.Ok;
			}

			Assert.That(Ra2PathSearch.Find(source, target, Enter), Does.Contain(reserved));
			Assert.That(Ra2PathSearch.Find(source, target, Enter, reservationCost: 4), Does.Not.Contain(reserved));
			Assert.That(Ra2PathSearch.Find(source, target, Enter, reservationCost: 1000), Does.Not.Contain(reserved));
		}

		[TestCase(false)]
		[TestCase(true)]
		public void ReverseApproachCheckRetainsPartialRoutesToBlockedGoals(bool hasGap)
		{
			var source = new CPos(2, 2);
			var target = new CPos(7, 7);
			bool Contains(CPos cell) => cell.X >= 0 && cell.Y >= 0 && cell.X < 10 && cell.Y < 10;
			Ra2CellEntry Enter(CPos _, CPos cell)
			{
				if (!Contains(cell))
					return Ra2CellEntry.Outside;
				var delta = cell - target;
				var ring = Math.Max(Math.Abs(delta.X), Math.Abs(delta.Y));
				return ring <= 1 && (!hasGap || cell != new CPos(6, 6)) ? Ra2CellEntry.No : Ra2CellEntry.Ok;
			}

			var check = typeof(Ra2PathSearch).GetMethod("MayReachApproach", BindingFlags.Static | BindingFlags.NonPublic)
				.CreateDelegate<Func<CPos, CPos, Func<CPos, bool>, Func<CPos, CPos, Ra2CellEntry>, bool>>();
			Assert.That(check(source, target, Contains, Enter), Is.EqualTo(hasGap));
			Assert.That(Ra2PathSearch.Find(source, target, Enter).Count > 0, Is.EqualTo(hasGap));
		}

		[TestCase(true, true, false, 8, true, false, true)]
		[TestCase(true, true, false, 8, false, false, true)]
		[TestCase(false, true, false, 8, true, false, false)]
		[TestCase(true, false, false, 8, true, false, false)]
		[TestCase(true, false, false, 8, false, false, false)]
		[TestCase(true, true, true, 8, true, false, false)]
		[TestCase(true, true, false, 0, true, false, false)]
		[TestCase(true, true, false, 1, true, true, false)]
		[TestCase(true, true, false, 1, false, true, false)]
		public void CrowdedArrivalRequiresAStationaryFriendlyChainToTheGoal(bool enabled, bool connected, bool moving, int range, bool goalOccupied, bool rally, bool expected)
		{
			var fixture = new PathReachabilityTest.MovementFixture(24);
			var source = new CPos(2, 12);
			var target = new CPos(15, 12);
			var self = MovementActor(fixture, source, source);
			var mobile = (Mobile)self.OccupiesSpace;
			if (!enabled)
				SetField(mobile, "<PathFinder>k__BackingField", new PathFinder(self));

			for (var x = 3; x <= 15; x++)
			{
				if (!connected && x == 9 || !goalOccupied && x == 15)
					continue;
				var cell = new CPos(x, 12);
				var blocker = MovementActor(fixture, moving && x == 9 ? cell + new CVec(0, 1) : cell, cell);
				SetField(blocker, "<Owner>k__BackingField", self.Owner);
				((Mobile)blocker.OccupiesSpace).ToSubCell = SubCell.FullCell;
				AddOccupant(fixture, blocker, cell);
			}

			var move = new Move(self, target, WDist.FromCells(range), evaluateNearestMovableCell: true, spreadRallyPoint: rally);
			var settle = typeof(Move).GetMethod("CanSettleAtCrowdedDestination", BindingFlags.Instance | BindingFlags.NonPublic);
			Assert.That(settle.Invoke(move, new object[] { self, new CPos(3, 12) }), Is.EqualTo(expected));
		}

		[TestCase(true, false, false, false, false, 5, 5)]
		[TestCase(false, false, false, false, false, 5, 6)]
		[TestCase(true, true, false, false, false, 5, 6)]
		[TestCase(true, false, true, false, false, 5, 6)]
		[TestCase(true, false, false, true, false, 5, 6)]
		[TestCase(true, true, false, false, true, 6, 6)]
		public void BlockedGroupArrivalUsesOnlyAnUnambiguousFlatStep(bool group, bool multipleSlots, bool cliff,
			bool unsettled, bool targetCleared, int destinationX, int destinationY)
		{
			var fixture = new PathReachabilityTest.MovementFixture(14);
			var map = fixture.World.Map;
			SetField(map, "<Ramp>k__BackingField", new CellLayer<byte>(map));
			var source = new CPos(5, 6);
			var target = new CPos(6, 6);
			var slot = new CPos(5, 5);
			var otherSlot = new CPos(6, 5);
			var self = MovementActor(fixture, source, source);
			if (cliff)
				map.Height[otherSlot] = 1;

			foreach (var cell in CVec.Directions.Select(direction => target + direction).Prepend(target))
			{
				if (cell == source || cell == slot || multipleSlots && cell == otherSlot || targetCleared && cell == target)
					continue;

				var blocker = MovementActor(fixture, cell, cell);
				SetField(blocker, "<Owner>k__BackingField", self.Owner);
				var mobile = (Mobile)blocker.OccupiesSpace;
				mobile.ToSubCell = SubCell.FullCell;
				if (cell == target && unsettled)
					SetField(blocker, "currentActivity", new Wait(100));

				fixture.Block(cell);
				AddOccupant(fixture, blocker, cell);
			}

			var move = new Move(self, target, WDist.FromCells(8), ra2GroupArrival: group);
			SetField(move, "path", new List<CPos>());
			Assert.That(move.Tick(self), Is.False);
			Assert.That(move.Destination, Is.EqualTo(new CPos(destinationX, destinationY)));
		}

		[TestCase(true)]
		[TestCase(false)]
		public void PartialMoveRestoresVacatedAssignedSlotOnlyForDirectGroups(bool group)
		{
			var fixture = new PathReachabilityTest.MovementFixture(14);
			var world = fixture.World;
			SetField(world, "Timestep", 16);
			SetField(world, "<WorldTick>k__BackingField", 100);
			SetField(world.Map, "<Ramp>k__BackingField", new CellLayer<byte>(world.Map));
			var partialEnd = new CPos(4, 6);
			var assigned = new CPos(6, 6);
			var self = MovementActor(fixture, partialEnd, partialEnd);

			var distant = new CPos(10, 10);
			AddOccupant(fixture, MovementActor(fixture, distant, distant), distant);
			var move = new Move(self, assigned, WDist.FromCells(8), ra2GroupArrival: group);

			// A blocked search already replaced the active destination with its partial endpoint.
			SetField(move, "destination", partialEnd);
			SetField(move, "path", new List<CPos>());

			Assert.That(move.Tick(self), Is.EqualTo(!group));
			Assert.That(move.Destination, Is.EqualTo(group ? assigned : partialEnd));
		}

		[TestCase(false)]
		[TestCase(true)]
		public void GroupArrivalBreaksFlatAlternateTiesInNativeScanOrder(bool cliff)
		{
			var fixture = new PathReachabilityTest.MovementFixture(14);
			var map = fixture.World.Map;
			SetField(fixture.World, "Timestep", 16);
			SetField(map, "<Ramp>k__BackingField", new CellLayer<byte>(map));
			var source = new CPos(3, 6);
			var target = new CPos(6, 6);
			var north = new CPos(5, 5);
			var south = new CPos(5, 7);
			var self = MovementActor(fixture, source, source);
			if (cliff)
				map.Height[south] = 1;

			foreach (var cell in CVec.Directions.Select(direction => target + direction).Prepend(target))
			{
				if (cell == north || cell == south)
					continue;

				var blocker = MovementActor(fixture, cell, cell);
				SetField(blocker, "<Owner>k__BackingField", self.Owner);
				((Mobile)blocker.OccupiesSpace).ToSubCell = SubCell.FullCell;
				fixture.Block(cell);
				AddOccupant(fixture, blocker, cell);
			}

			var move = new Move(self, target, WDist.FromCells(8), ra2GroupArrival: true);
			SetField(move, "path", new List<CPos>());

			Assert.That(move.Tick(self), Is.False);
			Assert.That(move.Destination, Is.EqualTo(north));
		}

		[TestCase(true)]
		[TestCase(false)]
		public void BlockedAssignedSlotSearchesPastTheFirstRingOnlyForDirectGroups(bool group)
		{
			var fixture = new PathReachabilityTest.MovementFixture(14);
			var map = fixture.World.Map;
			SetField(fixture.World, "Timestep", 16);
			SetField(map, "<Ramp>k__BackingField", new CellLayer<byte>(map));
			var source = new CPos(3, 6);
			var target = new CPos(6, 6);
			var self = MovementActor(fixture, source, source);

			foreach (var cell in CVec.Directions.Select(direction => target + direction).Prepend(target))
			{
				var blocker = MovementActor(fixture, cell, cell);
				SetField(blocker, "<Owner>k__BackingField", self.Owner);
				((Mobile)blocker.OccupiesSpace).ToSubCell = SubCell.FullCell;
				fixture.Block(cell);
				AddOccupant(fixture, blocker, cell);
			}

			var move = new Move(self, target, WDist.FromCells(8), ra2GroupArrival: group);
			SetField(move, "path", new List<CPos>());

			Assert.That(move.Tick(self), Is.False);
			Assert.That(move.Destination, Is.EqualTo(group ? new CPos(4, 6) : source));
		}

		[TestCase(100, 5)]
		[TestCase(101, 7)]
		public void GroupArrivalDisplacementUsesTheSynchronizedWorldTick(int tick, int expectedY)
		{
			var fixture = new PathReachabilityTest.MovementFixture(14);
			var world = fixture.World;
			SetField(world, "<WorldTick>k__BackingField", tick);
			var source = new CPos(6, 6);
			var north = new CPos(5, 5);
			var south = new CPos(5, 7);
			var self = MovementActor(fixture, source, source);
			AddOccupant(fixture, self, source);
			foreach (var cell in CVec.Directions.Select(direction => source + direction))
				if (cell != north && cell != south)
					fixture.Costs[cell] = PathGraph.MovementCostForUnreachableCell;

			var find = typeof(Move).GetMethod("FindGroupArrivalAlternate", BindingFlags.Static | BindingFlags.NonPublic);
			var route = (List<CPos>)find.Invoke(null, new object[] { self, self.OccupiesSpace, source, null });
			Assert.That(route, Is.EqualTo(new[] { new CPos(5, expectedY), source }));
		}

		[TestCase(-1, true, true)]
		[TestCase(-1, false, false)]
		[TestCase(1, true, true)]
		[TestCase(1, false, false)]
		[TestCase(2, true, false)]
		public void GroupArrivalHeightDifferenceRequiresAnEnterableRoute(int difference, bool ramp, bool permitted)
		{
			var fixture = new PathReachabilityTest.MovementFixture(14);
			var map = fixture.World.Map;
			SetField(map, "<Ramp>k__BackingField", new CellLayer<byte>(map));
			var source = new CPos(6, 6);
			var slot = new CPos(6, 5);
			var self = MovementActor(fixture, source, source);
			AddOccupant(fixture, self, source);
			map.Height[source] = 3;
			map.Height[slot] = (byte)(3 + difference);
			if (ramp)
				map.Ramp[difference < 0 ? slot : source] = 1;
			fixture.Costs.Clear(PathGraph.MovementCostForUnreachableCell);
			fixture.Costs[source] = 100;
			fixture.Costs[slot] = 100;

			var find = typeof(Move).GetMethod("FindGroupArrivalAlternate", BindingFlags.Static | BindingFlags.NonPublic);
			var route = (List<CPos>)find.Invoke(null, new object[] { self, self.OccupiesSpace, source, null });
			if (permitted)
				Assert.That(route, Is.EqualTo(new[] { slot, source }));
			else
				Assert.That(route, Is.Null);
		}

		[TestCase(false, false, false)]
		[TestCase(true, false, true)]
		[TestCase(true, true, false)]
		public void GroupArrivalOnlyDisplacesAnEligiblePreviouslyOrderedBlocker(bool sameGroup, bool alternateBlocksRoute, bool displaced)
		{
			var fixture = new PathReachabilityTest.MovementFixture(14);
			var world = fixture.World;
			SetField(world, "Timestep", 16);
			SetField(world, "<WorldTick>k__BackingField", 100);
			SetField(world.Map, "<Ramp>k__BackingField", new CellLayer<byte>(world.Map));
			var source = new CPos(3, 6);
			var target = new CPos(6, 6);
			var step = new CPos(4, 6);
			var self = MovementActor(fixture, source, source);
			var blocker = MovementActor(fixture, step, step);
			fixture.Costs.Clear(PathGraph.MovementCostForUnreachableCell);
			foreach (var cell in new[] { source, target, step, new CPos(3, 5), new CPos(3, 7) })
				fixture.Costs[cell] = 100;

			SetField(blocker, "<Owner>k__BackingField", self.Owner);
			SetField(blocker, "created", true);
			var mobile = (Mobile)blocker.OccupiesSpace;
			mobile.IsSettled = true;
			mobile.ToSubCell = SubCell.FullCell;
			fixture.Block(step);
			AddOccupant(fixture, blocker, step);
			AddOccupant(fixture, self, source);

			if (sameGroup)
			{
				var previous = new Move(blocker, step, WDist.FromCells(8), ra2GroupArrival: true);
				SetField(previous, "groupArrivalCompleted", true);
				var orders = (System.Runtime.CompilerServices.ConditionalWeakTable<Actor, Move>)typeof(Move)
					.GetField("GroupArrivalOrders", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
				orders.Add(blocker, previous);
			}

			var move = new Move(self, target, WDist.FromCells(8), ra2GroupArrival: true);
			var clearRoute = new List<CPos> { target, new CPos(5, 6), step, source };
			if (alternateBlocksRoute)
				clearRoute.AddRange(new[] { new CPos(3, 5), new CPos(3, 7) });

			var displace = typeof(Move).GetMethod("TryDisplaceGroupArrivalBlocker", BindingFlags.Instance | BindingFlags.NonPublic);
			Assert.That(displace.Invoke(move, new object[] { blocker, step, clearRoute }), Is.EqualTo(displaced));
			Assert.That(blocker.IsIdle, Is.EqualTo(!displaced));
		}

		[TestCase(false, 5)]
		[TestCase(true, 5)]
		[TestCase(false, 4)]
		[TestCase(true, 4)]
		public void GroupArrivalWaitsOnlyWhileTheFriendlyVehicleCanClearItsSlot(bool leaderWaiting, int sourceX)
		{
			var fixture = new PathReachabilityTest.MovementFixture(14);
			var world = fixture.World;
			SetField(world, "Timestep", 16);
			SetField(world.Map, "<Ramp>k__BackingField", new CellLayer<byte>(world.Map));
			var source = new CPos(sourceX, 6);
			var target = new CPos(6, 6);
			var self = MovementActor(fixture, source, source);
			var beyond = new CPos(7, 6);
			var leader = MovementActor(fixture, target, leaderWaiting ? target : beyond);
			SetField(leader, "<Owner>k__BackingField", self.Owner);
			if (leaderWaiting)
			{
				var leaderMove = new Move(leader, beyond, WDist.FromCells(8), ra2GroupArrival: true);
				SetField(leaderMove, "groupArrivalWaitStart", 99);
				SetField(leader, "currentActivity", leaderMove);
			}

			AddOccupant(fixture, leader, target);
			var move = new Move(self, target, WDist.FromCells(8), ra2GroupArrival: true);
			SetField(move, "path", new List<CPos>());

			for (var tick = 100; tick < 160; tick++)
			{
				SetField(world, "<WorldTick>k__BackingField", tick);
				Assert.That(move.Tick(self), Is.False);
				Assert.That(move.Destination, Is.EqualTo(target));
			}

			SetField(world, "<WorldTick>k__BackingField", 160);
			Assert.That(move.Tick(self), Is.False);
			Assert.That(move.Destination, Is.EqualTo(source));
		}

		[TestCase(BlockedByActor.All)]
		[TestCase(BlockedByActor.Stationary)]
		[TestCase(BlockedByActor.Immovable)]
		[TestCase(BlockedByActor.None)]
		public void EqualHeightEndpointsCanTravelDownAndUpRamps(BlockedByActor check)
		{
			var fixture = new PathReachabilityTest.MovementFixture(16);
			var source = new CPos(2, 6);
			var target = new CPos(12, 6);
			SetField(fixture.World.Map, "<Ramp>k__BackingField", new CellLayer<byte>(fixture.World.Map));
			fixture.Costs.Clear(PathGraph.MovementCostForUnreachableCell);
			for (var x = 2; x <= 12; x++)
			{
				var cell = new CPos(x, 6);
				fixture.Costs[cell] = 100;
				fixture.World.Map.Height[cell] = (byte)(5 + Math.Abs(x - 7));
				fixture.World.Map.Ramp[cell] = 1;
			}

			var actor = MovementActor(fixture, source, source);
			var path = ((Mobile)actor.OccupiesSpace).PathFinder.FindPathToTargetCell(actor, new[] { source }, target, check);
			Assert.That(path, Is.Not.Empty);
			Assert.That(path[0], Is.EqualTo(target));
			Assert.That(path.Select(c => fixture.World.Map.Height[c]).Distinct().OrderBy(h => h),
				Is.EqualTo(new byte[] { 5, 6, 7, 8, 9, 10 }));

			fixture.World.Map.Ramp.Clear(0);
			Assert.That(((Mobile)actor.OccupiesSpace).PathFinder.FindPathToTargetCell(actor, new[] { source }, target, check),
				Is.Empty, "Removing the ramps must not permit cliff traversal.");
		}

		[TestCase(true)]
		[TestCase(false)]
		public void FailedRa2HarvestMovementFinishesInsteadOfQueuingAnotherMove(bool enabled)
		{
			var fixture = new PathReachabilityTest.MovementFixture(8);
			var source = new CPos(2, 2);
			var actor = MovementActor(fixture, source, source);
			var mobile = (Mobile)actor.OccupiesSpace;
			if (!enabled)
				SetField(mobile, "<PathFinder>k__BackingField", new PathFinder(actor));
			SetField(mobile, "moveWrappers", Array.Empty<IWrapMove>());
			var harvester = (Harvester)RuntimeHelpers.GetUninitializedObject(typeof(Harvester));
			SetField(harvester, "contents", new Dictionary<string, int>());
			SetField(harvester, "Info", new HarvesterInfo());
			var activity = (HarvestResource)RuntimeHelpers.GetUninitializedObject(typeof(HarvestResource));
			SetField(activity, "harv", harvester);
			SetField(activity, "move", mobile);
			SetField(activity, "targetCell", new CPos(6, 2));
			SetField(activity, "notifyHarvesterActions", Array.Empty<INotifyHarvesterAction>());
			Assert.That(activity.Tick(actor), Is.False);
			var child = typeof(OpenRA.Activities.Activity).GetField("childActivity", BindingFlags.Instance | BindingFlags.NonPublic);
			Assert.That(child.GetValue(activity), Is.TypeOf<Move>());
			child.SetValue(activity, null); // The child completed without reaching the resource cell.
			Assert.That(activity.Tick(actor), Is.EqualTo(enabled));
			if (enabled)
			{
				Assert.That(child.GetValue(activity), Is.Null);
				Assert.That(typeof(HarvestResource).GetProperty("MovementFailed").GetValue(activity), Is.True);
			}
		}

		[TestCase(4, false, new int[0])]
		[TestCase(10, true, new[] { 9, 8, 7, 6, 5, 4 })]
		public void WorldFinderReturnsNativeEndpoints(int targetX, bool blocked, int[] expectedX)
		{
			var fixture = new PathReachabilityTest.MovementFixture(13);
			var source = new CPos(4, 6);
			var target = new CPos(targetX, 6);
			if (blocked)
				fixture.Costs[target] = PathGraph.MovementCostForUnreachableCell;

			var actor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			var mobile = (Mobile)RuntimeHelpers.GetUninitializedObject(typeof(Mobile));
			SetField(actor, "World", fixture.World);
			SetField(actor, "<OccupiesSpace>k__BackingField", mobile);
			SetField(mobile, "<Locomotor>k__BackingField", fixture.Locomotor);
			var init = new ActorInitializer(actor, new TypeDictionary());
			var enabled = FieldLoader.Load<PathFinderInfo>(new MiniYaml(null, MiniYaml.FromString("UseRa2LocalSearch: true")));
			var finder = (IPathFinder)enabled.Create(init);
			Assert.That(finder, Is.TypeOf<Ra2PathFinder>());
			Assert.That(finder.FindPathToTargetCell(actor, new[] { source }, target, BlockedByActor.All),
				Is.EqualTo(expectedX.Select(x => new CPos(x, 6))));
			Assert.That(new PathFinderInfo().Create(init), Is.TypeOf<PathFinder>());
		}

		[Test]
		public void HarvesterWithIdleWhenNoResourcesStopsWhenNoDeliveryBuildingExists()
		{
			var fixture = new PathReachabilityTest.MovementFixture(8);
			var source = new CPos(2, 2);
			var actor = MovementActor(fixture, source, source);
			var mobile = (Mobile)actor.OccupiesSpace;
			var world = fixture.World;
			var traitDictType = typeof(World).GetField("TraitDict", BindingFlags.Instance | BindingFlags.NonPublic).FieldType;
			SetField(world, "TraitDict", Activator.CreateInstance(traitDictType, true));

			var harvInfo = FieldLoader.Load<HarvesterInfo>(new MiniYaml(null, MiniYaml.FromString("IdleWhenNoResources: true")));
			var harvester = (Harvester)RuntimeHelpers.GetUninitializedObject(typeof(Harvester));
			SetField(harvester, "contents", new Dictionary<string, int>());
			SetField(harvester, "Info", harvInfo);

			var activity = (FindAndDeliverResources)RuntimeHelpers.GetUninitializedObject(typeof(FindAndDeliverResources));
			SetField(activity, "harv", harvester);
			SetField(activity, "harvInfo", harvInfo);
			SetField(activity, "mobile", mobile);

			// RA2 1.006 UnitClass::Mission_Harvest: no refinery -> immediately idle (Tick returns true).
			Assert.That(activity.Tick(actor), Is.True);
		}

		sealed class TestImmovableSpace : IOccupySpace
		{
			readonly (CPos Cell, SubCell SubCell)[] occupied;
			public CPos TopLeft { get; }
			public WPos CenterPosition => WPos.Zero;

			public TestImmovableSpace(params CPos[] cells)
			{
				TopLeft = cells[0];
				occupied = cells.Select(c => (c, SubCell.FullCell)).ToArray();
			}

			public (CPos Cell, SubCell SubCell)[] OccupiedCells() => occupied;
		}

		static (World World, Map Map, ActorMap ActorMap, Locomotor Locomotor) CreateFlatIsometricFixture(int width = 32, int height = 32)
		{
			var gridType = MapGridType.RectangularIsometric;
			var size = new Size(width, height);
			var grid = new MapGrid(new MiniYaml("", MiniYaml.FromString($"Type: {gridType}")));
			var map = (Map)RuntimeHelpers.GetUninitializedObject(typeof(Map));
			SetField(map, "Grid", grid);
			SetField(map, "<MapSize>k__BackingField", new int2(width, height));
			SetField(map, "Bounds", new Rectangle(1, 1, width - 2, height - 2));
			SetField(map, "PlayableBounds", new Rectangle(2, 4, width - 4, height - 8));
			SetField(map, "<Height>k__BackingField", new CellLayer<byte>(gridType, size));
			SetField(map, "<Ramp>k__BackingField", new CellLayer<byte>(gridType, size));
			SetField(map, "<CustomTerrain>k__BackingField", new CellLayer<byte>(gridType, size));
			SetField(map, "cachedTerrainIndexes", new CellLayer<short>(gridType, size));

			var world = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
			SetField(world, "Map", map);
			SetField(world, "Timestep", Ra2PathTiming.ReferenceTimestep);

			var actorMap = (ActorMap)RuntimeHelpers.GetUninitializedObject(typeof(ActorMap));
			actorMap.CustomMovementLayers = new ICustomMovementLayer[1];
			SetField(actorMap, "map", map);
			var nodeType = typeof(ActorMap).GetNestedType("InfluenceNode", BindingFlags.NonPublic);
			var layerType = typeof(CellLayer<>).MakeGenericType(nodeType);
			var influence = Array.CreateInstance(layerType, 1);
			influence.SetValue(Activator.CreateInstance(layerType, gridType, size), 0);
			SetField(actorMap, "influence", influence);
			SetField(actorMap, "occupiedGroundCells", new HashSet<MPos>());
			SetField(actorMap, "cellTriggerInfluence", new Dictionary<CPos, List<object>>().GetType() == null
				? null
				: Activator.CreateInstance(typeof(ActorMap).GetField("cellTriggerInfluence", BindingFlags.Instance | BindingFlags.NonPublic).FieldType));
			SetField(world, "ActorMap", actorMap);

			var locomotor = (Locomotor)RuntimeHelpers.GetUninitializedObject(typeof(Locomotor));
			SetField(locomotor, "world", world);
			var locomotorInfo = new LocomotorInfo();
			SetField(locomotorInfo, "Name", "tracked");
			SetField(locomotor, "Info", locomotorInfo);
			SetField(locomotor, "dirtyCells", new HashSet<CPos>());
			var costs = new CellLayer<short>(map);
			costs.Clear(100);
			SetField(locomotor, "cellsCost", new[] { costs });
			var cacheType = typeof(Locomotor).GetNestedType("CellCache", BindingFlags.NonPublic);
			var cacheLayerType = typeof(CellLayer<>).MakeGenericType(cacheType);
			var cacheLayers = Array.CreateInstance(cacheLayerType, 1);
			cacheLayers.SetValue(Activator.CreateInstance(cacheLayerType, gridType, size), 0);
			SetField(locomotor, "blockingCache", cacheLayers);

			return (world, map, actorMap, locomotor);
		}

		static void BlockLocomotorCell(Locomotor locomotor, CPos cell, bool blocked)
		{
			var cacheType = typeof(Locomotor).GetNestedType("CellCache", BindingFlags.NonPublic);
			var layers = (Array)typeof(Locomotor).GetField("blockingCache", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(locomotor);
			var layer = layers.GetValue(0);
			var indexer = layer.GetType().GetProperty("Item", new[] { typeof(CPos) });
			var cache = Activator.CreateInstance(cacheType);
			SetField(cache, "CellFlag", blocked ? CellFlag.HasStationaryActor : CellFlag.HasFreeSpace);
			indexer.SetValue(layer, cache, new object[] { cell });
		}

		static Ra2PathFinder CreateRa2PathFinder(Actor actor, bool groupDrive, bool zoneConstrained, bool originalLimit)
		{
			var init = new ActorInitializer(actor, new TypeDictionary());
			var yaml = $"UseRa2LocalSearch: true\nUseRa2GroupDriveTrack: {groupDrive}\nUseRa2ZoneConstrainedSearch: {zoneConstrained}\nUseRa2OriginalLargeGroupSearchLimit: {originalLimit}";
			var info = FieldLoader.Load<PathFinderInfo>(new MiniYaml(null, MiniYaml.FromString(yaml)));
			return (Ra2PathFinder)info.Create(init);
		}

		[Test]
		public void FlatGroupCorridorUpdatesZonesOnBuildingPlaceSplitAndSell()
		{
			var (world, map, actorMap, locomotor) = CreateFlatIsometricFixture(40, 40);
			var corridorType = typeof(Ra2PathSearch).Assembly.GetType("OpenRA.Mods.Common.Pathfinder.Ra2FlatGroupCorridor", true);
			var zoneRouteType = typeof(Ra2PathSearch).Assembly.GetType("OpenRA.Mods.Common.Pathfinder.Ra2ZoneRoute", true);
			var tryCreate = corridorType.GetMethod("TryCreate", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
			var hasBlockedProp = corridorType.GetProperty("HasBlockedCells", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			var findZoneRoute = corridorType.GetMethod("FindZoneRoute", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			var finePathProp = zoneRouteType.GetProperty("FinePath", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			var containsMethod = zoneRouteType.GetMethod("Contains", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

			var corridor = tryCreate.Invoke(null, new object[] { map, null, world, default(BitSet<CrushClass>) });
			Assert.That(corridor, Is.Not.Null);
			Assert.That(hasBlockedProp.GetValue(corridor), Is.False);

			var source = new MPos(8, 20).ToCPos(map);
			var target = new MPos(32, 20).ToCPos(map);
			Assert.That(map.ContainsPlayableCell(source), Is.True);
			Assert.That(map.ContainsPlayableCell(target), Is.True);

			// Vertical wall line across U=20 (V=8..32) intersects the direct corridor between source and target.
			var wallCells = Enumerable.Range(8, 25).Select(v => new MPos(20, v).ToCPos(map))
				.Where(map.ContainsPlayableCell).ToArray();
			var directRoute = findZoneRoute.Invoke(corridor, new object[] { source, target, null });
			Assert.That(directRoute, Is.Not.Null);
			var initialFinePath = ((int[])finePathProp.GetValue(directRoute)).ToArray();
			Assert.That(wallCells.Any(c => (bool)containsMethod.Invoke(directRoute, new object[] { c })), Is.True);

			// Place the wall of immovable buildings across U=20 (V=8..32), splitting blocks and blocking the direct corridor.
			var wallSpace = new TestImmovableSpace(wallCells);
			var wallActor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			SetField(wallActor, "World", world);
			SetField(wallActor, "<OccupiesSpace>k__BackingField", wallSpace);
			actorMap.AddInfluence(wallActor, wallSpace);
			foreach (var c in wallCells)
				BlockLocomotorCell(locomotor, c, true);

			Assert.That(hasBlockedProp.GetValue(corridor), Is.True);
			var detouredRoute = findZoneRoute.Invoke(corridor, new object[] { source, target, null });
			Assert.That(detouredRoute, Is.Not.Null);
			foreach (var c in wallCells)
				Assert.That(containsMethod.Invoke(detouredRoute, new object[] { c }), Is.False,
					$"Blocked building cell {c} must not remain in passable zones.");

			// Seal a closed ring of immovable buildings at Chebyshev radius 2 around target so source and target are disconnected.
			var sealCells = Enumerable.Range(-2, 5)
				.SelectMany(dy => Enumerable.Range(-2, 5).Select(dx => target + new CVec(dx, dy)))
				.Where(c => Math.Max(Math.Abs(c.X - target.X), Math.Abs(c.Y - target.Y)) == 2 && map.ContainsPlayableCell(c))
				.ToArray();
			var sealSpace = new TestImmovableSpace(sealCells);
			var sealActor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			SetField(sealActor, "World", world);
			SetField(sealActor, "<OccupiesSpace>k__BackingField", sealSpace);
			actorMap.AddInfluence(sealActor, sealSpace);
			Assert.That(findZoneRoute.Invoke(corridor, new object[] { source, target, null }), Is.Null);

			// Sell/remove both structures; corridor must restore exact original direct route and clear blocked count.
			actorMap.RemoveInfluence(sealActor, sealSpace);
			actorMap.RemoveInfluence(wallActor, wallSpace);
			foreach (var c in wallCells)
				BlockLocomotorCell(locomotor, c, false);

			Assert.That(hasBlockedProp.GetValue(corridor), Is.False);
			var restoredRoute = findZoneRoute.Invoke(corridor, new object[] { source, target, null });
			Assert.That(restoredRoute, Is.Not.Null);
			Assert.That((int[])finePathProp.GetValue(restoredRoute), Is.EqualTo(initialFinePath));
		}

		[Test]
		public void FindPathAvoidingCellRoutesAroundBlockedCellAndRejectsBlockedGoal()
		{
			var fixture = new PathReachabilityTest.MovementFixture(16);
			var source = new CPos(3, 6);
			var blocked = new CPos(4, 6);
			var target = new CPos(8, 6);
			var self = MovementActor(fixture, source, source);
			var finder = CreateRa2PathFinder(self, groupDrive: false, zoneConstrained: true, originalLimit: true);
			SetField((Mobile)self.OccupiesSpace, "<PathFinder>k__BackingField", finder);
			var avoidMethod = typeof(Ra2PathFinder).GetMethod("FindPathAvoidingCell", BindingFlags.Instance | BindingFlags.NonPublic);

			var detour = (List<CPos>)avoidMethod.Invoke(finder, new object[] { self, source, target, BlockedByActor.Stationary, blocked, null });
			Assert.That(detour, Is.Not.Empty);
			Assert.That(detour[0], Is.EqualTo(target));
			Assert.That(detour[^1], Is.EqualTo(source));
			Assert.That(detour, Does.Not.Contain(blocked));

			Assert.That((List<CPos>)avoidMethod.Invoke(finder, new object[] { self, source, blocked, BlockedByActor.Stationary, blocked, null }), Is.Empty);
			Assert.That((List<CPos>)avoidMethod.Invoke(finder, new object[] { self, source, source, BlockedByActor.Stationary, source, null }), Is.Empty);
		}

		[Test]
		public void PopPathSettledBlockerUsesRa2PathFinderAndEvacuatingBlockerWaitsSingleFile()
		{
			var fixture = new PathReachabilityTest.MovementFixture(16);
			var traitDictType = typeof(World).GetField("TraitDict", BindingFlags.Instance | BindingFlags.NonPublic).FieldType;
			SetField(fixture.World, "TraitDict", Activator.CreateInstance(traitDictType, true));
			SetField(fixture.World, "Timestep", Ra2PathTiming.ReferenceTimestep);
			SetField(fixture.World.Map, "<Ramp>k__BackingField", new CellLayer<byte>(fixture.World.Map));
			SetField(fixture.Locomotor, "terrainInfos", new[] { new LocomotorInfo.TerrainInfo(100, 100) });

			var source = new CPos(3, 6);
			var step = new CPos(4, 6);
			var target = new CPos(8, 6);
			var self = MovementActor(fixture, source, source);
			var selfMobile = (Mobile)self.OccupiesSpace;
			SetField(selfMobile.Info, "<LocomotorInfo>k__BackingField", fixture.Locomotor.Info);
			SetField(selfMobile.Info, "Ra2DriveSpeed", (byte)6);
			SetField(selfMobile, "speedModifiers", Array.Empty<ISpeedModifier>());
			AddOccupant(fixture, self, source);
			fixture.Block(source, false);

			// Note: fixture.Finder has no HierarchicalPathFinder dictionaries on Ra2PathFinder; calling base.FindPathToTargetCell throws NRE!
			var finder = CreateRa2PathFinder(self, groupDrive: false, zoneConstrained: false, originalLimit: true);
			SetField(selfMobile, "<PathFinder>k__BackingField", finder);

			// 1. Settled friendly blocker at step -> detours via Ra2PathFinder.FindPathAvoidingCell without touching base HPF/FindBidiPath.
			var settled = MovementActor(fixture, step, step);
			SetField(settled, "<Owner>k__BackingField", self.Owner);
			var settledMobile = (Mobile)settled.OccupiesSpace;
			settledMobile.IsSettled = true;
			settledMobile.ToSubCell = SubCell.FullCell;
			AddOccupant(fixture, settled, step);

			var move = new ProbeMove(self, target);
			SetField(move, "path", new List<CPos> { target, new(7, 6), new(6, 6), new(5, 6), step });
			var detourStep = move.TryStep(self);
			Assert.That(detourStep, Is.Not.Null);
			Assert.That(detourStep.Value.Cell, Is.Not.EqualTo(step));

			// 2. Evacuating friendly blocker at step -> waits in single-file RA2 discipline without 4-tick overtake repathing.
			var evacuating = MovementActor(fixture, step, new CPos(5, 6));
			SetField(evacuating, "<Owner>k__BackingField", self.Owner);
			var evacMobile = (Mobile)evacuating.OccupiesSpace;
			evacMobile.ToSubCell = SubCell.FullCell;
			SetField(evacMobile.Info, "Ra2DriveSpeed", (byte)4);
			SetField(evacMobile, "movementTypes", MovementType.Horizontal);
			SetField(evacMobile, "speedModifiers", Array.Empty<ISpeedModifier>());

			// Replace occupant at step with evacuating friendly unit moving diagonally so Ra2DriveLeader does not tail-follow.
			var layer = ((Array)typeof(ActorMap).GetField("influence", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(fixture.ActorMap)).GetValue(0);
			layer.GetType().GetProperty("Item", new[] { typeof(CPos) }).SetValue(layer, null, new object[] { step });
			SetField(evacMobile, "<ToCell>k__BackingField", new CPos(5, 7));
			AddOccupant(fixture, evacuating, step);

			var followMove = new ProbeMove(self, target);
			SetField(followMove, "path", new List<CPos> { target, new(7, 6), new(6, 6), new(5, 6), step });
			for (var tick = 10; tick <= 25; tick++)
			{
				SetField(fixture.World, "<WorldTick>k__BackingField", tick);
				Assert.That(followMove.TryStep(self), Is.Null, $"tick {tick}");
				Assert.That(followMove.NextCell, Is.EqualTo(step), $"tick {tick}");
			}
		}

		static CellLayer<short> GetGroundCellsCost(Locomotor locomotor)
		{
			var costs = (CellLayer<short>[])typeof(Locomotor)
				.GetField("cellsCost", BindingFlags.Instance | BindingFlags.NonPublic)
				.GetValue(locomotor);
			return costs[0];
		}

		static void SetGroundCellCostAndNotify(Locomotor locomotor, CPos cell, short newCost)
		{
			var costs = GetGroundCellsCost(locomotor);
			var oldCost = costs[cell];
			costs[cell] = newCost;
			var handler = (Action<CPos, short, short>)typeof(Locomotor)
				.GetField("CellCostChanged", BindingFlags.Instance | BindingFlags.NonPublic)
				.GetValue(locomotor);
			handler?.Invoke(cell, oldCost, newCost);
		}

		[Test]
		public void FlatGroupCorridorSupportsMixedTerrainsWaterBarriersAndDynamicTerrainChanges()
		{
			var (world, map, _, locomotor) = CreateFlatIsometricFixture(40, 40);
			SetField(locomotor, "MovementClass", 0b0011u);
			var corridorType = typeof(Ra2PathSearch).Assembly.GetType("OpenRA.Mods.Common.Pathfinder.Ra2FlatGroupCorridor", true);
			var zoneRouteType = typeof(Ra2PathSearch).Assembly.GetType("OpenRA.Mods.Common.Pathfinder.Ra2ZoneRoute", true);
			var tryCreateForLocomotor = corridorType.GetMethod("TryCreateForLocomotor", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
			var hasBlockedProp = corridorType.GetProperty("HasBlockedCells", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			var findZoneRoute = corridorType.GetMethod("FindZoneRoute", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			var containsMethod = zoneRouteType.GetMethod("Contains", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

			// Mix multiple terrain indexes across the map (e.g. Clear=0, Gems=1, Water=2).
			var cachedTerrain = (CellLayer<short>)typeof(Map)
				.GetField("cachedTerrainIndexes", BindingFlags.Instance | BindingFlags.NonPublic)
				.GetValue(map);
			for (var v = 0; v < 40; v++)
				for (var u = 0; u < 40; u++)
					cachedTerrain[new MPos(u, v)] = (short)((u + v) % 2);

			// Paint a vertical impassable water barrier across U=20 (V=8..28) while leaving openings above/below.
			var groundCosts = GetGroundCellsCost(locomotor);
			var barrierCells = Enumerable.Range(8, 21)
				.Select(v => new MPos(20, v).ToCPos(map))
				.Where(map.ContainsPlayableCell)
				.ToArray();
			foreach (var c in barrierCells)
			{
				cachedTerrain[c] = 2;
				groundCosts[c] = PathGraph.MovementCostForUnreachableCell;
			}

			var corridor = tryCreateForLocomotor.Invoke(null, new object[] { map, null, world, locomotor, default(BitSet<CrushClass>) });
			Assert.That(corridor, Is.Not.Null);
			Assert.That(hasBlockedProp.GetValue(corridor), Is.False,
				"Impassable terrain alone must not mark actor-blocked cells so BlockedByActor.None stays eligible.");

			var source = new MPos(8, 18).ToCPos(map);
			var target = new MPos(32, 18).ToCPos(map);
			Assert.That(map.ContainsPlayableCell(source), Is.True);
			Assert.That(map.ContainsPlayableCell(target), Is.True);

			var detouredRoute = findZoneRoute.Invoke(corridor, new object[] { source, target, null });
			Assert.That(detouredRoute, Is.Not.Null);
			foreach (var c in barrierCells)
				Assert.That(containsMethod.Invoke(detouredRoute, new object[] { c }), Is.False,
					$"Water cell {c} must be excluded from passable zones.");

			// Changing a passable cell's cost (e.g. Clear -> Gems) does not block it or invalidate the corridor.
			var gemCell = new MPos(10, 18).ToCPos(map);
			SetGroundCellCostAndNotify(locomotor, gemCell, 142);
			Assert.That(findZoneRoute.Invoke(corridor, new object[] { source, target, null }), Is.Not.Null);

			// Dynamically extend the water barrier across the entire map height -> West and East become disconnected.
			var fullRiverCells = Enumerable.Range(0, 40)
				.Select(v => new MPos(20, v).ToCPos(map))
				.ToArray();
			foreach (var c in fullRiverCells)
				SetGroundCellCostAndNotify(locomotor, c, PathGraph.MovementCostForUnreachableCell);
			Assert.That(findZoneRoute.Invoke(corridor, new object[] { source, target, null }), Is.Null);

			// Open a single land crossing through the river -> route recovers and must pass through the crossing.
			var gapCells = Enumerable.Range(16, 5)
				.Select(v => new MPos(20, v).ToCPos(map))
				.Where(map.ContainsPlayableCell)
				.ToArray();
			foreach (var c in gapCells)
				SetGroundCellCostAndNotify(locomotor, c, 100);

			var reopenedRoute = findZoneRoute.Invoke(corridor, new object[] { source, target, null });
			Assert.That(reopenedRoute, Is.Not.Null);
			Assert.That(gapCells.Any(c => (bool)containsMethod.Invoke(reopenedRoute, new object[] { c })), Is.True,
				"Opening a gap through impassable terrain must update zones to allow passage.");
		}

		[Test]
		public void FlatGroupCorridorSupportsOddMapDimensionsAndOddPlayableBounds()
		{
			var (world, map, _, locomotor) = CreateFlatIsometricFixture(33, 35);
			SetField(map, "Bounds", new Rectangle(1, 1, 31, 33));
			SetField(map, "PlayableBounds", new Rectangle(2, 5, 29, 21));
			SetField(locomotor, "MovementClass", 0b0001u);

			var corridorType = typeof(Ra2PathSearch).Assembly.GetType("OpenRA.Mods.Common.Pathfinder.Ra2FlatGroupCorridor", true);
			var zoneRouteType = typeof(Ra2PathSearch).Assembly.GetType("OpenRA.Mods.Common.Pathfinder.Ra2ZoneRoute", true);
			var tryCreateForLocomotor = corridorType.GetMethod("TryCreateForLocomotor", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
			var findZoneRoute = corridorType.GetMethod("FindZoneRoute", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			var containsMethod = zoneRouteType.GetMethod("Contains", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

			var corridor = tryCreateForLocomotor.Invoke(null, new object[] { map, null, world, locomotor, default(BitSet<CrushClass>) });
			Assert.That(corridor, Is.Not.Null);

			var topLeft = new MPos(3, 6).ToCPos(map);
			var bottomRight = new MPos(29, 24).ToCPos(map);
			Assert.That(map.ContainsPlayableCell(topLeft), Is.True);
			Assert.That(map.ContainsPlayableCell(bottomRight), Is.True);

			var route = findZoneRoute.Invoke(corridor, new object[] { topLeft, bottomRight, null });
			Assert.That(route, Is.Not.Null);
			Assert.That(containsMethod.Invoke(route, new object[] { topLeft }), Is.True);
			Assert.That(containsMethod.Invoke(route, new object[] { bottomRight }), Is.True);

			// Height or ramp marks the corridor non-flat instead of disqualifying the map.
			var isFlatProp = corridorType.GetProperty("IsFlatMap", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			Assert.That(isFlatProp.GetValue(corridor), Is.True);
			map.Height[new MPos(10, 10)] = 1;
			var elevatedCorridor = tryCreateForLocomotor.Invoke(null, new object[] { map, null, world, locomotor, default(BitSet<CrushClass>) });
			Assert.That(elevatedCorridor, Is.Not.Null);
			Assert.That(isFlatProp.GetValue(elevatedCorridor), Is.False);
			map.Height[new MPos(10, 10)] = 0;
			map.Ramp[new MPos(10, 10)] = 1;
			var rampCorridor = tryCreateForLocomotor.Invoke(null, new object[] { map, null, world, locomotor, default(BitSet<CrushClass>) });
			Assert.That(rampCorridor, Is.Not.Null);
			Assert.That(isFlatProp.GetValue(rampCorridor), Is.False);
		}

		[Test]
		public void FlatGroupCorridorRespectsCliffsAndRoutesThroughRamps()
		{
			var (world, map, actorMap, locomotor) = CreateFlatIsometricFixture(40, 40);
			SetField(map, "Grid", new MapGrid(new MiniYaml("", MiniYaml.FromString("Type: RectangularIsometric\nMaximumTerrainHeight: 8"))));
			SetField(locomotor, "MovementClass", 0b0001u);
			SetField(locomotor, "actorMap", actorMap);
			SetField(locomotor, "terrainInfos", new[] { new LocomotorInfo.TerrainInfo(100, 100) });

			var corridorType = typeof(Ra2PathSearch).Assembly.GetType("OpenRA.Mods.Common.Pathfinder.Ra2FlatGroupCorridor", true);
			var tryCreateForLocomotor = corridorType.GetMethod("TryCreateForLocomotor", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
			var findZoneRoute = corridorType.GetMethod("FindZoneRoute", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			var isFlatProp = corridorType.GetProperty("IsFlatMap", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			var usesGroundSearch = typeof(Ra2PathFinder).GetMethod("UsesGroundSearch", BindingFlags.Static | BindingFlags.NonPublic);
			var usesFlatGroundStep = typeof(Ra2PathFinder).GetMethod("UsesFlatGroundStep", BindingFlags.Static | BindingFlags.NonPublic);

			// Split map into West valley (U < 20, Height = 0) and East plateau (U >= 20, Height = 2) with sheer cliff.
			for (var v = 0; v < 40; v++)
				for (var u = 20; u < 40; u++)
					map.Height[new MPos(u, v)] = 2;

			var valley = new MPos(8, 18).ToCPos(map);
			var plateau = new MPos(30, 18).ToCPos(map);
			Assert.That(map.ContainsPlayableCell(valley), Is.True);
			Assert.That(map.ContainsPlayableCell(plateau), Is.True);
			Assert.That(usesGroundSearch.Invoke(null, new object[] { map, valley, plateau }), Is.True);
			Assert.That(usesFlatGroundStep.Invoke(null, new object[] { map, valley, plateau }), Is.False);

			// 1. Sheer 2-level cliff without ramps: corridor splits plateau and valley into disconnected zones.
			var cliff2Corridor = tryCreateForLocomotor.Invoke(null, new object[] { map, null, world, locomotor, default(BitSet<CrushClass>) });
			Assert.That(cliff2Corridor, Is.Not.Null);
			Assert.That(isFlatProp.GetValue(cliff2Corridor), Is.False);
			Assert.That(findZoneRoute.Invoke(cliff2Corridor, new object[] { valley, plateau, null }), Is.Null);

			// 2. Sheer 1-level cliff without ramps: still disconnected (IsRa2Cliff forbids 1-level step without Ramp).
			for (var v = 0; v < 40; v++)
				for (var u = 20; u < 40; u++)
					map.Height[new MPos(u, v)] = 1;

			var cliff1Corridor = tryCreateForLocomotor.Invoke(null, new object[] { map, null, world, locomotor, default(BitSet<CrushClass>) });
			Assert.That(cliff1Corridor, Is.Not.Null);
			Assert.That(findZoneRoute.Invoke(cliff1Corridor, new object[] { valley, plateau, null }), Is.Null);

			// 3. Build a 2-level plateau (Height = 2) connected only by a ramp at V=16..20 (U=18: H=0/R=1, U=19: H=1/R=1).
			for (var v = 0; v < 40; v++)
				for (var u = 20; u < 40; u++)
					map.Height[new MPos(u, v)] = 2;

			for (var v = 16; v <= 20; v++)
			{
				map.Height[new MPos(18, v)] = 0;
				map.Ramp[new MPos(18, v)] = 1;
				map.Height[new MPos(19, v)] = 1;
				map.Ramp[new MPos(19, v)] = 1;
			}

			var rampCorridor = tryCreateForLocomotor.Invoke(null, new object[] { map, null, world, locomotor, default(BitSet<CrushClass>) });
			Assert.That(rampCorridor, Is.Not.Null);
			Assert.That(findZoneRoute.Invoke(rampCorridor, new object[] { valley, plateau, null }), Is.Not.Null);
			Assert.That(findZoneRoute.Invoke(rampCorridor, new object[] { plateau, valley, null }), Is.Not.Null);

			// 4. End-to-end Ra2PathFinder search uphill and downhill using the elevated zone corridor.
			var tank = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			var mobile = (Mobile)RuntimeHelpers.GetUninitializedObject(typeof(Mobile));
			var mobileInfo = new MobileInfo();
			SetField(mobileInfo, "locomotor", locomotor);
			typeof(Mobile).GetField("Info").SetValue(mobile, mobileInfo);
			SetField(tank, "World", world);
			SetField(tank, "<Owner>k__BackingField", RuntimeHelpers.GetUninitializedObject(typeof(Player)));
			SetField(tank, "<OccupiesSpace>k__BackingField", mobile);
			SetField(mobile, "<Locomotor>k__BackingField", locomotor);
			SetField(mobile, "self", tank);
			SetField(mobile, "<FromCell>k__BackingField", valley);
			SetField(mobile, "<ToCell>k__BackingField", valley);

			var finder = CreateRa2PathFinder(tank, groupDrive: true, zoneConstrained: true, originalLimit: true);
			SetField(mobile, "<PathFinder>k__BackingField", finder);

			void AssertValidClimbRoute(List<CPos> route, CPos expectedStart, CPos expectedEnd)
			{
				Assert.That(route, Is.Not.Empty);
				Assert.That(route[0], Is.EqualTo(expectedEnd));
				Assert.That(route[^1], Is.EqualTo(expectedStart));
				for (var i = route.Count - 1; i > 0; i--)
				{
					var from = route[i];
					var to = route[i - 1];
					var diff = map.Height[to] - map.Height[from];
					Assert.That(Math.Abs(diff), Is.LessThanOrEqualTo(1), $"Cliff jump from {from} (H={map.Height[from]}) to {to} (H={map.Height[to]}).");
					if (diff == 1)
						Assert.That(map.Ramp[from], Is.Not.EqualTo(0), $"Uphill cliff without ramp from {from} to {to}.");
					else if (diff == -1)
						Assert.That(map.Ramp[to], Is.Not.EqualTo(0), $"Downhill cliff without ramp from {from} to {to}.");
				}
			}

			var uphill = finder.FindPathToTargetCell(tank, new[] { valley }, plateau, BlockedByActor.All);
			AssertValidClimbRoute(uphill, valley, plateau);

			var downhill = finder.FindPathToTargetCell(tank, new[] { plateau }, valley, BlockedByActor.All);
			AssertValidClimbRoute(downhill, plateau, valley);
		}

		[Test]
		public void Ra2PathFinderSeparatesCorridorsByLocomotorMovementClass()
		{
			var (world, map, _, landLocomotor) = CreateFlatIsometricFixture(40, 40);
			SetField(landLocomotor, "MovementClass", 0b0001u);

			// Create a second locomotor that can cross water (different MovementClass).
			var amphibLocomotor = (Locomotor)RuntimeHelpers.GetUninitializedObject(typeof(Locomotor));
			SetField(amphibLocomotor, "world", world);
			var amphibInfo = new LocomotorInfo();
			SetField(amphibInfo, "Name", "tracked");
			SetField(amphibLocomotor, "Info", amphibInfo);
			SetField(amphibLocomotor, "MovementClass", 0b0011u);
			SetField(amphibLocomotor, "dirtyCells", new HashSet<CPos>());
			var amphibCosts = new CellLayer<short>(map);
			amphibCosts.Clear(100);
			SetField(amphibLocomotor, "cellsCost", new[] { amphibCosts });

			// Seal a ring around target that is impassable to landLocomotor but passable to amphibLocomotor.
			var source = new MPos(8, 18).ToCPos(map);
			var target = new MPos(30, 18).ToCPos(map);
			var landCosts = GetGroundCellsCost(landLocomotor);
			var ringCells = Enumerable.Range(-2, 5)
				.SelectMany(dy => Enumerable.Range(-2, 5).Select(dx => target + new CVec(dx, dy)))
				.Where(c => Math.Max(Math.Abs(c.X - target.X), Math.Abs(c.Y - target.Y)) == 2 && map.ContainsPlayableCell(c))
				.ToArray();
			foreach (var c in ringCells)
				landCosts[c] = PathGraph.MovementCostForUnreachableCell;

			var worldActor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			SetField(worldActor, "World", world);
			var finder = CreateRa2PathFinder(worldActor, groupDrive: true, zoneConstrained: true, originalLimit: true);
			var useGroupDriveProp = typeof(Ra2PathFinder).GetProperty("UseGroupDriveTrack", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			Assert.That(useGroupDriveProp.GetValue(finder), Is.True);

			var corridorType = typeof(Ra2PathSearch).Assembly.GetType("OpenRA.Mods.Common.Pathfinder.Ra2FlatGroupCorridor", true);
			var findZoneRoute = corridorType.GetMethod("FindZoneRoute", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			var selectMethod = typeof(Ra2PathFinder).GetMethod("SelectFlatGroupCorridor", BindingFlags.Instance | BindingFlags.NonPublic);
			var landCorridor = selectMethod.Invoke(finder, new object[] { world, landLocomotor, BlockedByActor.All, null });
			var amphibCorridor = selectMethod.Invoke(finder, new object[] { world, amphibLocomotor, BlockedByActor.All, null });

			Assert.That(landCorridor, Is.Not.Null);
			Assert.That(amphibCorridor, Is.Not.Null);
			Assert.That(amphibCorridor, Is.Not.SameAs(landCorridor));
			Assert.That(findZoneRoute.Invoke(landCorridor, new object[] { source, target, null }), Is.Null);
			Assert.That(findZoneRoute.Invoke(amphibCorridor, new object[] { source, target, null }), Is.Not.Null);
		}

		sealed class TestElevatedBridgeLayer : ICustomMovementLayer
		{
			readonly HashSet<CPos> deck;
			readonly HashSet<CPos> portals;

			public TestElevatedBridgeLayer(IEnumerable<CPos> deckCells, IEnumerable<CPos> portalCells)
			{
				deck = new HashSet<CPos>(deckCells.Select(c => new CPos(c.X, c.Y, CustomMovementLayerType.ElevatedBridge)));
				portals = new HashSet<CPos>();
				foreach (var p in portalCells)
				{
					portals.Add(new CPos(p.X, p.Y, 0));
					portals.Add(new CPos(p.X, p.Y, CustomMovementLayerType.ElevatedBridge));
				}
			}

			public bool EnabledForLocomotor(LocomotorInfo li) => true;
			public byte Index => CustomMovementLayerType.ElevatedBridge;
			public bool InteractsWithDefaultLayer => true;
			public bool ReturnToGroundLayerOnIdle => false;

			public WPos CenterOfCell(CPos cell) =>
				deck.Contains(new CPos(cell.X, cell.Y, CustomMovementLayerType.ElevatedBridge))
					? new WPos(1024, 1024, 2048)
					: WPos.Zero;

			public short EntryMovementCost(LocomotorInfo li, CPos cell) =>
				portals.Contains(cell) ? (short)0 : PathGraph.MovementCostForUnreachableCell;

			public short ExitMovementCost(LocomotorInfo li, CPos cell) =>
				portals.Contains(cell) ? (short)0 : PathGraph.MovementCostForUnreachableCell;

			public byte GetTerrainIndex(CPos cell) =>
				deck.Contains(new CPos(cell.X, cell.Y, CustomMovementLayerType.ElevatedBridge)) ? (byte)0 : byte.MaxValue;
		}

		[Test]
		public void FlatGroupCorridorSupportsElevatedBridgeTraversalIsolationAndDestruction()
		{
			var (world, map, actorMap, locomotor) = CreateFlatIsometricFixture(40, 40);
			SetField(locomotor, "MovementClass", 0b0001u);
			SetField(locomotor, "actorMap", actorMap);
			SetField(locomotor, "terrainInfos", new[] { new LocomotorInfo.TerrainInfo(100, 100) });

			// Split Layer 0 with an impassable river across U = 19..21 (V = 0..39).
			var groundCosts = GetGroundCellsCost(locomotor);
			for (var v = 0; v < 40; v++)
				for (var u = 19; u <= 21; u++)
					groundCosts[new MPos(u, v)] = PathGraph.MovementCostForUnreachableCell;

			// Build an elevated bridge deck spanning U = 18..22 along V = 18 with portals at U = 18 and U = 22.
			var deckGroundCells = Enumerable.Range(18, 5).Select(u => new MPos(u, 18).ToCPos(map)).ToArray();
			var westPortal = new MPos(18, 18).ToCPos(map);
			var eastPortal = new MPos(22, 18).ToCPos(map);
			var bridgeLayer = new TestElevatedBridgeLayer(deckGroundCells, new[] { westPortal, eastPortal });

			var cmls = new ICustomMovementLayer[CustomMovementLayerType.ElevatedBridge + 1];
			cmls[CustomMovementLayerType.ElevatedBridge] = bridgeLayer;
			actorMap.CustomMovementLayers = cmls;

			// Expand ActorMap.influence, Locomotor.cellsCost, and Locomotor.blockingCache to include Layer 4.
			var size = new Size(40, 40);
			var gridType = MapGridType.RectangularIsometric;
			var nodeType = typeof(ActorMap).GetNestedType("InfluenceNode", BindingFlags.NonPublic);
			var infLayerType = typeof(CellLayer<>).MakeGenericType(nodeType);
			var oldInf = (Array)typeof(ActorMap).GetField("influence", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(actorMap);
			var newInf = Array.CreateInstance(infLayerType, CustomMovementLayerType.ElevatedBridge + 1);
			newInf.SetValue(oldInf.GetValue(0), 0);
			newInf.SetValue(Activator.CreateInstance(infLayerType, gridType, size), CustomMovementLayerType.ElevatedBridge);
			SetField(actorMap, "influence", newInf);

			var bridgeCosts = new CellLayer<short>(map);
			bridgeCosts.Clear(PathGraph.MovementCostForUnreachableCell);
			foreach (var c in deckGroundCells)
				bridgeCosts[c] = 100;
			var allCosts = new CellLayer<short>[CustomMovementLayerType.ElevatedBridge + 1];
			allCosts[0] = groundCosts;
			allCosts[CustomMovementLayerType.ElevatedBridge] = bridgeCosts;
			SetField(locomotor, "cellsCost", allCosts);

			var cacheType = typeof(Locomotor).GetNestedType("CellCache", BindingFlags.NonPublic);
			var cacheLayerType = typeof(CellLayer<>).MakeGenericType(cacheType);
			var oldCache = (Array)typeof(Locomotor).GetField("blockingCache", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(locomotor);
			var newCache = Array.CreateInstance(cacheLayerType, CustomMovementLayerType.ElevatedBridge + 1);
			newCache.SetValue(oldCache.GetValue(0), 0);
			newCache.SetValue(Activator.CreateInstance(cacheLayerType, gridType, size), CustomMovementLayerType.ElevatedBridge);
			SetField(locomotor, "blockingCache", newCache);

			var corridorType = typeof(Ra2PathSearch).Assembly.GetType("OpenRA.Mods.Common.Pathfinder.Ra2FlatGroupCorridor", true);
			var tryCreateForLocomotor = corridorType.GetMethod("TryCreateForLocomotor", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
			var findZoneRoute = corridorType.GetMethod("FindZoneRoute", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			var hasBridgeProp = corridorType.GetProperty("HasBridgeLayer", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			var routeUsesBridgeMethod = corridorType.GetMethod("RouteUsesBridge", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

			var corridor = tryCreateForLocomotor.Invoke(null, new object[] { map, null, world, locomotor, default(BitSet<CrushClass>) });
			Assert.That(corridor, Is.Not.Null);
			Assert.That(hasBridgeProp.GetValue(corridor), Is.True);

			var west = new MPos(8, 18).ToCPos(map);
			var east = new MPos(30, 18).ToCPos(map);
			var midDeck = new CPos(deckGroundCells[2].X, deckGroundCells[2].Y, CustomMovementLayerType.ElevatedBridge);

			var zoneRoute = findZoneRoute.Invoke(corridor, new object[] { west, east, null });
			Assert.That(zoneRoute, Is.Not.Null);
			Assert.That(routeUsesBridgeMethod.Invoke(corridor, new[] { zoneRoute }), Is.True);

			// End-to-end Ra2PathFinder search crosses Layer 0 -> Layer 4 -> Layer 0 strictly through portals.
			var tank = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			var mobile = (Mobile)RuntimeHelpers.GetUninitializedObject(typeof(Mobile));
			var mobileInfo = new MobileInfo();
			SetField(mobileInfo, "locomotor", locomotor);
			typeof(Mobile).GetField("Info").SetValue(mobile, mobileInfo);
			SetField(tank, "World", world);
			SetField(tank, "<Owner>k__BackingField", RuntimeHelpers.GetUninitializedObject(typeof(Player)));
			SetField(tank, "<OccupiesSpace>k__BackingField", mobile);
			SetField(mobile, "<Locomotor>k__BackingField", locomotor);
			SetField(mobile, "self", tank);
			SetField(mobile, "<FromCell>k__BackingField", west);
			SetField(mobile, "<ToCell>k__BackingField", west);

			var finder = CreateRa2PathFinder(tank, groupDrive: true, zoneConstrained: true, originalLimit: true);
			SetField(mobile, "<PathFinder>k__BackingField", finder);

			var crossing = finder.FindPathToTargetCell(tank, new[] { west }, east, BlockedByActor.All);
			Assert.That(crossing, Is.Not.Empty);
			Assert.That(crossing[0], Is.EqualTo(east));
			Assert.That(crossing[^1], Is.EqualTo(west));
			Assert.That(crossing.Any(c => c.Layer == CustomMovementLayerType.ElevatedBridge), Is.True,
				"Route across river must traverse the elevated bridge layer.");
			for (var i = crossing.Count - 1; i > 0; i--)
			{
				var from = crossing[i];
				var to = crossing[i - 1];
				if (from.Layer != to.Layer)
				{
					Assert.That(from.X, Is.EqualTo(to.X));
					Assert.That(from.Y, Is.EqualTo(to.Y));
					var groundPortal = new CPos(from.X, from.Y, 0);
					Assert.That(groundPortal == westPortal || groundPortal == eastPortal, Is.True,
						$"Layer transition at {groundPortal} must occur only at bridge portals.");
				}
			}

			// Starting ON the bridge deck (Layer 4) and routing to east bank (Layer 0) succeeds.
			var fromDeck = finder.FindPathToTargetCell(tank, new[] { midDeck }, east, BlockedByActor.All);
			Assert.That(fromDeck, Is.Not.Empty);
			Assert.That(fromDeck[0], Is.EqualTo(east));
			Assert.That(fromDeck[^1], Is.EqualTo(midDeck));

			// Placing an immovable blocker UNDER the bridge (Layer 0) must NOT block the bridge deck (Layer 4).
			var underSpace = new TestImmovableSpace(deckGroundCells[2]);
			var underActor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			SetField(underActor, "World", world);
			SetField(underActor, "<OccupiesSpace>k__BackingField", underSpace);
			actorMap.AddInfluence(underActor, underSpace);
			Assert.That(findZoneRoute.Invoke(corridor, new object[] { west, east, null }), Is.Not.Null);

			// Destroying the middle bridge deck segment dynamically breaks the route; repairing it restores the route.
			var handler = (Action<CPos, short, short>)typeof(Locomotor)
				.GetField("CellCostChanged", BindingFlags.Instance | BindingFlags.NonPublic)
				.GetValue(locomotor);
			bridgeCosts[deckGroundCells[2]] = PathGraph.MovementCostForUnreachableCell;
			handler?.Invoke(midDeck, 100, PathGraph.MovementCostForUnreachableCell);
			Assert.That(findZoneRoute.Invoke(corridor, new object[] { west, east, null }), Is.Null);

			bridgeCosts[deckGroundCells[2]] = 100;
			handler?.Invoke(midDeck, PathGraph.MovementCostForUnreachableCell, 100);
			Assert.That(findZoneRoute.Invoke(corridor, new object[] { west, east, null }), Is.Not.Null);
		}

		[TestCase(80)]
		[TestCase(50)]
		[TestCase(40)]
		[TestCase(35)]
		[TestCase(30)]
		[TestCase(20)]
		[TestCase(16)]
		public void FullRa2PathFinderAndGroupDriveWorkAtAnyGameSpeed(int timestep)
		{
			var (world, map, actorMap, locomotor) = CreateFlatIsometricFixture(32, 32);
			SetField(world, "Timestep", timestep);

			var source = new MPos(8, 16).ToCPos(map);
			var step = source + new CVec(1, 0);
			var target = new MPos(24, 16).ToCPos(map);

			// Create a ground tank actor wired to this world and locomotor.
			var tank = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			SetField(tank, "World", world);
			var mobile = (Mobile)RuntimeHelpers.GetUninitializedObject(typeof(Mobile));
			var mobileInfo = new MobileInfo();
			SetField(mobileInfo, "Locomotor", "tracked");
			SetField(mobileInfo, "<LocomotorInfo>k__BackingField", locomotor.Info);
			SetField(mobileInfo, "Ra2DriveSpeed", (byte)6);
			SetField(mobileInfo, "Ra2DriveTurnRate", (byte)5);
			SetField(mobile, "Info", mobileInfo);
			SetField(mobile, "<Locomotor>k__BackingField", locomotor);
			SetField(mobile, "<FromCell>k__BackingField", source);
			SetField(mobile, "<ToCell>k__BackingField", source);
			SetField(mobile, "FromSubCell", SubCell.FullCell);
			SetField(mobile, "ToSubCell", SubCell.FullCell);
			SetField(mobile, "speedModifiers", Array.Empty<ISpeedModifier>());
			SetField(tank, "<OccupiesSpace>k__BackingField", mobile);

			var finder = CreateRa2PathFinder(tank, groupDrive: true, zoneConstrained: true, originalLimit: true);
			SetField(mobile, "<PathFinder>k__BackingField", finder);

			// 1. Ra2PathFinder must enable UseGroupDriveTrack and build its corridor at every game speed.
			var useGroupDriveProp = typeof(Ra2PathFinder).GetProperty("UseGroupDriveTrack", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
			Assert.That(useGroupDriveProp.GetValue(finder), Is.True, $"UseGroupDriveTrack must be enabled at Timestep={timestep}.");

			var selectMethod = typeof(Ra2PathFinder).GetMethod("SelectFlatGroupCorridor", BindingFlags.Instance | BindingFlags.NonPublic);
			var corridor = selectMethod.Invoke(finder, new object[] { world, locomotor, BlockedByActor.All, null });
			Assert.That(corridor, Is.Not.Null, $"Corridor must be created at Timestep={timestep}.");

			// 2. Zone-constrained ground pathfinding succeeds cleanly at this game speed.
			var path = finder.FindPathToTargetCell(tank, new[] { source }, target, BlockedByActor.All);
			Assert.That(path, Is.Not.Empty);
			Assert.That(path[0], Is.EqualTo(target));
			Assert.That(path[^1], Is.EqualTo(source));

			// 3. Move.UsesGroundGroupDrive and Move.UsesFlatGroupDrive must be active at every game speed.
			var usesGroundGroupDrive = typeof(Move).GetMethod("UsesGroundGroupDrive", BindingFlags.Static | BindingFlags.NonPublic);
			var usesFlatGroupDrive = typeof(Move).GetMethod("UsesFlatGroupDrive", BindingFlags.Static | BindingFlags.NonPublic);
			Assert.That(usesGroundGroupDrive.Invoke(null, new object[] { world, source, target }), Is.True);
			Assert.That(usesFlatGroupDrive.Invoke(null, new object[] { world, source, step }), Is.True);
		}

		static (PathReachabilityTest.MovementFixture Fixture, Actor Infantry, Actor Tank) CreateInfantryTankFixture(
			CPos infantryCell, CPos tankCell, bool tankMoving = false, bool tankIdle = true)
		{
			var fixture = new PathReachabilityTest.MovementFixture();
			SetField(fixture.World, "SharedRandom", new OpenRA.Support.MersenneTwister(1));
			var traitDictType = typeof(World).Assembly.GetType("OpenRA.TraitDictionary", true);
			SetField(fixture.World, "TraitDict", Activator.CreateInstance(traitDictType));
			SetField(fixture.World.Map.Grid, "SubCellOffsets", new[]
			{
				WVec.Zero,
				new WVec(-256, 128, 0),
				new WVec(0, -128, 0),
				new WVec(256, 128, 0),
			});
			SetField(fixture.World.Map.Grid, "DefaultSubCell", (SubCell)2);
			SetField(fixture.Locomotor.Info, "SharesCell", true);

			var infantry = MovementActor(fixture, infantryCell, infantryCell);
			var infantryMobile = (Mobile)infantry.OccupiesSpace;
			SetField(infantryMobile.Info, "<LocomotorInfo>k__BackingField", fixture.Locomotor.Info);
			SetField(infantryMobile, "FromSubCell", (SubCell)2);
			SetField(infantryMobile, "ToSubCell", (SubCell)2);
			SetField(infantryMobile, "<PathFinder>k__BackingField", new PathFinder(infantry));

			var tank = MovementActor(fixture, tankMoving ? tankCell + new CVec(1, 0) : tankCell, tankCell);
			var tankMobile = (Mobile)tank.OccupiesSpace;
			var tankLocomotorInfo = new LocomotorInfo();
			SetField(tankLocomotorInfo, "Name", "tracked");
			SetField(tankLocomotorInfo, "SharesCell", false);
			SetField(tankMobile.Info, "<LocomotorInfo>k__BackingField", tankLocomotorInfo);
			SetField(tankMobile, "FromSubCell", SubCell.FullCell);
			SetField(tankMobile, "ToSubCell", SubCell.FullCell);
			if (tankMoving)
				SetField(tankMobile, "movementTypes", MovementType.Horizontal);
			if (!tankIdle)
				SetField(tank, "currentActivity", new ProbeMove(tank, tankCell));

			AddOccupant(fixture, tank, tankCell);
			if (tankMoving)
			{
				var cacheType = typeof(Locomotor).GetNestedType("CellCache", BindingFlags.NonPublic);
				var blockingCache = ((Array)typeof(Locomotor).GetField("blockingCache", BindingFlags.Instance | BindingFlags.NonPublic)
					.GetValue(fixture.Locomotor)).GetValue(0);
				var cache = Activator.CreateInstance(cacheType);
				SetField(cache, "CellFlag", CellFlag.HasMovingActor);
				blockingCache.GetType().GetProperty("Item", new[] { typeof(CPos) }).SetValue(blockingCache, cache, new object[] { tankCell });
			}

			return (fixture, infantry, tank);
		}

		static void SetMoveField(Move move, string name, object value)
		{
			typeof(Move).GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).SetValue(move, value);
		}

		[Test]
		public void InfantryPopPathRepathUsesNewCellSubCellAndDoesNotEnterMovingTankCell()
		{
			var source = new CPos(3, 3);
			var blockedTankCell = new CPos(4, 3);
			var detourCell = new CPos(3, 4);

			// Case 1: Repath finds a free detour cell while nextCell is blocked by a tank.
			// PopPath must query GetAvailableSubCell(newCell, ...) instead of nextCell, never returning SubCell.Invalid.
			{
				var (fixture, infantry, _) = CreateInfantryTankFixture(source, blockedTankCell);
				var move = new ProbeMove(infantry, check => check == BlockedByActor.All ? new List<CPos> { detourCell } : new List<CPos>());
				SetMoveField(move, "destination", new CPos(6, 3));
				SetMoveField(move, "path", new List<CPos> { blockedTankCell });
				SetMoveField(move, "hasWaited", true);
				SetMoveField(move, "waitTicksRemaining", 0);

				var step = move.TryStep(infantry);
				Assert.That(step, Is.Not.Null);
				Assert.That(step.Value.Cell, Is.EqualTo(detourCell));
				Assert.That(step.Value.SubCell, Is.Not.EqualTo(SubCell.Invalid),
					"Repathing around a tank must resolve a valid subcell on the new cell, not SubCell.Invalid from the blocked tank cell");
			}

			// Case 2: BlockedByActor.All finds no path and falls back to BlockedByActor.Stationary,
			// whose first step is occupied by a moving tank. Infantry must wait (return null), not enter the tank cell.
			{
				var (fixture, infantry, _) = CreateInfantryTankFixture(source, blockedTankCell);
				var movingTankCell = new CPos(3, 4);
				var movingTank = MovementActor(fixture, new CPos(3, 5), movingTankCell);
				var movingMobile = (Mobile)movingTank.OccupiesSpace;
				SetField(movingMobile, "FromSubCell", SubCell.FullCell);
				SetField(movingMobile, "ToSubCell", SubCell.FullCell);
				SetField(movingMobile, "movementTypes", MovementType.Horizontal);
				AddOccupant(fixture, movingTank, movingTankCell);
				var cacheType = typeof(Locomotor).GetNestedType("CellCache", BindingFlags.NonPublic);
				var blockingCache = ((Array)typeof(Locomotor).GetField("blockingCache", BindingFlags.Instance | BindingFlags.NonPublic)
					.GetValue(fixture.Locomotor)).GetValue(0);
				var cache = Activator.CreateInstance(cacheType);
				SetField(cache, "CellFlag", CellFlag.HasMovingActor);
				blockingCache.GetType().GetProperty("Item", new[] { typeof(CPos) }).SetValue(blockingCache, cache, new object[] { movingTankCell });

				var move = new ProbeMove(infantry, check => check == BlockedByActor.Stationary ? new List<CPos> { movingTankCell } : new List<CPos>());
				SetMoveField(move, "destination", new CPos(6, 3));
				SetMoveField(move, "path", new List<CPos> { blockedTankCell });
				SetMoveField(move, "hasWaited", true);
				SetMoveField(move, "waitTicksRemaining", 0);

				var step = move.TryStep(infantry);
				Assert.That(step, Is.Null, "Infantry must not step into a cell occupied by a moving tank during Stationary repath fallback");
			}
		}

		[Test]
		public void InfantryIsBlockingBackupDoesNotEnterAdjacentIdleTankCell()
		{
			var source = new CPos(3, 3);
			var blockedTankCell = new CPos(4, 3);
			var idleTankCell = new CPos(2, 3);

			var (fixture, infantry, _) = CreateInfantryTankFixture(source, blockedTankCell, tankMoving: false, tankIdle: false);
			var infantryMobile = (Mobile)infantry.OccupiesSpace;
			SetField(infantryMobile, "<IsBlocking>k__BackingField", true);

			// Block all other adjacent cells as impassable except idleTankCell, which holds an idle tank.
			foreach (var d in CVec.Directions)
			{
				var c = source + d;
				if (c == blockedTankCell || c == idleTankCell)
					continue;
				fixture.Costs[c] = PathGraph.MovementCostForUnreachableCell;
			}

			var idleTank = MovementActor(fixture, idleTankCell, idleTankCell);
			var idleTankMobile = (Mobile)idleTank.OccupiesSpace;
			SetField(idleTankMobile, "FromSubCell", SubCell.FullCell);
			SetField(idleTankMobile, "ToSubCell", SubCell.FullCell);

			// Wire idleTankMobile into World.TraitDict so Mobile.IsMovable resolves TraitOrDefault<Mobile>().
			var traitDictType = typeof(World).Assembly.GetType("OpenRA.TraitDictionary", true);
			var traitDict = Activator.CreateInstance(traitDictType);
			traitDictType.GetMethod("AddTrait", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
				.Invoke(traitDict, new object[] { idleTank, idleTankMobile });
			SetField(fixture.World, "TraitDict", traitDict);
			AddOccupant(fixture, idleTank, idleTankCell);

			// Sanity check: GetAdjacentCell actually proposes idleTankCell via notStupidCells
			Assert.That(infantryMobile.GetAdjacentCell(blockedTankCell), Is.EqualTo(idleTankCell));

			var move = new ProbeMove(infantry, _ => new List<CPos>());
			SetMoveField(move, "destination", new CPos(6, 3));
			SetMoveField(move, "path", new List<CPos> { blockedTankCell });
			SetMoveField(move, "hasWaited", true);
			SetMoveField(move, "waitTicksRemaining", 0);

			var step = move.TryStep(infantry);
			Assert.That(step, Is.Null, "Infantry backing up when IsBlocking must never enter an adjacent idle tank's cell");
		}

		[Test]
		public void MixedVehicleTypesClassifyAsMovingBlockNotTemp()
		{
			// Classic RA2 cell entry check for mixed allied vehicle groups:
			// an allied vehicle of a DIFFERENT unit type that is waiting/turning with an active Move returns MovingBlock, not Temp.
			var (world, map, actorMap, locomotor) = CreateFlatIsometricFixture(16, 16);
			var owner = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
			var source = new MPos(5, 8).ToCPos(map);
			var ahead = source + new CVec(1, 0);

			Actor MakeVehicle(string typeName, CPos cell, int facingAngle)
			{
				var actor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
				var info = (ActorInfo)RuntimeHelpers.GetUninitializedObject(typeof(ActorInfo));
				SetField(info, "Name", typeName);
				SetField(actor, "World", world);
				SetField(actor, "Info", info);
				SetField(actor, "<Owner>k__BackingField", owner);

				var mobile = (Mobile)RuntimeHelpers.GetUninitializedObject(typeof(Mobile));
				var mobileInfo = new MobileInfo();
				SetField(mobileInfo, "Locomotor", "tracked");
				SetField(mobileInfo, "<LocomotorInfo>k__BackingField", locomotor.Info);
				SetField(mobileInfo, "Ra2DriveSpeed", (byte)(typeName == "htnk" ? 6 : 4));
				SetField(mobileInfo, "Ra2DriveTurnRate", (byte)5);
				SetField(mobile, "Info", mobileInfo);
				SetField(mobile, "<Locomotor>k__BackingField", locomotor);
				SetField(mobile, "<FromCell>k__BackingField", cell);
				SetField(mobile, "<ToCell>k__BackingField", cell);
				SetField(mobile, "FromSubCell", SubCell.FullCell);
				SetField(mobile, "ToSubCell", SubCell.FullCell);
				SetField(mobile, "orientation", WRot.FromYaw(new WAngle(facingAngle)));
				SetField(actor, "<OccupiesSpace>k__BackingField", mobile);
				return actor;
			}

			var htnk = MakeVehicle("htnk", source, 640);
			var smcv = MakeVehicle("smcv", ahead, 640);
			var finder = CreateRa2PathFinder(htnk, groupDrive: true, zoneConstrained: true, originalLimit: true);
			SetField((Mobile)htnk.OccupiesSpace, "<PathFinder>k__BackingField", finder);
			SetField((Mobile)smcv.OccupiesSpace, "<PathFinder>k__BackingField", finder);

			// Give SMCV a waiting Move activity (not yet moving between cells).
			var smcvMove = new Move(smcv, ahead + new CVec(4, 0), WDist.FromCells(8), ra2GroupDrive: true);
			SetField(smcv, "currentActivity", smcvMove);
			actorMap.AddInfluence(smcv, (Mobile)smcv.OccupiesSpace);

			var groupDriveOccupants = typeof(Ra2PathFinder).GetMethod("GroupDriveOccupants", BindingFlags.Static | BindingFlags.NonPublic);
			var entry = (Ra2CellEntry?)groupDriveOccupants.Invoke(null, new object[] { htnk, ahead, null });
			Assert.That(entry, Is.EqualTo(Ra2CellEntry.MovingBlock));
		}

		[Test]
		public void GroupDriveUsesNativeMovementTickDelayAt40ms()
		{
			// RA2 1.006 and ra2-allied-drive-state.json:
			// GroupDrive advances per movement tick, so BlockageDelay stays 60 ticks even at Timestep=40ms.
			var (world, map, actorMap, locomotor) = CreateFlatIsometricFixture(32, 32);
			var traitDictType = typeof(World).GetField("TraitDict", BindingFlags.Instance | BindingFlags.NonPublic).FieldType;
			SetField(world, "TraitDict", Activator.CreateInstance(traitDictType, true));
			SetField(world, "Timestep", 40);
			SetField(locomotor, "terrainInfos", new[] { new LocomotorInfo.TerrainInfo(100, 100) });
			var owner = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
			var source = new MPos(10, 14).ToCPos(map);
			var blocked = source + new CVec(1, 0);
			var target = source + new CVec(4, 0);

			Actor MakeTank(CPos cell)
			{
				var actor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
				var info = (ActorInfo)RuntimeHelpers.GetUninitializedObject(typeof(ActorInfo));
				SetField(info, "Name", "htnk");
				SetField(actor, "World", world);
				SetField(actor, "Info", info);
				SetField(actor, "<Owner>k__BackingField", owner);
				var mobile = (Mobile)RuntimeHelpers.GetUninitializedObject(typeof(Mobile));
				var mobileInfo = new MobileInfo();
				SetField(mobileInfo, "Locomotor", "tracked");
				SetField(mobileInfo, "<LocomotorInfo>k__BackingField", locomotor.Info);
				SetField(mobileInfo, "Ra2DriveSpeed", (byte)6);
				SetField(mobileInfo, "Ra2DriveTurnRate", (byte)5);
				SetField(mobile, "Info", mobileInfo);
				SetField(mobile, "<Locomotor>k__BackingField", locomotor);
				SetField(mobile, "<FromCell>k__BackingField", cell);
				SetField(mobile, "<ToCell>k__BackingField", cell);
				SetField(mobile, "FromSubCell", SubCell.FullCell);
				SetField(mobile, "ToSubCell", SubCell.FullCell);
				SetField(mobile, "orientation", WRot.FromYaw(new WAngle(640)));
				SetField(mobile, "speedModifiers", Array.Empty<ISpeedModifier>());
				SetField(actor, "<OccupiesSpace>k__BackingField", mobile);
				return actor;
			}

			var follower = MakeTank(source);
			var leader = MakeTank(blocked);
			var finder = CreateRa2PathFinder(follower, groupDrive: true, zoneConstrained: true, originalLimit: true);
			SetField((Mobile)follower.OccupiesSpace, "<PathFinder>k__BackingField", finder);
			SetField((Mobile)leader.OccupiesSpace, "<PathFinder>k__BackingField", finder);
			SetField(leader, "currentActivity", new Move(leader, target, WDist.FromCells(8), ra2GroupDrive: true));
			actorMap.AddInfluence(leader, (Mobile)leader.OccupiesSpace);
			BlockLocomotorCell(locomotor, blocked, true);

			var move = new Move(follower, target, WDist.FromCells(8), ra2GroupDrive: true);
			SetField(follower, "currentActivity", move);
			SetMoveField(move, "path", new List<CPos> { target, source + new CVec(3, 0), source + new CVec(2, 0), blocked });
			SetMoveField(move, "ra2LastPathTick", 100);
			SetMoveField(move, "ra2ReservationStartTick", 100);

			var usesGroupDriveProp = typeof(Move).GetProperty("UsesGroupDriveTrack", BindingFlags.Instance | BindingFlags.NonPublic);
			Assert.That((bool)usesGroupDriveProp.GetValue(move), Is.True);

			var retry = typeof(Move).GetMethod("RetryRa2Reservation", BindingFlags.Instance | BindingFlags.NonPublic);
			var storedPathProp = typeof(Move).GetProperty("StoredPath", BindingFlags.Instance | BindingFlags.NonPublic);
			CPos NextCell() => ((IReadOnlyList<CPos>)storedPathProp.GetValue(move))[^1];

			// At tick 130 (30 ticks elapsed > ToTicks(60, 40) = 24, but < native 60 ticks), must NOT detour around blocked!
			SetField(world, "<WorldTick>k__BackingField", 130);
			retry.Invoke(move, new object[] { follower, finder, blocked });
			Assert.That(NextCell(), Is.EqualTo(blocked));

			// At tick 160 (60 ticks elapsed == native BlockageDelayFrames), must detour!
			SetField(world, "<WorldTick>k__BackingField", 160);
			retry.Invoke(move, new object[] { follower, finder, blocked });
			Assert.That(NextCell(), Is.Not.EqualTo(blocked));
		}

		[Test]
		public void AccelerationHoldSpeedPreservesMomentumAcrossMovingBlockWait()
		{
			var info = new AccelerationModifierInfo();
			FieldLoader.LoadField(info, "Accel", "0.03");
			FieldLoader.LoadField(info, "Decel", "0.02");
			FieldLoader.LoadField(info, "MinimumStartingSpeed", "0.03");
			FieldLoader.LoadField(info, "ReferenceDriveSpeed", "4");
			var acc = new AccelerationModifier(info);

			var advance = typeof(AccelerationModifier).GetMethod("Advance", BindingFlags.Instance | BindingFlags.NonPublic);
			var hold = typeof(AccelerationModifier).GetMethod("HoldSpeed", BindingFlags.Instance | BindingFlags.NonPublic);
			var speedField = typeof(AccelerationModifier).GetField("speed", BindingFlags.Instance | BindingFlags.NonPublic);

			for (var i = 0; i < 10; i++)
				advance.Invoke(acc, new object[] { 16, 100, false });

			var speedBeforeWait = (double)speedField.GetValue(acc);
			Assert.That(speedBeforeWait, Is.GreaterThan(0.2));

			hold.Invoke(acc, null);
			((ITick)acc).Tick(null);
			Assert.That((double)speedField.GetValue(acc), Is.EqualTo(speedBeforeWait));
		}

		[TestCase("naval", false, true)]
		[TestCase("naval_small", false, true)]
		[TestCase("lcraft", false, true)]
		[TestCase("lcraft_heavy", false, true)]
		[TestCase("wheeled", false, true)]
		[TestCase("tracked", false, true)]
		[TestCase("heavytracked", false, true)]
		[TestCase("foot", true, false)]
		[TestCase("naval", true, false)]
		public void NavalAndAmphibiousLocomotorsUseRa2PathFinder(string name, bool sharesCell, bool expected)
		{
			// RA2 1.006 ShipLocomotionClass and HoverLocomotionClass:
			// naval and amphibious locomotors share RA2's native Path_Find and zone corridor.
			var info = new LocomotorInfo();
			SetField(info, "Name", name);
			SetField(info, "SharesCell", sharesCell);
			var usesGround = typeof(Ra2PathFinder).GetMethod("UsesGroundLocomotor", BindingFlags.Static | BindingFlags.NonPublic);
			Assert.That((bool)usesGround.Invoke(null, new object[] { info }), Is.EqualTo(expected));
		}

		[Test]
		public void FindClassicNearbyCellReturnsNullWhenSeedIsOutsideMapBounds()
		{
			var (world, map, _, locomotor) = CreateFlatIsometricFixture(32, 32);
			var traitDictType = typeof(World).GetField("TraitDict", BindingFlags.Instance | BindingFlags.NonPublic).FieldType;
			SetField(world, "TraitDict", Activator.CreateInstance(traitDictType, true));
			SetField(locomotor, "terrainInfos", new[] { new LocomotorInfo.TerrainInfo(100, 100) });

			var source = new MPos(10, 14).ToCPos(map);
			var actor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			var actorInfo = (ActorInfo)RuntimeHelpers.GetUninitializedObject(typeof(ActorInfo));
			SetField(actorInfo, "Name", "htnk");
			SetField(actor, "World", world);
			SetField(actor, "Info", actorInfo);

			var mobile = (Mobile)RuntimeHelpers.GetUninitializedObject(typeof(Mobile));
			var mobileInfo = new MobileInfo();
			SetField(mobileInfo, "Locomotor", "tracked");
			SetField(mobileInfo, "<LocomotorInfo>k__BackingField", locomotor.Info);
			SetField(mobile, "Info", mobileInfo);
			SetField(mobile, "<Locomotor>k__BackingField", locomotor);
			SetField(mobile, "<FromCell>k__BackingField", source);
			SetField(mobile, "<ToCell>k__BackingField", source);
			SetField(mobile, "FromSubCell", SubCell.FullCell);
			SetField(mobile, "ToSubCell", SubCell.FullCell);
			SetField(actor, "<OccupiesSpace>k__BackingField", mobile);

			// Seed right outside the map border (e.g. an aircraft flying off-map) so ring offsets enter playable cells.
			var offMapSeed = new MPos(0, 0).ToCPos(map) - new CVec(1, 0);
			Assert.That(map.Height.Contains(offMapSeed), Is.False);

			var findNearby = typeof(Move).GetMethod("FindClassicNearbyCell", BindingFlags.Static | BindingFlags.NonPublic);
			Assert.That(findNearby, Is.Not.Null);
			var result = (CPos?)findNearby.Invoke(null, new object[] { actor, mobile, offMapSeed });
			Assert.That(result, Is.Null);
		}
	}
}
