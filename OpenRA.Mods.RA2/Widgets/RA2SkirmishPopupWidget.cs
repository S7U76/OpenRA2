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

using OpenRA.Graphics;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets
{
	public class RA2SkirmishPopupWidget : RA2BattleScrollPanelWidget
	{
		readonly CachedTransform<Rectangle, Sprite> backdrop = new(bounds =>
		{
			var background = ChromeProvider.GetImage("ra2-skirmish", "background");
			return new Sprite(background.Sheet, bounds, background.Channel);
		});

		[ObjectCreator.UseCtor]
		public RA2SkirmishPopupWidget(ModData modData) : base(modData) { }

		public override void DrawOuter()
		{
			if (!IsVisible())
				return;

			// The original list shows the underlying art while covering the controls below it.
			var origin = RenderOrigin - Ui.Root.Get("SERVER_LOBBY").RenderOrigin;
			WidgetUtils.DrawSprite(backdrop.Update(new Rectangle(origin, Bounds.Size)), RenderOrigin);
			ScrollBar = ContentHeight > Bounds.Height ? ScrollBar.Right : ScrollBar.Hidden;
			base.DrawOuter();
		}
	}
}
