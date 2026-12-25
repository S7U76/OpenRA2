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
using OpenRA.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Common.Activities
{
	public class MoveWithinRange : MoveAdjacentTo
	{
		readonly WDist maxRange;
		readonly WDist minRange;
		readonly Map map;
		readonly int maxCells;
		readonly int minCells;
		readonly bool useClassicApproach;

		// RA2 1.006, FootClass::ApproachTarget, table.
		static readonly int[] ClassicAngleOffsets = { 0, 1, -1, 2, -2, 3, -3, 4, -4, 5, -5, 6, -6, 8, -8, 16, -16, 24, -24, 32, -32, 48, -48, 64, -64 };

		// RA2 1.006, FootClass::Approach_Target: fixed NavCom cell and failure state.
		CPos? classicDestination;
		Move classicMove;
		public CPos? ClassicDestination => classicDestination;
		public bool ClassicApproachNoCell { get; private set; }
		public bool ClassicPathFailed => classicMove?.GroupDrivePathFailed ?? false;
		public bool PathNotFound { get; private set; }

		public MoveWithinRange(Actor self, in Target target, WDist minRange, WDist maxRange,
			WPos? initialTargetPosition = null, Color? targetLineColor = null, bool useClassicApproach = false)
			: base(self, target, initialTargetPosition, targetLineColor)
		{
			this.minRange = minRange;
			this.maxRange = maxRange;
			map = self.World.Map;
			maxCells = (maxRange.Length + 1023) / 1024;
			minCells = minRange.Length / 1024;
			this.useClassicApproach = useClassicApproach;
		}

		protected override CPos? SelectTeleportDestination(Actor self)
		{
			CPos? best = null;
			var bestDistSq = long.MaxValue;
			var searchMaxCells = maxCells + 3;
			foreach (var cell in map.FindTilesInAnnulus(lastVisibleTargetLocation, minCells, searchMaxCells))
			{
				if (!map.ContainsPlayableCell(cell) || (!self.Owner.IsBot && !self.Owner.Shroud.IsExplored(cell)))
					continue;

				if (!Mobile.CanStayInCell(cell) || !Mobile.CanEnterCell(cell, self))
					continue;

				if (!AtCorrectRange(map.CenterOfSubCell(cell, Mobile.FromSubCell)))
					continue;

				var distSq = (map.CenterOfCell(cell) - self.CenterPosition).HorizontalLengthSquared;
				if (distSq < bestDistSq)
				{
					bestDistSq = distSq;
					best = cell;
				}
			}

			if (!best.HasValue)
				PathNotFound = true;

			return best;
		}

		protected override Activity CreateMoveActivity(Actor self)
		{
			if (TeleportMover is { UsesTeleportMovement: true })
				return base.CreateMoveActivity(self);

			if (!useClassicApproach)
				return base.CreateMoveActivity(self);

			classicMove = null;
			if (!Target.IsValidFor(self))
			{
				classicDestination = null;
				ClassicApproachNoCell = true;
				return null;
			}

			classicDestination = SelectClassicApproachCell(self);
			ClassicApproachNoCell = !classicDestination.HasValue;
			if (!classicDestination.HasValue)
			{
				// RA2 1.006 FootClass::Approach_Target:
				// when all 25 angle offsets across all rings fail, fall back to Map_Nearby_Location around the target
				// and drop TarCom after moving there.
				var fallback = Move.FindClassicNearbyCell(self, Mobile, map.CellContaining(Target.CenterPosition));
				if (fallback.HasValue && fallback.Value != self.Location)
				{
					var fallbackMove = Mobile.MoveToRa2GroupDrive(fallback.Value, new WDist(9 * 1024 / 4));
					classicMove = fallbackMove as Move;
					return fallbackMove;
				}

				return null;
			}

			if (classicDestination.Value == self.Location)
				return null;

			// RA2 1.006: drive to NavCom using DriveLocomotion (GroupDriveTrack)
			// and exact CloseEnough = 2.25 cells (9 * 1024 / 4).
			var moveActivity = Mobile.MoveToRa2GroupDrive(classicDestination.Value, new WDist(9 * 1024 / 4));
			classicMove = moveActivity as Move;
			return moveActivity;
		}

		protected override bool ShouldStop(Actor self)
		{
			// RA2 1.006: vehicles assigned a NavCom drive into the
			// approach cell (weaponRange - 0.5 - 0.7 cells), firing on the move once in range so trailing rows
			// behind them remain inside weapon range instead of flanking around a hollow outer ring.
			if (useClassicApproach)
				return false;

			// We are now in range. Don't move any further!
			// HACK: This works around the pathfinder not returning the shortest path
			return AtCorrectRange(self.CenterPosition) && Mobile.CanInteractWithGroundLayer(self) && Mobile.CanStayInCell(self.Location);
		}

		protected override bool ShouldRepath(Actor self, CPos targetLocation)
		{
			if (useClassicApproach)
			{
				// RA2 1.006: keep NavCom until movement finishes or target
				// moves beyond ApproachTargetResetMultiplier (1.5) * weaponRange from NavCom.
				if (!classicDestination.HasValue || !Target.IsValidFor(self) || AtCorrectRange(self.CenterPosition))
					return false;

				var resetRange = new WDist(maxRange.Length * 3 / 2);
				return !Target.IsInRange(map.CenterOfCell(classicDestination.Value), resetRange);
			}

			return lastVisibleTargetLocation != targetLocation && (!AtCorrectRange(self.CenterPosition)
				|| !Mobile.CanInteractWithGroundLayer(self) || !Mobile.CanStayInCell(self.Location));
		}

		protected override List<CPos> CalculatePathToTarget(Actor self, BlockedByActor check)
		{
			if (useClassicApproach)
				return CalculateClassicPath(self, check);

			// PERF: Assume that candidate cells don't change within a tick to avoid repeated queries
			// when Move enumerates different BlockedByActor values.
			if (searchCellsTick != self.World.WorldTick)
			{
				SearchCells.Clear();
				searchCellsTick = self.World.WorldTick;

				// PERF: For long-range units (e.g. Carrier 25c, Dreadnought 18c) approaching from outside maxRange,
				// any path into the firing disk must cross the outer rim first. Searching the outer 2-cell rim
				// avoids passing 1,000+ interior cells into FindPathToTargetCells while finding the same approach.
				var outerOnly = maxCells > 8 && !Target.IsInRange(self.CenterPosition, maxRange);
				var rMin = outerOnly ? Math.Max(minCells, maxCells - 2) : minCells;
				foreach (var cell in map.FindTilesInAnnulus(lastVisibleTargetLocation, rMin, maxCells))
					if (Mobile.CanStayInCell(cell) && Mobile.CanEnterCell(cell) &&
						Mobile.PathFinder.PathExistsForLocomotor(Mobile.Locomotor, self.Location, cell) &&
						AtCorrectRange(map.CenterOfSubCell(cell, Mobile.FromSubCell)))
						SearchCells.Add(cell);

				if (outerOnly && SearchCells.Count == 0)
				{
					foreach (var cell in map.FindTilesInAnnulus(lastVisibleTargetLocation, minCells, rMin - 1))
						if (Mobile.CanStayInCell(cell) && Mobile.CanEnterCell(cell) &&
							Mobile.PathFinder.PathExistsForLocomotor(Mobile.Locomotor, self.Location, cell) &&
							AtCorrectRange(map.CenterOfSubCell(cell, Mobile.FromSubCell)))
							SearchCells.Add(cell);
				}

				if (SearchCells.Count > 64)
				{
					var src = self.Location;
					SearchCells.Sort((a, b) => (a - src).LengthSquared.CompareTo((b - src).LengthSquared));
					SearchCells.RemoveRange(64, SearchCells.Count - 64);
				}
			}

			if (SearchCells.Count == 0)
			{
				PathNotFound = true;
				return PathFinder.NoPath;
			}

			var path = Mobile.PathFinder.FindPathToTargetCells(self, self.Location, SearchCells, check);
			if (path.Count == 0 && (check == BlockedByActor.None || check == BlockedByActor.Immovable))
				PathNotFound = true;
			else if (path.Count > 0)
				PathNotFound = false;

			return path;
		}

		List<CPos> CalculateClassicPath(Actor self, BlockedByActor check)
		{
			if (searchCellsTick != self.World.WorldTick)
			{
				searchCellsTick = self.World.WorldTick;
				SearchCells.Clear();
				var selected = SelectClassicApproachCell(self);
				if (selected.HasValue)
					SearchCells.Add(selected.Value);
			}

			if (SearchCells.Count == 0)
				return PathFinder.NoPath;

			return Mobile.PathFinder.FindPathToTargetCell(self, new[] { self.Location }, SearchCells[0], check);
		}

		CPos? SelectClassicApproachCell(Actor self)
		{
			if (!Target.IsValidFor(self))
				return null;

			var visited = new HashSet<CPos>();
			var building = GetBuildingInfo(Target);
			var buildingBonusLeptons = building != null ? (building.Dimensions.X + building.Dimensions.Y) * 64 : 0;
			var targetPosition = building != null ? Target.CenterPosition : Target.Positions.PositionClosestTo(self.CenterPosition);
			var targetCell = map.CellContaining(targetPosition);
			var hasPlayableBounds = map.Bounds.Width > 0 && map.Bounds.Height > 0;

			foreach (var position in ClassicApproachPositionsWithBonus(self.CenterPosition, targetPosition, minRange, maxRange, buildingBonusLeptons))
			{
				var preferred = map.CellContaining(position);
				for (var i = -1; i < CVec.Directions.Length; i++)
				{
					var cell = i < 0 ? preferred : preferred + CVec.Directions[i];
					if (!visited.Add(cell))
						continue;

					if (hasPlayableBounds ? !map.ContainsPlayableCell(cell) : !map.Contains(cell))
						continue;

					if (!Mobile.CanStayInCell(cell) || !Mobile.CanEnterCell(cell) ||
						!AtCorrectRange(map.CenterOfSubCell(cell, Mobile.FromSubCell)) ||
						!Mobile.PathFinder.PathExistsForLocomotor(Mobile.Locomotor, self.Location, cell))
						continue;

					// RA2 1.006:
					// accept if path distance from candidate->target OR self->candidate is <= Chebyshev + 8.
					if (!WithinClassicDetourBound(self, cell, targetCell) && !WithinClassicDetourBound(self, self.Location, cell))
						continue;

					return cell;
				}
			}

			return null;
		}

		bool WithinClassicDetourBound(Actor self, CPos from, CPos to)
		{
			var chebyshev = Math.Max(Math.Abs(from.X - to.X), Math.Abs(from.Y - to.Y));
			if (chebyshev <= 1)
				return true;

			// Fast clear-line check: if every cell on the direct Chebyshev line is passable without a cliff step,
			// the true path distance equals Chebyshev <= Chebyshev + 8.
			var locomotor = Mobile.Locomotor;
			if (locomotor != null)
			{
				var current = from;
				var clear = true;
				var hasHeight = map.Height != null;
				for (var step = 0; step < chebyshev; step++)
				{
					var next = new CPos(
						current.X + Math.Sign(to.X - current.X),
						current.Y + Math.Sign(to.Y - current.Y));
					if (!map.Contains(next) || locomotor.MovementCostForCell(next) == short.MaxValue ||
						(hasHeight && Math.Abs(map.Height[next] - map.Height[current]) > 1))
					{
						clear = false;
						break;
					}

					current = next;
				}

				if (clear)
					return true;
			}

			if (Mobile.PathFinder is not Ra2PathFinder)
				return true;

			var path = Mobile.PathFinder.FindPathToTargetCell(self, new[] { from }, to, BlockedByActor.Immovable);
			return path.Count > 0 && path.Count - 1 <= chebyshev + 8;
		}

		static BuildingInfo GetBuildingInfo(in Target target)
		{
			return target.Type switch
			{
				TargetType.Actor => target.Actor.Info.TraitInfoOrDefault<BuildingInfo>(),
				TargetType.FrozenActor => target.FrozenActor.Info.TraitInfoOrDefault<BuildingInfo>(),
				_ => null
			};
		}

		static IEnumerable<WPos> ClassicApproachPositions(WPos origin, WPos target, WDist minRange, WDist maxRange)
		{
			return ClassicApproachPositionsWithBonus(origin, target, minRange, maxRange, 0);
		}

		static IEnumerable<WPos> ClassicApproachPositionsWithBonus(WPos origin, WPos target, WDist minRange, WDist maxRange, int buildingBonusLeptons)
		{
			// Original vehicle approach radius:
			// half a cell (for ranges >= 2) + building (W + H) * 64 leptons - 0.7 cells inside weapon range.
			var range = maxRange.Length / 4;
			var effectiveRange = range >= 512 ? range - 128 : range;
			var radius = Math.Max(0, ((effectiveRange + buildingBonusLeptons) * 10 - 1792) / 10);
			if (radius > 0 && radius < 256)
				radius = 255;

			var facing = ((origin - target).Yaw.Angle + 2) / 4;
			for (; radius > 204 && radius * 4 > minRange.Length; radius -= 256)
				foreach (var offset in ClassicAngleOffsets)
				{
					var angle = WAngle.FromFacing(facing + offset);
					yield return target + new WVec(-radius * 4 * angle.Sin() / 1024, -radius * 4 * angle.Cos() / 1024, 0);
				}
		}

		bool AtCorrectRange(WPos origin)
		{
			return Target.IsInRange(origin, maxRange) && !Target.IsInRange(origin, minRange);
		}
	}
}
