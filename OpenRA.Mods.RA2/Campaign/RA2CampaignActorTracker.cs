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
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Campaign
{
	[Desc("Campaign-only actor hook forwarding deterministic events to RA2CampaignEngine. " +
		"Loaded exclusively via campaign-rules.yaml; never active in Skirmish or Multiplayer.")]
	public sealed class RA2CampaignActorTrackerInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) => new RA2CampaignActorTracker(init.Self);
	}

	public sealed class RA2CampaignActorTracker :
		INotifyKilled,
		INotifyDamage,
		INotifyDiscovered,
		INotifyProduction,
		INotifySelected,
		INotifyOwnerChanged,
		INotifyAddedToWorld,
		INotifyRemovedFromWorld,
		INotifyInfiltrated
	{
		readonly RA2CampaignEngine engine;

		public RA2CampaignActorTracker(Actor self)
		{
			engine = self.World.WorldActor?.TraitOrDefault<RA2CampaignEngine>();
		}

		void INotifyAddedToWorld.AddedToWorld(Actor self)
		{
			engine?.NotifyActorAdded(self);
		}

		void INotifyRemovedFromWorld.RemovedFromWorld(Actor self)
		{
			engine?.NotifyActorRemoved(self);
		}

		void INotifyKilled.Killed(Actor self, AttackInfo e)
		{
			engine?.NotifyActorKilled(self, e.Attacker);
		}

		void INotifyDamage.Damaged(Actor self, AttackInfo e)
		{
			if (e.Damage.Value > 0)
				engine?.NotifyActorDamaged(self, e.Attacker);
		}

		void INotifyDiscovered.OnDiscovered(Actor self, Player discoverer, bool playNotification)
		{
			engine?.NotifyActorDiscovered(self, discoverer);
		}

		void INotifyProduction.UnitProduced(Actor self, Actor other, CPos exit)
		{
			engine?.NotifyUnitProduced(self, other);
		}

		void INotifySelected.Selected(Actor self)
		{
			if (engine == null || !engine.HasTag(self))
				return;

			// Route UI selection through a synchronized order so simulation and replays remain 100% deterministic.
			if (self.World.LocalPlayer != null && !self.World.IsReplay)
				self.World.IssueOrder(new Order("RA2CampaignSelect", self, false));
		}

		void INotifyOwnerChanged.OnOwnerChanged(Actor self, Player oldOwner, Player newOwner)
		{
			engine?.NotifyOwnerChanged(self, oldOwner, newOwner);
		}

		void INotifyInfiltrated.Infiltrated(Actor self, Actor infiltrator, BitSet<TargetableType> types)
		{
			engine?.NotifyActorInfiltrated(self, infiltrator);
		}
	}
}
