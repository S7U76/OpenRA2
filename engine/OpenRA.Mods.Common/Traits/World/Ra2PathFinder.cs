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
using System.Threading;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Common.Traits
{
	public sealed class Ra2PathFinder : PathFinder, IWorldLoaded
	{
		const int LargeGroupSearchLimit = 512;
		const int CloseApproachProbeLimit = 2048;
		const int MaxZoneSearchAttempts = 5;

		sealed class QueryCache
		{
			public readonly int Width;
			public readonly int Height;
			public readonly Ra2PathSearch.Workspace Workspace = new();
			public readonly Ra2ZoneRoute ReusableZoneRoute = new();
			public readonly HashSet<CPos> TrafficCells = new();
			public readonly uint[] Admission;
			public byte[] GroupFootStamps;
			uint nextAttempt;
			byte nextGroupFoot;

			public QueryCache(int width, int height, MapGridType gridType)
			{
				Width = width;
				Height = height;
				Workspace.ConfigureGrid(width, height, gridType);
				Admission = new uint[width * height];
			}

			public readonly Dictionary<CPos, Ra2CellEntry> BlockedEntries = new();

			public uint BeginAttempt()
			{
				if (++nextAttempt >= 0x7fffffffu)
				{
					Array.Clear(Admission, 0, Admission.Length);
					nextAttempt = 1;
				}

				return nextAttempt;
			}

			public byte BeginGroupFoot(out byte[] stamps)
			{
				GroupFootStamps ??= new byte[Width * Height];
				if (++nextGroupFoot == 0)
				{
					Array.Clear(GroupFootStamps, 0, GroupFootStamps.Length);
					nextGroupFoot = 1;
				}

				stamps = GroupFootStamps;
				return nextGroupFoot;
			}
		}

		internal bool UseGroupDriveTrack => useGroupDriveTrack && flatGroupCorridor?.Value != null;
		readonly Lazy<Ra2FlatGroupCorridor> flatGroupCorridor;
		Dictionary<(uint MovementClass, BitSet<CrushClass> Crushes), Ra2FlatGroupCorridor> alternateCorridors;
		readonly bool useGroupDriveTrack;
		readonly bool useZoneConstrainedSearch;
		readonly int largeGroupSearchLimit;
		Ra2FlatGroupCorridor preparedFlatGroupCorridor;
		QueryCache cachedQueryCache;
		Ra2ZoneRoute.RepairWorkspace cachedRepairWorkspace;
		Ra2PathSearch.ZoneSearchCheckpoints cachedSearchCheckpoints;

		public Ra2PathFinder(Actor self)
			: this(self, false) { }

		internal Ra2PathFinder(Actor self, bool useGroupDriveTrack, bool useZoneConstrainedSearch = false,
			bool useOriginalLargeGroupSearchLimit = false)
			: base(self)
		{
			this.useGroupDriveTrack = useGroupDriveTrack;
			this.useZoneConstrainedSearch = useZoneConstrainedSearch;
			largeGroupSearchLimit = useOriginalLargeGroupSearchLimit ? Ra2PathSearch.DefaultLimit : LargeGroupSearchLimit;
			if (useGroupDriveTrack || useZoneConstrainedSearch)
				flatGroupCorridor = new Lazy<Ra2FlatGroupCorridor>(() =>
				{
					var prepared = preparedFlatGroupCorridor;
					preparedFlatGroupCorridor = null;
					var defaultLocomotor = GetDefaultGroundLocomotor(self.World);
					return Ra2FlatGroupCorridor.TryCreateForLocomotor(
						self.World.Map, prepared, self.World, defaultLocomotor, defaultLocomotor?.Info.Crushes ?? default);
				});
		}

		static Locomotor GetDefaultGroundLocomotor(World world)
		{
			if (world?.WorldActor?.Info == null)
				return null;

			foreach (var locomotor in world.WorldActor.TraitsImplementing<Locomotor>())
				if (locomotor.Info is { SharesCell: false, Name: "wheeled" })
					return locomotor;

			foreach (var locomotor in world.WorldActor.TraitsImplementing<Locomotor>())
				if (UsesGroundLocomotor(locomotor.Info))
					return locomotor;

			return null;
		}

		Ra2FlatGroupCorridor GetOrCreateAlternateCorridor(World world, Locomotor locomotor, BitSet<CrushClass> crushes)
		{
			alternateCorridors ??= new();
			var key = (locomotor.MovementClass, crushes);
			if (!alternateCorridors.TryGetValue(key, out var alternate))
			{
				alternate = Ra2FlatGroupCorridor.TryCreateForLocomotor(world.Map, null, world, locomotor, crushes);
				alternateCorridors[key] = alternate;
			}

			return alternate;
		}

		Ra2FlatGroupCorridor SelectFlatGroupCorridor(World world, Locomotor locomotor, BlockedByActor check, Actor ignoreActor)
		{
			if (flatGroupCorridor?.Value is not { } primary)
				return null;

			var crushes = locomotor.Info.Crushes;
			var matchesTerrain = primary.MatchesLocomotorTerrain(locomotor);
			if (check == BlockedByActor.None ||
				(ignoreActor != null && Ra2FlatGroupCorridor.MayBlockAnyCorridor(world, ignoreActor)))
			{
				if (matchesTerrain)
					return primary.HasBlockedCells ? null : primary;

				var terrainCorridor = GetOrCreateAlternateCorridor(world, locomotor, crushes);
				return terrainCorridor == null || terrainCorridor.HasBlockedCells ? null : terrainCorridor;
			}

			if (matchesTerrain && (crushes == primary.Crushes || !primary.HasCrushableBlockedCells))
				return primary;

			return GetOrCreateAlternateCorridor(world, locomotor, crushes);
		}

		void IWorldLoaded.WorldLoaded(World w, WorldRenderer wr)
		{
			base.WorldLoaded(w, wr);
			if (w.Type == WorldType.Regular && useZoneConstrainedSearch && largeGroupSearchLimit == Ra2PathSearch.DefaultLimit &&
				flatGroupCorridor is { IsValueCreated: false })
			{
				var defaultLocomotor = GetDefaultGroundLocomotor(w);
				preparedFlatGroupCorridor = Ra2FlatGroupCorridor.TryCreateForLocomotor(
					w.Map, null, w, defaultLocomotor, defaultLocomotor?.Info.Crushes ?? default);
			}
		}

		static bool HasEnabledCustomMovementLayer(World world, LocomotorInfo locomotor)
		{
			var layers = world?.GetCustomMovementLayers();
			if (layers == null)
				return false;

			foreach (var layer in layers)
				if (layer != null && layer.EnabledForLocomotor(locomotor))
					return true;

			return false;
		}

		// RA2 1.006: ShipLocomotionClass shares DriveLocomotionClass's exact track tables,
		// acceleration constants, and Path_Find corridor; HoverLocomotionClass also uses Path_Find.
		internal static bool UsesGroundLocomotor(LocomotorInfo info) =>
			info is { SharesCell: false, Name: "wheeled" or "tracked" or "heavytracked" or "naval" or "naval_small" or "lcraft" or "lcraft_heavy" };

		internal static bool UsesGroundSearch(Map map, CPos source, CPos target)
		{
			return (source.Layer == 0 || source.Layer == CustomMovementLayerType.ElevatedBridge)
				&& (target.Layer == 0 || target.Layer == CustomMovementLayerType.ElevatedBridge)
				&& map.ContainsPlayableCell(source) && map.ContainsPlayableCell(target);
		}

		internal static bool UsesFlatGroundStep(Map map, CPos source, CPos target)
		{
			return source.Layer == 0 && target.Layer == 0
				&& map.ContainsPlayableCell(source) && map.ContainsPlayableCell(target)
				&& map.Height[source] == map.Height[target]
				&& map.Ramp[source] == 0 && map.Ramp[target] == 0;
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		internal static Move ActiveMove(Actor actor)
		{
			var current = actor.CurrentActivity;
			if (current == null)
				return null;

			if (current is Move direct)
				return direct;

			if (current is AttackMoveActivity ama && ama.TryGetFastMove(out var fastMove))
				return fastMove;

			return current.FirstActivityImplementing<Move>();
		}

		internal static Ra2CellEntry? GroupDriveOccupants(Actor actor, CPos cell, Actor ignoreActor)
		{
			var released = false;
			var reserved = false;
			var stationary = false;
			foreach (var other in actor.World.ActorMap.GetActorsAt(cell))
			{
				if (other == actor || other == ignoreActor)
					continue;

				if (other.Owner != actor.Owner || other.OccupiesSpace is not Mobile mobile)
					return null;

				if (mobile.GroupDriveBodyReleased(cell))
					released = true;
				else if (mobile.HasIncomingFullCellReservation(cell) || IsWaitingGroupDrive(actor, other, mobile))
					reserved = true;
				else if (mobile.UsesRa2GroundMovement && !mobile.IsTraitDisabled && !mobile.IsTraitPaused &&
					mobile.FromCell == cell && mobile.ToCell == cell && mobile.ToSubCell == SubCell.FullCell &&
					!mobile.CurrentMovementTypes.HasMovementType(MovementType.Horizontal))
					stationary = true;
				else
					return null;
			}

			if (stationary)
				return Ra2CellEntry.Temp;
			if (reserved)
				return Ra2CellEntry.MovingBlock;
			return released ? Ra2CellEntry.Ok : null;
		}

		static bool IsWaitingGroupDrive(Actor actor, Actor other, Mobile blocker)
		{
			// RA2 1.006 UnitClass::Can_Enter_Cell:
			// any allied Foot with NavCom != 0, rotating, or moving (not head-on) returns MOVE_MOVING_BLOCK regardless of unit type.
			return !blocker.IsTraitDisabled && !blocker.IsTraitPaused && !blocker.IsImmovable &&
				!blocker.IsMovingBetweenCells &&
				(blocker.TurnToMove || ActiveMove(other) is { IsCanceling: false }) &&
				actor.OccupiesSpace is Mobile mover && EntryFacing(mover.Facing) != EntryFacing(blocker.Facing, 0x7fff);
		}

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		internal static int EntryFacing(WAngle facing, int offset = 0)
		{
			var nativeFacing = ((896 - facing.Angle) * 64 + offset) & 0xffff;
			return (((nativeFacing >> 12) + 1) >> 1) & 7;
		}

		[ThreadStatic]
		static List<Actor> scratchTrafficBlockers;

		// toggles the blocker route, occupied neighbors, and the cell ahead in that order.
		static HashSet<CPos> TrafficCells(Actor actor, Mobile mobile, CPos source, HashSet<CPos> cells)
		{
			var world = actor.World;
			var map = world.Map;
			var actorMap = world.ActorMap;
			var ahead = source + Ra2PathSearch.Direction(EntryFacing(mobile.Facing));
			cells.Clear();
			var blockers = scratchTrafficBlockers ??= new List<Actor>(8);
			blockers.Clear();
			foreach (var a in actorMap.GetActorsAt(ahead))
				if (a.OccupiesSpace is not Mobile foot || foot.FromCell == ahead)
					blockers.Add(a);

			if (blockers.Count == 0)
			{
				for (var y = -2; y <= 2 && blockers.Count == 0; y++)
					for (var x = -2; x <= 2 && blockers.Count == 0; x++)
					{
						var cell = ahead + new CVec(x, y);
						foreach (var a in actorMap.GetActorsAt(cell))
						{
							if (a.OccupiesSpace is Mobile foot && foot.FromCell == cell && foot.IsMovingBetweenCells && foot.ToCell == ahead)
							{
								blockers.Add(a);
								break;
							}
						}
					}
			}

			for (var bi = 0; bi < blockers.Count; bi++)
			{
				var blocker = blockers[bi];
				var minimum = blocker.OccupiesSpace is Mobile foot && foot.Locomotor.Info.SharesCell ? 2 : 3;
				if (ActiveMove(blocker) is not { StoredPath: { } path } || path.Count < minimum)
					continue;

				for (var i = path.Count - 1; i >= Math.Max(0, path.Count - 24); i--)
					Toggle(path[i]);
			}

			blockers.Clear();

			for (var x = -2; x <= 2; x++)
				for (var y = -2; y <= 2; y++)
				{
					var cell = ahead + new CVec(x, y);
					if (cell == source || !map.ContainsPlayableCell(cell))
						continue;

					foreach (var a in actorMap.GetActorsAt(cell))
					{
						if (a.OccupiesSpace is not Mobile foot || !foot.GroupDriveBodyReleased(cell))
						{
							Toggle(cell);
							break;
						}
					}
				}

			Toggle(ahead);
			return cells;

			void Toggle(CPos cell)
			{
				if (!cells.Add(cell))
					cells.Remove(cell);
			}
		}

		public override List<CPos> FindPathToTargetCell(Actor self, IEnumerable<CPos> sources, CPos target,
			BlockedByActor check, Func<CPos, int> customCost = null, Actor ignoreActor = null, bool laneBias = true)
		{
			var starts = sources as IReadOnlyList<CPos> ?? sources.ToArray();
			var map = self.World.Map;
			if (self.OccupiesSpace is not Mobile mobile || !UsesGroundLocomotor(mobile.Locomotor.Info) ||
				starts.Count != 1 || customCost != null || !UsesGroundSearch(map, starts[0], target))
				return base.FindPathToTargetCell(self, starts, target, check, customCost, ignoreActor, laneBias);

			return FindGroundPath(self, starts[0], target, check, ignoreActor);
		}

		internal List<CPos> FindPathAvoidingCell(Actor self, CPos source, CPos target,
			BlockedByActor check, CPos blockedCell, Actor ignoreActor = null)
		{
			if (source == blockedCell || target == blockedCell)
				return NoPath;

			var map = self.World.Map;
			if (self.OccupiesSpace is not Mobile mobile || !UsesGroundLocomotor(mobile.Locomotor.Info) ||
				!UsesGroundSearch(map, source, target))
				return base.FindPathToTargetCell(
					self, new[] { source }, target, check,
					customCost: c => c == blockedCell ? PathGraph.PathCostForInvalidPath : 0,
					ignoreActor: ignoreActor);

			return FindGroundPath(self, source, target, check, ignoreActor, blockedCell: blockedCell);
		}

		internal List<CPos> FindGroundPath(Actor self, CPos source, CPos target, BlockedByActor check,
			Actor ignoreActor, int reservationCost = 1, CPos? blockedCell = null)
		{
			if (blockedCell.HasValue && (source == blockedCell.Value || target == blockedCell.Value))
				return NoPath;

#if RA2_PATH_PROBE
			using var sample = PathProbe.MeasureQuery(self, source, target, (int)check);
#endif
			var map = self.World.Map;
			var mobile = (Mobile)self.OccupiesSpace;
			var locomotor = mobile.Locomotor;
			if (!blockedCell.HasValue && IsSurroundedOnGroundLayer(self, locomotor, source, target, check, ignoreActor))
				return NoPath;
			var activeMove = ActiveMove(self);
			var nativeGroup = check == BlockedByActor.All &&
				activeMove is { UsesGroupDriveTrack: true };

			var mapWidth = map.MapSize.X;
			var mapHeight = map.MapSize.Y;
			var gridType = map.Grid.Type;
			var mapHeightArr = map.Height.RawEntries;
			var queryCache = Interlocked.Exchange(ref cachedQueryCache, null);
			if (queryCache == null || queryCache.Width != mapWidth || queryCache.Height != mapHeight)
				queryCache = new QueryCache(mapWidth, mapHeight, gridType);
			else
				queryCache.Workspace.ConfigureGrid(mapWidth, mapHeight, gridType);
			try
			{
			var ws = queryCache.Workspace;
			var gridCells = ws.GridCells;
			var admissionCache = queryCache.Admission;
			var entryGen = ws.BeginEntrySearch();
			if (blockedCell is { Layer: 0 } bc)
			{
				var bcUv = bc.ToMPos(gridType);
				if ((uint)bcUv.U < (uint)mapWidth && (uint)bcUv.V < (uint)mapHeight && map.Height.TryGetValue(bc, out var bcHeight))
				{
					ref var gc = ref gridCells[bcUv.V * mapWidth + bcUv.U];
					gc.EntryStamp = entryGen;
					gc.EntryHeight = bcHeight;
					gc.Entry = (sbyte)Ra2CellEntry.No;
				}
			}

			CPos lastSource = default;
			var sourceHeight = -1;
			var blockedEntries = queryCache.BlockedEntries;
			if (blockedEntries.Count > 0)
				blockedEntries.Clear();
			Ra2CellEntry Enter(CPos from, CPos cell)
			{
				if (from.Layer != 0 || cell.Layer != 0)
					return ComputeEntry(from, cell);

				var uv = cell.ToMPos(gridType);
				if ((uint)uv.U >= (uint)mapWidth || (uint)uv.V >= (uint)mapHeight)
					return ComputeEntry(from, cell);

				if (lastSource != from || sourceHeight < 0)
				{
					lastSource = from;
					if (gridType == MapGridType.RectangularIsometric && from.X >= from.Y)
					{
						var fu = (from.X - from.Y) >> 1;
						var fv = from.X + from.Y;
						sourceHeight = (uint)fu < (uint)mapWidth && (uint)fv < (uint)mapHeight ? mapHeightArr[fv * mapWidth + fu] : -1;
					}
					else
						sourceHeight = map.Height.TryGetValue(from, out var height) ? height : -1;
				}

				var idx = uv.V * mapWidth + uv.U;
				ref var saved = ref gridCells[idx];
				// Level approaches share terrain and occupancy results within this synchronous query.
				if (saved.EntryStamp == entryGen && saved.EntryHeight == sourceHeight)
					return (Ra2CellEntry)saved.Entry;

				var result = ComputeEntry(from, cell);
				if (sourceHeight >= 0 && (gridType != MapGridType.RectangularIsometric || cell.X >= cell.Y))
				{
					var cellHeight = (short)mapHeightArr[idx];
					if (cellHeight == sourceHeight)
					{
						saved.EntryStamp = entryGen;
						saved.EntryHeight = cellHeight;
						saved.Entry = (sbyte)result;
					}
				}

				return result;
			}

			var customLayers = self.World.GetCustomMovementLayers();
			var bridgeLayer = customLayers != null && customLayers.Length > CustomMovementLayerType.ElevatedBridge
				? customLayers[CustomMovementLayerType.ElevatedBridge]
				: null;
			if (bridgeLayer != null && !bridgeLayer.EnabledForLocomotor(locomotor.Info))
				bridgeLayer = null;

			CPos? BridgeTransition(CPos cell)
			{
				if (bridgeLayer == null)
					return null;

				if (cell.Layer == 0)
				{
					var deck = new CPos(cell.X, cell.Y, CustomMovementLayerType.ElevatedBridge);
					return bridgeLayer.EntryMovementCost(locomotor.Info, deck) != PathGraph.MovementCostForUnreachableCell
						? deck : null;
				}

				if (cell.Layer == CustomMovementLayerType.ElevatedBridge)
				{
					var ground = new CPos(cell.X, cell.Y, 0);
					return bridgeLayer.ExitMovementCost(locomotor.Info, ground) != PathGraph.MovementCostForUnreachableCell
						? ground : null;
				}

				return null;
			}

			Func<CPos, CPos?> defaultLayerTransition = bridgeLayer != null ? BridgeTransition : null;

			Ra2CellEntry ComputeEntry(CPos from, CPos cell)
			{
				if (blockedCell.HasValue && cell == blockedCell.Value)
					return Ra2CellEntry.No;
				if (from.Layer != cell.Layer)
				{
					if (from.X != cell.X || from.Y != cell.Y)
						return Ra2CellEntry.No;

					if (from.Layer == 0)
					{
						if (bridgeLayer == null || cell.Layer != CustomMovementLayerType.ElevatedBridge ||
							bridgeLayer.EntryMovementCost(locomotor.Info, cell) == PathGraph.MovementCostForUnreachableCell)
							return Ra2CellEntry.No;
					}
					else if (cell.Layer == 0)
					{
						if (bridgeLayer == null || from.Layer != CustomMovementLayerType.ElevatedBridge ||
							bridgeLayer.ExitMovementCost(locomotor.Info, cell) == PathGraph.MovementCostForUnreachableCell)
							return Ra2CellEntry.No;
					}
					else
						return Ra2CellEntry.No;
				}

				if (locomotor.MovementCostToEnterCell(self, from, cell, check, ignoreActor) != PathGraph.MovementCostForUnreachableCell)
					return Ra2CellEntry.Ok;
				if (!map.ContainsPlayableCell(cell))
					return Ra2CellEntry.Outside;

				// Keep terrain and cliff checks directional, including on a repeated visit.
				if (check == BlockedByActor.None ||
					locomotor.MovementCostToEnterCell(self, from, cell, BlockedByActor.None, ignoreActor) == PathGraph.MovementCostForUnreachableCell)
					return Ra2CellEntry.No;

				// A synchronous query keeps the same occupants until it returns to the activity.
				if (!blockedEntries.TryGetValue(cell, out var entry))
				{
					entry = ClassifyOccupants(cell);
					blockedEntries.Add(cell, entry);
				}

				return entry;
			}

			Ra2CellEntry ClassifyOccupants(CPos cell)
			{
				if (nativeGroup && GroupDriveOccupants(self, cell, ignoreActor) is Ra2CellEntry entry)
					return entry;
				return locomotor.ClassifyRa2GroundOccupants(self, cell, ignoreActor);
			}

			Dictionary<CPos, bool> footAdjacency = null;
			byte[] groundFootStamps = null;
			byte groundFootGen = 0;
			bool? hasApproach = null;
			var checkCloseApproach = false;
			bool CheckApproach()
			{
				hasApproach ??= checkCloseApproach
					? Ra2PathSearch.MayReachApproachWithin(source, target, map.ContainsPlayableCell, Enter, CloseApproachProbeLimit, defaultLayerTransition)
					: defaultLayerTransition != null
						? Ra2PathSearch.MayReachApproachWithin(source, target, map.ContainsPlayableCell, Enter, 64, defaultLayerTransition)
						: Ra2PathSearch.MayReachApproach(source, target, map.ContainsPlayableCell, Enter);
				return hasApproach.Value;
			}

			var flat = activeMove is { UsesGroupDriveTrack: true }
				? SelectFlatGroupCorridor(self.World, locomotor, check, ignoreActor)
				: null;
			var flatZones = useZoneConstrainedSearch ? flat?.FindZoneRouteInto(source, target, null, queryCache.ReusableZoneRoute) : null;
			var containsRegion = useZoneConstrainedSearch ? null : flat?.Find(source, target);
			if (flat != null && flatZones == null && containsRegion == null)
				return HasEnabledCustomMovementLayer(self.World, locomotor.Info) && PathExistsForLocomotor(locomotor, source, target)
					? FindHierarchicalPath()
					: NoPath;
			if (flatZones != null || containsRegion != null)
			{
				byte[] groupFootStamps;
				byte groupFootGen;
				HashSet<CPos> adjacentOverflow = null;
				if (self.World.ActorMap is ActorMap actorMapForGroup)
				{
					actorMapForGroup.GetGroundFootNeighborGrid(out groupFootStamps, out groupFootGen);
					if (bridgeLayer != null && actorMapForGroup.ElevatedBridgeMobiles != null && actorMapForGroup.ElevatedBridgeMobiles.Count > 0)
					{
						foreach (var foot in actorMapForGroup.ElevatedBridgeMobiles)
						{
							if (foot.ToCell.Layer != CustomMovementLayerType.ElevatedBridge)
								continue;

							foreach (var offset in CVec.Directions)
							{
								adjacentOverflow ??= new HashSet<CPos>();
								adjacentOverflow.Add(foot.ToCell + offset);
							}
						}
					}
				}
				else
				{
					groupFootGen = queryCache.BeginGroupFoot(out groupFootStamps);
					foreach (var pair in self.World.ActorsWithTrait<Mobile>())
					{
						var foot = pair.Trait;
						var footLayer = foot.ToCell.Layer;
						if (pair.Actor.OccupiesSpace != foot ||
							(footLayer != 0 && footLayer != CustomMovementLayerType.ElevatedBridge))
							continue;

						var cell = footLayer == 0 ? foot.Ra2GroupDriveFootprint : foot.ToCell;
						foreach (var offset in CVec.Directions)
						{
							var nb = cell + offset;
							if (footLayer == 0)
							{
								var nbUv = nb.ToMPos(gridType);
								if ((uint)nbUv.U < (uint)mapWidth && (uint)nbUv.V < (uint)mapHeight)
								{
									groupFootStamps[nbUv.V * mapWidth + nbUv.U] = groupFootGen;
									continue;
								}
							}

							adjacentOverflow ??= new HashSet<CPos>();
							adjacentOverflow.Add(nb);
						}
					}
				}

				bool IsGroupAdjacent(CPos cell)
				{
					if (cell.Layer == 0)
					{
						var uv = cell.ToMPos(gridType);
						if ((uint)uv.U < (uint)mapWidth && (uint)uv.V < (uint)mapHeight)
							return groupFootGen == 0
								? groupFootStamps[uv.V * mapWidth + uv.U] != 0
								: groupFootStamps[uv.V * mapWidth + uv.U] == groupFootGen;
					}

					return adjacentOverflow != null && adjacentOverflow.Contains(cell);
				}

				bool CanVisit(CPos cell) => containsRegion(cell) || IsGroupAdjacent(cell);

				var traffic = reservationCost == 1000 ? TrafficCells(self, mobile, source, queryCache.TrafficCells) : null;
				var route = flatZones != null
					? SearchZones(flatZones, excluded => flat.FindZoneRoute(source, target, excluded), IsGroupAdjacent, -1, true, traffic,
						flatCorridor: flat, flatFootStamps: groupFootStamps, flatFootGen: groupFootGen)
					: RunLocalSearch(source, target, Enter, CheckApproach, out _, reservationCost: reservationCost, canVisit: CanVisit,
						truncateCosts: true, traffic: traffic == null ? null : traffic.Contains);
				// FootClass copies up to twenty-four directions into its movement buffer.
				const int CellsInDriveBuffer = 25;
				if (route.Count > CellsInDriveBuffer)
					route.RemoveRange(0, route.Count - CellsInDriveBuffer);
				return route;
			}

			if (UsesGroundLocomotor(locomotor.Info) &&
				!HierarchicalPathFinder.IsClose(source, target))
			{
				// Oversized orders stay responsive by handing expensive local searches to the hierarchical finder.
				var limit = activeMove is { IsOversizedGroupMove: true } ? largeGroupSearchLimit : -1;
				if (useZoneConstrainedSearch)
				{
					if (SelectFlatGroupCorridor(self.World, locomotor, check, ignoreActor) is { } flatTerrain)
					{
						var flatRoute = flatTerrain.FindZoneRouteInto(source, target, null, queryCache.ReusableZoneRoute);
						if (flatRoute == null)
							return HasEnabledCustomMovementLayer(self.World, locomotor.Info) && PathExistsForLocomotor(locomotor, source, target)
								? FindHierarchicalPath()
								: NoPath;

						byte[] ovFootStamps = null;
						byte ovFootGen = 0;
						if (self.World.ActorMap is ActorMap actors)
							actors.GetGroundFootNeighborGrid(out ovFootStamps, out ovFootGen);
						return SearchZones(flatRoute, excluded => flatTerrain.FindZoneRoute(source, target, excluded),
							AdjacentToFoot, limit, false, null,
							flatCorridor: flatTerrain, flatFootStamps: ovFootStamps, flatFootGen: ovFootGen);
					}

					var finder = GetHierarchicalPathFinder(locomotor, check, ignoreActor);
					var zones = finder.FindGroundZoneRoute(source, target, null);
					if (zones == null && locomotor.MovementCostForCell(source) != PathGraph.MovementCostForUnreachableCell &&
						locomotor.MovementCostForCell(target) != PathGraph.MovementCostForUnreachableCell &&
						!PathExistsForLocomotor(locomotor, source, target))
						return NoPath;

					return SearchZones(zones,
						excluded => finder.FindGroundZoneRoute(source, target, (level, from, to) => excluded.Contains(ZoneEdge(level, from, to))),
						AdjacentToFoot, limit, false, null);
				}

				var corridor = FindGroundCorridor(locomotor, source, target, check, ignoreActor);
				if (corridor != null)
				{
					var guided = RunLocalSearch(source, target, Enter, CheckApproach, out var exhausted,
						iterationLimit: limit, reservationCost: reservationCost, corridor: corridor);
					if (limit >= 0 && exhausted)
						return FindHierarchicalPath();

					if (hasApproach == false || guided.Count != 0 && guided[0] == target)
						return guided;
				}

				if (limit >= 0)
				{
					var route = RunLocalSearch(source, target, Enter, CheckApproach, out var exhausted,
						iterationLimit: limit, reservationCost: reservationCost);
					return exhausted ? FindHierarchicalPath() : route;
				}
			}

			// This branch returns an empty path for a closed component. A capped guided search may fall back.
			checkCloseApproach = useZoneConstrainedSearch && largeGroupSearchLimit == Ra2PathSearch.DefaultLimit &&
				HierarchicalPathFinder.IsClose(source, target);

			var localRoute = RunLocalSearch(source, target, Enter, CheckApproach, out _, reservationCost: reservationCost);
			if (localRoute.Count == 0 && HasEnabledCustomMovementLayer(self.World, locomotor.Info) &&
				PathExistsForLocomotor(locomotor, source, target))
				return FindHierarchicalPath();

			return localRoute;

			List<CPos> RunLocalSearch(CPos from, CPos to, Func<CPos, CPos, Ra2CellEntry> enterFn,
				Func<bool> approachFn, out bool exhausted, int iterationLimit = -1, int reservationCost = 1,
				Func<CPos, bool> corridor = null, Func<CPos, bool> canVisit = null, bool truncateCosts = false, Func<CPos, bool> traffic = null)
			{
				return Ra2PathSearch.FindWithCheckpoints(from, to, enterFn, approachFn, out exhausted,
					iterationLimit: iterationLimit, reservationCost: reservationCost, corridor: corridor,
					canVisit: canVisit, truncateCosts: truncateCosts, traffic: traffic, borrowedWorkspace: ws,
					layerTransition: defaultLayerTransition);
			}

			bool AdjacentToFoot(CPos cell)
			{
				if (cell.Layer == 0)
				{
					var uv = cell.ToMPos(gridType);
					if ((uint)uv.U < (uint)mapWidth && (uint)uv.V < (uint)mapHeight && self.World.ActorMap is ActorMap actors)
					{
						if (groundFootStamps == null)
							actors.GetGroundFootNeighborGrid(out groundFootStamps, out groundFootGen);
						return groundFootGen == 0
							? groundFootStamps[uv.V * mapWidth + uv.U] != 0
							: groundFootStamps[uv.V * mapWidth + uv.U] == groundFootGen;
					}
				}

				// Occupancy may change between queries even during the same tick.
				footAdjacency ??= new();
				if (!footAdjacency.TryGetValue(cell, out var adjacent))
				{
					adjacent = HasAdjacentFoot(cell);
					footAdjacency.Add(cell, adjacent);
				}

				return adjacent;
			}

			bool HasAdjacentFoot(CPos cell)
			{
				var actorMap = self.World.ActorMap;
				var targetLayer = cell.Layer;
				foreach (var direction in CVec.Directions)
				{
					var adjacent = cell + direction;
					if (!actorMap.AnyActorsAt(adjacent))
						continue;

					foreach (var actor in actorMap.GetActorsAt(adjacent))
						if (actor.OccupiesSpace is Mobile foot && foot.ToCell.Layer == targetLayer &&
							(targetLayer == 0 ? foot.Ra2GroupDriveFootprint : foot.ToCell) == adjacent &&
							map.ContainsPlayableCell(adjacent))
							return true;
				}

				return false;
			}

			List<CPos> SearchZones(Ra2ZoneRoute zones, Func<HashSet<(int Level, int First, int Second)>, Ra2ZoneRoute> reroute,
				Func<CPos, bool> adjacentToFoot, int limit, bool truncateCosts, HashSet<CPos> trafficCells,
				Ra2FlatGroupCorridor flatCorridor = null, byte[] flatFootStamps = null, byte flatFootGen = 0)
			{
				HashSet<(int Level, int First, int Second)> exclusions = null;
				uint admissionAttempt = 0;
				var flatRoute = flatCorridor != null;
				int[] mposFineZones = null;
				var corridorGroundTerrainGuaranteed = false;
				var canUseFlatFastPath = flatRoute && flatFootStamps != null && gridType == MapGridType.RectangularIsometric &&
					source.Layer == 0 && target.Layer == 0 &&
					flatCorridor.TryGetMposFineZoneGrid(locomotor, out mposFineZones, out corridorGroundTerrainGuaranteed);
				Func<CPos, CPos?> zoneLayerTransition = flatRoute && flatCorridor.HasBridgeLayer
					? flatCorridor.GetLayerTransition
					: defaultLayerTransition;
				var canUseCheckpoints = flatRoute && !flatCorridor.HasBridgeLayer && largeGroupSearchLimit == Ra2PathSearch.DefaultLimit && !HierarchicalPathFinder.IsClose(source, target);
				Ra2PathSearch.ZoneSearchCheckpoints checkpoints = null;
				var groundCostArr = locomotor.GroundCellsCost?.RawEntries;
				var groundInfluenceArr = (self.World.ActorMap as ActorMap)?.RawGroundInfluence;
				var cellHeightArr = flatRoute && !flatCorridor.IsFlatMap ? mapHeightArr : null;
				var canInlineOccupied = check == BlockedByActor.All && !locomotor.Info.SharesCell &&
					!blockedCell.HasValue && ignoreActor == null && groundCostArr != null && groundInfluenceArr != null;
				var groundTerrainGuaranteed = groundCostArr != null && corridorGroundTerrainGuaranteed;
				var entryCtx = new Ra2PathSearch.FlatEntryContext(
					self, groundCostArr, groundInfluenceArr, cellHeightArr,
					EntryFacing(mobile.Facing), nativeGroup, mobile.Info.Ra2DriveSpeed != 0, canInlineOccupied,
					groundTerrainGuaranteed);
				Func<CPos, bool> trafficFallback = null;
				try
				{
				for (var attempt = 1; ; attempt++)
				{
					// Attempt 1 succeeds >99% of the time; defer checkpoint recording until a retry occurs.
					if (attempt == 2 && canUseCheckpoints && zones != null)
					{
						checkpoints = Interlocked.Exchange(ref cachedSearchCheckpoints, null) ?? new Ra2PathSearch.ZoneSearchCheckpoints();
						checkpoints.Attach(ws, null);
					}

					checkpoints?.Prepare(zones);
					var routeUsesBridge = flatRoute && flatCorridor.RouteUsesBridge(zones);
					var useFlat = canUseFlatFastPath && !routeUsesBridge && zones != null && zones.AllowedBits != null;
					admissionAttempt = zones == null || (useFlat && checkpoints == null) ? 0 : queryCache.BeginAttempt();
					bool exhausted;
					List<CPos> path;
					if (useFlat)
					{
						path = Ra2PathSearch.FindFlatZone(source, target, Enter, ComputeEntry, CheckApproach, AllowsCell,
							out exhausted, zones, mposFineZones, entryGen,
							admissionCache, admissionAttempt, flatFootStamps, flatFootGen,
							in entryCtx,
							iterationLimit: limit, reservationCost: reservationCost, truncateCosts: truncateCosts,
							trafficCells: trafficCells, checkpoints: checkpoints, borrowedWorkspace: ws);
					}
					else
					{
						if (trafficCells != null)
							trafficFallback ??= trafficCells.Contains;
						path = Ra2PathSearch.FindWithCheckpoints(source, target, Enter, CheckApproach, out exhausted,
							iterationLimit: limit, reservationCost: reservationCost, canVisit: zones == null ? null : AllowsCell,
							truncateCosts: truncateCosts, traffic: trafficFallback, accept: zones == null ? null : zones.Accept,
							checkpoints: checkpoints, borrowedWorkspace: ws,
							layerTransition: zoneLayerTransition);
					}

					if (exhausted && limit >= 0)
						return FindHierarchicalPath();
					if (path.Count != 0 || zones == null || attempt == MaxZoneSearchAttempts)
						return path;

					exclusions ??= new();
					var previous = exclusions.Count;
					var repairWorkspace = Interlocked.Exchange(ref cachedRepairWorkspace, null) ?? new Ra2ZoneRoute.RepairWorkspace();
					bool repaired;
					try
					{
						repaired = zones.RepairWithWorkspace(Enter, Exclude, repairWorkspace);
					}
					finally
					{
						Interlocked.Exchange(ref cachedRepairWorkspace, repairWorkspace);
					}

					if (!repaired)
					{
						zones = null;
						continue;
					}

					// With unchanged restrictions a second search would make the same decisions.
					if (exclusions.Count == previous || (zones = reroute(exclusions)) == null)
						return path;
				}
				}
				finally
				{
					if (checkpoints != null)
					{
						checkpoints.Prepare(null);
						checkpoints.Workspace = null;
						Interlocked.Exchange(ref cachedSearchCheckpoints, checkpoints);
					}

					ws.Reset();
				}

				bool AllowsCell(CPos cell)
				{
					if (cell.Layer != 0)
					{
						return checkpoints?.NextCheckpoint is { } recOther
							? zones.AllowsAndRecords(cell, adjacentToFoot, recOther.RequiredZones, recOther.ForbiddenZones)
							: zones.Contains(cell) || adjacentToFoot(cell);
					}

					var uv = cell.ToMPos(gridType);
					if ((uint)uv.U >= (uint)mapWidth || (uint)uv.V >= (uint)mapHeight)
					{
						return checkpoints?.NextCheckpoint is { } recOob
							? zones.AllowsAndRecords(cell, adjacentToFoot, recOob.RequiredZones, recOob.ForbiddenZones)
							: zones.Contains(cell) || adjacentToFoot(cell);
					}

					var idx = uv.V * mapWidth + uv.U;
					var packed = admissionCache[idx];
					if ((packed >> 1) == admissionAttempt)
						return (packed & 1) != 0;

					var allowed = checkpoints?.NextCheckpoint is { } recording
						? zones.AllowsAndRecords(cell, adjacentToFoot, recording.RequiredZones, recording.ForbiddenZones)
						: zones.Contains(cell) || adjacentToFoot(cell);
					admissionCache[idx] = (admissionAttempt << 1) | (allowed ? 1u : 0u);
					return allowed;
				}

				void Exclude(int level, int from, int to) => exclusions.Add(ZoneEdge(level, from, to));
			}

			static (int, int, int) ZoneEdge(int level, int from, int to) => (level, Math.Min(from, to), Math.Max(from, to));

			List<CPos> FindHierarchicalPath() =>
				base.FindPathToTargetCell(
					self, new[] { source }, target, check,
					customCost: blockedCell.HasValue ? c => c == blockedCell.Value ? PathGraph.PathCostForInvalidPath : 0 : null,
					ignoreActor: ignoreActor);
			}
			finally
			{
				Interlocked.Exchange(ref cachedQueryCache, queryCache);
			}
		}
	}
}
