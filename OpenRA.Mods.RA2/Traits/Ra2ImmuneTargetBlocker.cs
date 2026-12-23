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
	[Desc("Displays the retail RA2 blocked-attack cursor and prevents ground force-fire fallthrough on Immune=yes actors.")]
	public class Ra2ImmuneTargetBlockerInfo : TraitInfo
	{
		[CursorReference]
		public readonly string BlockedCursor = "attack-blocked";

		public override object Create(ActorInitializer init) => new Ra2ImmuneTargetBlocker(init.Self, this);
	}

	public class Ra2ImmuneTargetBlocker : IIssueOrder, INotifyCreated
	{
		static readonly BitSet<TargetableType> ImmuneActorTypes = new("ImmuneActor");

		readonly Actor self;
		readonly Ra2ImmuneTargetBlockerInfo info;
		AttackBase[] attackBases;
		RocketeerAttack rocketeerAttack;

		public Ra2ImmuneTargetBlocker(Actor self, Ra2ImmuneTargetBlockerInfo info)
		{
			this.self = self;
			this.info = info;
		}

		void INotifyCreated.Created(Actor self)
		{
			attackBases = self.TraitsImplementing<AttackBase>().ToArray();
			rocketeerAttack = self.TraitOrDefault<RocketeerAttack>();
		}

		public bool HasActiveAttack =>
			(attackBases != null && attackBases.Any(a => !a.IsTraitDisabled)) ||
			(rocketeerAttack != null && !rocketeerAttack.IsTraitDisabled);

		public IEnumerable<IOrderTargeter> Orders
		{
			get
			{
				if (HasActiveAttack)
					yield return new ImmuneOrderTargeter(this);
			}
		}

		public Order IssueOrder(Actor self, IOrderTargeter order, in Target target, bool queued) => null;

		internal sealed class ImmuneOrderTargeter : IOrderTargeter
		{
			readonly Ra2ImmuneTargetBlocker parent;

			public ImmuneOrderTargeter(Ra2ImmuneTargetBlocker parent)
			{
				this.parent = parent;
			}

			public string OrderID => null;

			// Above AttackOrderTargeter (6) so force-attack cannot fall through to terrain cell targeting,
			// while below Captures (10) and Spy Infiltrates (7) if an armed unit ever shared them.
			public int OrderPriority => 7;

			public bool IsQueued => false;

			public bool CanTarget(Actor self, in Target target, ref TargetModifiers modifiers, ref string cursor)
			{
				if (modifiers.HasModifier(TargetModifiers.ForceMove))
					return false;

				var forceAttack = modifiers.HasModifier(TargetModifiers.ForceAttack);

				if (target.Type == TargetType.Actor && target.Actor != null)
				{
					if (!target.Actor.GetEnabledTargetTypes().Overlaps(ImmuneActorTypes))
						return false;

					if (!forceAttack && self.Owner.RelationshipWith(target.Actor.Owner) != PlayerRelationship.Enemy)
						return false;

					cursor = parent.info.BlockedCursor;
					return true;
				}

				if (target.Type == TargetType.FrozenActor && target.FrozenActor != null)
				{
					if (!target.FrozenActor.TargetTypes.Overlaps(ImmuneActorTypes))
						return false;

					if (!forceAttack && self.Owner.RelationshipWith(target.FrozenActor.Owner) != PlayerRelationship.Enemy)
						return false;

					cursor = parent.info.BlockedCursor;
					return true;
				}

				if (target.Type == TargetType.Terrain && forceAttack && self.World != null)
				{
					var cell = self.World.Map.CellContaining(target.CenterPosition);
					if (self.World.Map.Contains(cell))
					{
						foreach (var a in self.World.ActorMap.GetActorsAt(cell))
						{
							if (!a.IsDead && a.IsInWorld && !self.World.FogObscures(a) &&
								a.GetEnabledTargetTypes().Overlaps(ImmuneActorTypes))
							{
								cursor = parent.info.BlockedCursor;
								return true;
							}
						}
					}
				}

				return false;
			}

			public bool TargetOverridesSelection(Actor self, in Target target, List<Actor> actorsAt, CPos xy, TargetModifiers modifiers) => true;
		}
	}
}
