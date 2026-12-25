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
	[Desc("Engages Ra2TemporalTarget on the impacted actor instead of dealing conventional HP damage.")]
	public class Ra2TemporalWarhead : Warhead
	{
		[Desc("Warp points subtracted per tick while this attacker holds its temporal beam on the target.")]
		public readonly int WarpPower = 8;

		[Desc("Fallback radius used when impacting a terrain cell near a target.")]
		public readonly WDist Spread = new(64);

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			var firedBy = args.SourceActor;
			if (firedBy == null || firedBy.IsDead || firedBy.Disposed)
				return;

			Actor victim = null;
			if (target.Type == TargetType.Actor && target.Actor != null && !target.Actor.IsDead && !target.Actor.Disposed)
			{
				victim = target.Actor;
			}
			else if (target.Type != TargetType.Invalid)
			{
				var pos = target.CenterPosition;
				foreach (var candidate in firedBy.World.FindActorsInCircle(pos, Spread))
				{
					if (candidate == firedBy || candidate.IsDead || candidate.Disposed)
						continue;

					if (IsValidAgainst(candidate, firedBy) && candidate.TraitOrDefault<Ra2TemporalTarget>() != null)
					{
						victim = candidate;
						break;
					}
				}
			}

			if (victim == null || !IsValidAgainst(victim, firedBy))
				return;

			victim.TraitOrDefault<Ra2TemporalTarget>()?.Engage(victim, firedBy, WarpPower);
		}
	}
}
