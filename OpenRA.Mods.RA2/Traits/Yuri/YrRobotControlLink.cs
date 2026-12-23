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
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Marks a Robot Control Center building as actively powering Robot Tanks while its condition is met.")]
	public sealed class YrRobotControlCenterInfo : ConditionalTraitInfo
	{
		public override object Create(ActorInitializer init) => new YrRobotControlCenter(this);
	}

	public sealed class YrRobotControlCenter : ConditionalTrait<YrRobotControlCenterInfo>
	{
		public YrRobotControlCenter(YrRobotControlCenterInfo info)
			: base(info) { }
	}

	[Desc("Deactivates Robot Tanks when the owner lacks a powered Robot Control Center (Yuri's Revenge GAROBO PowersUnit=ROBO).")]
	public sealed class YrRobotControlLinkInfo : TraitInfo
	{
		[ActorReference]
		[Desc("Building actor required to keep this unit online (e.g. garobo).")]
		public readonly string ControlBuilding = "garobo";

		[GrantedConditionReference]
		[Desc("Condition granted while no powered control building is active.")]
		public readonly string OfflineCondition = "robot-offline";

		[Desc("Whether normal base power is also required to keep the unit online.")]
		public readonly bool RequireNormalPower = true;

		public override object Create(ActorInitializer init) => new YrRobotControlLink(this);
	}

	public sealed class YrRobotControlLink : INotifyCreated, ITick, INotifyOwnerChanged
	{
		readonly YrRobotControlLinkInfo info;
		int offlineToken = Actor.InvalidConditionToken;

		public bool IsOffline => offlineToken != Actor.InvalidConditionToken;

		public YrRobotControlLink(YrRobotControlLinkInfo info)
		{
			this.info = info;
		}

		void INotifyCreated.Created(Actor self)
		{
			UpdateState(self);
		}

		void INotifyOwnerChanged.OnOwnerChanged(Actor self, Player oldOwner, Player newOwner)
		{
			UpdateState(self);
		}

		void ITick.Tick(Actor self)
		{
			UpdateState(self);
		}

		public static bool ShouldBeOffline(bool hasPoweredControlBuilding, PowerState powerState, bool requireNormalPower)
		{
			if (!hasPoweredControlBuilding)
				return true;

			if (requireNormalPower && powerState != PowerState.Normal)
				return true;

			return false;
		}

		void UpdateState(Actor self)
		{
			var owner = self.Owner;
			var powerState = owner?.PlayerActor?.TraitOrDefault<PowerManager>()?.PowerState ?? PowerState.Normal;
			var hasControlBuilding = owner != null && self.World.Actors.Any(a =>
				a.Owner == owner
				&& a.IsInWorld
				&& !a.IsDead
				&& string.Equals(a.Info.Name, info.ControlBuilding, StringComparison.OrdinalIgnoreCase)
				&& a.TraitOrDefault<YrRobotControlCenter>() is { IsTraitDisabled: false });

			var offline = ShouldBeOffline(hasControlBuilding, powerState, info.RequireNormalPower);
			if (offline && offlineToken == Actor.InvalidConditionToken && !string.IsNullOrEmpty(info.OfflineCondition))
				offlineToken = self.GrantCondition(info.OfflineCondition);
			else if (!offline && offlineToken != Actor.InvalidConditionToken)
				offlineToken = self.RevokeCondition(offlineToken);
		}
	}
}
