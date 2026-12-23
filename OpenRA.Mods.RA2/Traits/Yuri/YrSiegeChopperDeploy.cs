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
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Orders;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Handles Yuri's Revenge Siege Chopper landing before deploying into ground artillery and taking off on undeploy.")]
	public sealed class YrSiegeChopperDeployInfo : TraitInfo, Requires<AircraftInfo>
	{
		[GrantedConditionReference]
		[Desc("Condition granted while landed and deployed as ground artillery.")]
		public readonly string DeployedCondition = "deployed";

		[GrantedConditionReference]
		[Desc("Condition granted while descending to land before deploying.")]
		public readonly string DeployingCondition = "deploying";

		[Desc("Sound played when deploying into artillery mode.")]
		public readonly string DeploySound = "vchodepa.wav";

		[Desc("Sound played when undeploying back into flight mode.")]
		public readonly string UndeploySound = "vchodepa.wav";

		[VoiceReference]
		public readonly string Voice = "Move";

		[CursorReference]
		public readonly string DeployCursor = "deploy";

		[CursorReference]
		public readonly string DeployBlockedCursor = "deploy-blocked";

		public override object Create(ActorInitializer init) => new YrSiegeChopperDeploy(init.Self, this);
	}

	public sealed class YrSiegeChopperDeploy : IIssueOrder, IResolveOrder, IIssueDeployOrder, IOrderVoice, ITick
	{
		readonly Actor self;
		readonly YrSiegeChopperDeployInfo info;
		readonly Aircraft aircraft;
		int deployedToken = Actor.InvalidConditionToken;
		int deployingToken = Actor.InvalidConditionToken;
		bool landingToDeploy;

		public bool IsDeployed => deployedToken != Actor.InvalidConditionToken;

		public YrSiegeChopperDeploy(Actor self, YrSiegeChopperDeployInfo info)
		{
			this.self = self;
			this.info = info;
			aircraft = self.Trait<Aircraft>();
		}

		IEnumerable<IOrderTargeter> IIssueOrder.Orders
		{
			get
			{
				yield return new DeployOrderTargeter("YrSiegeDeploy", 5,
					() => CanToggleDeploy(self) ? info.DeployCursor : info.DeployBlockedCursor);
			}
		}

		Order IIssueOrder.IssueOrder(Actor self, IOrderTargeter order, in Target target, bool queued)
		{
			if (order.OrderID == "YrSiegeDeploy")
				return new Order(order.OrderID, self, queued);

			return null;
		}

		Order IIssueDeployOrder.IssueDeployOrder(Actor self, bool queued)
		{
			return new Order("YrSiegeDeploy", self, queued);
		}

		bool IIssueDeployOrder.CanIssueDeployOrder(Actor self, bool queued) => CanToggleDeploy(self);

		bool CanToggleDeploy(Actor self)
		{
			if (IsDeployed)
				return true;

			return aircraft.CanLand(self.Location);
		}

		string IOrderVoice.VoicePhraseForOrder(Actor self, Order order)
		{
			return order.OrderString == "YrSiegeDeploy" ? info.Voice : null;
		}

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			if (order.OrderString != "YrSiegeDeploy")
				return;

			if (IsDeployed)
			{
				Undeploy(self);
				return;
			}

			if (!aircraft.CanLand(self.Location))
				return;

			if (aircraft.AtLandAltitude)
			{
				CompleteDeploy(self);
				return;
			}

			landingToDeploy = true;
			if (deployingToken == Actor.InvalidConditionToken && !string.IsNullOrEmpty(info.DeployingCondition))
				deployingToken = self.GrantCondition(info.DeployingCondition);

			self.QueueActivity(order.Queued, new Land(self));
		}

		void ITick.Tick(Actor self)
		{
			if (!landingToDeploy)
				return;

			var altitude = self.World.Map.DistanceAboveTerrain(self.CenterPosition).Length;
			if (aircraft.AtLandAltitude || altitude <= 64)
			{
				CompleteDeploy(self);
				return;
			}

			if (self.IsIdle)
			{
				// Player cancelled landing or terrain became invalid.
				landingToDeploy = false;
				if (deployingToken != Actor.InvalidConditionToken)
					deployingToken = self.RevokeCondition(deployingToken);
			}
		}

		void CompleteDeploy(Actor self)
		{
			landingToDeploy = false;
			if (deployingToken != Actor.InvalidConditionToken)
				deployingToken = self.RevokeCondition(deployingToken);

			if (deployedToken == Actor.InvalidConditionToken && !string.IsNullOrEmpty(info.DeployedCondition))
				deployedToken = self.GrantCondition(info.DeployedCondition);

			if (!string.IsNullOrEmpty(info.DeploySound))
				Game.Sound.Play(SoundType.World, info.DeploySound, self.CenterPosition);

			self.CancelActivity();
		}

		void Undeploy(Actor self)
		{
			landingToDeploy = false;
			if (deployingToken != Actor.InvalidConditionToken)
				deployingToken = self.RevokeCondition(deployingToken);

			if (deployedToken != Actor.InvalidConditionToken)
				deployedToken = self.RevokeCondition(deployedToken);

			if (!string.IsNullOrEmpty(info.UndeploySound))
				Game.Sound.Play(SoundType.World, info.UndeploySound, self.CenterPosition);

			self.QueueActivity(false, new TakeOff(self));
		}
	}
}
