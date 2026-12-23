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

namespace OpenRA.Mods.RA2.Graphics
{
	public class RA2WaypointRenderable : IRenderable, IFinalizedRenderable
	{
		readonly WPos[] points;
		readonly bool drawNodes;
		readonly Color color = Color.FromArgb(156, 223, 148);

		public RA2WaypointRenderable(WPos[] points, bool drawNodes = true)
		{
			this.points = points;
			this.drawNodes = drawNodes;
		}
		public WPos Pos => points[0];
		public int ZOffset => 0;
		public bool IsDecoration => true;
		public IRenderable WithZOffset(int offset) { return this; }
		public IRenderable AsDecoration() { return this; }
		public IRenderable OffsetBy(in WVec vec)
		{
			var offset = vec;
			var shifted = new WPos[points.Length];
			for (var i = 0; i < points.Length; i++)
				shifted[i] = points[i] + offset;
			return new RA2WaypointRenderable(shifted, drawNodes);
		}

		public IFinalizedRenderable PrepareRender(WorldRenderer wr) { return this; }
		public void Render(WorldRenderer wr)
		{
			if (points.Length < 2)
				return;

			var screen = new int2[points.Length];
			for (var i = 0; i < points.Length; i++)
				screen[i] = wr.Viewport.WorldToViewPx(wr.Screen3DPosition(points[i]));

			var cr = Game.Renderer.RgbaColorRenderer;
			var phase = (int)((-Game.RunTime >> 5) & 7);

			// Batched segments instead of per-pixel 1x1 quads to avoid GPU/CPU stalls on large selections.
			for (var i = 1; i < screen.Length; i++)
			{
				var a = new float3(screen[i - 1].X, screen[i - 1].Y, 0);
				var b = new float3(screen[i].X, screen[i].Y, 0);
				var delta = b - a;
				var len = delta.XY.Length;
				if (len < 1f)
					continue;

				cr.DrawLine(a, b, 4f, Color.White);

				var dir = delta / len;
				var startOffset = (float)(8 - phase) % 8f;
				if (startOffset > 4f)
				{
					var firstEnd = Math.Min(startOffset - 4f, len);
					if (firstEnd > 0.5f)
						cr.DrawLine(a, a + firstEnd * dir, 2f, color);
				}

				for (var d = startOffset; d < len; d += 8f)
				{
					var segEnd = Math.Min(d + 4f, len);
					if (segEnd - d > 0.5f)
						cr.DrawLine(a + d * dir, a + segEnd * dir, 2f, color);
				}
			}

			if (!drawNodes)
				return;

			// RA2 PlanningNode: a white 8x8 square with a colored 6x6 interior.
			for (var i = 1; i < screen.Length; i++)
			{
				var point = screen[i];
				cr.FillRect(point - new int2(4, 4), point + new int2(4, 4), Color.White);
				cr.FillRect(point - new int2(3, 3), point + new int2(3, 3), color);
			}
		}

		public static IEnumerable<int2> LinePixels(int2 a, int2 b, int phase, bool outline = false)
		{
			var dx = Math.Abs(b.X - a.X);
			var dy = Math.Abs(b.Y - a.Y);
			var sx = a.X < b.X ? 1 : -1;
			var sy = a.Y < b.Y ? 1 : -1;
			var error = dx - dy;
			var step = 0;
			while (true)
			{
				// PlanMgr's 16-byte stipple is 1111000011110000; width is two pixels.
				if (outline || ((step + phase) & 7) < 4)
					for (var offset = outline ? -1 : 0; offset <= (outline ? 2 : 1); offset++)
						yield return a + (dx > dy ? new int2(0, offset) : new int2(offset, 0));

				if (a == b)
					yield break;

				var twiceError = error * 2;
				if (twiceError > -dy)
				{
					error -= dy;
					a += new int2(sx, 0);
				}

				if (twiceError < dx)
				{
					error += dx;
					a += new int2(0, sy);
				}

				step++;
			}
		}

		public void RenderDebugGeometry(WorldRenderer wr) { }
		public Rectangle ScreenBounds(WorldRenderer wr) { return Rectangle.Empty; }
	}
}
