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

using System.Linq;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Yuri's Revenge Force Shield support power: shields allied buildings in the footprint while triggering a temporary base power outage.")]
	public class YrForceShieldPowerInfo : GrantExternalConditionPowerInfo
	{
		[Desc("Duration (in ticks) of the player's base power outage triggered upon activating Force Shield.")]
		public readonly int PowerOutageDuration = 500;

		[Desc("Optional sprite image played at the target when Force Shield is invoked.")]
		public readonly string EffectImage = null;

		[SequenceReference(nameof(EffectImage), allowNullImage: true)]
		public readonly string EffectSequence = null;

		[PaletteReference]
		public readonly string EffectPalette = "effect";

		public override object Create(ActorInitializer init) => new YrForceShieldPower(init.Self, this);
	}

	public class YrForceShieldPower : GrantExternalConditionPower
	{
		readonly YrForceShieldPowerInfo fsInfo;

		public YrForceShieldPower(Actor self, YrForceShieldPowerInfo info)
			: base(self, info)
		{
			fsInfo = info;
		}

		public override void Activate(Actor self, Order order, SupportPowerManager manager)
		{
			var targetCell = self.World.Map.CellContaining(order.Target.CenterPosition);
			var shieldedPositions = UnitsInRange(targetCell).Select(a => a.CenterPosition).ToArray();

			base.Activate(self, order, manager);

			if (!string.IsNullOrEmpty(fsInfo.EffectImage) && !string.IsNullOrEmpty(fsInfo.EffectSequence))
			{
				if (shieldedPositions.Length > 0)
				{
					self.World.AddFrameEndTask(w =>
					{
						foreach (var pos in shieldedPositions)
							w.Add(new SpriteEffect(pos, w, fsInfo.EffectImage, fsInfo.EffectSequence, fsInfo.EffectPalette));
					});
				}
				else
				{
					var pos = order.Target.CenterPosition;
					self.World.AddFrameEndTask(w => w.Add(new SpriteEffect(pos, w, fsInfo.EffectImage, fsInfo.EffectSequence, fsInfo.EffectPalette)));
				}
			}

			if (fsInfo.PowerOutageDuration > 0)
				self.Owner.PlayerActor.TraitOrDefault<PowerManager>()?.TriggerPowerOutage(fsInfo.PowerOutageDuration);
		}
	}
}
