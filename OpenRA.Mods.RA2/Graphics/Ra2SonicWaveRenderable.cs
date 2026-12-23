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
	/// <summary>
	/// RA2 1.006 Dolphin WaveClass (WaveType = 0, Sonic) pixel refraction renderable.
	/// Classic RA2 sonic wave behavior:
	/// WaveTable (sin(i * 0.125) * 12.0 + 0.49) &amp; BoostTable (110 + 8 * i).
	/// 8-way screen displacement direction &amp; 13-entry pixel shift table (0,0,1x5,2x3,3x3).
	/// WaveClass::Draw_Sonic_Pixel (displaced pixel read, G/B boost, R unchanged).
	/// amp;: 6-vertex traveling hexagon ribbon (+-100 leptons width, +-30 leptons shoulder inset).
	/// </summary>
	public sealed class Ra2SonicWaveRenderable : IRenderable, IWorldPixelBlendRenderable
	{
		// 100 leptons = 400 WDist half-width; 30 leptons = 120 WDist tip shoulder inset.
		const float FlankHalfWidthWDist = 400f;
		const float FlankInsetWDist = 120f;

		// abs((short)(sin(i * 0.125) * 12.0 + 0.49)) in 0..12.
		static readonly int[] WaveTable = BuildWaveTable();

		// Lookup wave widths [0..12] = 110 + 8 * i.
		internal static readonly int[] BoostTable =
		{
			110, 118, 126, 134, 142, 150, 158, 166, 174, 182, 190, 198, 206
		};

		// 13-entry shift magnitude along beam 8-way screen direction.
		internal static readonly int[] ShiftTable =
		{
			0, 0, 1, 1, 1, 1, 1, 2, 2, 2, 3, 3, 3
		};

		readonly WPos source;
		readonly WPos target;
		readonly float headT;
		readonly float tailT;
		readonly int wavePhase;
		readonly WDist depthOffset;

		// Prepared per-frame screen geometry for IWorldPixelBlendRenderable batching.
		readonly float3[] poly = new float3[6];
		float2 preparedSourceScreen;
		float3 preparedTailCenter;
		float3 preparedHeadCenter;
		float preparedHalfWidthPx;
		int preparedDirX;
		int preparedDirY;

		static int[] BuildWaveTable()
		{
			var table = new int[2048];
			for (var i = 0; i < table.Length; i++)
			{
				var raw = (int)(Math.Sin(i * 0.125) * 12.0 + 0.49);
				var mag = Math.Abs(raw);
				table[i] = mag > 12 ? 12 : mag;
			}

			return table;
		}

		public Ra2SonicWaveRenderable(WPos source, WPos target, float headT, float tailT,
			int wavePhase, int zOffset, WDist depthOffset)
		{
			this.source = source;
			this.target = target;
			this.headT = headT;
			this.tailT = tailT;
			this.wavePhase = wavePhase;
			ZOffset = zOffset;
			this.depthOffset = depthOffset;

			var midT = (int)Math.Clamp((headT + tailT) * 512f, 0f, 1024f);
			Pos = WPos.Lerp(source, target, midT, 1024);
		}

		public WPos Pos { get; }
		public int ZOffset { get; }
		public bool IsDecoration => true;

		public IRenderable WithZOffset(int zOffset) =>
			new Ra2SonicWaveRenderable(source, target, headT, tailT, wavePhase, zOffset, depthOffset);

		public IRenderable OffsetBy(in WVec offset) =>
			new Ra2SonicWaveRenderable(source + offset, target + offset, headT, tailT, wavePhase, ZOffset, depthOffset);

		public IRenderable AsDecoration() => this;
		public IFinalizedRenderable PrepareRender(WorldRenderer wr) => this;

		bool PrepareGeometry(WorldRenderer wr, out Rectangle bounds)
		{
			bounds = Rectangle.Empty;
			if (headT <= tailT + 0.0001f)
				return false;

			var dx = (float)(target.X - source.X);
			var dy = (float)(target.Y - source.Y);
			var dz = (float)(target.Z - source.Z);
			var horizLen = MathF.Sqrt(dx * dx + dy * dy);
			if (horizLen < 1f)
				return false;

			var fx = dx / horizLen;
			var fy = dy / horizLen;
			var px = -fy;
			var py = fx;
			var inset = MathF.Min(FlankInsetWDist, horizLen * 0.25f);

			// Exact corridor anchors:
			// sourceLeft/Right  = source + inset * dir +- 400 * perp
			// targetLeft/Right  = target - inset * dir +- 400 * perp
			var srcLeft = new WPos(
				source.X + (int)(inset * fx - FlankHalfWidthWDist * px),
				source.Y + (int)(inset * fy - FlankHalfWidthWDist * py),
				source.Z);
			var srcRight = new WPos(
				source.X + (int)(inset * fx + FlankHalfWidthWDist * px),
				source.Y + (int)(inset * fy + FlankHalfWidthWDist * py),
				source.Z);
			var tgtLeft = new WPos(
				target.X + (int)(-inset * fx - FlankHalfWidthWDist * px),
				target.Y + (int)(-inset * fy - FlankHalfWidthWDist * py),
				target.Z);
			var tgtRight = new WPos(
				target.X + (int)(-inset * fx + FlankHalfWidthWDist * px),
				target.Y + (int)(-inset * fy + FlankHalfWidthWDist * py),
				target.Z);

			// Exact 6-vertex traveling wave polygon.
			var v0 = LerpPos(srcLeft, tgtLeft, headT);
			var v1 = LerpPos(source, target, headT);
			var v2 = LerpPos(srcRight, tgtRight, headT);
			var v3 = LerpPos(srcRight, tgtRight, tailT);
			var v4 = LerpPos(source, target, tailT);
			var v5 = LerpPos(srcLeft, tgtLeft, tailT);

			var depth = wr.ScreenVectorComponents(new WVec(0, depthOffset.Length, depthOffset.Length)).Z;
			var depthVec = new float3(0, 0, depth);

			poly[0] = wr.Screen3DPxPosition(v0) + depthVec;
			poly[1] = wr.Screen3DPxPosition(v1) + depthVec;
			poly[2] = wr.Screen3DPxPosition(v2) + depthVec;
			poly[3] = wr.Screen3DPxPosition(v3) + depthVec;
			poly[4] = wr.Screen3DPxPosition(v4) + depthVec;
			poly[5] = wr.Screen3DPxPosition(v5) + depthVec;

			var srcScreen = wr.Screen3DPxPosition(source);
			var tgtScreen = wr.Screen3DPxPosition(target);
			preparedSourceScreen = srcScreen.XY;
			preparedHeadCenter = poly[1];
			preparedTailCenter = poly[4];

			var sdx = tgtScreen.X - srcScreen.X;
			var sdy = tgtScreen.Y - srcScreen.Y;
			if (MathF.Abs(sdx) < 0.001f && MathF.Abs(sdy) < 0.001f)
				return false;

			// Quantize screen direction from source to target into 8-way (dirX, dirY) per.
			ComputeScreenOctantDirection(sdx, sdy, out preparedDirX, out preparedDirY);

			var minX = poly[0].X;
			var maxX = poly[0].X;
			var minY = poly[0].Y;
			var maxY = poly[0].Y;
			for (var i = 1; i < 6; i++)
			{
				if (poly[i].X < minX) minX = poly[i].X;
				if (poly[i].X > maxX) maxX = poly[i].X;
				if (poly[i].Y < minY) minY = poly[i].Y;
				if (poly[i].Y > maxY) maxY = poly[i].Y;
			}

			// Compute screen-space half-width for tight EmitOverlayQuads geometry.
			var halfW0 = MathF.Sqrt((poly[0].X - poly[1].X) * (poly[0].X - poly[1].X) + (poly[0].Y - poly[1].Y) * (poly[0].Y - poly[1].Y));
			var halfW2 = MathF.Sqrt((poly[2].X - poly[1].X) * (poly[2].X - poly[1].X) + (poly[2].Y - poly[1].Y) * (poly[2].Y - poly[1].Y));
			preparedHalfWidthPx = MathF.Max(halfW0, halfW2) + 4f;

			// Pad bounds so displaced pixel samples (shift up to 3 pixels along dir) remain inside sampledBounds.
			var scale = Math.Max(1, Game.Renderer.WorldDownscaleFactor);
			var pad = 4 * scale + 2;
			bounds = Rectangle.FromLTRB(
				(int)MathF.Floor(minX) - pad,
				(int)MathF.Floor(minY) - pad,
				(int)MathF.Ceiling(maxX) + pad + 1,
				(int)MathF.Ceiling(maxY) + pad + 1);
			return bounds.Width > 0 && bounds.Height > 0;
		}

		static WPos LerpPos(WPos a, WPos b, float t)
		{
			return new WPos(
				a.X + (int)((b.X - a.X) * t),
				a.Y + (int)((b.Y - a.Y) * t),
				a.Z + (int)((b.Z - a.Z) * t));
		}

		internal static void ComputeScreenOctantDirection(float sdx, float sdy, out int dirX, out int dirY)
		{
			// 8 octants around the circle (45 deg sectors): E, SE, S, SW, W, NW, N, NE.
			var angle = MathF.Atan2(sdy, sdx);
			var octant = ((int)MathF.Round(angle / (MathF.PI / 4f)) % 8 + 8) % 8;
			switch (octant)
			{
				case 0: dirX = 1; dirY = 0; break;
				case 1: dirX = 1; dirY = 1; break;
				case 2: dirX = 0; dirY = 1; break;
				case 3: dirX = -1; dirY = 1; break;
				case 4: dirX = -1; dirY = 0; break;
				case 5: dirX = -1; dirY = -1; break;
				case 6: dirX = 0; dirY = -1; break;
				default: dirX = 1; dirY = -1; break;
			}
		}

		public bool TryPreparePixelBlend(WorldRenderer wr, out Rectangle bounds)
		{
			return PrepareGeometry(wr, out bounds);
		}

		public void BlendIntoPixels(byte[] worldPixels, byte[] overlayPixels, Rectangle sampledBounds, int overlayStride, int scale)
		{
			if (scale < 1)
				scale = 1;

			var pw = sampledBounds.Width / scale;
			var ph = sampledBounds.Height / scale;
			if (pw <= 0 || ph <= 0)
				return;

			Span<float> vx = stackalloc float[6];
			Span<float> vy = stackalloc float[6];
			var invScale = 1f / scale;
			var bLeft = sampledBounds.Left;
			var bTop = sampledBounds.Top;

			for (var i = 0; i < 6; i++)
			{
				vx[i] = (poly[i].X - bLeft) * invScale;
				vy[i] = (poly[i].Y - bTop) * invScale;
			}

			var srcTx = (preparedSourceScreen.X - bLeft) * invScale;
			var srcTy = (preparedSourceScreen.Y - bTop) * invScale;

			RasterizeSonicPolygon(
				vx, vy, srcTx, srcTy,
				preparedDirX, preparedDirY, wavePhase,
				worldPixels, overlayPixels, pw, ph, pw, overlayStride, scale);
		}

		internal static void RasterizeSonicPolygon(
			ReadOnlySpan<float> vx, ReadOnlySpan<float> vy,
			float srcTx, float srcTy,
			int dirX, int dirY, int wavePhase,
			byte[] worldPixels, byte[] overlayPixels,
			int pw, int ph, int worldStride, int overlayStride, int scale)
		{
			var minYf = vy[0];
			var maxYf = vy[0];
			for (var i = 1; i < 6; i++)
			{
				if (vy[i] < minYf) minYf = vy[i];
				if (vy[i] > maxYf) maxYf = vy[i];
			}

			var minTy = Math.Max(0, (int)MathF.Floor(minYf));
			var maxTy = Math.Min(ph - 1, (int)MathF.Ceiling(maxYf));
			if (minTy > maxTy)
				return;

			Span<float> intersections = stackalloc float[6];
			var tableLen = WaveTable.Length;

			for (var ty = minTy; ty <= maxTy; ty++)
			{
				var scanY = ty + 0.5f;
				var count = 0;

				for (var i = 0; i < 6; i++)
				{
					var j = i == 5 ? 0 : i + 1;
					var y0 = vy[i];
					var y1 = vy[j];
					if ((y0 <= scanY && y1 > scanY) || (y1 <= scanY && y0 > scanY))
					{
						var t = (scanY - y0) / (y1 - y0);
						intersections[count++] = vx[i] + t * (vx[j] - vx[i]);
					}
				}

				if (count < 2)
					continue;

				// Insertion sort up to 6 scanline edge crossings.
				for (var i = 1; i < count; i++)
				{
					var key = intersections[i];
					var k = i - 1;
					while (k >= 0 && intersections[k] > key)
					{
						intersections[k + 1] = intersections[k];
						k--;
					}

					intersections[k + 1] = key;
				}

				var dyPx = (ty - srcTy) * scale;
				var dySq = dyPx * dyPx;
				var dstRowOff = ty * overlayStride;

				for (var p = 0; p + 1 < count; p += 2)
				{
					var xStart = Math.Max(0, (int)MathF.Ceiling(intersections[p] - 0.5f));
					var xEnd = Math.Min(pw - 1, (int)MathF.Floor(intersections[p + 1] - 0.5f));
					if (xStart > xEnd)
						continue;

					for (var tx = xStart; tx <= xEnd; tx++)
					{
						var dxPx = (tx - srcTx) * scale;
						var distPx = (int)MathF.Sqrt(dxPx * dxPx + dySq);
						var tblIdx = distPx + wavePhase;
						tblIdx %= tableLen;
						if (tblIdx < 0)
							tblIdx += tableLen;

						var waveIdx = WaveTable[tblIdx];
						var shift = ShiftTable[waveIdx];

						var sx = tx + dirX * shift;
						var sy = ty + dirY * shift;
						if (sx < 0) sx = 0;
						else if (sx >= pw) sx = pw - 1;
						if (sy < 0) sy = 0;
						else if (sy >= ph) sy = ph - 1;

						var srcOff = 4 * (sy * worldStride + sx);
						var srcB = worldPixels[srcOff];
						var srcG = worldPixels[srcOff + 1];
						var srcR = worldPixels[srcOff + 2];

						// Exact RA2 1.006: Red untouched; Green & Blue boosted by (c * BoostTable[waveIdx]) >> 8.
						var boost = BoostTable[waveIdx];
						var outG = srcG + ((srcG * boost) >> 8);
						var outB = srcB + ((srcB * boost) >> 8);
						if (outG > 255) outG = 255;
						if (outB > 255) outB = 255;

						var dstOff = 4 * (dstRowOff + tx);
						overlayPixels[dstOff] = (byte)outB;
						overlayPixels[dstOff + 1] = (byte)outG;
						overlayPixels[dstOff + 2] = srcR;
						overlayPixels[dstOff + 3] = 255;
					}
				}
			}
		}

		public void EmitOverlayQuads(SpriteRenderer spriteRenderer, Sheet overlaySheet, Rectangle sampledBounds, int scale)
		{
			var invW = 1f / (overlaySheet.Size.Width * scale);
			var invH = 1f / (overlaySheet.Size.Height * scale);
			var left = sampledBounds.Left;
			var top = sampledBounds.Top;

			var sx = preparedTailCenter.X;
			var sy = preparedTailCenter.Y;
			var ex = preparedHeadCenter.X;
			var ey = preparedHeadCenter.Y;
			var dx = ex - sx;
			var dy = ey - sy;
			var len = MathF.Sqrt(dx * dx + dy * dy);
			var endPad = 16f;
			var sidePad = preparedHalfWidthPx;

			float3 a, b, c, d;
			if (len < 0.001f)
			{
				var z = MathF.Max(preparedTailCenter.Z, preparedHeadCenter.Z);
				var pad = MathF.Max(sidePad, endPad);
				a = new float3(sx - pad, sy - pad, z);
				b = new float3(sx + pad, sy - pad, z);
				c = new float3(sx + pad, sy + pad, z);
				d = new float3(sx - pad, sy + pad, z);
			}
			else
			{
				var ux = dx / len;
				var uy = dy / len;
				var px = -uy * sidePad;
				var py = ux * sidePad;
				var zSlope = (preparedHeadCenter.Z - preparedTailCenter.Z) / len;
				var s0x = sx - ux * endPad;
				var s0y = sy - uy * endPad;
				var s0z = preparedTailCenter.Z - zSlope * endPad;
				var e0x = ex + ux * endPad;
				var e0y = ey + uy * endPad;
				var e0z = preparedHeadCenter.Z + zSlope * endPad;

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

		public void Render(WorldRenderer wr)
		{
			if (!PrepareGeometry(wr, out var bounds))
				return;

			var worldPixels = Game.Renderer.ReadWorldPixels(bounds, out var sampledBounds);
			if (worldPixels.Length == 0)
				return;

			var scale = Math.Max(1, Game.Renderer.WorldDownscaleFactor);
			var pw = sampledBounds.Width / scale;
			var ph = sampledBounds.Height / scale;
			if (pw <= 0 || ph <= 0)
				return;

			var overlay = new byte[4 * pw * ph];
			BlendIntoPixels(worldPixels, overlay, sampledBounds, pw, scale);

			var z = MathF.Max(preparedTailCenter.Z, preparedHeadCenter.Z);
			var colorRenderer = Game.Renderer.WorldRgbaColorRenderer;
			for (var ty = 0; ty < ph; ty++)
			{
				var py = sampledBounds.Top + ty * scale;
				var rowOff = ty * pw;
				for (var tx = 0; tx < pw; tx++)
				{
					var off = 4 * (rowOff + tx);
					if (overlay[off + 3] == 0)
						continue;

					var px = sampledBounds.Left + tx * scale;
					var color = Color.FromArgb(255, overlay[off + 2], overlay[off + 1], overlay[off]);
					colorRenderer.FillRect(new float3(px, py, z), new float3(px + scale, py + scale, z), color);
				}
			}
		}

		public void RenderDebugGeometry(WorldRenderer wr) { }
		public Rectangle ScreenBounds(WorldRenderer wr) => Rectangle.Empty;
	}
}
