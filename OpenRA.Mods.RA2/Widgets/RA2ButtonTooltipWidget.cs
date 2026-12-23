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
using OpenRA.Mods.Common.Widgets;
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets
{
	public class RA2ButtonTooltipWidget : Widget
	{
		readonly Func<string> getText;
		string text;

		[ObjectCreator.UseCtor]
		public RA2ButtonTooltipWidget(TooltipContainerWidget tooltipContainer, Func<string> getText)
		{
			this.getText = getText;
			IsVisible = () => !string.IsNullOrEmpty(this.getText?.Invoke());

			tooltipContainer.BeforeRender = () =>
			{
				text = this.getText?.Invoke();
				if (string.IsNullOrEmpty(text))
					return;

				var size = RA2Tooltip.Measure(text);
				Bounds.Width = size.X;
				Bounds.Height = size.Y;
			};
		}

		public override void Draw()
		{
			if (!string.IsNullOrEmpty(text))
				RA2Tooltip.Draw(text, RenderOrigin);
		}

		public override bool EventBoundsContains(int2 location) => false;
	}
}
