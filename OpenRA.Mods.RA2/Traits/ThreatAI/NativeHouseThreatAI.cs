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

namespace OpenRA.Mods.RA2.Traits
{
	// Only the record writes; no production, AI orders, or host world RNG.
	public sealed class NativeHouseThreatAI
	{
		public readonly struct House
		{
			public readonly JumpjetPosition Center;
			public readonly bool Human, Passive, Defeated;
			public House(JumpjetPosition center, bool human = false, bool passive = false, bool defeated = false)
			{
				Center = center; Human = human; Passive = passive; Defeated = defeated;
			}
		}

		public int NextPoll { get; private set; }
		public void Restore(int nextPoll) { NextPoll = nextPoll; }

		public bool Tick(int frame, int owner, House[] houses, NativeThreatRecords records,
			NativeHouseRandom random, Func<int, bool> eligible)
		{
			var mine = houses[owner];
			if (mine.Human || mine.Passive || frame < NextPoll) return false;
			if (records.Preferred < 0 && (mine.Center.X != 0 || mine.Center.Y != 0 || mine.Center.Z != 0))
			{
				var closest = -1;
				var distance = int.MaxValue;
				for (var i = 0; i < houses.Length; i++)
				{
					if (i == owner || houses[i].Passive || houses[i].Defeated) continue;
					var other = houses[i].Center;
					var x = (long)other.X - mine.Center.X;
					var y = (long)other.Y - mine.Center.Y;
					var z = (long)other.Z - mine.Center.Z;
					var next = Distance((ulong)(x * x + y * y + z * z));
					if (next < distance) { distance = next; closest = i; }
				}
				if (closest >= 0) records.Add(closest, 1, eligible);
			}
			if (records.Preferred >= 0 && houses[records.Preferred].Defeated)
				records.ClearDefeated(records.Preferred);
			NextPoll = unchecked(frame + random.NextHouseInterval());
			return true;
		}

		static int Distance(ulong squared)
		{
			ulong low = 0, high = uint.MaxValue;
			while (low < high)
			{
				var middle = (low + high + 1) >> 1;
				if (middle * middle <= squared) low = middle;
				else high = middle - 1;
			}
			return (int)low;
		}
	}
}
