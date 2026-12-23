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
using OpenRA.Primitives;

namespace OpenRA.Mods.RA2.Graphics
{
	public sealed class PrismLaserRenderable : IRenderable, IWorldPixelBlendRenderable
	{
		readonly WVec length;
		readonly Color color;
		readonly int thickness, octant, age, duration;
		readonly bool supported;
		readonly WDist depthOffset;
		float3 preparedStart, preparedEnd;

		public PrismLaserRenderable(WPos pos, WVec length, Color color, int thickness, bool supported,
			int octant, int age, int duration, int zOffset, WDist depthOffset)
		{
			Pos = pos;
			this.length = length;
			this.color = color;
			this.thickness = thickness;
			this.supported = supported;
			this.octant = octant;
			this.age = age;
			this.duration = duration;
			ZOffset = zOffset;
			this.depthOffset = depthOffset;
		}

		public WPos Pos { get; }
		public int ZOffset { get; }
		public bool IsDecoration => true;
		public IRenderable WithZOffset(int zOffset) => new PrismLaserRenderable(Pos, length, color,
			thickness, supported, octant, age, duration, zOffset, depthOffset);
		public IRenderable OffsetBy(in WVec offset) => new PrismLaserRenderable(Pos + offset, length, color,
			thickness, supported, octant, age, duration, ZOffset, depthOffset);
		public IRenderable AsDecoration() => this;
		public IFinalizedRenderable PrepareRender(WorldRenderer wr) => this;

		public void Render(WorldRenderer wr)
		{
			var start = wr.Screen3DPxPosition(Pos);
			var end = wr.Screen3DPxPosition(Pos + length);
			if (start.XY == end.XY)
				return;

			var depth = wr.ScreenVectorComponents(new WVec(0, depthOffset.Length, depthOffset.Length)).Z;
			start += new float3(0, 0, depth);
			end += new float3(0, 0, depth);
			var padding = thickness + 1;
			var bounds = Rectangle.FromLTRB((int)Math.Min(start.X, end.X) - padding, (int)Math.Min(start.Y, end.Y) - padding,
				(int)Math.Max(start.X, end.X) + padding, (int)Math.Max(start.Y, end.Y) + padding);
			var pixels = Game.Renderer.ReadWorldPixels(bounds, out bounds);
			if (pixels.Length == 0)
				return;
			var scale = Game.Renderer.WorldDownscaleFactor;
			using var offsets = Ra2PrismMath.Offsets(octant, thickness).GetEnumerator();
			using var colors = Ra2PrismMath.Layers(color, thickness, supported, age, duration).GetEnumerator();
			if (!colors.MoveNext())
				return;

			var previous = colors.Current;
			while (colors.MoveNext())
			{
				offsets.MoveNext();
				var p = offsets.Current;
				Draw(start + new float3(p.X1, p.Y1, 0), end + new float3(p.X1, p.Y1, 0), previous, pixels, bounds, scale);
				Draw(start + new float3(p.X2, p.Y2, 0), end + new float3(p.X2, p.Y2, 0), previous, pixels, bounds, scale);
				previous = colors.Current;
			}

			Draw(start, end, previous, pixels, bounds, scale);
		}

		static void Draw(float3 start, float3 end, Color color, byte[] pixels, Rectangle bounds, int scale)
		{
			if (color.R < 8 && color.G < 8 && color.B < 8)
				return;
			if (start.X > end.X)
				(start, end) = (end, start);
			var dx = (int)Math.Abs(end.X - start.X);
			var dy = (int)Math.Abs(end.Y - start.Y);
			var steps = Math.Max(dx, dy);
			var x = (int)start.X;
			var y = (int)start.Y;
			var sy = end.Y >= start.Y ? 1 : -1;
			int errorX = -steps, errorY = -steps;
			for (var i = 0; i < steps; i++)
			{
				if (x >= bounds.Left && x < bounds.Right && y >= bounds.Top && y < bounds.Bottom)
				{
					var offset = 4 * ((y - bounds.Top) / scale * (bounds.Width / scale) + (x - bounds.Left) / scale);
					var background = Color.FromArgb(pixels[offset + 2], pixels[offset + 1], pixels[offset]);
					var result = Ra2PrismMath.Blend565(background, color);
					pixels[offset] = result.B;
					pixels[offset + 1] = result.G;
					pixels[offset + 2] = result.R;
					var p = new float3(x, y, start.Z + (end.Z - start.Z) * i / steps);
					Game.Renderer.WorldRgbaColorRenderer.FillRect(p - new float3(0.5f, 0.5f, 0), p + new float3(0.5f, 0.5f, 0), result);
				}
				errorX += 2 * dx;
				if (errorX > 0) { x++; errorX -= 2 * steps; }
				errorY += 2 * dy;
				if (errorY > 0) { y += sy; errorY -= 2 * steps; }
			}
		}

		public bool TryPreparePixelBlend(WorldRenderer wr, out Rectangle bounds)
		{
			var start = wr.Screen3DPxPosition(Pos);
			var end = wr.Screen3DPxPosition(Pos + length);
			if (start.XY == end.XY)
			{
				bounds = Rectangle.Empty;
				return false;
			}

			var depth = wr.ScreenVectorComponents(new WVec(0, depthOffset.Length, depthOffset.Length)).Z;
			preparedStart = start + new float3(0, 0, depth);
			preparedEnd = end + new float3(0, 0, depth);
			var padding = thickness + 2;
			bounds = Rectangle.FromLTRB(
				(int)Math.Min(preparedStart.X, preparedEnd.X) - padding,
				(int)Math.Min(preparedStart.Y, preparedEnd.Y) - padding,
				(int)Math.Max(preparedStart.X, preparedEnd.X) + padding + 1,
				(int)Math.Max(preparedStart.Y, preparedEnd.Y) + padding + 1);
			return true;
		}

		public void BlendIntoPixels(byte[] worldPixels, byte[] overlayPixels, Rectangle sampledBounds, int overlayStride, int scale)
		{
			using var offsets = Ra2PrismMath.Offsets(octant, thickness).GetEnumerator();
			using var colors = Ra2PrismMath.Layers(color, thickness, supported, age, duration).GetEnumerator();
			if (!colors.MoveNext())
				return;

			var worldStride = sampledBounds.Width / scale;
			var previous = colors.Current;
			while (colors.MoveNext())
			{
				offsets.MoveNext();
				var p = offsets.Current;
				BlendLine(preparedStart.X + p.X1, preparedStart.Y + p.Y1, preparedEnd.X + p.X1, preparedEnd.Y + p.Y1,
					previous, worldPixels, overlayPixels, sampledBounds, worldStride, overlayStride, scale);
				BlendLine(preparedStart.X + p.X2, preparedStart.Y + p.Y2, preparedEnd.X + p.X2, preparedEnd.Y + p.Y2,
					previous, worldPixels, overlayPixels, sampledBounds, worldStride, overlayStride, scale);
				previous = colors.Current;
			}

			BlendLine(preparedStart.X, preparedStart.Y, preparedEnd.X, preparedEnd.Y,
				previous, worldPixels, overlayPixels, sampledBounds, worldStride, overlayStride, scale);
		}

		public void EmitOverlayQuads(SpriteRenderer spriteRenderer, Sheet overlaySheet, Rectangle sampledBounds, int scale)
		{
			var sx = (int)preparedStart.X + 0.5f;
			var sy = (int)preparedStart.Y + 0.5f;
			var ex = (int)preparedEnd.X + 0.5f;
			var ey = (int)preparedEnd.Y + 0.5f;
			var dx = ex - sx;
			var dy = ey - sy;
			var len = MathF.Sqrt(dx * dx + dy * dy);
			var pad = thickness * 1.5f + 2f;
			var invW = 1f / (overlaySheet.Size.Width * scale);
			var invH = 1f / (overlaySheet.Size.Height * scale);
			var left = sampledBounds.Left;
			var top = sampledBounds.Top;

			float3 a, b, c, d;
			if (len < 0.001f)
			{
				var z = preparedStart.Z;
				a = new float3(sx - pad, sy - pad, z);
				b = new float3(sx + pad, sy - pad, z);
				c = new float3(sx + pad, sy + pad, z);
				d = new float3(sx - pad, sy + pad, z);
			}
			else
			{
				var ux = dx / len;
				var uy = dy / len;
				var px = -uy * pad;
				var py = ux * pad;
				var zSlope = (preparedEnd.Z - preparedStart.Z) / len;
				var s0x = sx - ux * pad;
				var s0y = sy - uy * pad;
				var s0z = preparedStart.Z - zSlope * pad;
				var e0x = ex + ux * pad;
				var e0y = ey + uy * pad;
				var e0z = preparedEnd.Z + zSlope * pad;
				a = new float3(s0x - px, s0y - py, s0z);
				b = new float3(s0x + px, s0y + py, s0z);
				c = new float3(e0x + px, e0y + py, e0z);
				d = new float3(e0x - px, e0y - py, e0z);
			}

			spriteRenderer.DrawRgbaQuad(overlaySheet,
				a, new float2((a.X - left) * invW, (a.Y - top) * invH),
				b, new float2((b.X - left) * invW, (b.Y - top) * invH),
				c, new float2((c.X - left) * invW, (c.Y - top) * invH),
				d, new float2((d.X - left) * invW, (d.Y - top) * invH),
				BlendMode.Alpha);
		}

		static void BlendLine(float startX, float startY, float endX, float endY, Color color,
			byte[] worldPixels, byte[] overlayPixels, Rectangle bounds, int worldStride, int overlayStride, int scale)
		{
			var lightR = color.R;
			var lightG = color.G;
			var lightB = color.B;
			if (lightR < 8 && lightG < 8 && lightB < 8)
				return;

			if (startX > endX)
			{
				(startX, endX) = (endX, startX);
				(startY, endY) = (endY, startY);
			}

			var dx = (int)Math.Abs(endX - startX);
			var dy = (int)Math.Abs(endY - startY);
			var steps = Math.Max(dx, dy);
			var x = (int)startX;
			var y = (int)startY;
			var sy = endY >= startY ? 1 : -1;
			int errorX = -steps, errorY = -steps;
			var bLeft = bounds.Left;
			var bTop = bounds.Top;
			var bRight = bounds.Right;
			var bBottom = bounds.Bottom;

			for (var i = 0; i < steps; i++)
			{
				if (x >= bLeft && x < bRight && y >= bTop && y < bBottom)
				{
					var tx = scale == 1 ? x - bLeft : (x - bLeft) / scale;
					var ty = scale == 1 ? y - bTop : (y - bTop) / scale;
					var wOff = 4 * (ty * worldStride + tx);
					int r = (worldPixels[wOff + 2] & 248) + lightR;
					int g = (worldPixels[wOff + 1] & 252) + lightG;
					int b = (worldPixels[wOff] & 248) + lightB;
					int count = 0, overflow = 0;
					if (r >= 255) { count++; overflow += r - 255; }
					if (g >= 255) { count++; overflow += g - 255; }
					if (b >= 255) { count++; overflow += b - 255; }
					if (count > 0 && count < 3)
					{
						if (count == 1)
							overflow >>= 1;
						if (r < 255) r += overflow;
						if (g < 255) g += overflow;
						if (b < 255) b += overflow;
					}

					r = (r > 255 ? 255 : r) >> 3;
					g = (g > 255 ? 255 : g) >> 2;
					b = (b > 255 ? 255 : b) >> 3;
					var outR = (byte)((r << 3) | (r >> 2));
					var outG = (byte)((g << 2) | (g >> 4));
					var outB = (byte)((b << 3) | (b >> 2));
					worldPixels[wOff] = outB;
					worldPixels[wOff + 1] = outG;
					worldPixels[wOff + 2] = outR;

					var oOff = 4 * (ty * overlayStride + tx);
					overlayPixels[oOff] = outB;
					overlayPixels[oOff + 1] = outG;
					overlayPixels[oOff + 2] = outR;
					overlayPixels[oOff + 3] = 255;
				}

				errorX += 2 * dx;
				if (errorX > 0) { x++; errorX -= 2 * steps; }
				errorY += 2 * dy;
				if (errorY > 0) { y += sy; errorY -= 2 * steps; }
			}
		}

		public void RenderDebugGeometry(WorldRenderer wr) { }
		public Rectangle ScreenBounds(WorldRenderer wr) => Rectangle.Empty;
	}

	// House-color laser flank offsets and intensity.
	public static class Ra2PrismMath
	{
		// TacticalClass initialization and height projection.
		public static int ProjectedHeight(int leptons) => (int)(leptons *
			(Math.Sin(Math.PI / 3) * 60 / Math.Sqrt(2 * 256 * 256)) + (leptons >= 728 ? 1 : 0) + 0.5);

		public static int ChargeStage(int remaining, int reload) => reload > 0
			? Math.Max(0, Math.Min(3, 4 * remaining / reload)) : 0;

		// One AnimList entry per 25 damage, capped at the last entry.
		public static int ImpactAnimation(int damage, int count) => Math.Min(damage / 25, count - 1);

		static readonly (int X1, int Y1, int X2, int Y2)[] Steps =
		{
			(-1, -1, 1, 1), (0, -1, 0, 1), (1, -1, -1, 1), (1, 0, -1, 0),
			(1, 1, -1, -1), (0, 1, 0, -1), (-1, 1, 1, -1), (-1, 0, 1, 0)
		};

		public static int Octant(int dx, int dy)
		{
			// Original doubles, then x87 truncation and unsigned 16-bit wrap.
			var direction = unchecked((ushort)(int)((Math.Atan2(-dy, dx) - Math.PI / 2) * -10430.378350470453));
			return (((direction >> 12) + 1) >> 1) & 7;
		}

		public static IEnumerable<(int X1, int Y1, int X2, int Y2)> Offsets(int octant, int thickness)
		{
			var step = Steps[octant];
			int x1 = 0, y1 = 0, x2 = 0, y2 = 0;
			for (var layer = 1; layer <= thickness; layer++)
			{
				if ((octant & 1) != 0 || (layer & 1) != 0)
				{
					x1 += step.X1;
					y2 += step.Y2;
				}

				if ((octant & 1) != 0 || (layer & 1) == 0)
				{
					y1 += step.Y1;
					x2 += step.X2;
				}

				yield return (x1, y1, x2, y2);
			}
		}

		public static IEnumerable<Color> Layers(Color house, int thickness, bool supported, int age, int duration)
		{
			if (age >= duration)
				yield break;

			var intensity = (float)(duration - age) / duration;
			var core = supported
				? Color.FromArgb(Math.Min(255, house.R * 2), Math.Min(255, house.G * 2), Math.Min(255, house.B * 2))
				: Color.FromArgb(house.R, house.G, house.B);
			var flank = supported ? core : Half(house);
			for (var layer = 1; layer <= thickness; layer++)
			{
				yield return Fade(flank, intensity);
				flank = supported && layer == 1 ? house : Half(flank);
				if (flank.R < 8 && flank.G < 8 && flank.B < 8)
					break;
			}

			yield return Fade(core, intensity);
		}

		static Color Half(Color color) => Color.FromArgb(color.R >> 1, color.G >> 1, color.B >> 1);

		// Adds to the destination and spills saturated channels into the others before RGB565 packing.
		public static Color Blend565(Color background, Color light)
		{
			int r = (background.R & 248) + light.R, g = (background.G & 252) + light.G, b = (background.B & 248) + light.B;
			int count = 0, overflow = 0;
			if (r >= 255) { count++; overflow += r - 255; }
			if (g >= 255) { count++; overflow += g - 255; }
			if (b >= 255) { count++; overflow += b - 255; }
			if (count > 0 && count < 3)
			{
				if (count == 1)
					overflow >>= 1;
				if (r < 255) r += overflow;
				if (g < 255) g += overflow;
				if (b < 255) b += overflow;
			}
			r = Math.Min(255, r) >> 3;
			g = Math.Min(255, g) >> 2;
			b = Math.Min(255, b) >> 3;
			return Color.FromArgb((r << 3) | (r >> 2), (g << 2) | (g >> 4), (b << 3) | (b >> 2));
		}

		// Scales RGB, truncates, and skips a line when every channel is below 8.
		static Color Fade(Color color, float intensity) => Color.FromArgb(
			(int)(color.R * (double)intensity), (int)(color.G * (double)intensity), (int)(color.B * (double)intensity));
	}
}
