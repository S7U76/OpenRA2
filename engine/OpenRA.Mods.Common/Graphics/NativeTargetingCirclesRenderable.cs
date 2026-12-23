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

using System.Collections.Generic;
using System.IO;
using OpenRA.Graphics;
using OpenRA.Primitives;

namespace OpenRA.Mods.Common.Graphics
{
	public sealed class NativeTargetingCirclesRenderable : IRenderable, IFinalizedRenderable
	{
		// Pixel spans from the shipping YR DrawEllipse, including both outlines drawn.
		static readonly Dictionary<int, short[]> Rings = LoadRings();
		readonly int[] radii;
		readonly Color color;

		static Dictionary<int, short[]> LoadRings()
		{
			using var stream = typeof(NativeTargetingCirclesRenderable).Assembly.GetManifestResourceStream(
				"OpenRA.Mods.Common.Graphics.NativeTargetingCircles.bin");
			using var reader = new BinaryReader(stream);
			var rings = new Dictionary<int, short[]>();
			var count = reader.ReadInt32();
			for (var i = 0; i < count; i++)
			{
				var radius = reader.ReadInt32();
				var spans = new short[reader.ReadInt32() * 3];
				for (var j = 0; j < spans.Length; j++)
					spans[j] = reader.ReadInt16();
				rings.Add(radius, spans);
			}

			return rings;
		}

		public NativeTargetingCirclesRenderable(WPos pos, int[] radii, Color color)
		{
			Pos = pos;
			this.radii = radii;
			this.color = color;
		}

		public static NativeTargetingCirclesRenderable AtMouse(WorldRenderer wr, int[] radii, Color color)
		{
			var cell = wr.Viewport.ViewToWorld(Viewport.LastMousePos);
			// TacticalClass: move the cell center by -126 leptons on both axes.
			return new NativeTargetingCirclesRenderable(wr.World.Map.CenterOfCell(cell) - new WVec(0, 713, 0), radii, color);
		}

		public WPos Pos { get; }
		public int ZOffset => 0;
		public bool IsDecoration => true;
		public IRenderable WithZOffset(int newOffset) => this;
		public IRenderable OffsetBy(in WVec vec) => new NativeTargetingCirclesRenderable(Pos + vec, radii, color);
		public IRenderable AsDecoration() => this;
		public IFinalizedRenderable PrepareRender(WorldRenderer wr) => this;

		static int Channel(int value, int pulse, int bits)
		{
			// ColorClass::Adjust divides by 256, then the surface packs RGB565.
			value -= value * pulse / 256;
			value -= value * 50 / 256;
			value >>= 8 - bits;
			return (value << (8 - bits)) | (value >> (2 * bits - 8));
		}

		public void Render(WorldRenderer wr)
		{
			var center = wr.Viewport.WorldToViewPx(wr.ScreenPosition(Pos));
			var scale = wr.Viewport.Zoom / Game.Settings.Graphics.UIScale;
			var phase = (wr.World.WorldTick * 6 / 5) % 20;
			var pulse = 10 * (phase <= 10 ? phase : 20 - phase);
			var direction = phase < 10 ? 1 : -1;
			foreach (var radius in radii)
			{
				pulse += direction * 10;
				if (pulse >= 100)
					direction = -1;
				else if (pulse <= 0)
					direction = 1;

				var tint = Color.FromArgb(Channel(color.R, pulse, 5), Channel(color.G, pulse, 6), Channel(color.B, pulse, 5));
				var spans = Rings[radius];
				for (var i = 0; i < spans.Length; i += 3)
				{
					var x = center.X + spans[i + 1] * scale;
					var y = center.Y + spans[i] * scale;
					Game.Renderer.RgbaColorRenderer.FillRect(new float3(x, y, 0),
						new float3(x + spans[i + 2] * scale, y + scale, 0), tint);
				}
			}
		}

		public void RenderDebugGeometry(WorldRenderer wr) { }
		public Rectangle ScreenBounds(WorldRenderer wr) => Rectangle.Empty;
	}
}
