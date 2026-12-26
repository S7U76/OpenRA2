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
using OpenRA.Traits;

namespace OpenRA.Mods.Common.Traits
{
	public abstract class AffectsShroudInfo : ConditionalTraitInfo
	{
		public readonly WDist MinRange = WDist.Zero;

		public readonly WDist Range = WDist.Zero;

		[Desc("If >= 0, prevent cells that are this much higher than the actor from being revealed.")]
		public readonly int MaxHeightDelta = -1;

		[Desc("If > 0, force visibility to be recalculated if the unit moves within a cell by more than this distance.")]
		public readonly WDist MoveRecalculationThreshold = new(256);

		[Desc("Possible values are CenterPosition (measure range from the center) and ",
			"Footprint (measure range from the footprint)")]
		public readonly VisibilityType Type = VisibilityType.Footprint;
	}

	public abstract class AffectsShroud : ConditionalTrait<AffectsShroudInfo>, ISync, INotifyAddedToWorld,
		INotifyRemovedFromWorld, INotifyMoving, INotifyCenterPositionChanged, INotifyOwnerChanged, IActiveTick
	{
		// RA2 1.006 MapClass::Sight_From: MaxSight = 10 cells, RevealByHeight = cellLevel <= unitLevel + 3 (< unitLevel + 4).
		public const int Ra2MaxSightCells = 10;
		public const int Ra2RevealByHeightMaxDelta = 4;

		static readonly PPos[] NoCells = Array.Empty<PPos>();

		readonly HashSet<PPos> footprint;

		[Sync]
		CPos cachedLocation;

		[Sync]
		WDist cachedRange;

		[Sync]
		protected bool CachedTraitDisabled { get; private set; }

		bool useRa2Shroud;
		int cachedUnitLevel = int.MinValue;
		WPos cachedPos;
		Player cachedOwner;
		CPos cachedFootCell0;
		CPos cachedFootCell1;
		int cachedFootCount = -1;
		int[] reusableRa2Indices;

		protected virtual bool IsRa2SightSource => false;
		protected virtual bool SupportsPrevalidatedIndices => false;
		protected virtual bool AffectsPlayer(Actor self, Player player) => true;

		bool TryRecordFootprint(Actor self, out bool unchanged)
		{
			if (self.OccupiesSpace == null)
			{
				cachedFootCount = -1;
				unchanged = false;
				return false;
			}

			var ownerSame = cachedOwner == self.Owner;
			cachedOwner = self.Owner;
			var occupied = self.OccupiesSpace.OccupiedCells();
			if (occupied.Length == 1)
			{
				var c0 = occupied[0].Cell;
				unchanged = ownerSame && cachedFootCount == 1 && cachedFootCell0 == c0;
				cachedFootCount = 1;
				cachedFootCell0 = c0;
				return true;
			}

			if (occupied.Length == 2)
			{
				var c0 = occupied[0].Cell;
				var c1 = occupied[1].Cell;
				unchanged = ownerSame && cachedFootCount == 2 && cachedFootCell0 == c0 && cachedFootCell1 == c1;
				cachedFootCount = 2;
				cachedFootCell0 = c0;
				cachedFootCell1 = c1;
				return true;
			}

			cachedFootCount = -1;
			unchanged = false;
			return false;
		}

		protected abstract void AddCellsToPlayerShroud(Actor self, Player player, PPos[] uv);
		protected virtual void AddCellsToPlayerShroud(Actor self, Player player, PPos[] uv, int count)
		{
			AddCellsToPlayerShroud(self, player, count == uv.Length ? uv : uv[..count]);
		}

		protected virtual void AddPrevalidatedIndicesToPlayerShroud(Actor self, Player player, int[] indices, int count) { }

		protected abstract void RemoveCellsFromPlayerShroud(Actor self, Player player);
		protected virtual void TouchPlayerShroud(Actor self, Player player) { }

		protected AffectsShroud(AffectsShroudInfo info)
			: base(info)
		{
			if (Info.Type == VisibilityType.Footprint)
				footprint = new HashSet<PPos>();
		}

		protected override void Created(Actor self)
		{
			base.Created(self);
			useRa2Shroud = self.World.Map.Rules.Actors[SystemActors.Player]
				.TraitInfoOrDefault<ShroudInfo>()?.Ra2ShroudBehavior == true;
		}

		int FillRa2PrevalidatedIndices(Actor self)
		{
			var map = self.World.Map;
			var minRange = Info.MinRange;
			var maxRange = Range;
			if (maxRange <= minRange)
				return 0;

			var posRa2 = self.CenterPosition;
			if (Info.Type == VisibilityType.GroundPosition)
				posRa2 -= new WVec(WDist.Zero, WDist.Zero, map.DistanceAboveTerrain(posRa2));

			var radiusCells = Math.Max(1, maxRange.Length / 1024);
			if (IsRa2SightSource && radiusCells > Ra2MaxSightCells)
				radiusCells = Ra2MaxSightCells;

			var maxHeightDelta = IsRa2SightSource
				? (Info.MaxHeightDelta >= 0 ? Info.MaxHeightDelta : Ra2RevealByHeightMaxDelta)
				: Info.MaxHeightDelta;

			return Shroud.FillRa2ProjectedCellIndices(map, posRa2, radiusCells, maxHeightDelta, ref reusableRa2Indices);
		}

		PPos[] ProjectedCells(Actor self)
		{
			var map = self.World.Map;
			var minRange = Info.MinRange;
			var maxRange = Range;
			if (maxRange <= minRange)
				return NoCells;

			if (useRa2Shroud && minRange == WDist.Zero)
			{
				var posRa2 = self.CenterPosition;
				if (Info.Type == VisibilityType.GroundPosition)
					posRa2 -= new WVec(WDist.Zero, WDist.Zero, map.DistanceAboveTerrain(posRa2));

				var radiusCells = Math.Max(1, maxRange.Length / 1024);
				if (IsRa2SightSource && radiusCells > Ra2MaxSightCells)
					radiusCells = Ra2MaxSightCells;

				var maxHeightDelta = IsRa2SightSource
					? (Info.MaxHeightDelta >= 0 ? Info.MaxHeightDelta : Ra2RevealByHeightMaxDelta)
					: Info.MaxHeightDelta;

				return Shroud.Ra2ProjectedCellsInRange(map, posRa2, radiusCells, maxHeightDelta);
			}

			if (Info.Type == VisibilityType.Footprint)
			{
				// PERF: Reuse collection and avoid LINQ/iterator allocations.
				foreach (var kv in self.OccupiesSpace.OccupiedCells())
					Shroud.AddProjectedCellsInRange(footprint, map, map.CenterOfCell(kv.Cell), minRange, maxRange, Info.MaxHeightDelta);
				var cells = footprint.ToArray();
				footprint.Clear();
				return cells;
			}

			var pos = self.CenterPosition;
			if (Info.Type == VisibilityType.GroundPosition)
				pos -= new WVec(WDist.Zero, WDist.Zero, self.World.Map.DistanceAboveTerrain(pos));

			return Shroud.ProjectedCellsInRange(map, pos, minRange, maxRange, Info.MaxHeightDelta)
				.ToArray();
		}

		static int HeightLevel(Map map, WPos pos)
		{
			var heightStep = map.Grid.Type == MapGridType.RectangularIsometric ? 724 : 512;
			return pos.Z / heightStep;
		}

		void INotifyCenterPositionChanged.CenterPositionChanged(Actor self, byte oldLayer, byte newLayer)
		{
			if (!self.IsInWorld)
				return;

			var centerPosition = self.CenterPosition;
			var projectedPos = centerPosition - new WVec(0, centerPosition.Z, centerPosition.Z);
			var projectedLocation = self.World.Map.CellContaining(projectedPos);
			var pos = self.CenterPosition;
			var unitLevel = useRa2Shroud ? HeightLevel(self.World.Map, pos) : 0;

			if (useRa2Shroud && Info.MinRange == WDist.Zero)
			{
				if (cachedLocation == projectedLocation)
				{
					if (cachedUnitLevel == unitLevel)
						return;

					var maxHeightDelta = IsRa2SightSource
						? (Info.MaxHeightDelta >= 0 ? Info.MaxHeightDelta : Ra2RevealByHeightMaxDelta)
						: Info.MaxHeightDelta;
					if (maxHeightDelta < 0 || self.World.Map.MaxProjectedHeight < Math.Min(cachedUnitLevel, unitLevel) + maxHeightDelta)
					{
						cachedUnitLevel = unitLevel;
						cachedPos = pos;
						return;
					}
				}

				cachedLocation = projectedLocation;
				cachedUnitLevel = unitLevel;
				cachedPos = pos;
				UpdateShroudCells(self);
				return;
			}

			var dirty = Info.MoveRecalculationThreshold.Length > 0 && (pos - cachedPos).LengthSquared > Info.MoveRecalculationThreshold.LengthSquared;
			if (!dirty && cachedLocation == projectedLocation)
				return;

			cachedLocation = projectedLocation;
			cachedPos = pos;

			if (Info.Type == VisibilityType.Footprint && TryRecordFootprint(self, out var unchanged) && unchanged)
			{
				TouchShroudCells(self);
				return;
			}

			UpdateShroudCells(self);
		}

		protected virtual bool HasDynamicRange => true;

		void RefreshRangeOrDisabled(Actor self)
		{
			if (!self.IsInWorld)
				return;

			var traitDisabled = IsTraitDisabled;
			var disabledChanged = traitDisabled != CachedTraitDisabled;
			if (disabledChanged)
				CachedTraitDisabled = traitDisabled;

			var range = Range;
			if (!disabledChanged && cachedRange == range)
				return;

			cachedRange = range;
			cachedFootCount = -1;
			if (Info.Type == VisibilityType.Footprint)
				TryRecordFootprint(self, out _);

			UpdateShroudCells(self);
		}

		protected override void TraitEnabled(Actor self)
		{
			RefreshRangeOrDisabled(self);
		}

		protected override void TraitDisabled(Actor self)
		{
			RefreshRangeOrDisabled(self);
		}

		void IActiveTick.ActiveTick(Actor self)
		{
			RefreshRangeOrDisabled(self);
		}

		void TouchShroudCells(Actor self)
		{
			foreach (var p in self.World.Players)
				TouchPlayerShroud(self, p);
		}

		void UpdateShroudCells(Actor self)
		{
			var players = self.World.Players;
			if (useRa2Shroud && Info.MinRange == WDist.Zero && SupportsPrevalidatedIndices)
			{
				for (var i = 0; i < players.Length; i++)
					RemoveCellsFromPlayerShroud(self, players[i]);

				var count = FillRa2PrevalidatedIndices(self);
				var indices = reusableRa2Indices ?? Array.Empty<int>();
				for (var i = 0; i < players.Length; i++)
				{
					var p = players[i];
					if (AffectsPlayer(self, p))
						AddPrevalidatedIndicesToPlayerShroud(self, p, indices, count);
				}

				return;
			}

			var cells = ProjectedCells(self);
			for (var i = 0; i < players.Length; i++)
			{
				var p = players[i];
				RemoveCellsFromPlayerShroud(self, p);
				if (AffectsPlayer(self, p))
					AddCellsToPlayerShroud(self, p, cells, cells.Length);
			}
		}

		void INotifyAddedToWorld.AddedToWorld(Actor self)
		{
			var centerPosition = self.CenterPosition;
			var projectedPos = centerPosition - new WVec(0, centerPosition.Z, centerPosition.Z);
			cachedLocation = self.World.Map.CellContaining(projectedPos);
			cachedUnitLevel = useRa2Shroud ? HeightLevel(self.World.Map, centerPosition) : 0;
			cachedPos = centerPosition;
			CachedTraitDisabled = IsTraitDisabled;
			cachedRange = Range;
			cachedFootCount = -1;
			if (!useRa2Shroud && Info.Type == VisibilityType.Footprint)
				TryRecordFootprint(self, out _);

			var players = self.World.Players;
			if (useRa2Shroud && Info.MinRange == WDist.Zero && SupportsPrevalidatedIndices)
			{
				var count = FillRa2PrevalidatedIndices(self);
				var indices = reusableRa2Indices ?? Array.Empty<int>();
				for (var i = 0; i < players.Length; i++)
				{
					var p = players[i];
					if (AffectsPlayer(self, p))
						AddPrevalidatedIndicesToPlayerShroud(self, p, indices, count);
				}
			}
			else
			{
				var cells = ProjectedCells(self);
				for (var i = 0; i < players.Length; i++)
				{
					var p = players[i];
					if (AffectsPlayer(self, p))
						AddCellsToPlayerShroud(self, p, cells, cells.Length);
				}
			}

			if (HasDynamicRange)
				self.World.AddActiveTick(self, this);
		}

		void INotifyRemovedFromWorld.RemovedFromWorld(Actor self)
		{
			if (HasDynamicRange)
				self.World.RemoveActiveTick(this);

			cachedFootCount = -1;
			foreach (var p in self.World.Players)
				RemoveCellsFromPlayerShroud(self, p);
		}

		void INotifyOwnerChanged.OnOwnerChanged(Actor self, Player oldOwner, Player newOwner)
		{
			if (!self.IsInWorld)
				return;

			cachedFootCount = -1;
			UpdateShroudCells(self);
		}

		public virtual WDist Range => CachedTraitDisabled ? WDist.Zero : Info.Range;

		void INotifyMoving.MovementTypeChanged(Actor self, MovementType type)
		{
			// Recalculate the visibility at our final stop position
			if (type == MovementType.None && self.IsInWorld)
			{
				var centerPosition = self.CenterPosition;
				var projectedPos = centerPosition - new WVec(0, centerPosition.Z, centerPosition.Z);
				var projectedLocation = self.World.Map.CellContaining(projectedPos);
				var pos = self.CenterPosition;

				cachedLocation = projectedLocation;
				cachedUnitLevel = useRa2Shroud ? HeightLevel(self.World.Map, pos) : 0;
				cachedPos = pos;

				if (!useRa2Shroud && Info.Type == VisibilityType.Footprint && TryRecordFootprint(self, out var unchanged) && unchanged)
				{
					TouchShroudCells(self);
					return;
				}

				UpdateShroudCells(self);
			}
		}
	}
}
