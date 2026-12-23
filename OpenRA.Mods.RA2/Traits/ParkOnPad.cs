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

using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Makes a freshly built aircraft keep its landing pad. Without this, other aircraft can push it off the pad.")]
	public class ParkOnPadInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) { return new ParkOnPad(); }
	}

	public class ParkOnPad : INotifyCreated, ITick
	{
		Aircraft aircraft;

		void INotifyCreated.Created(Actor self)
		{
			aircraft = self.Trait<Aircraft>();
		}

		void ITick.Tick(Actor self)
		{
			// Newly built aircraft hold their pad reservation in a way that lets other aircraft take it over.
			// Re-reserving the pad makes the reservation permanent until the aircraft is given an order.
			if (aircraft == null || !aircraft.MayYieldReservation)
				return;

			var pad = aircraft.GetActorBelow();
			if (pad != null)
				aircraft.MakeReservation(pad);
		}
	}
}
