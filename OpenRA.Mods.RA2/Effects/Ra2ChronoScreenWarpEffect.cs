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
using OpenRA.Effects;
using OpenRA.Graphics;
using OpenRA.Primitives;

namespace OpenRA.Mods.RA2.Effects
{
	/// <summary>
	/// Authentic Yuri's Revenge Action 127 (ChronoScreenEffect) live-framebuffer time-shift distortion.
	/// Refracts the real rendered battlefield through a staggered grid of small circular lens-bubble
	/// pockets combined with a concentric radial wormhole wave, then smoothly unwinds back to normal.
	/// </summary>
	public sealed class Ra2ChronoScreenWarpEffect : IEffect, IEffectAboveShroud
	{
		readonly World world;
		readonly int durationTicks;
		int age;

		public Ra2ChronoScreenWarpEffect(World world, int durationTicks)
		{
			this.world = world;
			this.durationTicks = Math.Max(30, durationTicks);
		}

		public void Tick(World w)
		{
			age++;
			if (age >= durationTicks)
				w.AddFrameEndTask(ww => ww.Remove(this));
		}

		public IEnumerable<IRenderable> Render(WorldRenderer wr)
		{
			yield break;
		}

		public IEnumerable<IRenderable> RenderAboveShroud(WorldRenderer wr)
		{
			if (age >= durationTicks)
				yield break;

			var progress = Math.Clamp((float)age / durationTicks, 0f, 1f);
			yield return new Ra2ChronoScreenWarpRenderable(wr.Viewport.CenterPosition, progress);
		}
	}

	public sealed class Ra2ChronoScreenWarpRenderable : IRenderable, IWorldPixelBlendRenderable
	{
		// Staggered hexagonal-like circular bubble-lens tile (power-of-two friendly sizes).
		const int TileW = 56;
		const int TileH = 48;
		const int HalfTileW = TileW / 2;
		const int HalfTileH = TileH / 2;
		const int SinTableSize = 512;
		const int SinTableMask = SinTableSize - 1;

		// Precomputed per-tile circular refraction & swirl offsets (scaled by 256) and rim glow (0..255).
		static readonly short[] BubbleRadX = new short[TileW * TileH];
		static readonly short[] BubbleRadY = new short[TileW * TileH];
		static readonly short[] BubbleSwirlX = new short[TileW * TileH];
		static readonly short[] BubbleSwirlY = new short[TileW * TileH];
		static readonly byte[] BubbleRim = new byte[TileW * TileH];
		static readonly byte[] BubbleMask = new byte[TileW * TileH];
		static readonly short[] SinLut = new short[SinTableSize];

		static Ra2ChronoScreenWarpRenderable()
		{
			for (var i = 0; i < SinTableSize; i++)
				SinLut[i] = (short)Math.Round(Math.Sin(i * (Math.PI * 2.0 / SinTableSize)) * 256.0);

			const float MaxR = 23.5f;
			for (var y = 0; y < TileH; y++)
			{
				var dy = (y + 0.5f) - HalfTileH;
				for (var x = 0; x < TileW; x++)
				{
					var dx = (x + 0.5f) - HalfTileW;
					var dist = MathF.Sqrt(dx * dx + dy * dy);
					var idx = y * TileW + x;

					if (dist >= MaxR || dist < 0.001f)
					{
						BubbleRadX[idx] = 0;
						BubbleRadY[idx] = 0;
						BubbleSwirlX[idx] = 0;
						BubbleSwirlY[idx] = 0;
						BubbleRim[idx] = 0;
						BubbleMask[idx] = 0;
						continue;
					}

					var rn = dist / MaxR; // 0 at bubble center, 1 at rim
					var invD = 1f / dist;
					var nx = dx * invD;
					var ny = dy * invD;

					// Spherical dome lens refraction: pulls inner pixels outward & pinches smoothly at the rim.
					var dome = MathF.Sin(rn * MathF.PI);
					var mag = dome * (1f - 0.25f * rn) * 14f;
					BubbleRadX[idx] = (short)Math.Round(nx * mag * 256f);
					BubbleRadY[idx] = (short)Math.Round(ny * mag * 256f);

					// Gentle vortex twist inside each circular bubble.
					var swirlMag = dome * (1f - rn * 0.5f) * 9f;
					BubbleSwirlX[idx] = (short)Math.Round(-ny * swirlMag * 256f);
					BubbleSwirlY[idx] = (short)Math.Round(nx * swirlMag * 256f);

					// Subtle refractive highlight on bubble edge (zero harsh neon lines).
					var rim = MathF.Exp(-((rn - 0.84f) * (rn - 0.84f)) / 0.028f);
					BubbleRim[idx] = (byte)Math.Clamp((int)Math.Round(rim * 255f), 0, 255);
					BubbleMask[idx] = (byte)Math.Clamp((int)Math.Round(dome * 255f), 0, 255);
				}
			}
		}

		readonly float progress;
		Rectangle preparedBounds;

		public Ra2ChronoScreenWarpRenderable(WPos pos, float progress)
		{
			Pos = pos;
			this.progress = progress;
		}

		public WPos Pos { get; }
		public int ZOffset => 10000;
		public bool IsDecoration => true;

		public IRenderable WithZOffset(int zOffset) => this;
		public IRenderable OffsetBy(in WVec offset) => new Ra2ChronoScreenWarpRenderable(Pos + offset, progress);
		public IRenderable AsDecoration() => this;
		public IFinalizedRenderable PrepareRender(WorldRenderer wr) => this;

		public static float ComputeEnvelopeIntensity(float progress)
		{
			var p = Math.Clamp(progress, 0f, 1f);
			if (p < 0.14f)
			{
				var t = p / 0.14f;
				return t * t * (3f - 2f * t);
			}

			if (p > 0.48f)
			{
				var t = (1f - p) / 0.52f;
				return t * t * (3f - 2f * t);
			}

			return 1f;
		}

		public bool TryPreparePixelBlend(WorldRenderer wr, out Rectangle bounds)
		{
			var intensity = ComputeEnvelopeIntensity(progress);
			if (intensity <= 0.005f)
			{
				bounds = Rectangle.Empty;
				return false;
			}

			var tl = wr.Viewport.TopLeft;
			var br = wr.Viewport.BottomRight;
			bounds = Rectangle.FromLTRB(tl.X, tl.Y, br.X, br.Y);
			preparedBounds = bounds;
			return bounds.Width > 0 && bounds.Height > 0;
		}

		public void BlendIntoPixels(byte[] worldPixels, byte[] overlayPixels, Rectangle sampledBounds, int overlayStride, int scale)
		{
			if (scale < 1)
				scale = 1;

			var pw = sampledBounds.Width / scale;
			var ph = sampledBounds.Height / scale;
			if (pw <= 0 || ph <= 0)
				return;

			BlendChronoWarpPixels(worldPixels, overlayPixels, pw, ph, pw, overlayStride, progress);
		}

		public static void BlendChronoWarpPixels(
			byte[] worldPixels,
			byte[] overlayPixels,
			int pw,
			int ph,
			int worldStride,
			int overlayStride,
			float progress)
		{
			var intensity = ComputeEnvelopeIntensity(progress);
			if (intensity <= 0.005f || pw <= 0 || ph <= 0)
				return;

			// Amplitude in 8.8 fixed point (256 = 1.0x LUT displacement).
			var pulse = 0.85f + 0.15f * MathF.Sin(progress * MathF.PI * 8f);
			var radAmp = (int)Math.Round(intensity * pulse * 270f);
			var swirlAmp = (int)Math.Round(intensity * MathF.Sin(progress * MathF.PI * 5f + 0.6f) * 240f);
			var globalWaveAmp = (int)Math.Round(intensity * 10.5f);

			// Subtle cool-blue temporal color shift + gentle refractive rim lift (no flat neon rings).
			var tintStrength = (int)Math.Round(intensity * 62f);
			var rimBoostScale = (int)Math.Round(intensity * 58f);

			// Slowly drift the bubble grid radially/diagonally so the ripples feel alive like water/spacetime.
			var driftX = (int)Math.Round(MathF.Sin(progress * MathF.PI * 4f) * 14f);
			var driftY = (int)Math.Round(MathF.Cos(progress * MathF.PI * 3f) * 12f);
			var phaseIdx = (int)Math.Round(progress * SinTableSize * 3.5f);

			var cx = pw >> 1;
			var cy = ph >> 1;
			var maxX = pw - 1;
			var maxY = ph - 1;

			for (var y = 0; y < ph; y++)
			{
				var wy = y + driftY;
				var tileRow = wy >= 0 ? wy / TileH : ((wy - TileH + 1) / TileH);
				var ly = wy - tileRow * TileH;
				var rowShift = (tileRow & 1) != 0 ? HalfTileW : 0;
				var lutRow = ly * TileW;

				// Global concentric-like horizontal/vertical wave component per scanline (1 LUT read/row).
				var dyCenter = y - cy;
				var absDy = dyCenter < 0 ? -dyCenter : dyCenter;
				var rowWaveX = (SinLut[(absDy * 4 - phaseIdx) & SinTableMask] * globalWaveAmp) >> 8;

				var dstRowOff = y * overlayStride;

				for (var x = 0; x < pw; x++)
				{
					var wx = x + driftX + rowShift;
					var lx = wx % TileW;
					if (lx < 0)
						lx += TileW;

					var lutIdx = lutRow + lx;

					// Combine local circular bubble-lens refraction + swirl + global ripple wave.
					var dxCenter = x - cx;
					var absDx = dxCenter < 0 ? -dxCenter : dxCenter;
					var approxR = (absDx > absDy ? absDx + (absDy >> 1) : absDy + (absDx >> 1));
					var radialSin = SinLut[(approxR * 3 - phaseIdx) & SinTableMask];
					var waveOffX = rowWaveX + ((radialSin * globalWaveAmp) >> 9);
					var waveOffY = (SinLut[(absDx * 4 + phaseIdx) & SinTableMask] * globalWaveAmp) >> 8;

					var dispX = ((BubbleRadX[lutIdx] * radAmp + BubbleSwirlX[lutIdx] * swirlAmp) >> 16) + waveOffX;
					var dispY = ((BubbleRadY[lutIdx] * radAmp + BubbleSwirlY[lutIdx] * swirlAmp) >> 16) + waveOffY;

					var sx = x + dispX;
					var sy = y + dispY;
					if (sx < 0) sx = 0;
					else if (sx > maxX) sx = maxX;
					if (sy < 0) sy = 0;
					else if (sy > maxY) sy = maxY;

					var srcOff = 4 * (sy * worldStride + sx);
					var b = (int)worldPixels[srcOff];
					var g = (int)worldPixels[srcOff + 1];
					var r = (int)worldPixels[srcOff + 2];

					// Subtle YR chrono temporal color grade (cool electric cyan-blue sheen inside lenses).
					if (tintStrength > 0)
					{
						var luma = (r * 77 + g * 150 + b * 29) >> 8;
						var maskWeight = (BubbleMask[lutIdx] * tintStrength) >> 8;
						var totalTint = (tintStrength >> 1) + maskWeight;
						r = r + (((luma - r) * totalTint) >> 8);
						g = g + ((((luma + 22) - g) * totalTint) >> 8);
						b = b + ((((luma + 58) - b) * totalTint) >> 8);
					}

					var rim = BubbleRim[lutIdx];
					if (rim > 0)
					{
						var lift = (rim * rimBoostScale) >> 8;
						r += lift >> 2;
						g += (lift * 3) >> 2;
						b += lift;
					}

					if (r < 0) r = 0; else if (r > 255) r = 255;
					if (g < 0) g = 0; else if (g > 255) g = 255;
					if (b < 0) b = 0; else if (b > 255) b = 255;

					var dstOff = 4 * (dstRowOff + x);
					overlayPixels[dstOff] = (byte)b;
					overlayPixels[dstOff + 1] = (byte)g;
					overlayPixels[dstOff + 2] = (byte)r;
					overlayPixels[dstOff + 3] = 255;
				}
			}
		}

		public void EmitOverlayQuads(SpriteRenderer spriteRenderer, Sheet overlaySheet, Rectangle sampledBounds, int scale)
		{
			var invW = 1f / (overlaySheet.Size.Width * scale);
			var invH = 1f / (overlaySheet.Size.Height * scale);
			var left = (float)sampledBounds.Left;
			var top = (float)sampledBounds.Top;
			var right = (float)sampledBounds.Right;
			var bottom = (float)sampledBounds.Bottom;
			var uMax = sampledBounds.Width * invW;
			var vMax = sampledBounds.Height * invH;

			var a = new float3(left, top, 0f);
			var b = new float3(right, top, 0f);
			var c = new float3(right, bottom, 0f);
			var d = new float3(left, bottom, 0f);

			spriteRenderer.DrawRgbaQuad(overlaySheet,
				a, new float2(0f, 0f),
				b, new float2(uMax, 0f),
				c, new float2(uMax, vMax),
				d, new float2(0f, vMax),
				BlendMode.Alpha);
		}

		public void Render(WorldRenderer wr) { }
		public void RenderDebugGeometry(WorldRenderer wr) { }
		public Rectangle ScreenBounds(WorldRenderer wr) => preparedBounds;
	}
}
