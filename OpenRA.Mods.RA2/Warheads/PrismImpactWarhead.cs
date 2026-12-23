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
using System.Linq;
using OpenRA.GameRules;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Traits;
using Util = OpenRA.Mods.Common.Util;

namespace OpenRA.Mods.RA2.Warheads
{
	[Desc("Selects the original CometWH AnimList by damage, rather than a random generic explosion.")]
	public sealed class PrismImpactWarhead : Warhead
	{
		[SequenceReference("Image")]
		public readonly string[] AnimList = Array.Empty<string>();
		public readonly string Image = "explosion";

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			var damage = args.Weapon.Warheads.OfType<DamageWarhead>().First().Damage;
			damage = Util.ApplyPercentageModifiers(damage, args.DamageModifiers);
			if (damage <= 0 || AnimList.Length == 0)
				return;

			var sequence = AnimList[Ra2PrismMath.ImpactAnimation(damage, AnimList.Length)];
			var position = args.ImpactPosition;
			// Every CometWH animation has Translucent=yes in the original art.ini.
			args.SourceActor.World.AddFrameEndTask(w => w.Add(new SpriteEffect(position, w, Image, sequence, "effect50alpha")));
		}
	}
}
