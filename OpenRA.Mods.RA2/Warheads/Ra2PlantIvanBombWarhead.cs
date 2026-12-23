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
	public sealed class Ra2PlantIvanBombWarhead : Warhead, IRulesetLoaded<WeaponInfo>
	{
		[WeaponReference]
		public readonly string Weapon = "IvanBombDetonation";

		WeaponInfo detonation;

		void IRulesetLoaded<WeaponInfo>.RulesetLoaded(Ruleset rules, WeaponInfo info)
		{
			if (!rules.Weapons.TryGetValue(Weapon.ToLowerInvariant(), out detonation))
				throw new YamlException($"Unknown Ivan bomb detonation weapon: {Weapon}.");
		}

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			if (target.Type != TargetType.Actor || !IsValidAgainst(target.Actor, args.SourceActor))
				return;

			if (target.Actor.TraitOrDefault<Ra2IvanBomb>()?.TryPlant(target.Actor, args.SourceActor, detonation) == true)
				Game.Sound.Play(SoundType.World, "icraatta.wav", target.CenterPosition);
		}
	}
}
