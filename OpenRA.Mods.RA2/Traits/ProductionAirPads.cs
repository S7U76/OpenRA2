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
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Production that only uses an Exit whose landing pad (see AirPads) is free, and spawns the aircraft parked on that pad.")]
	public class ProductionAirPadsInfo : ProductionInfo
	{
		public override object Create(ActorInitializer init) { return new ProductionAirPads(init, this); }
	}

	public class ProductionAirPads : Production, IProductionCapacity
	{
		public ProductionAirPads(ActorInitializer init, ProductionAirPadsInfo info)
			: base(init, info) { actor = init.Self; }

		readonly Actor actor;
		readonly HashSet<ExitInfo> pendingExits = new();

		public int RemainingCapacity()
		{
			var pads = actor.TraitOrDefault<AirPads>();
			return pads == null ? int.MaxValue : pads.RemainingCapacity(actor);
		}

		protected override Exit SelectExit(Actor self, ActorInfo producee, string productionType, Func<Exit, bool> p)
		{
			return base.SelectExit(self, producee, productionType,
				e => !pendingExits.Contains(e.Info) && (p == null || p(e)) && PadIsFree(self, e));
		}

		static bool PadIsFree(Actor self, Exit exit)
		{
			var world = self.World;
			var cell = world.Map.CellContaining(self.CenterPosition + exit.Info.SpawnOffset);

			var pad = world.ActorMap.GetActorsAt(cell).FirstOrDefault(a => a.TraitOrDefault<Reservable>()?.Parent == self);
			if (pad == null)
				return false;

			// A pad reserved by an aircraft that is returning to land is not free.
			if (Reservable.IsReserved(pad))
				return false;

			// A pad with an aircraft parked on it is not free (newly built aircraft are not in the ActorMap yet).
			return !world.ActorsWithTrait<Aircraft>().Any(a =>
				!a.Actor.IsDead && a.Actor.IsInWorld
				&& world.Map.CellContaining(a.Trait.CenterPosition) == cell
				&& world.Map.DistanceAboveTerrain(a.Trait.CenterPosition) <= a.Trait.LandAltitude);
		}

		public override bool Produce(Actor self, ActorInfo producee, string productionType, TypeDictionary inits, int refundableValue)
		{
			// Hard cap: aircraft that are alive (parked or flying) count against this building.
			var pads = self.TraitOrDefault<AirPads>();
			if (pads != null && pads.IsFull(self))
				return false;

			return base.Produce(self, producee, productionType, inits, refundableValue);
		}

		public override void DoProduction(Actor self, ActorInfo producee, ExitInfo exitinfo, string productionType, TypeDictionary inits)
		{
			if (exitinfo == null)
			{
				base.DoProduction(self, producee, exitinfo, productionType, inits);
				return;
			}

			// Same as the base implementation, except that the new aircraft is NOT ordered to move to the exit cell.
			// Moving a landed aircraft makes it take off, so it would appear in the air instead of parked on its pad.
			self.TraitOrDefault<AirPads>()?.AddPending();
			pendingExits.Add(exitinfo);

			var exit = self.Location + exitinfo.ExitCell;
			var spawn = self.CenterPosition + exitinfo.SpawnOffset;

			var td = new TypeDictionary();
			foreach (var init in inits)
				td.Add(init);

			td.Add(new LocationInit(exit));
			td.Add(new CenterPositionInit(spawn));
			td.Add(new FacingInit(exitinfo.Facing ?? WAngle.Zero));
			td.Add(new CreationActivityDelayInit(exitinfo.ExitDelay));

			self.World.AddFrameEndTask(w =>
			{
				pendingExits.Remove(exitinfo);
				var newUnit = w.CreateActor(producee.Name, td);
				var aircraft = newUnit.TraitOrDefault<Aircraft>();
				var pad = w.ActorMap.GetActorsAt(w.Map.CellContaining(spawn))
					.FirstOrDefault(a => a.TraitOrDefault<Reservable>()?.Parent == self);
				if (aircraft != null && pad != null)
					aircraft.MakeReservation(pad);

				if (!self.IsDead)
					foreach (var t in self.TraitsImplementing<INotifyProduction>())
						t.UnitProduced(self, newUnit, exit);

				foreach (var notify in w.ActorsWithTrait<INotifyOtherProduction>())
					notify.Trait.UnitProducedByOther(notify.Actor, self, newUnit, productionType, td);
			});
		}
	}
}
