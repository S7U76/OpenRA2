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
using System.Runtime.CompilerServices;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Common.Pathfinder
{
	public enum Ra2CellEntry
	{
		Outside = -1,
		Ok,
		Category1,
		MovingBlock,
		Category3,
		Category4,
		Category5,
		Temp,
		No
	}

	// Local RA2 1.006 search for ordinary ground cells with a unit cost multiplier.
	public static class Ra2PathSearch
	{
		const ulong One = 1UL << 23;
		internal const int DefaultLimit = 0xfff7;
		const ulong RevisitMargin = 8464105; // Floor of 1.009 in the common fixed-point units.
		// Reconstruct the original table once instead of taking an integer square root for every node.
		static readonly uint[] DistanceTable = Exts.MakeArray(16384,
			i => (uint)Exts.ISqrt((ulong)(8192 + (i & 8191)) << (33 + (i >> 13))));
		static readonly CVec[] Directions =
		{
			new(0, -1), new(1, -1), new(1, 0), new(1, 1),
			new(0, 1), new(-1, 1), new(-1, 0), new(-1, -1)
		};

		static readonly int[] Costs = { 1, 1000, 1, 1, 60, 20, 8 };
		internal static CVec Direction(int index) => Directions[index];
		static readonly uint[] DirectionCostBits =
		{
			0x3a83126f, 0x3ba3d70a, 0x3b03126f, 0x3bc49ba6,
			0x3b449ba6, 0x3be56042, 0x3b83126f, 0x3c03126f
		};

		internal sealed class SearchCheckpoint
		{
			public readonly int Iterations;
			public readonly HashSet<int> RequiredZones = new();
			public readonly HashSet<int> ForbiddenZones = new();
			public readonly OpenSet Open = new();
			public Ra2ZoneRoute Route;
			public int CurrentIndex = -1;
			public int Count;

			public SearchCheckpoint(int iterations) => Iterations = iterations;

			public void Clear()
			{
				Route = null;
				CurrentIndex = -1;
				Count = 0;
				Open.Clear();
				RequiredZones.Clear();
				ForbiddenZones.Clear();
			}
		}

		internal sealed class ZoneSearchCheckpoints : IDisposable
		{
			// Each stage records the zone decisions since the previous saved heap.
			readonly SearchCheckpoint[] stages = { new(256), new(768), new(1536) };
			public Workspace Workspace;
			public SearchCheckpoint ResumeFrom;
			public SearchCheckpoint NextCheckpoint;
			Action<ZoneSearchCheckpoints> onReturn;
			int index;
			Ra2ZoneRoute route;

			public void Attach(Workspace workspace, Action<ZoneSearchCheckpoints> returnCallback)
			{
				Workspace = workspace;
				onReturn = returnCallback;
			}

			// A retry can resume after the last consecutive stage whose cell admissions still agree.
			public void Prepare(Ra2ZoneRoute nextRoute)
			{
				route = nextRoute;
				index = 0;
				while (index < stages.Length && route != null && stages[index].Count > 0)
				{
					var saved = stages[index];
					if (!route.PreservesAdmissions(saved.Route, saved.RequiredZones, saved.ForbiddenZones))
						break;
					index++;
				}

				ResumeFrom = index == 0 ? null : stages[index - 1];
				for (var i = index; i < stages.Length; i++)
					stages[i].Clear();
				NextCheckpoint = route != null && index < stages.Length ? stages[index] : null;
			}

			public void Dispose()
			{
				Prepare(null);
				Workspace?.Reset();
				var callback = onReturn;
				onReturn = null;
				callback?.Invoke(this);
			}

			public void Save(int currentIndex)
			{
				NextCheckpoint.Route = route;
				NextCheckpoint.CurrentIndex = currentIndex;
				NextCheckpoint.Count = Workspace.NodesUsed;
				NextCheckpoint.Open.CopyFrom(Workspace.Open);
				index++;
				NextCheckpoint = index < stages.Length ? stages[index] : null;
			}
		}

		internal static ZoneSearchCheckpoints BorrowZoneCheckpoints()
		{
			var checkpoints = new ZoneSearchCheckpoints();
			checkpoints.Attach(new Workspace(), null);
			return checkpoints;
		}

		internal struct SearchNode
		{
			public CPos Cell;
			public int Parent;
			public ulong Cost;
			public ulong Score;
		}

		internal readonly struct HeapEntry
		{
			public readonly ulong Score;
			public readonly int NodeIndex;

			public HeapEntry(ulong score, int nodeIndex)
			{
				Score = score;
				NodeIndex = nodeIndex;
			}
		}

		internal sealed class Workspace
		{
			readonly Dictionary<CPos, ulong> overflowCosts = new();
			public readonly OpenSet Open = new();
			public SearchNode[] Nodes = new SearchNode[1024];
			public uint[] CostStamps;
			public ulong[] CostValues;
			public uint CostGen;
			public int MapWidth;
			public int MapHeight;
			public MapGridType GridType;
			int nodesUsed;
			public int NodesUsed => nodesUsed;

			public void ConfigureGrid(int width, int height, MapGridType type)
			{
				if (width <= 0 || height <= 0)
					return;

				if (CostStamps == null || MapWidth != width || MapHeight != height)
				{
					MapWidth = width;
					MapHeight = height;
					var length = width * height;
					CostStamps = new uint[length];
					CostValues = new ulong[length];
					CostGen = 0;
				}

				GridType = type;
			}

			public void ResetCosts()
			{
				if (CostStamps != null)
				{
					if (++CostGen == 0)
					{
						Array.Clear(CostStamps, 0, CostStamps.Length);
						CostGen = 1;
					}
				}

				if (overflowCosts.Count > 0)
					overflowCosts.Clear();
			}

			[MethodImpl(MethodImplOptions.AggressiveInlining)]
			public bool TryGetCost(CPos cell, out ulong cost)
			{
				if (CostStamps != null && cell.Layer == 0)
				{
					var uv = cell.ToMPos(GridType);
					if ((uint)uv.U < (uint)MapWidth && (uint)uv.V < (uint)MapHeight)
					{
						var idx = uv.V * MapWidth + uv.U;
						if (CostStamps[idx] == CostGen)
						{
							cost = CostValues[idx];
							return true;
						}

						cost = 0;
						return false;
					}
				}

				return overflowCosts.TryGetValue(cell, out cost);
			}

			[MethodImpl(MethodImplOptions.AggressiveInlining)]
			public void SetCost(CPos cell, ulong cost)
			{
				if (CostStamps != null && cell.Layer == 0)
				{
					var uv = cell.ToMPos(GridType);
					if ((uint)uv.U < (uint)MapWidth && (uint)uv.V < (uint)MapHeight)
					{
						var idx = uv.V * MapWidth + uv.U;
						CostStamps[idx] = CostGen;
						CostValues[idx] = cost;
						return;
					}
				}

				overflowCosts[cell] = cost;
			}

			[MethodImpl(MethodImplOptions.AggressiveInlining)]
			public bool TryGetOverflowCost(CPos cell, out ulong cost) => overflowCosts.TryGetValue(cell, out cost);

			[MethodImpl(MethodImplOptions.AggressiveInlining)]
			public void SetOverflowCost(CPos cell, ulong cost) => overflowCosts[cell] = cost;

			public void RestoreFlat(SearchCheckpoint saved, Ra2ZoneRoute zones, int[] fineZones, int fineStride, int flatWidth)
			{
				ResetCosts();
				nodesUsed = saved.Count;
				Open.CopyFrom(saved.Open);
				var nodes = Nodes;
				for (var i = 0; i < nodesUsed; i++)
				{
					ref readonly var node = ref nodes[i];
					SetCost(node.Cell, node.Cost);
					if (i != 0 && zones.HasNextZone)
					{
						var nx = node.Cell.X + 1;
						var ny = node.Cell.Y + flatWidth;
						if ((uint)nx < (uint)fineStride && (uint)ny < (uint)fineStride && fineZones[ny * fineStride + nx] == zones.NextZoneId)
							zones.AdvanceZone(node.Cell);
					}
				}
			}

			public void Restore(SearchCheckpoint saved, Action<CPos> accept)
			{
				// The saved heap points into this query's node pool. Replay admissions in their original discovery order.
				ResetCosts();
				nodesUsed = saved.Count;
				Open.CopyFrom(saved.Open);
				var nodes = Nodes;
				for (var i = 0; i < nodesUsed; i++)
				{
					ref readonly var node = ref nodes[i];
					SetCost(node.Cell, node.Cost);
					if (i != 0)
						accept(node.Cell);
				}
			}

			[MethodImpl(MethodImplOptions.AggressiveInlining)]
			public int CreateNode(CPos cell, int parent, ulong cost, CPos target, bool truncateCosts, out ulong score)
			{
				var idx = nodesUsed++;
				if (idx >= Nodes.Length)
					Array.Resize(ref Nodes, Nodes.Length * 2);

				score = RoundToBinary32(cost + ApproximateDistance((cell - target).LengthSquared), truncateCosts);
				ref var node = ref Nodes[idx];
				node.Cell = cell;
				node.Parent = parent;
				node.Cost = cost;
				node.Score = score;
				return idx;
			}

			public void Reset()
			{
				ResetCosts();
				Open.Clear();
				nodesUsed = 0;
			}
		}

		// The 1-based heap keeps the left child on equal scores and can replace its root directly.
		internal sealed class OpenSet
		{
			HeapEntry[] heap = new HeapEntry[256];
			int count;

			[MethodImpl(MethodImplOptions.AggressiveInlining)]
			public void Clear() => count = 0;

			public void CopyFrom(OpenSet source)
			{
				var srcCount = source.count;
				if (heap.Length <= srcCount)
					heap = new HeapEntry[Math.Max(srcCount + 1, heap.Length * 2)];
				if (srcCount > 0)
					Array.Copy(source.heap, 1, heap, 1, srcCount);
				count = srcCount;
			}

			[MethodImpl(MethodImplOptions.AggressiveInlining)]
			public void Push(ulong score, int nodeIndex)
			{
				var index = ++count;
				if (index >= heap.Length)
					Array.Resize(ref heap, heap.Length * 2);

				var arr = heap;
				while (index > 1)
				{
					var parent = index >> 1;
					if (arr[parent].Score <= score)
						break;
					arr[index] = arr[parent];
					index = parent;
				}

				arr[index] = new HeapEntry(score, nodeIndex);
			}

			[MethodImpl(MethodImplOptions.AggressiveInlining)]
			public int Take(int candidateIndex, ulong candidateScore)
			{
				var n = count;
				var arr = heap;
				if (n == 0 || (candidateIndex >= 0 && candidateScore < arr[1].Score))
					return candidateIndex;

				var result = arr[1].NodeIndex;
				HeapEntry moving;
				if (candidateIndex < 0)
				{
					moving = arr[n];
					count = --n;
					if (n == 0)
						return result;
				}
				else
					moving = new HeapEntry(candidateScore, candidateIndex);

				var movingScore = moving.Score;
				var index = 1;
				while (true)
				{
					var child = index << 1;
					if (child > n)
						break;
					if (child < n && arr[child + 1].Score < arr[child].Score)
						child++;
					if (movingScore <= arr[child].Score)
						break;

					arr[index] = arr[child];
					index = child;
				}

				arr[index] = moving;
				return result;
			}
		}

		public static List<CPos> Find(CPos source, CPos target, Func<CPos, CPos, Ra2CellEntry> enter,
			int iterationLimit = -1, bool rewriteDirections = true, int reservationCost = 1, Func<CPos, bool> corridor = null) =>
			Find(source, target, enter, null, iterationLimit, rewriteDirections, reservationCost, corridor);

		internal static List<CPos> Find(CPos source, CPos target, Func<CPos, CPos, Ra2CellEntry> enter,
			Func<bool> hasApproach, int iterationLimit = -1, bool rewriteDirections = true, int reservationCost = 1,
			Func<CPos, bool> corridor = null, Func<CPos, bool> canVisit = null, bool truncateCosts = false, Func<CPos, bool> traffic = null) =>
			Find(source, target, enter, hasApproach, out _, iterationLimit, rewriteDirections, reservationCost, corridor, canVisit, truncateCosts, traffic);

		internal static List<CPos> Find(CPos source, CPos target, Func<CPos, CPos, Ra2CellEntry> enter,
			Func<bool> hasApproach, out bool exhausted, int iterationLimit = -1, bool rewriteDirections = true, int reservationCost = 1,
			Func<CPos, bool> corridor = null, Func<CPos, bool> canVisit = null, bool truncateCosts = false, Func<CPos, bool> traffic = null,
			Action<CPos> accept = null) =>
			FindWithCheckpoints(source, target, enter, hasApproach, out exhausted, iterationLimit, rewriteDirections,
				reservationCost, corridor, canVisit, truncateCosts, traffic, accept, null);

		internal struct Ra2CachedCell
		{
			public uint Search;
			public int Height;
			public Ra2CellEntry Entry;
		}

		internal static List<CPos> FindFlatZone(CPos source, CPos target,
			Func<CPos, CPos, Ra2CellEntry> enter, Func<CPos, CPos, Ra2CellEntry> computeEntry,
			Func<bool> hasApproach, Func<CPos, bool> allowsCellFallback, out bool exhausted,
			Ra2ZoneRoute zones, int[] fineZones, int fineStride, int flatWidth,
			Ra2CachedCell[] entryCells, uint entrySearch,
			uint[] admissionCache, uint admissionAttempt,
			uint[] footStamps, uint footGen,
			CellLayer<short> groundCellsCost, ActorMap groundActorMap,
			int iterationLimit = -1, bool rewriteDirections = true, int reservationCost = 1,
			bool truncateCosts = false, Func<CPos, bool> traffic = null,
			ZoneSearchCheckpoints checkpoints = null, Workspace borrowedWorkspace = null,
			CellLayer<byte> cellHeightLayer = null)
		{
			if (checkpoints != null)
			{
				if (checkpoints.ResumeFrom == null)
					checkpoints.Workspace.Reset();
				return FindFlatZoneCore(source, target, enter, computeEntry, hasApproach, allowsCellFallback,
					zones, fineZones, fineStride, flatWidth, entryCells, entrySearch, admissionCache, admissionAttempt,
					footStamps, footGen, groundCellsCost, groundActorMap, cellHeightLayer, iterationLimit, rewriteDirections, reservationCost, truncateCosts, traffic,
					checkpoints.Workspace, out exhausted, checkpoints);
			}

			var workspace = borrowedWorkspace ?? new Workspace();
			try
			{
				workspace.Reset();
				return FindFlatZoneCore(source, target, enter, computeEntry, hasApproach, allowsCellFallback,
					zones, fineZones, fineStride, flatWidth, entryCells, entrySearch, admissionCache, admissionAttempt,
					footStamps, footGen, groundCellsCost, groundActorMap, cellHeightLayer, iterationLimit, rewriteDirections, reservationCost, truncateCosts, traffic,
					workspace, out exhausted, null);
			}
			finally
			{
				if (borrowedWorkspace == null)
					workspace.Reset();
			}
		}

		static List<CPos> FindFlatZoneCore(CPos source, CPos target,
			Func<CPos, CPos, Ra2CellEntry> enter, Func<CPos, CPos, Ra2CellEntry> computeEntry,
			Func<bool> hasApproach, Func<CPos, bool> allowsCellFallback,
			Ra2ZoneRoute zones, int[] fineZones, int fineStride, int flatWidth,
			Ra2CachedCell[] entryCells, uint entrySearch,
			uint[] admissionCache, uint admissionAttempt,
			uint[] footStamps, uint footGen,
			CellLayer<short> groundCellsCost, ActorMap groundActorMap, CellLayer<byte> cellHeightLayer,
			int iterationLimit, bool rewriteDirections, int reservationCost,
			bool truncateCosts, Func<CPos, bool> traffic,
			Workspace workspace, out bool exhausted, ZoneSearchCheckpoints checkpoints)
		{
			exhausted = false;
			var limit = iterationLimit < 0 ? DefaultLimit : iterationLimit;
			var open = workspace.Open;
			var mapWidth = workspace.MapWidth;
			var mapHeight = workspace.MapHeight;
			var costStamps = workspace.CostStamps;
			var costValues = workspace.CostValues;
			var allowedBits = zones.AllowedBits;
			var iterations = 0;
			int currentIndex;
			if (checkpoints?.ResumeFrom is { } saved)
			{
				workspace.RestoreFlat(saved, zones, fineZones, fineStride, flatWidth);
				currentIndex = saved.CurrentIndex;
				iterations = saved.Iterations;
			}
			else
			{
				workspace.SetCost(source, 0);
				currentIndex = workspace.CreateNode(source, -1, 0, target, truncateCosts, out _);
			}

			var costGen = workspace.CostGen;
			var recording = checkpoints?.NextCheckpoint;
			var targetX = target.X;
			var targetY = target.Y;

			while (currentIndex >= 0 && iterations < limit)
			{
				ref readonly var currentNode = ref workspace.Nodes[currentIndex];
				var currentCell = currentNode.Cell;
				if (currentCell.X == targetX && currentCell.Y == targetY && currentCell.Layer == target.Layer)
					break;
				var currentCost = currentNode.Cost;

				if (recording != null && iterations == recording.Iterations)
				{
					checkpoints.Save(currentIndex);
					recording = checkpoints.NextCheckpoint;
				}

				if (iterations == 512 && hasApproach != null && !hasApproach())
					return PathFinder.NoPath;

				var candidateIndex = -1;
				ulong candidateScore = 0;
				var revisitLimit = currentCost + RevisitMargin;
				var fromHeight = 0;
				if (cellHeightLayer != null)
					fromHeight = cellHeightLayer.TryGetValue(currentCell, out var h) ? h : -1;
				for (var direction = 0; direction < 8; direction++)
				{
					var cell = currentCell + Directions[direction];
					var uv = cell.ToMPos(MapGridType.RectangularIsometric);
					var inGrid = (uint)uv.U < (uint)mapWidth && (uint)uv.V < (uint)mapHeight;
					var idx = inGrid ? uv.V * mapWidth + uv.U : -1;

					bool visited;
					ulong previousCost;
					if (inGrid)
					{
						visited = costStamps[idx] == costGen;
						previousCost = visited ? costValues[idx] : 0;
					}
					else
						visited = workspace.TryGetOverflowCost(cell, out previousCost);

					if (visited && previousCost <= revisitLimit)
						continue;

					var fineZoneId = -1;
					var isTarget = cell.X == targetX && cell.Y == targetY && cell.Layer == target.Layer;
					if (!isTarget)
					{
						if (inGrid)
						{
							var packed = admissionCache[idx];
							if ((packed >> 1) == admissionAttempt)
							{
								if ((packed & 1) == 0)
									continue;
							}
							else
							{
								var nx = cell.X + 1;
								var ny = cell.Y + flatWidth;
								fineZoneId = ((uint)nx < (uint)fineStride && (uint)ny < (uint)fineStride)
									? fineZones[ny * fineStride + nx] : 0;
								bool allowed;
								if (recording != null)
								{
									if (fineZoneId == 0)
										allowed = footStamps[idx] == footGen;
									else
									{
										var inside = (allowedBits[fineZoneId >> 5] & (1u << (fineZoneId & 31))) != 0;
										if (inside && recording.RequiredZones.Contains(fineZoneId))
											allowed = true;
										else
										{
											var nearFoot = footStamps[idx] == footGen;
											if (!nearFoot)
												(inside ? recording.RequiredZones : recording.ForbiddenZones).Add(fineZoneId);
											allowed = inside || nearFoot;
										}
									}
								}
								else
								{
									allowed = (fineZoneId != 0 && (allowedBits[fineZoneId >> 5] & (1u << (fineZoneId & 31))) != 0)
										|| footStamps[idx] == footGen;
								}

								admissionCache[idx] = (admissionAttempt << 1) | (allowed ? 1u : 0u);
								if (!allowed)
									continue;
							}
						}
						else if (!allowsCellFallback(cell))
							continue;
					}

					Ra2CellEntry entry;
					if (inGrid && (cellHeightLayer == null || cell.X >= cell.Y))
					{
						ref var savedEntry = ref entryCells[idx];
						if (cellHeightLayer == null)
						{
							if (savedEntry.Search == entrySearch && savedEntry.Height == 0)
								entry = savedEntry.Entry;
							else
							{
								if (fineZoneId < 0)
								{
									var nx = cell.X + 1;
									var ny = cell.Y + flatWidth;
									fineZoneId = ((uint)nx < (uint)fineStride && (uint)ny < (uint)fineStride)
										? fineZones[ny * fineStride + nx] : 0;
								}

								if (fineZoneId > 0 && groundCellsCost != null && groundActorMap != null &&
									groundCellsCost[uv] != PathGraph.MovementCostForUnreachableCell &&
									groundActorMap.IsGroundCellEmpty(uv))
									entry = Ra2CellEntry.Ok;
								else
									entry = computeEntry(currentCell, cell);
								savedEntry = new Ra2CachedCell { Search = entrySearch, Height = 0, Entry = entry };
							}
						}
						else
						{
							if (fromHeight >= 0 && savedEntry.Search == entrySearch && savedEntry.Height == fromHeight)
								entry = savedEntry.Entry;
							else
							{
								var cellHeight = cellHeightLayer[uv];
								if (fineZoneId < 0)
								{
									var nx = cell.X + 1;
									var ny = cell.Y + flatWidth;
									fineZoneId = ((uint)nx < (uint)fineStride && (uint)ny < (uint)fineStride)
										? fineZones[ny * fineStride + nx] : 0;
								}

								if (fineZoneId > 0 && cellHeight == fromHeight && groundCellsCost != null && groundActorMap != null &&
									groundCellsCost[uv] != PathGraph.MovementCostForUnreachableCell &&
									groundActorMap.IsGroundCellEmpty(uv))
									entry = Ra2CellEntry.Ok;
								else
									entry = computeEntry(currentCell, cell);

								if (cellHeight == fromHeight)
									savedEntry = new Ra2CachedCell { Search = entrySearch, Height = cellHeight, Entry = entry };
							}
						}
					}
					else
						entry = enter(currentCell, cell);

					if (entry == Ra2CellEntry.Outside)
						continue;
					if (entry == Ra2CellEntry.No)
					{
						if (cell.X == targetX && cell.Y == targetY && cell.Layer == target.Layer)
							return Materialize(workspace.Nodes, currentIndex, iterations, enter, rewriteDirections, truncateCosts, traffic);
						continue;
					}
					if (visited)
						continue;

					var entryCost = entry == Ra2CellEntry.MovingBlock ? reservationCost : Costs[(int)entry];
					if (traffic != null && traffic(cell))
						entryCost *= 4;

					var step = StepCost(entryCost, direction, truncateCosts);
					var nextCost = RoundToBinary32(currentCost + step, truncateCosts);
					var nextIndex = workspace.CreateNode(cell, currentIndex, nextCost, target, truncateCosts, out var nextScore);
					if (inGrid)
					{
						costStamps[idx] = costGen;
						costValues[idx] = nextCost;
					}
					else
						workspace.SetOverflowCost(cell, nextCost);

					if (zones.HasNextZone)
					{
						if (fineZoneId < 0)
						{
							var nx = cell.X + 1;
							var ny = cell.Y + flatWidth;
							fineZoneId = ((uint)nx < (uint)fineStride && (uint)ny < (uint)fineStride)
								? fineZones[ny * fineStride + nx] : 0;
						}

						if (fineZoneId == zones.NextZoneId)
							zones.AdvanceZone(cell);
					}

					if (candidateIndex < 0 || nextScore < candidateScore)
					{
						if (candidateIndex >= 0)
							open.Push(candidateScore, candidateIndex);
						candidateIndex = nextIndex;
						candidateScore = nextScore;
					}
					else
						open.Push(nextScore, nextIndex);
				}

				currentIndex = open.Take(candidateIndex, candidateScore);
				iterations++;
#if RA2_PATH_PROBE
				PathProbe.LocalNodes++;
#endif
			}

			exhausted = iterations == limit;
			return exhausted ? PathFinder.NoPath : Materialize(workspace.Nodes, currentIndex, iterations, enter, rewriteDirections, truncateCosts, traffic);
		}

		internal static List<CPos> FindWithCheckpoints(CPos source, CPos target, Func<CPos, CPos, Ra2CellEntry> enter,
			Func<bool> hasApproach, out bool exhausted, int iterationLimit = -1, bool rewriteDirections = true, int reservationCost = 1,
			Func<CPos, bool> corridor = null, Func<CPos, bool> canVisit = null, bool truncateCosts = false, Func<CPos, bool> traffic = null,
			Action<CPos> accept = null, ZoneSearchCheckpoints checkpoints = null, Workspace borrowedWorkspace = null,
			Func<CPos, CPos?> layerTransition = null)
		{
#if RA2_PATH_PROBE
			PathProbe.StartRa2Search();
#endif
			exhausted = false;
			if (source == target)
				return PathFinder.NoPath;

			if (checkpoints != null)
			{
				if (checkpoints.ResumeFrom == null)
					checkpoints.Workspace.Reset();
				return FindWithWorkspace(source, target, enter, hasApproach, iterationLimit, rewriteDirections, reservationCost,
					corridor, canVisit, truncateCosts, traffic, checkpoints.Workspace, out exhausted, accept, checkpoints, layerTransition);
			}

			var workspace = borrowedWorkspace ?? new Workspace();
			try
			{
				workspace.Reset();
				return FindWithWorkspace(source, target, enter, hasApproach, iterationLimit, rewriteDirections, reservationCost,
					corridor, canVisit, truncateCosts, traffic, workspace, out exhausted, accept, null, layerTransition);
			}
			finally
			{
				workspace.Reset();
			}
		}

		static List<CPos> FindWithWorkspace(CPos source, CPos target, Func<CPos, CPos, Ra2CellEntry> enter,
			Func<bool> hasApproach, int iterationLimit, bool rewriteDirections, int reservationCost, Func<CPos, bool> corridor,
			Func<CPos, bool> canVisit, bool truncateCosts, Func<CPos, bool> traffic, Workspace workspace, out bool exhausted, Action<CPos> accept,
			ZoneSearchCheckpoints checkpoints, Func<CPos, CPos?> layerTransition)
		{
			exhausted = false;
			var limit = iterationLimit < 0 ? DefaultLimit : iterationLimit;
			var open = workspace.Open;
			var iterations = 0;
			int currentIndex;
			if (checkpoints?.ResumeFrom is { } saved)
			{
				workspace.Restore(saved, accept);
				currentIndex = saved.CurrentIndex;
				iterations = saved.Iterations;
			}
			else
			{
				workspace.SetCost(source, 0);
				currentIndex = workspace.CreateNode(source, -1, 0, target, truncateCosts, out _);
			}

			while (currentIndex >= 0 && iterations < limit)
			{
				ref readonly var currentNode = ref workspace.Nodes[currentIndex];
				var currentCell = currentNode.Cell;
				if (currentCell == target)
					break;
				var currentCost = currentNode.Cost;

				if (checkpoints?.NextCheckpoint is { } nextStage && iterations == nextStage.Iterations)
					checkpoints.Save(currentIndex);

				// A blocked goal can still return a route to a neighbor. Only prune if every approach is cut off.
				if (iterations == 512 && hasApproach != null && !hasApproach())
					return PathFinder.NoPath;

				var candidateIndex = -1;
				ulong candidateScore = 0;
				for (var direction = 0; direction < Directions.Length; direction++)
				{
					var cell = currentCell + Directions[direction];
					var visited = workspace.TryGetCost(cell, out var previousCost);
					if (visited && previousCost <= currentCost + RevisitMargin)
						continue;
					if (cell != target && canVisit != null && !canVisit(cell))
						continue;

					var entry = enter(currentCell, cell);
					if (entry == Ra2CellEntry.Outside)
						continue;
					if (entry == Ra2CellEntry.No)
					{
						if (cell == target)
							return Materialize(workspace.Nodes, currentIndex, iterations, enter, rewriteDirections, truncateCosts, traffic);
						continue;
					}
					// Entry can be checked again without queuing the same cell twice.
					if (visited)
						continue;

					var entryCost = entry == Ra2CellEntry.MovingBlock ? reservationCost : Costs[(int)entry];
					if (traffic?.Invoke(cell) == true)
						entryCost *= 4;

					// Keep detours available when actor occupancy blocks the terrain corridor.
					if (corridor != null && !corridor(cell))
						entryCost++;
					var step = StepCost(entryCost, direction, truncateCosts);
					var nextCost = RoundToBinary32(currentCost + step, truncateCosts);
					var nextIndex = workspace.CreateNode(cell, currentIndex, nextCost, target, truncateCosts, out var nextScore);
					workspace.SetCost(cell, nextCost);
					accept?.Invoke(cell);
					if (candidateIndex < 0 || nextScore < candidateScore)
					{
						if (candidateIndex >= 0)
							open.Push(candidateScore, candidateIndex);
						candidateIndex = nextIndex;
						candidateScore = nextScore;
					}
					else
						open.Push(nextScore, nextIndex);
				}

				if (layerTransition?.Invoke(currentCell) is CPos portalCell)
				{
					var visited = workspace.TryGetCost(portalCell, out var previousCost);
					if (!(visited && previousCost <= currentCost + RevisitMargin) &&
						(portalCell == target || canVisit == null || canVisit(portalCell)))
					{
						var entry = enter(currentCell, portalCell);
						if (entry == Ra2CellEntry.No)
						{
							if (portalCell == target)
								return Materialize(workspace.Nodes, currentIndex, iterations, enter, rewriteDirections, truncateCosts, traffic);
						}
						else if (entry != Ra2CellEntry.Outside && !visited)
						{
							var entryCost = entry == Ra2CellEntry.MovingBlock ? reservationCost : Costs[(int)entry];
							if (traffic?.Invoke(portalCell) == true)
								entryCost *= 4;
							if (corridor != null && !corridor(portalCell))
								entryCost++;
							var step = StepCost(entryCost, 0, truncateCosts);
							var nextCost = RoundToBinary32(currentCost + step, truncateCosts);
							var nextIndex = workspace.CreateNode(portalCell, currentIndex, nextCost, target, truncateCosts, out var nextScore);
							workspace.SetCost(portalCell, nextCost);
							accept?.Invoke(portalCell);
							if (candidateIndex < 0 || nextScore < candidateScore)
							{
								if (candidateIndex >= 0)
									open.Push(candidateScore, candidateIndex);
								candidateIndex = nextIndex;
								candidateScore = nextScore;
							}
							else
								open.Push(nextScore, nextIndex);
						}
					}
				}

				currentIndex = open.Take(candidateIndex, candidateScore);
				iterations++;
#if RA2_PATH_PROBE
				PathProbe.LocalNodes++;
#endif
			}

			exhausted = iterations == limit;
			return exhausted ? PathFinder.NoPath : Materialize(workspace.Nodes, currentIndex, iterations, enter, rewriteDirections, truncateCosts, traffic);
		}

		internal static bool MayReachApproach(CPos source, CPos target, Func<CPos, bool> contains, Func<CPos, CPos, Ra2CellEntry> enter) =>
			MayReachApproachWithin(source, target, contains, enter, 64, null);

		internal static bool MayReachApproachWithin(CPos source, CPos target, Func<CPos, bool> contains,
			Func<CPos, CPos, Ra2CellEntry> enter, int probeLimit, Func<CPos, CPos?> layerTransition = null)
		{
			var visited = new HashSet<CPos>();
			var pending = new Queue<CPos>();
			foreach (var direction in Directions)
			{
				var cell = target + direction;
				if (contains(cell) && visited.Add(cell))
					pending.Enqueue(cell);
			}

			if (layerTransition?.Invoke(target) is CPos targetPortal && contains(targetPortal) && visited.Add(targetPortal))
				pending.Enqueue(targetPortal);

			while (pending.TryDequeue(out var cell))
			{
				if (cell == source || visited.Count > probeLimit)
					return true;

				foreach (var direction in Directions)
				{
					var from = cell + direction;
					if (from == target || visited.Contains(from) || !contains(from))
						continue;

					var entry = enter(from, cell);
					if (entry > Ra2CellEntry.Outside && entry < Ra2CellEntry.No && visited.Add(from))
						pending.Enqueue(from);
				}

				if (layerTransition?.Invoke(cell) is CPos portalFrom &&
					portalFrom != target && !visited.Contains(portalFrom) && contains(portalFrom))
				{
					var entry = enter(portalFrom, cell);
					if (entry > Ra2CellEntry.Outside && entry < Ra2CellEntry.No && visited.Add(portalFrom))
						pending.Enqueue(portalFrom);
				}
			}

			return false;
		}

		static List<CPos> Materialize(SearchNode[] nodes, int nodeIndex, int iterations, Func<CPos, CPos, Ra2CellEntry> enter,
			bool rewriteDirections, bool smoothReversals, Func<CPos, bool> traffic)
		{
			if (nodeIndex < 0 || nodes[nodeIndex].Parent < 0 || iterations == 10000)
				return PathFinder.NoPath;

			var path = new List<CPos>();
			var singleLayer = true;
			var firstLayer = nodes[nodeIndex].Cell.Layer;
			for (var idx = nodeIndex; idx >= 0; idx = nodes[idx].Parent)
			{
				var cell = nodes[idx].Cell;
				if (cell.Layer != firstLayer)
					singleLayer = false;
				path.Add(cell);
			}

			if (rewriteDirections && singleLayer)
			{
				// RA2 clears the temporary traffic flags after both smoothing passes.
				var canStraighten = traffic == null ? enter : CheckTraffic;
				RewriteDiagonalRuns(path, canStraighten);
				if (smoothReversals)
					RewriteFlatReversals(path, canStraighten);
			}
			return path;

			Ra2CellEntry CheckTraffic(CPos from, CPos cell)
			{
				var entry = enter(from, cell);
				return entry == Ra2CellEntry.Ok && traffic(cell) ? Ra2CellEntry.Temp : entry;
			}
		}

		// Ground branch of classic RA2. The native loop processes the first twenty directions.
		static void RewriteFlatReversals(List<CPos> path, Func<CPos, CPos, Ra2CellEntry> enter)
		{
			var directions = new CVec[path.Count - 1];
			for (var i = 0; i < directions.Length; i++)
				directions[i] = path[^(i + 2)] - path[^(i + 1)];

			var source = path[^1];
			var cell = source;
			CPos? reversal = null;
			var reversalIndex = 0;
			var previousReversalIndex = 0;
			var displacement = CVec.Zero;
			var combined = CVec.Zero;
			var span = 0;
			var index = 0;
			for (; index < Math.Min(directions.Length, 20); index++)
			{
				var step = directions[index];
				if (step == CVec.Zero)
					continue;

				var next = displacement + step;
				if (Math.Abs(next.X) < Math.Abs(displacement.X) || Math.Abs(next.Y) < Math.Abs(displacement.Y))
				{
					if (reversal.HasValue)
					{
						previousReversalIndex = reversalIndex;
						combined = reversal.Value - cell;
						span = GridDistance(combined);
					}

					displacement = CVec.Zero;
					reversal = cell;
					reversalIndex = index;
					index--;
					continue;
				}

				displacement = next;
				cell += step;
				combined += step;
				var nextSpan = GridDistance(combined);
				if (nextSpan <= span)
					RewriteFlatReversal(directions, previousReversalIndex, index, cell, enter);
				else
					span = nextSpan;
			}

			if (reversal.HasValue && GridDistance(cell - reversal.Value) < index - reversalIndex - 1)
				RewriteFlatReversal(directions, reversalIndex, index - 1, cell, enter);

			path.Clear();
			path.Add(source);
			cell = source;
			foreach (var step in directions)
				if (step != CVec.Zero)
				{
					cell += step;
					path.Add(cell);
				}

			path.Reverse();
		}

		static int GridDistance(CVec offset) => Math.Max(Math.Abs(offset.X), Math.Abs(offset.Y));

		// locates the start of the contraction. tests diagonal-first, then straight-first.
		static void RewriteFlatReversal(CVec[] directions, int earliest, int last, CPos end, Func<CPos, CPos, Ra2CellEntry> enter)
		{
			var start = end;
			var span = 0;
			var contracted = false;
			var first = last;
			for (; first >= earliest; first--)
			{
				var step = directions[first];
				if (step == CVec.Zero)
					continue;

				start -= step;
				var nextSpan = GridDistance(end - start);
				if (nextSpan <= span)
					contracted = true;
				else if (contracted)
				{
					start += step;
					break;
				}
				else
					span = nextSpan;
			}

			first++;
			var offset = end - start;
			var axes = new CVec(Math.Sign(offset.X), Math.Sign(offset.Y));
			var diagonalCount = Math.Min(Math.Abs(offset.X), Math.Abs(offset.Y));
			var straightCount = GridDistance(offset) - diagonalCount;
			var straight = Math.Abs(offset.X) > Math.Abs(offset.Y) ? new CVec(axes.X, 0) : new CVec(0, axes.Y);
			if (TryReplace(axes, diagonalCount, straight, straightCount))
				return;
			TryReplace(straight, straightCount, axes, diagonalCount);

			bool TryReplace(CVec firstDirection, int firstCount, CVec secondDirection, int secondCount)
			{
				if (firstCount == 0)
					return false;

				var cell = start;
				var count = firstCount + secondCount;
				for (var i = 0; i < count; i++)
				{
					var next = cell + (i < firstCount ? firstDirection : secondDirection);
					var entry = enter(cell, next);
					if (entry != Ra2CellEntry.Ok)
						return false;
					cell = next;
				}

				for (var i = first; i <= last; i++)
					directions[i] = i - first < firstCount ? firstDirection : i - first < count ? secondDirection : CVec.Zero;
				return true;
			}
		}

		static void RewriteDiagonalRuns(List<CPos> path, Func<CPos, CPos, Ra2CellEntry> enter)
		{
			// Workspace in movement order even though IPathFinder returns the route in reverse.
			for (var start = path.Count - 1; start >= 2;)
			{
				var first = path[start - 1] - path[start];
				var turn = start - 1;
				while (turn > 0 && path[turn - 1] - path[turn] == first)
					turn--;

				if (turn == 0)
					break;

				var second = path[turn - 1] - path[turn];
				var step = (first + second) / 2;
				if (first.X != 0 && first.Y != 0 && second.X != 0 && second.Y != 0 && step.LengthSquared == 1)
				{
					var end = turn - 1;
					while (end > 0 && path[end - 1] - path[end] == second)
						end--;

					for (var pairs = Math.Min(start - turn, turn - end); pairs > 0; pairs--)
					{
						var index = turn + pairs;
						var cell = path[index];
						var count = 0;
						for (; count < 2 * pairs; count++)
						{
							if (enter(cell, cell + step) != Ra2CellEntry.Ok)
								break;
							cell += step;
						}

						if (count != 2 * pairs)
							continue;

						cell = path[index];
						for (var j = 1; j < count; j++)
						{
							cell += step;
							path[index - j] = cell;
						}

						break;
					}
				}

				start = turn;
			}
		}

		static ulong StepCost(int baseCost, int direction, bool truncateCosts)
		{
			var bits = DirectionCostBits[direction];
			var fraction = (One | (bits & 0x7fffff)) << ((int)(bits >> 23) - 117);
			return RoundToBinary32(((ulong)baseCost << 33) + fraction, truncateCosts) >> 10;
		}

		internal static ulong ApproximateDistance(int distanceSquared)
		{
			if (distanceSquared == 0)
				return 0;

			var squared = RoundToBinary32((ulong)distanceSquared << 23);
			var exponent = BitOperations.Log2(squared) - 23;
			var mantissaIndex = (squared >> (exponent + 10)) & 8191;
			return (ulong)DistanceTable[(int)mantissaIndex | ((exponent & 1) << 13)] << (exponent / 2);
		}

		// Use fixed-point units to reproduce the native binary32 stores without relying on the host FPU mode.
		static ulong RoundToBinary32(ulong value, bool truncate = false)
		{
			var shift = BitOperations.Log2(value) - 23;
			if (shift <= 0)
				return value;

			var truncated = value >> shift;
			if (truncate)
				return truncated << shift;

			var remainder = value - (truncated << shift);
			var half = 1UL << (shift - 1);
			if (remainder > half || remainder == half && (truncated & 1) != 0)
				truncated++;

			return truncated << shift;
		}
	}
}
