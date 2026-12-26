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
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Common.Traits
{
	[TraitLocation(SystemActors.World | SystemActors.EditorWorld)]
	public class ActorMapInfo : TraitInfo
	{
		[Desc("Size of partition bins (cells)")]
		public readonly int BinSize = 10;

		public override object Create(ActorInitializer init) { return new ActorMap(init.World, this); }
	}

	public class ActorMap : IActorMap, ITick, INotifyCreated
	{
		public interface IActorVisitor
		{
			void Visit(Actor actor);
		}

		public interface IAircraftVisitor
		{
			void Visit(Actor actor, Aircraft aircraft);
		}

		sealed class InfluenceNode : ActorMapInfluenceNode { }

		const int MaxPooledInfluenceNodes = 16384;
		InfluenceNode freeInfluenceNodes;
		int freeInfluenceNodeCount;

		public ActorMapInfluenceNode[] RawGroundInfluence => influence != null && influence.Length > 0 ? influence[0].RawEntries : null;

		InfluenceNode RentInfluenceNode(Actor actor, SubCell subCell, ActorMapInfluenceNode next)
		{
			var node = freeInfluenceNodes;
			if (node != null)
			{
				freeInfluenceNodes = (InfluenceNode)node.Next;
				freeInfluenceNodeCount--;
			}
			else
				node = new InfluenceNode();

			node.Actor = actor;
			node.OccupiesSpace = actor?.OccupiesSpace;
			node.SubCell = subCell;
			node.Next = next;
			return node;
		}

		void ReturnInfluenceNode(InfluenceNode node)
		{
			node.Actor = null;
			node.OccupiesSpace = null;
			if (freeInfluenceNodeCount < MaxPooledInfluenceNodes)
			{
				node.Next = freeInfluenceNodes;
				freeInfluenceNodes = node;
				freeInfluenceNodeCount++;
			}
			else
				node.Next = null;
		}

		sealed class Bin
		{
			public readonly List<Actor> Actors = new();
			public readonly List<(Actor Actor, Aircraft Aircraft)> Aircraft = new();
			public readonly List<ProximityTrigger> ProximityTriggers = new();
			public ulong OwnerMask;
		}

		sealed class CellTrigger
		{
			public readonly CPos[] Footprint;
			public bool Dirty;

			readonly Action<Actor> onActorEntered;
			readonly Action<Actor> onActorExited;
			readonly HashSet<Actor> oldActors = new();
			readonly HashSet<Actor> currentActors = new();

			public CellTrigger(CPos[] footprint, Action<Actor> onActorEntered, Action<Actor> onActorExited)
			{
				Footprint = footprint;

				this.onActorEntered = onActorEntered;
				this.onActorExited = onActorExited;

				// Notify any actors that are initially inside the trigger zone
				Dirty = true;
			}

			public void Tick(ActorMap actorMap)
			{
				if (!Dirty)
					return;

				// PERF: Reuse collection to avoid allocations.
				oldActors.Clear();
				oldActors.UnionWith(currentActors);

				// PERF: nested loops over the struct enumerators instead of SelectMany/UnionWith
				// (LINQ chain allocated a delegate + enumerator per dirty trigger per tick).
				currentActors.Clear();
				foreach (var c in Footprint)
					foreach (var a in actorMap.GetActorsAt(c))
						currentActors.Add(a);

				if (onActorEntered != null)
					foreach (var a in currentActors)
						if (!oldActors.Contains(a))
							onActorEntered(a);

				if (onActorExited != null)
					foreach (var a in oldActors)
						if (!currentActors.Contains(a))
							onActorExited(a);

				Dirty = false;
			}
		}

		sealed class ProximityTrigger : IDisposable
		{
			public WPos TopLeft { get; private set; }
			public WPos BottomRight { get; private set; }

			public bool Dirty;

			readonly Action<Actor> onActorEntered;
			readonly Action<Actor> onActorExited;
			readonly HashSet<Actor> oldActors = new();
			readonly HashSet<Actor> currentActors = new();

			WPos position;
			WDist range;
			WDist vRange;

			public ProximityTrigger(WPos pos, WDist range, WDist vRange, Action<Actor> onActorEntered, Action<Actor> onActorExited)
			{
				this.onActorEntered = onActorEntered;
				this.onActorExited = onActorExited;

				Update(pos, range, vRange);
			}

			public void Update(WPos newPos, WDist newRange, WDist newVRange)
			{
				position = newPos;
				range = newRange;
				vRange = newVRange;

				var offset = new WVec(newRange, newRange, newVRange);

				TopLeft = newPos - offset;
				BottomRight = newPos + offset;

				Dirty = true;
			}

			public void Tick(ActorMap am)
			{
				if (!Dirty)
					return;

				// PERF: Reuse collection to avoid allocations.
				oldActors.Clear();
				oldActors.UnionWith(currentActors);

				var delta = new WVec(range, range, WDist.Zero);

				// PERF: manual filter loop instead of Where().UnionWith() - avoids LINQ
				// enumerator + closure allocation per dirty trigger per tick.
				currentActors.Clear();
				var boxMin = position - delta;
				var boxMax = position + delta;
				var rangeSquared = range.LengthSquared;
				var vRangeSquared = vRange.LengthSquared;
				var checkVertical = vRange.Length != 0;
				foreach (var a in am.ActorsInBox(boxMin, boxMax))
				{
					if ((a.CenterPosition - position).HorizontalLengthSquared >= rangeSquared)
						continue;

					if (checkVertical && a.World.Map.DistanceAboveTerrain(a.CenterPosition).LengthSquared > vRangeSquared)
						continue;

					currentActors.Add(a);
				}

				if (onActorEntered != null)
					foreach (var a in currentActors)
						if (!oldActors.Contains(a))
							onActorEntered(a);

				if (onActorExited != null)
					foreach (var a in oldActors)
						if (!currentActors.Contains(a))
							onActorExited(a);

				Dirty = false;
			}

			public void Dispose()
			{
				if (onActorExited != null)
					foreach (var a in currentActors)
						onActorExited(a);
			}
		}

		const ulong DisguisedOrOverflowBit = 1UL << 63;

		readonly ActorMapInfo info;
		readonly World world;
		readonly Map map;
		Dictionary<Player, ulong> playerBits;
		ulong pendingAddOwnerMask;
		readonly Dictionary<int, CellTrigger> cellTriggers = new();
		readonly Dictionary<CPos, List<CellTrigger>> cellTriggerInfluence = new();
		readonly Dictionary<int, ProximityTrigger> proximityTriggers = new();
		int nextTriggerId;

		CellLayer<InfluenceNode>[] influence;
		HashSet<MPos> occupiedGroundCells;
		readonly HashSet<Mobile> elevatedBridgeMobiles = new();
		internal HashSet<Mobile> ElevatedBridgeMobiles => elevatedBridgeMobiles;
		int elevatedBridgeActorCount;
		public bool HasElevatedBridgeActors => elevatedBridgeActorCount > 0;
		byte[] groundFootCellActive;
		byte[] groundFootNeighborCounts;
		bool groundFootCountsInitialized;

		internal void InvalidateGroundFootNeighbors(CPos oldCell, CPos newCell)
		{
			if (!groundFootCountsInitialized)
				return;

			UpdateGroundFootCell(oldCell);
			if (newCell != oldCell)
				UpdateGroundFootCell(newCell);
		}

		void UpdateGroundFootCell(CPos cell)
		{
			if (!groundFootCountsInitialized || cell.Layer != 0 || influence == null || map == null)
				return;

			var uv = cell.ToMPos(map);
			var layer0 = influence[0];
			if (!layer0.Contains(uv))
				return;

			var mapWidth = map.MapSize.X;
			var mapHeight = map.MapSize.Y;
			var idx = uv.V * mapWidth + uv.U;
			var nowActive = false;
			if (map.ContainsPlayableCell(cell))
			{
				for (ActorMapInfluenceNode node = layer0[uv]; node != null; node = node.Next)
				{
					if (node.Actor.OccupiesSpace is Mobile { ToCell: { Layer: 0 } } foot && foot.Ra2GroupDriveFootprint == cell)
					{
						nowActive = true;
						break;
					}
				}
			}

			var wasActive = groundFootCellActive[idx] != 0;
			if (nowActive == wasActive)
				return;

			groundFootCellActive[idx] = nowActive ? (byte)1 : (byte)0;
			var gridType = map.Grid.Type;
			if (nowActive)
			{
				foreach (var direction in CVec.Directions)
				{
					var nbUv = (cell + direction).ToMPos(gridType);
					if ((uint)nbUv.U < (uint)mapWidth && (uint)nbUv.V < (uint)mapHeight)
						groundFootNeighborCounts[nbUv.V * mapWidth + nbUv.U]++;
				}
			}
			else
			{
				foreach (var direction in CVec.Directions)
				{
					var nbUv = (cell + direction).ToMPos(gridType);
					if ((uint)nbUv.U < (uint)mapWidth && (uint)nbUv.V < (uint)mapHeight)
						groundFootNeighborCounts[nbUv.V * mapWidth + nbUv.U]--;
				}
			}
		}

		internal bool IsGroundCellEmpty(MPos uv) => influence[0][uv] == null;

		// Index 0 is kept null as layer 0 is used for the ground layer.
		public ICustomMovementLayer[] CustomMovementLayers = new ICustomMovementLayer[] { null };
		public event Action<CPos> CellUpdated;
		internal event Action<CPos> NonMovableCellUpdated;

		internal void ForEachNonMovableGroundCell(Action<CPos> visitor)
		{
			if (influence == null || influence.Length == 0 || influence[0] == null || map == null)
				return;

			var layer = influence[0];
			if (occupiedGroundCells != null)
			{
				foreach (var uv in occupiedGroundCells)
				{
					for (ActorMapInfluenceNode n = layer[uv]; n != null; n = n.Next)
					{
						if (n.Actor?.OccupiesSpace is not Mobile { IsImmovable: false, IsTraitDisabled: false, IsTraitPaused: false })
						{
							visitor(uv.ToCPos(map));
							break;
						}
					}
				}

				return;
			}

			for (var v = 0; v < layer.Size.Height; v++)
			{
				for (var u = 0; u < layer.Size.Width; u++)
				{
					var uv = new MPos(u, v);
					for (ActorMapInfluenceNode n = layer[uv]; n != null; n = n.Next)
					{
						if (n.Actor?.OccupiesSpace is not Mobile { IsImmovable: false, IsTraitDisabled: false, IsTraitPaused: false })
						{
							visitor(uv.ToCPos(map));
							break;
						}
					}
				}
			}
		}

		readonly Bin[] bins;
		readonly int rows, cols;

		// Position updates are done in one pass
		// to ensure consistency during a tick
		readonly HashSet<Actor> addActorPosition = new();
		readonly HashSet<Actor> removeActorPosition = new();
		readonly Predicate<Actor> actorShouldBeRemoved;
		readonly Predicate<(Actor Actor, Aircraft Aircraft)> aircraftShouldBeRemoved;
		readonly Dictionary<Actor, (Bin First, HashSet<Bin> Others)> actorPositionBins = new();
		readonly HashSet<Bin> binsWithRemovals = new();

		public WDist LargestActorRadius { get; }
		public WDist LargestBlockingActorRadius { get; }

		public ActorMap(World world, ActorMapInfo info)
		{
			this.world = world;
			this.info = info;
			map = world.Map;
			influence = new[] { new CellLayer<InfluenceNode>(world.Map) };

			cols = CellCoordToBinIndex(world.Map.MapSize.X) + 1;
			rows = CellCoordToBinIndex(world.Map.MapSize.Y) + 1;
			bins = new Bin[rows * cols];
			for (var row = 0; row < rows; row++)
				for (var col = 0; col < cols; col++)
					bins[row * cols + col] = new Bin();

			// PERF: Cache this delegate so it does not have to be allocated repeatedly.
			actorShouldBeRemoved = removeActorPosition.Contains;
			aircraftShouldBeRemoved = entry => removeActorPosition.Contains(entry.Actor);

			LargestActorRadius = map.Rules.Actors.SelectMany(a => a.Value.TraitInfos<HitShapeInfo>()).Max(h => h.Type.OuterRadius);
			var blockers = map.Rules.Actors.Where(a => a.Value.HasTraitInfo<IBlocksProjectilesInfo>());
			LargestBlockingActorRadius = blockers.Any() ? blockers.SelectMany(a => a.Value.TraitInfos<HitShapeInfo>()).Max(h => h.Type.OuterRadius) : WDist.Zero;
		}

		void INotifyCreated.Created(Actor self)
		{
			var customMovementLayers = self.TraitsImplementing<ICustomMovementLayer>().ToList();
			if (customMovementLayers.Count == 0)
				return;

			var length = customMovementLayers.Max(cml => cml.Index) + 1;
			Array.Resize(ref CustomMovementLayers, length);
			Array.Resize(ref influence, length);

			foreach (var cml in customMovementLayers)
			{
				CustomMovementLayers[cml.Index] = cml;
				influence[cml.Index] = new CellLayer<InfluenceNode>(self.World.Map);
			}
		}

		public ActorsAtEnumerable GetActorsAt(CPos a)
		{
			var uv = a.ToMPos(map);
			var layer = influence[a.Layer];
			if (!layer.Contains(uv))
				return default;

			return new ActorsAtEnumerable(layer[uv]);
		}

		public IEnumerable<Actor> GetActorsAt(CPos a, SubCell sub)
		{
			var uv = a.ToMPos(map);
			var layer = influence[a.Layer];
			if (!layer.Contains(uv))
				yield break;

			var always = sub == SubCell.FullCell || sub == SubCell.Any;
			for (ActorMapInfluenceNode i = layer[uv]; i != null; i = i.Next)
				if (i.SubCell == sub || i.SubCell == SubCell.FullCell || always)
					yield return i.Actor;
		}

		public bool HasFreeSubCell(CPos cell, bool checkTransient = true)
		{
			return FreeSubCell(cell, SubCell.Any, checkTransient) != SubCell.Invalid;
		}

		public SubCell FreeSubCell(CPos cell, SubCell preferredSubCell = SubCell.Any, bool checkTransient = true)
		{
			var uv = cell.ToMPos(map);
			var layer = influence[cell.Layer];
			if (!layer.Contains(uv))
				return preferredSubCell != SubCell.Any ? preferredSubCell : SubCell.First;

			var influenceNode = layer[uv];
			if (preferredSubCell != SubCell.Any && !AnyActorsAt(influenceNode, cell, preferredSubCell, checkTransient))
				return preferredSubCell;

			if (influenceNode == null)
				return map.Grid.DefaultSubCell;

			for (var i = (int)SubCell.First; i < map.Grid.SubCellOffsets.Length; i++)
				if (i != (int)preferredSubCell && !AnyActorsAt(influenceNode, cell, (SubCell)i, checkTransient))
					return (SubCell)i;

			return SubCell.Invalid;
		}

		public SubCell FreeSubCell(CPos cell, SubCell preferredSubCell, Func<Actor, bool> checkIfBlocker)
		{
			var uv = cell.ToMPos(map);
			var layer = influence[cell.Layer];
			if (!layer.Contains(uv))
				return preferredSubCell != SubCell.Any ? preferredSubCell : SubCell.First;

			var influenceNode = layer[uv];
			if (preferredSubCell != SubCell.Any && !AnyActorsAt(influenceNode, preferredSubCell, checkIfBlocker))
				return preferredSubCell;

			if (influenceNode == null)
				return map.Grid.DefaultSubCell;

			for (var i = (byte)SubCell.First; i < map.Grid.SubCellOffsets.Length; i++)
				if (i != (byte)preferredSubCell && !AnyActorsAt(influenceNode, (SubCell)i, checkIfBlocker))
					return (SubCell)i;

			return SubCell.Invalid;
		}

		// NOTE: always includes transients with influence
		public bool AnyActorsAt(CPos a)
		{
			var uv = a.ToMPos(map);
			var layer = influence[a.Layer];
			if (!layer.Contains(uv))
				return false;

			return layer[uv] != null;
		}

		// NOTE: pos required to be in map bounds
		static bool AnyActorsAt(ActorMapInfluenceNode influenceNode, CPos a, SubCell sub, bool checkTransient)
		{
			var always = sub == SubCell.FullCell || sub == SubCell.Any;
			for (var i = influenceNode; i != null; i = i.Next)
			{
				if (always || i.SubCell == sub || i.SubCell == SubCell.FullCell)
				{
					if (checkTransient)
						return true;

					// PERF: Avoid trait lookup
					if (i.Actor.OccupiesSpace is not IPositionable pos || !pos.IsLeavingCell(a, i.SubCell))
						return true;
				}
			}

			return false;
		}

		// NOTE: can not check aircraft
		public bool AnyActorsAt(CPos a, SubCell sub, bool checkTransient = true)
		{
			var uv = a.ToMPos(map);
			var layer = influence[a.Layer];
			if (!layer.Contains(uv))
				return false;

			return AnyActorsAt(layer[uv], a, sub, checkTransient);
		}

		// NOTE: can not check aircraft
		static bool AnyActorsAt(ActorMapInfluenceNode influenceNode, SubCell sub, Func<Actor, bool> withCondition)
		{
			var always = sub == SubCell.FullCell || sub == SubCell.Any;

			for (var i = influenceNode; i != null; i = i.Next)
				if ((always || i.SubCell == sub || i.SubCell == SubCell.FullCell) && withCondition(i.Actor))
					return true;

			return false;
		}

		// NOTE: can not check aircraft
		public bool AnyActorsAt(CPos a, SubCell sub, Func<Actor, bool> withCondition)
		{
			var uv = a.ToMPos(map);
			var layer = influence[a.Layer];
			if (!layer.Contains(uv))
				return false;

			return AnyActorsAt(layer[uv], sub, withCondition);
		}

		public IEnumerable<Actor> AllActors()
		{
			foreach (var layer in influence)
			{
				if (layer == null)
					continue;
				foreach (var node in layer)
					for (ActorMapInfluenceNode i = node; i != null; i = i.Next)
						yield return i.Actor;
			}
		}

		// A long synchronous path query can read all current ground footprints in one pass.
		internal HashSet<CPos> CollectGroundFootNeighbors()
		{
			if (occupiedGroundCells == null)
			{
				occupiedGroundCells = new HashSet<MPos>();
				foreach (var uv in map.AllCells.MapCoords)
					if (influence[0][uv] != null)
						occupiedGroundCells.Add(uv);
			}

			var neighbors = new HashSet<CPos>();
			foreach (var uv in occupiedGroundCells)
			{
				var cell = uv.ToCPos(map);
				if (!map.ContainsPlayableCell(cell))
					continue;

				for (ActorMapInfluenceNode node = influence[0][uv]; node != null; node = node.Next)
					if (node.Actor.OccupiesSpace is Mobile { ToCell: { Layer: 0 } } foot && foot.Ra2GroupDriveFootprint == cell)
					{
						foreach (var direction in CVec.Directions)
							neighbors.Add(cell + direction);
						break;
					}
			}

			return neighbors;
		}

		internal void GetGroundFootNeighborGrid(out byte[] stamps, out byte gen)
		{
			var mapWidth = map.MapSize.X;
			var mapHeight = map.MapSize.Y;
			var gridType = map.Grid.Type;
			if (!groundFootCountsInitialized || groundFootNeighborCounts == null || groundFootNeighborCounts.Length != mapWidth * mapHeight)
			{
				groundFootNeighborCounts = new byte[mapWidth * mapHeight];
				groundFootCellActive = new byte[mapWidth * mapHeight];
				if (occupiedGroundCells == null)
				{
					occupiedGroundCells = new HashSet<MPos>();
					foreach (var uv in map.AllCells.MapCoords)
						if (influence[0][uv] != null)
							occupiedGroundCells.Add(uv);
				}

				var layer0 = influence[0];
				foreach (var uv in occupiedGroundCells)
				{
					var cell = uv.ToCPos(map);
					if (!map.ContainsPlayableCell(cell))
						continue;

					for (ActorMapInfluenceNode node = layer0[uv]; node != null; node = node.Next)
					{
						if (node.OccupiesSpace is Mobile { ToCell: { Layer: 0 } } foot && foot.Ra2GroupDriveFootprint == cell)
						{
							groundFootCellActive[uv.V * mapWidth + uv.U] = 1;
							foreach (var direction in CVec.Directions)
							{
								var nbUv = (cell + direction).ToMPos(gridType);
								if ((uint)nbUv.U < (uint)mapWidth && (uint)nbUv.V < (uint)mapHeight)
									groundFootNeighborCounts[nbUv.V * mapWidth + nbUv.U]++;
							}

							break;
						}
					}
				}

				groundFootCountsInitialized = true;
			}

			// gen == 0 signals ref-counted non-zero mode (stamps[idx] != 0).
			stamps = groundFootNeighborCounts;
			gen = 0;
		}

		public void AddInfluence(Actor self, IOccupySpace ios)
		{
			if (ios is Mobile mobile)
			{
				var count = mobile.FillOccupiedCells(out var c0, out var c1, out var c2);
				AddInfluenceCell(self, ios, c0.Cell, c0.SubCell);
				if (count > 1)
					AddInfluenceCell(self, ios, c1.Cell, c1.SubCell);
				if (count > 2)
					AddInfluenceCell(self, ios, c2.Cell, c2.SubCell);
				return;
			}

			foreach (var c in ios.OccupiedCells())
				AddInfluenceCell(self, ios, c.Cell, c.SubCell);
		}

		void AddInfluenceCell(Actor self, IOccupySpace ios, CPos cell, SubCell subCell)
		{
			var uv = cell.ToMPos(map);
			var layer = influence[cell.Layer];
			if (!layer.Contains(uv))
				return;

			var first = layer[uv];
			layer[uv] = RentInfluenceNode(self, subCell, first);
			if (cell.Layer == 0)
			{
				if (first == null)
					occupiedGroundCells?.Add(uv);
				if (groundFootCountsInitialized)
					UpdateGroundFootCell(cell);
			}
			else if (cell.Layer == CustomMovementLayerType.ElevatedBridge)
			{
				elevatedBridgeActorCount++;
				if (ios is Mobile bridgeMobile)
					elevatedBridgeMobiles?.Add(bridgeMobile);
			}

			if (NonMovableCellUpdated != null &&
				(cell.Layer == 0 || cell.Layer == CustomMovementLayerType.ElevatedBridge) &&
				ios is not Mobile { IsImmovable: false, IsTraitDisabled: false, IsTraitPaused: false })
				NonMovableCellUpdated(cell);

			if (cellTriggerInfluence.Count > 0 && cellTriggerInfluence.TryGetValue(cell, out var triggers))
				foreach (var t in triggers)
					t.Dirty = true;

			CellUpdated?.Invoke(cell);
		}

		public void RemoveInfluence(Actor self, IOccupySpace ios)
		{
			if (ios is Mobile mobile)
			{
				var count = mobile.FillOccupiedCells(out var c0, out var c1, out var c2);
				RemoveInfluenceCell(self, ios, c0.Cell);
				if (count > 1)
					RemoveInfluenceCell(self, ios, c1.Cell);
				if (count > 2)
					RemoveInfluenceCell(self, ios, c2.Cell);
				return;
			}

			foreach (var c in ios.OccupiedCells())
				RemoveInfluenceCell(self, ios, c.Cell);
		}

		void RemoveInfluenceCell(Actor self, IOccupySpace ios, CPos cell)
		{
			var uv = cell.ToMPos(map);
			var layer = influence[cell.Layer];
			if (!layer.Contains(uv))
				return;

			var head = layer[uv];
			var removed = RemoveInfluenceFromList(ref head, self);
			layer[uv] = head;
			if (cell.Layer == 0)
			{
				if (head == null)
					occupiedGroundCells?.Remove(uv);
				if (groundFootCountsInitialized)
					UpdateGroundFootCell(cell);
			}
			else if (cell.Layer == CustomMovementLayerType.ElevatedBridge)
			{
				elevatedBridgeActorCount -= removed;
				if (ios is Mobile bridgeMobile)
					elevatedBridgeMobiles?.Remove(bridgeMobile);
			}

			if (NonMovableCellUpdated != null &&
				(cell.Layer == 0 || cell.Layer == CustomMovementLayerType.ElevatedBridge) &&
				ios is not Mobile { IsImmovable: false, IsTraitDisabled: false, IsTraitPaused: false })
				NonMovableCellUpdated(cell);

			if (cellTriggerInfluence.Count > 0 && cellTriggerInfluence.TryGetValue(cell, out var triggers))
				foreach (var t in triggers)
					t.Dirty = true;

			CellUpdated?.Invoke(cell);
		}

		int RemoveInfluenceFromList(ref InfluenceNode head, Actor toRemove)
		{
			var removed = 0;
			while (head != null && head.Actor == toRemove)
			{
				var next = (InfluenceNode)head.Next;
				ReturnInfluenceNode(head);
				head = next;
				removed++;
			}

			var prev = head;
			while (prev != null)
			{
				var curr = (InfluenceNode)prev.Next;
				if (curr != null && curr.Actor == toRemove)
				{
					prev.Next = curr.Next;
					ReturnInfluenceNode(curr);
					removed++;
				}
				else
					prev = curr;
			}

			return removed;
		}

		public void UpdateOccupiedCells(IOccupySpace ios)
		{
			var notifyNonMovable = NonMovableCellUpdated != null &&
				ios is not Mobile { IsImmovable: false, IsTraitDisabled: false, IsTraitPaused: false };
			if (CellUpdated == null && !notifyNonMovable)
				return;

			if (ios is Mobile mobile)
			{
				var count = mobile.FillOccupiedCells(out var c0, out var c1, out var c2);
				NotifyUpdatedCell(c0.Cell, notifyNonMovable);
				if (count > 1)
					NotifyUpdatedCell(c1.Cell, notifyNonMovable);
				if (count > 2)
					NotifyUpdatedCell(c2.Cell, notifyNonMovable);
				return;
			}

			foreach (var c in ios.OccupiedCells())
				NotifyUpdatedCell(c.Cell, notifyNonMovable);
		}

		void NotifyUpdatedCell(CPos cell, bool notifyNonMovable)
		{
			if (notifyNonMovable && (cell.Layer == 0 || cell.Layer == CustomMovementLayerType.ElevatedBridge))
				NonMovableCellUpdated(cell);
			CellUpdated?.Invoke(cell);
		}

		void ITick.Tick(Actor self)
		{
			// Position updates are done in one pass
			// to ensure consistency during a tick
			if (removeActorPosition.Count > 0)
			{
				foreach (var actor in removeActorPosition)
				{
					if (!actorPositionBins.Remove(actor, out var positions))
						continue;

					binsWithRemovals.Add(positions.First);
					if (positions.Others != null)
						binsWithRemovals.UnionWith(positions.Others);
				}

				foreach (var bin in binsWithRemovals)
				{
					var removed = bin.Actors.RemoveAll(actorShouldBeRemoved);
					if (bin.Aircraft.Count > 0)
						bin.Aircraft.RemoveAll(aircraftShouldBeRemoved);
					if (removed > 0)
					{
						ulong mask = 0;
						for (var i = 0; i < bin.Actors.Count; i++)
							mask |= OwnerBit(bin.Actors[i]);
						bin.OwnerMask = mask;

						foreach (var t in bin.ProximityTriggers)
							t.Dirty = true;
					}
				}

				binsWithRemovals.Clear();
				removeActorPosition.Clear();
			}

			foreach (var a in addActorPosition)
			{
				var pos = a.CenterPosition;
				var col = WorldCoordToBinIndex(pos.X).Clamp(0, cols - 1);
				var row = WorldCoordToBinIndex(pos.Y).Clamp(0, rows - 1);
				var bin = BinAt(row, col);

				bin.Actors.Add(a);
				if (a.OccupiesSpace is Aircraft aircraft)
					bin.Aircraft.Add((a, aircraft));
				bin.OwnerMask |= OwnerBit(a);
				TrackPositionBin(a, bin);
				foreach (var t in bin.ProximityTriggers)
					t.Dirty = true;
			}

			addActorPosition.Clear();
			pendingAddOwnerMask = 0;

			foreach (var t in cellTriggers)
				t.Value.Tick(this);

			foreach (var t in proximityTriggers)
				t.Value.Tick(this);
		}

		void TrackPositionBin(Actor actor, Bin bin)
		{
			if (actorPositionBins.TryAdd(actor, (bin, null)))
				return;

			// Unpaired adds can leave entries in multiple bins until a removal is processed.
			var positions = actorPositionBins[actor];
			if (positions.First == bin)
				return;

			if (positions.Others == null)
			{
				positions.Others = new HashSet<Bin>();
				actorPositionBins[actor] = positions;
			}

			positions.Others.Add(bin);
		}

		public int AddCellTrigger(CPos[] cells, Action<Actor> onEntry, Action<Actor> onExit)
		{
			var id = nextTriggerId++;
			var t = new CellTrigger(cells, onEntry, onExit);
			cellTriggers.Add(id, t);

			var layer = influence[0];
			foreach (var c in cells)
			{
				if (!layer.Contains(c))
					continue;

				if (!cellTriggerInfluence.ContainsKey(c))
					cellTriggerInfluence.Add(c, new List<CellTrigger>());

				cellTriggerInfluence[c].Add(t);
			}

			return id;
		}

		public IEnumerable<CPos> TriggerPositions()
		{
			return cellTriggerInfluence.Keys;
		}

		public void RemoveCellTrigger(int id)
		{
			if (!cellTriggers.TryGetValue(id, out var trigger))
				return;

			foreach (var c in trigger.Footprint)
			{
				if (!cellTriggerInfluence.ContainsKey(c))
					continue;

				cellTriggerInfluence[c].RemoveAll(t => t == trigger);
			}
		}

		public int AddProximityTrigger(WPos pos, WDist range, WDist vRange, Action<Actor> onEntry, Action<Actor> onExit)
		{
			var id = nextTriggerId++;
			var t = new ProximityTrigger(pos, range, vRange, onEntry, onExit);
			proximityTriggers.Add(id, t);

			foreach (var bin in BinsInBox(t.TopLeft, t.BottomRight))
				bin.ProximityTriggers.Add(t);

			return id;
		}

		public void RemoveProximityTrigger(int id)
		{
			if (!proximityTriggers.TryGetValue(id, out var t))
				return;

			foreach (var bin in BinsInBox(t.TopLeft, t.BottomRight))
				bin.ProximityTriggers.Remove(t);

			t.Dispose();
		}

		public void UpdateProximityTrigger(int id, WPos newPos, WDist newRange, WDist newVRange)
		{
			if (!proximityTriggers.TryGetValue(id, out var t))
				return;

			foreach (var bin in BinsInBox(t.TopLeft, t.BottomRight))
				bin.ProximityTriggers.Remove(t);

			t.Update(newPos, newRange, newVRange);

			foreach (var bin in BinsInBox(t.TopLeft, t.BottomRight))
				bin.ProximityTriggers.Add(t);
		}

		public void AddPosition(Actor a, IOccupySpace ios)
		{
			addActorPosition.Add(a);
			pendingAddOwnerMask |= OwnerBit(a);
		}

		public void RemovePosition(Actor a, IOccupySpace ios)
		{
			removeActorPosition.Add(a);
		}

		public void UpdatePosition(Actor a, IOccupySpace ios)
		{
			if (bins != null && !removeActorPosition.Contains(a) && !addActorPosition.Contains(a) &&
				actorPositionBins.TryGetValue(a, out var positions) && positions.Others == null)
			{
				var pos = a.CenterPosition;
				var col = WorldCoordToBinIndex(pos.X).Clamp(0, cols - 1);
				var row = WorldCoordToBinIndex(pos.Y).Clamp(0, rows - 1);
				var bin = BinAt(row, col);
				if (bin == positions.First)
				{
					if (bin.ProximityTriggers.Count > 0)
						foreach (var t in bin.ProximityTriggers)
							t.Dirty = true;

					return;
				}
			}

			RemovePosition(a, ios);
			AddPosition(a, ios);
		}

		int CellCoordToBinIndex(int cell)
		{
			return cell / info.BinSize;
		}

		int WorldCoordToBinIndex(int world)
		{
			return CellCoordToBinIndex(world / 1024);
		}

		Rectangle BinRectangleCoveringWorldArea(int worldLeft, int worldTop, int worldRight, int worldBottom)
		{
			var minCol = WorldCoordToBinIndex(worldLeft).Clamp(0, cols - 1);
			var minRow = WorldCoordToBinIndex(worldTop).Clamp(0, rows - 1);
			var maxCol = WorldCoordToBinIndex(worldRight).Clamp(0, cols - 1);
			var maxRow = WorldCoordToBinIndex(worldBottom).Clamp(0, rows - 1);
			return Rectangle.FromLTRB(minCol, minRow, maxCol, maxRow);
		}

		Bin BinAt(int binRow, int binCol)
		{
			return bins[binRow * cols + binCol];
		}

		IEnumerable<Bin> BinsInBox(WPos a, WPos b)
		{
			var left = Math.Min(a.X, b.X);
			var top = Math.Min(a.Y, b.Y);
			var right = Math.Max(a.X, b.X);
			var bottom = Math.Max(a.Y, b.Y);
			var region = BinRectangleCoveringWorldArea(left, top, right, bottom);
			var minCol = region.Left;
			var minRow = region.Top;
			var maxCol = region.Right;
			var maxRow = region.Bottom;
			for (var row = minRow; row <= maxRow; row++)
				for (var col = minCol; col <= maxCol; col++)
					yield return BinAt(row, col);
		}

		void EnsurePlayerBits()
		{
			if (playerBits != null || world == null || world.Players == null || world.Players.Length == 0)
				return;

			var players = world.Players;
			playerBits = new Dictionary<Player, ulong>(players.Length);
			for (var i = 0; i < players.Length; i++)
				playerBits[players[i]] = i < 63 ? (1UL << i) : DisguisedOrOverflowBit;
		}

		ulong OwnerBit(Actor a)
		{
			if (a.EffectiveOwner != null)
				return DisguisedOrOverflowBit;

			var owner = a.Owner;
			if (owner == null)
				return DisguisedOrOverflowBit;

			EnsurePlayerBits();
			return playerBits != null && playerBits.TryGetValue(owner, out var bit) ? bit : DisguisedOrOverflowBit;
		}

		public ulong EnemyOwnerMask(Player viewer)
		{
			if (viewer == null || world == null || world.Players == null || world.Players.Length == 0)
				return ulong.MaxValue;

			EnsurePlayerBits();
			var mask = DisguisedOrOverflowBit;
			var players = world.Players;
			for (var i = 0; i < players.Length; i++)
			{
				var p = players[i];
				if (viewer.RelationshipWith(p) == PlayerRelationship.Enemy)
					mask |= i < 63 ? (1UL << i) : DisguisedOrOverflowBit;
			}

			return mask;
		}

		public ulong NonAlliedOwnerMask(Player viewer)
		{
			if (viewer == null || world == null || world.Players == null || world.Players.Length == 0)
				return ulong.MaxValue;

			EnsurePlayerBits();
			var mask = DisguisedOrOverflowBit;
			var players = world.Players;
			for (var i = 0; i < players.Length; i++)
			{
				var p = players[i];
				if (!p.IsAlliedWith(viewer))
					mask |= i < 63 ? (1UL << i) : DisguisedOrOverflowBit;
			}

			return mask;
		}

		public bool HasAnyNonAlliedInCellRange(CPos center, int cellRadius, Player viewer)
		{
			if (bins == null || world == null || world.Players == null || world.Players.Length == 0 || actorPositionBins.Count == 0)
				return true;

			var mask = NonAlliedOwnerMask(viewer);
			if ((pendingAddOwnerMask & mask) != 0)
				return true;

			var centerPos = map.CenterOfCell(center);
			var pad = (cellRadius + 8) * 1448;
			return HasAnyActorInBox(
				new WPos(centerPos.X - pad, centerPos.Y - pad, 0),
				new WPos(centerPos.X + pad, centerPos.Y + pad, 0),
				mask);
		}

		public bool HasAnyActorInBox(WPos a, WPos b, ulong ownerMask)
		{
			if (bins == null || (pendingAddOwnerMask & ownerMask) != 0)
				return true;

			var left = Math.Min(a.X, b.X);
			var top = Math.Min(a.Y, b.Y);
			var right = Math.Max(a.X, b.X);
			var bottom = Math.Max(a.Y, b.Y);
			var region = BinRectangleCoveringWorldArea(left, top, right, bottom);
			for (var row = region.Top; row <= region.Bottom; row++)
				for (var col = region.Left; col <= region.Right; col++)
					if ((BinAt(row, col).OwnerMask & ownerMask) != 0)
						return true;

			return false;
		}

		public void VisitActorsInBox<TVisitor>(WPos a, WPos b, ulong ownerMask, ref TVisitor visitor)
			where TVisitor : struct, IActorVisitor
		{
			if (bins == null)
				return;

			var left = Math.Min(a.X, b.X);
			var top = Math.Min(a.Y, b.Y);
			var right = Math.Max(a.X, b.X);
			var bottom = Math.Max(a.Y, b.Y);
			var region = BinRectangleCoveringWorldArea(left, top, right, bottom);
			var minCol = region.Left;
			var minRow = region.Top;
			var maxCol = region.Right;
			var maxRow = region.Bottom;
			for (var row = minRow; row <= maxRow; row++)
			{
				for (var col = minCol; col <= maxCol; col++)
				{
					var bin = BinAt(row, col);
					if ((bin.OwnerMask & ownerMask) == 0)
						continue;

					var actors = bin.Actors;
					var count = actors.Count;
					for (var i = 0; i < count; i++)
					{
						var actor = actors[i];
						if (actor.IsInWorld)
						{
							var c = actor.CenterPosition;
							if (left <= c.X && c.X <= right && top <= c.Y && c.Y <= bottom)
								visitor.Visit(actor);
						}
					}
				}
			}
		}

		public void VisitActorsInCircle<TVisitor>(WPos origin, WDist radius, ref TVisitor visitor)
			where TVisitor : struct, IActorVisitor
		{
			if (bins == null)
				return;

			var r = radius.Length;
			var left = origin.X - r;
			var top = origin.Y - r;
			var right = origin.X + r;
			var bottom = origin.Y + r;
			var rangeSq = radius.LengthSquared;
			var region = BinRectangleCoveringWorldArea(left, top, right, bottom);
			var minCol = region.Left;
			var minRow = region.Top;
			var maxCol = region.Right;
			var maxRow = region.Bottom;
			for (var row = minRow; row <= maxRow; row++)
			{
				for (var col = minCol; col <= maxCol; col++)
				{
					var actors = BinAt(row, col).Actors;
					var count = actors.Count;
					for (var i = 0; i < count; i++)
					{
						var actor = actors[i];
						if (actor.IsInWorld)
						{
							var c = actor.CenterPosition;
							if (left <= c.X && c.X <= right && top <= c.Y && c.Y <= bottom
								&& (c - origin).HorizontalLengthSquared <= rangeSq)
								visitor.Visit(actor);
						}
					}
				}
			}
		}

		public void VisitAircraftInCircle<TVisitor>(WPos origin, WDist radius, ref TVisitor visitor)
			where TVisitor : struct, IAircraftVisitor
		{
			VisitAircraftInCircle(origin, radius, radius, ref visitor);
		}

		public void VisitAircraftInCircle<TVisitor>(WPos origin, WDist binRadius, WDist filterRadius, ref TVisitor visitor)
			where TVisitor : struct, IAircraftVisitor
		{
			if (bins == null)
				return;

			var binR = binRadius.Length;
			var region = BinRectangleCoveringWorldArea(origin.X - binR, origin.Y - binR, origin.X + binR, origin.Y + binR);
			var filterR = filterRadius.Length;
			var left = origin.X - filterR;
			var top = origin.Y - filterR;
			var right = origin.X + filterR;
			var bottom = origin.Y + filterR;
			var rangeSq = filterRadius.LengthSquared;
			var minCol = region.Left;
			var minRow = region.Top;
			var maxCol = region.Right;
			var maxRow = region.Bottom;
			for (var row = minRow; row <= maxRow; row++)
			{
				for (var col = minCol; col <= maxCol; col++)
				{
					var aircraft = BinAt(row, col).Aircraft;
					var count = aircraft.Count;
					for (var i = 0; i < count; i++)
					{
						var entry = aircraft[i];
						var actor = entry.Actor;
						if (actor.IsInWorld)
						{
							var c = entry.Aircraft.CenterPosition;
							if (left <= c.X && c.X <= right && top <= c.Y && c.Y <= bottom
								&& (c - origin).HorizontalLengthSquared <= rangeSq)
								visitor.Visit(actor, entry.Aircraft);
						}
					}
				}
			}
		}

		public IEnumerable<Actor> ActorsInBox(WPos a, WPos b, ulong ownerMask)
		{
			if (bins == null)
				yield break;

			var left = Math.Min(a.X, b.X);
			var top = Math.Min(a.Y, b.Y);
			var right = Math.Max(a.X, b.X);
			var bottom = Math.Max(a.Y, b.Y);
			var region = BinRectangleCoveringWorldArea(left, top, right, bottom);
			var minCol = region.Left;
			var minRow = region.Top;
			var maxCol = region.Right;
			var maxRow = region.Bottom;
			for (var row = minRow; row <= maxRow; row++)
			{
				for (var col = minCol; col <= maxCol; col++)
				{
					var bin = BinAt(row, col);
					if ((bin.OwnerMask & ownerMask) == 0)
						continue;

					var actors = bin.Actors;
					for (var i = 0; i < actors.Count; i++)
					{
						var actor = actors[i];
						if (actor.IsInWorld)
						{
							var c = actor.CenterPosition;
							if (left <= c.X && c.X <= right && top <= c.Y && c.Y <= bottom)
								yield return actor;
						}
					}
				}
			}
		}

		public IEnumerable<Actor> ActorsInBox(WPos a, WPos b)
		{
			// PERF: Inline BinsInBox here to avoid allocations as this method is called often.
			var left = Math.Min(a.X, b.X);
			var top = Math.Min(a.Y, b.Y);
			var right = Math.Max(a.X, b.X);
			var bottom = Math.Max(a.Y, b.Y);
			var region = BinRectangleCoveringWorldArea(left, top, right, bottom);
			var minCol = region.Left;
			var minRow = region.Top;
			var maxCol = region.Right;
			var maxRow = region.Bottom;
			for (var row = minRow; row <= maxRow; row++)
			{
				for (var col = minCol; col <= maxCol; col++)
				{
					foreach (var actor in BinAt(row, col).Actors)
					{
						if (actor.IsInWorld)
						{
							var c = actor.CenterPosition;
							if (left <= c.X && c.X <= right && top <= c.Y && c.Y <= bottom)
								yield return actor;
						}
					}
				}
			}
		}
	}

	public static class ActorMapWorldExts
	{
		/// <summary>
		/// Returns an array of custom movement layers.
		/// The <see cref="ICustomMovementLayer.Index"/> of a layer is used to index into this array.
		/// This array may contain null entries for layers which are not present in the world.
		/// This array is guaranteed to have a length of at least one. Index 0 is always null.
		/// Index 0 is kept null as layer 0 is used for the ground layer, consumers can combine
		/// the ground layer and custom layers into a single array for easy indexing.
		/// </summary>
		public static ICustomMovementLayer[] GetCustomMovementLayers(this World world)
		{
			return ((ActorMap)world.ActorMap).CustomMovementLayers;
		}
	}
}
