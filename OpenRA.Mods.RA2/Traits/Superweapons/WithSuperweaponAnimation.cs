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
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Traits.Render;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Plays the RA2 superweapon opening, charged loop and closing animations.")]
	public class WithSuperweaponAnimationInfo : ConditionalTraitInfo, Requires<WithSpriteBodyInfo>
	{
		public readonly string Body = "body";

		[SequenceReference]
		public readonly string OpeningSequence = "opening";

		[SequenceReference]
		public readonly string ReadySequence = "ready";

		[SequenceReference]
		public readonly string ClosingSequence = "closing";

		public readonly string OpeningSound = null;

		public override object Create(ActorInitializer init) { return new WithSuperweaponAnimation(init.Self, this); }
	}

	public class WithSuperweaponAnimation : ConditionalTrait<WithSuperweaponAnimationInfo>, ITick, INotifySupportPower
	{
		readonly WithSpriteBody body;
		SupportPower[] powers;
		Player cachedOwner;
		SupportPowerManager cachedManager;
		bool charged;
		bool closing;

		public WithSuperweaponAnimation(Actor self, WithSuperweaponAnimationInfo info)
			: base(info)
		{
			body = self.TraitsImplementing<WithSpriteBody>().Single(b => b.Info.Name == info.Body);
		}

		protected override void Created(Actor self)
		{
			base.Created(self);
			powers = self.TraitsImplementing<SupportPower>().ToArray();
		}

		void ITick.Tick(Actor self)
		{
			if (IsTraitDisabled || body.IsTraitDisabled || closing)
				return;

			var owner = self.Owner;
			if (cachedOwner != owner)
			{
				cachedOwner = owner;
				cachedManager = owner.PlayerActor.Trait<SupportPowerManager>();
			}

			var power = cachedManager.GetFirstEnabledPowerForActor(self, powers);
			// RA2: remaining frames / 900 <= ChargedAnimTime (1 minute).
			// The original float comparison first passes at 899 frames.
			var approachingReady = power != null && power.RemainingTicks < 900;
			if (approachingReady == charged)
				return;

			if (approachingReady)
			{
				charged = true;
				Game.Sound.Play(SoundType.World, Info.OpeningSound, self.CenterPosition);
				body.PlayCustomAnimation(self, Info.OpeningSequence,
					() => body.PlayCustomAnimationRepeating(self, Info.ReadySequence));
			}
			else
				Close(self);
		}

		void Close(Actor self)
		{
			charged = false;
			closing = true;
			body.PlayCustomAnimation(self, Info.ClosingSequence, () => closing = false);
		}

		void INotifySupportPower.Charged(Actor self) { }

		void INotifySupportPower.Activated(Actor self)
		{
			if (!IsTraitDisabled && !body.IsTraitDisabled)
				Close(self);
		}

		protected override void TraitDisabled(Actor self)
		{
			charged = closing = false;
			body.CancelCustomAnimation(self);
		}
	}
}
