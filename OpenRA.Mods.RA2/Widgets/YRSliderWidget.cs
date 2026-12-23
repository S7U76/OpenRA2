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

using OpenRA.Mods.Common.Widgets;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets
{
	public class YRSliderWidget : SliderWidget
	{
		public int ThumbWidth = 5;

		protected override float ValueFromPx(int x)
		{
			return MinimumValue + (MaximumValue - MinimumValue) * (x - ThumbWidth / 2f) / (Bounds.Width - ThumbWidth);
		}

		public override void Draw()
		{
			UpdateValue(GetValue());
			WidgetUtils.DrawPanel(Track, RenderBounds);
			var fraction = (Value - MinimumValue) / (MaximumValue - MinimumValue);
			var x = RenderBounds.X + (int)((Bounds.Width - ThumbWidth) * fraction);
			ButtonWidget.DrawBackground(Thumb, new Rectangle(x, RenderBounds.Y, ThumbWidth, Bounds.Height),
				IsDisabled(), isMoving, Ui.MouseOverWidget == this, false);
		}
	}
}
