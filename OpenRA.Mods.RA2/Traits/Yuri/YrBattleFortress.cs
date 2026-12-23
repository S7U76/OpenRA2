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
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Yuri's Revenge Battle Fortress open-topped transport attack: passengers fire out of ports even while moving and receive an optional buff condition.")]
	public class YrBattleFortressInfo : AttackGarrisonedInfo
	{
		[Desc("Allow garrisoned passengers to acquire targets and fire while the vehicle is moving.")]
		public readonly bool FireWhileMoving = true;

		[Desc("Ticks between opportunistic target scans while moving.")]
		public readonly int MovingScanInterval = 5;

		[Desc("Optional external condition granted to passengers while inside (e.g. for Battle Fortress / Battle Bunker / Garrison bonuses).")]
		public readonly string PassengerCondition = null;

		[Desc("Passenger actor types forbidden from firing out of this transport (implements YR FireInTransport=no).")]
		public readonly HashSet<string> DisallowedPassengers = new();

		public override object Create(ActorInitializer init) => new YrBattleFortress(init.Self, this);
	}

	public class YrBattleFortress : AttackGarrisoned
	{
		readonly YrBattleFortressInfo bfInfo;
		readonly Dictionary<Actor, (ExternalCondition Trait, int Token)> passengerConditions = new();
		AutoTarget autoTarget;
		int nextScanTick;

		public YrBattleFortress(Actor self, YrBattleFortressInfo info)
			: base(self, info)
		{
			bfInfo = info;
		}

		protected override bool CanPassengerFire(Actor passenger)
		{
			if (passenger == null || bfInfo.DisallowedPassengers.Count == 0)
				return true;

			return !bfInfo.DisallowedPassengers.Contains(passenger.Info.Name);
		}

		protected override void Created(Actor self)
		{
			base.Created(self);
			autoTarget = self.TraitOrDefault<AutoTarget>();
		}

		protected override void Tick(Actor self)
		{
			base.Tick(self);
			SyncPassengerConditions(self);

			if (!bfInfo.FireWhileMoving || IsTraitDisabled || IsTraitPaused || !Armaments.Any())
				return;

			// When idle or executing a normal Attack activity, AttackFollow already fires.
			// While moving (e.g. Move / AttackMove), opportunistically fire passenger weapons on the move.
			if (self.IsIdle || self.CurrentActivity == null)
				return;

			var now = self.World.WorldTick;
			if (now < nextScanTick)
				return;

			nextScanTick = now + bfInfo.MovingScanInterval;
			var target = AcquireMovingTarget(self);
			if (target.Type != TargetType.Invalid)
				DoAttack(self, target);
		}

		void SyncPassengerConditions(Actor self)
		{
			if (string.IsNullOrEmpty(bfInfo.PassengerCondition))
				return;

			var cargo = self.TraitOrDefault<Cargo>();
			if (cargo == null)
				return;

			var current = new HashSet<Actor>(cargo.Passengers);
			foreach (var exited in passengerConditions.Keys.Where(p => !current.Contains(p)).ToArray())
			{
				var (ext, token) = passengerConditions[exited];
				if (!exited.Disposed && token != Actor.InvalidConditionToken)
					ext.TryRevokeCondition(exited, self, token);
				passengerConditions.Remove(exited);
			}

			foreach (var pax in current)
			{
				if (passengerConditions.ContainsKey(pax) || pax.Disposed)
					continue;

				var ext = pax.TraitsImplementing<ExternalCondition>()
					.FirstOrDefault(t => t.Info.Condition == bfInfo.PassengerCondition && t.CanGrantCondition(self));
				if (ext != null)
					passengerConditions[pax] = (ext, ext.GrantCondition(pax, self));
			}
		}

		Target AcquireMovingTarget(Actor self)
		{
			if (autoTarget != null)
			{
				var range = GetMaximumRange();
				if (range > WDist.Zero)
				{
					var scanned = autoTarget.ScanForTarget(self, true, true);
					if (scanned.Type != TargetType.Invalid && scanned.IsInRange(self.CenterPosition, range))
						return scanned;
				}
			}

			var maxRange = GetMaximumRange();
			if (maxRange <= WDist.Zero)
				return Target.Invalid;

			Actor best = null;
			var bestDist = long.MaxValue;
			foreach (var a in self.World.FindActorsInCircle(self.CenterPosition, maxRange))
			{
				if (a == self || a.IsDead || !a.IsInWorld || self.Owner.RelationshipWith(a.Owner) != PlayerRelationship.Enemy)
					continue;

				var t = Target.FromActor(a);
				if (!HasAnyValidWeapons(t))
					continue;

				var dist = (a.CenterPosition - self.CenterPosition).HorizontalLengthSquared;
				if (dist < bestDist)
				{
					bestDist = dist;
					best = a;
				}
			}

			return best != null ? Target.FromActor(best) : Target.Invalid;
		}
	}
}
