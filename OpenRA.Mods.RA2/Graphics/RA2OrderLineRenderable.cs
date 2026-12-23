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
using OpenRA.Primitives;

namespace OpenRA.Mods.RA2.Graphics
{
	sealed class RA2OrderLineRenderable : IRenderable, IFinalizedRenderable
	{
		readonly WPos end;
		readonly Color color;

		public RA2OrderLineRenderable(WPos start, WPos end, Color color)
		{
			Pos = start;
			this.end = end;
			this.color = color;
		}

		public WPos Pos { get; }
		public int ZOffset => 0;
		public bool IsDecoration => true;
		public IRenderable WithZOffset(int offset) => this;
		public IRenderable OffsetBy(in WVec offset) => new RA2OrderLineRenderable(Pos + offset, end + offset, color);
		public IRenderable AsDecoration() => this;
		public IFinalizedRenderable PrepareRender(WorldRenderer wr) => this;
		public Rectangle ScreenBounds(WorldRenderer wr) => Rectangle.Empty;
		public void RenderDebugGeometry(WorldRenderer wr) { }

		public void Render(WorldRenderer wr)
		{
			var view = wr.Viewport;
			var visible = view.VisibleWorldRectangle;
			var tl = view.WorldToViewPx(visible.TopLeft);
			var br = view.WorldToViewPx(visible.BottomRight);
			var bounds = Rectangle.FromLTRB(tl.X, tl.Y, br.X, br.Y);
			var a = view.WorldToViewPx(wr.ScreenPxPosition(Pos));
			var b = view.WorldToViewPx(wr.ScreenPxPosition(end));
			var renderer = Game.Renderer.RgbaColorRenderer;

			// two filled 3x3 markers and a clipped, solid one-pixel line.
			Fill(renderer, Rectangle.Intersect(bounds, new Rectangle(a.X - 2, a.Y - 2, 3, 3)));
			Fill(renderer, Rectangle.Intersect(bounds, new Rectangle(b.X - 2, b.Y - 2, 3, 3)));
			if (!Clip(bounds, ref a, ref b))
				return;

			if (a.X == b.X || a.Y == b.Y)
			{
				Fill(renderer, Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X) + 1, Math.Max(a.Y, b.Y) + 1));
				return;
			}

			// Single clipped 1px quad instead of per-pixel 1x1 FillRect quads (avoids frame drops on large selections).
			renderer.DrawLine(new float3(a.X, a.Y, 0), new float3(b.X, b.Y, 0), 1f, color);
		}

		void Fill(RgbaColorRenderer renderer, Rectangle rect)
		{
			if (rect.Width > 0 && rect.Height > 0)
				renderer.FillRect(rect.TopLeft, rect.BottomRight, color);
		}

		// clips against the inclusive right and bottom pixels before rasterization.
		static bool Clip(Rectangle bounds, ref int2 a, ref int2 b)
		{
			if (bounds.Width <= 0 || bounds.Height <= 0)
				return false;

			var x1 = (double)a.X;
			var y1 = (double)a.Y;
			var x2 = (double)b.X;
			var y2 = (double)b.Y;
			var dx = x2 - x1;
			var dy = y2 - y1;
			var right = bounds.Right - 1;
			var bottom = bounds.Bottom - 1;
			int Outcode(double x, double y) => (x < bounds.Left ? 1 : x > right ? 2 : 0) | (y < bounds.Top ? 8 : y > bottom ? 4 : 0);

			while (true)
			{
				var code1 = Outcode(x1, y1);
				var code2 = Outcode(x2, y2);
				if ((code1 & code2) != 0)
					return false;
				if ((code1 | code2) == 0)
				{
					a = new int2((int)x1, (int)y1);
					b = new int2((int)x2, (int)y2);
					return true;
				}

				var code = code1 != 0 ? code1 : code2;
				double x, y;
				if ((code & 12) != 0)
				{
					y = (code & 8) != 0 ? bounds.Top : bottom;
					x = x1 + (y - y1) * (dx / dy);
				}
				else
				{
					x = (code & 2) != 0 ? right : bounds.Left;
					y = y1 + (x - x1) * (dy / dx);
				}

				if (code1 != 0)
					(x1, y1) = (x, y);
				else
					(x2, y2) = (x, y);
			}
		}
	}
}
