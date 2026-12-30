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
	public sealed class Ra2SmoothArcRenderable : IRenderable, IFinalizedRenderable
	{
		readonly WPos start, end;
		readonly WAngle angle;
		readonly Color color;
		readonly float outerHalfWidth, coreHalfWidth;
		readonly float intensity;
		readonly int minSegments;
		readonly bool aboveShroud;
		readonly WDist depthOffset;

		public Ra2SmoothArcRenderable(WPos start, WPos end, WAngle angle, int minSegments,
			Color color, float outerHalfWidth, float coreHalfWidth, float intensity,
			int zOffset, WDist depthOffset, bool aboveShroud = false)
		{
			Pos = start;
			this.start = start;
			this.end = end;
			this.angle = angle;
			this.minSegments = Math.Max(16, minSegments);
			this.color = color;
			this.outerHalfWidth = Math.Max(0.5f, outerHalfWidth);
			this.coreHalfWidth = Math.Max(0.4f, coreHalfWidth);
			this.intensity = Math.Clamp(intensity, 0f, 1f);
			ZOffset = zOffset;
			this.depthOffset = depthOffset;
			this.aboveShroud = aboveShroud;
		}

		public WPos Pos { get; }
		public int ZOffset { get; }
		public bool IsDecoration => true;

		public IRenderable WithZOffset(int zOffset) => new Ra2SmoothArcRenderable(start, end, angle, minSegments,
			color, outerHalfWidth, coreHalfWidth, intensity, zOffset, depthOffset, aboveShroud);

		public IRenderable OffsetBy(in WVec offset) => new Ra2SmoothArcRenderable(start + offset, end + offset, angle, minSegments,
			color, outerHalfWidth, coreHalfWidth, intensity, ZOffset, depthOffset, aboveShroud);

		public IRenderable AsDecoration() => this;
		public IFinalizedRenderable PrepareRender(WorldRenderer wr) => this;

		public void Render(WorldRenderer wr)
		{
			if (intensity <= 0.01f)
				return;

			var dist = (end - start).HorizontalLength;
			var segments = Math.Clamp(Math.Max(minSegments, dist / 256), 24, 64);

			var pts = new float3[segments + 1];
			var safeZ = aboveShroud ? wr.Screen3DPosition(wr.Viewport.CenterPosition).Z : 0f;
			var depth = aboveShroud ? 0f : wr.ScreenVectorComponents(new WVec(0, depthOffset.Length, depthOffset.Length)).Z;

			for (var i = 0; i <= segments; i++)
			{
				var wp = WPos.LerpQuadratic(start, end, angle, i, segments);
				var sp = wr.Screen3DPosition(wp);
				pts[i] = aboveShroud ? new float3(sp.X, sp.Y, safeZ) : sp + new float3(0, 0, depth);
			}

			var normals = ComputeSmoothNormals(pts);
			if (normals == null)
				return;

			var renderer = Game.Renderer.WorldRgbaColorRenderer;

			// Soft additive outer glow fading smoothly to 0 alpha at both edges.
			var outerAlpha = (int)(150 * intensity);
			if (outerAlpha > 0)
			{
				var outerCenter = Color.FromArgb(outerAlpha, color.R, color.G, color.B);
				DrawSoftRibbon(renderer, pts, normals, outerHalfWidth, outerCenter);
			}

			// Thin bright core tinted toward white for a crisp, smooth glowing center.
			var coreAlpha = (int)(245 * intensity);
			if (coreAlpha > 0)
			{
				var coreR = (int)(color.R + (255 - color.R) * 0.72f);
				var coreG = (int)(color.G + (255 - color.G) * 0.72f);
				var coreB = (int)(color.B + (255 - color.B) * 0.72f);
				var coreCenter = Color.FromArgb(coreAlpha, coreR, coreG, coreB);
				DrawSoftRibbon(renderer, pts, normals, coreHalfWidth, coreCenter);
			}
		}

		static float2[] ComputeSmoothNormals(float3[] pts)
		{
			var count = pts.Length;
			var tangents = new float2[count - 1];
			var anyValid = false;

			for (var i = 0; i < count - 1; i++)
			{
				var dx = pts[i + 1].X - pts[i].X;
				var dy = pts[i + 1].Y - pts[i].Y;
				var len = MathF.Sqrt(dx * dx + dy * dy);
				if (len > 0.001f)
				{
					tangents[i] = new float2(dx / len, dy / len);
					anyValid = true;
				}
			}

			if (!anyValid)
				return null;

			// Fill any degenerate segment tangent from its neighbor.
			for (var i = 1; i < tangents.Length; i++)
				if (tangents[i].LengthSquared < 0.0001f)
					tangents[i] = tangents[i - 1];

			for (var i = tangents.Length - 2; i >= 0; i--)
				if (tangents[i].LengthSquared < 0.0001f)
					tangents[i] = tangents[i + 1];

			var normals = new float2[count];
			for (var i = 0; i < count; i++)
			{
				float2 t;
				if (i == 0)
					t = tangents[0];
				else if (i == count - 1)
					t = tangents[^1];
				else
				{
					var sum = tangents[i - 1] + tangents[i];
					var len = MathF.Sqrt(sum.LengthSquared);
					t = len > 0.001f ? sum / len : tangents[i];
				}

				normals[i] = new float2(-t.Y, t.X);
			}

			return normals;
		}

		static void DrawSoftRibbon(RgbaColorRenderer renderer, float3[] pts, float2[] normals, float halfWidth, Color centerColor)
		{
			var edgeColor = Color.FromArgb(0, centerColor.R, centerColor.G, centerColor.B);
			for (var i = 0; i < pts.Length - 1; i++)
			{
				var c0 = pts[i];
				var c1 = pts[i + 1];
				var n0 = new float3(normals[i].X * halfWidth, normals[i].Y * halfWidth, 0f);
				var n1 = new float3(normals[i + 1].X * halfWidth, normals[i + 1].Y * halfWidth, 0f);

				var l0 = c0 - n0;
				var r0 = c0 + n0;
				var l1 = c1 - n1;
				var r1 = c1 + n1;

				// Left half: edge (transparent) -> center (glowing)
				renderer.FillRect(l0, c0, c1, l1, edgeColor, centerColor, centerColor, edgeColor, BlendMode.Additive);

				// Right half: center (glowing) -> edge (transparent)
				renderer.FillRect(c0, r0, r1, c1, centerColor, edgeColor, edgeColor, centerColor, BlendMode.Additive);
			}
		}

		public void RenderDebugGeometry(WorldRenderer wr) { }
		public Rectangle ScreenBounds(WorldRenderer wr) => Rectangle.Empty;
	}
}
