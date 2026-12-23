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
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Regenerates one hit point on RA2's global fourteen-frame repair cadence.")]
	public sealed class Ra2SelfHealingInfo : TraitInfo, Requires<HealthInfo>, IObservesVariablesInfo
	{
		[ConsumedConditionReference]
		[FieldLoader.Require]
		[Desc("Condition applied by temporal weapons and Chronosphere recovery.")]
		public readonly string TemporalCondition = null;

		public override object Create(ActorInitializer init) => new Ra2SelfHealing(this);
	}

	public sealed class Ra2SelfHealing : ITick, INotifyCreated, IObservesVariables, ISync
	{
		readonly Ra2SelfHealingInfo info;
		Health health;
		ChronoshiftableWithSpriteEffect chronoshiftable;
		[Sync]
		int temporalConditions;

		public Ra2SelfHealing(Ra2SelfHealingInfo info)
		{
			this.info = info;
		}

		void INotifyCreated.Created(Actor self)
		{
			health = self.Trait<Health>();
			chronoshiftable = self.TraitOrDefault<ChronoshiftableWithSpriteEffect>();
		}

		IEnumerable<VariableObserver> IObservesVariables.GetVariableObservers()
		{
			yield return new VariableObserver((self, conditions) => conditions.TryGetValue(info.TemporalCondition, out temporalConditions),
				new[] { info.TemporalCondition });
		}

		void ITick.Tick(Actor self)
		{
			// Classic RA2: trunc(RepairRate * 900) = 14; increments HP by one.
			if (!self.IsInWorld || self.IsDead || health.HP >= health.MaxHP || self.World.WorldTick % 14 != 0)
				return;

			// Unit AI skips temporal victims; Chronosphere recovery alone still reaches Techno AI.
			if (temporalConditions > (chronoshiftable != null && chronoshiftable.IsPhasing ? 1 : 0))
				return;

			self.InflictDamage(self, new Damage(-1));
		}
	}
}
