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
using OpenRA.Activities;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Spawns one invisible landing pad actor per Exit, so every aircraft produced here gets its own parking slot.")]
	public class AirPadsInfo : TraitInfo
	{
		[ActorReference]
		[FieldLoader.Require]
		[Desc("Pad actor to spawn at each exit. It must have Immobile (OccupiesSpace: true) and Reservable.")]
		public readonly string PadActor = null;

		[Desc("Maximum number of aircraft this building may own at once (parked or in the air).")]
		public readonly int MaxAircraft = 4;

		[Desc("Condition granted while the building owns MaxAircraft aircraft. Use it to disable production.")]
		public readonly string FullCondition = "airpads-full";

		[Desc("Free HP restored per repair tick to docked friendly aircraft (RA2 rules.ini RepairStep=8 on UnitReload=yes GAAIRC/AMRADR).")]
		public readonly int RepairStep = 8;

		[Desc("Ticks between free repairs of docked friendly aircraft (RA2 rules.ini URepairRate=0.016 min ~ 15 ticks).")]
		public readonly int RepairInterval = 15;

		public override object Create(ActorInitializer init) { return new AirPads(this); }
	}

	public class AirPads : INotifyAddedToWorld, INotifyKilled, INotifySold, INotifyActorDisposing, INotifyOwnerChanged, INotifyProduction, ITick
	{
		readonly AirPadsInfo info;
		readonly List<Actor> pads = new();
		readonly List<Actor> aircraft = new();
		int pending;
		int repairTicks;
		bool isSelling;
		int fullToken = Actor.InvalidConditionToken;

		public AirPads(AirPadsInfo info)
		{
			this.info = info;
		}

		void INotifyAddedToWorld.AddedToWorld(Actor self)
		{
			if (pads.Count > 0 || isSelling)
				return;

			var positions = self.TraitsImplementing<Exit>()
				.Select(e => self.CenterPosition + e.Info.SpawnOffset)
				.Distinct()
				.ToList();

			self.World.AddFrameEndTask(w =>
			{
				if (self.Disposed || self.IsDead || isSelling || pads.Count > 0)
					return;

				foreach (var position in positions)
				{
					pads.Add(w.CreateActor(info.PadActor, new TypeDictionary
					{
						new LocationInit(w.Map.CellContaining(position)),
						new CenterPositionInit(position),
						new ParentActorInit(self),
						new OwnerInit(self.Owner)
					}));
				}
			});
		}

		HashSet<Actor> CollectPadAircraft(Actor self, Player ownerFilter)
		{
			var padSet = new HashSet<Actor>(pads);
			var found = new HashSet<Actor>();

			foreach (var pad in pads)
			{
				if (pad.Disposed)
					continue;

				var reservable = pad.TraitOrDefault<Reservable>();
				var reserved = reservable?.ReservedActor;
				if (reserved != null && !reserved.IsDead && !reserved.Disposed && reserved.Owner == ownerFilter)
					found.Add(reserved);

				var assigned = reservable?.AssignedActor;
				if (assigned != null && !assigned.IsDead && !assigned.Disposed && assigned.Owner == ownerFilter)
					found.Add(assigned);
			}

			foreach (var candidate in self.World.ActorsHavingTrait<Aircraft>())
			{
				if (candidate.IsDead || candidate.Disposed || candidate.Owner != ownerFilter)
					continue;

				var ac = candidate.Trait<Aircraft>();
				if ((ac.ReservedActor != null && padSet.Contains(ac.ReservedActor))
					|| (ac.AssignedResupplier != null && padSet.Contains(ac.AssignedResupplier)))
				{
					found.Add(candidate);
					continue;
				}

				if (ac.AtLandAltitude)
				{
					var below = ac.GetActorBelow();
					if (below != null && padSet.Contains(below))
					{
						found.Add(candidate);
						continue;
					}

					// Fallback proximity check in case the aircraft is landed right over a pad cell.
					foreach (var pad in pads)
					{
						if (!pad.Disposed && (candidate.CenterPosition - pad.CenterPosition).HorizontalLengthSquared <= 256 * 256)
						{
							found.Add(candidate);
							break;
						}
					}
				}
			}

			return found;
		}

		void DisposePads(Actor self, List<Actor> toDispose)
		{
			foreach (var pad in toDispose)
			{
				if (!pad.Disposed)
					pad.TraitOrDefault<Reservable>()?.ReservedActor?.TraitOrDefault<Aircraft>()?.UnReserve();
			}

			self.World.AddFrameEndTask(w =>
			{
				foreach (var pad in toDispose)
					if (!pad.Disposed)
						pad.Dispose();
			});
		}

		static bool ShouldEvacuateNow(Actor plane, Aircraft ac)
		{
			if (ac.AtLandAltitude)
				return true;

			var current = plane.CurrentActivity;
			if (current == null)
				return true;

			return current.ActivitiesImplementing<ReturnToBase>().Any()
				|| current.ActivitiesImplementing<Land>().Any()
				|| current.ActivitiesImplementing<Resupply>().Any()
				|| current.ActivitiesImplementing<FlyIdle>().Any();
		}

		void EvacuateAircraft(Actor self, Player owner, bool disposePads)
		{
			var padSnapshot = pads.ToList();
			var evacuees = CollectPadAircraft(self, owner);

			if (disposePads)
			{
				pads.Clear();
				DisposePads(self, padSnapshot);
			}

			var excludedPads = new HashSet<Actor>(padSnapshot);
			foreach (var plane in evacuees)
			{
				if (plane.IsDead || plane.Disposed)
					continue;

				var ac = plane.TraitOrDefault<Aircraft>();
				if (ac == null)
					continue;

				ac.UnReserve();
				if (ShouldEvacuateNow(plane, ac))
					plane.QueueActivity(false, new RA2PlaneEvacuateActivity(plane, excludedPads));
			}
		}

		void INotifySold.Selling(Actor self)
		{
			// Immediately sends RADIO_RUN_AWAY (0x17) to all docked/linked aircraft so they take off
			// and fly to another free friendly airfield, or climb into the air and crash if none exists.
			isSelling = true;
			aircraft.Clear();
			EvacuateAircraft(self, self.Owner, disposePads: true);
		}

		void INotifySold.Sold(Actor self)
		{
			isSelling = true;
			aircraft.Clear();
			if (pads.Count > 0)
				EvacuateAircraft(self, self.Owner, disposePads: true);
		}

		struct PadAircraftCollectorVisitor : ActorMap.IAircraftVisitor
		{
			public Player Owner;
			public Actor Pad;
			public HashSet<Actor> Results;

			public void Visit(Actor candidate, Aircraft ac)
			{
				if (candidate.IsDead || candidate.Disposed || candidate.Owner != Owner)
					return;

				if (ac.AtLandAltitude && ac.GetActorBelow() == Pad)
					Results.Add(candidate);
			}
		}

		struct PadRepairVisitor : ActorMap.IAircraftVisitor
		{
			public Actor Self;
			public Player Owner;
			public Actor Pad;
			public int RepairStep;

			public void Visit(Actor candidate, Aircraft ac)
			{
				if (candidate.IsDead || candidate.Disposed || candidate.Owner != Owner || !ac.AtLandAltitude)
					return;

				if (ac.GetActorBelow() != Pad)
					return;

				var health = candidate.TraitOrDefault<IHealth>();
				if (health != null && health.DamageState != DamageState.Undamaged)
					candidate.InflictDamage(Self, new Damage(-RepairStep));
			}
		}

		void INotifyKilled.Killed(Actor self, AttackInfo e)
		{
			// When a Helipad=yes building (GAAIRC/AMRADR) is destroyed, every radio-linked aircraft
			// (docked on its pads or actively landing on/taking off from it) takes fatal damage (10x Strength).
			var padSnapshot = pads.ToList();
			var victims = new HashSet<Actor>();
			var actorMap = self.World.ActorMap as ActorMap;
			foreach (var pad in padSnapshot)
			{
				if (pad.Disposed)
					continue;

				var reservable = pad.TraitOrDefault<Reservable>();
				var reserved = reservable?.ReservedActor;
				if (reserved != null && !reserved.IsDead && !reserved.Disposed)
					victims.Add(reserved);

				if (actorMap != null)
				{
					var visitor = new PadAircraftCollectorVisitor { Owner = self.Owner, Pad = pad, Results = victims };
					actorMap.VisitAircraftInCircle(pad.CenterPosition, new WDist(1024), ref visitor);
				}
				else
				{
					foreach (var candidate in self.World.ActorsHavingTrait<Aircraft>())
					{
						if (candidate.IsDead || candidate.Disposed || candidate.Owner != self.Owner)
							continue;

						var ac = candidate.Trait<Aircraft>();
						if (ac.AtLandAltitude && ac.GetActorBelow() == pad)
							victims.Add(candidate);
					}
				}
			}

			pads.Clear();
			DisposePads(self, padSnapshot);

			foreach (var victim in victims)
			{
				if (!victim.IsDead && !victim.Disposed)
					victim.Kill(e.Attacker);
			}

			// Any surviving aircraft that was out on a sortie (not radio-linked/docked) will find a new
			// airfield or crash upon ReturnToBase since our pads are now disposed.
			aircraft.Clear();
		}

		void INotifyActorDisposing.Disposing(Actor self)
		{
			var toDispose = pads.ToList();
			pads.Clear();
			DisposePads(self, toDispose);
		}

		void INotifyOwnerChanged.OnOwnerChanged(Actor self, Player oldOwner, Player newOwner)
		{
			// Evacuate the previous owner's docked/linked planes before transferring pads to the captor.
			EvacuateAircraft(self, oldOwner, disposePads: false);
			aircraft.Clear();

			foreach (var pad in pads)
			{
				if (!pad.Disposed)
				{
					pad.TraitOrDefault<Reservable>()?.ReservedActor?.TraitOrDefault<Aircraft>()?.UnReserve();
					pad.ChangeOwner(newOwner);
				}
			}
		}

		public int OwnedCount(Actor self)
		{
			if (isSelling)
				return info.MaxAircraft;

			var owner = self.Owner;
			for (var i = aircraft.Count - 1; i >= 0; i--)
			{
				var a = aircraft[i];
				if (a.Disposed || a.IsDead || a.Owner != owner)
					aircraft.RemoveAt(i);
			}

			var count = aircraft.Count;
			for (var i = 0; i < pads.Count; i++)
			{
				var pad = pads[i];
				if (pad.Disposed)
					continue;

				var reservable = pad.TraitOrDefault<Reservable>();
				var occupant = reservable?.ReservedActor ?? reservable?.AssignedActor;
				if (occupant != null && !occupant.Disposed && !occupant.IsDead && occupant.Owner == owner && !aircraft.Contains(occupant))
					count++;
			}

			return count + pending;
		}

		public int RemainingCapacity(Actor self)
		{
			return isSelling ? 0 : Math.Max(0, info.MaxAircraft - OwnedCount(self));
		}

		public bool IsFull(Actor self)
		{
			return isSelling || OwnedCount(self) >= info.MaxAircraft;
		}

		// Called by ProductionAirPads as soon as an aircraft is queued for creation, so two aircraft
		// produced in the same tick cannot both slip under the limit.
		public void AddPending()
		{
			pending++;
		}

		void INotifyProduction.UnitProduced(Actor self, Actor other, CPos exit)
		{
			if (pending > 0)
				pending--;

			if (!isSelling && !aircraft.Contains(other))
				aircraft.Add(other);
		}

		void RepairDockedAircraft(Actor self)
		{
			if (info.RepairStep <= 0 || info.RepairInterval <= 0 || isSelling || self.IsDead || self.Disposed)
				return;

			if (++repairTicks < info.RepairInterval)
				return;

			repairTicks = 0;

			if (pads.Count == 0)
				return;

			// RA2 1.006 BuildingClass::Mission_Repair: UnitReload=yes airfields
			// automatically repair docked damaged friendly aircraft for free.
			if (self.World.ActorMap is ActorMap actorMap)
			{
				for (var i = 0; i < pads.Count; i++)
				{
					var pad = pads[i];
					if (pad.Disposed)
						continue;

					var visitor = new PadRepairVisitor
					{
						Self = self,
						Owner = self.Owner,
						Pad = pad,
						RepairStep = info.RepairStep
					};
					actorMap.VisitAircraftInCircle(pad.CenterPosition, new WDist(1024), ref visitor);
				}

				return;
			}

			var padSet = new HashSet<Actor>(pads);
			foreach (var candidate in self.World.ActorsHavingTrait<Aircraft>())
			{
				if (candidate.IsDead || candidate.Disposed || candidate.Owner != self.Owner)
					continue;

				var ac = candidate.Trait<Aircraft>();
				if (!ac.AtLandAltitude)
					continue;

				var below = ac.GetActorBelow();
				if (below == null || !padSet.Contains(below))
					continue;

				var health = candidate.TraitOrDefault<IHealth>();
				if (health != null && health.DamageState != DamageState.Undamaged)
					candidate.InflictDamage(self, new Damage(-info.RepairStep));
			}
		}

		void ITick.Tick(Actor self)
		{
			var full = IsFull(self);
			if (full && fullToken == Actor.InvalidConditionToken)
				fullToken = self.GrantCondition(info.FullCondition);
			else if (!full && fullToken != Actor.InvalidConditionToken)
				fullToken = self.RevokeCondition(fullToken);

			RepairDockedAircraft(self);
		}
	}

	// Evacuates an aircraft when its Airforce Command HQ is sold or captured (RA2 RADIO_RUN_AWAY 0x17).
	// If another friendly free pad exists, takes off and relocates there cleanly.
	// If no free pad exists and CrashIfNoResupplier is true, climbs safely into mid-air first (staying in map bounds)
	// and then triggers an airborne crash — never leaving planes stranded on empty ground.
	public sealed class RA2PlaneEvacuateActivity : Activity
	{
		public const int MaxClimbTicks = 25;
		readonly Aircraft aircraft;
		readonly HashSet<Actor> excludedPads;
		int climbTicks;
		bool tookOff;

		public RA2PlaneEvacuateActivity(Actor self, HashSet<Actor> excludedPads)
		{
			aircraft = self.Trait<Aircraft>();
			this.excludedPads = excludedPads;
		}

		static Actor FindAvailableResupplier(Actor self, HashSet<Actor> excludedPads)
		{
			var rearmInfo = self.Info.TraitInfoOrDefault<RearmableInfo>();
			if (rearmInfo == null)
				return null;

			var resuppliers = self.World.ActorsHavingTrait<Reservable>()
				.Where(a => !a.IsDead
					&& !a.Disposed
					&& a.Owner == self.Owner
					&& !excludedPads.Contains(a)
					&& rearmInfo.RearmActors.Contains(a.Info.Name)
					&& (a.Trait<Reservable>().Parent == null || (!a.Trait<Reservable>().Parent.IsDead && !a.Trait<Reservable>().Parent.Disposed))
					&& Reservable.IsAvailableFor(a, self));

			return resuppliers.ClosestTo(self);
		}

		WAngle SafeClimbFacing(Actor self)
		{
			var ahead = self.CenterPosition + aircraft.FlyStep(aircraft.Facing) * 4;
			var aheadCell = self.World.Map.CellContaining(ahead);
			if (self.World.Map.Contains(aheadCell))
				return aircraft.Facing;

			// Turn inward toward map center if near a map boundary so evacuation never flies off-map.
			var centerCell = new MPos(self.World.Map.MapSize.X / 2, self.World.Map.MapSize.Y / 2).ToCPos(self.World.Map);
			var toCenter = self.World.Map.CenterOfCell(centerCell) - self.CenterPosition;
			return toCenter.HorizontalLengthSquared != 0 ? toCenter.Yaw : aircraft.Facing;
		}

		public override bool Tick(Actor self)
		{
			if (IsCanceling || self.IsDead || self.Disposed)
				return true;

			var height = self.World.Map.DistanceAboveTerrain(aircraft.CenterPosition).Length;
			var alternatePad = FindAvailableResupplier(self, excludedPads);

			if (alternatePad != null)
			{
				// Reserve immediately so multiple evacuating planes claim distinct pads on the same tick.
				aircraft.MakeReservation(alternatePad);
				if (height <= aircraft.LandAltitude.Length)
					Queue(new TakeOff(self));

				Queue(new ReturnToBase(self, alternatePad, !aircraft.Info.TakeOffOnResupply));
				return true;
			}

			if (!aircraft.Info.CrashIfNoResupplier)
			{
				if (height <= aircraft.LandAltitude.Length)
					Queue(new TakeOff(self));

				Queue(new ReturnToBase(self, null, !aircraft.Info.TakeOffOnResupply));
				return true;
			}

			// AirportBound=yes with no other friendly airfield:
			// If parked on the ground, climb into mid-air first so FootClass::Crash triggers an airborne tumble crash.
			var minCrashAltitude = Math.Min(aircraft.Info.CruiseAltitude.Length / 3, 3500);
			if (height < minCrashAltitude && climbTicks < MaxClimbTicks)
			{
				if (!tookOff && height <= aircraft.LandAltitude.Length)
				{
					tookOff = true;
					aircraft.IsSettled = false;
					if (aircraft.HasInfluence())
						aircraft.RemoveInfluence();

					foreach (var notify in self.TraitsImplementing<INotifyTakeOff>())
						notify.TakeOff(self);

					if (aircraft.FlightDynamics != null)
					{
						aircraft.FlightDynamics.TakeOff(self);
						climbTicks++;
						return false;
					}
				}

				aircraft.IsSettled = false;
				Fly.FlyTick(self, aircraft, SafeClimbFacing(self), aircraft.Info.CruiseAltitude);
				climbTicks++;
				return false;
			}

			// Airborne with no available friendly airfield: crash in mid-air (RA2 Enter_Idle_Mode -> Crash).
			self.Kill(self);
			return true;
		}
	}
}
