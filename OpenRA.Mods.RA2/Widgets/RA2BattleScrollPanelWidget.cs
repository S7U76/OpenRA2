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

namespace OpenRA.Mods.RA2.Widgets
{
	// Retain OpenRA's wheel, drag and scrolling behavior; draw the retail PCX arrows.
	public class RA2BattleScrollPanelWidget : ScrollPanelWidget
	{
		// Network lobby chat uses the same marker buttons as the lobby dropdowns.
		public bool MatchLobbyMarkers;

		[ObjectCreator.UseCtor]
		public RA2BattleScrollPanelWidget(ModData modData) : base(modData) { }

		public override void DrawOuter()
		{
			base.DrawOuter();
			if (!IsVisible() || ScrollBar == ScrollBar.Hidden)
				return;

			if (MatchLobbyMarkers)
			{
				var upMarker = upPressed && !upDisabled ? "marker-up-pressed" : "marker-up";
				var downMarker = downPressed && !downDisabled ? "marker-pressed" : "marker";
				WidgetUtils.DrawSprite(ChromeProvider.GetImage("ra2-skirmish", upMarker), new int2(upButtonRect.X - 1, upButtonRect.Y - 1));
				WidgetUtils.DrawSprite(ChromeProvider.GetImage("ra2-skirmish", downMarker), new int2(downButtonRect.X - 1, downButtonRect.Bottom - 21));
				return;
			}

			var up = upDisabled ? "up-disabled" : upPressed ? "up-pressed" : "up";
			var down = downDisabled ? "down-disabled" : downPressed ? "down-pressed" : "down";
			WidgetUtils.DrawSprite(ChromeProvider.GetImage("ra2-battle-arrows", up), new int2(upButtonRect.X + 1, upButtonRect.Y));
			WidgetUtils.DrawSprite(ChromeProvider.GetImage("ra2-battle-arrows", down), new int2(downButtonRect.X + 1, downButtonRect.Bottom - 22));
		}
	}
}
