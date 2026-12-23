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
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using OpenRA.Graphics;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets
{
	// Lossless, sequential XOR frames decoded from the original menu Bink movie.
	public class RA2MenuAnimationWidget : Widget
	{
		public readonly string Filename = "";
		readonly Stopwatch clock = new();
		RA2Animation animation;

		public override void Initialize(WidgetArgs args)
		{
			base.Initialize(args);
			if (string.IsNullOrEmpty(Filename) || !Game.ModData.DefaultFileSystem.TryOpen(Filename, out var stream))
				return;

			animation = new RA2Animation(stream, loopSequential: true);
			clock.Start();
		}

		public override void Draw()
		{
			if (animation == null)
				return;

			var frame = clock.ElapsedMilliseconds * animation.Framerate / 1000;
			Game.Renderer.RgbaSpriteRenderer.DrawSprite(animation.GetFrame(frame), RenderOrigin);
		}

		public override void Removed()
		{
			animation?.Dispose();
			base.Removed();
		}
	}

	sealed class RA2Animation : IDisposable
	{
		readonly Stream source;
		ZLibStream frames;
		readonly Sheet sheet;
		readonly Sprite sprite;
		readonly byte[] pixels, delta, texturePixels;
		readonly int width, height, textureWidth, textureHeight;
		readonly bool loopSequential;
		int frameIndex;
		long lastFrame = -1;
		public int FrameCount { get; }
		public int Framerate { get; }

		public RA2Animation(Stream source, bool loopSequential = false)
		{
			this.source = source;
			this.loopSequential = loopSequential;
			try
			{
				using var header = new BinaryReader(source, System.Text.Encoding.ASCII, true);
				if (header.ReadUInt32() != 0x4D324152)
					throw new InvalidDataException("Invalid RA2 animation signature.");
				width = header.ReadUInt16();
				height = header.ReadUInt16();
				FrameCount = header.ReadUInt16();
				Framerate = header.ReadUInt16();

				if (width < 1 || height < 1 || width > 2048 || height > 2048 || FrameCount < 1 || Framerate < 1 || Framerate > 120)
					throw new InvalidDataException("Invalid RA2 animation dimensions or timing.");
			}
			catch
			{
				source.Dispose();
				throw;
			}

			pixels = new byte[width * height * 4];
			delta = new byte[pixels.Length];
			textureWidth = Exts.NextPowerOf2(width);
			textureHeight = Exts.NextPowerOf2(height);
			texturePixels = new byte[textureWidth * textureHeight * 4];
			sheet = new Sheet(SheetType.BGRA, new Size(textureWidth, textureHeight));
			sprite = new Sprite(sheet, new Rectangle(0, 0, width, height), TextureChannel.RGBA);
			ResetFrames();
		}

		void ResetFrames()
		{
			frames?.Dispose();
			source.Position = 12;
			frames = new ZLibStream(source, CompressionMode.Decompress, true);
			Array.Clear(pixels, 0, pixels.Length);
			frameIndex = -1;
		}

		public Sprite GetFrame(long elapsedFrame)
		{
			if (elapsedFrame != lastFrame)
			{
				if (loopSequential)
				{
					// Advance one XOR frame per tick and wrap at FrameCount so returning from a hidden menu never stalls or truncates the loop.
					if (frameIndex + 1 >= FrameCount)
						ResetFrames();

					frames.ReadBytes(delta, 0, delta.Length);
					for (var i = 0; i < pixels.Length; i++)
						pixels[i] ^= delta[i];
					frameIndex++;
				}
				else
				{
					var target = (int)(elapsedFrame % FrameCount);
					if (lastFrame >= 0 && elapsedFrame / FrameCount != lastFrame / FrameCount)
						ResetFrames();

					while (frameIndex < target)
					{
						frames.ReadBytes(delta, 0, delta.Length);
						for (var i = 0; i < pixels.Length; i++)
							pixels[i] ^= delta[i];
						frameIndex++;
					}
				}

				for (var y = 0; y < height; y++)
					Buffer.BlockCopy(pixels, y * width * 4, texturePixels, y * textureWidth * 4, width * 4);
				sheet.GetTexture().SetDataRows(texturePixels, textureWidth, textureHeight, 0, height);
				lastFrame = elapsedFrame;
			}

			return sprite;
		}

		public void Dispose()
		{
			frames.Dispose();
			source.Dispose();
			sheet.Dispose();
		}
	}
}
