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
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("This actor receives damage when in `TintedCell` area.")]
	sealed class DamagedByTintedCellsInfo : ConditionalTraitInfo, Requires<HealthInfo>, IRulesetLoaded
	{
		[Desc("Receive damage from the `TintedCellLayer` with this name.")]
		public readonly string LayerName = "radioactivity";

		[Desc("Damage received per level, per `DamageInterval`. (Damage = CellLevel / DamageLevel * Damage")]
		public readonly int Damage = 500;

		[Desc("How much `TintedCell.Level` it takes for it to inflict damage X times.")]
		public readonly int DamageLevel = 100;

		[Desc("Delay (in ticks) between receiving damage.")]
		public readonly int DamageInterval = 16;

		[Desc("Apply the damage using these damagetypes.")]
		public readonly BitSet<DamageType> DamageTypes = default;

		public override object Create(ActorInitializer init) { return new DamagedByTintedCells(init.Self, this); }

		public override void RulesetLoaded(Ruleset rules, ActorInfo info)
		{
			base.RulesetLoaded(rules, info);

			if (DamageLevel == 0)
				throw new YamlException("DamageLevel of DamagedByTintedCells of actor \"" + info.Name + "\" cannot be 0.");

			var layers = rules.Actors["world"].TraitInfos<TintedCellsLayerInfo>()
				.Where(l => l.Name == LayerName);

			if (!layers.Any())
				throw new InvalidOperationException("There is no TintedCellsLayer named \""
					+ LayerName + "\" to match DamagedByTintedCells of actor \"" + info.Name + "\"");

			if (layers.Count() > 1)
				throw new InvalidOperationException("There are multiple TintedCellsLayers named \""
					+ LayerName + "\" to match DamagedByTintedCells of actor \"" + info.Name + "\"");
		}
	}

	sealed class DamagedByTintedCells : ConditionalTrait<DamagedByTintedCellsInfo>, IActiveTick, INotifyAddedToWorld, INotifyRemovedFromWorld, ISync
	{
		readonly TintedCellsLayer tintedCellLayer;
		internal int LayerListenerIndex = -1;
		internal bool HasPendingDamageTicks => damageTicks > 0;

		[Sync]
		int damageTicks;

		public DamagedByTintedCells(Actor self, DamagedByTintedCellsInfo info)
			: base(info)
		{
			tintedCellLayer = self.World.WorldActor.TraitsImplementing<TintedCellsLayer>()
				.First(l => l.Info.Name == info.LayerName);
		}

		void INotifyAddedToWorld.AddedToWorld(Actor self)
		{
			tintedCellLayer.RegisterListener(self, this);
		}

		void INotifyRemovedFromWorld.RemovedFromWorld(Actor self)
		{
			tintedCellLayer.UnregisterListener(this);
			self.World.RemoveActiveTick(this);
		}

		protected override void TraitEnabled(Actor self)
		{
			if (self.IsInWorld && (tintedCellLayer.HasActiveCells || damageTicks > 0))
				self.World.AddActiveTick(self, this);
		}

		protected override void TraitDisabled(Actor self)
		{
			self.World.RemoveActiveTick(this);
		}

		void IActiveTick.ActiveTick(Actor self)
		{
			if (IsTraitDisabled || (!tintedCellLayer.HasActiveCells && damageTicks <= 0))
			{
				self.World.RemoveActiveTick(this);
				return;
			}

			if (damageTicks > 0 && --damageTicks > 0)
				return;

			// Prevents harming cargo.
			if (!tintedCellLayer.HasActiveCells || !self.IsInWorld)
				return;

			var level = tintedCellLayer.GetLevel(self.Location);
			if (level <= 0)
				return;

			var damage = level / Info.DamageLevel * Info.Damage;
			self.InflictDamage(self.World.WorldActor, new Damage(damage, Info.DamageTypes));

			damageTicks = Info.DamageInterval;
		}
	}
}
