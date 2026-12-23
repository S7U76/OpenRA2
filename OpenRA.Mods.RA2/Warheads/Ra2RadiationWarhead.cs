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
	public sealed class Ra2RadiationWarhead : Warhead
	{
		public readonly int CellSpread = 5;
		public readonly int RadLevel = 500;

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			if (target.Type == TargetType.Invalid || RadLevel <= 0)
				return;

			var world = args.SourceActor.World;
			var position = target.CenterPosition;
			world.WorldActor.Trait<Ra2NuclearRadiation>().Add(position, CellSpread, RadLevel);
			world.WorldActor.Trait<Ra2RadiationLight>().Add(position, RadLevel, CellSpread * 256 + 128);
		}
	}
}
