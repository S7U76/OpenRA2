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
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Lightweight airborne actor body for RA2 1.006 MissileSpawn rockets (e.g. Dreadnought DMISL, HP=50, Armor=Rocket) " +
		"so AA units (Aegis, Patriot, IFV, Flak) can target and intercept them mid-flight.")]
	public sealed class Ra2InterceptableMissileInfo : TraitInfo, IPositionableInfo, IFacingInfo
	{
		public WAngle GetInitialFacing() => WAngle.Zero;

		public IReadOnlyDictionary<CPos, SubCell> OccupiedCells(ActorInfo info, CPos location, SubCell subCell = SubCell.Any)
			=> new Dictionary<CPos, SubCell>();

		public bool SharesCell => false;

		public bool CanEnterCell(World world, Actor self, CPos cell, SubCell subCell = SubCell.FullCell, Actor ignoreActor = null, BlockedByActor check = BlockedByActor.All)
			=> true;

		public override object Create(ActorInitializer init) => new Ra2InterceptableMissile(init);
	}

	public sealed class Ra2InterceptableMissile : IPositionable, IFacing, IOccupySpace, INotifyAddedToWorld, INotifyRemovedFromWorld, ISync
	{
		readonly Actor self;

		[Sync]
		public WPos CenterPosition { get; private set; }

		[Sync]
		public WAngle Facing { get; set; }

		[Sync]
		public WAngle Pitch { get; private set; }

		public WAngle TurnSpeed => WAngle.Zero;
		public WRot Orientation => new(WAngle.Zero, Pitch, Facing);
		public WPos VisualPosition => CenterPosition;
		public CPos TopLeft => self.World.Map.CellContaining(CenterPosition);

		public Ra2InterceptableMissile(ActorInitializer init)
		{
			self = init.Self;

			var centerPos = init.GetOrDefault<CenterPositionInit>();
			if (centerPos != null)
				CenterPosition = centerPos.Value;

			var facingInit = init.GetOrDefault<FacingInit>();
			if (facingInit != null)
				Facing = facingInit.Value;
		}

		public void UpdateFlightState(WPos position, WAngle yaw, WAngle pitch)
		{
			CenterPosition = position;
			Facing = yaw;
			Pitch = pitch;

			if (self.IsInWorld)
				self.World.UpdateMaps(self, this);
		}

		public (CPos Cell, SubCell SubCell)[] OccupiedCells() => Array.Empty<(CPos, SubCell)>();

		public bool IsLeavingCell(CPos location, SubCell subCell = SubCell.Any) => false;
		public SubCell GetValidSubCell(SubCell preferred = SubCell.Any) => SubCell.FullCell;
		public SubCell GetAvailableSubCell(CPos location, SubCell preferredSubCell = SubCell.Any, Actor ignoreActor = null, BlockedByActor check = BlockedByActor.All) => SubCell.FullCell;
		public bool CanExistInCell(CPos location) => true;
		public bool CanEnterCell(CPos location, Actor ignoreActor = null, BlockedByActor check = BlockedByActor.All) => true;

		public void SetPosition(Actor self, CPos cell, SubCell subCell = SubCell.Any)
		{
			SetCenterPosition(self, self.World.Map.CenterOfCell(cell) + new WVec(0, 0, CenterPosition.Z));
		}

		public void SetPosition(Actor self, WPos pos) => SetCenterPosition(self, pos);

		public void SetCenterPosition(Actor self, WPos pos)
		{
			CenterPosition = pos;
			if (self.IsInWorld)
				self.World.UpdateMaps(self, this);
		}

		void INotifyAddedToWorld.AddedToWorld(Actor self)
		{
			self.World.AddToMaps(self, this);
		}

		void INotifyRemovedFromWorld.RemovedFromWorld(Actor self)
		{
			self.World.RemoveFromMaps(self, this);
		}
	}
}
