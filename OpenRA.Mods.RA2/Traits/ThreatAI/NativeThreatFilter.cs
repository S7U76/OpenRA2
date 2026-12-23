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

namespace OpenRA.Mods.RA2.Traits
{
	// armed ordinary Rocketeer, multiplayer, no disguise or special capture/wall flags.
	internal static class NativeThreatFilter
	{
		internal readonly struct State
		{
			internal int Kind { get; init; }
			internal int FireError { get; init; }
			internal int HP { get; init; }
			internal int Mask { get; init; }
			internal int Radius { get; init; }
			internal bool Limbo { get; init; }
			internal bool OnMap { get; init; }
			internal bool DeadMission { get; init; }
			internal bool Allied { get; init; }
			internal bool LegalTarget { get; init; }
			internal bool Insignificant { get; init; }
			internal bool Passive { get; init; }
			internal bool IgnoredBuilding { get; init; }
			internal bool InAir { get; init; }
			internal bool Human { get; init; }
			internal bool TargetWeapon { get; init; }
			internal int TargetThreatPosed { get; init; }
			internal bool WeaponRange { get; init; }
			internal bool BridgeFrom { get; init; }
			internal bool BridgeTarget { get; init; }
			internal bool OnBridgeFrom { get; init; }
			internal bool OnBridgeTarget { get; init; }
			internal JumpjetPosition From { get; init; }
			internal JumpjetPosition Position { get; init; }
		}

		internal static bool Accept(in State s)
		{
			if (s.FireError == 5 || s.Limbo || s.HP == 0 || !s.OnMap || s.DeadMission || s.Allied) return false;
			if (s.Radius > 0 && !RocketeerWeaponRange.Contains(s.From, s.Position, s.Radius)) return false;
			if (s.Radius == 0 && !s.WeaponRange) return false;
			if (s.Kind == 6 && s.IgnoredBuilding) return false;
			if ((s.Mask & (1 << s.Kind)) == 0 && ((s.Mask & 2) == 0 || !s.InAir)) return false;
			if (!s.LegalTarget || s.Passive || (s.Insignificant && s.Kind != 6)) return false;
			if (s.Human && s.Kind == 6 && !s.InAir && (!s.TargetWeapon || s.TargetThreatPosed == 0)) return false;
			return !s.BridgeFrom || !s.BridgeTarget || s.OnBridgeFrom == s.OnBridgeTarget;
		}
	}
}
