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

using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("RA2 1.006 per-weapon DecloakToFire=yes support (e.g. Giant Squid decloaks on SquidPunch/SquidPunchE while staying cloaked on SquidGrab/SquidGrabE).")]
	public sealed class Ra2DecloakOnArmamentInfo : TraitInfo, Requires<CloakInfo>
	{
		[Desc("Armament names that force the unit to uncloak when fired.")]
		public readonly string[] Armaments = System.Array.Empty<string>();

		public override object Create(ActorInitializer init) => new Ra2DecloakOnArmament(init.Self, this);
	}

	public sealed class Ra2DecloakOnArmament : INotifyAttack
	{
		readonly Ra2DecloakOnArmamentInfo info;
		readonly Cloak cloak;

		public Ra2DecloakOnArmament(Actor self, Ra2DecloakOnArmamentInfo info)
		{
			this.info = info;
			cloak = self.Trait<Cloak>();
		}

		void INotifyAttack.PreparingAttack(Actor self, in Target target, Armament a, Barrel barrel) { }

		void INotifyAttack.Attacking(Actor self, in Target target, Armament a, Barrel barrel)
		{
			if (info.Armaments.Contains(a.Info.Name))
				cloak.Uncloak();
		}
	}
}
