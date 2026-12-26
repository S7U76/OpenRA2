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
using System.Runtime.InteropServices;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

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

		static readonly int[] DirX = { 0, 1, 1, 1, 0, -1, -1, -1 };
		static readonly int[] DirY = { -1, -1, 0, 1, 1, 1, 0, -1 };

		static readonly int[] Costs = { 1, 1000, 1, 1, 60, 20, 8 };
		internal static CVec Direction(int index) => Directions[index];
		static readonly uint[] DirectionCostBits =
		{
			0x3a83126f, 0x3ba3d70a, 0x3b03126f, 0x3bc49ba6,
			0x3b449ba6, 0x3be56042, 0x3b83126f, 0x3c03126f
		};

		static readonly ulong[] StepCostNormal = BuildStepCostTable(false);
		static readonly ulong[] StepCostTrunc = BuildStepCostTable(true);

		static ulong[] BuildStepCostTable(bool truncateCosts)
		{
			var table = new ulong[17 * 8];
			for (var cost = 0; cost <= 16; cost++)
				for (var dir = 0; dir < 8; dir++)
					table[(cost << 3) | dir] = ComputeStepCost(cost, dir, truncateCosts);
			return table;
		}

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

		// Fused per-cell search cost + cached entry state (16 bytes total, single cache line per cell).
		internal struct GridCell
		{
			public ulong Cost;
			public ushort CostStamp;
			public ushort EntryStamp;
			public short EntryHeight;
			public sbyte Entry;
		}

		internal sealed class Workspace
		{
			readonly Dictionary<CPos, ulong> overflowCosts = new();
			public readonly OpenSet Open = new();
			public SearchNode[] Nodes = new SearchNode[1024];
			public GridCell[] GridCells;
			public ushort CostGen;
			public ushort EntryGen;
			public int MapWidth;
			public int MapHeight;
			public MapGridType GridType;
			int nodesUsed;
			public int NodesUsed => nodesUsed;

			public void ConfigureGrid(int width, int height, MapGridType type)
			{
				if (width <= 0 || height <= 0)
					return;

				if (GridCells == null || MapWidth != width || MapHeight != height)
				{
					MapWidth = width;
					MapHeight = height;
					GridCells = new GridCell[width * height];
					CostGen = 0;
					EntryGen = 0;
				}

				GridType = type;
			}

			public ushort BeginEntrySearch()
			{
				if (GridCells != null && ++EntryGen == 0)
				{
					Array.Clear(GridCells, 0, GridCells.Length);
					EntryGen = 1;
					CostGen = 0;
				}

				return EntryGen;
			}

			public void ResetCosts()
			{
				if (GridCells != null)
				{
					if (++CostGen == 0)
					{
						var cells = GridCells;
						for (var i = 0; i < cells.Length; i++)
							cells[i].CostStamp = 0;
						CostGen = 1;
					}
				}

				if (overflowCosts.Count > 0)
					overflowCosts.Clear();
			}

			[MethodImpl(MethodImplOptions.AggressiveInlining)]
			public bool TryGetCost(CPos cell, out ulong cost)
			{
				if (GridCells != null && cell.Layer == 0)
				{
					var uv = cell.ToMPos(GridType);
					if ((uint)uv.U < (uint)MapWidth && (uint)uv.V < (uint)MapHeight)
					{
						ref readonly var gc = ref GridCells[uv.V * MapWidth + uv.U];
						if (gc.CostStamp == CostGen)
						{
							cost = gc.Cost;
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
				if (GridCells != null && cell.Layer == 0)
				{
					var uv = cell.ToMPos(GridType);
					if ((uint)uv.U < (uint)MapWidth && (uint)uv.V < (uint)MapHeight)
					{
						ref var gc = ref GridCells[uv.V * MapWidth + uv.U];
						gc.CostStamp = CostGen;
						gc.Cost = cost;
						return;
					}
				}

				overflowCosts[cell] = cost;
			}

			[MethodImpl(MethodImplOptions.AggressiveInlining)]
			public bool TryGetOverflowCost(CPos cell, out ulong cost) => overflowCosts.TryGetValue(cell, out cost);

			[MethodImpl(MethodImplOptions.AggressiveInlining)]
			public void SetOverflowCost(CPos cell, ulong cost) => overflowCosts[cell] = cost;

			public void RestoreFlat(SearchCheckpoint saved, Ra2ZoneRoute zones, int[] mposFineZones)
			{
				ResetCosts();
				nodesUsed = saved.Count;
				Open.CopyFrom(saved.Open);
				var nodes = Nodes;
				var cells = GridCells;
				var costGen = CostGen;
				var width = MapWidth;
				var height = MapHeight;
				for (var i = 0; i < nodesUsed; i++)
				{
					ref readonly var node = ref nodes[i];
					var cell = node.Cell;
					if (cell.Layer == 0 && cell.X >= cell.Y)
					{
						var u = (cell.X - cell.Y) >> 1;
						var v = cell.X + cell.Y;
						if ((uint)u < (uint)width && (uint)v < (uint)height)
						{
							var idx = v * width + u;
							ref var gc = ref cells[idx];
							gc.CostStamp = costGen;
							gc.Cost = node.Cost;
							if (i != 0 && zones.HasNextZone && mposFineZones[idx] == zones.NextZoneId)
								zones.AdvanceZone(cell);
							continue;
						}
					}

					SetOverflowCost(cell, node.Cost);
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
				return CreateNode(cell, parent, cost, target.X, target.Y, truncateCosts, out score);
			}

			[MethodImpl(MethodImplOptions.AggressiveInlining)]
			public int CreateNode(CPos cell, int parent, ulong cost, int targetX, int targetY, bool truncateCosts, out ulong score)
			{
				var idx = nodesUsed++;
				if (idx >= Nodes.Length)
					Array.Resize(ref Nodes, Nodes.Length * 2);

				var dx = cell.X - targetX;
				var dy = cell.Y - targetY;
				score = RoundToBinary32(cost + ApproximateDistance(dx * dx + dy * dy), truncateCosts);
				ref var node = ref Nodes[idx];
				node.Cell = cell;
				node.Parent = parent;
				node.Cost = cost;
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

				ref var arr = ref MemoryMarshal.GetArrayDataReference(heap);
				while (index > 1)
				{
					var parent = index >> 1;
					var parentEntry = Unsafe.Add(ref arr, parent);
					if (parentEntry.Score <= score)
						break;
					Unsafe.Add(ref arr, index) = parentEntry;
					index = parent;
				}

				Unsafe.Add(ref arr, index) = new HeapEntry(score, nodeIndex);
			}

			[MethodImpl(MethodImplOptions.AggressiveInlining)]
			public int Take(int candidateIndex, ulong candidateScore)
			{
				var n = count;
				if (n == 0)
					return candidateIndex;

				ref var arr = ref MemoryMarshal.GetArrayDataReference(heap);
				var root = Unsafe.Add(ref arr, 1);
				if (candidateIndex >= 0 && candidateScore < root.Score)
					return candidateIndex;

				var result = root.NodeIndex;
				HeapEntry moving;
				if (candidateIndex < 0)
				{
					moving = Unsafe.Add(ref arr, n);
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
					var childEntry = Unsafe.Add(ref arr, child);
					if (child < n)
					{
						var rightEntry = Unsafe.Add(ref arr, child + 1);
						if (rightEntry.Score < childEntry.Score)
						{
							child++;
							childEntry = rightEntry;
						}
					}

					if (movingScore <= childEntry.Score)
						break;

					Unsafe.Add(ref arr, index) = childEntry;
					index = child;
				}

				Unsafe.Add(ref arr, index) = moving;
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

		internal readonly struct FlatEntryContext
		{
			public readonly Actor Self;
			public readonly Player SelfOwner;
			public readonly short[] GroundCostArr;
			public readonly OpenRA.Traits.ActorMapInfluenceNode[] GroundInfluenceArr;
			public readonly byte[] CellHeightArr;
			public readonly int SelfEntryFacing;
			public readonly bool NativeGroup;
			public readonly bool CanCheckIdle;
			public readonly bool CanInlineOccupied;
			public readonly bool GroundTerrainGuaranteed;

			public FlatEntryContext(Actor self, short[] groundCostArr, OpenRA.Traits.ActorMapInfluenceNode[] groundInfluenceArr,
				byte[] cellHeightArr, int selfEntryFacing, bool nativeGroup, bool canCheckIdle, bool canInlineOccupied,
				bool groundTerrainGuaranteed)
			{
				Self = self;
				SelfOwner = self?.Owner;
				GroundCostArr = groundCostArr;
				GroundInfluenceArr = groundInfluenceArr;
				CellHeightArr = cellHeightArr;
				SelfEntryFacing = selfEntryFacing;
				NativeGroup = nativeGroup;
				CanCheckIdle = canCheckIdle;
				CanInlineOccupied = canInlineOccupied;
				GroundTerrainGuaranteed = groundTerrainGuaranteed;
			}
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		static bool TryClassifyInlineOccupied(OpenRA.Traits.ActorMapInfluenceNode head, CPos cell, in FlatEntryContext ctx, out Ra2CellEntry result)
		{
			var self = ctx.Self;
			var selfOwner = ctx.SelfOwner;

			// Fast path for the common single-occupant ground cell.
			if (head.Next == null)
			{
				var other = head.Actor;
				if (other == self || head.OccupiesSpace is not Mobile mobile || !mobile.IsPlainGroundBlocker)
				{
					result = default;
					return false;
				}

				if (other.Owner != selfOwner)
				{
					result = mobile.HasIncomingFullCellReservation(cell) ? Ra2CellEntry.MovingBlock : Ra2CellEntry.No;
					return true;
				}

				if (ctx.NativeGroup)
				{
					result = mobile.ClassifyNativeSingleFriendlyCell(other, cell, ctx.SelfEntryFacing, ctx.CanCheckIdle);
					return true;
				}

				if (mobile.IsTraitDisabled || mobile.IsTraitPaused)
				{
					result = Ra2CellEntry.No;
					return true;
				}

				if (mobile.HasIncomingFullCellReservation(cell))
					result = Ra2CellEntry.MovingBlock;
				else if (ctx.CanCheckIdle && mobile.Info.Ra2IdleDriveBlocker &&
					mobile.FromCell == cell && mobile.ToCell == cell && mobile.ToSubCell == SubCell.FullCell &&
					!mobile.CurrentMovementTypes.HasMovementType(MovementType.Horizontal))
					result = Ra2CellEntry.Temp;
				else
					result = Ra2CellEntry.No;
				return true;
			}

			var grpValid = ctx.NativeGroup;
			var released = false;
			var reserved = false;
			var stationary = false;
			var allReserved = true;
			var allIdle = ctx.CanCheckIdle;
			var anyOther = false;

			for (var node = head; node != null; node = node.Next)
			{
				var other = node.Actor;
				if (other == self || node.OccupiesSpace is not Mobile mobile || !mobile.IsPlainGroundBlocker)
				{
					result = default;
					return false;
				}

				anyOther = true;
				var hasIncoming = (grpValid || allReserved) && mobile.HasIncomingFullCellReservation(cell);

				if (grpValid)
				{
					if (other.Owner != selfOwner)
						grpValid = false;
					else if (mobile.GroupDriveBodyReleased(cell))
						released = true;
					else if (hasIncoming ||
						(!mobile.IsTraitDisabled && !mobile.IsTraitPaused && !mobile.IsImmovable &&
						!mobile.IsMovingBetweenCells &&
						ctx.SelfEntryFacing != Ra2PathFinder.EntryFacing(mobile.Facing, 0x7fff) &&
						(mobile.TurnToMove || Ra2PathFinder.ActiveMove(other) is { IsCanceling: false })))
						reserved = true;
					else if (mobile.UsesRa2GroundMovement && !mobile.IsTraitDisabled && !mobile.IsTraitPaused &&
						mobile.FromCell == cell && mobile.ToCell == cell && mobile.ToSubCell == SubCell.FullCell &&
						!mobile.CurrentMovementTypes.HasMovementType(MovementType.Horizontal))
						stationary = true;
					else
						grpValid = false;
				}

				if (allReserved && !hasIncoming)
					allReserved = false;

				if (allIdle && (other.Owner != selfOwner || !mobile.Info.Ra2IdleDriveBlocker ||
					mobile.IsTraitDisabled || mobile.IsTraitPaused ||
					mobile.FromCell != cell || mobile.ToCell != cell || mobile.ToSubCell != SubCell.FullCell ||
					mobile.CurrentMovementTypes.HasMovementType(MovementType.Horizontal)))
					allIdle = false;
			}

			if (grpValid)
			{
				if (stationary)
				{
					result = Ra2CellEntry.Temp;
					return true;
				}

				if (reserved)
				{
					result = Ra2CellEntry.MovingBlock;
					return true;
				}

				if (released)
				{
					result = Ra2CellEntry.Ok;
					return true;
				}
			}

			if (!anyOther)
				result = Ra2CellEntry.No;
			else if (allReserved)
				result = Ra2CellEntry.MovingBlock;
			else
				result = allIdle ? Ra2CellEntry.Temp : Ra2CellEntry.No;
			return true;
		}

		internal static List<CPos> FindFlatZone(CPos source, CPos target,
			Func<CPos, CPos, Ra2CellEntry> enter, Func<CPos, CPos, Ra2CellEntry> computeEntry,
			Func<bool> hasApproach, Func<CPos, bool> allowsCellFallback, out bool exhausted,
			Ra2ZoneRoute zones, int[] mposFineZones, ushort entryGen,
			uint[] admissionCache, uint admissionAttempt,
			byte[] footStamps, byte footGen,
			in FlatEntryContext entryCtx,
			int iterationLimit = -1, bool rewriteDirections = true, int reservationCost = 1,
			bool truncateCosts = false, HashSet<CPos> trafficCells = null,
			ZoneSearchCheckpoints checkpoints = null, Workspace borrowedWorkspace = null)
		{
			if (checkpoints != null)
			{
				if (checkpoints.ResumeFrom == null)
					checkpoints.Workspace.Reset();
				return FindFlatZoneCore(source, target, enter, computeEntry, hasApproach, allowsCellFallback,
					zones, mposFineZones, entryGen, admissionCache, admissionAttempt,
					footStamps, footGen, in entryCtx, iterationLimit, rewriteDirections, reservationCost, truncateCosts, trafficCells,
					checkpoints.Workspace, out exhausted, checkpoints);
			}

			var workspace = borrowedWorkspace ?? new Workspace();
			try
			{
				workspace.Reset();
				return FindFlatZoneCore(source, target, enter, computeEntry, hasApproach, allowsCellFallback,
					zones, mposFineZones, entryGen, admissionCache, admissionAttempt,
					footStamps, footGen, in entryCtx, iterationLimit, rewriteDirections, reservationCost, truncateCosts, trafficCells,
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
			Ra2ZoneRoute zones, int[] mposFineZones, ushort entryGen,
			uint[] admissionCache, uint admissionAttempt,
			byte[] footStamps, byte footGen,
			in FlatEntryContext entryCtx,
			int iterationLimit, bool rewriteDirections, int reservationCost,
			bool truncateCosts, HashSet<CPos> trafficCells,
			Workspace workspace, out bool exhausted, ZoneSearchCheckpoints checkpoints)
		{
			exhausted = false;
			var limit = iterationLimit < 0 ? DefaultLimit : iterationLimit;
			var open = workspace.Open;
			var mapWidth = workspace.MapWidth;
			var mapHeight = workspace.MapHeight;
			var gridCells = workspace.GridCells;
			var allowedBits = zones.AllowedBits;
			var groundCostArr = entryCtx.GroundCostArr;
			var groundInfluenceArr = entryCtx.GroundInfluenceArr;
			var cellHeightArr = entryCtx.CellHeightArr;
			var canInlineOccupied = entryCtx.CanInlineOccupied;
			var groundTerrainGuaranteed = entryCtx.GroundTerrainGuaranteed;
			var stepCostTable = truncateCosts ? StepCostTrunc : StepCostNormal;
			var maxInteriorU = mapWidth - 2;
			var maxInteriorV = mapHeight - 4;
			var canFastInterior = maxInteriorU > 0 && maxInteriorV > 0 && footGen == 0 &&
				gridCells.Length >= mapWidth * mapHeight &&
				mposFineZones.Length >= mapWidth * mapHeight &&
				footStamps.Length >= mapWidth * mapHeight &&
				(groundInfluenceArr == null || groundInfluenceArr.Length >= mapWidth * mapHeight);

			// Parity-indexed MPos linear index deltas for the 8 cardinal/diagonal directions:
			// p = (curX ^ curY) & 1.
			Span<int> idxDeltaEven = stackalloc int[8];
			idxDeltaEven[0] = -mapWidth;
			idxDeltaEven[1] = 1;
			idxDeltaEven[2] = mapWidth;
			idxDeltaEven[3] = mapWidth + mapWidth;
			idxDeltaEven[4] = mapWidth - 1;
			idxDeltaEven[5] = -1;
			idxDeltaEven[6] = -mapWidth - 1;
			idxDeltaEven[7] = -mapWidth - mapWidth;

			Span<int> idxDeltaOdd = stackalloc int[8];
			idxDeltaOdd[0] = -mapWidth + 1;
			idxDeltaOdd[1] = 1;
			idxDeltaOdd[2] = mapWidth + 1;
			idxDeltaOdd[3] = mapWidth + mapWidth;
			idxDeltaOdd[4] = mapWidth;
			idxDeltaOdd[5] = -1;
			idxDeltaOdd[6] = -mapWidth;
			idxDeltaOdd[7] = -mapWidth - mapWidth;

			var iterations = 0;
			int currentIndex;
			if (checkpoints?.ResumeFrom is { } saved)
			{
				workspace.RestoreFlat(saved, zones, mposFineZones);
				currentIndex = saved.CurrentIndex;
				iterations = saved.Iterations;
			}
			else
			{
				workspace.SetCost(source, 0);
				currentIndex = workspace.CreateNode(source, -1, 0, target.X, target.Y, truncateCosts, out _);
			}

			var costGen = workspace.CostGen;
			var recording = checkpoints?.NextCheckpoint;
			var targetX = target.X;
			var targetY = target.Y;
			ref var gridRef = ref MemoryMarshal.GetArrayDataReference(gridCells);
			ref var fineZonesRef = ref MemoryMarshal.GetArrayDataReference(mposFineZones);
			ref var footRef = ref MemoryMarshal.GetArrayDataReference(footStamps);
			ref var influenceRef = ref (groundInfluenceArr != null
				? ref MemoryMarshal.GetArrayDataReference(groundInfluenceArr)
				: ref Unsafe.NullRef<OpenRA.Traits.ActorMapInfluenceNode>());
			ref var dirXRef = ref MemoryMarshal.GetArrayDataReference(DirX);
			ref var dirYRef = ref MemoryMarshal.GetArrayDataReference(DirY);
			ref var stepCostRef = ref MemoryMarshal.GetArrayDataReference(stepCostTable);
			ref var costsRef = ref MemoryMarshal.GetArrayDataReference(Costs);
			ref var allowedBitsRef = ref MemoryMarshal.GetArrayDataReference(allowedBits);

			while (currentIndex >= 0 && iterations < limit)
			{
				ref readonly var currentNode = ref workspace.Nodes[currentIndex];
				var currentCell = currentNode.Cell;
				var curX = currentCell.X;
				var curY = currentCell.Y;
				if (curX == targetX && curY == targetY)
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
				var curU = (curX - curY) >> 1;
				var curV = curX + curY;
				var curIdx = curV * mapWidth + curU;
				var fromHeight = (short)0;
				if (cellHeightArr != null)
				{
					fromHeight = curX >= curY && (uint)curU < (uint)mapWidth && (uint)curV < (uint)mapHeight
						? (short)cellHeightArr[curIdx]
						: (short)-1;
				}

				if (canFastInterior && recording == null && curX >= curY &&
					(uint)(curU - 1) < (uint)maxInteriorU && (uint)(curV - 2) < (uint)maxInteriorV)
				{
					var idxDeltas = ((curX ^ curY) & 1) == 0 ? idxDeltaEven : idxDeltaOdd;
					for (var direction = 0; direction < 8; direction++)
					{
						var idx = curIdx + idxDeltas[direction];
						ref var gc = ref Unsafe.Add(ref gridRef, idx);
						var visited = gc.CostStamp == costGen;
						if (visited && gc.Cost <= revisitLimit)
							continue;

						var cellX = curX + Unsafe.Add(ref dirXRef, direction);
						var cellY = curY + Unsafe.Add(ref dirYRef, direction);
						var fineZoneId = Unsafe.Add(ref fineZonesRef, idx);
						var isTarget = cellX == targetX && cellY == targetY;
						if (!isTarget)
						{
							if ((fineZoneId == 0 || (Unsafe.Add(ref allowedBitsRef, fineZoneId >> 5) & (1u << (fineZoneId & 31))) == 0) &&
								Unsafe.Add(ref footRef, idx) == 0)
								continue;
						}

						var cell = new CPos(cellX, cellY);
						Ra2CellEntry entry;
						if (cellHeightArr == null)
						{
							if (gc.EntryStamp == entryGen && gc.EntryHeight == 0)
								entry = (Ra2CellEntry)gc.Entry;
							else
							{
								if (fineZoneId > 0 && groundInfluenceArr != null &&
									(groundTerrainGuaranteed || (groundCostArr != null && groundCostArr[idx] != PathGraph.MovementCostForUnreachableCell)))
								{
									var head = Unsafe.Add(ref influenceRef, idx);
									if (head == null)
										entry = Ra2CellEntry.Ok;
									else if (!canInlineOccupied || !TryClassifyInlineOccupied(head, cell, in entryCtx, out entry))
										entry = computeEntry(currentCell, cell);
								}
								else
									entry = computeEntry(currentCell, cell);

								gc.EntryStamp = entryGen;
								gc.EntryHeight = 0;
								gc.Entry = (sbyte)entry;
							}
						}
						else
						{
							if (fromHeight >= 0 && gc.EntryStamp == entryGen && gc.EntryHeight == fromHeight)
								entry = (Ra2CellEntry)gc.Entry;
							else
							{
								var cellHeight = (short)cellHeightArr[idx];
								if (fineZoneId > 0 && cellHeight == fromHeight && groundInfluenceArr != null &&
									(groundTerrainGuaranteed || (groundCostArr != null && groundCostArr[idx] != PathGraph.MovementCostForUnreachableCell)))
								{
									var head = Unsafe.Add(ref influenceRef, idx);
									if (head == null)
										entry = Ra2CellEntry.Ok;
									else if (!canInlineOccupied || !TryClassifyInlineOccupied(head, cell, in entryCtx, out entry))
										entry = computeEntry(currentCell, cell);
								}
								else
									entry = computeEntry(currentCell, cell);

								if (cellHeight == fromHeight)
								{
									gc.EntryStamp = entryGen;
									gc.EntryHeight = cellHeight;
									gc.Entry = (sbyte)entry;
								}
							}
						}

						if (entry == Ra2CellEntry.Outside)
							continue;
						if (entry == Ra2CellEntry.No)
						{
							if (isTarget)
								return MaterializeFlat(workspace.Nodes, currentIndex, iterations, enter, rewriteDirections, truncateCosts, trafficCells,
									gridCells, entryGen, cellHeightArr, mapWidth, mapHeight);
							continue;
						}

						if (visited)
							continue;

						var entryCost = entry == Ra2CellEntry.MovingBlock ? reservationCost : Unsafe.Add(ref costsRef, (int)entry);
						if (trafficCells != null && trafficCells.Contains(cell))
							entryCost *= 4;

						var step = (uint)entryCost <= 16u
							? Unsafe.Add(ref stepCostRef, (entryCost << 3) | direction)
							: ComputeStepCost(entryCost, direction, truncateCosts);
						var nextCost = RoundToBinary32(currentCost + step, truncateCosts);
						var nextIndex = workspace.CreateNode(cell, currentIndex, nextCost, targetX, targetY, truncateCosts, out var nextScore);
						gc.CostStamp = costGen;
						gc.Cost = nextCost;

						if (zones.HasNextZone && fineZoneId == zones.NextZoneId)
							zones.AdvanceZone(cell);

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
				else
				{
					for (var direction = 0; direction < 8; direction++)
					{
						var cellX = curX + Unsafe.Add(ref dirXRef, direction);
						var cellY = curY + Unsafe.Add(ref dirYRef, direction);
						if (cellX < cellY)
							continue;

						var u = (cellX - cellY) >> 1;
						var v = cellX + cellY;
						var inGrid = (uint)u < (uint)mapWidth && (uint)v < (uint)mapHeight;
						var idx = inGrid ? v * mapWidth + u : -1;

						bool visited;
						ulong previousCost;
						if (inGrid)
						{
							ref readonly var gc = ref gridCells[idx];
							visited = gc.CostStamp == costGen;
							previousCost = visited ? gc.Cost : 0;
						}
						else
							visited = workspace.TryGetOverflowCost(new CPos(cellX, cellY), out previousCost);

						if (visited && previousCost <= revisitLimit)
							continue;

						var fineZoneId = inGrid ? mposFineZones[idx] : 0;
						var isTarget = cellX == targetX && cellY == targetY;
						if (!isTarget)
						{
							if (inGrid)
							{
								if (recording != null)
								{
									var packed = admissionCache[idx];
									if ((packed >> 1) == admissionAttempt)
									{
										if ((packed & 1) == 0)
											continue;
									}
									else
									{
										bool allowed;
										if (fineZoneId == 0)
											allowed = footGen == 0 ? footStamps[idx] != 0 : footStamps[idx] == footGen;
										else
										{
											var inside = (allowedBits[fineZoneId >> 5] & (1u << (fineZoneId & 31))) != 0;
											if (inside && recording.RequiredZones.Contains(fineZoneId))
												allowed = true;
											else
											{
												var nearFoot = footGen == 0 ? footStamps[idx] != 0 : footStamps[idx] == footGen;
												if (!nearFoot)
													(inside ? recording.RequiredZones : recording.ForbiddenZones).Add(fineZoneId);
												allowed = inside || nearFoot;
											}
										}

										admissionCache[idx] = (admissionAttempt << 1) | (allowed ? 1u : 0u);
										if (!allowed)
											continue;
									}
								}
								else if ((fineZoneId == 0 || (allowedBits[fineZoneId >> 5] & (1u << (fineZoneId & 31))) == 0) &&
									(footGen == 0 ? footStamps[idx] == 0 : footStamps[idx] != footGen))
									continue;
							}
							else if (!allowsCellFallback(new CPos(cellX, cellY)))
								continue;
						}

						var cell = new CPos(cellX, cellY);
						Ra2CellEntry entry;
						if (inGrid)
						{
							ref var gc = ref gridCells[idx];
							if (cellHeightArr == null)
							{
								if (gc.EntryStamp == entryGen && gc.EntryHeight == 0)
									entry = (Ra2CellEntry)gc.Entry;
								else
								{
									if (fineZoneId > 0 && groundInfluenceArr != null &&
										(groundTerrainGuaranteed || (groundCostArr != null && groundCostArr[idx] != PathGraph.MovementCostForUnreachableCell)))
									{
										var head = groundInfluenceArr[idx];
										if (head == null)
											entry = Ra2CellEntry.Ok;
										else if (!canInlineOccupied || !TryClassifyInlineOccupied(head, cell, in entryCtx, out entry))
											entry = computeEntry(currentCell, cell);
									}
									else
										entry = computeEntry(currentCell, cell);

									gc.EntryStamp = entryGen;
									gc.EntryHeight = 0;
									gc.Entry = (sbyte)entry;
								}
							}
							else
							{
								if (fromHeight >= 0 && gc.EntryStamp == entryGen && gc.EntryHeight == fromHeight)
									entry = (Ra2CellEntry)gc.Entry;
								else
								{
									var cellHeight = (short)cellHeightArr[idx];
									if (fineZoneId > 0 && cellHeight == fromHeight && groundInfluenceArr != null &&
										(groundTerrainGuaranteed || (groundCostArr != null && groundCostArr[idx] != PathGraph.MovementCostForUnreachableCell)))
									{
										var head = groundInfluenceArr[idx];
										if (head == null)
											entry = Ra2CellEntry.Ok;
										else if (!canInlineOccupied || !TryClassifyInlineOccupied(head, cell, in entryCtx, out entry))
											entry = computeEntry(currentCell, cell);
									}
									else
										entry = computeEntry(currentCell, cell);

									if (cellHeight == fromHeight)
									{
										gc.EntryStamp = entryGen;
										gc.EntryHeight = cellHeight;
										gc.Entry = (sbyte)entry;
									}
								}
							}
						}
						else
							entry = enter(currentCell, cell);

						if (entry == Ra2CellEntry.Outside)
							continue;
						if (entry == Ra2CellEntry.No)
						{
							if (isTarget)
								return MaterializeFlat(workspace.Nodes, currentIndex, iterations, enter, rewriteDirections, truncateCosts, trafficCells,
									gridCells, entryGen, cellHeightArr, mapWidth, mapHeight);
							continue;
						}

						if (visited)
							continue;

						var entryCost = entry == Ra2CellEntry.MovingBlock ? reservationCost : Unsafe.Add(ref costsRef, (int)entry);
						if (trafficCells != null && trafficCells.Contains(cell))
							entryCost *= 4;

						var step = (uint)entryCost <= 16u
							? Unsafe.Add(ref stepCostRef, (entryCost << 3) | direction)
							: ComputeStepCost(entryCost, direction, truncateCosts);
						var nextCost = RoundToBinary32(currentCost + step, truncateCosts);
						var nextIndex = workspace.CreateNode(cell, currentIndex, nextCost, targetX, targetY, truncateCosts, out var nextScore);
						if (inGrid)
						{
							ref var gc = ref gridCells[idx];
							gc.CostStamp = costGen;
							gc.Cost = nextCost;
						}
						else
							workspace.SetOverflowCost(cell, nextCost);

						if (zones.HasNextZone && fineZoneId == zones.NextZoneId)
							zones.AdvanceZone(cell);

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

				currentIndex = open.Take(candidateIndex, candidateScore);
				iterations++;
#if RA2_PATH_PROBE
				PathProbe.LocalNodes++;
#endif
			}

			exhausted = iterations == limit;
			return exhausted ? PathFinder.NoPath : MaterializeFlat(workspace.Nodes, currentIndex, iterations, enter, rewriteDirections, truncateCosts, trafficCells,
				gridCells, entryGen, cellHeightArr, mapWidth, mapHeight);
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

		[ThreadStatic]
		static HashSet<CPos> scratchApproachVisited;

		[ThreadStatic]
		static Queue<CPos> scratchApproachPending;

		[ThreadStatic]
		static CVec[] scratchReversalDirections;

		internal static bool MayReachApproach(CPos source, CPos target, Func<CPos, bool> contains, Func<CPos, CPos, Ra2CellEntry> enter) =>
			MayReachApproachWithin(source, target, contains, enter, 64, null);

		internal static bool MayReachApproachWithin(CPos source, CPos target, Func<CPos, bool> contains,
			Func<CPos, CPos, Ra2CellEntry> enter, int probeLimit, Func<CPos, CPos?> layerTransition = null)
		{
			var visited = scratchApproachVisited ??= new HashSet<CPos>(128);
			var pending = scratchApproachPending ??= new Queue<CPos>(128);
			visited.Clear();
			pending.Clear();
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

			var len = 0;
			for (var idx = nodeIndex; idx >= 0; idx = nodes[idx].Parent)
				len++;

			var path = new List<CPos>(len);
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
				var probe = new DelegateSmoothProbe(enter, traffic);
				RewriteDiagonalRuns(path, in probe);
				if (smoothReversals)
					RewriteFlatReversals(path, in probe);
			}

			return path;
		}

		static List<CPos> MaterializeFlat(SearchNode[] nodes, int nodeIndex, int iterations, Func<CPos, CPos, Ra2CellEntry> enter,
			bool rewriteDirections, bool smoothReversals, HashSet<CPos> trafficCells,
			GridCell[] gridCells, ushort entryGen, byte[] cellHeightArr, int mapWidth, int mapHeight)
		{
			if (nodeIndex < 0 || nodes[nodeIndex].Parent < 0 || iterations == 10000)
				return PathFinder.NoPath;

			var len = 0;
			for (var idx = nodeIndex; idx >= 0; idx = nodes[idx].Parent)
				len++;

			var path = new List<CPos>(len);
			for (var idx = nodeIndex; idx >= 0; idx = nodes[idx].Parent)
				path.Add(nodes[idx].Cell);

			if (rewriteDirections)
			{
				var probe = new FlatSmoothProbe(enter, trafficCells, gridCells, entryGen, cellHeightArr, mapWidth, mapHeight);
				RewriteDiagonalRuns(path, in probe);
				if (smoothReversals)
					RewriteFlatReversals(path, in probe);
			}

			return path;
		}

		interface ISmoothEntryProbe
		{
			bool IsOk(CPos from, CPos next);
		}

		readonly struct DelegateSmoothProbe : ISmoothEntryProbe
		{
			readonly Func<CPos, CPos, Ra2CellEntry> enter;
			readonly Func<CPos, bool> traffic;

			public DelegateSmoothProbe(Func<CPos, CPos, Ra2CellEntry> enter, Func<CPos, bool> traffic)
			{
				this.enter = enter;
				this.traffic = traffic;
			}

			[MethodImpl(MethodImplOptions.AggressiveInlining)]
			public bool IsOk(CPos from, CPos next)
			{
				var entry = enter(from, next);
				return entry == Ra2CellEntry.Ok && (traffic == null || !traffic(next));
			}
		}

		readonly struct FlatSmoothProbe : ISmoothEntryProbe
		{
			readonly Func<CPos, CPos, Ra2CellEntry> enter;
			readonly HashSet<CPos> trafficCells;
			readonly GridCell[] gridCells;
			readonly ushort entryGen;
			readonly byte[] cellHeightArr;
			readonly int mapWidth;
			readonly int mapHeight;

			public FlatSmoothProbe(Func<CPos, CPos, Ra2CellEntry> enter, HashSet<CPos> trafficCells,
				GridCell[] gridCells, ushort entryGen, byte[] cellHeightArr, int mapWidth, int mapHeight)
			{
				this.enter = enter;
				this.trafficCells = trafficCells;
				this.gridCells = gridCells;
				this.entryGen = entryGen;
				this.cellHeightArr = cellHeightArr;
				this.mapWidth = mapWidth;
				this.mapHeight = mapHeight;
			}

			[MethodImpl(MethodImplOptions.AggressiveInlining)]
			public bool IsOk(CPos from, CPos next)
			{
				Ra2CellEntry entry;
				if (next.X >= next.Y)
				{
					var u = (next.X - next.Y) >> 1;
					var v = next.X + next.Y;
					if ((uint)u < (uint)mapWidth && (uint)v < (uint)mapHeight)
					{
						ref readonly var gc = ref gridCells[v * mapWidth + u];
						if (gc.EntryStamp == entryGen)
						{
							if (cellHeightArr == null)
							{
								if (gc.EntryHeight == 0)
								{
									entry = (Ra2CellEntry)gc.Entry;
									return entry == Ra2CellEntry.Ok && (trafficCells == null || !trafficCells.Contains(next));
								}
							}
							else if (from.X >= from.Y)
							{
								var fu = (from.X - from.Y) >> 1;
								var fv = from.X + from.Y;
								if ((uint)fu < (uint)mapWidth && (uint)fv < (uint)mapHeight &&
									gc.EntryHeight == cellHeightArr[fv * mapWidth + fu])
								{
									entry = (Ra2CellEntry)gc.Entry;
									return entry == Ra2CellEntry.Ok && (trafficCells == null || !trafficCells.Contains(next));
								}
							}
						}
					}
				}

				entry = enter(from, next);
				return entry == Ra2CellEntry.Ok && (trafficCells == null || !trafficCells.Contains(next));
			}
		}

		// Ground branch of classic RA2. The native loop processes the first twenty directions.
		static void RewriteFlatReversals<TProbe>(List<CPos> path, in TProbe probe)
			where TProbe : struct, ISmoothEntryProbe
		{
			var dirCount = path.Count - 1;
			if (dirCount <= 0)
				return;

			var directions = scratchReversalDirections;
			if (directions == null || directions.Length < dirCount)
				directions = scratchReversalDirections = new CVec[Math.Max(64, dirCount)];

			for (var i = 0; i < dirCount; i++)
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
			for (; index < Math.Min(dirCount, 20); index++)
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
					RewriteFlatReversal(directions, previousReversalIndex, index, cell, in probe);
				else
					span = nextSpan;
			}

			if (reversal.HasValue && GridDistance(cell - reversal.Value) < index - reversalIndex - 1)
				RewriteFlatReversal(directions, reversalIndex, index - 1, cell, in probe);

			path.Clear();
			path.Add(source);
			cell = source;
			for (var i = 0; i < dirCount; i++)
			{
				var step = directions[i];
				if (step != CVec.Zero)
				{
					cell += step;
					path.Add(cell);
				}
			}

			path.Reverse();
		}

		static int GridDistance(CVec offset) => Math.Max(Math.Abs(offset.X), Math.Abs(offset.Y));

		// locates the start of the contraction. tests diagonal-first, then straight-first.
		static void RewriteFlatReversal<TProbe>(CVec[] directions, int earliest, int last, CPos end, in TProbe probe)
			where TProbe : struct, ISmoothEntryProbe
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
			if (TryReplaceReversal(directions, start, first, last, axes, diagonalCount, straight, straightCount, in probe))
				return;
			TryReplaceReversal(directions, start, first, last, straight, straightCount, axes, diagonalCount, in probe);
		}

		static bool TryReplaceReversal<TProbe>(CVec[] directions, CPos start, int first, int last,
			CVec firstDirection, int firstCount, CVec secondDirection, int secondCount, in TProbe probe)
			where TProbe : struct, ISmoothEntryProbe
		{
			if (firstCount == 0)
				return false;

			var cell = start;
			var count = firstCount + secondCount;
			for (var i = 0; i < count; i++)
			{
				var next = cell + (i < firstCount ? firstDirection : secondDirection);
				if (!probe.IsOk(cell, next))
					return false;
				cell = next;
			}

			for (var i = first; i <= last; i++)
				directions[i] = i - first < firstCount ? firstDirection : i - first < count ? secondDirection : CVec.Zero;
			return true;
		}

		static void RewriteDiagonalRuns<TProbe>(List<CPos> path, in TProbe probe)
			where TProbe : struct, ISmoothEntryProbe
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
							if (!probe.IsOk(cell, cell + step))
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

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		static ulong StepCost(int baseCost, int direction, bool truncateCosts)
		{
			if ((uint)baseCost <= 16u)
				return (truncateCosts ? StepCostTrunc : StepCostNormal)[(baseCost << 3) | direction];
			return ComputeStepCost(baseCost, direction, truncateCosts);
		}

		static ulong ComputeStepCost(int baseCost, int direction, bool truncateCosts)
		{
			var bits = DirectionCostBits[direction];
			var fraction = (One | (bits & 0x7fffff)) << ((int)(bits >> 23) - 117);
			return RoundToBinary32(((ulong)baseCost << 33) + fraction, truncateCosts) >> 10;
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		internal static ulong ApproximateDistance(int distanceSquared)
		{
			if (distanceSquared == 0)
				return 0;

			// For all d2 < 2^24, ((ulong)d2 << 23) has zero rounding remainder in binary32.
			if ((uint)distanceSquared < (1u << 24))
			{
				var exp = BitOperations.Log2((uint)distanceSquared);
				var mantissa = (((ulong)(uint)distanceSquared << 13) >> exp) & 8191;
				return (ulong)Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(DistanceTable), (int)mantissa | ((exp & 1) << 13)) << (exp >> 1);
			}

			var squared = RoundToBinary32((ulong)distanceSquared << 23);
			var exponent = BitOperations.Log2(squared) - 23;
			var mantissaIndex = (squared >> (exponent + 10)) & 8191;
			return (ulong)DistanceTable[(int)mantissaIndex | ((exponent & 1) << 13)] << (exponent / 2);
		}

		// Use fixed-point units to reproduce the native binary32 stores without relying on the host FPU mode.
		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		static ulong RoundToBinary32(ulong value, bool truncate = false)
		{
			var shift = BitOperations.Log2(value) - 23;
			if (shift <= 0)
				return value;

			if (truncate)
				return value & (~0UL << shift);

			var truncated = value >> shift;
			var remainder = value - (truncated << shift);
			var half = 1UL << (shift - 1);
			if (remainder > half || remainder == half && (truncated & 1) != 0)
				truncated++;

			return truncated << shift;
		}
	}
}
