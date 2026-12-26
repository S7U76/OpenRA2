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
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Activities;
using OpenRA.GameRules;
using OpenRA.Graphics;
using OpenRA.Mods.Cnc.Traits;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Traits.Render;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Test
{
	[TestFixture]
	public sealed class Ra2OptimizationLifecycleTest
	{
		const BindingFlags InstanceFields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

		static T Empty<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

		static void SetField(object obj, string name, object value)
		{
			var type = obj.GetType();
			while (type != null)
			{
				var field = type.GetField(name, InstanceFields);
				if (field != null)
				{
					field.SetValue(obj, value);
					return;
				}

				type = type.BaseType;
			}

			throw new MissingFieldException(obj.GetType().FullName, name);
		}

		static object GetField(object obj, string name)
		{
			var type = obj.GetType();
			while (type != null)
			{
				var field = type.GetField(name, InstanceFields);
				if (field != null)
					return field.GetValue(obj);

				type = type.BaseType;
			}

			throw new MissingFieldException(obj.GetType().FullName, name);
		}

		static World CreateMinimalWorld()
		{
			var world = Empty<World>();
			SetField(world, "activeTicks", new List<(Actor Actor, IActiveTick Trait)>());
			SetField(world, "activeTickState", new Dictionary<IActiveTick, bool>());
			return world;
		}

		[Test]
		public void Ra2TemporalTargetDisposingBeforeEngageDoesNotThrow()
		{
			var world = CreateMinimalWorld();
			var actor = Empty<Actor>();
			SetField(actor, "World", world);

			var target = new Ra2TemporalTarget(new Ra2TemporalTargetInfo());

			Assert.DoesNotThrow(() => ((INotifyActorDisposing)target).Disposing(actor));
			Assert.That(target.IsWarpingOut, Is.False);
		}

		[Test]
		public void Ra2TemporalTargetDisposingWhileWarpingUnregistersActiveTick()
		{
			var world = CreateMinimalWorld();
			var actor = Empty<Actor>();
			SetField(actor, "World", world);

			var target = new Ra2TemporalTarget(new Ra2TemporalTargetInfo());
			SetField(target, "isWarping", true);
			world.AddActiveTick(actor, target);

			Assert.DoesNotThrow(() => ((INotifyActorDisposing)target).Disposing(actor));
			Assert.That(target.IsWarpingOut, Is.False);

			var activeTickState = (Dictionary<IActiveTick, bool>)GetField(world, "activeTickState");
			Assert.That(activeTickState[target], Is.False);
		}

		[Test]
		public void RenderSpritesTickHandlesSelfRemovalDuringIteration()
		{
			var world = CreateMinimalWorld();
			var actor = Empty<Actor>();
			SetField(actor, "World", world);

			var rs = Empty<RenderSprites>();
			SetField(rs, "Info", new RenderSpritesInfo());
			SetField(rs, "self", actor);
			SetField(rs, "anims", Activator.CreateInstance(GetField(rs, "anims")?.GetType()
				?? typeof(RenderSprites).GetField("anims", InstanceFields).FieldType));

			var secondTickCount = 0;

			var firstAnim = Empty<Animation>();
			AnimationWithOffset firstWithOffset = null;
			firstWithOffset = new AnimationWithOffset(firstAnim, null, null);
			SetField(firstAnim, "tickAlways", true);
			SetField(firstAnim, "tickFunc", (Action)(() => rs.Remove(firstWithOffset)));

			var secondAnim = Empty<Animation>();
			var secondWithOffset = new AnimationWithOffset(secondAnim, null, null);
			SetField(secondAnim, "tickAlways", true);
			SetField(secondAnim, "tickFunc", (Action)(() => secondTickCount++));

			rs.Add(firstWithOffset, "effect", false);
			rs.Add(secondWithOffset, "effect", false);

			// Prime cached state on both wrappers via a no-op tick? Instead mark initialized and non-updated by
			// ensuring ScreenMap is not null if updated == true; provide minimal ScreenMap or keep updated false.
			var animsList = (System.Collections.IList)GetField(rs, "anims");
			foreach (var wrapper in animsList)
			{
				SetField(wrapper, "initialized", true);
				SetField(wrapper, "cachedVisible", true);
			}

			Assert.DoesNotThrow(() => ((IActiveTick)rs).ActiveTick(actor));
			Assert.That(secondTickCount, Is.EqualTo(1));
			Assert.That(animsList.Count, Is.EqualTo(1));
		}

		[Test]
		public void ArmamentKeepsActiveTickUntilReloadingConditionIsRevoked()
		{
			var world = CreateMinimalWorld();
			var actor = Empty<Actor>();
			SetField(actor, "World", world);

			var info = new ArmamentInfo();
			SetField(info, "ReloadingCondition", "attack-cooldown");
			var weapon = Empty<WeaponInfo>();
			SetField(weapon, "ReloadDelay", 2);
			SetField(info, "<WeaponInfo>k__BackingField", weapon);

			var arm = Empty<Armament>();
			SetField(arm, "Info", info);
			SetField(arm, "Weapon", weapon);
			SetField(arm, "<FireDelay>k__BackingField", 0);
			SetField(arm, "ticksSinceLastShot", 2);
			SetField(arm, "conditionToken", 42);

			var needsActiveTick = typeof(Armament).GetMethod("NeedsActiveTick", InstanceFields);
			Assert.That((bool)needsActiveTick.Invoke(arm, null), Is.True);

			// Once disabled (e.g. elite promotion replacing primary weapon), must stop spinning in activeTicks.
			SetField(arm, "<IsTraitDisabled>k__BackingField", true);
			SetField(arm, "<FireDelay>k__BackingField", 10);
			Assert.That((bool)needsActiveTick.Invoke(arm, null), Is.False);
		}

		[Test]
		public void ChronoshiftableDoesNotNeedActiveTickWhenReturnToOriginDisabled()
		{
			var info = new ChronoshiftableInfo();
			SetField(info, "ReturnToOrigin", false);

			var chrono = Empty<Chronoshiftable>();
			SetField(chrono, "Info", info);
			chrono.ReturnTicks = 100;

			var needsActiveTick = typeof(Chronoshiftable).GetProperty("NeedsActiveTick", InstanceFields);
			Assert.That((bool)needsActiveTick.GetValue(chrono), Is.False);

			SetField(info, "ReturnToOrigin", true);
			Assert.That((bool)needsActiveTick.GetValue(chrono), Is.True);
		}

		sealed class EmptyOccupySpace : IOccupySpace
		{
			public WPos CenterPosition => WPos.Zero;
			public CPos TopLeft => CPos.Zero;
			public (CPos, SubCell)[] OccupiedCells() => Array.Empty<(CPos, SubCell)>();
		}

		[Test]
		public void AffectsShroudRefreshRangeOrDisabledUpdatesCachedRangeAfterDisabledFlag()
		{
			var world = CreateMinimalWorld();
			world.Players = Array.Empty<Player>();
			var actor = Empty<Actor>();
			SetField(actor, "World", world);
			SetField(actor, "<IsInWorld>k__BackingField", true);
			SetField(actor, "<OccupiesSpace>k__BackingField", new EmptyOccupySpace());

			var info = new RevealsShroudInfo();
			SetField(info, "Range", WDist.FromCells(6));
			var trait = new RevealsShroud(info);
			SetField(trait, "cachedRange", WDist.FromCells(6));
			SetField(trait, "<CachedTraitDisabled>k__BackingField", false);
			SetField(trait, "<IsTraitDisabled>k__BackingField", true);

			var refresh = typeof(AffectsShroud).GetMethod("RefreshRangeOrDisabled", InstanceFields);
			refresh.Invoke(trait, new object[] { actor });

			Assert.That((WDist)GetField(trait, "cachedRange"), Is.EqualTo(WDist.Zero));
			Assert.That((bool)GetField(trait, "<CachedTraitDisabled>k__BackingField"), Is.True);

			SetField(trait, "<IsTraitDisabled>k__BackingField", false);
			refresh.Invoke(trait, new object[] { actor });

			Assert.That((WDist)GetField(trait, "cachedRange"), Is.EqualTo(WDist.FromCells(6)));
			Assert.That((bool)GetField(trait, "<CachedTraitDisabled>k__BackingField"), Is.False);
		}

		[Test]
		public void ActorMapActorsInBoxHandlesNullBinsWithoutThrowing()
		{
			var actorMap = Empty<ActorMap>();
			Assert.DoesNotThrow(() =>
			{
				foreach (var _ in actorMap.ActorsInBox(WPos.Zero, WPos.Zero, ulong.MaxValue))
					Assert.Fail("Expected empty sequence when bins is null.");
			});

			var actorVisitor = new CountingActorVisitor();
			var aircraftVisitor = new CountingAircraftVisitor();
			Assert.DoesNotThrow(() => actorMap.VisitActorsInBox(WPos.Zero, WPos.Zero, ulong.MaxValue, ref actorVisitor));
			Assert.DoesNotThrow(() => actorMap.VisitActorsInCircle(WPos.Zero, WDist.FromCells(4), ref actorVisitor));
			Assert.DoesNotThrow(() => actorMap.VisitAircraftInCircle(WPos.Zero, WDist.FromCells(4), ref aircraftVisitor));
			Assert.That(actorVisitor.Count, Is.EqualTo(0));
			Assert.That(aircraftVisitor.Count, Is.EqualTo(0));
		}

		struct CountingActorVisitor : ActorMap.IActorVisitor
		{
			public int Count;
			public void Visit(Actor actor) { Count++; }
		}

		struct CountingAircraftVisitor : ActorMap.IAircraftVisitor
		{
			public int Count;
			public void Visit(Actor actor, Aircraft aircraft) { Count++; }
		}

		sealed class FixedOccupySpace : IOccupySpace
		{
			public FixedOccupySpace(WPos pos) { CenterPosition = pos; }
			public WPos CenterPosition { get; }
			public CPos TopLeft => CPos.Zero;
			public (CPos, SubCell)[] OccupiedCells() => Array.Empty<(CPos, SubCell)>();
		}

		sealed class MultiTargetablePositions : ITargetablePositions
		{
			readonly WPos[] positions;
			public MultiTargetablePositions(params WPos[] positions) { this.positions = positions; }
			IEnumerable<WPos> ITargetablePositions.TargetablePositions(Actor self) => positions;
		}

		[Test]
		public void TargetFastRangeAndClosestPositionMatchSimpleAndMultiPositionTargets()
		{
			var posA = new WPos(1024, 0, 0);
			var posB = new WPos(4096, 0, 0);

			var terrainTarget = Target.FromPos(posA);
			Assert.That(terrainTarget.HasSimpleCenterPosition, Is.True);
			Assert.That(terrainTarget.IsInRange(WPos.Zero, new WDist(1024)), Is.True);
			Assert.That(terrainTarget.IsInRange(WPos.Zero, new WDist(512)), Is.False);
			Assert.That(terrainTarget.PositionClosestTo(posB), Is.EqualTo(posA));
			Assert.That(Target.FromTargetPositions(terrainTarget).CenterPosition, Is.EqualTo(posA));

			var multiActor = Empty<Actor>();
			SetField(multiActor, "<IsInWorld>k__BackingField", true);
			SetField(multiActor, "<OccupiesSpace>k__BackingField", new FixedOccupySpace(posB));
			var multiPositions = new ITargetablePositions[] { new MultiTargetablePositions(posA, posB) };
			SetField(multiActor, "<TargetablePositionsArray>k__BackingField", multiPositions);
			SetField(multiActor, "<EnabledTargetablePositions>k__BackingField", multiPositions);
			SetField(multiActor, "enabledTargetableWorldPositions", new[] { posA, posB });

			var actorTarget = Target.FromActor(multiActor);
			Assert.That(actorTarget.HasSimpleCenterPosition, Is.False);
			Assert.That(actorTarget.IsInRange(WPos.Zero, new WDist(1024)), Is.True);
			Assert.That(actorTarget.IsInRange(WPos.Zero, new WDist(512)), Is.False);
			Assert.That(actorTarget.PositionClosestTo(WPos.Zero), Is.EqualTo(posA));
			Assert.That(actorTarget.PositionClosestTo(new WPos(5000, 0, 0)), Is.EqualTo(posB));

			var snapshot = Target.FromTargetPositions(actorTarget);
			Assert.That(snapshot.Type, Is.EqualTo(TargetType.Terrain));
			Assert.That(snapshot.IsInRange(WPos.Zero, new WDist(1024)), Is.True);
			Assert.That(snapshot.PositionClosestTo(WPos.Zero), Is.EqualTo(posA));
		}

		sealed class DummyActorTargetActivity : Activity
		{
			readonly Target target;
			public DummyActorTargetActivity(in Target target) { this.target = target; }
			public override IEnumerable<Target> GetTargets(Actor self) { yield return target; }
		}

		[Test]
		public void ActivityTargetsActorMatchesMoveAndAttackMoveChildren()
		{
			var self = Empty<Actor>();
			var enemy = Empty<Actor>();
			SetField(enemy, "<IsInWorld>k__BackingField", true);
			var other = Empty<Actor>();
			SetField(other, "<IsInWorld>k__BackingField", true);

			var move = Empty<Move>();
			Assert.That(move.TargetsActor(self, enemy), Is.False);

			var attackMoveWithMove = Empty<AttackMoveActivity>();
			SetField(attackMoveWithMove, "childActivity", move);
			Assert.That(attackMoveWithMove.TargetsActor(self, enemy), Is.False);

			var targetingChild = new DummyActorTargetActivity(Target.FromActor(enemy));
			var attackMoveWithTarget = Empty<AttackMoveActivity>();
			SetField(attackMoveWithTarget, "childActivity", targetingChild);
			Assert.That(attackMoveWithTarget.TargetsActor(self, enemy), Is.True);
			Assert.That(attackMoveWithTarget.TargetsActor(self, other), Is.False);
		}

		[Test]
		public void DemolishableActiveTickRegistersOnDemolishAndUnregistersWhenDisabledOrEmpty()
		{
			var world = CreateMinimalWorld();
			var actor = Empty<Actor>();
			SetField(actor, "World", world);

			var demolishable = new Demolishable(new DemolishableInfo());
			SetField(demolishable, "damageModifiers", Array.Empty<IDamageModifier>());
			var activeTickState = (Dictionary<IActiveTick, bool>)GetField(world, "activeTickState");

			Assert.That(activeTickState.ContainsKey(demolishable), Is.False);

			((IDemolishable)demolishable).Demolish(actor, actor, 5, default(BitSet<DamageType>));
			Assert.That(activeTickState[demolishable], Is.True);

			var traitDisabled = typeof(Demolishable).GetMethod("TraitDisabled", InstanceFields);
			var traitEnabled = typeof(Demolishable).GetMethod("TraitEnabled", InstanceFields);
			SetField(demolishable, "<IsTraitDisabled>k__BackingField", true);
			traitDisabled.Invoke(demolishable, new object[] { actor });
			Assert.That(activeTickState[demolishable], Is.False);

			SetField(demolishable, "<IsTraitDisabled>k__BackingField", false);
			traitEnabled.Invoke(demolishable, new object[] { actor });
			Assert.That(activeTickState[demolishable], Is.True);
		}

		[Test]
		public void RepairableBuildingActiveTickRegistersOnlyWhileActive()
		{
			var world = CreateMinimalWorld();
			var actor = Empty<Actor>();
			SetField(actor, "World", world);

			var info = new RepairableBuildingInfo();
			SetField(info, "CancelWhenDisabled", true);
			var rb = Empty<RepairableBuilding>();
			SetField(rb, "Info", info);
			SetField(rb, "Repairers", new List<Player>());
			SetField(rb, "repairTokens", new Stack<int>());
			SetField(rb, "isNotActiveAlly", (Predicate<Player>)(_ => false));

			var activeTickState = (Dictionary<IActiveTick, bool>)GetField(world, "activeTickState");
			var needsActiveTick = typeof(RepairableBuilding).GetProperty("NeedsActiveTick", InstanceFields);

			Assert.That((bool)needsActiveTick.GetValue(rb), Is.False);

			// ActiveTick with zero repairers and zero remainingTicks must unregister itself cleanly.
			world.AddActiveTick(actor, rb);
			((IActiveTick)rb).ActiveTick(actor);
			Assert.That(activeTickState[rb], Is.False);

			// Disabling while RepairActive with CancelWhenDisabled clears Repairers and unregisters.
			rb.Repairers.Add(Empty<Player>());
			SetField(rb, "<RepairActive>k__BackingField", true);
			Assert.That((bool)needsActiveTick.GetValue(rb), Is.True);
			world.AddActiveTick(actor, rb);
			SetField(rb, "<IsTraitDisabled>k__BackingField", true);
			typeof(RepairableBuilding).GetMethod("TraitDisabled", InstanceFields).Invoke(rb, new object[] { actor });
			Assert.That(rb.Repairers.Count, Is.EqualTo(0));
			Assert.That(activeTickState[rb], Is.False);
		}

		sealed class TrackPointCollector : OpenRA.Mods.Common.Pathfinder.Ra2GroupDriveTrack.IPointVisitor
		{
			public readonly List<(CVec Point, int Ordinal, WAngle Facing)> Points = new();
			public void Visit(CVec point, int ordinal, WAngle facing) => Points.Add((point, ordinal, facing));
		}

		[Test]
		public void Ra2GroupDriveTrackVisitorMatchesActionAdvanceAndDirectionIndex()
		{
			CVec[] dirs =
			{
				new(0, -1), new(1, -1), new(1, 0), new(1, 1),
				new(0, 1), new(-1, 1), new(-1, 0), new(-1, -1)
			};

			foreach (var incoming in dirs)
			{
				foreach (var outgoing in dirs)
				{
					var trackA = new OpenRA.Mods.Common.Pathfinder.Ra2GroupDriveTrack(incoming, outgoing, 3);
					var trackB = new OpenRA.Mods.Common.Pathfinder.Ra2GroupDriveTrack(incoming, outgoing, 3);
					Assert.That(trackA.ReleaseOrdinal, Is.EqualTo(trackB.ReleaseOrdinal));

					var actionPoints = new List<(CVec, int, WAngle)>();
					var visitor = new TrackPointCollector();
					for (var step = 0; step < 30; step++)
					{
						var doneA = trackA.Advance(19, (p, o, f) => actionPoints.Add((p, o, f)));
						var doneB = trackB.Advance(19, visitor);
						Assert.That(doneB, Is.EqualTo(doneA));
						Assert.That(trackB.Balance, Is.EqualTo(trackA.Balance));
						Assert.That(trackB.Position, Is.EqualTo(trackA.Position));
						if (doneA)
							break;
					}

					Assert.That(visitor.Points, Is.EqualTo(actionPoints));
				}
			}
		}

		struct AirEntryCollector : RocketeerAirTracker.IAirEntryVisitor
		{
			public List<Actor> Actors;
			public void Visit(in RocketeerAirTracker.AirEntry entry) => Actors.Add(entry.Actor);
		}

		[Test]
		public void RocketeerAirTrackerBucketsEntriesMatchQueryOrder()
		{
			var buckets = new RocketeerAirTracker.Buckets(100, 100);
			var a1 = Empty<Actor>();
			SetField(a1, "ActorID", 1u);
			var a2 = Empty<Actor>();
			SetField(a2, "ActorID", 2u);
			var a3 = Empty<Actor>();
			SetField(a3, "ActorID", 3u);
			buckets.Update(a1, new CPos(10, 10));
			buckets.Update(a2, new CPos(12, 10));
			buckets.Update(a3, new CPos(25, 10));
			buckets.Update(a2, new CPos(25, 12));

			var expected = new List<Actor>(buckets.Query(new CPos(15, 10), 15));
			var collector = new AirEntryCollector { Actors = new List<Actor>() };
			buckets.VisitEntries(new CPos(15, 10), 15, ref collector);
			Assert.That(collector.Actors, Is.EqualTo(expected));

			buckets.Remove(a2);
			var expectedAfter = new List<Actor>(buckets.Query(new CPos(15, 10), 15));
			collector.Actors.Clear();
			buckets.VisitEntries(new CPos(15, 10), 15, ref collector);
			Assert.That(collector.Actors, Is.EqualTo(expectedAfter));
			Assert.That(collector.Actors, Does.Not.Contain(a2));
		}

		[Test]
		public void ActorMapMobileInfluencePoolingPreservesExactOccupancy()
		{
			var map = Empty<Map>();
			SetField(map, "<MapSize>k__BackingField", new int2(16, 16));
			SetField(map, "Grid", new MapGrid(new MiniYaml(string.Empty)));
			var actorMap = Empty<ActorMap>();
			SetField(actorMap, "map", map);
			var layerType = typeof(ActorMap).GetField("influence", InstanceFields).FieldType;
			var nodeType = layerType.GetElementType().GetGenericArguments()[0];
			var layerInstance = Activator.CreateInstance(typeof(CellLayer<>).MakeGenericType(nodeType), map);
			var arr = Array.CreateInstance(typeof(CellLayer<>).MakeGenericType(nodeType), 1);
			arr.SetValue(layerInstance, 0);
			SetField(actorMap, "influence", arr);
			var ctiField = typeof(ActorMap).GetField("cellTriggerInfluence", InstanceFields);
			SetField(actorMap, "cellTriggerInfluence", Activator.CreateInstance(ctiField.FieldType));

			Actor MakeMobileActor(uint id, CPos from, CPos to, CPos? middle = null)
			{
				var a = Empty<Actor>();
				SetField(a, "ActorID", id);
				var m = Empty<Mobile>();
				var mi = new MobileInfo();
				SetField(mi, "<LocomotorInfo>k__BackingField", new LocomotorInfo());
				SetField(m, "Info", mi);
				SetField(m, "<FromCell>k__BackingField", from);
				SetField(m, "<ToCell>k__BackingField", to);
				SetField(m, "FromSubCell", SubCell.FullCell);
				SetField(m, "ToSubCell", SubCell.FullCell);
				if (middle.HasValue)
				{
					SetField(m, "groupDriveHasMiddle", true);
					SetField(m, "groupDriveMiddle", middle.Value);
				}

				SetField(a, "<OccupiesSpace>k__BackingField", m);
				return a;
			}

			var c0 = new CPos(4, 4);
			var c1 = new CPos(5, 4);
			var c2 = new CPos(6, 4);
			var a1 = MakeMobileActor(1u, c0, c0);
			var a2 = MakeMobileActor(2u, c0, c2, c1);
			var a3 = MakeMobileActor(3u, c0, c1);

			actorMap.AddInfluence(a1, a1.OccupiesSpace);
			actorMap.AddInfluence(a2, a2.OccupiesSpace);
			actorMap.AddInfluence(a3, a3.OccupiesSpace);
			Assert.That(actorMap.GetActorsAt(c0), Is.EqualTo(new[] { a3, a2, a1 }));
			Assert.That(actorMap.GetActorsAt(c1), Is.EqualTo(new[] { a3, a2 }));
			Assert.That(actorMap.GetActorsAt(c2), Is.EqualTo(new[] { a2 }));
			Assert.That(actorMap.RawGroundInfluence, Is.Not.Null);

			actorMap.RemoveInfluence(a2, a2.OccupiesSpace);
			Assert.That(actorMap.GetActorsAt(c0), Is.EqualTo(new[] { a3, a1 }));
			Assert.That(actorMap.GetActorsAt(c1), Is.EqualTo(new[] { a3 }));
			Assert.That(actorMap.AnyActorsAt(c2), Is.False);

			// Re-adding should reuse pooled InfluenceNodes cleanly with no corruption.
			actorMap.AddInfluence(a2, a2.OccupiesSpace);
			Assert.That(actorMap.GetActorsAt(c0), Is.EqualTo(new[] { a2, a3, a1 }));
			Assert.That(actorMap.GetActorsAt(c2), Is.EqualTo(new[] { a2 }));
		}

		[Test]
		public void AircraftRepulsionVisitsSameTickCrossBinNeighbor()
		{
			var map = Empty<Map>();
			SetField(map, "<MapSize>k__BackingField", new int2(32, 32));
			SetField(map, "Grid", new MapGrid(new MiniYaml(string.Empty)));
			SetField(map, "Bounds", new Rectangle(0, 0, 32, 32));

			var world = CreateMinimalWorld();
			SetField(world, "Map", map);

			var actorMap = Empty<ActorMap>();
			var amInfo = new ActorMapInfo();
			SetField(actorMap, "info", amInfo);
			SetField(actorMap, "world", world);
			SetField(actorMap, "map", map);
			SetField(actorMap, "cols", 4);
			SetField(actorMap, "rows", 4);

			var binType = typeof(ActorMap).GetNestedType("Bin", BindingFlags.NonPublic);
			var bins = Array.CreateInstance(binType, 16);
			for (var i = 0; i < 16; i++)
				bins.SetValue(Activator.CreateInstance(binType), i);
			SetField(actorMap, "bins", bins);
			SetField(world, "ActorMap", actorMap);

			var aircraftInfo = new AircraftInfo();
			SetField(aircraftInfo, "IdealSeparation", new WDist(1024));
			SetField(aircraftInfo, "CruiseAltitude", new WDist(5600));
			SetField(aircraftInfo, "Repulsable", true);
			SetField(aircraftInfo, "CanSlide", true);

			(Actor Actor, Aircraft Trait) MakeAircraft(uint id, WPos pos)
			{
				var a = Empty<Actor>();
				SetField(a, "ActorID", id);
				SetField(a, "World", world);
				SetField(a, "<IsInWorld>k__BackingField", true);
				var ac = Empty<Aircraft>();
				SetField(ac, "self", a);
				SetField(ac, "Info", aircraftInfo);
				SetField(ac, "cruising", true);
				SetField(ac, "<CenterPosition>k__BackingField", pos);
				SetField(a, "<OccupiesSpace>k__BackingField", ac);
				return (a, ac);
			}

			// BinSize=10 cells => bin boundary at Y=10240.
			// self is at Y=11263 (row 1): Y - 1024 = 10239 (row 0), Y - 614 = 10649 (row 1).
			// other started in bin (row 0, col 1) and moved across the boundary to Y=10763 (500 WDist from self)
			// earlier in the same tick, before ActorMap.Tick updates bin residency.
			var (selfActor, selfAc) = MakeAircraft(1u, new WPos(10240, 11263, 5600));
			var (otherActor, otherAc) = MakeAircraft(2u, new WPos(10240, 10763, 5600));

			var row0Col1 = bins.GetValue(0 * 4 + 1);
			var row1Col1 = bins.GetValue(1 * 4 + 1);
			var aircraftListField = binType.GetField("Aircraft");
			var list0 = (List<(Actor Actor, Aircraft Aircraft)>)aircraftListField.GetValue(row0Col1);
			var list1 = (List<(Actor Actor, Aircraft Aircraft)>)aircraftListField.GetValue(row1Col1);
			list0.Add((otherActor, otherAc));
			list1.Add((selfActor, selfAc));

			var getRepulsionPair = typeof(Aircraft).GetMethod("GetRepulsionForce", InstanceFields, null, new[] { typeof(Actor), typeof(Aircraft) }, null);
			var expected = (WVec)getRepulsionPair.Invoke(selfAc, new object[] { otherActor, otherAc });
			Assert.That(expected, Is.Not.EqualTo(WVec.Zero));
			Assert.That(selfAc.GetRepulsionForce(), Is.EqualTo(expected));
		}

		[Test]
		public void Ra2ApproximateDistanceMatchesBinary32ReferenceAcrossAllRanges()
		{
			var distanceTable = (uint[])typeof(Ra2PathSearch).GetField("DistanceTable", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);

			static ulong RefRoundToBinary32(ulong value)
			{
				var shift = BitOperations.Log2(value) - 23;
				if (shift <= 0)
					return value;
				var truncated = value >> shift;
				var remainder = value - (truncated << shift);
				var half = 1UL << (shift - 1);
				if (remainder > half || (remainder == half && (truncated & 1) != 0))
					truncated++;
				return truncated << shift;
			}

			ulong ReferenceApproximateDistance(int d2)
			{
				if (d2 == 0)
					return 0;
				var squared = RefRoundToBinary32((ulong)d2 << 23);
				var exponent = BitOperations.Log2(squared) - 23;
				var mantissaIndex = (squared >> (exponent + 10)) & 8191;
				return (ulong)distanceTable[(int)mantissaIndex | ((exponent & 1) << 13)] << (exponent / 2);
			}

			var cases = new List<int> { 0 };
			for (var i = 1; i <= 512; i++)
				cases.Add(i);
			for (var bit = 9; bit <= 25; bit++)
			{
				var v = 1 << bit;
				cases.Add(v - 1);
				cases.Add(v);
				cases.Add(v + 1);
			}

			cases.Add(33_538_050); // max CPos dx^2 + dy^2 = 4095^2 * 2
			var rng = new Random(12345);
			for (var i = 0; i < 4096; i++)
				cases.Add(rng.Next(1, 33_538_051));

			var approxMethod = typeof(Ra2PathSearch).GetMethod("ApproximateDistance", BindingFlags.Static | BindingFlags.NonPublic);
			foreach (var d2 in cases)
			{
				var actual = (ulong)approxMethod.Invoke(null, new object[] { d2 });
				Assert.That(actual, Is.EqualTo(ReferenceApproximateDistance(d2)), $"Mismatch for d2={d2}");
			}
		}

		[Test]
		public void FlyPositionRingBufferMatchesSlidingWindow()
		{
			var ringType = typeof(Fly).GetNestedType("PositionRingBuffer5", BindingFlags.NonPublic);
			var pushMethod = ringType.GetMethod("Push", InstanceFields);
			var countProp = ringType.GetProperty("Count", InstanceFields);
			var oldestProp = ringType.GetProperty("Oldest", InstanceFields);
			var newestProp = ringType.GetProperty("Newest", InstanceFields);

			var ring = Activator.CreateInstance(ringType);
			var reference = new List<WPos>();
			for (var i = 0; i < 25; i++)
			{
				var pos = new WPos(i * 17, i * 31, i * 5);
				pushMethod.Invoke(ring, new object[] { pos });
				reference.Add(pos);
				if (reference.Count > 5)
					reference.RemoveAt(0);

				Assert.That((int)countProp.GetValue(ring), Is.EqualTo(reference.Count));
				Assert.That((WPos)oldestProp.GetValue(ring), Is.EqualTo(reference[0]));
				Assert.That((WPos)newestProp.GetValue(ring), Is.EqualTo(reference[^1]));
			}
		}

		struct RecordingAircraftVisitor : ActorMap.IAircraftVisitor
		{
			public List<Actor> Visited;
			public void Visit(Actor actor, Aircraft aircraft) => Visited.Add(actor);
		}

		[Test]
		public void ActorMapTwoRadiusAircraftVisitFiltersAndIncludesCrossBinNeighbors()
		{
			var map = Empty<Map>();
			SetField(map, "<MapSize>k__BackingField", new int2(32, 32));
			SetField(map, "Grid", new MapGrid(new MiniYaml(string.Empty)));
			SetField(map, "Bounds", new Rectangle(0, 0, 32, 32));

			var world = CreateMinimalWorld();
			SetField(world, "Map", map);

			var actorMap = Empty<ActorMap>();
			SetField(actorMap, "info", new ActorMapInfo());
			SetField(actorMap, "world", world);
			SetField(actorMap, "map", map);
			SetField(actorMap, "cols", 4);
			SetField(actorMap, "rows", 4);

			var binType = typeof(ActorMap).GetNestedType("Bin", BindingFlags.NonPublic);
			var bins = Array.CreateInstance(binType, 16);
			for (var i = 0; i < 16; i++)
				bins.SetValue(Activator.CreateInstance(binType), i);
			SetField(actorMap, "bins", bins);

			(Actor Actor, Aircraft Trait) MakeAircraft(uint id, WPos pos)
			{
				var a = Empty<Actor>();
				SetField(a, "ActorID", id);
				SetField(a, "World", world);
				SetField(a, "<IsInWorld>k__BackingField", true);
				var ac = Empty<Aircraft>();
				SetField(ac, "self", a);
				SetField(ac, "<CenterPosition>k__BackingField", pos);
				SetField(a, "<OccupiesSpace>k__BackingField", ac);
				return (a, ac);
			}

			var origin = new WPos(10240, 11263, 5600);
			var (crossBinClose, crossBinCloseAc) = MakeAircraft(1u, new WPos(10240, 10763, 5600)); // 500 WDist (inside filterRadius 614)
			var (midRange, midRangeAc) = MakeAircraft(2u, new WPos(10240, 10463, 5600));           // 800 WDist (outside 614, inside 1024)

			var row0Col1 = bins.GetValue(0 * 4 + 1);
			var list0 = (List<(Actor Actor, Aircraft Aircraft)>)binType.GetField("Aircraft").GetValue(row0Col1);
			list0.Add((crossBinClose, crossBinCloseAc));
			list0.Add((midRange, midRangeAc));

			var visitor = new RecordingAircraftVisitor { Visited = new List<Actor>() };
			actorMap.VisitAircraftInCircle(origin, new WDist(1024), new WDist(614), ref visitor);

			Assert.That(visitor.Visited, Is.EqualTo(new[] { crossBinClose }));
		}

		[Test]
		public void ActorMapInfluenceNodeCachesOccupiesSpaceAndTracksBridgeActors()
		{
			var map = Empty<Map>();
			SetField(map, "<MapSize>k__BackingField", new int2(16, 16));
			SetField(map, "Grid", new MapGrid(new MiniYaml(string.Empty)));
			SetField(map, "Bounds", new Rectangle(0, 0, 16, 16));

			var actorMap = Empty<ActorMap>();
			SetField(actorMap, "map", map);
			var influenceNodeType = typeof(ActorMap).GetNestedType("InfluenceNode", BindingFlags.NonPublic);
			var cellLayerType = typeof(CellLayer<>).MakeGenericType(influenceNodeType);
			var influenceArray = Array.CreateInstance(cellLayerType, CustomMovementLayerType.ElevatedBridge + 1);
			influenceArray.SetValue(Activator.CreateInstance(cellLayerType, map), 0);
			influenceArray.SetValue(Activator.CreateInstance(cellLayerType, map), CustomMovementLayerType.ElevatedBridge);
			SetField(actorMap, "influence", influenceArray);
			var ctiField = typeof(ActorMap).GetField("cellTriggerInfluence", InstanceFields);
			SetField(actorMap, "cellTriggerInfluence", Activator.CreateInstance(ctiField.FieldType));

			var locInfo = new LocomotorInfo();
			var mobileInfo = new MobileInfo();
			SetField(mobileInfo, "<LocomotorInfo>k__BackingField", locInfo);

			Actor MakeMobileActor(uint id, CPos cell)
			{
				var actor = Empty<Actor>();
				SetField(actor, "ActorID", id);
				var mobile = Empty<Mobile>();
				SetField(mobile, "Info", mobileInfo);
				SetField(mobile, "<FromCell>k__BackingField", cell);
				SetField(mobile, "<ToCell>k__BackingField", cell);
				SetField(actor, "<OccupiesSpace>k__BackingField", mobile);
				return actor;
			}

			var groundCell = new CPos(4, 4);
			var bridgeCell = new CPos(5, 5, CustomMovementLayerType.ElevatedBridge);
			var groundActor = MakeMobileActor(1u, groundCell);
			var bridgeActor = MakeMobileActor(2u, bridgeCell);

			Assert.That(actorMap.HasElevatedBridgeActors, Is.False);
			actorMap.AddInfluence(groundActor, groundActor.OccupiesSpace);
			Assert.That(actorMap.HasElevatedBridgeActors, Is.False);
			var uv = groundCell.ToMPos(map);
			var node = actorMap.RawGroundInfluence[uv.V * 16 + uv.U];
			Assert.That(node, Is.Not.Null);
			Assert.That(node.OccupiesSpace, Is.SameAs(groundActor.OccupiesSpace));

			actorMap.AddInfluence(bridgeActor, bridgeActor.OccupiesSpace);
			Assert.That(actorMap.HasElevatedBridgeActors, Is.True);

			actorMap.RemoveInfluence(bridgeActor, bridgeActor.OccupiesSpace);
			Assert.That(actorMap.HasElevatedBridgeActors, Is.False);

			actorMap.RemoveInfluence(groundActor, groundActor.OccupiesSpace);
			Assert.That(node.OccupiesSpace, Is.Null);
		}
	}
}
