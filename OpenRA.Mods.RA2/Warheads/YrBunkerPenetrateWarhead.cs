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
using OpenRA.GameRules;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Warheads
{
	[Desc("Implements Yuri's Revenge PenetratesBunker=yes: damages garrisoned units inside bunkers/tank bunkers directly.")]
	public class YrBunkerPenetrateWarhead : Warhead
	{
		[Desc("Damage inflicted directly to passengers housed inside matching bunker actors.")]
		public readonly int Damage = 150;

		[Desc("Radius around impact to look for bunkers.")]
		public readonly WDist Spread = new(512);

		[Desc("Bunker actor IDs whose housed passengers are penetrated by this warhead.")]
		public readonly HashSet<string> BunkerActors = new() { "nabnkr", "natbnk" };

		[Desc("Damage types applied to penetrated passengers.")]
		public readonly BitSet<DamageType> DamageTypes = default;

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			if (target.Type == TargetType.Invalid)
				return;

			var firedBy = args.SourceActor;
			if (firedBy == null || firedBy.World == null)
				return;

			var pos = target.CenterPosition;
			var actors = firedBy.World.FindActorsInCircle(pos, Spread);
			foreach (var bunker in actors)
			{
				if (bunker.IsDead || !bunker.IsInWorld || !IsValidTarget(bunker.GetEnabledTargetTypes()))
					continue;

				if (!BunkerActors.Contains(bunker.Info.Name))
					continue;

				if (!IsValidAgainst(bunker, firedBy))
					continue;

				var cargo = bunker.TraitOrDefault<Cargo>();
				if (cargo == null || cargo.PassengerCount == 0)
					continue;

				foreach (var pax in cargo.Passengers.ToArray())
				{
					if (pax.IsDead || pax.Disposed)
						continue;

					pax.InflictDamage(firedBy, new Damage(Damage, DamageTypes));
				}
			}
		}
	}
}
