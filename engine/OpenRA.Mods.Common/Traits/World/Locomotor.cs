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
using OpenRA.Graphics;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Primitives;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.Common.Traits
{
	[Flags]
	public enum CellFlag : byte
	{
		HasFreeSpace = 0,
		HasMovingActor = 1,
		HasStationaryActor = 2,
		HasMovableActor = 4,
		HasCrushableActor = 8,
		HasTemporaryBlocker = 16,
		HasTransitOnlyActor = 32,
	}

	public static class LocomoterExts
	{
		public static bool HasCellFlag(this CellFlag c, CellFlag cellFlag)
		{
			// PERF: Enum.HasFlag is slower and requires allocations.
			return (c & cellFlag) == cellFlag;
		}

		public static bool HasMovementType(this MovementType m, MovementType movementType)
		{
			// PERF: Enum.HasFlag is slower and requires allocations.
			return (m & movementType) == movementType;
		}
	}

	public static class CustomMovementLayerType
	{
		public const byte Tunnel = 1;
		public const byte Subterranean = 2;
		public const byte Jumpjet = 3;
		public const byte ElevatedBridge = 4;
	}

	[TraitLocation(SystemActors.World | SystemActors.EditorWorld)]
	[Desc("Used by Mobile. Attach these to the world actor. You can have multiple variants by adding @suffixes.")]
	public class LocomotorInfo : TraitInfo, NotBefore<ICustomMovementLayerInfo>
	{
		[Desc("Locomotor ID.")]
		public readonly string Name = "default";

		public readonly int WaitAverage = 40;

		public readonly int WaitSpread = 10;

		[Desc("Allow multiple (infantry) units in one cell.")]
		public readonly bool SharesCell = false;

		[Desc("Can the actor be ordered to move in to shroud?")]
		public readonly bool MoveIntoShroud = true;

		[Desc("RA2 1.006 TooBigToFitUnderBridge=true: blocks layer-0 water movement underneath elevated bridges.")]
		public readonly bool TooBigToFitUnderBridge = false;

		[Desc("e.g. crate, wall, infantry")]
		public readonly BitSet<CrushClass> Crushes = default;

		[Desc("Types of damage that are caused while crushing. Leave empty for no damage types.")]
		public readonly BitSet<DamageType> CrushDamageTypes = default;

		[FieldLoader.LoadUsing(nameof(LoadSpeeds), true)]
		[Desc("Lower the value on rough terrain. Leave out entries for impassable terrain.")]
		public readonly Dictionary<string, TerrainInfo> TerrainSpeeds;

		protected static object LoadSpeeds(MiniYaml y)
		{
			var speeds = y.ToDictionary()["TerrainSpeeds"].Nodes;
			var ret = new Dictionary<string, TerrainInfo>(speeds.Count);
			foreach (var t in speeds)
			{
				var speed = FieldLoader.GetValue<int>("speed", t.Value.Value);
				if (speed > 0)
				{
					var nodesDict = t.Value.ToDictionary();
					var cost = nodesDict.TryGetValue("PathingCost", out var entry)
						? FieldLoader.GetValue<short>("cost", entry.Value)
						: 10000 / speed;
					ret.Add(t.Key, new TerrainInfo(speed, (short)cost));
				}
			}

			ret.TrimExcess();
			return ret;
		}

		public class TerrainInfo
		{
			public static readonly TerrainInfo Impassable = new();

			public readonly short Cost;
			public readonly int Speed;

			public TerrainInfo()
			{
				Cost = PathGraph.MovementCostForUnreachableCell;
				Speed = 0;
			}

			public TerrainInfo(int speed, short cost)
			{
				Speed = speed;
				Cost = cost;
			}
		}

		public virtual bool DisableDomainPassabilityCheck => false;

		public override object Create(ActorInitializer init) { return new Locomotor(init.Self, this); }
	}

	public class Locomotor : IWorldLoaded
	{
		readonly struct CellCache
		{
			public readonly LongBitSet<PlayerBitMask> Immovable;
			public readonly LongBitSet<PlayerBitMask> Crushable;
			public readonly CellFlag CellFlag;

			public CellCache(LongBitSet<PlayerBitMask> immovable, CellFlag cellFlag, LongBitSet<PlayerBitMask> crushable = default)
			{
				Immovable = immovable;
				Crushable = crushable;
				CellFlag = cellFlag;
			}
		}

		public readonly LocomotorInfo Info;
		public readonly uint MovementClass;

		/// <summary>
		/// Raised when the movement cost for a cell changes, providing the old and new costs.
		/// </summary>
		public event Action<CPos, short, short> CellCostChanged;

		readonly LocomotorInfo.TerrainInfo[] terrainInfos;
		readonly World world;
		readonly HashSet<CPos> dirtyCells = new();
		readonly bool sharesCell;

		byte[] dirtyGroundCells;
		int mapWidth;
		int mapHeight;
		MapGridType gridType;
		HashSet<CPos> overheadBridgeCells;
		CellLayer<short>[] cellsCost;
		CellLayer<CellCache>[] blockingCache;

		IActorMap actorMap;

		public Locomotor(Actor self, LocomotorInfo info)
		{
			Info = info;
			sharesCell = info.SharesCell;
			world = self.World;

			var terrainInfo = world.Map.Rules.TerrainInfo;
			terrainInfos = new LocomotorInfo.TerrainInfo[terrainInfo.TerrainTypes.Length];
			for (var i = 0; i < terrainInfos.Length; i++)
				if (!info.TerrainSpeeds.TryGetValue(terrainInfo.TerrainTypes[i].Type, out terrainInfos[i]))
					terrainInfos[i] = LocomotorInfo.TerrainInfo.Impassable;

			MovementClass = (uint)terrainInfos.Select(ti => ti.Cost != PathGraph.MovementCostForUnreachableCell).ToBits();
		}

		public short MovementCostForCell(CPos cell)
		{
			return MovementCostForCell(cell, true);
		}

		short MovementCostForCell(CPos cell, bool checkPlayableBounds)
		{
			if (checkPlayableBounds ? !world.Map.ContainsPlayableCell(cell) : !world.Map.Contains(cell))
				return PathGraph.MovementCostForUnreachableCell;

			return cellsCost[cell.Layer][cell];
		}

		public int MovementSpeedForCell(CPos cell)
		{
			var index = cell.Layer == 0 ? world.Map.GetTerrainIndex(cell) :
				world.GetCustomMovementLayers()[cell.Layer].GetTerrainIndex(cell);

			return terrainInfos[index].Speed;
		}

		public short MovementCostToEnterCell(Actor actor, CPos destNode, BlockedByActor check, Actor ignoreActor, bool ignoreSelf = false, SubCell subCell = SubCell.FullCell, bool checkPlayableBounds = true)
		{
			if (actor?.OccupiesSpace is Mobile mobile && Util.AreAdjacentCells(mobile.ToCell, destNode) &&
				IsRa2Cliff(actor, mobile.ToCell, destNode))
				return PathGraph.MovementCostForUnreachableCell;

			var cellCost = MovementCostForCell(destNode, checkPlayableBounds);

			if (cellCost == PathGraph.MovementCostForUnreachableCell ||
				!CanMoveFreelyInto(actor, destNode, subCell, check, ignoreActor, ignoreSelf))
				return PathGraph.MovementCostForUnreachableCell;

			return cellCost;
		}

		bool IsRa2Cliff(Actor actor, CPos source, CPos target)
		{
			if (actor?.OccupiesSpace is Mobile { UsesRa2GroundMovement: true } &&
				source.Layer == 0 && target.Layer == 0 &&
				world.Map.ContainsPlayableCell(source) && world.Map.ContainsPlayableCell(target))
			{
				var map = world.Map;
				var heightDifference = map.Height[target] - map.Height[source];
				return Math.Abs(heightDifference) == 1 && map.Ramp[heightDifference > 0 ? source : target] == 0;
			}

			return false;
		}

		internal CellLayer<short> GroundCellsCost => cellsCost != null && cellsCost.Length > 0 ? cellsCost[0] : null;

		internal bool IsGroundCellImpassable(CPos cell) => IsCellImpassable(cell);

		internal bool IsCellImpassable(CPos cell)
		{
			if (cellsCost != null && cell.Layer < cellsCost.Length && cellsCost[cell.Layer] != null)
				return cellsCost[cell.Layer][cell] == PathGraph.MovementCostForUnreachableCell;

			if (terrainInfos != null && world?.Map != null)
			{
				var index = cell.Layer == 0
					? world.Map.GetTerrainIndex(cell)
					: world.GetCustomMovementLayers()[cell.Layer].GetTerrainIndex(cell);
				return index == byte.MaxValue || terrainInfos[index].Cost == PathGraph.MovementCostForUnreachableCell;
			}

			return false;
		}

		public short MovementCostToEnterCell(Actor actor, CPos srcNode, CPos destNode, BlockedByActor check, Actor ignoreActor, bool ignoreSelf = false)
		{
			var map = world.Map;
			if (!map.ContainsPlayableCell(destNode))
				return PathGraph.MovementCostForUnreachableCell;

			if (srcNode.Layer == 0 && destNode.Layer == 0)
			{
				if (map.Grid.MaximumTerrainHeight > 0)
				{
					var height = map.Height;
					var difference = Math.Abs(height[destNode] - height[srcNode]);
					if (difference > 1 || difference == 1 && IsRa2Cliff(actor, srcNode, destNode))
						return PathGraph.MovementCostForUnreachableCell;
				}
				else if (IsRa2Cliff(actor, srcNode, destNode))
					return PathGraph.MovementCostForUnreachableCell;
			}

			var cellCost = cellsCost[destNode.Layer][destNode];
			if (cellCost == PathGraph.MovementCostForUnreachableCell ||
				!CanMoveFreelyInto(actor, destNode, SubCell.FullCell, check, ignoreActor, ignoreSelf))
				return PathGraph.MovementCostForUnreachableCell;

			return cellCost;
		}

		internal bool HasOnlyIncomingFullCellReservations(Actor actor, CPos cell, Actor ignoreActor)
		{
			if (sharesCell || (cell.Layer != 0 && cell.Layer != CustomMovementLayerType.ElevatedBridge))
				return false;

			var reserved = false;
			foreach (var other in world.ActorMap.GetActorsAt(cell))
			{
				if (other == actor || other == ignoreActor)
					continue;

				if (other.OccupiesSpace is not Mobile mobile || !mobile.HasIncomingFullCellReservation(cell))
					return false;

				reserved = true;
			}

			return reserved;
		}

		internal bool HasOnlyIdleRa2DriveBlockers(Actor actor, CPos cell, Actor ignoreActor)
		{
			if (sharesCell || (cell.Layer != 0 && cell.Layer != CustomMovementLayerType.ElevatedBridge) ||
				actor.OccupiesSpace is not Mobile mover || mover.Info.Ra2DriveSpeed == 0)
				return false;

			var blocked = false;
			foreach (var other in world.ActorMap.GetActorsAt(cell))
			{
				if (other == actor || other == ignoreActor)
					continue;
				if (other.Owner != actor.Owner || other.OccupiesSpace is not Mobile mobile ||
					!mobile.Info.Ra2IdleDriveBlocker || mobile.IsTraitDisabled || mobile.IsTraitPaused ||
					mobile.FromCell != cell || mobile.ToCell != cell || mobile.ToSubCell != SubCell.FullCell ||
					mobile.CurrentMovementTypes.HasMovementType(MovementType.Horizontal))
					return false;
				blocked = true;
			}

			return blocked;
		}

		internal Ra2CellEntry ClassifyRa2GroundOccupants(Actor actor, CPos cell, Actor ignoreActor)
		{
			if (sharesCell || (cell.Layer != 0 && cell.Layer != CustomMovementLayerType.ElevatedBridge))
				return Ra2CellEntry.No;

			var canCheckIdle = actor.OccupiesSpace is Mobile mover && mover.Info.Ra2DriveSpeed != 0;
			var allReserved = true;
			var allIdle = canCheckIdle;
			var anyOther = false;
			foreach (var other in world.ActorMap.GetActorsAt(cell))
			{
				if (other == actor || other == ignoreActor)
					continue;

				if (other.OccupiesSpace is not Mobile mobile)
					return Ra2CellEntry.No;

				anyOther = true;
				if (allReserved && !mobile.HasIncomingFullCellReservation(cell))
					allReserved = false;

				if (allIdle && (other.Owner != actor.Owner || !mobile.Info.Ra2IdleDriveBlocker ||
					mobile.IsTraitDisabled || mobile.IsTraitPaused ||
					mobile.FromCell != cell || mobile.ToCell != cell || mobile.ToSubCell != SubCell.FullCell ||
					mobile.CurrentMovementTypes.HasMovementType(MovementType.Horizontal)))
					allIdle = false;

				if (!allReserved && !allIdle)
					return Ra2CellEntry.No;
			}

			if (!anyOther)
				return Ra2CellEntry.No;
			if (allReserved)
				return Ra2CellEntry.MovingBlock;
			return allIdle ? Ra2CellEntry.Temp : Ra2CellEntry.No;
		}

		// Determines whether the actor is blocked by other Actors
		bool CanMoveFreelyInto(Actor actor, CPos cell, SubCell subCell, BlockedByActor check, Actor ignoreActor, bool ignoreSelf)
		{
			// If the check allows: We are not blocked by other actors.
			if (check == BlockedByActor.None)
				return true;

			var cellCache = GetCache(cell);
			var cellFlag = cellCache.CellFlag;

			// No actor in the cell or free SubCell.
			if (cellFlag == CellFlag.HasFreeSpace)
				return true;

			// If actor is null we're just checking what would happen theoretically.
			// In such a scenario - we'll just assume any other actor in the cell will block us by default.
			// If we have a real actor, we can then perform the extra checks that allow us to avoid being blocked.
			if (actor == null)
				return false;

			// All actors that may be in the cell can be crushed.
			if (cellCache.Crushable.Overlaps(actor.Owner.PlayerMask))
				return true;

			// If the check allows: We are not blocked by moving units.
			if (check <= BlockedByActor.Stationary && !cellFlag.HasCellFlag(CellFlag.HasStationaryActor))
				return true;

			// If the check allows: We are not blocked by units that we can force to move out of the way.
			if (check <= BlockedByActor.Immovable && !cellCache.Immovable.Overlaps(actor.Owner.PlayerMask))
				return true;

			// Cache doesn't account for ignored actors, subcells, temporary blockers or transit only actors.
			// These must use the slow path.
			if (ignoreActor == null && !ignoreSelf && subCell == SubCell.FullCell &&
				!cellFlag.HasCellFlag(CellFlag.HasTemporaryBlocker) && !cellFlag.HasCellFlag(CellFlag.HasTransitOnlyActor))
			{
				// We already know there are uncrushable actors in the cell so we are always blocked.
				if (check == BlockedByActor.All)
					return false;

				// We already know there are either immovable or stationary actors which the check does not allow.
				if (!cellFlag.HasCellFlag(CellFlag.HasCrushableActor))
					return false;

				// All actors in the cell are immovable and some cannot be crushed.
				if (!cellFlag.HasCellFlag(CellFlag.HasMovableActor))
					return false;

				// All actors in the cell are stationary and some cannot be crushed.
				if (check == BlockedByActor.Stationary && !cellFlag.HasCellFlag(CellFlag.HasMovingActor))
					return false;
			}

			if (subCell == SubCell.FullCell)
			{
				foreach (var otherActor in world.ActorMap.GetActorsAt(cell))
					if (IsBlockedBy(actor, otherActor, ignoreActor, ignoreSelf, cell, check, cellFlag))
						return false;
			}
			else
			{
				foreach (var otherActor in world.ActorMap.GetActorsAt(cell, subCell))
					if (IsBlockedBy(actor, otherActor, ignoreActor, ignoreSelf, cell, check, cellFlag))
						return false;
			}

			return true;
		}

		public bool CanStayInCell(CPos cell)
		{
			if (!world.Map.ContainsPlayableCell(cell))
				return false;

			return !GetCache(cell).CellFlag.HasCellFlag(CellFlag.HasTransitOnlyActor);
		}

		public SubCell GetAvailableSubCell(Actor self, CPos cell, BlockedByActor check, SubCell preferredSubCell = SubCell.Any, Actor ignoreActor = null, bool checkPlayableBounds = true)
		{
			if (MovementCostForCell(cell, checkPlayableBounds) == PathGraph.MovementCostForUnreachableCell)
				return SubCell.Invalid;

			if (check > BlockedByActor.None)
			{
				if (!sharesCell && preferredSubCell == SubCell.FullCell)
				{
					var cellFlag = GetCache(cell).CellFlag;
					foreach (var otherActor in world.ActorMap.GetActorsAt(cell))
						if (IsBlockedBy(self, otherActor, ignoreActor, false, cell, check, cellFlag))
							return SubCell.Invalid;

					return SubCell.FullCell;
				}

				bool CheckTransient(Actor otherActor) => IsBlockedBy(self, otherActor, ignoreActor, false, cell, check, GetCache(cell).CellFlag);
				return world.ActorMap.FreeSubCell(cell, preferredSubCell, CheckTransient);
			}

			if (!sharesCell)
				return world.ActorMap.AnyActorsAt(cell, SubCell.FullCell) ? SubCell.Invalid : SubCell.FullCell;

			return world.ActorMap.FreeSubCell(cell, preferredSubCell);
		}

		struct IsCrushableByVisitor : ITraitVisitor<ICrushable>
		{
			public Actor Other;
			public Actor Crusher;
			public BitSet<CrushClass> Crushes;
			public bool Crushable;

			public bool Visit(ICrushable crushable)
			{
				if (crushable.CrushableBy(Other, Crusher, Crushes))
				{
					Crushable = true;
					return false;
				}

				return true;
			}
		}

		struct CellBlockingCrushableVisitor : ITraitVisitor<ICrushable>
		{
			public Actor Actor;
			public BitSet<CrushClass> Crushes;
			public LongBitSet<PlayerBitMask> Players;
			public bool HasAny;

			public bool Visit(ICrushable crushable)
			{
				HasAny = true;
				Players = Players.Union(crushable.CrushableBy(Actor, Crushes));
				return true;
			}
		}

		/// <remarks>This logic is replicated in <see cref="HierarchicalPathFinder.ActorIsBlocking"/> and
		/// <see cref="HierarchicalPathFinder.ActorCellIsBlocking"/>. If this method is updated please update those as
		/// well.</remarks>
		bool IsBlockedBy(Actor actor, Actor otherActor, Actor ignoreActor, bool ignoreSelf, CPos cell, BlockedByActor check, CellFlag cellFlag)
		{
			if (otherActor == ignoreActor || (ignoreSelf && otherActor == actor))
				return false;

			var otherMobile = otherActor.OccupiesSpace as Mobile;
			var otherIsMovable = otherMobile != null && !otherMobile.IsTraitDisabled && !otherMobile.IsTraitPaused && !otherMobile.IsImmovable;
			var otherIsMoving = otherIsMovable && otherMobile.CurrentMovementTypes.HasMovementType(MovementType.Horizontal);

			// If the check allows: We are not blocked by allied units that we can force to move out of the way.
			if (check <= BlockedByActor.Immovable && cellFlag.HasCellFlag(CellFlag.HasMovableActor) && otherIsMovable &&
				actor.Owner.RelationshipWith(otherActor.Owner) == PlayerRelationship.Ally)
				return false;

			// If the check allows: we are not blocked by moving units.
			if (check <= BlockedByActor.Stationary && cellFlag.HasCellFlag(CellFlag.HasMovingActor) && otherIsMoving)
				return false;

			if (cellFlag.HasCellFlag(CellFlag.HasTemporaryBlocker))
			{
				// If there is a temporary blocker in our path, but we can remove it, we are not blocked.
				var temporaryBlocker = otherActor.TraitOrDefault<ITemporaryBlocker>();
				if (temporaryBlocker != null && temporaryBlocker.CanRemoveBlockage(otherActor, actor))
					return false;
			}

			if (cellFlag.HasCellFlag(CellFlag.HasTransitOnlyActor))
			{
				// Transit only tiles should not block movement
				if (otherActor.OccupiesSpace is Building building && building.TransitOnlyCells().Contains(cell))
					return false;
			}

			// If we cannot crush the other actor in our way, we are blocked.
			if (!cellFlag.HasCellFlag(CellFlag.HasCrushableActor) || Info.Crushes.IsEmpty)
				return true;

			if (otherMobile != null && !otherMobile.HasCrushableTrait)
				return true;

			// If the other actor in our way cannot be crushed, we are blocked.
			var visitor = new IsCrushableByVisitor { Other = otherActor, Crusher = actor, Crushes = Info.Crushes };
			otherActor.VisitTraits<ICrushable, IsCrushableByVisitor>(ref visitor);
			return !visitor.Crushable;
		}

		public void WorldLoaded(World w, WorldRenderer wr)
		{
			var map = w.Map;
			actorMap = w.ActorMap;
			map.CustomTerrain.CellEntryChanged += UpdateCellCost;
			map.Tiles.CellEntryChanged += UpdateCellCost;
			actorMap.CellUpdated += CellUpdated;

			cellsCost = new[] { new CellLayer<short>(map) };
			blockingCache = new[] { new CellLayer<CellCache>(map) };
			mapWidth = map.MapSize.X;
			mapHeight = map.MapSize.Y;
			gridType = map.Grid.Type;
			dirtyGroundCells = new byte[mapWidth * mapHeight];

			if (Info.TooBigToFitUnderBridge)
			{
				overheadBridgeCells = new HashSet<CPos>();
				RebuildOverheadBridgeCells(w);
				w.ActorAdded += OnBridgeActorChanged;
				w.ActorRemoved += OnBridgeActorChanged;
			}

			foreach (var cell in map.AllCells)
				UpdateCellCost(cell);

			// NotBefore<> ensures all custom movement layers have been initialized.
			var customMovementLayers = world.GetCustomMovementLayers();
			Array.Resize(ref cellsCost, customMovementLayers.Length);
			Array.Resize(ref blockingCache, customMovementLayers.Length);
			foreach (var cml in customMovementLayers)
			{
				if (cml == null)
					continue;

				var cellLayer = new CellLayer<short>(map);
				cellsCost[cml.Index] = cellLayer;
				blockingCache[cml.Index] = new CellLayer<CellCache>(map);

				foreach (var cell in map.AllCells)
				{
					var index = cml.GetTerrainIndex(cell);

					var cost = PathGraph.MovementCostForUnreachableCell;

					if (index != byte.MaxValue)
						cost = terrainInfos[index].Cost;

					cellLayer[cell] = cost;
				}
			}

			// PERF: default(CellCache) matches UpdateCellBlocking for empty cells; only update occupied cells across all layers.
			var occupiedCells = new HashSet<CPos>();
			foreach (var actor in actorMap.AllActors())
			{
				foreach (var occupied in actor.OccupiesSpace.OccupiedCells())
				{
					var cell = occupied.Cell;
					if (cell.Layer < blockingCache.Length && blockingCache[cell.Layer] != null &&
						blockingCache[cell.Layer].Contains(cell) && occupiedCells.Add(cell))
						UpdateCellBlocking(cell);
				}
			}
		}

		CellCache GetCache(CPos cell)
		{
			if (cell.Layer == 0 && dirtyGroundCells != null)
			{
				var uv = cell.ToMPos(gridType);
				if ((uint)uv.U < (uint)mapWidth && (uint)uv.V < (uint)mapHeight)
				{
					var idx = uv.V * mapWidth + uv.U;
					if (dirtyGroundCells[idx] != 0)
					{
						dirtyGroundCells[idx] = 0;
						UpdateCellBlocking(cell);
					}

					return blockingCache[0].RawEntries[idx];
				}
			}

			if (dirtyCells.Count > 0 && dirtyCells.Remove(cell))
				UpdateCellBlocking(cell);

			var cache = blockingCache[cell.Layer];

			return cache[cell];
		}

		void CellUpdated(CPos cell)
		{
			if (cell.Layer == 0 && dirtyGroundCells != null)
			{
				var uv = cell.ToMPos(gridType);
				if ((uint)uv.U < (uint)mapWidth && (uint)uv.V < (uint)mapHeight)
				{
					dirtyGroundCells[uv.V * mapWidth + uv.U] = 1;
					return;
				}
			}

			dirtyCells.Add(cell);
		}

		static bool IsOverheadBridgeActor(Actor actor)
		{
			var name = actor.Info.Name;
			return name == "bridge1" || name == "bridge2" || name == "bridgb1" || name == "bridgb2";
		}

		void RebuildOverheadBridgeCells(World w)
		{
			overheadBridgeCells.Clear();
			var map = w.Map;

			var layers = w.GetCustomMovementLayers();
			if (CustomMovementLayerType.ElevatedBridge < layers.Length && layers[CustomMovementLayerType.ElevatedBridge] != null)
			{
				var bridgeLayer = layers[CustomMovementLayerType.ElevatedBridge];
				var impassable = map.Rules.TerrainInfo.GetTerrainIndex("Impassable");
				foreach (var cell in map.AllCells)
				{
					var idx = bridgeLayer.GetTerrainIndex(cell);
					if (idx != byte.MaxValue && idx != impassable)
						overheadBridgeCells.Add(cell);
				}
			}

			foreach (var actor in w.Actors)
			{
				if (actor.IsDead || !IsOverheadBridgeActor(actor))
					continue;

				var step = actor.Info.Name.EndsWith("1", StringComparison.Ordinal) ? new CVec(0, -1) : new CVec(-1, 0);
				for (var i = -1; i <= 3; i++)
				{
					var c = actor.Location + i * step;
					if (map.Contains(c))
						overheadBridgeCells.Add(c);
				}
			}
		}

		void OnBridgeActorChanged(Actor actor)
		{
			if (!IsOverheadBridgeActor(actor) || overheadBridgeCells == null || cellsCost == null)
				return;

			var previous = new HashSet<CPos>(overheadBridgeCells);
			RebuildOverheadBridgeCells(world);

			foreach (var cell in previous)
				if (!overheadBridgeCells.Contains(cell))
					UpdateCellCost(cell);

			foreach (var cell in overheadBridgeCells)
				if (!previous.Contains(cell))
					UpdateCellCost(cell);
		}

		void UpdateCellCost(CPos cell)
		{
			var index = cell.Layer == 0
				? world.Map.GetTerrainIndex(cell)
				: world.GetCustomMovementLayers()[cell.Layer].GetTerrainIndex(cell);

			var cost = PathGraph.MovementCostForUnreachableCell;

			if (index != byte.MaxValue)
				cost = terrainInfos[index].Cost;

			if (cell.Layer == 0 && Info.TooBigToFitUnderBridge && overheadBridgeCells != null && overheadBridgeCells.Contains(cell))
				cost = PathGraph.MovementCostForUnreachableCell;

			var cache = cellsCost[cell.Layer];
			if (CellCostChanged == null)
				cache[cell] = cost;
			else
			{
				var uv = cell.ToMPos(world.Map);
				var oldCost = cache[uv];
				cache[uv] = cost;
				CellCostChanged(cell, oldCost, cost);
			}
		}

		/// <remarks>This logic is replicated in <see cref="HierarchicalPathFinder.ActorIsBlocking"/> and
		/// <see cref="HierarchicalPathFinder.ActorCellIsBlocking"/>. If this method is updated please update those as
		/// well.</remarks>
		void UpdateCellBlocking(CPos cell)
		{
			using (new PerfSample("locomotor_cache"))
			{
				var cache = blockingCache[cell.Layer];

				var actors = actorMap.GetActorsAt(cell);
				var cellFlag = CellFlag.HasFreeSpace;

				var hasAny = false;
				foreach (var _ in actors)
				{
					hasAny = true;
					break;
				}

				if (!hasAny)
				{
					cache[cell] = new CellCache(default, cellFlag);
					return;
				}

				if (sharesCell && actorMap.HasFreeSubCell(cell))
				{
					cache[cell] = new CellCache(default, cellFlag);
					return;
				}

				var cellImmovablePlayers = default(LongBitSet<PlayerBitMask>);
				var cellCrushablePlayers = world.AllPlayersMask;
				var worldHasCrushables = world.HasAnyTrait<ICrushable>();

				foreach (var actor in actors)
				{
					var actorImmovablePlayers = world.AllPlayersMask;
					var actorCrushablePlayers = world.NoPlayersMask;

					var mobile = actor.OccupiesSpace as Mobile;
					var isMovable = mobile != null && !mobile.IsTraitDisabled && !mobile.IsTraitPaused && !mobile.IsImmovable;
					var isMoving = isMovable && mobile.CurrentMovementTypes.HasMovementType(MovementType.Horizontal);

					var isTransitOnly = actor.OccupiesSpace is Building building && building.TransitOnlyCells().Contains(cell);

					if (isTransitOnly)
						cellFlag |= CellFlag.HasTransitOnlyActor;

					if (worldHasCrushables && (mobile == null || mobile.HasCrushableTrait))
					{
						var crushVisitor = new CellBlockingCrushableVisitor
						{
							Actor = actor,
							Crushes = Info.Crushes,
							Players = actorCrushablePlayers
						};
						actor.VisitTraits<ICrushable, CellBlockingCrushableVisitor>(ref crushVisitor);
						if (crushVisitor.HasAny)
						{
							cellFlag |= CellFlag.HasCrushableActor;
							actorCrushablePlayers = crushVisitor.Players;
						}
					}

					if (isMoving)
						cellFlag |= CellFlag.HasMovingActor;
					else
						cellFlag |= CellFlag.HasStationaryActor;

					if (isMovable)
					{
						cellFlag |= CellFlag.HasMovableActor;
						actorImmovablePlayers = actorImmovablePlayers.Except(actor.Owner.AlliedPlayersMask);
					}

					// PERF: Only perform ITemporaryBlocker trait look-up if mod/map rules contain any actors that are temporary blockers
					if (world.RulesContainTemporaryBlocker && (mobile == null || mobile.HasTemporaryBlockerTrait))
					{
						// If there is a temporary blocker in this cell.
						if (actor.TraitOrDefault<ITemporaryBlocker>() != null)
							cellFlag |= CellFlag.HasTemporaryBlocker;
					}

					cellCrushablePlayers = cellCrushablePlayers.Intersect(actorCrushablePlayers);
					cellImmovablePlayers = cellImmovablePlayers.Union(actorImmovablePlayers);
				}

				cache[cell] = new CellCache(cellImmovablePlayers, cellFlag, cellCrushablePlayers);
			}
		}
	}
}
