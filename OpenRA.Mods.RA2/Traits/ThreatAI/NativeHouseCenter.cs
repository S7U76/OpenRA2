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

namespace OpenRA.Mods.RA2.Traits
{
	public static class NativeHouseCenter
	{
		public readonly struct Building
		{
			public readonly JumpjetPosition Position;
			public readonly int Cost;
			public Building(JumpjetPosition position, int cost) { Position = position; Cost = cost; }
		}

		// HouseClass: cost-weighted building center, followed by the original bounded cell search.
		public static JumpjetPosition Calculate(IEnumerable<Building> buildings, int frame, int searchLimit,
			Func<JumpjetPosition, bool> canEnter, Func<JumpjetPosition, bool> preferred)
		{
			var x = 0; var y = 0; var total = 0;
			foreach (var building in buildings)
			{
				var weight = building.Cost / 1000 + 1;
				if (weight <= 0) continue;
				x = unchecked(x + building.Position.X * weight);
				y = unchecked(y + building.Position.Y * weight);
				total = unchecked(total + weight);
			}
			if (total <= 0) return new JumpjetPosition(0, 0, 0);
			var center = new JumpjetPosition(x / total, y / total, 0);
			return JumpjetCellPosition.Nearby(center, frame, searchLimit, canEnter, preferred)
				?? new JumpjetPosition(128, 128, 0);
		}
	}
}
