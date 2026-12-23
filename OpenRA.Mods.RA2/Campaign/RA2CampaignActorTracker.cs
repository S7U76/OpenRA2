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
		public override object Create(ActorInitializer init) => new RA2CampaignActorTracker();
	}

	public sealed class RA2CampaignActorTracker :
		INotifyKilled,
		INotifyDamage,
		INotifyDiscovered,
		INotifyProduction,
		INotifySelected,
		INotifyOwnerChanged,
		INotifyAddedToWorld,
		INotifyInfiltrated
	{
		static RA2CampaignEngine GetEngine(Actor self) => self.World.WorldActor.TraitOrDefault<RA2CampaignEngine>();

		void INotifyAddedToWorld.AddedToWorld(Actor self)
		{
			GetEngine(self)?.NotifyActorAdded(self);
		}

		void INotifyKilled.Killed(Actor self, AttackInfo e)
		{
			GetEngine(self)?.NotifyActorKilled(self, e.Attacker);
		}

		void INotifyDamage.Damaged(Actor self, AttackInfo e)
		{
			if (e.Damage.Value > 0)
				GetEngine(self)?.NotifyActorDamaged(self, e.Attacker);
		}

		void INotifyDiscovered.OnDiscovered(Actor self, Player discoverer, bool playNotification)
		{
			GetEngine(self)?.NotifyActorDiscovered(self, discoverer);
		}

		void INotifyProduction.UnitProduced(Actor self, Actor other, CPos exit)
		{
			GetEngine(self)?.NotifyUnitProduced(self, other);
		}

		void INotifySelected.Selected(Actor self)
		{
			var engine = GetEngine(self);
			if (engine == null || !engine.HasTag(self))
				return;

			// Route UI selection through a synchronized order so simulation and replays remain 100% deterministic.
			if (self.World.LocalPlayer != null && !self.World.IsReplay)
				self.World.IssueOrder(new Order("RA2CampaignSelect", self, false));
		}

		void INotifyOwnerChanged.OnOwnerChanged(Actor self, Player oldOwner, Player newOwner)
		{
			GetEngine(self)?.NotifyOwnerChanged(self, oldOwner, newOwner);
		}

		void INotifyInfiltrated.Infiltrated(Actor self, Actor infiltrator, BitSet<TargetableType> types)
		{
			GetEngine(self)?.NotifyActorInfiltrated(self, infiltrator);
		}
	}
}
