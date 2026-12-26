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
using System.Linq;
using OpenRA.Graphics;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Common.Traits.Render
{
	[Desc("Renders the MuzzleSequence from the Armament trait.")]
	sealed class WithMuzzleOverlayInfo : ConditionalTraitInfo, Requires<RenderSpritesInfo>, Requires<AttackBaseInfo>, Requires<ArmamentInfo>
	{
		[Desc("Ignore the weapon position, and always draw relative to the center of the actor")]
		public readonly bool IgnoreOffset = false;

		public override object Create(ActorInitializer init) { return new WithMuzzleOverlay(init.Self, this); }
	}

	sealed class WithMuzzleOverlay : ConditionalTrait<WithMuzzleOverlayInfo>, INotifyAttack, IRender, IActiveTick
	{
		struct BarrelMuzzle
		{
			public Armament Armament;
			public Barrel Barrel;
			public AnimationWithOffset Anim;
			public bool Visible;
		}

		readonly BarrelMuzzle[] muzzles;
		int activeMuzzles;

		public WithMuzzleOverlay(Actor self, WithMuzzleOverlayInfo info)
			: base(info)
		{
			var render = self.Trait<RenderSprites>();
			var facing = self.TraitOrDefault<IFacing>();

			var armaments = self.TraitsImplementing<Armament>()
				.Where(arm => arm.Info.MuzzleSequence != null)
				.ToArray();

			var totalBarrels = 0;
			for (var i = 0; i < armaments.Length; i++)
				totalBarrels += armaments[i].Barrels.Length;

			muzzles = new BarrelMuzzle[totalBarrels];
			var idx = 0;
			foreach (var arm in armaments)
			{
				var turreted = self.TraitsImplementing<Turreted>()
					.FirstOrDefault(t => t.Name == arm.Info.Turret);

				Func<WAngle> getFacing;
				if (turreted != null)
					getFacing = () => turreted.WorldOrientation.Yaw;
				else if (facing != null)
					getFacing = () => facing.Facing;
				else
					getFacing = () => WAngle.Zero;

				foreach (var b in arm.Barrels)
				{
					var barrel = b;
					var muzzleIndex = idx;
					var muzzleFlash = new Animation(self.World, render.GetImage(self), getFacing)
					{
						IsDecoration = true
					};

					muzzles[idx] = new BarrelMuzzle
					{
						Armament = arm,
						Barrel = barrel,
						Visible = false,
						Anim = new AnimationWithOffset(muzzleFlash,
							() => info.IgnoreOffset ? WVec.Zero : arm.MuzzleOffset(self, barrel),
							() => IsTraitDisabled || !muzzles[muzzleIndex].Visible,
							p => RenderUtils.ZOffsetFromCenter(self, p, 2))
					};
					idx++;
				}
			}
		}

		void INotifyAttack.Attacking(Actor self, in Target target, Armament a, Barrel barrel)
		{
			if (a == null || barrel == null)
				return;

			for (var i = 0; i < muzzles.Length; i++)
			{
				if (muzzles[i].Armament == a && muzzles[i].Barrel == barrel)
				{
					var muzzleIndex = i;
					if (!muzzles[muzzleIndex].Visible)
					{
						muzzles[muzzleIndex].Visible = true;
						activeMuzzles++;
						self.World.AddActiveTick(self, this);
					}

					muzzles[muzzleIndex].Anim.Animation.PlayThen(a.Info.MuzzleSequence, () =>
					{
						if (muzzles[muzzleIndex].Visible)
						{
							muzzles[muzzleIndex].Visible = false;
							if (--activeMuzzles <= 0)
							{
								activeMuzzles = 0;
								self.World.RemoveActiveTick(this);
							}
						}
					});
					return;
				}
			}
		}

		void INotifyAttack.PreparingAttack(Actor self, in Target target, Armament a, Barrel barrel) { }

		IEnumerable<IRenderable> IRender.Render(Actor self, WorldRenderer wr)
		{
			if (activeMuzzles == 0)
				yield break;

			for (var i = 0; i < muzzles.Length; i++)
			{
				if (!muzzles[i].Visible)
					continue;

				var anim = muzzles[i].Anim;
				if (anim.DisableFunc != null && anim.DisableFunc())
					continue;

				var palette = wr.Palette(muzzles[i].Armament.Info.MuzzlePalette);
				foreach (var r in anim.Render(self, palette))
					yield return r;
			}
		}

		IEnumerable<Rectangle> IRender.ScreenBounds(Actor self, WorldRenderer wr)
		{
			// Muzzle flashes don't contribute to actor bounds
			yield break;
		}

		void IActiveTick.ActiveTick(Actor self)
		{
			if (activeMuzzles == 0)
			{
				self.World.RemoveActiveTick(this);
				return;
			}

			for (var i = 0; i < muzzles.Length; i++)
				if (muzzles[i].Visible)
					muzzles[i].Anim.Animation.Tick();
		}
	}
}
