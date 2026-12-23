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
	public static class ApocalypseMissileTrailMath
	{
		// RA2: separate integer source/background products, then RGB565 packing.
		public static Color Blend565(Color background, int strength)
		{
			var remaining = 256 - strength;
			var red = (((background.R & 248) * remaining >> 8) + (216 * strength >> 8)) >> 3;
			var green = (((background.G & 252) * remaining >> 8) + (216 * strength >> 8)) >> 2;
			var blue = (((background.B & 248) * remaining >> 8) + (255 * strength >> 8)) >> 3;
			return Color.FromArgb((red << 3) | (red >> 2), (green << 2) | (green >> 4), (blue << 3) | (blue >> 2));
		}

		// Three-dimensional Bresenham; the final endpoint is excluded.
		public static IEnumerable<(int X, int Y, int Depth)> Pixels(int x, int y, int depth, int endX, int endY, int endDepth)
		{
			if (x > endX)
			{
				(x, endX) = (endX, x);
				(y, endY) = (endY, y);
				(depth, endDepth) = (endDepth, depth);
			}

			var dx = endX - x;
			var dy = Math.Abs(endY - y);
			var dz = Math.Abs(endDepth - depth);
			var stepY = endY >= y ? 1 : -1;
			var stepDepth = endDepth >= depth ? 1 : -1;

			if (dz > dx && dz > dy)
			{
				var errorX = 2 * dx - dz;
				var errorY = 2 * dy - dz;
				for (var i = 0; i < dz; i++)
				{
					yield return (x, y, depth);
					if (errorY > 0) { y += stepY; errorY -= 2 * dz; }
					if (errorX > 0) { x++; errorX -= 2 * dz; }
					depth += stepDepth;
					errorX += 2 * dx;
					errorY += 2 * dy;
				}
			}
			else if (dx > dy)
			{
				var errorY = 2 * dy - dx;
				var errorDepth = 2 * dz - dx;
				for (var i = 0; i < dx; i++)
				{
					yield return (x, y, depth);
					if (errorY > 0) { y += stepY; errorY -= 2 * dx; }
					if (errorDepth > 0) { depth += stepDepth; errorDepth -= 2 * dx; }
					x++;
					errorY += 2 * dy;
					errorDepth += 2 * dz;
				}
			}
			else
			{
				var errorX = 2 * dx - dy;
				var errorDepth = 2 * dz - dy;
				for (var i = 0; i < dy; i++)
				{
					yield return (x, y, depth);
					if (errorX > 0) { x++; errorX -= 2 * dy; }
					if (errorDepth > 0) { depth += stepDepth; errorDepth -= 2 * dy; }
					y += stepY;
					errorX += 2 * dx;
					errorDepth += 2 * dz;
				}
			}
		}
	}

	public sealed class MissileTrailRenderable : IRenderable, IWorldPixelBlendRenderable
	{
		readonly WPos end;
		readonly int strength;
		float3 preparedStart, preparedFinish;
		int preparedStartDepth, preparedEndDepth;

		public MissileTrailRenderable(WPos start, WPos end, int strength, int zOffset = 0)
		{
			Pos = start;
			this.end = end;
			this.strength = strength;
			ZOffset = zOffset;
		}

		public WPos Pos { get; }
		public int ZOffset { get; }
		public bool IsDecoration => true;
		public IRenderable WithZOffset(int zOffset) => new MissileTrailRenderable(Pos, end, strength, zOffset);
		public IRenderable OffsetBy(in WVec offset) => new MissileTrailRenderable(Pos + offset, end + offset, strength, ZOffset);
		public IRenderable AsDecoration() => this;
		public IFinalizedRenderable PrepareRender(WorldRenderer wr) => this;

		public void Render(WorldRenderer wr)
		{
			if (strength < 8)
				return;

			var from = Pos;
			var to = end;
			var start = wr.Screen3DPxPosition(from);
			var finish = wr.Screen3DPxPosition(to);
			if (start.X > finish.X)
			{
				(start, finish) = (finish, start);
				(from, to) = (to, from);
			}

			var startDepth = -2 - Ra2PrismMath.ProjectedHeight(Traits.Rocketeer.FromWorld(from).Z);
			var endDepth = -2 - Ra2PrismMath.ProjectedHeight(Traits.Rocketeer.FromWorld(to).Z);
			var bounds = Rectangle.FromLTRB((int)Math.Min(start.X, finish.X), (int)Math.Min(start.Y, finish.Y),
				(int)Math.Max(start.X, finish.X) + 1, (int)Math.Max(start.Y, finish.Y) + 1);
			var pixels = Game.Renderer.ReadWorldPixels(bounds, out bounds);
			if (pixels.Length == 0)
				return;

			var scale = Game.Renderer.WorldDownscaleFactor;
			foreach (var point in ApocalypseMissileTrailMath.Pixels((int)start.X, (int)start.Y, startDepth,
				(int)finish.X, (int)finish.Y, endDepth))
			{
				if (point.X < bounds.Left || point.X >= bounds.Right || point.Y < bounds.Top || point.Y >= bounds.Bottom)
					continue;

				var offset = 4 * ((point.Y - bounds.Top) / scale * (bounds.Width / scale) + (point.X - bounds.Left) / scale);
				var color = ApocalypseMissileTrailMath.Blend565(
					Color.FromArgb(pixels[offset + 2], pixels[offset + 1], pixels[offset]), strength);
				pixels[offset] = color.B;
				pixels[offset + 1] = color.G;
				pixels[offset + 2] = color.R;
				var position = new float3(point.X, point.Y, start.Z + point.Y - start.Y - (point.Depth - startDepth));
				Game.Renderer.WorldRgbaColorRenderer.FillRect(position - new float3(0.5f, 0.5f, 0),
					position + new float3(0.5f, 0.5f, 0), color);
			}
		}

		public bool TryPreparePixelBlend(WorldRenderer wr, out Rectangle bounds)
		{
			if (strength < 8)
			{
				bounds = Rectangle.Empty;
				return false;
			}

			var from = Pos;
			var to = end;
			var start = wr.Screen3DPxPosition(from);
			var finish = wr.Screen3DPxPosition(to);
			if (start.X > finish.X)
			{
				(start, finish) = (finish, start);
				(from, to) = (to, from);
			}

			preparedStart = start;
			preparedFinish = finish;
			preparedStartDepth = -2 - Ra2PrismMath.ProjectedHeight(Traits.Rocketeer.FromWorld(from).Z);
			preparedEndDepth = -2 - Ra2PrismMath.ProjectedHeight(Traits.Rocketeer.FromWorld(to).Z);
			bounds = Rectangle.FromLTRB(
				(int)Math.Min(start.X, finish.X) - 1,
				(int)Math.Min(start.Y, finish.Y) - 1,
				(int)Math.Max(start.X, finish.X) + 2,
				(int)Math.Max(start.Y, finish.Y) + 2);
			return true;
		}

		public void BlendIntoPixels(byte[] worldPixels, byte[] overlayPixels, Rectangle sampledBounds, int overlayStride, int scale)
		{
			var worldStride = sampledBounds.Width / scale;
			var bLeft = sampledBounds.Left;
			var bTop = sampledBounds.Top;
			var bRight = sampledBounds.Right;
			var bBottom = sampledBounds.Bottom;
			foreach (var point in ApocalypseMissileTrailMath.Pixels((int)preparedStart.X, (int)preparedStart.Y, preparedStartDepth,
				(int)preparedFinish.X, (int)preparedFinish.Y, preparedEndDepth))
			{
				if (point.X < bLeft || point.X >= bRight || point.Y < bTop || point.Y >= bBottom)
					continue;

				var tx = scale == 1 ? point.X - bLeft : (point.X - bLeft) / scale;
				var ty = scale == 1 ? point.Y - bTop : (point.Y - bTop) / scale;
				var wOff = 4 * (ty * worldStride + tx);
				var color = ApocalypseMissileTrailMath.Blend565(
					Color.FromArgb(worldPixels[wOff + 2], worldPixels[wOff + 1], worldPixels[wOff]), strength);
				worldPixels[wOff] = color.B;
				worldPixels[wOff + 1] = color.G;
				worldPixels[wOff + 2] = color.R;

				var oOff = 4 * (ty * overlayStride + tx);
				overlayPixels[oOff] = color.B;
				overlayPixels[oOff + 1] = color.G;
				overlayPixels[oOff + 2] = color.R;
				overlayPixels[oOff + 3] = 255;
			}
		}

		public void EmitOverlayQuads(SpriteRenderer spriteRenderer, Sheet overlaySheet, Rectangle sampledBounds, int scale)
		{
			var sx = (int)preparedStart.X + 0.5f;
			var sy = (int)preparedStart.Y + 0.5f;
			var ex = (int)preparedFinish.X + 0.5f;
			var ey = (int)preparedFinish.Y + 0.5f;
			var startZ = preparedStart.Z;
			var endZ = preparedStart.Z + ((int)preparedFinish.Y - preparedStart.Y) - (preparedEndDepth - preparedStartDepth);
			var dx = ex - sx;
			var dy = ey - sy;
			var len = MathF.Sqrt(dx * dx + dy * dy);
			const float Pad = 2f;
			var invW = 1f / (overlaySheet.Size.Width * scale);
			var invH = 1f / (overlaySheet.Size.Height * scale);
			var left = sampledBounds.Left;
			var top = sampledBounds.Top;

			float3 a, b, c, d;
			if (len < 0.001f)
			{
				a = new float3(sx - Pad, sy - Pad, startZ);
				b = new float3(sx + Pad, sy - Pad, startZ);
				c = new float3(sx + Pad, sy + Pad, startZ);
				d = new float3(sx - Pad, sy + Pad, startZ);
			}
			else
			{
				var ux = dx / len;
				var uy = dy / len;
				var px = -uy * Pad;
				var py = ux * Pad;
				var zSlope = (endZ - startZ) / len;
				var s0x = sx - ux * Pad;
				var s0y = sy - uy * Pad;
				var s0z = startZ - zSlope * Pad;
				var e0x = ex + ux * Pad;
				var e0y = ey + uy * Pad;
				var e0z = endZ + zSlope * Pad;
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

		public void RenderDebugGeometry(WorldRenderer wr) { }
		public Rectangle ScreenBounds(WorldRenderer wr) => Rectangle.Empty;
	}
}
