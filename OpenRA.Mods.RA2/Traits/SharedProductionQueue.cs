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
	[TraitLocation(SystemActors.Player)]
	[Desc("A classic production queue with RA2 primary factories and queue limits.")]
	public class SharedProductionQueueInfo : ClassicProductionQueueInfo
	{
		public override object Create(ActorInitializer init) { return new SharedProductionQueue(init, this); }
	}

	public class SharedProductionQueue : ClassicProductionQueue
	{
		readonly Actor self;
		RA2GameModeRules gameMode;

		[Sync]
		Actor primaryProducer;

		[Sync]
		int blockedVehicleTicks;

		// RA2 1.006: when all vehicle factories stay completely jammed with no active exit traffic,
		// alert the player with an explosion at the primary door and refund the stuck vehicle instead of deadlocking forever.
		const int BlockedVehicleRefundTicks = 100;

		public SharedProductionQueue(ActorInitializer init, SharedProductionQueueInfo info)
			: base(init, info)
		{
			self = init.Self;
			gameMode = init.World.WorldActor.TraitOrDefault<RA2GameModeRules>();
		}

		bool IsModeBlocked(ActorInfo unit) => gameMode != null && gameMode.IsActorBlocked(unit.Name);

		public override IEnumerable<ActorInfo> AllItems() => base.AllItems().Where(a => !IsModeBlocked(a));

		public override IEnumerable<ActorInfo> BuildableItems() => base.BuildableItems().Where(a => !IsModeBlocked(a));

		static bool IsPrimary(Actor a)
		{
			var pb = a.TraitOrDefault<PrimaryBuilding>();
			return pb != null && pb.IsPrimary;
		}

		IEnumerable<TraitPair<Production>> Producers(string type)
		{
			return self.World.ActorsWithTrait<Production>()
				.Where(x => x.Actor.Owner == self.Owner && x.Actor.IsInWorld && !x.Actor.IsDead
					&& !x.Trait.IsTraitDisabled && x.Trait.Info.Produces.Contains(type))
				.OrderByDescending(x => IsPrimary(x.Actor))
				.ThenByDescending(x => primaryProducer != null && x.Actor.Info.Name == primaryProducer.Info.Name)
				.ThenBy(x => x.Actor.ActorID);
		}

		string ProductionType(ActorInfo unit)
		{
			return unit.TraitInfo<BuildableInfo>().BuildAtProductionType ?? Info.Type;
		}

		public override int ProductionStages => 54;

		public override int GetBuildTime(ActorInfo unit, BuildableInfo bi)
		{
			if (developerMode.FastBuild)
				return 0;

			// Classic RA2 build-time calculation (base time, adjustments, stage timer).
			var time = bi.BuildDuration >= 0 ? bi.BuildDuration : (int)(GetProductionCost(unit) * 0.7 * 0.9);
			time = Util.ApplyPercentageModifiers(time, unit.TraitInfos<IProductionTimeModifierInfo>()
				.Select(t => t.GetProductionTimeModifier(techTree, Info.Type)));
			var playerPower = self.TraitOrDefault<PowerManager>();
			if (playerPower != null && playerPower.PowerState != PowerState.Normal)
			{
				var power = (float)playerPower.PowerProvided / playerPower.PowerDrained;
				time = (int)(time / (double)Math.Clamp(power, 0.5f, 0.8f));
			}

			var factories = Producers(ProductionType(unit)).Select(p => p.Actor).Distinct().Count();
			for (var i = 1; i < factories && time > 0; i++)
				time = (int)(time * (double)0.8f);

			if (unit.HasTraitInfo<LineBuildInfo>())
				time *= 3;

			return ProductionStages * Math.Clamp(time / ProductionStages, 1, 255);
		}

		// RA2 1.006: gates insertion and rechecks existing cameos.
		protected override bool HideUnmetPrerequisites => true;

		protected override void BeginProduction(ProductionItem item, bool hasPriority)
		{
			if (gameMode != null && gameMode.IsActorBlocked(item.Item))
				return;

			if (AtProducerCapacity())
				return;

			// Enforce per-unit ItemLimit (e.g. maximum 30 of the same individual unit type queued)
			if (Info.ItemLimit > 0)
			{
				var count = Queue.Count(i => i.Item == item.Item);
				if (count >= Info.ItemLimit)
					return;
			}

			// Enforce total QueueLimit (e.g. maximum 30 units queued overall across the queue)
			if (Info.QueueLimit > 0)
			{
				if (Queue.Count >= Info.QueueLimit)
					return;
			}

			base.BeginProduction(item, hasPriority);
		}

		protected override void Tick(Actor self)
		{
			var mainProducers = Producers(Info.Type).ToList();
			var selected = mainProducers.FirstOrDefault(x => IsPrimary(x.Actor)).Actor;
			if (selected == null || mainProducers.Count(x => IsPrimary(x.Actor)) > 1)
			{
				// Remember the lost primary's building type until its last same-faction successor is gone.
				selected ??= mainProducers.FirstOrDefault().Actor;
				selected?.TraitOrDefault<PrimaryBuilding>()?.SetPrimaryProducer(selected, true, false);
			}

			primaryProducer = selected;

			Enabled = IsValidFaction && mainProducers.Count > 0;
			var isActive = mainProducers.Any(x => !x.Trait.IsTraitPaused);

			if (!Enabled)
			{
				ClearQueue();
				blockedVehicleTicks = 0;
			}
			else if (!Queue.Any(i => i.Done))
				blockedVehicleTicks = 0;

			TickInner(self, !isActive);
		}

		public override TraitPair<Production> MostLikelyProducer()
		{
			var type = Queue.Count > 0 && self.World.Map.Rules.Actors.TryGetValue(Queue[0].Item, out var unit)
				? ProductionType(unit) : Info.Type;
			var productionActors = Producers(type).ToList();

			var primary = productionActors.FirstOrDefault(x => IsPrimary(x.Actor));
			if (primary.Actor != null)
				return primary;

			var unpaused = productionActors.FirstOrDefault(a => !a.Trait.IsTraitPaused);
			return unpaused.Trait != null ? unpaused : productionActors.FirstOrDefault();
		}

		protected override bool BuildUnit(ActorInfo unit)
		{
			// Find a production structure to build this actor
			// Always respect BuildAtProductionType for specialized units (e.g. Aircraft at Airfield, Ship at Naval Yard),
			// even when DeveloperMode / AllTech cheat is active.
			var type = ProductionType(unit);
			var producers = Producers(type).ToList();

			if (producers.Count == 0)
			{
				CancelProduction(unit.Name, 1);
				blockedVehicleTicks = 0;
				return false;
			}

			foreach (var p in producers)
			{
				if (p.Trait.IsTraitPaused)
					continue;

				var inits = new TypeDictionary
				{
					new OwnerInit(self.Owner),
					new FactionInit(BuildableInfo.GetInitialFaction(unit, p.Trait.Faction))
				};

				var item = Queue.First(i => i.Done && i.Item == unit.Name);
				if (p.Trait.Produce(p.Actor, unit, type, inits, item.TotalCost))
				{
					EndProduction(item);
					blockedVehicleTicks = 0;
					return true;
				}
			}

			// All matching factories failed to exit this vehicle. Only trigger the blocked-exit warning & refund
			// if NO factory has active exiting/scattering traffic for BlockedVehicleRefundTicks (~4s).
			if (Info.Type == "Vehicle" && producers.Any(p => p.Trait is WarFactoryProduction && !p.Trait.IsTraitPaused))
			{
				if (producers.Any(p => WarFactoryProduction.HasActiveExitTraffic(p.Actor)))
					blockedVehicleTicks = 0;
				else if (++blockedVehicleTicks >= BlockedVehicleRefundTicks)
				{
					blockedVehicleTicks = 0;
					var item = Queue.FirstOrDefault(i => i.Done && i.Item == unit.Name);
					if (item != null)
					{
						var factory = producers.FirstOrDefault(p => p.Trait is WarFactoryProduction && !p.Trait.IsTraitPaused).Actor
							?? producers[0].Actor;
						WarFactoryProduction.TriggerBlockedExplosion(factory);
						self.TraitOrDefault<PlayerResources>()?.GiveCash(item.TotalCost);
						EndProduction(item);
					}
				}
			}

			return false;
		}
	}
}
