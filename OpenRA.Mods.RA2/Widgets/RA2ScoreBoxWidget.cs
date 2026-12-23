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

using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets
{
	public class RA2ScoreBoxWidget : Widget
	{
		public Color FillColor = Color.FromArgb(204, 10, 2, 4);
		public Color BorderColor = Color.FromArgb(255, 139, 30, 36);
		public int BorderWidth = 1;

		public RA2ScoreBoxWidget()
		{
			IgnoreMouseOver = true;
		}

		protected RA2ScoreBoxWidget(RA2ScoreBoxWidget other)
			: base(other)
		{
			FillColor = other.FillColor;
			BorderColor = other.BorderColor;
			BorderWidth = other.BorderWidth;
		}

		public override Widget Clone()
		{
			return new RA2ScoreBoxWidget(this);
		}

		public override void Draw()
		{
			var cr = Game.Renderer.RgbaColorRenderer;
			var rb = RenderBounds;
			var tl = new float2(rb.Left, rb.Top);
			var br = new float2(rb.Right, rb.Bottom);

			if (FillColor.A > 0)
				cr.FillRect(tl, br, FillColor);

			if (BorderWidth > 0 && BorderColor.A > 0)
				cr.DrawRect(tl, br, BorderWidth, BorderColor);
		}
	}
}
