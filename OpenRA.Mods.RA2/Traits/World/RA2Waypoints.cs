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

using System.Collections.Generic;
using OpenRA.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Executes committed waypoints without skipping unreached destinations.")]
	public class RA2WaypointsInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) { return new RA2Waypoints(); }
	}

	public class RA2Waypoints : IResolveOrder
	{
		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			if (order.OrderString != "RA2Waypoint" || order.Target.Type == TargetType.Invalid)
				return;

			var move = self.TraitOrDefault<IMove>();
			var cell = self.World.Map.CellContaining(order.Target.CenterPosition);
			if (move == null || !(move is Mobile
				? self.World.Map.ContainsPlayableCell(cell) : self.World.Map.Contains(cell)))
				return;

			var mobile = self.TraitOrDefault<Mobile>();
			if (mobile != null)
			{
				if (mobile.IsTraitDisabled || (!mobile.Info.LocomotorInfo.MoveIntoShroud && !self.Owner.Shroud.IsExplored(cell)))
					return;

				mobile.IsSettled = false;
			}

			self.QueueActivity(order.Queued, new RA2Waypoint(move, cell));
			self.ShowTargetLines();
		}
	}

	public class RA2Waypoint : Activity
	{
		readonly IMove move;
		readonly CPos cell;
		int retryTicks;

		public RA2Waypoint(IMove move, CPos cell)
		{
			this.move = move;
			this.cell = cell;
		}

		public override bool Tick(Actor self)
		{
			if (IsCanceling || self.Location == cell)
				return true;

			// A failed move must retry this waypoint, never advance the route.
			if (retryTicks-- <= 0)
			{
				retryTicks = 10;
				QueueChild(move.MoveTo(cell, targetLineColor: Color.Lime));
			}

			return false;
		}

		public override IEnumerable<TargetLineNode> TargetLineNodes(Actor self)
		{
			yield return new TargetLineNode(Target.FromCell(self.World, cell), Color.Lime);
		}
	}
}
