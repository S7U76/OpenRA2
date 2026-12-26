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
using System.Runtime.CompilerServices;
using OpenRA.Activities;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Common.Activities
{
	internal interface IRa2ScatterableAttack
	{
		bool TryQueueScatterMove(Actor self, Activity moveActivity);
	}

	public class Move : Activity
	{
		public WAngle ActorFacingModifier { get; private set; }
		protected readonly Mobile mobile;
		readonly WDist nearEnough;
		readonly Func<BlockedByActor, List<CPos>> getPath;
		readonly bool ownsPathList;
		readonly CPos[] singleSource = new CPos[1];
		bool pendingInitialPath;
		readonly Actor ignoreActor;
		readonly Color? targetLineColor;

		[ThreadStatic]
		static List<Actor> scratchBlockers;

		[ThreadStatic]
		static List<Actor> scratchScatterBlockers;

		static readonly Comparison<Actor> CompareActorId = (a, b) => a.ActorID.CompareTo(b.ActorID);

		static readonly BlockedByActor[] PathSearchOrder =
		{
			BlockedByActor.All,
			BlockedByActor.Stationary,
			BlockedByActor.Immovable,
			BlockedByActor.None
		};

		int carryoverProgress;
		int straightDriveBalance;
		int groupDriveBalance;
		List<CPos> checkedDrivePath;
		bool straightDrivePath;
		int lastMovePartCompletedTick;
		Ra2DriveBudget driveBudget;

		protected List<CPos> path;
		internal IReadOnlyList<CPos> StoredPath => path;
		readonly CPos? orderedDestination;
		CPos? destination;
		public CPos? Destination => destination;

		internal bool IsOversizedGroupMove => groupArrivalTarget.HasValue && !useRa2GroupDrive;

		internal bool UsesGroupDriveTrack => useRa2GroupDrive && groupDriveTarget.HasValue &&
			!mobile.Info.CanMoveBackward && !mobile.Info.TurnsWhileMoving && mobile.Acceleration is not { Hover: true } &&
			mobile.PathFinder is Ra2PathFinder { UseGroupDriveTrack: true } && mobile.UsesRa2GroundMovement;

		internal bool GroupDrivePathFailed { get; private set; }

		protected virtual int MovementSpeedForCell(CPos cell) { return mobile.MovementSpeedForCell(cell); }
		int startTicks;

		// For dealing with blockers
		bool hasWaited;
		int waitTicksRemaining;
		int lastOvertakeAttemptTick;
		int? ra2ReservationStartTick;
		int ra2LastPathTick;
		int groupDrivePathFailuresLeft = 10;
		bool waitingOnMovingBlock;

		// To work around queued activity issues while minimizing changes to legacy behaviour
		readonly bool evaluateNearestMovableCell;
		readonly bool useRa2DirectRepath;
		readonly bool useRa2GroupDrive;
		readonly CPos? rallyPoint;
		CPos? rallySlot;
		CPos? groupDriveTarget;
		CPos? groupArrivalTarget;
		CPos? groupArrivalBlockedStep;
		bool groupArrivalDisplaced;
		bool groupArrivalCompleted;
		int? groupArrivalWaitStart;
		(Actor Blocker, List<CPos> Route)? groupArrivalRelease;
		static readonly ConditionalWeakTable<Actor, Move> GroupArrivalOrders = new();
		static readonly ConditionalWeakTable<World, Dictionary<CPos, HashSet<(Actor Actor, Move Activity)>>> RallyReservations = new();

		// Scriptable move order
		// Ignores lane bias
		public Move(Actor self, CPos destination, Color? targetLineColor = null)
		{
			// PERF: Because we can be sure that OccupiesSpace is Mobile here, we can save some performance by avoiding querying for the trait.
			mobile = (Mobile)self.OccupiesSpace;

			getPath = check =>
			{
				singleSource[0] = mobile.ToCell;
				return mobile.PathFinder.FindPathToTargetCell(
					self, singleSource, destination, check, laneBias: false);
			};
			ownsPathList = true;

			orderedDestination = destination;
			this.destination = destination;
			useRa2DirectRepath = true;
			this.targetLineColor = targetLineColor;
			nearEnough = WDist.Zero;
		}

		public Move(Actor self, CPos destination, WDist nearEnough, Actor ignoreActor = null, bool evaluateNearestMovableCell = false,
			Color? targetLineColor = null, bool spreadRallyPoint = false, bool ra2GroupArrival = false, bool ra2GroupDrive = false)
		{
			// PERF: Because we can be sure that OccupiesSpace is Mobile here, we can save some performance by avoiding querying for the trait.
			mobile = (Mobile)self.OccupiesSpace;

			getPath = check =>
			{
				if (!this.destination.HasValue)
					return PathFinder.NoPath;

				singleSource[0] = mobile.ToCell;
				return mobile.PathFinder.FindPathToTargetCell(
					self, singleSource, this.destination.Value, check, ignoreActor: ignoreActor);
			};
			ownsPathList = true;

			// Note: Will be recalculated from OnFirstRun if evaluateNearestMovableCell is true
			orderedDestination = destination;
			this.destination = destination;
			useRa2DirectRepath = true;

			this.nearEnough = nearEnough;
			this.ignoreActor = ignoreActor;
			this.evaluateNearestMovableCell = evaluateNearestMovableCell;
			useRa2GroupDrive = ra2GroupDrive;
			if (ra2GroupDrive)
				groupDriveTarget = destination;
			if (spreadRallyPoint)
				rallyPoint = destination;
			else if (ra2GroupArrival)
				groupArrivalTarget = destination;
			this.targetLineColor = targetLineColor;
		}

		public Move(Actor self, Func<BlockedByActor, List<CPos>> getPath, Color? targetLineColor = null)
		{
			// PERF: Because we can be sure that OccupiesSpace is Mobile here, we can save some performance by avoiding querying for the trait.
			mobile = (Mobile)self.OccupiesSpace;

			this.getPath = getPath;

			destination = null;
			nearEnough = WDist.Zero;
			this.targetLineColor = targetLineColor;
		}

		static List<CPos> TakeUntilCell(List<CPos> route, CPos stopCell)
		{
			var count = 0;
			while (count < route.Count && route[count] != stopCell)
				count++;

			if (count == 0)
				return PathFinder.NoPath;

			var result = new List<CPos>(count);
			for (var i = 0; i < count; i++)
				result.Add(route[i]);
			return result;
		}

		static bool TryGetSingleActor(IEnumerable<Actor> actors, out Actor single)
		{
			single = null;
			foreach (var a in actors)
			{
				if (single != null)
				{
					single = null;
					return false;
				}

				single = a;
			}

			return single != null;
		}

		static List<CPos> TrimUntilCellInPlace(List<CPos> route, CPos stopCell)
		{
			var count = 0;
			while (count < route.Count && route[count] != stopCell)
				count++;

			if (count == 0)
				return PathFinder.NoPath;

			if (!ReferenceEquals(route, PathFinder.NoPath))
			{
				if (count < route.Count)
					route.RemoveRange(count, route.Count - count);
				return route;
			}

			var result = new List<CPos>(count);
			for (var i = 0; i < count; i++)
				result.Add(route[i]);
			return result;
		}

		List<CPos> EvalPath(BlockedByActor check)
		{
			var route = getPath(check);
			return ownsPathList ? TrimUntilCellInPlace(route, mobile.ToCell) : TakeUntilCell(route, mobile.ToCell);
		}

		protected override void OnFirstRun(Actor self)
		{
			startTicks = self.World.WorldTick;
			GroupArrivalOrders.Remove(self);
			if (groupArrivalTarget.HasValue)
				GroupArrivalOrders.Add(self, this);

			mobile.Acceleration?.BeginMove();
			if (mobile.UsesRa2GroundMovement)
				ra2LastPathTick = startTicks;

			if (TrySpreadRallyPoint(self))
				return;

			if (evaluateNearestMovableCell && destination.HasValue &&
				!(mobile.UsesRa2GroundMovement && Ra2PathFinder.UsesGroundSearch(self.World.Map, mobile.ToCell, destination.Value)))
			{
				var movableDestination = mobile.NearestMoveableCell(destination.Value);
				destination = mobile.CanEnterCell(movableDestination, check: BlockedByActor.Immovable) ? movableDestination : null;
			}

			if (mobile.PathFinder is PathFinder pf && !pf.TryConsumeTickPathBudget())
			{
				pendingInitialPath = true;
				path = PathFinder.NoPath;
				return;
			}

			// TODO: Change this to BlockedByActor.Stationary after improving the local avoidance behaviour
			foreach (var check in PathSearchOrder)
			{
				path = EvalPath(check);
				if (path.Count > 0)
					return;
			}
		}

		public override bool Tick(Actor self) => Tick(self, true);

		bool Tick(Actor self, bool retryGroupTrack)
		{
			mobile.TurnToMove = false;

			if (IsCanceling && mobile.CanStayInCell(mobile.ToCell))
			{
				path?.Clear();

				return true;
			}

			if (mobile.IsTraitDisabled || mobile.IsTraitPaused)
				return false;

			if (pendingInitialPath)
			{
				if (mobile.PathFinder is PathFinder pf && !pf.TryConsumeTickPathBudget())
					return false;

				pendingInitialPath = false;
				foreach (var check in PathSearchOrder)
				{
					path = EvalPath(check);
					if (path.Count > 0)
						break;
				}
			}

			if (UsesGroupDriveTrack && groupDriveTarget is CPos driveTarget && !IsCanceling && (destination == mobile.ToCell || path.Count == 0))
			{
				if (UsesGroundGroupDrive(self.World, mobile.ToCell, driveTarget) && TryResumeGroupDrive(self, driveTarget))
					return false;

				groupDriveTarget = null;
				if (groupArrivalTarget.HasValue)
					groupArrivalTarget = null;
			}
			else if (groupArrivalTarget is CPos groupTarget && !IsCanceling && (destination == mobile.ToCell || path.Count == 0))
			{
				if (TryCompleteGroupArrival(self, groupTarget))
					return false;

				groupArrivalTarget = null;
			}

			if (destination == mobile.ToCell)
			{
				groupArrivalCompleted = !IsCanceling;
				return true;
			}

			if (path.Count == 0)
			{
				destination = mobile.ToCell;
				return false;
			}

			destination = UsesGroupDriveTrack ? groupDriveTarget : path[0];
			var map = self.World.Map;
			if (UsesGroupDriveTrack && UsesFlatGroupDrive(self.World, mobile.FromCell, path[^1]) &&
				Util.AreAdjacentCells(mobile.FromCell, path[^1]) &&
				TryQueueDriveTurn(self, path[^1], map.FacingBetween(mobile.FromCell, path[^1], mobile.Facing), null))
				return false;

			waitingOnMovingBlock = false;
			var nextCell = PopPath(self);
			if (nextCell == null)
			{
				groupDriveBalance = 0;
				if (waitingOnMovingBlock)
				{
					// RA2 1.006: MOVE_MOVING_BLOCK waits without resetting speed.
					mobile.Acceleration?.HoldSpeed();
					return false;
				}

				// A unit waiting at a cell must not spend the previous track's leftover movement when it restarts.
				if (mobile.Acceleration != null)
				{
					carryoverProgress = 0;
					driveBudget = default;
					straightDriveBalance = 0;
				}

				return false;
			}

			var next = nextCell.Value.Cell;
			var flatReference = GetType() == typeof(Move) && mobile.Acceleration != null &&
				map.Grid.Type == MapGridType.RectangularIsometric &&
				mobile.FromCell.Layer == 0 && next.Layer == 0 && map.Height[mobile.FromCell] == map.Height[next] &&
				map.Ramp[mobile.FromCell] == 0 && map.Ramp[next] == 0;
			var hoverSteering = flatReference && mobile.Acceleration.Hover ? mobile.HoverSteering : null;
			var straightDrive = flatReference && mobile.Acceleration.StraightDriveTrack && mobile.UsesRa2GroundMovement &&
				mobile.CenterPosition == map.CenterOfCell(mobile.FromCell) &&
				(next - mobile.FromCell).LengthSquared == 1 && IsStraightDrivePath(map, mobile.FromCell, next);
			var firstFacing = map.FacingBetween(mobile.FromCell, next, mobile.Facing);

			if (mobile.Info.CanMoveBackward
				&& (mobile.Info.MaxBackwardCells < 0 || path.Count < mobile.Info.MaxBackwardCells)
				&& (mobile.Info.BackwardDuration < 0 || self.World.WorldTick - startTicks < mobile.Info.BackwardDuration)
				&& Math.Abs(firstFacing.Angle - mobile.Facing.Angle) > 256)
			{
				ActorFacingModifier = new WAngle(512);
				firstFacing += ActorFacingModifier;
			}
			else
				ActorFacingModifier = WAngle.Zero;

			if (TryQueueDriveTurn(self, next, firstFacing, hoverSteering))
			{
				path.Add(next);
				return false;
			}

			if (UsesGroupDriveTrack && TryQueueGroupDriveTrack(self, next, nextCell.Value.SubCell, retryGroupTrack, out var rebuilt))
				return rebuilt && Tick(self, false);

			groupDriveBalance = 0;
			mobile.SetLocation(mobile.FromCell, mobile.FromSubCell, nextCell.Value.Cell, nextCell.Value.SubCell);

			if (hoverSteering != null)
			{
				QueueChild(new HoverCell(this, hoverSteering, map));
				carryoverProgress = 0;
				return false;
			}

			if (straightDrive)
			{
				QueueChild(new StraightDriveCell(this, map));
				carryoverProgress = 0;
				return false;
			}

			straightDriveBalance = 0;
			var from = (mobile.FromCell.Layer == 0 ? map.CenterOfCell(mobile.FromCell) :
				self.World.GetCustomMovementLayers()[mobile.FromCell.Layer].CenterOfCell(mobile.FromCell)) +
				map.Grid.OffsetOfSubCell(mobile.FromSubCell);

			var to = Util.BetweenCells(self.World, mobile.FromCell, mobile.ToCell) +
				(map.Grid.OffsetOfSubCell(mobile.FromSubCell) + map.Grid.OffsetOfSubCell(mobile.ToSubCell)) / 2;

			WRot? toTerrainOrientation = null;
			var margin = mobile.Info.TerrainOrientationAdjustmentMargin.Length;
			if (margin >= 0)
				toTerrainOrientation = WRot.SLerp(map.TerrainOrientation(mobile.FromCell), map.TerrainOrientation(mobile.ToCell), 1, 2);

			var movingOnGroundLayer = mobile.FromCell.Layer == 0 && mobile.ToCell.Layer == 0;
			QueueChild(new MoveFirstHalf(this, from, to, mobile.Facing, firstFacing, null, toTerrainOrientation, margin, carryoverProgress, false, movingOnGroundLayer));
			carryoverProgress = 0;
			return false;
		}

		bool TryQueueDriveTurn(Actor self, CPos next, WAngle facing, IRa2HoverSteering hoverSteering)
		{
			var delta = (facing - mobile.Facing).Angle;
			if (mobile.Info.TurnsWhileMoving || delta == 0 || hoverSteering != null && delta is <= 128 or >= 896)
				return false;

			var rate = mobile.Info.Ra2DriveTurnRate;
			var world = self.World;
			var map = world.Map;
			var nativeTurn = rate != 0 && mobile.UsesRa2GroundMovement &&
				(Ra2PathFinder.UsesFlatGroundStep(map, mobile.FromCell, next) ||
					Ra2PathTiming.IsFlatBridge(world, mobile.FromCell, next) && map.Ramp[mobile.FromCell] == 0 && map.Ramp[next] == 0);
			var turn = nativeTurn ? new Turn(mobile, facing, rate) : new Turn(self, facing);
			if (nativeTurn && !turn.HasRa2TurnFrames)
			{
				mobile.Facing = facing;
				return false;
			}

			QueueChild(turn);
			mobile.TurnToMove = true;
			mobile.Acceleration?.TurnTowards(facing);
			straightDriveBalance = 0;
			groupDriveBalance = 0;
			return true;
		}

		static bool UsesGroundGroupDrive(World world, CPos source, CPos target)
		{
			var map = world.Map;
			return map.Grid.Type == MapGridType.RectangularIsometric &&
				Ra2PathFinder.UsesGroundSearch(map, source, target);
		}

		static bool UsesFlatGroupDrive(World world, CPos source, CPos target)
		{
			var map = world.Map;
			return map.Grid.Type == MapGridType.RectangularIsometric &&
				Ra2PathFinder.UsesFlatGroundStep(map, source, target);
		}

		bool TryQueueGroupDriveTrack(Actor self, CPos first, SubCell subCell, bool retryGroupTrack, out bool rebuilt)
		{
			rebuilt = false;
			var world = self.World;
			var map = world.Map;
			var source = mobile.FromCell;
			if (GetType() != typeof(Move) || !UsesFlatGroupDrive(world, source, first) ||
				ActorFacingModifier != WAngle.Zero || mobile.Info.TurnsWhileMoving ||
				mobile.Acceleration is { Hover: true } || mobile.Ra2DriveBaseBudget == 0 || subCell != SubCell.FullCell ||
				mobile.FromSubCell != SubCell.FullCell || mobile.FromCell != mobile.ToCell ||
				mobile.CenterPosition != map.CenterOfCell(source))
				return false;

			var incoming = first - source;
			if (incoming.LengthSquared is < 1 or > 2)
				return false;

			// RA2 1.006 Drive_Start_Of_Move:
			// when Path[1] is empty and remaining distance > 2 cells (0x200 leptons), proactively refill the 24-cell buffer
			// before choosing the track so the vehicle does not stall or lose turn lookahead every 24 cells.
			if (path.Count == 0 && groupDriveTarget is CPos driveTarget && first != driveTarget &&
				UsesGroundGroupDrive(world, first, driveTarget) &&
				(map.CenterOfCell(driveTarget) - map.CenterOfCell(first)).HorizontalLengthSquared > 2L * 1024 * 2 * 1024)
			{
				var refill = ((Ra2PathFinder)mobile.PathFinder).FindGroundPath(self, first, driveTarget, BlockedByActor.All, ignoreActor);
				if (refill.Count >= 2)
				{
					refill.RemoveAt(refill.Count - 1);
					path = refill;
					destination = driveTarget;
					groupDrivePathFailuresLeft = 10;
				}
			}

			var outgoing = incoming;
			if (path.Count > 0)
			{
				var second = path[^1];
				var step = second - first;
				if (step.LengthSquared is 1 or 2 && Ra2PathFinder.UsesFlatGroundStep(map, first, second) &&
					!world.ContainsTemporaryBlocker(second, self))
				{
					var entry = Ra2PathFinder.GroupDriveOccupants(self, second, ignoreActor);
					if (retryGroupTrack && entry == Ra2CellEntry.Temp &&
						new Ra2GroupDriveTrack(incoming, step, groupDriveBalance).ReleaseOrdinal >= 0)
					{
						// The stationary lookahead branch clears the buffer and retries Drive once.
						path.Clear();
						if (!TryResumeGroupDrive(self, groupDriveTarget.Value, immediate: true))
						{
							groupDriveTarget = null;
							groupArrivalTarget = null;
							destination = source;
						}

						rebuilt = true;
						return true;
					}

					if (CanEnterGroupDriveCell(self, first, second))
						outgoing = step;
				}
			}

			var track = new Ra2GroupDriveTrack(incoming, outgoing, groupDriveBalance);
			var end = first;
			CPos? middle = null;
			if (track.ReleaseOrdinal >= 0)
			{
				middle = first;
				end = path[^1];
				path.RemoveAt(path.Count - 1);
			}

			mobile.SetGroupDriveLocation(source, end, middle, true);
			QueueChild(new GroupDriveCell(this, track, middle, end, map.CenterOfCell(end)));
			carryoverProgress = 0;
			straightDriveBalance = 0;
			return true;
		}

		bool CanEnterGroupDriveCell(Actor self, CPos from, CPos to)
		{
			var entry = Ra2PathFinder.GroupDriveOccupants(self, to, ignoreActor);
			if (entry == null)
				return mobile.CanEnterCell(to, ignoreActor);

			return entry == Ra2CellEntry.Ok && mobile.Locomotor.MovementCostToEnterCell(self, from, to, BlockedByActor.None, ignoreActor) !=
				PathGraph.MovementCostForUnreachableCell;
		}

		bool HasPassableDetourStep(Actor self, CPos blockedCell)
		{
			var from = mobile.ToCell;
			if (from.Layer != 0)
				return true;

			foreach (var layer in self.World.GetCustomMovementLayers())
				if (layer != null && layer.EnabledForLocomotor(mobile.Locomotor.Info) &&
					layer.ExitMovementCost(mobile.Locomotor.Info, from) != PathGraph.MovementCostForUnreachableCell)
					return true;

			foreach (var d in CVec.Directions)
			{
				var adj = from + d;
				if (adj != blockedCell && mobile.CanEnterCell(adj, ignoreActor, BlockedByActor.All))
					return true;
			}

			return false;
		}

		List<CPos> FindDetourAvoidingCell(Actor self, CPos avoidCell)
		{
			mobile.RemoveInfluence();
			var detourPath = mobile.PathFinder is Ra2PathFinder ra2DetourFinder
				? ra2DetourFinder.FindPathAvoidingCell(self, mobile.ToCell, destination.Value, BlockedByActor.Stationary, avoidCell, ignoreActor)
				: mobile.PathFinder.FindPathToTargetCell(
					self, new[] { mobile.ToCell }, destination.Value, BlockedByActor.Stationary,
					customCost: c => c == avoidCell ? PathGraph.PathCostForInvalidPath : 0,
					ignoreActor: ignoreActor);
			mobile.AddInfluence();
			return TakeUntilCell(detourPath, mobile.ToCell);
		}

		static bool HasNeighborWithinCellRange(CPos from, CPos target, int cellRange)
		{
			var maxSq = cellRange * cellRange;
			for (var i = 0; i < CVec.Directions.Length; i++)
				if ((from + CVec.Directions[i] - target).LengthSquared <= maxSq)
					return true;
			return false;
		}

		protected virtual (CPos Cell, SubCell SubCell)? PopPath(Actor self)
		{
			if (path.Count == 0)
				return null;

			var nextCell = path[^1];

			// Something else might have moved us, so the path is no longer valid.
			if (!Util.AreAdjacentCells(mobile.ToCell, nextCell))
			{
				path = EvalPath(BlockedByActor.Immovable);
				return null;
			}

			var containsTemporaryBlocker = self.World.ContainsTemporaryBlocker(nextCell, self);
			var trackEntry = UsesGroupDriveTrack ? Ra2PathFinder.GroupDriveOccupants(self, nextCell, ignoreActor) : null;
			var releasedTrackCell = trackEntry == Ra2CellEntry.Ok && mobile.CanEnterCell(nextCell, ignoreActor, BlockedByActor.None);

			// Next cell in the move is blocked by another actor
			if (containsTemporaryBlocker || !releasedTrackCell && !mobile.CanEnterCell(nextCell, ignoreActor))
			{
				if (!containsTemporaryBlocker && trackEntry == null && Ra2DriveLeader(self, nextCell) is Mobile leader)
				{
					if (!leader.IsLeavingCell(nextCell, SubCell.FullCell))
					{
						// Start the next track with a fresh budget after stopping at a center.
						waitingOnMovingBlock = true;
						carryoverProgress = 0;
						return null;
					}

					ra2ReservationStartTick = null;
					hasWaited = false;
					path.RemoveAt(path.Count - 1);
					return (nextCell, SubCell.FullCell);
				}

				if (!containsTemporaryBlocker && mobile.UsesRa2GroundMovement && mobile.PathFinder is Ra2PathFinder ra2Finder &&
					Ra2PathFinder.UsesGroundSearch(self.World.Map, mobile.ToCell, nextCell) &&
					(trackEntry == Ra2CellEntry.MovingBlock || mobile.Locomotor.HasOnlyIncomingFullCellReservations(self, nextCell, ignoreActor)))
				{
					waitingOnMovingBlock = true;
					RetryRa2Reservation(self, ra2Finder, nextCell);
					return null;
				}

				// RA2 1.006 Drive_Start_Of_Move:
				// on MOVE_TEMP (6) during GroupDrive: if within CloseEnough (2.25c), clear NavCom;
				// otherwise scatter the stationary allied vehicle (:Scatter).
				if (!containsTemporaryBlocker && UsesGroupDriveTrack && trackEntry == Ra2CellEntry.Temp && groupDriveTarget is CPos tempTarget)
				{
					ra2ReservationStartTick = null;
					if (GroupDriveCloseTo(self, tempTarget))
					{
						groupDriveTarget = null;
						groupArrivalTarget = null;
						path.Clear();
						return null;
					}

					ScatterGroupDriveBlocker(self, nextCell);
				}

				ra2ReservationStartTick = null;

				// A blocked intermediate step is not arrival; let RA2 wait or try its existing detour first.
				var cellRange = nearEnough.Length / 1024;
				if (!containsTemporaryBlocker && (!mobile.UsesRa2GroundMovement || path.Count < 2) &&
					(mobile.ToCell - destination.Value).LengthSquared <= cellRange * cellRange && mobile.CanStayInCell(mobile.ToCell))
				{
					// Avoid fighting over the destination cell
					if (path.Count < 2)
					{
						groupArrivalBlockedStep = groupArrivalTarget.HasValue ? nextCell : null;
						path.Clear();
						return null;
					}

					var blockerMobile = FirstMobileBlocker(self, nextCell)?.OccupiesSpace as Mobile;

					// If the blocker is already settled at destination, do not fight or nudge; settle cleanly here.
					if (blockerMobile != null && blockerMobile.IsSettled)
					{
						path.Clear();
						return null;
					}

					// We can reasonably assume that the blocker is friendly and has a similar locomotor type.
					// If there is a free cell next to the blocker that is a similar or closer distance to the
					// destination then we can probably nudge or path around it.
					var blockerDistSq = (nextCell - destination.Value).LengthSquared;
					var nudgeOrRepath = false;
					foreach (var d in CVec.Directions)
					{
						var c = nextCell + d;
						if (c != self.Location && (c - destination.Value).LengthSquared <= blockerDistSq && mobile.CanEnterCell(c, ignoreActor))
						{
							nudgeOrRepath = true;
							break;
						}
					}

					if (!nudgeOrRepath)
					{
						path.Clear();
						return null;
					}
				}

				// There is no point in waiting for the other actor to move if it is incapable of moving.
				if (!mobile.CanEnterCell(nextCell, ignoreActor, BlockedByActor.Immovable))
				{
					path = EvalPath(BlockedByActor.Immovable);
					return null;
				}

				var settledBlockerActor = FirstMobileBlocker(self, nextCell, settled: true);

				if (settledBlockerActor != null && settledBlockerActor.AppearsFriendlyTo(self))
				{
					// Blocker is a friendly unit settled at its destination; do not nudge it.
					// Find an alternative path around it if possible.
					var alt = HasPassableDetourStep(self, nextCell)
						? FindDetourAvoidingCell(self, nextCell)
						: PathFinder.NoPath;

					if (alt.Count > 0 && mobile.CanEnterCell(alt[^1], ignoreActor, BlockedByActor.All))
					{
						path = alt;
						var newCell = path[^1];
						path.RemoveAt(path.Count - 1);
						return (newCell, mobile.GetAvailableSubCell(newCell, mobile.FromSubCell, ignoreActor));
					}
					else if ((mobile.ToCell - destination.Value).LengthSquared <= cellRange * cellRange && mobile.CanStayInCell(mobile.ToCell))
					{
						// Near destination and blocked by settled unit with no detour; settle here
						groupArrivalBlockedStep = groupArrivalTarget.HasValue ? nextCell : null;
						path.Clear();
						return null;
					}
				}
				else
				{
					// See if they will move
					if (mobile.UsesRa2GroundMovement)
					{
						var blockers = self.World.ActorMap.GetActorsAt(nextCell);
						var blockerCount = 0;
						foreach (var _ in blockers)
							if (++blockerCount > 1)
								break;
						if (blockerCount <= 1)
							self.NotifyBlocker(blockers);
						else
						{
							var sorted = scratchBlockers ??= new List<Actor>(8);
							sorted.Clear();
							foreach (var b in blockers)
								sorted.Add(b);
							sorted.Sort(CompareActorId);
							self.NotifyBlocker(sorted);
							sorted.Clear();
						}
					}
					else
						self.NotifyBlocker(nextCell);
				}

				// Wait a bit to see if they leave
				if (!hasWaited)
				{
					waitTicksRemaining = mobile.Info.LocomotorInfo.WaitAverage;
					hasWaited = true;
					return null;
				}

				if (--waitTicksRemaining >= 0)
				{
					// While waiting, check if we can overtake a slower moving friendly unit ahead of us
					if (!mobile.UsesRa2GroundMovement && destination.HasValue && CellIsEvacuating(self, nextCell) && self.World.WorldTick - lastOvertakeAttemptTick >= 4)
					{
						lastOvertakeAttemptTick = self.World.WorldTick;
						var movingBlockerActor = FirstMobileBlocker(self, nextCell);

						if (movingBlockerActor != null && movingBlockerActor.AppearsFriendlyTo(self))
						{
							var movingBlocker = (Mobile)movingBlockerActor.OccupiesSpace;
							var selfSpeed = mobile.MovementSpeedForCell(mobile.ToCell);
							var blockerSpeed = movingBlocker.MovementSpeedForCell(nextCell);

							if ((selfSpeed > blockerSpeed || waitTicksRemaining < mobile.Info.LocomotorInfo.WaitAverage - 3) &&
								HasPassableDetourStep(self, nextCell))
							{
								var detour = FindDetourAvoidingCell(self, nextCell);
								if (detour.Count > 0 && mobile.CanEnterCell(detour[^1], ignoreActor, BlockedByActor.All))
								{
									path = detour;
									var newCell = path[^1];
									path.RemoveAt(path.Count - 1);
									hasWaited = false;
									return (newCell, mobile.GetAvailableSubCell(newCell, mobile.FromSubCell, ignoreActor));
								}
							}
						}
					}

					return null;
				}

				hasWaited = false;

				if (TrySpreadRallyPoint(self))
					return null;

				if (CanSettleAtCrowdedDestination(self, nextCell))
				{
					groupArrivalBlockedStep = groupArrivalTarget.HasValue ? nextCell : null;
					path.Clear();
					return null;
				}

				// If the blocking actors are already leaving, wait a little longer instead of repathing
				if (CellIsEvacuating(self, nextCell))
				{
					// If space allows overtaking, try to maneuver around rather than following in single file
					if (!mobile.UsesRa2GroundMovement && destination.HasValue)
					{
						var movingBlockerActor = FirstMobileBlocker(self, nextCell);

						if (movingBlockerActor != null && movingBlockerActor.AppearsFriendlyTo(self) &&
							HasPassableDetourStep(self, nextCell))
						{
							var detour = FindDetourAvoidingCell(self, nextCell);
							if (detour.Count > 0 && mobile.CanEnterCell(detour[^1], ignoreActor, BlockedByActor.All))
							{
								path = detour;
								var newCell = path[^1];
								path.RemoveAt(path.Count - 1);
								return (newCell, mobile.GetAvailableSubCell(newCell, mobile.FromSubCell, ignoreActor));
							}
						}
					}

					return null;
				}

				// Defer excess repaths when many units are blocked on the same tick.
				if (mobile.PathFinder is PathFinder repathPf && !repathPf.TryConsumeTickPathBudget())
					return null;

				// Calculate a new path
				mobile.RemoveInfluence();
				var newPath = EvalPath(BlockedByActor.All);
				if (newPath.Count == 0)
					newPath = EvalPath(BlockedByActor.Stationary);
				mobile.AddInfluence();

				if (newPath.Count != 0)
				{
					path = newPath;
					var newCell = path[^1];
					if (!mobile.CanEnterCell(newCell, ignoreActor, BlockedByActor.All))
						return null;

					var newSubCell = mobile.GetAvailableSubCell(newCell, mobile.FromSubCell, ignoreActor);
					if (newSubCell == SubCell.Invalid)
						return null;

					path.RemoveAt(path.Count - 1);
					return (newCell, newSubCell);
				}
				else if (mobile.IsBlocking)
				{
					// If there is no way around the blocker and blocker will not move and we are blocking others, back up to let others pass.
					var newCell = mobile.GetAdjacentCell(nextCell);
					if (newCell != null && !mobile.CanEnterCell(newCell.Value, ignoreActor, BlockedByActor.All))
					{
						// Do not turn toward an occupied fallback cell and append it again on every retry.
						if (mobile.UsesRa2GroundMovement && GetType() == typeof(Move) && cellRange > 0 &&
							settledBlockerActor != null && settledBlockerActor.AppearsFriendlyTo(self) &&
							mobile.CanStayInCell(mobile.ToCell) && HasNeighborWithinCellRange(mobile.ToCell, destination.Value, cellRange))
							path.Clear();

						return null;
					}

					if (newCell != null)
					{
						var newSubCell = mobile.GetAvailableSubCell(newCell.Value, mobile.FromSubCell, ignoreActor);
						if (newSubCell == SubCell.Invalid)
							return null;

						if ((nextCell - newCell).Value.LengthSquared > 2)
							path.Add(mobile.ToCell);

						return (newCell.Value, newSubCell);
					}
				}

				return null;
			}

			ra2ReservationStartTick = null;
			hasWaited = false;
			groupArrivalBlockedStep = null;
			path.RemoveAt(path.Count - 1);

			return (nextCell, releasedTrackCell ? SubCell.FullCell : mobile.GetAvailableSubCell(nextCell, mobile.FromSubCell, ignoreActor));
		}

		bool TryResumeGroupDrive(Actor self, CPos target, bool immediate = false)
		{
			var source = mobile.ToCell;
			if (source == target)
				return false;

			var world = self.World;
			var tick = world.WorldTick;
			// RA2 1.006: GroupDrive advances per movement tick, so PathRetryInterval is 8 ticks.
			var retryInterval = Ra2PathTiming.PathRetryIntervalFrames;
			if (!immediate && tick - ra2LastPathTick < retryInterval)
				return true;

			ra2LastPathTick = tick;
			var route = ((Ra2PathFinder)mobile.PathFinder).FindGroundPath(self, source, target, BlockedByActor.All, ignoreActor);
			var close = GroupDriveCloseTo(self, target);
			if (route.Count >= 2)
			{
				var first = route[^2];
				if (Ra2PathFinder.GroupDriveOccupants(self, first, ignoreActor) == Ra2CellEntry.Temp)
				{
					if (close)
					{
						return false;
					}

					ScatterGroupDriveBlocker(self, first);
				}

				route.RemoveAt(route.Count - 1);
				path = route;
				destination = target;
				groupDrivePathFailuresLeft = 10;
				return true;
			}

			if (close)
				return false;

			if (groupDrivePathFailuresLeft == 0)
			{
				GroupDrivePathFailed = true;
				return false;
			}

			groupDrivePathFailuresLeft--;
			return true;
		}

		bool GroupDriveCloseTo(Actor self, CPos target)
		{
			const int CloseEnough = 9 * 1024 / 4;
			return (self.World.Map.CenterOfCell(target) - mobile.CenterPosition).LengthSquared < (long)CloseEnough * CloseEnough;
		}

		void ScatterGroupDriveBlocker(Actor self, CPos cell)
		{
			var actors = scratchScatterBlockers ??= new List<Actor>(8);
			actors.Clear();
			foreach (var a in self.World.ActorMap.GetActorsAt(cell))
				actors.Add(a);
			if (actors.Count == 0)
				return;

			if (actors.Count > 1)
				actors.Sort(CompareActorId);

			for (var i = 0; i < actors.Count; i++)
			{
				var actor = actors[i];
				if (actor == self || actor.Owner != self.Owner || actor.OccupiesSpace is not Mobile blocker ||
					!blocker.UsesRa2GroundMovement || blocker.IsTraitPaused || blocker.IsTraitDisabled || blocker.IsImmovable ||
					blocker.TurnToMove || blocker.FromCell != cell || blocker.ToCell != cell || blocker.ToSubCell != SubCell.FullCell)
					continue;

				var idle = actor.IsIdle && blocker.UsesRa2GroupArrival;
				var scatterableAttack = !idle ? actor.CurrentActivity as IRa2ScatterableAttack : null;
				if (!idle && scatterableAttack == null)
					continue;

				var route = FindGroupArrivalAlternate(actor, blocker, cell, null);
				if (route == null)
					continue;

				blocker.IsSettled = false;
				var scatterMove = blocker.MoveToRa2GroupDrive(route[0], new WDist(9 * 1024 / 4));
				if (idle)
					actor.QueueActivity(scatterMove);
				else
					scatterableAttack.TryQueueScatterMove(actor, scatterMove);
			}

			actors.Clear();
		}

		bool TryCompleteGroupArrival(Actor self, CPos target)
		{
			var source = mobile.ToCell;
			var world = self.World;
			var map = world.Map;
			var distance = (source - target).LengthSquared;
			var range = nearEnough.Length / 1024;
			if (!mobile.UsesRa2GroundMovement || distance == 0 || distance > range * range)
				return false;

			var flatArrival = Ra2PathFinder.UsesGroundSearch(map, source, target) &&
				map.Height[source] == map.Height[target] && map.Ramp[target] == 0;
			var expired = false;
			var checkRoute = true;
			var inReleaseWindow = true;
			if (groupArrivalWaitStart is int start)
			{
				var elapsed = world.WorldTick - start;
				var timeout = Ra2PathTiming.ToTicks(Ra2PathTiming.BlockageDelayFrames, world.Timestep);
				var retryInterval = Ra2PathTiming.ToTicks(Ra2PathTiming.PathRetryIntervalFrames, world.Timestep);
				expired = elapsed >= timeout;
				checkRoute = elapsed % retryInterval == 0;
				inReleaseWindow = elapsed <= timeout + retryInterval;
			}

			bool IsSettledFriendlyVehicle(Actor actor, CPos cell) => actor.Owner == self.Owner && actor.IsIdle &&
				actor.OccupiesSpace is Mobile other && other.UsesRa2GroundMovement &&
				other.FromCell == cell && other.ToCell == cell && other.ToSubCell == SubCell.FullCell;

			bool CanVacate(Actor actor, CPos cell) => actor.Owner == self.Owner && actor.OccupiesSpace is Mobile other &&
				other.UsesRa2GroundMovement && !other.IsTraitPaused && !other.IsTraitDisabled &&
				(other.FromCell != other.ToCell || other.IsLeaving() ||
					actor.CurrentActivity is Move { IsCanceling: false } move &&
					(move.groupArrivalTarget ?? move.destination) is CPos nextTarget && nextTarget != cell);

			bool WaitForSlot()
			{
				if (!groupArrivalWaitStart.HasValue)
				{
					groupArrivalWaitStart = world.WorldTick;
					carryoverProgress = 0;
					driveBudget = default;
					straightDriveBalance = 0;
				}

				return true;
			}

			List<CPos> FindExactRoute(CPos slot, BlockedByActor check, bool flat = false, Actor ignoredBlocker = null)
			{
				var ignored = ignoredBlocker ?? ignoreActor;
				bool CanUseCell(CPos cell) => !world.ContainsTemporaryBlocker(cell, self) &&
					(!flat || Ra2PathFinder.UsesGroundSearch(map, source, cell) && map.Height[source] == map.Height[cell] && map.Ramp[cell] == 0) &&
					(mobile.CanEnterCell(cell, ignored) || check == BlockedByActor.Immovable &&
						mobile.CanEnterCell(cell, ignored, check) && world.ActorMap.GetActorsAt(cell).All(actor => CanVacate(actor, cell)));

				bool IsUsable(List<CPos> cells) => cells.Count >= 2 && cells[0] == slot && cells[^1] == source &&
					cells.Take(cells.Count - 1).All(CanUseCell);

				var starts = new[] { source };
				var route = mobile.PathFinder.FindPathToTargetCell(self, starts, slot, check, ignoreActor: ignored);
				if (IsUsable(route))
					return route;

				// The ground search can return an approach, and the reverse search must be able to reach our own cell.
				route = mobile.PathFinder.FindPathToTargetCell(self, starts, slot, check,
					customCost: cell => cell == source || CanUseCell(cell) ? 0 : PathGraph.PathCostForInvalidPath,
					ignoreActor: ignored ?? self);
				return IsUsable(route) ? route : null;
			}

			void FollowRoute(List<CPos> route, CPos slot)
			{
				path = route.TakeWhile(cell => cell != source).ToList();
				destination = slot;
			}

			bool TryFinishAfterRelease()
			{
				// A slope is eligible only for the original final step that the pathfinder already chose.
				if (!inReleaseWindow || groupArrivalBlockedStep is not CPos refused ||
					source.Layer != 0 || refused.Layer != 0 || target.Layer != 0 || !Util.AreAdjacentCells(source, refused) ||
					!map.ContainsPlayableCell(target) || (!flatArrival && (refused != target || Math.Abs(map.Height[source] - map.Height[target]) != 1)) ||
					!mobile.CanStayInCell(target) || world.ContainsTemporaryBlocker(refused, self) ||
					mobile.Locomotor.MovementCostToEnterCell(self, source, refused, BlockedByActor.None, ignoreActor) == PathGraph.MovementCostForUnreachableCell)
					return false;

				if (groupArrivalRelease is { } pending)
				{
					var occupants = world.ActorMap.GetActorsAt(refused);
					if (occupants.Contains(pending.Blocker) && CanVacate(pending.Blocker, refused))
						return true;

					groupArrivalRelease = null;
					if (!pending.Route.Take(pending.Route.Count - 1).All(cell =>
						!world.ContainsTemporaryBlocker(cell, self) && mobile.CanEnterCell(cell, ignoreActor)))
						return false;

					FollowRoute(pending.Route, target);
					return true;
				}

				if (expired || !checkRoute)
					return false;

				if (!TryGetSingleActor(world.ActorMap.GetActorsAt(refused), out var singleBlocker) || !CanVacate(singleBlocker, refused) ||
					(!flatArrival && !((Mobile)singleBlocker.OccupiesSpace).IsLeavingCell(refused, SubCell.FullCell)))
					return false;

				var layers = world.GetCustomMovementLayers();
				var bridge = layers.Length > CustomMovementLayerType.ElevatedBridge ? layers[CustomMovementLayerType.ElevatedBridge] : null;
				if (bridge != null && (bridge.CenterOfCell(source) != WPos.Zero ||
					bridge.CenterOfCell(refused) != WPos.Zero || bridge.CenterOfCell(target) != WPos.Zero))
					return false;

				var route = refused == target ? new List<CPos> { target, source } : FindExactRoute(target, BlockedByActor.All, ignoredBlocker: singleBlocker);
				if (route == null || route[^2] != refused)
					return false;

				groupArrivalRelease = (singleBlocker, route);
				return WaitForSlot();
			}

			if (TryFinishAfterRelease())
				return true;

			if (!flatArrival || !mobile.CanStayInCell(target) || expired)
			{
				return false;
			}

			if (!checkRoute)
				return true;

			const int CloseEnough = 9 * 1024 / 4;
			var beyondCloseEnough = (map.CenterOfCell(target) - map.CenterOfCell(source)).LengthSquared >
				(long)CloseEnough * CloseEnough;

			var blockers = world.ActorMap.GetActorsAt(target);
			if (!blockers.Any())
			{
				var route = FindExactRoute(target, BlockedByActor.All);
				if (route != null)
				{
					WaitForSlot();
					FollowRoute(route, target);
					return true;
				}

				if (FindExactRoute(target, BlockedByActor.Immovable) != null)
					return WaitForSlot();

				// A refused step is eligible only if moving its blocker opens the assigned slot.
				if (!beyondCloseEnough || groupArrivalBlockedStep is not CPos step ||
					!Util.AreAdjacentCells(source, step) || !Ra2PathFinder.UsesFlatGroundStep(map, source, step))
				{
					return false;
				}

				if (!TryGetSingleActor(world.ActorMap.GetActorsAt(step), out var blocker) || !IsSettledFriendlyVehicle(blocker, step))
					return false;
				var clearRoute = FindExactRoute(target, BlockedByActor.All, ignoredBlocker: blocker);
				return clearRoute != null && clearRoute.Contains(step) &&
					TryDisplaceGroupArrivalBlocker(blocker, step, clearRoute) && WaitForSlot();
			}

			if (blockers.All(actor => CanVacate(actor, target)))
				return WaitForSlot();

			if (map.Ramp[source] != 0 || !blockers.All(actor => IsSettledFriendlyVehicle(actor, target)))
				return false;

			var alternateRoute = beyondCloseEnough ? FindGroupArrivalAlternate(self, mobile, target, source) : null;
			if (alternateRoute == null && FindPreviousGroupArrivalStep(self, target, source, IsSettledFriendlyVehicle, beyondCloseEnough) is CPos alternate)
				alternateRoute = FindExactRoute(alternate, BlockedByActor.All, flat: true);
			if (alternateRoute == null)
			{
				return false;
			}

			FollowRoute(alternateRoute, alternateRoute[0]);
			groupArrivalTarget = null;
			return true;
		}

		bool TryDisplaceGroupArrivalBlocker(Actor blocker, CPos step, List<CPos> clearRoute)
		{
			if (blocker.OccupiesSpace is not Mobile blockerMobile || !blockerMobile.IsSettled ||
				blockerMobile.IsTraitDisabled || blockerMobile.IsTraitPaused || blockerMobile.IsImmovable ||
				!GroupArrivalOrders.TryGetValue(blocker, out var previous) || previous.startTicks != startTicks ||
				!previous.groupArrivalCompleted || previous.groupArrivalDisplaced || previous.NextActivity != null)
				return false;

			var route = FindGroupArrivalAlternate(blocker, blockerMobile, step, null);
			if (route == null || clearRoute.Contains(route[0]))
				return false;

			previous.groupArrivalDisplaced = true;
			groupArrivalBlockedStep = null;
			blockerMobile.IsSettled = false;
			blocker.QueueActivity(new Move(blocker, _ => route));
			return true;
		}

		CPos? FindPreviousGroupArrivalStep(Actor self, CPos target, CPos source,
			Func<Actor, CPos, bool> isSettledFriendlyVehicle, bool beyondCloseEnough)
		{
			if (!beyondCloseEnough && !Util.AreAdjacentCells(source, target))
				return null;

			var map = self.World.Map;
			CPos? slot = null;
			foreach (var direction in GroupArrivalRing(1))
			{
				var cell = target + direction;
				if (!Ra2PathFinder.UsesGroundSearch(map, target, cell) || map.Height[target] != map.Height[cell] || map.Ramp[cell] != 0 ||
					mobile.Locomotor.MovementCostForCell(cell) == PathGraph.MovementCostForUnreachableCell || !mobile.CanStayInCell(cell))
					return null;

				if (cell == source)
					continue;

				var occupants = self.World.ActorMap.GetActorsAt(cell);
				if (occupants.Any())
				{
					if (!occupants.All(actor => isSettledFriendlyVehicle(actor, cell)))
						return null;

					continue;
				}

				if (slot is CPos previous)
				{
					if (!beyondCloseEnough)
						return null;
					if ((previous - source).LengthSquared <= (cell - source).LengthSquared)
						continue;
				}

				slot = cell;
			}

			return slot is CPos alternate && (beyondCloseEnough || Util.AreAdjacentCells(source, alternate)) ? slot : null;
		}

		// Nearby_Location visits both rows left to right, then the two interior columns.
		static IEnumerable<CVec> GroupArrivalRing(int ring)
		{
			for (var x = -ring; x <= ring; x++)
			{
				yield return new CVec(x, -ring);
				yield return new CVec(x, ring);
			}

			for (var y = 1 - ring; y < ring; y++)
			{
				yield return new CVec(-ring, y);
				yield return new CVec(ring, y);
			}
		}

		internal static CPos? FindClassicNearbyCell(Actor actor, Mobile mover, CPos seed)
		{
			var route = FindGroupArrivalAlternate(actor, mover, seed, actor.Location);
			return route is { Count: > 0 } ? route[0] : null;
		}

		static List<CPos> FindGroupArrivalAlternate(Actor actor, Mobile mover, CPos seed, CPos? reference)
		{
			var world = actor.World;
			var map = world.Map;
			var source = mover.ToCell;
			var layers = world.GetCustomMovementLayers();
			var bridge = layers.Length > CustomMovementLayerType.ElevatedBridge ? layers[CustomMovementLayerType.ElevatedBridge] : null;
			bool HasBridge(CPos c) => bridge != null && bridge.CenterOfCell(c) != WPos.Zero;
			if (!map.Height.Contains(source) || !map.Height.Contains(seed) || HasBridge(source) || HasBridge(seed))
				return null;

			var accepted = 0;
			var direct = new List<CPos>();
			var indirect = new List<CPos>();
			void Consider(CPos cell)
			{
				if (accepted == 24 || cell == source || !map.ContainsPlayableCell(cell) || HasBridge(cell) ||
					Math.Abs(map.Height[cell] - map.Height[seed]) > 1 || !mover.CanStayInCell(cell) ||
					mover.Locomotor.MovementCostForCell(cell) == PathGraph.MovementCostForUnreachableCell ||
					world.ActorMap.GetActorsAt(cell).Any())
					return;

				accepted++;
				// The native centre projection probes from the far diagonal toward the candidate.
				for (var offset = 1528; offset >= 0; offset -= 8)
				{
					var step = (128 + offset) / 256;
					var probe = cell + new CVec(step, step);
					if (step == 0)
					{
						direct.Add(cell);
						return;
					}

					if (map.Height.Contains(probe) &&
						128 + offset - (map.Height[probe] - map.Height[cell]) * 128 < 256)
						break;
				}

				indirect.Add(cell);
			}

			for (var ring = 1; ring < 32 && direct.Count == 0 && accepted < 24; ring++)
				foreach (var offset in GroupArrivalRing(ring))
				{
					Consider(seed + offset);
					if (accepted == 24)
						break;
				}

			var pool = direct.Count > 0 ? direct : indirect;
			if (pool.Count == 0)
				return null;

			CPos slot;
			if (reference is CPos from)
			{
				slot = pool[0];
				var bestDistSq = (slot - from).LengthSquared;
				for (var i = 1; i < pool.Count; i++)
				{
					var dSq = (pool[i] - from).LengthSquared;
					if (dSq < bestDistSq)
					{
						bestDistSq = dSq;
						slot = pool[i];
					}
				}
			}
			else
				slot = pool[(int)((uint)world.WorldTick % (uint)pool.Count)];
			if (reference.HasValue && (map.CenterOfCell(slot) - map.CenterOfCell(seed)).LengthSquared >=
				(map.CenterOfCell(source) - map.CenterOfCell(seed)).LengthSquared)
				return null;

			bool CanUse(CPos cell) => cell.Layer == 0 && !HasBridge(cell) && !world.ContainsTemporaryBlocker(cell, actor);
			bool IsUsable(List<CPos> route)
			{
				if (route.Count < 2 || route[0] != slot || route[^1] != source)
					return false;

				for (var i = route.Count - 2; i >= 0; i--)
					if (!CanUse(route[i]) || mover.Locomotor.MovementCostToEnterCell(actor, route[i + 1], route[i],
						BlockedByActor.All, actor) == PathGraph.MovementCostForUnreachableCell)
						return false;

				return true;
			}

			var starts = new[] { source };
			var path = mover.PathFinder.FindPathToTargetCell(actor, starts, slot, BlockedByActor.All);
			if (IsUsable(path))
				return path;

			path = mover.PathFinder.FindPathToTargetCell(actor, starts, slot, BlockedByActor.All,
				customCost: cell => CanUse(cell) ? 0 : PathGraph.PathCostForInvalidPath, ignoreActor: actor);
			return IsUsable(path) ? path : null;
		}

		bool TrySpreadRallyPoint(Actor self)
		{
			var map = self.World.Map;
			if (!mobile.UsesRa2GroundMovement || GetType() != typeof(Move) || nearEnough.Length < 1024 ||
				rallyPoint is not CPos target || !Ra2PathFinder.UsesGroundSearch(map, mobile.ToCell, target))
				return false;

			var reservations = RallyReservations.GetOrCreateValue(self.World);
			var claimed = new HashSet<CPos>();
			if (reservations.TryGetValue(target, out var entries))
			{
				entries.RemoveWhere(entry =>
					!entry.Actor.IsInWorld || entry.Activity.IsCanceling || entry.Activity.rallySlot == null ||
					entry.Actor.CurrentActivity?.ActivitiesImplementing<Move>().Contains(entry.Activity) != true);

				foreach (var (actor, move) in entries)
					if (actor != self && move.rallySlot is CPos slot && actor.AppearsFriendlyTo(self))
						claimed.Add(slot);
			}

			HashSet<CPos> possibleStarts = null;
			var checkedReachability = false;
			// Fill available rings around the rally point, rather than stopping along a connected queue.
			for (var radius = 0; radius <= map.Grid.MaximumTileSearchRange; radius++)
			{
				var cells = map.FindTilesInAnnulus(target, radius, radius)
					.Where(c => !claimed.Contains(c) && map.ContainsPlayableCell(c) && map.Height[c] == map.Height[target] &&
						(c == mobile.ToCell || mobile.CanEnterCell(c, ignoreActor)) && mobile.CanStayInCell(c)).ToList();
				if (cells.Count == 0)
					continue;

				List<CPos> route;
				// The reverse search must not treat our occupied source as a blocker.
				mobile.RemoveInfluence();
				try
				{
					if (possibleStarts != null && !cells.Exists(possibleStarts.Contains))
					{
						continue;
					}
					route = mobile.PathFinder.FindPathToTargetCells(self, mobile.ToCell, cells,
						BlockedByActor.Stationary, ignoreActor: ignoreActor);
					if (route.Count == 0 && !checkedReachability)
					{
						checkedReachability = true;
						possibleStarts = FindRallyStarts(self, mobile.ToCell);
					}
				}
				finally
				{
					mobile.AddInfluence();
				}
				if (route.Count == 0)
					continue;

				path = TakeUntilCell(route, mobile.ToCell);
				destination = path.Count > 0 ? path[0] : mobile.ToCell;
				rallySlot = destination;
				if (!IsCanceling)
				{
					if (!reservations.TryGetValue(target, out entries))
						reservations.Add(target, entries = new());

					entries.Add((self, this));
				}

				return true;
			}

			return false;
		}

		HashSet<CPos> FindRallyStarts(Actor self, CPos origin)
		{
			const int CellLimit = 256;
			if (origin.Layer != 0)
				return null;

			var starts = new HashSet<CPos> { origin };
			var connected = new List<CPos> { origin };
			var locomotor = mobile.Locomotor;
			var layers = self.World.GetCustomMovementLayers();
			for (var i = 0; i < connected.Count; i++)
			{
				var cell = connected[i];
				foreach (var layer in layers)
					if (layer != null && layer.EnabledForLocomotor(locomotor.Info) &&
						layer.ExitMovementCost(locomotor.Info, cell) != PathGraph.MovementCostForUnreachableCell)
						return null;

				foreach (var direction in CVec.Directions)
				{
					var neighbor = cell + direction;
					// An initial cell can leave even if another cell cannot enter it.
					if (!starts.Add(neighbor) || locomotor.MovementCostToEnterCell(self, neighbor, neighbor,
						BlockedByActor.Stationary, ignoreActor) == PathGraph.MovementCostForUnreachableCell)
						continue;
					if (connected.Count == CellLimit)
						return null;

					connected.Add(neighbor);
				}
			}

			// Ignoring direction can only add possible paths. Reject rings outside a fully explored pocket.
			return starts;
		}

		bool CanSettleAtCrowdedDestination(Actor self, CPos nextCell)
		{
			if (!mobile.UsesRa2GroundMovement || rallyPoint.HasValue || GetType() != typeof(Move) || nearEnough.Length < 1024 ||
				destination is not CPos target || !Ra2PathFinder.UsesGroundSearch(self.World.Map, mobile.ToCell, target) ||
				!mobile.CanStayInCell(mobile.ToCell))
				return false;

			var world = self.World;
			bool OccupiedByStationaryFriends(CPos cell)
			{
				if (!world.Map.ContainsPlayableCell(cell) || world.Map.Height[cell] != world.Map.Height[mobile.ToCell])
					return false;

				var occupied = false;
				foreach (var actor in world.ActorMap.GetActorsAt(cell))
				{
					if (actor == self || actor == ignoreActor)
						continue;
					if (actor.OccupiesSpace is not Mobile other || !other.UsesRa2GroundMovement ||
						!actor.AppearsFriendlyTo(self) || other.FromCell != cell || other.ToCell != cell ||
						other.ToSubCell != SubCell.FullCell)
						return false;
					occupied = true;
				}

				return occupied;
			}

			var destinationCells = new HashSet<CPos>();
			if (OccupiedByStationaryFriends(target))
				destinationCells.Add(target);
			else
				foreach (var direction in CVec.Directions)
				{
					var adjacent = target + direction;
					if (OccupiedByStationaryFriends(adjacent))
						destinationCells.Add(adjacent);
				}

			if (destinationCells.Count == 0 || !OccupiedByStationaryFriends(nextCell))
				return false;

			// A blocked-goal search may end in an empty pocket beside the occupied destination.
			var visited = new HashSet<CPos> { nextCell };
			var pending = new Queue<CPos>();
			pending.Enqueue(nextCell);
			while (pending.Count > 0)
			{
				var cell = pending.Dequeue();
				if (destinationCells.Contains(cell))
					return true;

				foreach (var direction in CVec.Directions)
				{
					var adjacent = cell + direction;
					if (visited.Add(adjacent) && OccupiedByStationaryFriends(adjacent))
						pending.Enqueue(adjacent);
				}
			}

			return false;
		}

		Actor FirstMobileBlocker(Actor self, CPos cell, bool settled = false)
		{
			var actors = self.World.ActorMap.GetActorsAt(cell);
			if (!mobile.UsesRa2GroundMovement)
				return actors.FirstOrDefault(a => a.OccupiesSpace is Mobile other && (!settled || other.IsSettled));

			// Temporary remove/add influence during a search can reorder this cell's occupants.
			Actor first = null;
			foreach (var actor in actors)
				if (actor.OccupiesSpace is Mobile other && (!settled || other.IsSettled) &&
					(first == null || actor.ActorID < first.ActorID))
					first = actor;
			return first;
		}

		Mobile Ra2DriveLeader(Actor self, CPos cell)
		{
			var world = self.World;
			var map = world.Map;
			var from = mobile.ToCell;
			var step = cell - from;
			if (mobile.Info.Ra2DriveSpeed == 0 ||
				!mobile.UsesRa2GroundMovement ||
				mobile.ToSubCell != SubCell.FullCell ||
				!Ra2PathFinder.UsesFlatGroundStep(map, from, cell) ||
				!mobile.CanEnterCell(cell, ignoreActor, BlockedByActor.None))
				return null;

			Mobile leader = null;
			foreach (var other in world.ActorMap.GetActorsAt(cell))
			{
				if (other == self || other == ignoreActor)
					continue;

				if (leader != null || other.Owner != self.Owner || other.OccupiesSpace is not Mobile candidate ||
					candidate.ToSubCell != SubCell.FullCell ||
					candidate.IsTraitDisabled || candidate.IsTraitPaused || candidate.IsImmovable)
					return null;

				var cardinalAccelerationFollow = step.LengthSquared == 1 &&
					!mobile.Info.Ra2DriveAccelerates && candidate.Info.Ra2DriveAccelerates;
				var onward = cell + step;
				if (candidate.IsLeavingCell(cell, SubCell.FullCell))
				{
					if (!candidate.HasIncomingFullCellReservation(onward) ||
						!Ra2PathFinder.UsesFlatGroundStep(map, cell, onward))
						return null;

					if (!cardinalAccelerationFollow)
					{
						// A matching Drive vehicle can follow a straight departure as soon as its next cell is reserved.
						if (GetType() != typeof(Move) || other.CurrentActivity?.GetType() != typeof(Move) ||
							!candidate.UsesRa2GroundMovement || candidate.Info.Ra2DriveSpeed == 0)
							return null;

						var budget = mobile.Ra2MovementBudgetForCell(cell);
						if (budget <= 0 || budget != candidate.Ra2MovementBudgetForCell(onward))
							return null;
					}
				}
				else if (!cardinalAccelerationFollow || cell != destination || candidate.ToCell != cell || !candidate.CurrentMovementTypes.HasMovementType(MovementType.Horizontal) ||
					candidate.Facing != map.FacingBetween(from, cell, candidate.Facing))
					return null;

				leader = candidate;
			}

			return leader;
		}

		void RetryRa2Reservation(Actor self, Ra2PathFinder finder, CPos blockedCell)
		{
			var tick = self.World.WorldTick;
			var timestep = self.World.Timestep;
			var groundGroup = UsesGroupDriveTrack && UsesGroundGroupDrive(self.World, mobile.ToCell, blockedCell);
			// RA2 1.006: GroupDrive moves per tick, so PathRetryInterval (8) and
			// BlockageDelay (60) are counted in movement ticks rather than scaled down at 40ms.
			var retryInterval = groundGroup
				? Ra2PathTiming.PathRetryIntervalFrames
				: Ra2PathTiming.ToTicks(Ra2PathTiming.PathRetryIntervalFrames, timestep);
			var blockageDelay = groundGroup
				? Ra2PathTiming.BlockageDelayFrames
				: Ra2PathTiming.ToTicks(Ra2PathTiming.BlockageDelayFrames, timestep);

			ra2ReservationStartTick ??= tick;
			if (tick - ra2LastPathTick < retryInterval)
			{
				return;
			}

			ra2LastPathTick = tick;
			var expired = tick - ra2ReservationStartTick.Value >= blockageDelay;
			var navCell = groundGroup ? groupDriveTarget : destination;
			var reservationCost = expired ? 1000 : 4;
			// RA2 1.006 Path_TrafficCells:
			// before BlockageDelay expires, mode 1 only avoids a blocker of a DIFFERENT type that is SLOWER than self.
			if (!expired && groundGroup)
			{
				var mySpeed = mobile.Ra2DriveBaseBudget;
				var hasSlowerDifferentType = false;
				foreach (var other in self.World.ActorMap.GetActorsAt(blockedCell))
				{
					if (other == self || other == ignoreActor)
						continue;

					if (other.Info != self.Info && other.OccupiesSpace is Mobile otherMobile &&
						otherMobile.Ra2DriveBaseBudget > 0 && otherMobile.Ra2DriveBaseBudget < mySpeed)
					{
						hasSlowerDifferentType = true;
						break;
					}
				}

				if (!hasSlowerDifferentType)
					reservationCost = 1;
			}

			var alternative = useRa2DirectRepath && navCell is CPos target
				&& Ra2PathFinder.UsesGroundSearch(self.World.Map, mobile.ToCell, target)
				? TrimUntilCellInPlace(finder.FindGroundPath(self, mobile.ToCell, target, BlockedByActor.All, ignoreActor, reservationCost), mobile.ToCell)
				: EvalPath(BlockedByActor.All);

			if (alternative.Count > 0 && (groundGroup || mobile.CanEnterCell(alternative[^1], ignoreActor)))
			{
				path = alternative;
				if (!groundGroup)
					ra2ReservationStartTick = null;
			}
		}

		protected override void OnLastRun(Actor self)
		{
			ReleaseRallyReservation(self);
			path = null;
		}

		protected override void OnActorDispose(Actor self)
		{
			// Actor.Dispose schedules removal after this callback. Release after that frame-end task runs.
			if (rallySlot.HasValue)
				self.World.AddFrameEndTask(w => w.AddFrameEndTask(_ => ReleaseRallyReservation(self)));
		}

		void ReleaseRallyReservation(Actor self)
		{
			if (!rallySlot.HasValue)
				return;

			rallySlot = null;
			var reservations = RallyReservations.GetOrCreateValue(self.World);
			var target = rallyPoint.Value;
			if (reservations.TryGetValue(target, out var entries) && entries.Remove((self, this)) && entries.Count == 0)
				reservations.Remove(target);
		}

		static bool CellIsEvacuating(Actor self, CPos cell)
		{
			foreach (var actor in self.World.ActorMap.GetActorsAt(cell))
			{
				if (actor.OccupiesSpace is not Mobile move || move.IsTraitDisabled || !move.IsLeaving())
					return false;
			}

			return true;
		}

		public override void Cancel(Actor self, bool keepQueue = false)
		{
			Cancel(self, keepQueue, false);
		}

		public void Cancel(Actor self, bool keepQueue, bool forceClearPath)
		{
			// We need to clear the path here in order to prevent MovePart queueing new instances of itself
			// when the unit is making a turn.
			if (path != null && (forceClearPath || mobile.CanStayInCell(mobile.ToCell)))
				path.Clear();

			base.Cancel(self, keepQueue);
			if (IsCanceling || State == ActivityState.Done)
				ReleaseRallyReservation(self);
		}

		internal bool TryReuseForRepeatedRa2MoveOrder(Actor self, CPos targetCell, bool groupArrival, bool groupDrive)
		{
			// RA2 returns early when
			// dest == NavCom and path reset flag is clear, keeping FootClass::Path, PathDelay, BlockagePathTimer,
			// and active locomotor progress intact. EventClass::Execute still
			// clears FootClass::NavQueue before calling Assign_Destination, so queued follow-up activities are cleared.
			if (IsCanceling || State == ActivityState.Done || groupArrivalCompleted)
				return false;

			if (GetType() != typeof(Move) || rallyPoint.HasValue || ignoreActor != null)
				return false;

			if (orderedDestination != targetCell)
				return false;

			if (groupArrivalTarget.HasValue != groupArrival || useRa2GroupDrive != groupDrive)
				return false;

			NextActivity?.Cancel(self);
			return true;
		}

		public override IEnumerable<Target> GetTargets(Actor self)
		{
			if (path != null)
				return Enumerable.Reverse(path).Select(c => Target.FromCell(self.World, c));
			if (destination != null)
				return new Target[] { Target.FromCell(self.World, destination.Value) };
			return Target.None;
		}

		public override bool TargetsActor(Actor self, Actor target)
		{
			// Move.GetTargets only yields Terrain cell targets or Target.None.
			return false;
		}

		public override IEnumerable<TargetLineNode> TargetLineNodes(Actor self)
		{
			// destination might be initialized with null, but will be set in a subsequent tick
			if (targetLineColor != null && destination != null)
				yield return new TargetLineNode(Target.FromCell(self.World, destination.Value), targetLineColor.Value);
		}

		bool IsStraightDrivePath(Map map, CPos from, CPos next)
		{
			if (checkedDrivePath == path)
				return straightDrivePath;

			checkedDrivePath = path;
			var height = map.Height[from];
			var direction = next - from;
			foreach (var cell in Enumerable.Reverse(path))
			{
				if (cell.Layer != 0 || cell - next != direction || map.Height[cell] != height || map.Ramp[cell] != 0)
					return straightDrivePath = false;

				next = cell;
			}

			return straightDrivePath = true;
		}

		sealed class HoverCell : Activity
		{
			const int SteeringTurnRate = 10 * 256;
			const int CellSize = 256;
			const int AxisScale = 724;

			readonly Move move;
			readonly IRa2HoverSteering steering;
			readonly CPos fromCell;
			readonly CPos toCell;
			readonly int2 origin;
			readonly int2 target;
			readonly WPos center;
			readonly WAngle north;
			readonly int facingSign;
			int2 position;
			int desiredBearing;
			int previousBearing;
			int turnStart;
			int turnDuration;
			bool entered;

			public HoverCell(Move move, IRa2HoverSteering steering, Map map)
			{
				this.move = move;
				this.steering = steering;
				var mobile = move.mobile;
				fromCell = mobile.FromCell;
				toCell = mobile.ToCell;
				origin = new int2((fromCell.X + 1) * CellSize + CellSize / 2, (fromCell.Y + map.MapSize.X) * CellSize + CellSize / 2);
				target = ToLeptons(toCell);
				center = map.CenterOfCell(fromCell);
				var offset = mobile.CenterPosition - center;
				position = origin + new int2((int)Math.Round((offset.X + offset.Y) * (CellSize / 2.0 / AxisScale)),
					(int)Math.Round((offset.Y - offset.X) * (CellSize / 2.0 / AxisScale)));
				north = map.FacingBetween(fromCell, fromCell + new CVec(0, -1), WAngle.Zero);
				var northEast = map.FacingBetween(fromCell, fromCell + new CVec(1, -1), north);
				facingSign = (northEast - north).Angle < 512 ? 1 : -1;
				desiredBearing = steering.Bearing(target - position);
				IsInterruptible = false;
			}

			int2 ToLeptons(CPos c) => origin + new int2((c.X - fromCell.X) * CellSize, (c.Y - fromCell.Y) * CellSize);

			int BearingAt(int tick)
			{
				var remaining = turnDuration - (tick - turnStart);
				return remaining <= 0 ? desiredBearing :
					(desiredBearing - unchecked((short)(desiredBearing - previousBearing)) / turnDuration * remaining) & 0xffff;
			}

			public override bool Tick(Actor self)
			{
				var tick = self.World.WorldTick;
				if (move.lastMovePartCompletedTick == tick)
					return false;

				var mobile = move.mobile;
				var acceleration = mobile.Acceleration;
				var delta = target - position;
				var desired = delta == int2.Zero ? desiredBearing : steering.Bearing(delta);
				var bearing = BearingAt(tick);
				if (desiredBearing != desired)
				{
					previousBearing = bearing;
					desiredBearing = desired;
					turnStart = tick;
					turnDuration = Math.Abs((int)unchecked((short)(desired - bearing))) / SteeringTurnRate;
					bearing = BearingAt(tick);
				}

				var stopping = acceleration.IsStopping;
				var goal = !stopping && move.destination is CPos destination ? ToLeptons(destination) : target;
				var near = steering.Distance(goal - position) < CellSize;
				var straight = !stopping && move.path.Count > 0 && move.path[^1] - toCell == toCell - fromCell;
				var targetPercent = Math.Abs((int)unchecked((short)(bearing - desired))) > 8192 ? 0 :
					near ? (straight ? 75 : 50) : 100;
				var budget = acceleration.AdvanceReferenceHover(self.World.Timestep, mobile.ApplyGroundSpeedModifiers(steering.ReferenceBudget), targetPercent);
				var reached = steering.Distance(delta) <= budget;
				var next = steering.Advance(position, bearing, budget);
				var offset = next - origin;
				var pos = center + new WVec((offset.X - offset.Y) * AxisScale >> 8, (offset.X + offset.Y) * AxisScale >> 8, 0);
				var cell = self.World.Map.CellContaining(pos);
				if (cell != fromCell && cell != toCell && !mobile.CanEnterCell(cell, move.ignoreActor))
				{
					// Prevent permanent deadlock when a wide Hover turn arc clips an adjacent blocked cell
					// (e.g. trees, shore cliff, bridge ramp, or neighboring hovercraft): steer directly along
					// the valid fromCell -> toCell corridor instead of stalling with IsInterruptible = false.
					var directBudget = Math.Max(budget, Math.Min(steering.ReferenceBudget, Math.Max(1, steering.Distance(delta))));
					var directNext = steering.Advance(position, desired, directBudget);
					var directOffset = directNext - origin;
					var directPos = center + new WVec((directOffset.X - directOffset.Y) * AxisScale >> 8, (directOffset.X + directOffset.Y) * AxisScale >> 8, 0);
					var directCell = self.World.Map.CellContaining(directPos);
					if (directCell == fromCell || directCell == toCell || mobile.CanEnterCell(directCell, move.ignoreActor))
					{
						next = directNext;
						pos = directPos;
						cell = directCell;
						bearing = desired;
						previousBearing = desired;
						desiredBearing = desired;
						turnDuration = 0;
						reached = steering.Distance(target - next) <= directBudget;
					}
					else
					{
						// Tight diagonal corner between two obstacles: step straight to the toCell center.
						var toCenter = self.World.Map.CenterOfCell(toCell);
						var moveVec = toCenter - mobile.CenterPosition;
						var stepLen = Math.Max(1, directBudget * AxisScale >> 8);
						if (moveVec.HorizontalLength <= stepLen)
						{
							next = target;
							pos = toCenter;
							cell = toCell;
							reached = true;
						}
						else
						{
							pos = mobile.CenterPosition + new WVec(
								moveVec.X * stepLen / moveVec.HorizontalLength,
								moveVec.Y * stepLen / moveVec.HorizontalLength,
								0);
							var snappedOffset = pos - center;
							next = origin + new int2(
								(int)Math.Round((snappedOffset.X + snappedOffset.Y) * (CellSize / 2.0 / AxisScale)),
								(int)Math.Round((snappedOffset.Y - snappedOffset.X) * (CellSize / 2.0 / AxisScale)));
							cell = self.World.Map.CellContaining(pos);
							reached = steering.Distance(target - next) <= directBudget;
						}

						bearing = desired;
						previousBearing = desired;
						desiredBearing = desired;
						turnDuration = 0;
					}
				}

				position = next;
				mobile.SetCenterPosition(self, pos);
				mobile.Facing = new WAngle(north.Angle + facingSign * (bearing >> 6));
				if (!entered && (cell == toCell || reached))
				{
					mobile.EnteringCell(self);
					mobile.SetLocation(toCell, mobile.ToSubCell, toCell, mobile.ToSubCell);
					entered = true;
				}

				if (!reached)
					return false;

				move.lastMovePartCompletedTick = tick;
				mobile.FinishedMoving(self);
				return true;
			}
		}

		sealed class StraightDriveCell : Activity
		{
			readonly Move move;
			readonly CPos fromCell;
			readonly CPos toCell;
			readonly WPos from;
			readonly WPos to;
			readonly CVec direction;
			Ra2StraightDriveTrack track;
			bool entered;

			public StraightDriveCell(Move move, Map map)
			{
				this.move = move;
				fromCell = move.mobile.FromCell;
				toCell = move.mobile.ToCell;
				from = map.CenterOfCell(fromCell);
				to = map.CenterOfCell(toCell);
				direction = toCell - fromCell;
				track = new Ra2StraightDriveTrack(move.straightDriveBalance);
				IsInterruptible = false;
			}

			public override bool Tick(Actor self)
			{
				var mobile = move.mobile;
				var acceleration = mobile.Acceleration;
				var map = self.World.Map;
				var destination = move.destination.Value - fromCell;
				var dx = destination.X * 256 - direction.X * track.Position;
				var dy = destination.Y * 256 - direction.Y * track.Position;
				var near = (long)dx * dx + (long)dy * dy < 500 * 500;
				var terrain = acceleration.DriveTerrainSpeed(mobile, map, downhill: false);
				var budget = acceleration.AdvanceMovement(self, mobile.Ra2SpeedBeforeTerrain(useDriveBudget: true), terrain, near);
				// A second track acquired in the same tick advances the speed state but only spends the previous track's balance.
				if (move.lastMovePartCompletedTick == self.World.WorldTick)
					budget = 0;

				var reached = track.Advance(budget);
				mobile.SetCenterPosition(self, WPos.Lerp(from, to, track.Position, 256));

				if (!entered && track.Position >= 128)
				{
					mobile.EnteringCell(self);
					mobile.SetLocation(toCell, mobile.ToSubCell, toCell, mobile.ToSubCell);
					entered = true;
				}

				if (!reached)
					return false;

				move.straightDriveBalance = track.Balance;
				move.lastMovePartCompletedTick = self.World.WorldTick;
				mobile.FinishedMoving(self);
				return true;
			}
		}

		sealed class GroupDriveCell : Activity, Ra2GroupDriveTrack.IPointVisitor
		{
			readonly Move move;
			readonly CPos end;
			readonly WPos anchor;
			Ra2GroupDriveTrack track;
			CPos? middle;
			bool sourceHeld = true;
			Actor actor;

			public GroupDriveCell(Move move, Ra2GroupDriveTrack track, CPos? middle, CPos end, WPos anchor)
			{
				this.move = move;
				this.track = track;
				this.middle = middle;
				this.end = end;
				this.anchor = anchor;
				IsInterruptible = false;
			}

			void Ra2GroupDriveTrack.IPointVisitor.Visit(CVec point, int ordinal, WAngle facing)
			{
				var mobile = move.mobile;
				if (ordinal >= 0)
				{
					sourceHeld = false;
					mobile.Facing = facing;
					if (ordinal == track.ReleaseOrdinal)
						middle = null;
				}

				var body = end + Ra2GroupDriveTrack.CellOffset(point);
				if (body == end && mobile.FromCell != end)
					mobile.EnteringCell(actor);

				mobile.SetGroupDriveLocation(body, end, middle, sourceHeld);
				mobile.SetCenterPosition(actor, anchor + new WVec(((point.X - point.Y) * 724) >> 8, ((point.X + point.Y) * 724) >> 8, 0));
			}

			public override bool Tick(Actor self)
			{
				actor = self;
				var mobile = move.mobile;
				var map = self.World.Map;
				var budget = 0;
				if (move.lastMovePartCompletedTick != self.World.WorldTick)
				{
					var remaining = map.CenterOfCell(move.destination.Value) - mobile.CenterPosition;
					if (mobile.Acceleration is AccelerationModifier acceleration)
					{
						var near = remaining.LengthSquared < acceleration.SlowdownDistance * acceleration.SlowdownDistance;
						var terrain = acceleration.DriveTerrainSpeed(mobile, map, downhill: false);
						budget = acceleration.AdvanceMovement(self, mobile.Ra2SpeedBeforeTerrain(useDriveBudget: true), terrain, near);
					}
					else
					{
						budget = mobile.Ra2MovementBudgetForCell(end);
						if (mobile.Info.Ra2DriveAccelerates)
						{
							const int SlowdownDistance = 4 * 500;
							budget = move.driveBudget.Accelerate(budget, mobile.Ra2DriveBaseBudget,
								remaining.LengthSquared < SlowdownDistance * SlowdownDistance);
						}
					}
				}

				if (!track.Advance(budget, this))
					return false;

				if (mobile.FromCell != end)
					mobile.EnteringCell(self);
				mobile.SetPosition(self, end);
				move.groupDriveBalance = track.Balance;
				move.lastMovePartCompletedTick = self.World.WorldTick;
				return true;
			}
		}

		abstract class MovePart : Activity
		{
			protected readonly Move Move;
			protected readonly WPos From, To;
			protected readonly WAngle FromFacing, ToFacing;
			protected readonly WRot? FromTerrainOrientation, ToTerrainOrientation;
			protected readonly bool EnableArc;
			protected readonly WPos ArcCenter;
			protected readonly int ArcFromLength;
			protected readonly WAngle ArcFromAngle;
			protected readonly int ArcToLength;
			protected readonly WAngle ArcToAngle;
			protected int Distance;
			protected readonly bool MovingOnGroundLayer;
			protected readonly bool TurnsWhileMoving;
			readonly int terrainOrientationMargin;
			protected bool UseDriveBudget;
			readonly bool diagonalTrack;
			protected readonly bool ArcPart;
			protected int progress;
			WPos[] budgetArcPoints;
			int[] budgetArcDistances;

			protected MovePart(Move move, WPos from, WPos to, WAngle fromFacing, WAngle toFacing,
				WRot? fromTerrainOrientation, WRot? toTerrainOrientation, int terrainOrientationMargin,
				int carryoverProgress, bool shouldArc, bool movingOnGroundLayer)
			{
				Move = move;
				From = from;
				To = to;
				FromFacing = fromFacing;
				ToFacing = toFacing;
				FromTerrainOrientation = fromTerrainOrientation;
				ToTerrainOrientation = toTerrainOrientation;
				progress = carryoverProgress;
				Distance = (to - from).Length;
				this.terrainOrientationMargin = Math.Min(terrainOrientationMargin, Distance / 2);
				MovingOnGroundLayer = movingOnGroundLayer;

				IsInterruptible = false; // See comments in Move.Cancel()

				TurnsWhileMoving = move.mobile.Info.TurnsWhileMoving;

				ArcPart = shouldArc;
				diagonalTrack = !ArcPart && (from.X == to.X || from.Y == to.Y);

				// Calculate an elliptical arc that joins from and to
				if (shouldArc)
				{
					// The center of rotation is where the normal vectors cross
					var u = new WVec(1024, 0, 0).Rotate(WRot.FromYaw(fromFacing));
					var v = new WVec(1024, 0, 0).Rotate(WRot.FromYaw(toFacing));

					// Make sure that u and v aren't parallel, which may happen due to rounding
					// in WVec.Rotate if delta is close but not necessarily equal to 0 or 512
					if (v.X * u.Y != v.Y * u.X)
					{
						var w = from - to;
						var s = (v.Y * w.X - v.X * w.Y) * 1024 / (v.X * u.Y - v.Y * u.X);
						var x = from.X + s * u.X / 1024;
						var y = from.Y + s * u.Y / 1024;

						ArcCenter = new WPos(x, y, 0);
						ArcFromLength = (ArcCenter - from).HorizontalLength;
						ArcFromAngle = (ArcCenter - from).Yaw;
						ArcToLength = (ArcCenter - to).HorizontalLength;
						ArcToAngle = (ArcCenter - to).Yaw;
						EnableArc = true;
					}
				}
			}

			protected override void OnFirstRun(Actor self)
			{
				var mobile = Move.mobile;
				var world = self.World;
				var map = world.Map;
				if (mobile.Ra2DriveBaseBudget == 0 || !mobile.UsesRa2GroundMovement || Move.GetType() != typeof(Move) ||
					map.Grid.Type != MapGridType.RectangularIsometric || From.Z != To.Z || mobile.Locomotor.Info.SharesCell)
					return;
				// EnteringCell switches Mobile to the ground endpoint before the exit's second half.
				var flatBridge = Ra2PathTiming.IsFlatBridge(world, mobile.FromCell, mobile.ToCell) ||
					Ra2PathTiming.IsFlatBridgePart(world, From, To);
				if (!MovingOnGroundLayer && !flatBridge)
					return;

				var start = map.CellContaining(From);
				var end = map.CellContaining(To);
				UseDriveBudget = Ra2PathFinder.UsesFlatGroundStep(map, start, end) ||
					flatBridge && map.Ramp[start] == 0 && map.Ramp[end] == 0;
				if (UseDriveBudget && !ArcPart && !diagonalTrack)
					Distance = Math.Abs(To.X - From.X) * 1024 / 724;
				if (UseDriveBudget && EnableArc)
				{
					const int Segments = 32;
					budgetArcPoints = new WPos[Segments + 1];
					budgetArcDistances = new int[Segments + 1];
					for (var i = 0; i <= Segments; i++)
					{
						var angle = WAngle.Lerp(ArcFromAngle, ArcToAngle, i, Segments);
						var length = int2.Lerp(ArcFromLength, ArcToLength, i, Segments);
						budgetArcPoints[i] = ArcCenter + new WVec(0, length, From.Z).Rotate(WRot.FromYaw(angle));
						if (i != 0)
							budgetArcDistances[i] = budgetArcDistances[i - 1] + (budgetArcPoints[i] - budgetArcPoints[i - 1]).HorizontalLength;
					}

					Distance = budgetArcDistances[Segments];
				}
			}

			public override bool Tick(Actor self)
			{
				var mobile = Move.mobile;

				// Only move by a full speed step if we didn't already move this tick.
				// If we did, we limit the move to any carried-over leftover progress.
				if (Move.lastMovePartCompletedTick < self.World.WorldTick)
				{
					int amount;
					var acceleration = mobile.Acceleration;
					if (acceleration != null && Move.GetType() == typeof(Move))
					{
						var map = self.World.Map;
						var nearDestination = Move.destination is CPos cell &&
							(map.CenterOfCell(cell) - mobile.CenterPosition).LengthSquared <
							acceleration.SlowdownDistance * acceleration.SlowdownDistance;
						var baseSpeed = acceleration.Hover
							? Move.MovementSpeedForCell(mobile.ToCell)
							: mobile.Ra2SpeedBeforeTerrain(UseDriveBudget);
						var terrainSpeed = acceleration.Hover ? 100 : acceleration.DriveTerrainSpeed(mobile, map, To.Z < From.Z);
						amount = acceleration.AdvanceMovement(self, baseSpeed, terrainSpeed, nearDestination);
					}
					else if (UseDriveBudget)
					{
						amount = mobile.Ra2MovementBudgetForCell(mobile.ToCell);
						if (mobile.Info.Ra2DriveAccelerates)
						{
							var remaining = self.World.Map.CenterOfCell(Move.destination.Value) - mobile.CenterPosition;
							const int SlowdownDistance = 4 * 500;
							amount = Move.driveBudget.Accelerate(amount, mobile.Ra2DriveBaseBudget,
								remaining.LengthSquared < SlowdownDistance * SlowdownDistance);
						}
					}
					else
						amount = Move.MovementSpeedForCell(mobile.ToCell);

					if (UseDriveBudget)
						progress += Move.driveBudget.Advance(amount, diagonalTrack);
					else
					{
						Move.driveBudget = default;
						progress += amount;
					}
				}

				if (progress >= Distance)
				{
					mobile.SetCenterPosition(self, To);
					mobile.Facing = TurnsWhileMoving
						? Util.TickFacing(mobile.Facing, ToFacing, mobile.TurnSpeed)
						: ToFacing;

					Move.lastMovePartCompletedTick = self.World.WorldTick;
					Queue(OnComplete(self, mobile, Move));
					return true;
				}

				WPos pos;
				if (budgetArcPoints != null)
				{
					var segment = 1;
					while (segment < budgetArcDistances.Length - 1 && budgetArcDistances[segment] <= progress)
						segment++;
					pos = WPos.Lerp(budgetArcPoints[segment - 1], budgetArcPoints[segment],
						progress - budgetArcDistances[segment - 1],
						Math.Max(1, budgetArcDistances[segment] - budgetArcDistances[segment - 1]));
				}
				else if (EnableArc)
				{
					var angle = WAngle.Lerp(ArcFromAngle, ArcToAngle, progress, Distance);
					var length = int2.Lerp(ArcFromLength, ArcToLength, progress, Distance);
					var height = int2.Lerp(From.Z, To.Z, progress, Distance);
					pos = ArcCenter + new WVec(0, length, height).Rotate(WRot.FromYaw(angle));
				}
				else
					pos = UseDriveBudget && !ArcPart ? Move.driveBudget.StraightPosition(From, To, progress, diagonalTrack)
						: WPos.Lerp(From, To, progress, Distance);

				// This makes sure units move smoothly moves over ramps
				// HACK: DistanceAboveTerrain works only with ground layer
				if (MovingOnGroundLayer)
					pos -= new WVec(WDist.Zero, WDist.Zero, self.World.Map.DistanceAboveTerrain(pos));

				mobile.SetCenterPosition(self, pos);

				// Smoothly interpolate over terrain orientation changes
				if (FromTerrainOrientation.HasValue && progress < terrainOrientationMargin)
				{
					var currentCellOrientation = self.World.Map.TerrainOrientation(mobile.FromCell);
					var orientation = WRot.SLerp(FromTerrainOrientation.Value, currentCellOrientation, progress, terrainOrientationMargin);
					mobile.SetTerrainRampOrientation(orientation);
				}
				else if (ToTerrainOrientation.HasValue && Distance - progress < terrainOrientationMargin)
				{
					var currentCellOrientation = self.World.Map.TerrainOrientation(mobile.FromCell);
					var orientation = WRot.SLerp(ToTerrainOrientation.Value, currentCellOrientation, Distance - progress, terrainOrientationMargin);
					mobile.SetTerrainRampOrientation(orientation);
				}

				mobile.Facing = TurnsWhileMoving
					? Util.TickFacing(mobile.Facing, ToFacing, mobile.TurnSpeed)
					: WAngle.Lerp(FromFacing, ToFacing, progress, Distance);

				return false;
			}

			protected abstract MovePart OnComplete(Actor self, Mobile mobile, Move parent);

			public override IEnumerable<Target> GetTargets(Actor self)
			{
				return Move.GetTargets(self);
			}

			public override bool TargetsActor(Actor self, Actor target)
			{
				return Move.TargetsActor(self, target);
			}
		}

		sealed class MoveFirstHalf : MovePart
		{
			public MoveFirstHalf(Move move, WPos from, WPos to, WAngle fromFacing, WAngle toFacing,
				WRot? fromTerrainOrientation, WRot? toTerrainOrientation, int terrainOrientationMargin, int carryoverProgress, bool shouldArc, bool movingOnGroundLayer)
				: base(move, from, to, fromFacing, toFacing, fromTerrainOrientation, toTerrainOrientation, terrainOrientationMargin, carryoverProgress, shouldArc, movingOnGroundLayer) { }

			bool IsTurn(Actor self, Mobile mobile, CPos nextCell, Map map)
			{
				// Some actors with a limited number of sprite facings should never move along curved trajectories.
				if (mobile.Info.AlwaysTurnInPlace || TurnsWhileMoving)
					return false;

				// When Backwards duration runs out, let the Move activity do the turn.
				if (Move.ActorFacingModifier != WAngle.Zero && self.World.WorldTick - Move.startTicks >= mobile.Info.BackwardDuration)
					return false;

				// Tight U-turns should be done in place instead of making silly looking loops.
				var nextFacing = map.FacingBetween(nextCell, mobile.ToCell, mobile.Facing);
				var currentFacing = map.FacingBetween(mobile.ToCell, mobile.FromCell, mobile.Facing);
				var delta = (nextFacing - currentFacing).Angle;
				return delta != 0 && (delta < 384 || delta > 640);
			}

			protected override MovePart OnComplete(Actor self, Mobile mobile, Move parent)
			{
				var map = self.World.Map;
				var fromSubcellOffset = map.Grid.OffsetOfSubCell(mobile.FromSubCell);
				var toSubcellOffset = map.Grid.OffsetOfSubCell(mobile.ToSubCell);

				var nextCell = parent.PopPath(self);
				if (nextCell != null)
				{
					// A corner returning to the previous heading waits for the cell center.
					var reversesCorner = UseDriveBudget && ArcPart &&
						map.FacingBetween(mobile.ToCell, nextCell.Value.Cell, mobile.Facing) + Move.ActorFacingModifier == FromFacing;
					if (!reversesCorner && !mobile.IsTraitPaused && !mobile.IsTraitDisabled &&
						IsTurn(self, mobile, nextCell.Value.Cell, map))
					{
						var nextSubcellOffset = map.Grid.OffsetOfSubCell(nextCell.Value.SubCell);
						WRot? nextToTerrainOrientation = null;
						var margin = mobile.Info.TerrainOrientationAdjustmentMargin.Length;
						if (margin >= 0)
							nextToTerrainOrientation = WRot.SLerp(map.TerrainOrientation(mobile.ToCell), map.TerrainOrientation(nextCell.Value.Cell), 1, 2);

						var ret = new MoveFirstHalf(
							Move,
							Util.BetweenCells(self.World, mobile.FromCell, mobile.ToCell) + (fromSubcellOffset + toSubcellOffset) / 2,
							Util.BetweenCells(self.World, mobile.ToCell, nextCell.Value.Cell) + (toSubcellOffset + nextSubcellOffset) / 2,
							mobile.Facing,
							map.FacingBetween(mobile.ToCell, nextCell.Value.Cell, mobile.Facing) + Move.ActorFacingModifier,
							ToTerrainOrientation,
							nextToTerrainOrientation,
							margin,
							progress - Distance,
							true,
							mobile.ToCell.Layer == 0 && nextCell.Value.Cell.Layer == 0);

						mobile.FinishedMoving(self);
						mobile.SetLocation(mobile.ToCell, mobile.ToSubCell, nextCell.Value.Cell, nextCell.Value.SubCell);
						return ret;
					}

					parent.path.Add(nextCell.Value.Cell);
				}

				var toPos = mobile.ToCell.Layer == 0 ? map.CenterOfCell(mobile.ToCell) :
					self.World.GetCustomMovementLayers()[mobile.ToCell.Layer].CenterOfCell(mobile.ToCell);

				var ret2 = new MoveSecondHalf(
					Move,
					Util.BetweenCells(self.World, mobile.FromCell, mobile.ToCell) + (fromSubcellOffset + toSubcellOffset) / 2,
					toPos + toSubcellOffset,
					mobile.Facing,
					TurnsWhileMoving ? map.FacingBetween(mobile.FromCell, mobile.ToCell, mobile.Facing) + Move.ActorFacingModifier : mobile.Facing,
					ToTerrainOrientation,
					null,
					mobile.Info.TerrainOrientationAdjustmentMargin.Length,
					progress - Distance,
					false,
					MovingOnGroundLayer);

				mobile.EnteringCell(self);
				mobile.SetLocation(mobile.ToCell, mobile.ToSubCell, mobile.ToCell, mobile.ToSubCell);
				return ret2;
			}
		}

		sealed class MoveSecondHalf : MovePart
		{
			public MoveSecondHalf(Move move, WPos from, WPos to, WAngle fromFacing, WAngle toFacing,
				WRot? fromTerrainOrientation, WRot? toTerrainOrientation, int terrainOrientationMargin, int carryoverProgress, bool shouldArc, bool movingOnGroundLayer)
				: base(move, from, to, fromFacing, toFacing, fromTerrainOrientation, toTerrainOrientation, terrainOrientationMargin, carryoverProgress, shouldArc, movingOnGroundLayer) { }

			protected override MovePart OnComplete(Actor self, Mobile mobile, Move parent)
			{
				mobile.SetPosition(self, mobile.ToCell);

				// Move might immediately queue a new MoveFirstHalf within the same tick if we haven't
				// reached the end of the requested path. Make sure that any leftover movement progress is
				// correctly carried over into this new activity to avoid a glitch in the apparent move speed.
				Move.carryoverProgress = progress - Distance;
				return null;
			}
		}
	}
}
