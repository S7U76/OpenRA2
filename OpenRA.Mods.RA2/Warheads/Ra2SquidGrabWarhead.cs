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

using OpenRA.GameRules;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Warheads
{
	[Desc("RA2 1.006 ParasitePlus warhead: attaches a Giant Squid to a naval victim on water.")]
	public sealed class Ra2SquidGrabWarhead : Warhead
	{
		[Desc("Damage dealt per grapple crush cycle (RA2 SquidGrab=15, SquidGrabE=40).")]
		public readonly int Damage = 15;

		[Desc("Weapon ROF in frames used for 3*ROF stun cooldown when knocked off (RA2 SquidGrab ROF=99).")]
		public readonly int RofFrames = 99;

		[Desc("Instantly drags the ship under in Red health (or Yellow when Elite) (RA2 ParasitePlus Culling=yes).")]
		public readonly bool Culling = true;

		[Desc("True on SquidGrabE so Yellow health triggers instant Culling.")]
		public readonly bool IsElite = false;

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			var firedBy = args.SourceActor;
			if (firedBy == null || firedBy.IsDead || !firedBy.IsInWorld)
				return;

			Actor victimActor = null;
			if (target.Type == TargetType.Actor && target.Actor != null && !target.Actor.IsDead)
				victimActor = target.Actor;
			else if (target.Type != TargetType.Invalid)
			{
				foreach (var a in firedBy.World.FindActorsInCircle(target.CenterPosition, new WDist(768)))
				{
					if (!a.IsDead && a != firedBy && IsValidAgainst(a, firedBy) && a.TraitOrDefault<Ra2SquidParasiteVictim>() != null)
					{
						victimActor = a;
						break;
					}
				}
			}

			if (victimActor == null || !IsValidAgainst(victimActor, firedBy))
				return;

			var victim = victimActor.TraitOrDefault<Ra2SquidParasiteVictim>();
			victim?.TryAttach(victimActor, firedBy, Damage, RofFrames, Culling, IsElite);
		}
	}
}
