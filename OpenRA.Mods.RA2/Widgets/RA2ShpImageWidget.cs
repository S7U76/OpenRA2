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
using OpenRA.Mods.Common.SpriteLoaders;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets
{
	/// <summary>
	/// Loads and caches original RA2 1.006 SHP (ShpTS) frames rendered with a PAL file using
	/// the exact RGB565 blitter semantics of RA2LoadScreen.
	/// </summary>
	public sealed class RA2ShpSpriteSet : IDisposable
	{
		readonly Sprite[] frames;
		public int FrameCount => frames.Length;
		public Size Size { get; }

		RA2ShpSpriteSet(Sprite[] frames, Size size)
		{
			this.frames = frames;
			Size = size;
		}

		public Sprite GetFrame(int index)
		{
			if (frames.Length == 0)
				return null;

			return frames[((index % frames.Length) + frames.Length) % frames.Length];
		}

		public static RA2ShpSpriteSet Load(ModData modData, string shpName, string palName, bool transparentIndex0 = false)
		{
			if (modData == null || string.IsNullOrEmpty(shpName) || string.IsNullOrEmpty(palName))
				return null;

			if (!modData.DefaultFileSystem.TryOpen(shpName, out var shpStream))
				return null;

			ISpriteFrame[] rawFrames;
			using (shpStream)
			{
				var loader = new ShpTSLoader();
				if (!loader.TryParseSprite(shpStream, shpName, out rawFrames, out _) || rawFrames.Length == 0)
					return null;
			}

			if (!modData.DefaultFileSystem.TryOpen(palName, out var palStream))
				return null;

			ImmutablePalette palette;
			using (palStream)
				palette = new ImmutablePalette(palStream, transparentIndex0 ? new[] { 0 } : Array.Empty<int>(), Array.Empty<int>());

			var sprites = new Sprite[rawFrames.Length];
			var size = rawFrames[0].FrameSize.Width > 0 && rawFrames[0].FrameSize.Height > 0
				? rawFrames[0].FrameSize
				: rawFrames[0].Size;
			for (var i = 0; i < rawFrames.Length; i++)
				sprites[i] = MakeSprite(rawFrames[i], palette, transparentIndex0);

			return new RA2ShpSpriteSet(sprites, size);
		}

		static Sprite MakeSprite(ISpriteFrame frame, IPalette colors, bool transparentIndex0)
		{
			var fullW = frame.FrameSize.Width > 0 ? frame.FrameSize.Width : frame.Size.Width;
			var fullH = frame.FrameSize.Height > 0 ? frame.FrameSize.Height : frame.Size.Height;
			var fullSize = new Size(fullW, fullH);
			var sheet = new Sheet(SheetType.BGRA, fullSize.NextPowerOf2());
			var pixels = sheet.GetData();
			var w = frame.Size.Width;
			var h = frame.Size.Height;
			var ox = (int)MathF.Round(frame.Offset.X + (fullW - w) / 2f);
			var oy = (int)MathF.Round(frame.Offset.Y + (fullH - h) / 2f);
			for (var y = 0; y < h; y++)
			{
				var dy = oy + y;
				if (dy < 0 || dy >= fullH)
					continue;

				for (var x = 0; x < w; x++)
				{
					var dx = ox + x;
					if (dx < 0 || dx >= fullW)
						continue;

					var idx = frame.Data[y * w + x];
					var dest = 4 * (dy * sheet.Size.Width + dx);
					if (transparentIndex0 && idx == 0)
					{
						pixels[dest] = 0;
						pixels[dest + 1] = 0;
						pixels[dest + 2] = 0;
						pixels[dest + 3] = 0;
						continue;
					}

					var color = colors[idx];
					pixels[dest] = Expand5((byte)color);
					pixels[dest + 1] = (byte)(color >> 8);
					pixels[dest + 2] = Expand5((byte)(color >> 16));
					pixels[dest + 3] = 255;
				}
			}

			sheet.ReleaseBuffer();
			sheet.GetTexture().ScaleFilter = TextureScaleFilter.Nearest;
			return new Sprite(sheet, new Rectangle(int2.Zero, fullSize), TextureChannel.RGBA);
		}

		static byte Expand5(byte value) => (byte)((value & 0xF8) | (value >> 5));

		public void Dispose()
		{
			foreach (var s in frames)
				s?.Sheet?.Dispose();
		}
	}

	public class RA2ShpImageWidget : Widget
	{
		readonly ModData modData;
		public string ShpName = "";
		public string PalName = "";
		public bool TransparentIndex0 = false;
		public bool Animate = false;
		public int AnimationDelayMs = 80;
		public Func<int> GetFrame;
		public Func<bool> IsHoveredOrActive;
		public Action OnClick;

		RA2ShpSpriteSet sprites;
		string loadedKey;
		long startTime;
		bool hovered;

		public bool Hovered => hovered;
		public bool HasSprite => sprites != null && sprites.FrameCount > 0;

		[ObjectCreator.UseCtor]
		public RA2ShpImageWidget(ModData modData)
		{
			this.modData = modData;
			startTime = Game.RunTime;
		}

		public void SetAsset(string shpName, string palName, bool transparentIndex0 = false)
		{
			ShpName = shpName ?? "";
			PalName = palName ?? "";
			TransparentIndex0 = transparentIndex0;
			EnsureLoaded();
		}

		void EnsureLoaded()
		{
			var key = $"{ShpName}|{PalName}|{TransparentIndex0}";
			if (key == loadedKey)
				return;

			loadedKey = key;
			sprites?.Dispose();
			sprites = RA2ShpSpriteSet.Load(modData, ShpName, PalName, TransparentIndex0);
		}

		public override bool HandleMouseInput(MouseInput mi)
		{
			if (OnClick == null || !IsVisible())
				return false;

			if (mi.Event == MouseInputEvent.Down && mi.Button == MouseButton.Left && RenderBounds.Contains(mi.Location))
			{
				Game.Sound.PlayNotification(modData.DefaultRules, null, "Sounds", "ClickSound", null);
				OnClick();
				return true;
			}

			return false;
		}

		public override void MouseEntered()
		{
			hovered = true;
		}

		public override void MouseExited()
		{
			hovered = false;
		}

		public override void Draw()
		{
			EnsureLoaded();
			if (sprites == null || sprites.FrameCount == 0)
				return;

			var frameIdx = 0;
			if (GetFrame != null)
				frameIdx = GetFrame();
			else if (Animate && sprites.FrameCount > 1 && (IsHoveredOrActive == null || IsHoveredOrActive()))
				frameIdx = (int)((Game.RunTime - startTime) / Math.Max(16, AnimationDelayMs)) % sprites.FrameCount;

			var sprite = sprites.GetFrame(frameIdx);
			if (sprite == null)
				return;

			var rb = RenderBounds;
			var scaleX = sprite.Size.X > 0 ? rb.Width / sprite.Size.X : 1f;
			var scaleY = sprite.Size.Y > 0 ? rb.Height / sprite.Size.Y : 1f;
			Game.Renderer.RgbaSpriteRenderer.DrawSprite(sprite, new float3(rb.X, rb.Y, 0), new float3(scaleX, scaleY, 1f));
		}

		public override void Removed()
		{
			sprites?.Dispose();
			sprites = null;
			loadedKey = null;
			base.Removed();
		}
	}
}
