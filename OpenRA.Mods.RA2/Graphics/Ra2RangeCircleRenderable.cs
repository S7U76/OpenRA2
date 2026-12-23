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
using OpenRA.Graphics;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Primitives;

namespace OpenRA.Mods.RA2.Graphics
{
	sealed class Ra2RangeCircleRenderable : IRenderable, IFinalizedRenderable
	{
		readonly WDist range;
		readonly Color ownerColor;
		readonly bool concentric, sweep;
		readonly int frame;
		static readonly float[] SweepOpacity = { .05f, .2f, .4f, 1f };
		static readonly float[] Tangents = Ra2MathTables.BuildRangeCircleTanTable();

		public Ra2RangeCircleRenderable(WPos pos, WDist range, Color color, bool concentric, bool sweep, int frame, int zOffset = 0)
		{
			Pos = pos;
			this.range = range;
			ownerColor = color;
			this.concentric = concentric;
			this.sweep = sweep;
			this.frame = frame;
			ZOffset = zOffset;
		}

		public WPos Pos { get; }
		public int ZOffset { get; }
		public bool IsDecoration => true;
		public IRenderable WithZOffset(int zOffset) => new Ra2RangeCircleRenderable(Pos, range, ownerColor, concentric, sweep, frame, zOffset);
		public IRenderable OffsetBy(in WVec offset) => new Ra2RangeCircleRenderable(Pos + offset, range, ownerColor, concentric, sweep, frame, ZOffset);
		public IRenderable AsDecoration() => this;
		public IFinalizedRenderable PrepareRender(WorldRenderer wr) => this;
		public void RenderDebugGeometry(WorldRenderer wr) { }
		public Rectangle ScreenBounds(WorldRenderer wr) => Rectangle.Empty;

		// RA2: signed integer interpolation in 256ths, not percent or alpha blending.
		internal static Color Adjust(Color color, Color target, int amount)
		{
			return Color.FromArgb(color.R + (target.R - color.R) * amount / 256,
				color.G + (target.G - color.G) * amount / 256, color.B + (target.B - color.B) * amount / 256);
		}

		internal static IEnumerable<(int Radius, Color Color)> Rings(int radius, Color color, bool concentric, long milliseconds)
		{
			if (!concentric)
			{
				yield return (radius, Adjust(color, Color.Black, 50));
				yield break;
			}

			// RA2: a 2048 ms cycle, with a fading outer ring and an expanding inner ring.
			var phase = (int)((milliseconds >> 1) & 1023);
			if (phase < 512)
				yield return (radius, phase < 256 ? Adjust(color, Color.White, 255 - phase) : color);

			var expanding = radius * phase >> 10;
			if (expanding > 32)
				yield return (expanding, color);
		}

		internal static int2 SweepEnd(int a, int b, int frame)
		{
			// frame-based angle in screen space; parametric ellipse angles give the wrong sweep speed.
			var angle = (frame * .005) % (2 * Math.PI);
			if (Math.Abs(angle - Math.PI / 2) < .001)
				return new int2(0, -b);
			if (Math.Abs(angle - 3 * Math.PI / 2) < .001)
				return new int2(0, b);

			var tangent = Tangents[(int)(angle * 651.8986469044033) & 4095];
			var x = JumpjetMath.Sqrt(1 / (1.0 / (a * (double)a) + tangent * tangent / (b * (double)b)));
			var y = JumpjetMath.Sqrt((1 - x * x / (a * (double)a)) * b * b);
			if (angle > Math.PI / 2 && angle < 3 * Math.PI / 2)
				x = -x;
			if (angle < Math.PI)
				y = -y;
			return new int2((int)x, (int)y);
		}

		internal static float2[] Ellipse(int a, int b)
		{
			// Bound the chord error to a quarter native pixel; this is tessellation precision, not a game parameter.
			var count = (int)Math.Ceiling(Math.PI / Math.Acos(1 - .25 / Math.Max(a, b)));
			var points = new float2[count];
			for (var i = 0; i < count; i++)
			{
				var angle = i * (2 * Math.PI / count);
				points[i] = new float2((float)(a * Math.Cos(angle)), (float)(b * Math.Sin(angle)));
			}

			return points;
		}

		public void Render(WorldRenderer wr)
		{
			var center = wr.ScreenPosition(Pos);
			var viewCenter = (float2)wr.Viewport.WorldToViewPx(center);
			var scale = wr.Viewport.Zoom / Game.Settings.Graphics.UIScale;
			var radius = (int)(wr.ScreenPosition(Pos + new WVec(range.Length, 0, 0)).X - center.X);
			var cr = Game.Renderer.RgbaColorRenderer;
			foreach (var ring in Rings(radius, ownerColor, concentric, Game.RunTime))
			{
				for (var inner = 0; inner < 2; inner++)
				{
					var a = ring.Radius - inner;
					var b = ring.Radius / 2 - inner;
					if (a <= 0 || b <= 0)
						continue;

					var points = Ellipse(a, b);
					for (var i = 0; i < points.Length; i++)
						points[i] = viewCenter + scale * points[i];
					cr.DrawPolygon(points, scale, ring.Color);
				}
			}

			if (!sweep || radius < 2)
				return;

			for (var i = 0; i < SweepOpacity.Length; i++)
			{
				var end = viewCenter + scale * (float2)SweepEnd(radius, radius / 2, frame + i);
				cr.DrawLine(viewCenter, end, scale, Color.FromArgb((int)(255 * SweepOpacity[i]), ownerColor));
			}
		}
	}
}
