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
using OpenRA.Mods.Common.Widgets;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets
{
	public class RA2ProductionTypeButtonWidget : ProductionTypeButtonWidget
	{
		readonly World world;
		bool flashOn;
		int nextFlashTick;

		[ObjectCreator.UseCtor]
		public RA2ProductionTypeButtonWidget(ModData modData, World world)
			: base(modData, world)
		{
			this.world = world;
			var side = RA2IngameFrameWidget.ResolveFactionSuffix(world, "buildings-button-");
			var panelImages = ChromeProvider.TryGetPanelImages("buildings-button-" + side);
			if (panelImages != null && panelImages.Length > 4 && panelImages[4] != null)
				panelImages[4].Sheet.GetTexture().ScaleFilter = TextureScaleFilter.Nearest;
		}

		protected RA2ProductionTypeButtonWidget(RA2ProductionTypeButtonWidget other)
			: base(other)
		{
			world = other.world;
		}

		public override Widget Clone() { return new RA2ProductionTypeButtonWidget(this); }

		public override void Tick()
		{
			base.Tick();
			// RA2's StripClass only flashes completed buildings and ready support powers.
			if (IsDisabled() || (ProductionGroup != "Building" && ProductionGroup != "Support")
				|| !Get<ImageWidget>("ICON").GetImageName().EndsWith("-alert", StringComparison.Ordinal))
			{
				flashOn = false;
				nextFlashTick = 0;
				return;
			}

			var frame = world.WorldTick;
			if (nextFlashTick == 0)
			{
				// ShapeButton::StartFlash(10, 10 - Frame % 10, next boundary's parity), then TickFlash.
				var alignment = 10 - frame % 10;
				flashOn = ((frame + alignment) / 10 & 1) == 0;
				nextFlashTick = frame + 10 + alignment - 1;
			}

			if (frame < nextFlashTick)
				return;

			var transitions = 1 + (frame - nextFlashTick) / 10;
			if ((transitions & 1) != 0)
				flashOn = !flashOn;
			nextFlashTick += transitions * 10;
		}

		public override void DrawBackground(Rectangle rect, bool disabled, bool pressed, bool hover, bool highlighted)
		{
			if (disabled || !flashOn)
				base.DrawBackground(rect, disabled, pressed, hover, highlighted);
			else
				// The original flash frames are 3 (unselected) and 4 (identical to normal frame 0).
				base.DrawBackground(rect, false, !highlighted, false, false);
		}
	}
}
