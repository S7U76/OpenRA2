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
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Draws the original RA2 factory rally lines when selected.")]
	public class WithRa2RallyPointLinesInfo : TraitInfo, Requires<RallyPointInfo>
	{
		public override object Create(ActorInitializer init) { return new WithRa2RallyPointLines(init.Self); }
	}

	public class WithRa2RallyPointLines : IRenderAnnotationsWhenSelected
	{
		readonly RallyPoint rallyPoint;

		public WithRa2RallyPointLines(Actor self)
		{
			rallyPoint = self.Trait<RallyPoint>();
		}

		IEnumerable<IRenderable> IRenderAnnotationsWhenSelected.RenderAnnotations(Actor self, WorldRenderer wr)
		{
			if (Game.Settings?.Game?.TargetLines == TargetLinesType.Disabled
				|| self.Owner != self.World.LocalPlayer || self.IsDead || !self.IsInWorld)
				yield break;

			var start = self.CenterPosition;
			foreach (var cell in rallyPoint.Path)
			{
				var end = self.World.Map.CenterOfCell(cell);
				yield return new RallyLine(start, end, self.Owner.Color, self.World.WorldTick);
				start = end;
			}
		}

		bool IRenderAnnotationsWhenSelected.SpatiallyPartitionable => false;

		sealed class RallyLine : IRenderable, IFinalizedRenderable
		{
			readonly WPos end;
			readonly Color color;
			readonly int frame;
			public WPos Pos { get; }
			public int ZOffset => 0;
			public bool IsDecoration => true;

			public RallyLine(WPos start, WPos end, Color color, int frame)
			{
				Pos = start;
				this.end = end;
				this.color = color;
				this.frame = frame;
			}

			public IRenderable WithZOffset(int zOffset) { return this; }
			public IRenderable AsDecoration() { return this; }
			public IRenderable OffsetBy(in WVec offset) { return new RallyLine(Pos + offset, end + offset, color, frame); }
			public IFinalizedRenderable PrepareRender(WorldRenderer wr) { return this; }
			public void RenderDebugGeometry(WorldRenderer wr) { }
			public Rectangle ScreenBounds(WorldRenderer wr) { return Rectangle.Empty; }

			public void Render(WorldRenderer wr)
			{
				var a = wr.ScreenPxPosition(Pos);
				var b = wr.ScreenPxPosition(end);
				// Original order: black line at y+2, player-colored lines at y+1 and y.
				for (var offset = 2; offset >= 0; offset--)
					foreach (var (x, y) in Ra2RallyPointLine.Pixels(a.X, a.Y + offset, b.X, b.Y + offset, frame))
					{
						var pixel = new int2(x, y);
						if (!wr.Viewport.Rectangle.Contains(pixel) || wr.World.ShroudObscures(wr.ProjectedPosition(pixel)))
							continue;

						var tl = wr.Viewport.WorldToViewPx(pixel);
						var br = wr.Viewport.WorldToViewPx(new int2(x + 1, y + 1));
						Game.Renderer.RgbaColorRenderer.FillRect(tl, br, offset == 2 ? Color.Black : color);
					}
			}
		}
	}

	public static class Ra2RallyPointLine
	{
		// RA2 1.006: TacticalClass, DSurface, pattern.
		public static IEnumerable<(int X, int Y)> Pixels(int x, int y, int endX, int endY, int frame)
		{
			var phase = (int.MaxValue - frame) % 15;
			var step = 1;
			if (x > endX)
			{
				(x, endX) = (endX, x);
				(y, endY) = (endY, y);
				phase = (phase + Math.Max(endX - x, Math.Abs(endY - y) + 1)) % 16;
				step = -1;
			}

			var dx = endX - x;
			var dy = Math.Abs(endY - y);
			var yStep = endY >= y ? 1 : -1;
			var horizontal = dx > dy;
			var major = horizontal ? dx : dy;
			var minor = horizontal ? dy : dx;
			var error = 2 * minor - major;
			// The native axial loops include the endpoint; diagonal loops stop before it.
			var count = major + (dx == 0 || dy == 0 ? 1 : 0);
			for (var i = 0; i < count; i++)
			{
				if ((phase & 7) < 5)
					yield return (x, y);

				if (error > 0)
				{
					if (horizontal)
						y += yStep;
					else
						x++;
					error -= 2 * major;
				}

				if (horizontal)
					x++;
				else
					y += yStep;
				error += 2 * minor;
				phase += step;
			}
		}
	}
}
