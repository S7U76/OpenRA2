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
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Grants immunity to damage from owned actors of the same actor type (RA2 TypeImmune=yes).")]
	public class TypeImmuneDamageMultiplierInfo : ConditionalTraitInfo
	{
		public override object Create(ActorInitializer init) => new TypeImmuneDamageMultiplier(init.Self, this);
	}

	public class TypeImmuneDamageMultiplier : ConditionalTrait<TypeImmuneDamageMultiplierInfo>, IDamageModifier
	{
		readonly Actor self;

		public TypeImmuneDamageMultiplier(Actor self, TypeImmuneDamageMultiplierInfo info)
			: base(info)
		{
			this.self = self;
		}

		public int GetDamageModifier(Actor attacker, Damage damage)
		{
			if (IsTraitDisabled || attacker == null || attacker.Disposed)
				return 100;

			if (attacker.Owner == self.Owner && string.Equals(attacker.Info.Name, self.Info.Name, StringComparison.OrdinalIgnoreCase))
				return 0;

			return 100;
		}
	}
}
