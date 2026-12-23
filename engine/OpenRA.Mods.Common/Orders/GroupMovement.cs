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
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Common.Orders
{
	public static class GroupMovement
	{
		/// <summary>
		/// Generates the concentric rings used by the default destination distributor:
		/// - Units converge and gather compactly in a circular formation around the commanded target destination.
		/// - Slots are assigned in compact concentric circular rings around the target cell (inside-out).
		/// - Each unit is matched to a slot that aligns with its approach direction vector to avoid cross-over traffic.
		/// - Validates passability for each unit's locomotor and static obstacles (buildings, terrain).
		/// - Assigns unique cells to vehicles/aircraft to prevent destination fighting and overlapping.
		/// </summary>
		static List<(CPos Cell, double Angle, int DistSq)> GetRingCandidates(CPos targetCell, int r)
		{
			var candidates = new List<(CPos Cell, double Angle, int DistSq)>(r * 8);
			var minRadiusSq4 = (2 * r - 1) * (2 * r - 1);
			var maxRadiusSq4 = (2 * r + 1) * (2 * r + 1);

			for (var dx = -r; dx <= r; dx++)
			{
				for (var dy = -r; dy <= r; dy++)
				{
					var distSq = dx * dx + dy * dy;
					var distSq4 = 4 * distSq;
					if (distSq4 < minRadiusSq4 || distSq4 >= maxRadiusSq4)
						continue;

					var c = targetCell + new CVec(dx, dy);
					candidates.Add((c, Math.Atan2(dy, dx), distSq));
				}
			}

			return candidates;
		}

		static int CompareCandidates((CPos Cell, double AngleDiff, int DistSq) a, (CPos Cell, double AngleDiff, int DistSq) b)
		{
			var cmp = a.AngleDiff.CompareTo(b.AngleDiff);
			if (cmp != 0)
				return cmp;

			var distCmp = a.DistSq.CompareTo(b.DistSq);
			if (distCmp != 0)
				return distCmp;

			var xCmp = a.Cell.X.CompareTo(b.Cell.X);
			return xCmp != 0 ? xCmp : a.Cell.Y.CompareTo(b.Cell.Y);
		}

		/// <summary>
		/// Enumerates candidate destination cells in expanding concentric circular rings around the target cell,
		/// ordered by alignment to the given approach angle. Inside-out ring expansion guarantees that units
		/// settle in the most compact circular formation possible around the target.
		/// </summary>
		public static IEnumerable<CPos> GetCandidateCells(CPos targetCell, double approachAngle, int maxRadius = 25)
		{
			yield return targetCell;

			for (var r = 1; r <= maxRadius; r++)
			{
				var candidates = GetRingCandidates(targetCell, r);
				for (var i = 0; i < candidates.Count; i++)
				{
					var (cell, angle, distance) = candidates[i];
					candidates[i] = (cell, AngleDiff(angle, approachAngle), distance);
				}

				candidates.Sort(CompareCandidates);
				foreach (var candidate in candidates)
					yield return candidate.Cell;
			}
		}

		static List<(int Ring, double Angle)> GenerateCircularSlots(int count, double baseAngle)
		{
			var slots = new List<(int Ring, double Angle)>(count);
			if (count <= 0)
				return slots;

			if (count == 1)
			{
				slots.Add((0, 0.0));
				return slots;
			}

			if (count <= 4)
			{
				for (var i = 0; i < count; i++)
					slots.Add((1, baseAngle + i * (2.0 * Math.PI / count)));
				return slots;
			}

			// For 5 or more units: 1 at the center, then expanding concentric circular rings
			slots.Add((0, 0.0));
			var rem = count - 1;
			var ring = 1;

			while (rem > 0)
			{
				var ringCapacity = ring == 1 ? 8 : 4 * (ring + 1);
				var ringCount = Math.Min(rem, ringCapacity);

				for (var i = 0; i < ringCount; i++)
					slots.Add((ring, baseAngle + i * (2.0 * Math.PI / ringCount)));

				rem -= ringCount;
				ring++;
			}

			return slots;
		}

		/// <summary>
		/// Generic slot distribution that works for both in-game Actor groups and unit testing.
		/// Takes targetCell, a list of items with their start locations and cell capacities, and a predicate for validity.
		/// </summary>
		public static Dictionary<T, CPos> DistributePositions<T>(
			CPos targetCell,
			IReadOnlyList<(T Item, CPos StartLocation, int MaxCapacity)> units,
			Func<T, CPos, bool> isValid = null,
			int maxRadius = 25)
		{
			var result = new Dictionary<T, CPos>();
			if (units == null || units.Count == 0)
				return result;

			if (units.Count == 1)
			{
				result[units[0].Item] = targetCell;
				return result;
			}

			var cellAssignmentCounts = new Dictionary<CPos, int>();
			var cellCapacities = new Dictionary<CPos, int>();

			// Calculate overall group approach angle from units to targetCell
			var sumX = 0L;
			var sumY = 0L;
			foreach (var u in units)
			{
				sumX += u.StartLocation.X - targetCell.X;
				sumY += u.StartLocation.Y - targetCell.Y;
			}

			var groupApproachAngle = Math.Atan2(sumY, sumX);

			// Generate circular slots evenly distributed around the destination
			var slots = GenerateCircularSlots(units.Count, groupApproachAngle);

			// Sort units by initial distance to targetCell so leading units get central/front slots
			var sortedUnits = units.OrderBy(u => (u.StartLocation - targetCell).LengthSquared).ToList();

			// Track unassigned slots
			var availableSlots = new List<(int Ring, double Angle)>(slots);

			var rings = new Dictionary<int, List<(CPos Cell, double Angle, int DistSq)>>();

			bool CanAssign((T Item, CPos StartLocation, int MaxCapacity) unit, CPos cell)
			{
				var count = cellAssignmentCounts.GetValueOrDefault(cell);
				if (count > 0 && cellCapacities[cell] != unit.MaxCapacity)
					return false;

				return count < unit.MaxCapacity && (isValid == null || isValid(unit.Item, cell));
			}

			CPos? BestInRing((T Item, CPos StartLocation, int MaxCapacity) unit, int ring, double angle)
			{
				if (!rings.TryGetValue(ring, out var candidates))
					rings.Add(ring, candidates = GetRingCandidates(targetCell, ring));

				(CPos Cell, double AngleDiff, int DistSq)? best = null;
				foreach (var (cell, candidateAngle, distance) in candidates)
				{
					var rank = (cell, AngleDiff(candidateAngle, angle), distance);
					if ((!best.HasValue || CompareCandidates(rank, best.Value) < 0) && CanAssign(unit, cell))
						best = rank;
				}

				return best?.Cell;
			}

			foreach (var unit in sortedUnits)
			{
				var approachVec = unit.StartLocation - targetCell;
				var approachAngle = Math.Atan2(approachVec.Y, approachVec.X);
				var firstRing = availableSlots[0].Ring;

				// Slots are created in ring order, and removing a slot preserves that order.
				var bestSlotIndex = 0;
				var bestSlotDiff = double.MaxValue;
				for (var i = 0; i < availableSlots.Count && availableSlots[i].Ring == firstRing; i++)
				{
					var diff = firstRing == 0 ? 0 : AngleDiff(availableSlots[i].Angle, approachAngle);
					if (diff < bestSlotDiff)
					{
						bestSlotDiff = diff;
						bestSlotIndex = i;
					}
				}

				CPos? assigned = firstRing == 0
					? CanAssign(unit, targetCell) ? targetCell : (CPos?)null
					: BestInRing(unit, firstRing, availableSlots[bestSlotIndex].Angle);

				if (assigned.HasValue)
					availableSlots.RemoveAt(bestSlotIndex);
				else
				{
					if (CanAssign(unit, targetCell))
						assigned = targetCell;
					for (var ring = 1; ring <= maxRadius && !assigned.HasValue; ring++)
						assigned = BestInRing(unit, ring, approachAngle);
				}

				var assignedCell = assigned ?? targetCell;
				cellAssignmentCounts[assignedCell] = cellAssignmentCounts.GetValueOrDefault(assignedCell) + 1;
				cellCapacities[assignedCell] = cellCapacities.TryGetValue(assignedCell, out var existingCapacity)
					? Math.Min(existingCapacity, unit.MaxCapacity)
					: unit.MaxCapacity;
				result[unit.Item] = assignedCell;
			}

			return result;
		}

		public static Dictionary<Actor, CPos> DistributeDestinations(World world, IReadOnlyList<Actor> actors, CPos targetCell,
			bool ra2GroundMove = false)
		{
			var result = new Dictionary<Actor, CPos>();
			if (actors == null || actors.Count == 0)
				return result;

			if (actors.Count == 1)
			{
				result[actors[0]] = targetCell;
				return result;
			}

			// Filter out dead or disposed actors
			var validActors = actors.Where(a => !a.IsDead && !a.Disposed).ToList();
			if (validActors.Count <= 1)
			{
				foreach (var a in validActors)
					result[a] = targetCell;
				return result;
			}

			var unitList = new List<(Actor Item, CPos StartLocation, int MaxCapacity)>(validActors.Count);
			foreach (var actor in validActors)
			{
				var mobile = actor.TraitOrDefault<Mobile>();
				var sharesCell = mobile != null && mobile.Info.LocomotorInfo.SharesCell;
				var maxCapacity = sharesCell ? 4 : 1;
				unitList.Add((actor, actor.Location, maxCapacity));
			}

			bool IsValidActorCell(Actor actor, CPos c)
			{
				if (world != null)
				{
					var mobile = actor.TraitOrDefault<Mobile>();
					if (mobile != null ? !world.Map.ContainsPlayableCell(c) : !world.Map.Contains(c))
						return false;

					if (mobile != null)
					{
						var blocking = mobile.UsesRa2GroundMovement ? BlockedByActor.All : BlockedByActor.Immovable;
						if (!mobile.CanEnterCell(c, ignoreActor: mobile.UsesRa2GroundMovement ? actor : null, check: blocking) ||
							!mobile.CanStayInCell(c))
							return false;

						if (!mobile.Info.LocomotorInfo.MoveIntoShroud && !actor.Owner.Shroud.IsExplored(c))
							return false;
					}

					var aircraft = actor.TraitOrDefault<Aircraft>();
					if (aircraft != null)
					{
						if (!aircraft.Info.MoveIntoShroud && !actor.Owner.Shroud.IsExplored(c))
							return false;
					}
				}

				return true;
			}

			if (ra2GroundMove && world != null && TryRa2GroundDestinations(world, validActors, targetCell, IsValidActorCell) is { } preferred)
				return preferred;

			return DistributePositions(targetCell, unitList, IsValidActorCell);
		}

		static Dictionary<Actor, CPos> TryRa2GroundDestinations(World world, IReadOnlyList<Actor> actors, CPos target,
			Func<Actor, CPos, bool> isValid)
		{
			var map = world.Map;
			if (actors.Count > 256 || map.Grid.Type != MapGridType.RectangularIsometric ||
				!map.ContainsPlayableCell(target) ||
				(target.Layer != 0 && target.Layer != CustomMovementLayerType.ElevatedBridge))
				return null;

			var units = new (Actor Actor, Mobile Mobile, CPos Source, int2 Position)[actors.Count];
			long sumX = 0, sumY = 0;
			for (var i = 0; i < actors.Count; i++)
			{
				var a = actors[i];
				var source = map.CellContaining(a.CenterPosition);
				if (a.Owner != actors[0].Owner || a.OccupiesSpace is not Mobile { UsesRa2GroundMovement: true } mobile ||
					!Ra2PathFinder.UsesGroundSearch(map, source, target) || !Ra2PathFinder.UsesGroundSearch(map, mobile.ToCell, target))
					return null;

				var pos = a.CenterPosition;
				// Invert the isometric map basis in leptons, retaining in-cell offsets.
				var position = new int2((pos.X + pos.Y) * 128 / 724 + 256,
					(pos.Y - pos.X) * 128 / 724 + 256 * map.MapSize.X + 128);
				units[i] = (a, mobile, source, position);
				sumX += position.X;
				sumY += position.Y;
			}

			static ulong Distance(int2 a, int2 b)
			{
				var x = (long)a.X - b.X;
				var y = (long)a.Y - b.Y;
				return Exts.ISqrt((ulong)(x * x + y * y));
			}

			var centroid = new int2((int)(sumX / units.Length), (int)(sumY / units.Length));
			var anchor = units.Reverse().MinBy(u => Distance(u.Position, centroid));
			var assigned = new Dictionary<Actor, CPos> { [anchor.Actor] = target };
			var reserved = new HashSet<CPos> { target };
			var targetHeight = map.Height[target];
			bool WithinHeightBand(CPos cell) => Math.Abs(map.Height[cell] - targetHeight) <= 2;
			foreach (var unit in units.OrderBy(u => Distance(u.Position, anchor.Position)))
			{
				if (unit.Actor == anchor.Actor)
					continue;

				var direction = unit.Mobile.ToCell - anchor.Source;
				var slot = FindRa2GroupSlot(target, direction, reserved, map.ContainsPlayableCell,
					cell => unit.Mobile.PathFinder.PathExistsForLocomotor(unit.Mobile.Locomotor, target, cell),
					WithinHeightBand, cell => isValid(unit.Actor, cell));
				reserved.Add(slot);
				assigned.Add(unit.Actor, slot);
			}

			return assigned;
		}

		static CPos FindRa2GroupSlot(CPos target, CVec direction, HashSet<CPos> reserved,
			Func<CPos, bool> isPlayable, Func<CPos, bool> sameArea, Func<CPos, bool> withinHeightBand, Func<CPos, bool> canEnter)
		{
			var length = (long)Ra2PathSearch.ApproximateDistance(direction.LengthSquared);
			if (length == 0)
				return target;

			// Use the same approximate magnitude as the RA2 search and fixed-point cell-center probes.
			const long One = 1L << 23;
			var x = target.X * One + One / 2;
			var y = target.Y * One + One / 2;
			var dx = direction.X * One * One / length;
			var dy = direction.Y * One * One / length;
			var fallback = target;
			var rejected = false;
			for (var probe = 0; probe < 6; probe++)
			{
				x += dx;
				y += dy;
				var cell = new CPos((int)(x >> 23), (int)(y >> 23), target.Layer);
				if (!isPlayable(cell))
					break;
				if (!sameArea(cell))
				{
					rejected = true;
					continue;
				}

				if (reserved.Contains(cell))
				{
					fallback = cell;
					continue;
				}

				if (!withinHeightBand(cell))
					break;
				if (canEnter(cell))
					return rejected ? fallback : cell;

				rejected = true;
			}

			return fallback;
		}

		public static double AngleDiff(double a, double b)
		{
			var diff = Math.Abs(a - b);
			if (diff > Math.PI)
				diff = 2 * Math.PI - diff;
			return diff;
		}
	}
}
