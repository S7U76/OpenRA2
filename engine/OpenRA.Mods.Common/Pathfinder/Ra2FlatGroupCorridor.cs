#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software.
 * See COPYING for more information.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Common.Pathfinder
{
	internal sealed class Ra2FlatGroupCorridor
	{
		static readonly CVec[] PreviousNeighbors =
		{
			new(-1, 0), new(-1, -1), new(0, -1), new(1, -1)
		};

		readonly struct Link
		{
			public readonly int Region;
			public readonly bool Diagonal;

			public Link(int region, bool diagonal)
			{
				Region = region;
				Diagonal = diagonal;
			}
		}

		readonly struct Pair
		{
			public readonly int Previous;
			public readonly int Next;
			public readonly int Order;
			public readonly bool Diagonal;

			public Pair(int previous, int next, int order, bool diagonal)
			{
				Previous = previous;
				Next = next;
				Order = order;
				Diagonal = diagonal;
			}

			public int Bucket => ((Previous & 15) << 4) | (Next & 15);
		}

		sealed class Region
		{
			public readonly CVec Block;
			public readonly int Parent;
			public readonly byte Layer;
			public readonly List<Link> Links = new();
			public int[] LinkRegions = Array.Empty<int>();

			public Region(CVec block, int parent, byte layer = 0)
			{
				Block = block;
				Parent = parent;
				Layer = layer;
			}
		}

		sealed class SearchWorkspace
		{
			public readonly List<Node> Heap = new();
			public readonly List<Node> Expanded = new();
			public float[] Costs = Array.Empty<float>();
			public uint[] CostStamps = Array.Empty<uint>();
			public uint CostGen;
			public uint[] ParentStamps = Array.Empty<uint>();
			public uint ParentGen;
			public uint[] ExclStamps = Array.Empty<uint>();
			public uint ExclGen;

			public uint BeginCosts(int count)
			{
				if (Costs.Length < count)
				{
					Costs = new float[count];
					CostStamps = new uint[count];
					CostGen = 0;
				}

				if (++CostGen == 0)
				{
					Array.Clear(CostStamps, 0, CostStamps.Length);
					CostGen = 1;
				}

				return CostGen;
			}

			public uint BeginParents(int count)
			{
				if (ParentStamps.Length < count)
				{
					ParentStamps = new uint[count];
					ParentGen = 0;
				}

				if (++ParentGen == 0)
				{
					Array.Clear(ParentStamps, 0, ParentStamps.Length);
					ParentGen = 1;
				}

				return ParentGen;
			}

			public uint BeginExclusions(int count)
			{
				if (ExclStamps.Length < count)
				{
					ExclStamps = new uint[count];
					ExclGen = 0;
				}

				if (++ExclGen == 0)
				{
					Array.Clear(ExclStamps, 0, ExclStamps.Length);
					ExclGen = 1;
				}

				return ExclGen;
			}
		}

		readonly struct Node
		{
			public readonly int Region;
			public readonly float Cost;
			public readonly int Previous;

			public Node(int region, float cost, int previous)
			{
				Region = region;
				Cost = cost;
				Previous = previous;
			}
		}

		// CVec's XOR hash puts many cells in the same bucket on large, flat maps.
		sealed class CellComparer : IEqualityComparer<CVec>
		{
			public bool Equals(CVec a, CVec b) => a == b;
			public int GetHashCode(CVec cell) => HashCode.Combine(cell.X, cell.Y);
		}

		const int PathCacheSize = 8192;
		const int RepairsPerEndpointPair = 16;
		const long MaxDenseGridCells = 4_194_304L;
		static readonly CellComparer CellKeys = new();
		readonly (int2 Size, Rectangle Playable, Rectangle Usable) geometry;
		readonly int width;
		readonly int height;
		readonly int fineStride;
		readonly int[] mposFineZones;
		readonly uint movementClass;
		readonly bool isFlatMap;
		readonly byte bridgeLayerIndex;
		readonly byte[] playable;
		readonly byte[] heightGrid;
		readonly byte[] rampGrid;
		readonly byte[] terrainBlocked;
		readonly byte[] actorBlocked;
		readonly byte[] blocked;
		readonly byte[] crushableBlocked;
		readonly HashSet<int> bridgePlayable;
		readonly HashSet<int> bridgePortals;
		readonly HashSet<int> bridgeTerrainBlocked;
		readonly HashSet<int> bridgeActorBlocked;
		readonly HashSet<int> bridgeBlocked;
		readonly HashSet<int> bridgeCrushableBlocked;
		readonly Dictionary<int, int>[] bridgeZones;
		readonly int[][] cellZones = new int[3][];
		readonly List<Region>[] levels = new List<Region>[3];
		readonly SortedSet<int>[] freeIds = { new(), new(), new() };
		readonly int[][] levelParents = new int[3][];
		readonly Link[][][] levelLinks = new Link[3][][];
		readonly HashSet<CPos> dirtyCells = new();
		readonly List<CVec> changedNatives = new();
		readonly HashSet<CVec> dirtySuperBlocks = new(CellKeys);
		readonly List<CVec> orderedBlocks = new();
		readonly HashSet<int> oldRegionIds = new();
		readonly HashSet<int> dirtyLinkRegions = new();
		readonly Dictionary<(int Previous, int Next), bool> rebuildPairs = new();
		World attachedWorld;
		ActorMap attachedActorMap;
		Locomotor attachedLocomotor;
		BitSet<CrushClass> crushes;
		int actorBlockedCellCount;
		int crushableBlockedCellCount;
		SearchWorkspace cachedWorkspace;
		readonly Dictionary<(int From, int To), int[]>[] unexcludedPaths = { new(), new(), new() };
		readonly Dictionary<(int From, int To), uint[]> unexcludedAllowedBits = new();
		readonly Dictionary<long, (int[][] Paths, uint[] Bits)> unexcludedRoutes = new();
		readonly Dictionary<(int From, int To), List<(HashSet<(int Level, int First, int Second)> Exclusions, int[][] Paths, uint[] Bits)>> repairedPaths = new();

		readonly Dictionary<(int From, int To), List<(HashSet<(int Level, int First, int Second)> Edges, int[] Path)>> repairedTopPaths = new();
		readonly Dictionary<(int From, int To), List<(int[] ParentPath, HashSet<(int Level, int First, int Second)> Edges, int[] Path)>> repairedMidPaths = new();
		readonly Func<int, CPos, int?> zoneAtDelegate;
		readonly Func<int, int, IEnumerable<CPos>> cellsInZoneDelegate;
		readonly Func<int, int, IEnumerable<int>> linksForZoneDelegate;
		readonly Func<int, int, HashSet<CPos>, bool> allCellsInZoneVisitedDelegate;
		readonly Func<CPos, CPos?> getLayerTransitionDelegate;

		internal bool HasBlockedCells
		{
			get
			{
				FlushDirtyCells();
				return actorBlockedCellCount > 0;
			}
		}

		internal bool HasCrushableBlockedCells
		{
			get
			{
				FlushDirtyCells();
				return crushableBlockedCellCount > 0;
			}
		}

		internal BitSet<CrushClass> Crushes => crushes;
		internal uint MovementClass => movementClass;
		internal bool IsFlatMap => isFlatMap;
		internal bool HasBridgeLayer => bridgeLayerIndex != 0;
		internal bool MatchesLocomotorTerrain(Locomotor locomotor) =>
			locomotor == null
				? attachedLocomotor == null
				: attachedLocomotor != null && (attachedLocomotor == locomotor || (movementClass != 0 && movementClass == locomotor.MovementClass));

		internal bool RouteUsesBridge(Ra2ZoneRoute route)
		{
			if (bridgeLayerIndex == 0 || route?.FinePath == null)
				return false;

			var fineRegions = levels[0];
			var finePath = route.FinePath;
			for (var i = 0; i < finePath.Length; i++)
				if (fineRegions[finePath[i]] is { Layer: > 0 })
					return true;

			return false;
		}

		internal CPos? GetLayerTransition(CPos cell)
		{
			if (bridgePortals == null)
				return null;

			var native = NativeCell(cell);
			if ((uint)native.X >= (uint)fineStride || (uint)native.Y >= (uint)fineStride)
				return null;

			var idx = native.Y * fineStride + native.X;
			if (!bridgePortals.Contains(idx))
				return null;

			if (cell.Layer == 0)
				return new CPos(cell.X, cell.Y, bridgeLayerIndex);
			if (cell.Layer == bridgeLayerIndex)
				return new CPos(cell.X, cell.Y, 0);
			return null;
		}

		Ra2FlatGroupCorridor(Map map, Locomotor locomotor, bool isFlatMap, ICustomMovementLayer bridgeLayer)
		{
			zoneAtDelegate = ZoneAt;
			cellsInZoneDelegate = CellsInZone;
			linksForZoneDelegate = LinksForZone;
			allCellsInZoneVisitedDelegate = AllCellsInZoneVisited;
			if (bridgeLayer != null)
				getLayerTransitionDelegate = GetLayerTransition;

			geometry = (map.MapSize, map.PlayableBounds, map.UsableBounds);
			width = map.MapSize.X;
			height = map.MapSize.Y;
			movementClass = locomotor?.MovementClass ?? 0u;
			this.isFlatMap = isFlatMap;
			var limit = width + map.MapSize.Y / 2;
			fineStride = limit + 1;
			var gridLength = fineStride * fineStride;
			playable = new byte[gridLength];
			if (!isFlatMap)
			{
				heightGrid = new byte[gridLength];
				rampGrid = new byte[gridLength];
			}

			terrainBlocked = new byte[gridLength];
			actorBlocked = new byte[gridLength];
			blocked = new byte[gridLength];
			crushableBlocked = new byte[gridLength];
			for (var level = 0; level < 3; level++)
				cellZones[level] = new int[gridLength];

			List<CVec> bridgeOrdered = null;
			if (bridgeLayer != null)
			{
				bridgeLayerIndex = bridgeLayer.Index;
				bridgePlayable = new HashSet<int>();
				bridgePortals = new HashSet<int>();
				bridgeTerrainBlocked = new HashSet<int>();
				bridgeActorBlocked = new HashSet<int>();
				bridgeBlocked = new HashSet<int>();
				bridgeCrushableBlocked = new HashSet<int>();
				bridgeZones = new[] { new Dictionary<int, int>(), new Dictionary<int, int>(), new Dictionary<int, int>() };
				bridgeOrdered = new List<CVec>();
			}

			var bounds = map.PlayableBounds;
			var mapHeight = map.MapSize.Y;
			var ordered = new List<CVec>();
			for (var y = 0; y <= limit; y++)
				for (var x = 0; x <= limit; x++)
				{
					var cpos = new CPos(x - 1, y - width);
					if (bounds.IsEmpty || !isFlatMap)
					{
						if (!map.ContainsPlayableCell(cpos))
							continue;
					}
					else
					{
						var sum = x + y;
						var difference = x - y;
						// Flat form of MapClass playable diamond in classic RA2.
						if (sum <= width + bounds.Top || sum > width + bounds.Bottom ||
							difference <= 2 * bounds.Left - width || difference >= 2 * bounds.Right - width)
							continue;

						var uv = cpos.ToMPos(MapGridType.RectangularIsometric);
						if (cpos.X < cpos.Y || (uint)uv.U >= (uint)width || (uint)uv.V >= (uint)mapHeight)
							continue;
					}

					var cell = new CVec(x, y);
					var idx = y * fineStride + x;
					ordered.Add(cell);
					playable[idx] = 1;
					if (!isFlatMap)
					{
						heightGrid[idx] = map.Height[cpos];
						rampGrid[idx] = map.Ramp[cpos];
					}

					if (locomotor != null && locomotor.IsGroundCellImpassable(cpos))
					{
						terrainBlocked[idx] = 1;
						blocked[idx] = 1;
					}

					if (bridgeLayer != null && locomotor != null)
					{
						var bridgeCell = new CPos(cpos.X, cpos.Y, bridgeLayerIndex);
						var isPortal = bridgeLayer.EntryMovementCost(locomotor.Info, bridgeCell) != PathGraph.MovementCostForUnreachableCell ||
							bridgeLayer.ExitMovementCost(locomotor.Info, cpos) != PathGraph.MovementCostForUnreachableCell;
						var hasDeck = isPortal || bridgeLayer.CenterOfCell(bridgeCell) != WPos.Zero ||
							!locomotor.IsCellImpassable(bridgeCell);
						if (hasDeck)
						{
							bridgePlayable.Add(idx);
							bridgeOrdered.Add(cell);
							if (isPortal)
								bridgePortals.Add(idx);
							if (locomotor.IsCellImpassable(bridgeCell))
							{
								bridgeTerrainBlocked.Add(idx);
								bridgeBlocked.Add(idx);
							}
						}
					}
				}

			// classic RA2 numbers each level by the first cell encountered in row order,
			// flood-filling connected components inside each (2 << level) block.
			for (var level = 2; level >= 0; level--)
			{
				var size = 2 << level;
				var zones = cellZones[level];
				var regions = levels[level] = new List<Region> { null };
				foreach (var cell in ordered)
				{
					var idx = cell.Y * fineStride + cell.X;
					if (zones[idx] != 0 || blocked[idx] != 0)
						continue;

					var block = cell / size;
					var origin = block * size;
					var parent = level == 2 ? 0 : cellZones[level + 1][idx];
					var regionId = regions.Count;
					regions.Add(new Region(block, parent));
					FloodFillComponent(
						cell.X, cell.Y,
						origin.X, Math.Min(origin.X + size - 1, fineStride - 1),
						origin.Y, Math.Min(origin.Y + size - 1, fineStride - 1),
						fineStride, playable, blocked, heightGrid, rampGrid, zones, regionId);
				}

				var pairs = new Dictionary<(int Previous, int Next), bool>();
				foreach (var cell in ordered)
				{
					var curIdx = cell.Y * fineStride + cell.X;
					var current = zones[curIdx];
					if (current == 0)
						continue;

					var block = cell / size;
					foreach (var direction in PreviousNeighbors)
					{
						var neighbor = cell + direction;
						if ((uint)neighbor.X >= (uint)fineStride || (uint)neighbor.Y >= (uint)fineStride)
							continue;

						var neighborBlock = neighbor / size;
						if (block == neighborBlock)
							continue;

						var nbIdx = neighbor.Y * fineStride + neighbor.X;
						var adjacent = zones[nbIdx];
						if (adjacent == 0 || !CanStepBetween(heightGrid, rampGrid, curIdx, nbIdx))
							continue;

						var key = (Math.Min(current, adjacent), Math.Max(current, adjacent));
						var diagonal = direction.LengthSquared == 2;
						pairs[key] = (!pairs.TryGetValue(key, out var existing) || existing) && diagonal;
					}
				}

				if (bridgeOrdered != null && bridgeOrdered.Count > 0)
				{
					var bZones = bridgeZones[level];
					foreach (var cell in bridgeOrdered)
					{
						var idx = cell.Y * fineStride + cell.X;
						if (bZones.ContainsKey(idx) || bridgeBlocked.Contains(idx))
							continue;

						var block = cell / size;
						var origin = block * size;
						var parent = level == 2 ? 0 : bridgeZones[level + 1][idx];
						var regionId = regions.Count;
						regions.Add(new Region(block, parent, bridgeLayerIndex));
						FloodFillBridgeComponent(
							cell.X, cell.Y,
							origin.X, Math.Min(origin.X + size - 1, fineStride - 1),
							origin.Y, Math.Min(origin.Y + size - 1, fineStride - 1),
							fineStride, bridgePlayable, bridgeBlocked, bZones, regionId);
					}

					foreach (var cell in bridgeOrdered)
					{
						var curIdx = cell.Y * fineStride + cell.X;
						if (!bZones.TryGetValue(curIdx, out var current) || current == 0)
							continue;

						var block = cell / size;
						foreach (var direction in PreviousNeighbors)
						{
							var neighbor = cell + direction;
							if ((uint)neighbor.X >= (uint)fineStride || (uint)neighbor.Y >= (uint)fineStride)
								continue;

							if (block == neighbor / size)
								continue;

							var nbIdx = neighbor.Y * fineStride + neighbor.X;
							if (!bZones.TryGetValue(nbIdx, out var adjacent) || adjacent == 0)
								continue;

							var key = (Math.Min(current, adjacent), Math.Max(current, adjacent));
							var diagonal = direction.LengthSquared == 2;
							pairs[key] = (!pairs.TryGetValue(key, out var existing) || existing) && diagonal;
						}
					}

					foreach (var portalIdx in bridgePortals)
					{
						var groundRegion = zones[portalIdx];
						if (groundRegion != 0 && bZones.TryGetValue(portalIdx, out var bridgeRegion) && bridgeRegion != 0)
							pairs[(Math.Min(groundRegion, bridgeRegion), Math.Max(groundRegion, bridgeRegion))] = false;
					}
				}

				var connections = new List<Pair>(pairs.Count);
				foreach (var pair in pairs)
				{
					var previous = pair.Key.Previous;
					var next = pair.Key.Next;
					connections.Add(new Pair(previous, next, PairOrder(regions[previous].Block, regions[next].Block), pair.Value));
				}

				// appends links in discovery order inside each bucket. drains buckets in order.
				connections.Sort((a, b) =>
				{
					var compare = a.Bucket.CompareTo(b.Bucket);
					if (compare == 0)
						compare = a.Next.CompareTo(b.Next);
					if (compare == 0)
						compare = a.Order.CompareTo(b.Order);
					return compare != 0 ? compare : a.Previous.CompareTo(b.Previous);
				});
				foreach (var pair in connections)
				{
					regions[pair.Previous].Links.Add(new Link(pair.Next, pair.Diagonal));
					regions[pair.Next].Links.Add(new Link(pair.Previous, pair.Diagonal));
				}

				var parents = levelParents[level] = new int[regions.Count];
				var linksArr = levelLinks[level] = new Link[regions.Count][];
				for (var i = 1; i < regions.Count; i++)
				{
					var region = regions[i];
					parents[i] = region.Parent;
					RefreshRegionLinks(regions, levelLinks[level], i, sortLinks: false);
				}
			}

			mposFineZones = new int[width * height];
			var fineZones0 = cellZones[0];
			foreach (var cell in ordered)
			{
				var zone = fineZones0[cell.Y * fineStride + cell.X];
				if (zone != 0)
				{
					var cellX = cell.X - 1;
					var cellY = cell.Y - width;
					if (cellX >= cellY)
					{
						var u = (cellX - cellY) >> 1;
						var v = cellX + cellY;
						if ((uint)u < (uint)width && (uint)v < (uint)height)
							mposFineZones[v * width + u] = zone;
					}
				}
			}
		}

		static int PairOrder(CVec blockA, CVec blockB)
		{
			var compareY = blockA.Y.CompareTo(blockB.Y);
			var earlierFirst = compareY != 0 ? compareY < 0 : blockA.X < blockB.X;
			var delta = earlierFirst ? blockA - blockB : blockB - blockA;
			return Array.IndexOf(PreviousNeighbors, delta);
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		static bool CanStepBetween(byte[] heightGrid, byte[] rampGrid, int idxA, int idxB)
		{
			if (heightGrid == null)
				return true;

			var diff = heightGrid[idxB] - heightGrid[idxA];
			if (diff == 0)
				return true;
			if (diff == 1)
				return rampGrid[idxA] != 0;
			if (diff == -1)
				return rampGrid[idxB] != 0;
			return false;
		}

		static void FloodFillComponent(
			int startX, int startY, int minX, int maxX, int minY, int maxY,
			int stride, byte[] playable, byte[] blocked, byte[] heightGrid, byte[] rampGrid, int[] zones, int regionId)
		{
			Span<int> queue = stackalloc int[64];
			var head = 0;
			var tail = 0;
			zones[startY * stride + startX] = regionId;
			queue[tail++] = (startY << 16) | startX;
			while (head < tail)
			{
				var packed = queue[head++];
				var cx = packed & 0xffff;
				var cy = packed >> 16;
				var curIdx = cy * stride + cx;
				for (var dy = -1; dy <= 1; dy++)
				{
					var ny = cy + dy;
					if (ny < minY || ny > maxY)
						continue;
					var row = ny * stride;
					for (var dx = -1; dx <= 1; dx++)
					{
						if (dx == 0 && dy == 0)
							continue;
						var nx = cx + dx;
						if (nx < minX || nx > maxX)
							continue;
						var nIdx = row + nx;
						if (zones[nIdx] == 0 && playable[nIdx] != 0 && blocked[nIdx] == 0 &&
							CanStepBetween(heightGrid, rampGrid, curIdx, nIdx))
						{
							zones[nIdx] = regionId;
							queue[tail++] = (ny << 16) | nx;
						}
					}
				}
			}
		}

		static void FloodFillBridgeComponent(
			int startX, int startY, int minX, int maxX, int minY, int maxY,
			int stride, HashSet<int> bridgePlayable, HashSet<int> bridgeBlocked, Dictionary<int, int> zones, int regionId)
		{
			Span<int> queue = stackalloc int[64];
			var head = 0;
			var tail = 0;
			zones[startY * stride + startX] = regionId;
			queue[tail++] = (startY << 16) | startX;
			while (head < tail)
			{
				var packed = queue[head++];
				var cx = packed & 0xffff;
				var cy = packed >> 16;
				for (var dy = -1; dy <= 1; dy++)
				{
					var ny = cy + dy;
					if (ny < minY || ny > maxY)
						continue;
					var row = ny * stride;
					for (var dx = -1; dx <= 1; dx++)
					{
						if (dx == 0 && dy == 0)
							continue;
						var nx = cx + dx;
						if (nx < minX || nx > maxX)
							continue;
						var nIdx = row + nx;
						if (!zones.ContainsKey(nIdx) && bridgePlayable.Contains(nIdx) && !bridgeBlocked.Contains(nIdx))
						{
							zones[nIdx] = regionId;
							queue[tail++] = (ny << 16) | nx;
						}
					}
				}
			}
		}

		static void RefreshRegionLinks(List<Region> regions, Link[][] linksArr, int regionId, bool sortLinks)
		{
			var region = regions[regionId];
			var links = region.Links;
			if (sortLinks && links.Count > 1)
			{
				links.Sort((a, b) =>
				{
					var prevA = Math.Min(regionId, a.Region);
					var nextA = Math.Max(regionId, a.Region);
					var prevB = Math.Min(regionId, b.Region);
					var nextB = Math.Max(regionId, b.Region);
					var bucketA = ((prevA & 15) << 4) | (nextA & 15);
					var bucketB = ((prevB & 15) << 4) | (nextB & 15);
					var compare = bucketA.CompareTo(bucketB);
					if (compare != 0)
						return compare;
					compare = nextA.CompareTo(nextB);
					if (compare != 0)
						return compare;
					var orderA = PairOrder(regions[prevA].Block, regions[nextA].Block);
					var orderB = PairOrder(regions[prevB].Block, regions[nextB].Block);
					compare = orderA.CompareTo(orderB);
					return compare != 0 ? compare : prevA.CompareTo(prevB);
				});
			}

			linksArr[regionId] = links.ToArray();
			var linkRegions = new int[links.Count];
			for (var j = 0; j < links.Count; j++)
				linkRegions[j] = links[j].Region;
			region.LinkRegions = linkRegions;
		}

		internal void AttachWorld(World world, Locomotor locomotor, BitSet<CrushClass> locomotorCrushes)
		{
			if (attachedWorld == world && attachedLocomotor == locomotor && crushes == locomotorCrushes)
				return;

			DetachWorld();
			crushes = locomotorCrushes;
			attachedLocomotor = locomotor;
			if (attachedLocomotor != null)
				attachedLocomotor.CellCostChanged += OnLocomotorCellCostChanged;

			if (world?.ActorMap is not ActorMap actorMap)
				return;

			attachedWorld = world;
			attachedActorMap = actorMap;
			actorMap.NonMovableCellUpdated += MarkCellDirty;
			actorMap.ForEachNonMovableGroundCell(MarkCellDirty);
			if (bridgePlayable != null)
				foreach (var idx in bridgePlayable)
				{
					var x = idx % fineStride;
					var y = idx / fineStride;
					var bridgeCell = new CPos(x - 1, y - width, bridgeLayerIndex);
					if (actorMap.AnyActorsAt(bridgeCell))
						dirtyCells.Add(bridgeCell);
				}
		}

		internal void DetachWorld()
		{
			if (attachedActorMap != null)
				attachedActorMap.NonMovableCellUpdated -= MarkCellDirty;
			if (attachedLocomotor != null)
				attachedLocomotor.CellCostChanged -= OnLocomotorCellCostChanged;
			attachedActorMap = null;
			attachedLocomotor = null;
			attachedWorld = null;
		}

		void OnLocomotorCellCostChanged(CPos cell, short oldCost, short newCost)
		{
			if (cell.Layer != 0 && (bridgeLayerIndex == 0 || cell.Layer != bridgeLayerIndex))
				return;

			if ((oldCost == PathGraph.MovementCostForUnreachableCell) != (newCost == PathGraph.MovementCostForUnreachableCell))
				dirtyCells.Add(cell);
		}

		internal void MarkCellDirty(CPos cell)
		{
			if (cell.Layer == 0 || (bridgeLayerIndex != 0 && cell.Layer == bridgeLayerIndex))
				dirtyCells.Add(cell);
		}

		internal static bool MayBlockAnyCorridor(World world, Actor actor)
		{
			if (actor == null)
				return false;
			if (actor.OccupiesSpace is Mobile mobile && !mobile.IsTraitDisabled && !mobile.IsTraitPaused && !mobile.IsImmovable)
				return false;
			if (actor.Info != null && world != null && world.RulesContainTemporaryBlocker && actor.TraitOrDefault<ITemporaryBlocker>() != null)
				return false;
			return true;
		}

		static bool ActorBlocksCell(World world, Actor actor, CPos cell, BitSet<CrushClass> crushes, out bool isCrushableActor)
		{
			isCrushableActor = false;
			if (actor == null)
				return false;

			if (actor.OccupiesSpace is Mobile mobile && !mobile.IsTraitDisabled && !mobile.IsTraitPaused && !mobile.IsImmovable)
				return false;

			if (actor.Info != null)
			{
				if (world.RulesContainTemporaryBlocker && actor.TraitOrDefault<ITemporaryBlocker>() != null)
					return false;

				var crushables = actor.TraitsImplementing<ICrushable>();
				foreach (var crushable in crushables)
				{
					isCrushableActor = true;
					if (!crushes.IsEmpty && world.NoPlayersMask != crushable.CrushableBy(actor, crushes))
						return false;
				}
			}

			if (actor.OccupiesSpace is Building building && building.TransitOnlyCells().Contains(cell))
				return false;

			return true;
		}

		bool EvaluateCellBlocked(CPos cell, out bool blockedOnlyByCrushable)
		{
			blockedOnlyByCrushable = false;
			if (attachedWorld == null || attachedActorMap == null || !attachedActorMap.AnyActorsAt(cell))
				return false;

			var anyBlocker = false;
			var anyUncrushableBlocker = false;
			foreach (var actor in attachedActorMap.GetActorsAt(cell))
			{
				if (!ActorBlocksCell(attachedWorld, actor, cell, crushes, out var isCrushableActor))
					continue;

				anyBlocker = true;
				if (!isCrushableActor)
				{
					anyUncrushableBlocker = true;
					break;
				}
			}

			if (!anyBlocker)
				return false;

			blockedOnlyByCrushable = !anyUncrushableBlocker;
			return true;
		}

		bool EvaluateTerrainBlocked(CPos cell) =>
			attachedLocomotor != null && attachedLocomotor.IsCellImpassable(cell);

		// Incremental 8x8 -> 4x4 -> 2x2 subzone recalculation matching classic RA2.
		void FlushDirtyCells()
		{
			if (dirtyCells.Count == 0)
				return;

			changedNatives.Clear();
			foreach (var cell in dirtyCells)
			{
				var native = NativeCell(cell);
				if ((uint)native.X >= (uint)fineStride || (uint)native.Y >= (uint)fineStride)
					continue;

				var idx = native.Y * fineStride + native.X;
				if (cell.Layer != 0)
				{
					if (bridgePlayable == null || cell.Layer != bridgeLayerIndex || !bridgePlayable.Contains(idx))
						continue;

					var nowBridgeTerrain = EvaluateTerrainBlocked(cell);
					var nowBridgeActor = EvaluateCellBlocked(cell, out var bridgeCrushableOnly);
					var nowBridgeEffectiveActor = !nowBridgeTerrain && nowBridgeActor;
					if (nowBridgeEffectiveActor)
					{
						if (bridgeActorBlocked.Add(idx))
							actorBlockedCellCount++;
					}
					else if (bridgeActorBlocked.Remove(idx))
						actorBlockedCellCount--;

					if (nowBridgeTerrain)
						bridgeTerrainBlocked.Add(idx);
					else
						bridgeTerrainBlocked.Remove(idx);

					var nowBridgeCrushable = nowBridgeEffectiveActor && bridgeCrushableOnly;
					if (nowBridgeCrushable)
					{
						if (bridgeCrushableBlocked.Add(idx))
							crushableBlockedCellCount++;
					}
					else if (bridgeCrushableBlocked.Remove(idx))
						crushableBlockedCellCount--;

					var nowBridgeBlocked = nowBridgeTerrain || nowBridgeActor;
					var changed = nowBridgeBlocked ? bridgeBlocked.Add(idx) : bridgeBlocked.Remove(idx);
					if (changed)
						changedNatives.Add(native);
					continue;
				}

				if (playable[idx] == 0)
					continue;

				var nowTerrainBlocked = EvaluateTerrainBlocked(cell) ? (byte)1 : (byte)0;
				var nowActorBlocked = EvaluateCellBlocked(cell, out var crushableOnly) ? (byte)1 : (byte)0;
				var nowEffectiveActorBlocked = nowTerrainBlocked == 0 && nowActorBlocked != 0 ? (byte)1 : (byte)0;
				if (actorBlocked[idx] != nowEffectiveActorBlocked)
				{
					actorBlockedCellCount += nowEffectiveActorBlocked - actorBlocked[idx];
					actorBlocked[idx] = nowEffectiveActorBlocked;
				}

				terrainBlocked[idx] = nowTerrainBlocked;
				var nowBlocked = (byte)(nowTerrainBlocked | nowActorBlocked);
				var nowCrushable = nowEffectiveActorBlocked != 0 && crushableOnly ? (byte)1 : (byte)0;
				if (crushableBlocked[idx] != nowCrushable)
				{
					crushableBlockedCellCount += nowCrushable - crushableBlocked[idx];
					crushableBlocked[idx] = nowCrushable;
				}

				if (blocked[idx] == nowBlocked)
					continue;

				blocked[idx] = nowBlocked;
				changedNatives.Add(native);
			}

			dirtyCells.Clear();
			if (changedNatives.Count == 0)
				return;

			dirtySuperBlocks.Clear();
			foreach (var native in changedNatives)
				dirtySuperBlocks.Add(native / 8);

			for (var level = 2; level >= 0; level--)
			{
				var size = 2 << level;
				var subFactor = 8 / size;
				orderedBlocks.Clear();
				foreach (var super in dirtySuperBlocks)
					for (var dy = 0; dy < subFactor; dy++)
						for (var dx = 0; dx < subFactor; dx++)
							orderedBlocks.Add(new CVec(super.X * subFactor + dx, super.Y * subFactor + dy));

				orderedBlocks.Sort((a, b) =>
				{
					var cmp = a.Y.CompareTo(b.Y);
					return cmp != 0 ? cmp : a.X.CompareTo(b.X);
				});

				RebuildBlocksAtLevel(level, size, orderedBlocks);
			}

			for (var level = 0; level < 3; level++)
				unexcludedPaths[level].Clear();
			unexcludedAllowedBits.Clear();
			unexcludedRoutes.Clear();
			repairedPaths.Clear();
			repairedTopPaths.Clear();
			repairedMidPaths.Clear();
		}

		void RebuildBlocksAtLevel(int level, int size, List<CVec> blocks)
		{
			var zones = cellZones[level];
			var bZones = bridgeZones?[level];
			var regions = levels[level];
			var freed = freeIds[level];
			oldRegionIds.Clear();
			dirtyLinkRegions.Clear();

			foreach (var block in blocks)
			{
				var minX = block.X * size;
				var minY = block.Y * size;
				var maxX = Math.Min(minX + size - 1, fineStride - 1);
				var maxY = Math.Min(minY + size - 1, fineStride - 1);
				for (var y = minY; y <= maxY; y++)
				{
					if ((uint)y >= (uint)fineStride)
						continue;
					var row = y * fineStride;
					for (var x = minX; x <= maxX; x++)
					{
						if ((uint)x >= (uint)fineStride)
							continue;
						var idx = row + x;
						var oldId = zones[idx];
						if (oldId != 0)
						{
							oldRegionIds.Add(oldId);
							zones[idx] = 0;
						}

						if (bZones != null && bZones.Remove(idx, out var oldBridgeId) && oldBridgeId != 0)
							oldRegionIds.Add(oldBridgeId);
					}
				}
			}

			foreach (var oldId in oldRegionIds)
			{
				var oldRegion = regions[oldId];
				if (oldRegion != null)
				{
					foreach (var link in oldRegion.Links)
					{
						if (oldRegionIds.Contains(link.Region))
							continue;

						var neighbor = regions[link.Region];
						if (neighbor != null)
						{
							neighbor.Links.RemoveAll(l => l.Region == oldId);
							dirtyLinkRegions.Add(link.Region);
						}
					}
				}

				regions[oldId] = null;
				levelParents[level][oldId] = 0;
				levelLinks[level][oldId] = Array.Empty<Link>();
				freed.Add(oldId);
			}

			foreach (var block in blocks)
			{
				var minX = Math.Max(0, block.X * size);
				var minY = Math.Max(0, block.Y * size);
				var maxX = Math.Min(block.X * size + size - 1, fineStride - 1);
				var maxY = Math.Min(block.Y * size + size - 1, fineStride - 1);
				for (var y = minY; y <= maxY; y++)
				{
					var row = y * fineStride;
					for (var x = minX; x <= maxX; x++)
					{
						var idx = row + x;
						if (zones[idx] != 0 || playable[idx] == 0 || blocked[idx] != 0)
							continue;

						int regionId;
						if (freed.Count > 0)
						{
							regionId = freed.Min;
							freed.Remove(regionId);
						}
						else
						{
							regionId = regions.Count;
							regions.Add(null);
						}

						var parent = level == 2 ? 0 : cellZones[level + 1][idx];
						regions[regionId] = new Region(block, parent);
						EnsureLevelArraysCapacity(level, regions.Count);
						levelParents[level][regionId] = parent;
						FloodFillComponent(x, y, minX, maxX, minY, maxY, fineStride, playable, blocked, heightGrid, rampGrid, zones, regionId);
						dirtyLinkRegions.Add(regionId);
					}
				}

				if (bZones != null)
				{
					for (var y = minY; y <= maxY; y++)
					{
						var row = y * fineStride;
						for (var x = minX; x <= maxX; x++)
						{
							var idx = row + x;
							if (bZones.ContainsKey(idx) || !bridgePlayable.Contains(idx) || bridgeBlocked.Contains(idx))
								continue;

							int regionId;
							if (freed.Count > 0)
							{
								regionId = freed.Min;
								freed.Remove(regionId);
							}
							else
							{
								regionId = regions.Count;
								regions.Add(null);
							}

							var parent = level == 2 ? 0 : bridgeZones[level + 1][idx];
							regions[regionId] = new Region(block, parent, bridgeLayerIndex);
							EnsureLevelArraysCapacity(level, regions.Count);
							levelParents[level][regionId] = parent;
							FloodFillBridgeComponent(x, y, minX, maxX, minY, maxY, fineStride, bridgePlayable, bridgeBlocked, bZones, regionId);
							dirtyLinkRegions.Add(regionId);
						}
					}
				}
			}

			rebuildPairs.Clear();
			foreach (var block in blocks)
			{
				var minX = Math.Max(0, block.X * size);
				var minY = Math.Max(0, block.Y * size);
				var maxX = Math.Min(block.X * size + size - 1, fineStride - 1);
				var maxY = Math.Min(block.Y * size + size - 1, fineStride - 1);
				for (var y = minY; y <= maxY; y++)
				{
					var row = y * fineStride;
					for (var x = minX; x <= maxX; x++)
					{
						var curIdx = row + x;
						var current = zones[curIdx];
						if (current != 0)
						{
							foreach (var direction in CVec.Directions)
							{
								var nx = x + direction.X;
								var ny = y + direction.Y;
								if ((uint)nx >= (uint)fineStride || (uint)ny >= (uint)fineStride)
									continue;

								if (nx / size == block.X && ny / size == block.Y)
									continue;

								var nbIdx = ny * fineStride + nx;
								var adjacent = zones[nbIdx];
								if (adjacent == 0 || !CanStepBetween(heightGrid, rampGrid, curIdx, nbIdx))
									continue;

								var key = (Math.Min(current, adjacent), Math.Max(current, adjacent));
								var diagonal = direction.LengthSquared == 2;
								rebuildPairs[key] = (!rebuildPairs.TryGetValue(key, out var existing) || existing) && diagonal;
							}
						}

						if (bZones != null && bZones.TryGetValue(curIdx, out var bridgeCurrent) && bridgeCurrent != 0)
						{
							foreach (var direction in CVec.Directions)
							{
								var nx = x + direction.X;
								var ny = y + direction.Y;
								if ((uint)nx >= (uint)fineStride || (uint)ny >= (uint)fineStride)
									continue;

								if (nx / size == block.X && ny / size == block.Y)
									continue;

								var nbIdx = ny * fineStride + nx;
								if (!bZones.TryGetValue(nbIdx, out var bridgeAdjacent) || bridgeAdjacent == 0)
									continue;

								var key = (Math.Min(bridgeCurrent, bridgeAdjacent), Math.Max(bridgeCurrent, bridgeAdjacent));
								var diagonal = direction.LengthSquared == 2;
								rebuildPairs[key] = (!rebuildPairs.TryGetValue(key, out var existing) || existing) && diagonal;
							}

							if (current != 0 && bridgePortals.Contains(curIdx))
								rebuildPairs[(Math.Min(current, bridgeCurrent), Math.Max(current, bridgeCurrent))] = false;
						}
					}
				}
			}

			foreach (var pair in rebuildPairs)
			{
				var previous = pair.Key.Previous;
				var next = pair.Key.Next;
				regions[previous].Links.Add(new Link(next, pair.Value));
				regions[next].Links.Add(new Link(previous, pair.Value));
				dirtyLinkRegions.Add(previous);
				dirtyLinkRegions.Add(next);
			}

			EnsureLevelArraysCapacity(level, regions.Count);
			foreach (var regionId in dirtyLinkRegions)
				if (regions[regionId] != null)
					RefreshRegionLinks(regions, levelLinks[level], regionId, sortLinks: true);

			if (level == 0)
			{
				foreach (var block in blocks)
				{
					var minX = Math.Max(0, block.X * size);
					var minY = Math.Max(0, block.Y * size);
					var maxX = Math.Min(block.X * size + size - 1, fineStride - 1);
					var maxY = Math.Min(block.Y * size + size - 1, fineStride - 1);
					for (var y = minY; y <= maxY; y++)
					{
						var row = y * fineStride;
						var cellY = y - width;
						for (var x = minX; x <= maxX; x++)
						{
							var cellX = x - 1;
							if (cellX < cellY)
								continue;
							var u = (cellX - cellY) >> 1;
							var v = cellX + cellY;
							if ((uint)u < (uint)width && (uint)v < (uint)height)
								mposFineZones[v * width + u] = zones[row + x];
						}
					}
				}
			}
		}

		void EnsureLevelArraysCapacity(int level, int requiredCount)
		{
			if (levelParents[level].Length < requiredCount)
			{
				var newLen = Math.Max(requiredCount, levelParents[level].Length * 2);
				Array.Resize(ref levelParents[level], newLen);
				Array.Resize(ref levelLinks[level], newLen);
			}
		}

		internal bool TryGetFineZoneGrid(out int[] zones, out int stride, out int mapWidth)
		{
			FlushDirtyCells();
			zones = cellZones[0];
			stride = fineStride;
			mapWidth = width;
			return zones != null;
		}

		internal bool TryGetMposFineZoneGrid(Locomotor locomotor, out int[] zones, out bool groundTerrainGuaranteed)
		{
			FlushDirtyCells();
			zones = mposFineZones;
			groundTerrainGuaranteed = attachedLocomotor != null && locomotor != null &&
				!locomotor.Info.TooBigToFitUnderBridge && !attachedLocomotor.Info.TooBigToFitUnderBridge &&
				(attachedLocomotor == locomotor || (movementClass != 0 && movementClass == locomotor.MovementClass));
			return zones != null;
		}

		uint[] BuildAllowedBits(int[] path)
		{
			var bits = new uint[(levels[0].Count + 31) >> 5];
			for (var i = 0; i < path.Length; i++)
			{
				var id = path[i];
				bits[id >> 5] |= 1u << (id & 31);
			}

			return bits;
		}

		public static Ra2FlatGroupCorridor TryCreate(
			Map map, Ra2FlatGroupCorridor prepared = null, World world = null, BitSet<CrushClass> crushes = default) =>
			TryCreateForLocomotor(map, prepared, world, null, crushes);

		static ICustomMovementLayer FindElevatedBridgeLayer(World world, Locomotor locomotor)
		{
			if (world == null || locomotor?.Info == null)
				return null;

			var layers = world.GetCustomMovementLayers();
			if (layers == null || layers.Length <= CustomMovementLayerType.ElevatedBridge)
				return null;

			var bridge = layers[CustomMovementLayerType.ElevatedBridge];
			return bridge != null && bridge.EnabledForLocomotor(locomotor.Info) ? bridge : null;
		}

		internal static Ra2FlatGroupCorridor TryCreateForLocomotor(
			Map map, Ra2FlatGroupCorridor prepared, World world, Locomotor locomotor, BitSet<CrushClass> crushes)
		{
			if (map.Grid.Type != MapGridType.RectangularIsometric || map.UsableBounds.IsEmpty)
			{
				prepared?.DetachWorld();
				return null;
			}

			var limit = map.MapSize.X + map.MapSize.Y / 2;
			var stride = limit + 1L;
			if (stride * stride > MaxDenseGridCells)
			{
				prepared?.DetachWorld();
				return null;
			}

			// Support flat maps, heights/ramps/cliffs, and elevated bridges.
			var isFlatMap = true;
			for (var y = 0; y < map.MapSize.Y && isFlatMap; y++)
				for (var x = 0; x < map.MapSize.X; x++)
				{
					var uv = new MPos(x, y);
					if (map.Height[uv] != 0 || map.Ramp[uv] != 0)
					{
						isFlatMap = false;
						break;
					}
				}

			var bridgeLayer = FindElevatedBridgeLayer(world, locomotor);
			var expectedBridgeIndex = bridgeLayer?.Index ?? (byte)0;
			var canReusePrepared = prepared != null &&
				prepared.isFlatMap == isFlatMap &&
				prepared.bridgeLayerIndex == expectedBridgeIndex &&
				prepared.geometry == (map.MapSize, map.PlayableBounds, map.UsableBounds) &&
				prepared.attachedLocomotor == locomotor;
			if (prepared != null && !canReusePrepared)
				prepared.DetachWorld();

			var corridor = canReusePrepared ? prepared : new Ra2FlatGroupCorridor(map, locomotor, isFlatMap, bridgeLayer);
			if (world != null || locomotor != null)
				corridor.AttachWorld(world, locomotor, crushes);
			return corridor;
		}

		CVec NativeCell(CPos cell) => new(cell.X + 1, cell.Y + width);

		bool IsPlayableCell(CPos cell, CVec native)
		{
			if ((uint)native.X >= (uint)fineStride || (uint)native.Y >= (uint)fineStride)
				return false;

			var idx = native.Y * fineStride + native.X;
			if (cell.Layer == 0)
				return playable[idx] != 0;

			return bridgePlayable != null && cell.Layer == bridgeLayerIndex && bridgePlayable.Contains(idx);
		}

		int ZoneIdAt(int level, int idx, byte layer)
		{
			if (layer == 0)
				return cellZones[level][idx];

			return bridgeZones != null && layer == bridgeLayerIndex && bridgeZones[level].TryGetValue(idx, out var zone)
				? zone : 0;
		}

		bool TryResolveEndpoints(CPos source, CPos target, out CPos resolvedSource, out CPos resolvedTarget)
		{
			resolvedSource = source;
			resolvedTarget = target;
			var startNative = NativeCell(source);
			var endNative = NativeCell(target);
			if (!IsPlayableCell(source, startNative) || !IsPlayableCell(target, endNative))
				return false;

			var startIdx = startNative.Y * fineStride + startNative.X;
			if (ZoneIdAt(0, startIdx, source.Layer) == 0)
			{
				var found = false;
				var bestDist = int.MaxValue;
				for (var d = 0; d < 8; d++)
				{
					var candidate = source + Ra2PathSearch.Direction(d);
					var nbNative = NativeCell(candidate);
					if ((uint)nbNative.X >= (uint)fineStride || (uint)nbNative.Y >= (uint)fineStride)
						continue;

					var nbIdx = nbNative.Y * fineStride + nbNative.X;
					if (ZoneIdAt(0, nbIdx, candidate.Layer) == 0 ||
						(source.Layer == 0 && !CanStepBetween(heightGrid, rampGrid, startIdx, nbIdx)))
						continue;

					var dist = (candidate - target).LengthSquared;
					if (!found || dist < bestDist)
					{
						found = true;
						bestDist = dist;
						resolvedSource = candidate;
					}
				}

				if (GetLayerTransition(source) is CPos startPortal)
				{
					var pIdx = startNative.Y * fineStride + startNative.X;
					if (ZoneIdAt(0, pIdx, startPortal.Layer) != 0)
					{
						var dist = (startPortal - target).LengthSquared;
						if (!found || dist < bestDist)
						{
							found = true;
							bestDist = dist;
							resolvedSource = startPortal;
						}
					}
				}

				if (!found)
					return false;
				startNative = NativeCell(resolvedSource);
			}

			var endIdx = endNative.Y * fineStride + endNative.X;
			if (ZoneIdAt(0, endIdx, target.Layer) == 0)
			{
				var sourceTop = ZoneIdAt(2, startNative.Y * fineStride + startNative.X, resolvedSource.Layer);
				var foundStepReachable = false;
				var bestStepReachableDist = int.MaxValue;
				CPos stepReachableCandidate = default;
				var foundReachable = false;
				var bestReachableDist = int.MaxValue;
				var foundAny = false;
				var bestAnyDist = int.MaxValue;
				CPos anyCandidate = default;
				for (var d = 0; d < 8; d++)
				{
					var candidate = target + Ra2PathSearch.Direction(d);
					var nbNative = NativeCell(candidate);
					if ((uint)nbNative.X >= (uint)fineStride || (uint)nbNative.Y >= (uint)fineStride)
						continue;

					var nbIdx = nbNative.Y * fineStride + nbNative.X;
					if (ZoneIdAt(0, nbIdx, candidate.Layer) == 0)
						continue;

					var dist = (candidate - resolvedSource).LengthSquared;
					if (!foundAny || dist < bestAnyDist)
					{
						foundAny = true;
						bestAnyDist = dist;
						anyCandidate = candidate;
					}

					var candidateTop = ZoneIdAt(2, nbIdx, candidate.Layer);
					if (FindTopLevelCached(sourceTop, candidateTop) != null)
					{
						if ((target.Layer != 0 || CanStepBetween(heightGrid, rampGrid, nbIdx, endIdx)) &&
							(!foundStepReachable || dist < bestStepReachableDist))
						{
							foundStepReachable = true;
							bestStepReachableDist = dist;
							stepReachableCandidate = candidate;
						}

						if (!foundReachable || dist < bestReachableDist)
						{
							foundReachable = true;
							bestReachableDist = dist;
							resolvedTarget = candidate;
						}
					}
				}

				if (GetLayerTransition(target) is CPos endPortal && ZoneIdAt(0, endIdx, endPortal.Layer) != 0)
				{
					var dist = (endPortal - resolvedSource).LengthSquared;
					if (!foundAny || dist < bestAnyDist)
					{
						foundAny = true;
						bestAnyDist = dist;
						anyCandidate = endPortal;
					}

					var candidateTop = ZoneIdAt(2, endIdx, endPortal.Layer);
					if (FindTopLevelCached(sourceTop, candidateTop) != null &&
						(!foundStepReachable || dist < bestStepReachableDist))
					{
						foundStepReachable = true;
						bestStepReachableDist = dist;
						stepReachableCandidate = endPortal;
					}
				}

				if (foundStepReachable)
					resolvedTarget = stepReachableCandidate;
				else if (!foundReachable)
				{
					if (!foundAny)
						return false;
					resolvedTarget = anyCandidate;
				}
			}

			return true;
		}

		int[] FindTopLevelCached(int from, int to)
		{
			var cache = unexcludedPaths[2];
			if (!cache.TryGetValue((from, to), out var cached))
			{
				cached = FindLevel(2, from, to, null, null);
				if (cache.Count == PathCacheSize)
					cache.Clear();
				cache.Add((from, to), cached);
			}

			return cached;
		}

		public Func<CPos, bool> Find(CPos source, CPos target)
		{
			FlushDirtyCells();
			if (!TryResolveEndpoints(source, target, out var resolvedSource, out var resolvedTarget))
				return null;

			var paths = FindPathsResolved(resolvedSource, resolvedTarget, null, out _);
			if (paths == null)
				return null;

			var regions = paths[0].ToHashSet();
			return cell => ZoneAt(0, cell) is int zone && regions.Contains(zone);
		}

		public Ra2ZoneRoute FindZoneRoute(CPos source, CPos target, HashSet<(int Level, int First, int Second)> exclusions) =>
			FindZoneRouteInto(source, target, exclusions, null);

		internal Ra2ZoneRoute FindZoneRouteInto(CPos source, CPos target, HashSet<(int Level, int First, int Second)> exclusions, Ra2ZoneRoute reusable)
		{
			FlushDirtyCells();
			if (!TryResolveEndpoints(source, target, out var resolvedSource, out var resolvedTarget))
				return null;

			var transition = bridgePortals != null ? getLayerTransitionDelegate : null;
			if (exclusions == null)
			{
				var startNative = NativeCell(resolvedSource);
				var endNative = NativeCell(resolvedTarget);
				var from0 = ZoneIdAt(0, startNative.Y * fineStride + startNative.X, resolvedSource.Layer);
				var to0 = ZoneIdAt(0, endNative.Y * fineStride + endNative.X, resolvedTarget.Layer);
				if (from0 == 0 || to0 == 0)
					return null;

				var routeKey = ((long)from0 << 32) | (uint)to0;
				if (!unexcludedRoutes.TryGetValue(routeKey, out var cachedRoute))
				{
					var paths = FindPathsResolved(resolvedSource, resolvedTarget, null, out var bits);
					cachedRoute = (paths, bits);
					if (unexcludedRoutes.Count == PathCacheSize)
						unexcludedRoutes.Clear();
					unexcludedRoutes.Add(routeKey, cachedRoute);
				}

				if (cachedRoute.Paths == null)
					return null;

				if (reusable != null)
				{
					reusable.Reset(resolvedSource, cachedRoute.Paths, zoneAtDelegate, cellsInZoneDelegate, linksForZoneDelegate, allCellsInZoneVisitedDelegate, cachedRoute.Bits, transition);
					return reusable;
				}

				return new Ra2ZoneRoute(resolvedSource, cachedRoute.Paths, zoneAtDelegate, cellsInZoneDelegate, linksForZoneDelegate, null, allCellsInZoneVisitedDelegate, cachedRoute.Bits, transition);
			}

			var repaired = FindRepairedPaths(resolvedSource, resolvedTarget, exclusions, out var repairedBits);
			return repaired == null ? null : new Ra2ZoneRoute(resolvedSource, repaired, zoneAtDelegate, cellsInZoneDelegate, linksForZoneDelegate, null, allCellsInZoneVisitedDelegate, repairedBits, transition);
		}

		int[][] FindRepairedPaths(CPos source, CPos target, HashSet<(int Level, int First, int Second)> exclusions, out uint[] allowedBits)
		{
			allowedBits = null;
			var start = NativeCell(source);
			var end = NativeCell(target);
			var from = ZoneIdAt(0, start.Y * fineStride + start.X, source.Layer);
			var to = ZoneIdAt(0, end.Y * fineStride + end.X, target.Layer);
			if (from == 0 || to == 0)
				return null;

			if (!repairedPaths.TryGetValue((from, to), out var routes))
			{
				if (repairedPaths.Count == PathCacheSize)
					repairedPaths.Clear();
				repairedPaths.Add((from, to), routes = new());
			}

			foreach (var route in routes)
				if (route.Exclusions.SetEquals(exclusions))
				{
					allowedBits = route.Bits;
					return route.Paths;
				}

			var paths = FindPathsResolved(source, target, exclusions, out _);
			if (paths != null)
				allowedBits = BuildAllowedBits(paths[0]);

			if (routes.Count == RepairsPerEndpointPair)
				routes.RemoveAt(0);
			// The caller can add more exclusions after this search.
			routes.Add((new HashSet<(int, int, int)>(exclusions), paths, allowedBits));
			return paths;
		}

		int[][] FindPathsResolved(CPos source, CPos target, HashSet<(int Level, int First, int Second)> excluded, out uint[] level0Bits)
		{
			level0Bits = null;
			var start = NativeCell(source);
			var end = NativeCell(target);
			var startIdx = start.Y * fineStride + start.X;
			var endIdx = end.Y * fineStride + end.X;
			var paths = new int[3][];
			var topUnexcluded = false;
			for (var level = 2; level >= 0; level--)
			{
				var from = ZoneIdAt(level, startIdx, source.Layer);
				var to = ZoneIdAt(level, endIdx, target.Layer);
				if (from == 0 || to == 0)
					return null;

				// Until the zone graph changes, the endpoint zones determine the parent route.
				var cache = unexcludedPaths[level];
				if (level == 2 && excluded != null)
					paths[level] = FindRepairedTopLevel(from, to, excluded, out topUnexcluded);
				else if (level == 1 && excluded != null)
					paths[level] = FindRepairedMidLevel(from, to, paths[2], topUnexcluded, excluded);
				else if (excluded != null || !cache.TryGetValue((from, to), out paths[level]))
				{
					paths[level] = FindLevel(level, from, to, level == 2 ? null : paths[level + 1], excluded);
					if (excluded == null)
					{
						if (cache.Count == PathCacheSize)
						{
							cache.Clear();
							if (level == 0)
								unexcludedAllowedBits.Clear();
						}

						cache.Add((from, to), paths[level]);
						if (level == 0 && paths[0] != null)
						{
							level0Bits = BuildAllowedBits(paths[0]);
							unexcludedAllowedBits[(from, to)] = level0Bits;
						}
					}
				}
				else if (level == 0 && paths[0] != null && unexcludedAllowedBits.TryGetValue((from, to), out var cachedBits))
					level0Bits = cachedBits;

				if (paths[level] == null)
					return null;
			}

			return paths;
		}

		int[] FindRepairedTopLevel(int from, int to, HashSet<(int Level, int First, int Second)> excluded, out bool usedUnexcluded)
		{
			var level2Count = 0;
			foreach (var edge in excluded)
				if (edge.Level == 2)
					level2Count++;

			if (level2Count == 0)
			{
				usedUnexcluded = true;
				return FindTopLevelCached(from, to);
			}

			usedUnexcluded = false;
			// The top level has no parent corridor. Only its own excluded links affect its path.
			if (!repairedTopPaths.TryGetValue((from, to), out var routes))
			{
				if (repairedTopPaths.Count == PathCacheSize)
					repairedTopPaths.Clear();
				repairedTopPaths.Add((from, to), routes = new());
			}

			foreach (var route in routes)
			{
				if (route.Edges.Count != level2Count)
					continue;

				var match = true;
				foreach (var edge in excluded)
					if (edge.Level == 2 && !route.Edges.Contains(edge))
					{
						match = false;
						break;
					}

				if (match)
					return route.Path;
			}

			var edges = new HashSet<(int Level, int First, int Second)>(level2Count);
			foreach (var edge in excluded)
				if (edge.Level == 2)
					edges.Add(edge);

			var path = FindLevel(2, from, to, null, edges);
			if (routes.Count == RepairsPerEndpointPair)
				routes.RemoveAt(0);
			routes.Add((edges, path));
			return path;
		}

		int[] FindRepairedMidLevel(int from, int to, int[] parentPath, bool parentIsUnexcluded, HashSet<(int Level, int First, int Second)> excluded)
		{
			var level1Count = 0;
			foreach (var edge in excluded)
				if (edge.Level == 1)
					level1Count++;

			if (level1Count == 0 && parentIsUnexcluded)
			{
				var cache = unexcludedPaths[1];
				if (!cache.TryGetValue((from, to), out var cached))
				{
					cached = FindLevel(1, from, to, parentPath, null);
					if (cache.Count == PathCacheSize)
						cache.Clear();
					cache.Add((from, to), cached);
				}

				return cached;
			}

			if (!repairedMidPaths.TryGetValue((from, to), out var routes))
			{
				if (repairedMidPaths.Count == PathCacheSize)
					repairedMidPaths.Clear();
				repairedMidPaths.Add((from, to), routes = new());
			}

			foreach (var route in routes)
			{
				if (!ReferenceEquals(route.ParentPath, parentPath) || route.Edges.Count != level1Count)
					continue;

				var match = true;
				foreach (var edge in excluded)
					if (edge.Level == 1 && !route.Edges.Contains(edge))
					{
						match = false;
						break;
					}

				if (match)
					return route.Path;
			}

			var edges = new HashSet<(int Level, int First, int Second)>(level1Count);
			foreach (var edge in excluded)
				if (edge.Level == 1)
					edges.Add(edge);

			var path = FindLevel(1, from, to, parentPath, level1Count == 0 ? null : edges);
			if (routes.Count == RepairsPerEndpointPair)
				routes.RemoveAt(0);
			routes.Add((parentPath, edges, path));
			return path;
		}

		int? ZoneAt(int level, CPos cell)
		{
			var native = NativeCell(cell);
			if ((uint)native.X >= (uint)fineStride || (uint)native.Y >= (uint)fineStride)
				return null;

			var zone = ZoneIdAt(level, native.Y * fineStride + native.X, cell.Layer);
			return zone != 0 ? zone : null;
		}

		IEnumerable<CPos> CellsInZone(int level, int zone)
		{
			var region = levels[level][zone];
			if (region == null)
				yield break;

			var size = 2 << level;
			var origin = region.Block * size;
			if (region.Layer == 0)
			{
				var grid = cellZones[level];
				for (var y = origin.Y; y < origin.Y + size; y++)
				{
					if ((uint)y >= (uint)fineStride)
						continue;
					var row = y * fineStride;
					var cy = y - width;
					for (var x = origin.X; x < origin.X + size; x++)
						if ((uint)x < (uint)fineStride && grid[row + x] == zone)
							yield return new CPos(x - 1, cy);
				}
			}
			else if (bridgeZones != null)
			{
				var bGrid = bridgeZones[level];
				var layer = region.Layer;
				for (var y = origin.Y; y < origin.Y + size; y++)
				{
					if ((uint)y >= (uint)fineStride)
						continue;
					var row = y * fineStride;
					var cy = y - width;
					for (var x = origin.X; x < origin.X + size; x++)
						if ((uint)x < (uint)fineStride && bGrid.TryGetValue(row + x, out var z) && z == zone)
							yield return new CPos(x - 1, cy, layer);
				}
			}
		}

		bool AllCellsInZoneVisited(int level, int zone, HashSet<CPos> visited)
		{
			var region = levels[level][zone];
			if (region == null)
				return true;

			var size = 2 << level;
			var origin = region.Block * size;
			if (region.Layer == 0)
			{
				var grid = cellZones[level];
				for (var y = origin.Y; y < origin.Y + size; y++)
				{
					if ((uint)y >= (uint)fineStride)
						continue;
					var row = y * fineStride;
					var cy = y - width;
					for (var x = origin.X; x < origin.X + size; x++)
						if ((uint)x < (uint)fineStride && grid[row + x] == zone && !visited.Contains(new CPos(x - 1, cy)))
							return false;
				}
			}
			else if (bridgeZones != null)
			{
				var bGrid = bridgeZones[level];
				var layer = region.Layer;
				for (var y = origin.Y; y < origin.Y + size; y++)
				{
					if ((uint)y >= (uint)fineStride)
						continue;
					var row = y * fineStride;
					var cy = y - width;
					for (var x = origin.X; x < origin.X + size; x++)
						if ((uint)x < (uint)fineStride && bGrid.TryGetValue(row + x, out var z) && z == zone &&
							!visited.Contains(new CPos(x - 1, cy, layer)))
							return false;
				}
			}

			return true;
		}

		IEnumerable<int> LinksForZone(int level, int zone) => levels[level][zone]?.LinkRegions ?? Array.Empty<int>();

		static float CostAfterStep(float previous, double diagonalOffset)
		{
			var exact = previous + 1.0 + diagonalOffset;
			var rounded = (float)exact;
			return rounded > exact ? MathF.BitDecrement(rounded) : rounded;
		}

		int[] FindLevel(int level, int start, int target, int[] parentPath, HashSet<(int Level, int First, int Second)> excluded)
		{
			if (start == target)
				return new[] { start };

			var regions = levels[level];
			var ws = Interlocked.Exchange(ref cachedWorkspace, null) ?? new SearchWorkspace();
			try
			{
				var costGen = ws.BeginCosts(regions.Count);
				var costs = ws.Costs;
				var costStamps = ws.CostStamps;
				costStamps[start] = costGen;
				costs[start] = 0;

				uint parentGen = 0;
				uint[] parentStamps = null;
				if (parentPath != null)
				{
					parentGen = ws.BeginParents(levels[level + 1].Count);
					parentStamps = ws.ParentStamps;
					for (var i = 0; i < parentPath.Length; i++)
						parentStamps[parentPath[i]] = parentGen;
				}

				uint exclGen = 0;
				uint[] exclStamps = null;
				var hasLevelExclusions = false;
				if (excluded != null && excluded.Count > 0)
				{
					foreach (var edge in excluded)
					{
						if (edge.Level != level)
							continue;

						if (!hasLevelExclusions)
						{
							hasLevelExclusions = true;
							exclGen = ws.BeginExclusions(regions.Count);
							exclStamps = ws.ExclStamps;
						}

						if ((uint)edge.First < (uint)exclStamps.Length)
							exclStamps[edge.First] = exclGen;
						if ((uint)edge.Second < (uint)exclStamps.Length)
							exclStamps[edge.Second] = exclGen;
					}
				}

				var parentsArr = levelParents[level];
				var linksArr = levelLinks[level];
				var heap = ws.Heap;
				var exp = ws.Expanded;
				heap.Clear();
				exp.Clear();
				heap.Add(default);
				heap.Add(new Node(start, 0, -1));
				while (heap.Count > 1)
				{
					var current = heap[1];
					if (current.Region == target)
					{
						var path = new List<int>();
						path.Add(current.Region);
						for (var previous = current.Previous; previous >= 0; previous = exp[previous].Previous)
							path.Add(exp[previous].Region);
						path.Reverse();
						return path.ToArray();
					}

					heap[1] = heap[^1];
					heap.RemoveAt(heap.Count - 1);
					for (var index = 1; index * 2 < heap.Count;)
					{
						var child = index * 2;
						if (child + 1 < heap.Count && heap[child + 1].Cost < heap[child].Cost)
							child++;
						if (heap[index].Cost <= heap[child].Cost)
							break;
						(heap[index], heap[child]) = (heap[child], heap[index]);
						index = child;
					}

					var currentIndex = exp.Count;
					exp.Add(current);
					var straightCost = CostAfterStep(current.Cost, 0);
					var diagonalCost = CostAfterStep(current.Cost, 0.001);
					var currentExcluded = hasLevelExclusions && exclStamps[current.Region] == exclGen;
					var links = linksArr[current.Region] ?? Array.Empty<Link>();
					for (var i = 0; i < links.Length; i++)
					{
						var link = links[i];
						var nextRegion = link.Region;
						var cost = link.Diagonal ? diagonalCost : straightCost;
						if (costStamps[nextRegion] == costGen && cost >= costs[nextRegion])
							continue;
						if (parentStamps != null && parentStamps[parentsArr[nextRegion]] != parentGen)
							continue;
						if (currentExcluded && exclStamps[nextRegion] == exclGen &&
							excluded.Contains((level, Math.Min(current.Region, nextRegion), Math.Max(current.Region, nextRegion))))
							continue;

						costStamps[nextRegion] = costGen;
						costs[nextRegion] = cost;
						var node = new Node(nextRegion, cost, currentIndex);
						var index = heap.Count;
						heap.Add(node);
						while (index > 1 && heap[index / 2].Cost > cost)
						{
							heap[index] = heap[index / 2];
							index /= 2;
						}

						heap[index] = node;
					}
				}

				return null;
			}
			finally
			{
				Interlocked.Exchange(ref cachedWorkspace, ws);
			}
		}
	}
}
