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

namespace OpenRA.Mods.Common.Pathfinder
{
	internal sealed class Ra2ZoneRoute
	{
		internal sealed class RepairWorkspace
		{
			public readonly HashSet<CPos> Visited = new();
			public readonly HashSet<int> Reachable = new();
			public readonly Queue<CPos> Pending = new();
			public readonly HashSet<int> Following = new();

			public void Clear()
			{
				Visited.Clear();
				Reachable.Clear();
				Pending.Clear();
				Following.Clear();
			}
		}

		int[][] paths;
		Func<int, CPos, int?> zoneAt;
		Func<int, int, IEnumerable<CPos>> cellsInZone;
		Func<int, int, IEnumerable<int>> linksForZone;
		Func<int, int, HashSet<CPos>, bool> allCellsVisited;
		Func<CPos, CPos?> layerTransition;
		HashSet<int> allowed;
		uint[] allowedBits;
		int nextZone = 1;
		CPos checkpoint;

		internal Ra2ZoneRoute() { }

		internal void Reset(CPos source, int[][] paths, Func<int, CPos, int?> zoneAt,
			Func<int, int, IEnumerable<CPos>> cellsInZone, Func<int, int, IEnumerable<int>> linksForZone,
			Func<int, int, HashSet<CPos>, bool> allCellsVisited, uint[] prebuiltAllowedBits,
			Func<CPos, CPos?> layerTransition = null)
		{
			this.paths = paths;
			this.zoneAt = zoneAt;
			this.cellsInZone = cellsInZone;
			this.linksForZone = linksForZone;
			this.allCellsVisited = allCellsVisited;
			this.layerTransition = layerTransition;
			allowed = prebuiltAllowedBits == null ? new HashSet<int>(paths[0]) : null;
			allowedBits = prebuiltAllowedBits;
			nextZone = 1;
			checkpoint = source;
		}

		internal int[] FinePath => paths[0];
		internal uint[] AllowedBits => allowedBits;
		internal bool HasNextZone => nextZone < paths[0].Length;
		internal int NextZoneId => paths[0][nextZone];

		internal void AdvanceZone(CPos cell)
		{
			checkpoint = cell;
			nextZone++;
		}

		public Ra2ZoneRoute(CPos source, int[][] paths, Func<int, CPos, int?> zoneAt,
			Func<int, int, IEnumerable<CPos>> cellsInZone, Func<int, int, IEnumerable<int>> linksForZone)
			: this(source, paths, zoneAt, cellsInZone, linksForZone, null, null, null, null) { }

		public Ra2ZoneRoute(CPos source, int[][] paths, Func<int, CPos, int?> zoneAt,
			Func<int, int, IEnumerable<CPos>> cellsInZone, Func<int, int, IEnumerable<int>> linksForZone,
			HashSet<int> prebuiltAllowed, Func<int, int, HashSet<CPos>, bool> allCellsVisited)
			: this(source, paths, zoneAt, cellsInZone, linksForZone, prebuiltAllowed, allCellsVisited, null, null) { }

		public Ra2ZoneRoute(CPos source, int[][] paths, Func<int, CPos, int?> zoneAt,
			Func<int, int, IEnumerable<CPos>> cellsInZone, Func<int, int, IEnumerable<int>> linksForZone,
			HashSet<int> prebuiltAllowed, Func<int, int, HashSet<CPos>, bool> allCellsVisited, uint[] prebuiltAllowedBits,
			Func<CPos, CPos?> layerTransition = null)
		{
			this.paths = paths;
			this.zoneAt = zoneAt;
			this.cellsInZone = cellsInZone;
			this.linksForZone = linksForZone;
			this.allCellsVisited = allCellsVisited;
			this.layerTransition = layerTransition;
			allowed = prebuiltAllowed ?? (prebuiltAllowedBits == null ? new HashSet<int>(paths[0]) : null);
			allowedBits = prebuiltAllowedBits;
			checkpoint = source;
		}

		HashSet<int> GetAllowedSet() => allowed ??= new HashSet<int>(paths[0]);

		bool IsZoneAllowed(int id)
		{
			if (allowedBits != null)
			{
				var word = (uint)(id >> 5);
				return word < (uint)allowedBits.Length && (allowedBits[word] & (1u << (id & 31))) != 0;
			}

			return GetAllowedSet().Contains(id);
		}

		public bool Contains(CPos cell) => zoneAt(0, cell) is int zone && IsZoneAllowed(zone);

		public bool PreservesAdmissions(Ra2ZoneRoute previous, HashSet<int> included, HashSet<int> excluded)
		{
			if (zoneAt != previous.zoneAt)
				return false;

			if (allowedBits != null)
			{
				foreach (var id in included)
					if (!IsZoneAllowed(id))
						return false;

				foreach (var id in excluded)
					if (IsZoneAllowed(id))
						return false;

				return true;
			}

			var set = GetAllowedSet();
			return included.IsSubsetOf(set) && !excluded.Overlaps(set);
		}

		public bool AllowsAndRecords(CPos cell, Func<CPos, bool> adjacent, HashSet<int> included, HashSet<int> excluded)
		{
			if (zoneAt(0, cell) is not int id)
				return adjacent(cell);

			var inside = IsZoneAllowed(id);
			if (inside && included.Contains(id))
				return true;

			// A neighboring footprint already admits this cell on every retry of this query.
			var nearFoot = adjacent(cell);
			if (!nearFoot)
				(inside ? included : excluded).Add(id);
			return inside || nearFoot;
		}

		internal void AcceptFineZone(int fineZone, CPos cell)
		{
			var path = paths[0];
			if (nextZone < path.Length && fineZone == path[nextZone])
			{
				checkpoint = cell;
				nextZone++;
			}
		}

		public void Accept(CPos cell)
		{
			var path = paths[0];
			if (nextZone < path.Length && zoneAt(0, cell) == path[nextZone])
			{
				checkpoint = cell;
				nextZone++;
			}
		}

		// Revalidate links from the last admitted zone transition.
		public bool Repair(Func<CPos, CPos, Ra2CellEntry> enter, Action<int, int, int> exclude) =>
			RepairWithWorkspace(enter, exclude, null);

		internal bool RepairWithWorkspace(Func<CPos, CPos, Ra2CellEntry> enter, Action<int, int, int> exclude, RepairWorkspace workspace)
		{
			var ws = workspace ?? new RepairWorkspace();
			try
			{
				for (var level = 0; level < paths.Length; level++)
				{
					if (zoneAt(level, checkpoint) is not int zone)
						return false;

					var visited = ws.Visited;
					var reachable = ws.Reachable;
					var pending = ws.Pending;
					visited.Clear();
					reachable.Clear();
					pending.Clear();
					visited.Add(checkpoint);
					pending.Enqueue(checkpoint);
					while (pending.TryDequeue(out var from))
					{
						foreach (var direction in CVec.Directions)
						{
							var to = from + direction;
							if (visited.Contains(to) || zoneAt(level, to) is not int neighbor)
								continue;

							var entry = enter(from, to);
							if (entry is Ra2CellEntry.Outside or Ra2CellEntry.No)
								continue;

							if (neighbor == zone)
							{
								visited.Add(to);
								pending.Enqueue(to);
							}
							else
								reachable.Add(neighbor);
						}

						if (layerTransition?.Invoke(from) is CPos portal &&
							!visited.Contains(portal) && zoneAt(level, portal) is int portalNeighbor)
						{
							var entry = enter(from, portal);
							if (entry is not (Ra2CellEntry.Outside or Ra2CellEntry.No))
							{
								if (portalNeighbor == zone)
								{
									visited.Add(portal);
									pending.Enqueue(portal);
								}
								else
									reachable.Add(portalNeighbor);
							}
						}
					}

					var links = linksForZone(level, zone);
					// Use the current engine's cells and entry rules to revalidate a split zone.
					var hasUnvisited = allCellsVisited != null
						? !allCellsVisited(level, zone, visited)
						: cellsInZone(level, zone).Any(cell => !visited.Contains(cell));
					if (hasUnvisited)
					{
						var path = paths[level];
						var index = Array.IndexOf(path, zone);
						if (index < 0 || path.Length == 1)
							return false;

						var first = Math.Min(index, path.Length - 2);
						var before = path[first];
						var after = path[first + 1];
						exclude(level, before, after);
						var followingLinks = ws.Following;
						followingLinks.Clear();
						foreach (var link in linksForZone(level, after))
							followingLinks.Add(link);
						foreach (var common in linksForZone(level, before))
							if (followingLinks.Contains(common))
								exclude(level, before, common);
					}
					else
					{
						foreach (var link in links)
							if (!reachable.Contains(link))
								exclude(level, zone, link);
					}
				}

				return true;
			}
			finally
			{
				ws.Clear();
			}
		}
	}
}
