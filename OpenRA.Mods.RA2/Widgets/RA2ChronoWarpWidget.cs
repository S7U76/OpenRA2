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
using OpenRA.Graphics;
using OpenRA.Mods.RA2.Campaign;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets
{
	public sealed class RA2ChronoWarpWidget : Widget
	{
		readonly RA2CampaignEngine campaign;

		[ObjectCreator.UseCtor]
		public RA2ChronoWarpWidget(World world)
		{
			campaign = world.WorldActor.TraitOrDefault<RA2CampaignEngine>();
			IgnoreMouseOver = true;
		}

		public override string GetCursor(int2 pos) => null;

		public override void Draw()
		{
			if (campaign == null || campaign.ChronoScreenEffectRemainingTicks <= 0 || campaign.ChronoScreenEffectTotalTicks <= 0)
				return;

			var cr = Game.Renderer?.RgbaColorRenderer;
			if (cr == null)
				return;

			var res = Game.Renderer.Resolution;
			var w = (float)res.Width;
			var h = (float)res.Height;
			if (w <= 0 || h <= 0)
				return;

			var total = (float)campaign.ChronoScreenEffectTotalTicks;
			var remaining = (float)campaign.ChronoScreenEffectRemainingTicks;
			var progress = Math.Clamp(1f - remaining / total, 0f, 1f);

			// The live framebuffer distortion (circular lens-bubbles + spacetime ripples) is rendered
			// directly over the world viewport by Ra2ChronoScreenWarpEffect (IWorldPixelBlendRenderable).
			// Here we only add a brief, soft ice-white/blue peak flash as the time-shift locks in.
			if (progress >= 0.08f && progress <= 0.30f)
			{
				var flashT = 1f - Math.Abs(progress - 0.17f) / 0.13f;
				var flashAlpha = (int)Math.Clamp(72f * Math.Max(0f, flashT), 0f, 255f);
				if (flashAlpha > 0)
					cr.FillRect(new float3(0, 0, 0), new float3(w, h, 0), Color.FromArgb(flashAlpha, 185, 232, 255));
			}
		}
	}
}
