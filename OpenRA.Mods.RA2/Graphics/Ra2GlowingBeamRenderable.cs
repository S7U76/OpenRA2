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
using OpenRA.Mods.RA2.Traits;
using OpenRA.Primitives;

namespace OpenRA.Mods.RA2.Graphics
{
	public sealed class Ra2GlowingBeamRenderable : IRenderable, IWorldPixelBlendRenderable
	{
		readonly WPos[] points;
		readonly Color color;
		readonly int thickness, age, duration;
		readonly bool supported, aboveShroud;
		readonly WDist depthOffset;
		float3[] preparedPoints;
		int[] preparedOctants;

		public Ra2GlowingBeamRenderable(WPos[] points, Color color, int thickness, bool supported,
			int age, int duration, int zOffset, WDist depthOffset, bool aboveShroud = false)
		{
			this.points = points;
			Pos = points.Length > 0 ? points[0] : WPos.Zero;
			this.color = color;
			this.thickness = Math.Max(1, thickness);
			this.supported = supported;
			this.age = age;
			this.duration = Math.Max(1, duration);
			ZOffset = zOffset;
			this.depthOffset = depthOffset;
			this.aboveShroud = aboveShroud;
		}

		public static Ra2GlowingBeamRenderable CreateArc(WPos start, WPos end, WAngle angle, int segments,
			Color color, int thickness, bool supported, int age, int duration, int zOffset, WDist depthOffset, bool aboveShroud = false)
		{
			var segs = Math.Max(2, segments);
			var pts = new WPos[segs + 1];
			for (var i = 0; i <= segs; i++)
				pts[i] = WPos.LerpQuadratic(start, end, angle, i, segs);

			return new Ra2GlowingBeamRenderable(pts, color, thickness, supported, age, duration, zOffset, depthOffset, aboveShroud);
		}

		public static Ra2GlowingBeamRenderable CreateMagnetronWave(WPos start, WPos end, int worldTick, int waveAmplitude,
			int segments, double phaseOffset, Color color, int thickness, bool supported, int age, int duration, int zOffset, WDist depthOffset)
		{
			var segs = Math.Max(4, segments);
			var pts = new WPos[segs + 1];
			var delta = end - start;
			var horizLen = Math.Max(1.0, Math.Sqrt((double)delta.X * delta.X + (double)delta.Y * delta.Y));
			var perpX = -delta.Y / horizLen;
			var perpY = delta.X / horizLen;
			var cycles = Math.Clamp(horizLen / 2048.0, 1.5, 5.0);
			var phase = worldTick * 0.45 + phaseOffset;

			for (var i = 0; i <= segs; i++)
			{
				var t = (double)i / segs;
				var baseX = start.X + (int)(delta.X * t);
				var baseY = start.Y + (int)(delta.Y * t);
				var baseZ = start.Z + (int)(delta.Z * t);

				var envelope = Math.Sin(Math.PI * t);
				var wave = Math.Sin(2.0 * Math.PI * cycles * t - phase) * envelope * waveAmplitude;
				var lift = Math.Cos(2.0 * Math.PI * cycles * t - phase) * envelope * (waveAmplitude * 0.45);

				pts[i] = new WPos(
					baseX + (int)(perpX * wave),
					baseY + (int)(perpY * wave),
					baseZ + (int)lift);
			}

			return new Ra2GlowingBeamRenderable(pts, color, thickness, supported, age, duration, zOffset, depthOffset);
		}

		public WPos Pos { get; }
		public int ZOffset { get; }
		public bool IsDecoration => true;

		public IRenderable WithZOffset(int zOffset) => new Ra2GlowingBeamRenderable(points, color,
			thickness, supported, age, duration, zOffset, depthOffset, aboveShroud);

		public IRenderable OffsetBy(in WVec offset)
		{
			var shifted = new WPos[points.Length];
			for (var i = 0; i < points.Length; i++)
				shifted[i] = points[i] + offset;

			return new Ra2GlowingBeamRenderable(shifted, color, thickness, supported, age, duration, ZOffset, depthOffset, aboveShroud);
		}

		public IRenderable AsDecoration() => this;
		public IFinalizedRenderable PrepareRender(WorldRenderer wr) => this;

		public void Render(WorldRenderer wr)
		{
			if (!TryPreparePixelBlend(wr, out var bounds))
				return;

			var pixels = Game.Renderer.ReadWorldPixels(bounds, out bounds);
			if (pixels.Length == 0)
				return;

			var scale = Game.Renderer.WorldDownscaleFactor;
			var colors = CollectLayers();
			if (colors.Length == 0)
				return;

			for (var s = 0; s < preparedPoints.Length - 1; s++)
			{
				var a = preparedPoints[s];
				var b = preparedPoints[s + 1];
				if (a.XY == b.XY)
					continue;

				var octant = preparedOctants[s];
				var idx = 0;
				foreach (var p in Ra2PrismMath.Offsets(octant, thickness))
				{
					if (idx >= colors.Length - 1)
						break;

					var c = colors[idx++];
					DrawFallbackLine(a + new float3(p.X1, p.Y1, 0), b + new float3(p.X1, p.Y1, 0), c, pixels, bounds, scale);
					DrawFallbackLine(a + new float3(p.X2, p.Y2, 0), b + new float3(p.X2, p.Y2, 0), c, pixels, bounds, scale);
				}

				DrawFallbackLine(a, b, colors[^1], pixels, bounds, scale);
			}
		}

		public bool TryPreparePixelBlend(WorldRenderer wr, out Rectangle bounds)
		{
			if (points.Length < 2 || age >= duration)
			{
				bounds = Rectangle.Empty;
				return false;
			}

			preparedPoints = new float3[points.Length];
			preparedOctants = new int[points.Length - 1];
			var safeZ = aboveShroud ? wr.Screen3DPxPosition(wr.Viewport.CenterPosition).Z : 0f;
			var depth = aboveShroud ? 0f : wr.ScreenVectorComponents(new WVec(0, depthOffset.Length, depthOffset.Length)).Z;

			var minX = float.MaxValue;
			var minY = float.MaxValue;
			var maxX = float.MinValue;
			var maxY = float.MinValue;

			for (var i = 0; i < points.Length; i++)
			{
				var p = wr.Screen3DPxPosition(points[i]);
				p = aboveShroud ? new float3(p.X, p.Y, safeZ) : p + new float3(0, 0, depth);
				preparedPoints[i] = p;

				if (p.X < minX) minX = p.X;
				if (p.Y < minY) minY = p.Y;
				if (p.X > maxX) maxX = p.X;
				if (p.Y > maxY) maxY = p.Y;

				if (i > 0)
				{
					var from = Rocketeer.FromWorld(points[i - 1]);
					var to = Rocketeer.FromWorld(points[i]);
					preparedOctants[i - 1] = Ra2PrismMath.Octant(to.X - from.X, to.Y - from.Y);
				}
			}

			if (maxX - minX < 0.5f && maxY - minY < 0.5f)
			{
				bounds = Rectangle.Empty;
				return false;
			}

			var padding = thickness + 2;
			bounds = Rectangle.FromLTRB(
				(int)minX - padding,
				(int)minY - padding,
				(int)maxX + padding + 1,
				(int)maxY + padding + 1);
			return true;
		}

		public void BlendIntoPixels(byte[] worldPixels, byte[] overlayPixels, Rectangle sampledBounds, int overlayStride, int scale)
		{
			if (preparedPoints == null || preparedPoints.Length < 2)
				return;

			var colors = CollectLayers();
			if (colors.Length == 0)
				return;

			var worldStride = sampledBounds.Width / scale;

			// Blend outer flanks first across all segments, then core last so the bright core is never darkened by overlapping flanks.
			for (var layer = 0; layer < colors.Length - 1; layer++)
			{
				var c = colors[layer];
				if (c.R < 8 && c.G < 8 && c.B < 8)
					continue;

				for (var s = 0; s < preparedPoints.Length - 1; s++)
				{
					var a = preparedPoints[s];
					var b = preparedPoints[s + 1];
					if (a.XY == b.XY)
						continue;

					var p = GetFlankOffset(preparedOctants[s], thickness, layer);
					BlendLine(a.X + p.X1, a.Y + p.Y1, b.X + p.X1, b.Y + p.Y1,
						c, worldPixels, overlayPixels, sampledBounds, worldStride, overlayStride, scale);
					BlendLine(a.X + p.X2, a.Y + p.Y2, b.X + p.X2, b.Y + p.Y2,
						c, worldPixels, overlayPixels, sampledBounds, worldStride, overlayStride, scale);
				}
			}

			var core = colors[^1];
			if (core.R >= 8 || core.G >= 8 || core.B >= 8)
			{
				for (var s = 0; s < preparedPoints.Length - 1; s++)
				{
					var a = preparedPoints[s];
					var b = preparedPoints[s + 1];
					if (a.XY == b.XY)
						continue;

					BlendLine(a.X, a.Y, b.X, b.Y,
						core, worldPixels, overlayPixels, sampledBounds, worldStride, overlayStride, scale);
				}
			}
		}

		public void EmitOverlayQuads(SpriteRenderer spriteRenderer, Sheet overlaySheet, Rectangle sampledBounds, int scale)
		{
			if (preparedPoints == null || preparedPoints.Length < 2)
				return;

			var pad = thickness * 1.5f + 2f;
			var invW = 1f / (overlaySheet.Size.Width * scale);
			var invH = 1f / (overlaySheet.Size.Height * scale);
			var left = sampledBounds.Left;
			var top = sampledBounds.Top;

			for (var s = 0; s < preparedPoints.Length - 1; s++)
			{
				var start = preparedPoints[s];
				var end = preparedPoints[s + 1];
				var sx = (int)start.X + 0.5f;
				var sy = (int)start.Y + 0.5f;
				var ex = (int)end.X + 0.5f;
				var ey = (int)end.Y + 0.5f;
				var dx = ex - sx;
				var dy = ey - sy;
				var len = MathF.Sqrt(dx * dx + dy * dy);
				if (len < 0.001f)
					continue;

				var ux = dx / len;
				var uy = dy / len;
				var px = -uy * pad;
				var py = ux * pad;
				var zSlope = aboveShroud ? 0f : (end.Z - start.Z) / len;
				var s0x = sx - ux * pad;
				var s0y = sy - uy * pad;
				var s0z = start.Z - zSlope * pad;
				var e0x = ex + ux * pad;
				var e0y = ey + uy * pad;
				var e0z = end.Z + zSlope * pad;

				var a = new float3(s0x - px, s0y - py, s0z);
				var b = new float3(s0x + px, s0y + py, s0z);
				var c = new float3(e0x + px, e0y + py, e0z);
				var d = new float3(e0x - px, e0y - py, e0z);

				spriteRenderer.DrawRgbaQuad(overlaySheet,
					a, new float2((a.X - left) * invW, (a.Y - top) * invH),
					b, new float2((b.X - left) * invW, (b.Y - top) * invH),
					c, new float2((c.X - left) * invW, (c.Y - top) * invH),
					d, new float2((d.X - left) * invW, (d.Y - top) * invH),
					BlendMode.Alpha);
			}
		}

		Color[] CollectLayers()
		{
			var list = new System.Collections.Generic.List<Color>(thickness + 1);
			foreach (var c in Ra2PrismMath.Layers(color, thickness, supported, age, duration))
				list.Add(c);
			return list.ToArray();
		}

		static (int X1, int Y1, int X2, int Y2) GetFlankOffset(int octant, int thickness, int index)
		{
			var i = 0;
			foreach (var offset in Ra2PrismMath.Offsets(octant, thickness))
			{
				if (i == index)
					return offset;
				i++;
			}

			return (0, 0, 0, 0);
		}

		static void DrawFallbackLine(float3 start, float3 end, Color color, byte[] pixels, Rectangle bounds, int scale)
		{
			if (color.R < 8 && color.G < 8 && color.B < 8)
				return;

			if (start.X > end.X)
				(start, end) = (end, start);

			var dx = (int)Math.Abs(end.X - start.X);
			var dy = (int)Math.Abs(end.Y - start.Y);
			var steps = Math.Max(dx, dy);
			if (steps <= 0)
				return;

			var x = (int)start.X;
			var y = (int)start.Y;
			var sy = end.Y >= start.Y ? 1 : -1;
			int errorX = -steps, errorY = -steps;
			for (var i = 0; i <= steps; i++)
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
			if (steps <= 0)
				return;

			var x = (int)startX;
			var y = (int)startY;
			var sy = endY >= startY ? 1 : -1;
			int errorX = -steps, errorY = -steps;
			var bLeft = bounds.Left;
			var bTop = bounds.Top;
			var bRight = bounds.Right;
			var bBottom = bounds.Bottom;

			for (var i = 0; i <= steps; i++)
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
}
