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

using System.Collections.Generic;
using OpenRA.Effects;
using OpenRA.Graphics;

namespace OpenRA.Mods.RA2.Effects
{
	public sealed class RA2CampaignAnimEffect : IEffect, IEffectAboveWorld
	{
		readonly World world;
		readonly WPos pos;
		readonly string palette;
		readonly Animation anim;
		readonly string sequence;
		int remainingLoops;

		public RA2CampaignAnimEffect(World world, WPos pos, string image, string sequence, string palette, int loopCount = 2)
		{
			this.world = world;
			this.pos = pos;
			this.palette = palette;
			this.sequence = sequence;
			remainingLoops = loopCount > 0 ? loopCount : 1;
			anim = new Animation(world, image);
			PlayNextLoop();
		}

		void PlayNextLoop()
		{
			remainingLoops--;
			if (remainingLoops > 0)
				anim.PlayThen(sequence, PlayNextLoop);
			else
				anim.PlayThen(sequence, () => world.AddFrameEndTask(w => w.Remove(this)));
		}

		void IEffect.Tick(World world)
		{
			anim.Tick();
		}

		IEnumerable<IRenderable> IEffect.Render(WorldRenderer wr)
		{
			return SpriteRenderable.None;
		}

		IEnumerable<IRenderable> IEffectAboveWorld.RenderAboveWorld(WorldRenderer wr)
		{
			if (world.ShroudObscures(pos))
				return SpriteRenderable.None;

			return anim.Render(pos, wr.Palette(palette));
		}
	}
}
