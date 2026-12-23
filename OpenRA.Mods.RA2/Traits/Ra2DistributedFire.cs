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
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("RA2 1.006 DistributedFire=yes (TechnoClass::Greatest_Threat + FootClass): " +
		"distributes rapid anti-air volleys (e.g. Aegis Cruiser Medusa/MedusaE) across multiple enemy targets in range.")]
	public sealed class Ra2DistributedFireInfo : TraitInfo, Requires<AttackBaseInfo>
	{
		[Desc("Target types eligible for distributed volley switching.")]
		public readonly BitSet<TargetableType> ValidTargets = new("Air");

		public override object Create(ActorInitializer init) => new Ra2DistributedFire(init.Self, this);
	}

	public sealed class Ra2DistributedFire : INotifyAttack, ISync
	{
		readonly Ra2DistributedFireInfo info;
		readonly AttackBase attack;

		[Sync]
		int lastTargetActorId;

		public Ra2DistributedFire(Actor self, Ra2DistributedFireInfo info)
		{
			this.info = info;
			attack = self.Trait<AttackBase>();
		}

		void INotifyAttack.PreparingAttack(Actor self, in Target target, Armament a, Barrel barrel) { }

		void INotifyAttack.Attacking(Actor self, in Target target, Armament a, Barrel barrel)
		{
			if (self.IsDead || !self.IsInWorld || target.Type != TargetType.Actor || target.Actor == null)
				return;

			var currentId = target.Actor.ActorID;
			lastTargetActorId = unchecked((int)currentId);

			var range = a.MaxRange();
			if (range <= WDist.Zero)
				return;

			var candidates = new List<Actor>();
			foreach (var candidate in self.World.FindActorsInCircle(self.CenterPosition, range))
			{
				if (candidate == self || candidate.IsDead || !candidate.IsInWorld)
					continue;

				if (!self.Owner.RelationshipWith(candidate.Owner).HasRelationship(PlayerRelationship.Enemy))
					continue;

				if (!candidate.GetEnabledTargetTypes().Overlaps(info.ValidTargets))
					continue;

				if (!candidate.CanBeViewedByPlayer(self.Owner))
					continue;

				if ((candidate.CenterPosition - self.CenterPosition).HorizontalLengthSquared > (long)range.Length * range.Length)
					continue;

				candidates.Add(candidate);
			}

			if (candidates.Count <= 1)
				return;

			candidates.Sort((x, y) => x.ActorID.CompareTo(y.ActorID));

			// Pick the next distinct target in deterministic ActorID order after the one we just shot.
			Actor next = null;
			foreach (var c in candidates)
			{
				if (c.ActorID > currentId)
				{
					next = c;
					break;
				}
			}

			next ??= candidates.FirstOrDefault(c => c.ActorID != currentId);
			if (next == null)
				return;

			var nextTarget = Target.FromActor(next);
			self.World.AddFrameEndTask(w =>
			{
				if (self.IsDead || !self.IsInWorld || next.IsDead || !next.IsInWorld)
					return;

				attack.AttackTarget(nextTarget, AttackSource.AutoTarget, queued: false, allowMove: false);
			});
		}
	}
}
