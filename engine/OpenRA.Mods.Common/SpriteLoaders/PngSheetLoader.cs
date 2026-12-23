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
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using OpenRA.FileFormats;
using OpenRA.Graphics;
using OpenRA.Primitives;

namespace OpenRA.Mods.Common.SpriteLoaders
{
	public class PngSheetMetadata
	{
		public readonly ReadOnlyDictionary<string, string> Metadata;

		public PngSheetMetadata(Dictionary<string, string> metadata)
		{
			Metadata = new ReadOnlyDictionary<string, string>(metadata);
		}
	}

	public class PngSheetLoader : ISpriteLoader
	{
		sealed class PngSheetFrame : ISpriteFrame
		{
			public SpriteFrameType Type { get; set; }
			public Size Size { get; set; }
			public Size FrameSize { get; set; }
			public float2 Offset { get; set; }
			public byte[] Data { get; set; }
			public bool DisableExportPadding => false;
		}

		public bool TryParseSprite(Stream s, string filename, out ISpriteFrame[] frames, out TypeDictionary metadata)
		{
			metadata = null;
			frames = null;
			if (!Png.Verify(s))
				return false;

			var png = new Png(s);

			List<Rectangle> frameRegions;
			List<float2> frameOffsets;

			// Prefer manual defined regions over auto sliced regions.
			if (png.EmbeddedData.Any(meta => meta.Key.StartsWith("Frame[")))
				RegionsFromFrames(png, out frameRegions, out frameOffsets);
			else
				RegionsFromSlices(png, out frameRegions, out frameOffsets);

			frames = new ISpriteFrame[frameRegions.Count];
			var stride = png.PixelStride;
			// Only trim multi-frame Indexed8 sprite sheets (unit/projectile/infantry bakes), leaving UI/single-frame PNGs untouched.
			var trimIndexed = png.Type == SpriteFrameType.Indexed8 && frameRegions.Count > 1;
			for (var i = 0; i < frames.Length; i++)
			{
				var region = frameRegions[i];
				var frameSize = new Size(region.Width, region.Height);
				var trimLeft = 0;
				var trimTop = 0;
				var trimWidth = region.Width;
				var trimHeight = region.Height;
				var offset = frameOffsets[i];

				if (trimIndexed && region.Width > 0 && region.Height > 0)
				{
					var minX = region.Width;
					var minY = region.Height;
					var maxX = -1;
					var maxY = -1;
					for (var y = 0; y < region.Height; y++)
					{
						var rowBase = (region.Y + y) * png.Width + region.X;
						for (var x = 0; x < region.Width; x++)
						{
							if (png.Data[rowBase + x] != 0)
							{
								if (x < minX)
									minX = x;
								if (x > maxX)
									maxX = x;
								if (y < minY)
									minY = y;
								maxY = y;
							}
						}
					}

					if (maxX < minX)
					{
						trimWidth = 0;
						trimHeight = 0;
					}
					else
					{
						var right = maxX + 1;
						var bottom = maxY + 1;
						// Preserve original width/height parity so offset shift is an exact integer (zero half-pixel drift).
						if (((right - minX) & 1) != (region.Width & 1))
						{
							if (right < region.Width)
								right++;
							else if (minX > 0)
								minX--;
						}

						if (((bottom - minY) & 1) != (region.Height & 1))
						{
							if (bottom < region.Height)
								bottom++;
							else if (minY > 0)
								minY--;
						}

						trimLeft = minX;
						trimTop = minY;
						trimWidth = right - minX;
						trimHeight = bottom - minY;
						offset += new float2((minX + right - region.Width) / 2f, (minY + bottom - region.Height) / 2f);
					}
				}

				var data = trimWidth > 0 && trimHeight > 0 ? new byte[trimWidth * trimHeight * stride] : Array.Empty<byte>();
				var frameStart = region.X + trimLeft + (region.Y + trimTop) * png.Width;
				frames[i] = new PngSheetFrame()
				{
					Size = new Size(trimWidth, trimHeight),
					FrameSize = frameSize,
					Offset = offset,
					Data = data,
					Type = png.Type
				};

				for (var y = 0; y < trimHeight; y++)
					Array.Copy(png.Data, (frameStart + y * png.Width) * stride, data, y * trimWidth * stride, trimWidth * stride);
			}

			metadata = new TypeDictionary
			{
				new PngSheetMetadata(png.EmbeddedData),
			};

			if (png.Palette != null)
				metadata.Add(new EmbeddedSpritePalette(png.Palette.Select(x => (uint)x.ToArgb()).ToArray()));

			return true;
		}

		static void RegionsFromFrames(Png png, out List<Rectangle> regions, out List<float2> offsets)
		{
			regions = new List<Rectangle>();
			offsets = new List<float2>();
			var pngRectangle = new Rectangle(0, 0, png.Width, png.Height);

			for (var i = 0; png.EmbeddedData.TryGetValue("Frame[" + i + "]", out var frame); i++)
			{
				// Format: x,y,width,height;offsetX,offsetY
				var coords = frame.Split(';');
				var region = FieldLoader.GetValue<Rectangle>("Region", coords[0]);
				if (!pngRectangle.Contains(region))
					throw new InvalidDataException($"Invalid frame regions {region} defined.");

				regions.Add(region);
				offsets.Add(FieldLoader.GetValue<float2>("Offset", coords[1]));
			}
		}

		static void RegionsFromSlices(Png png, out List<Rectangle> regions, out List<float2> offsets)
		{
			// Default: whole image is 1 frame.
			var frameSize = new Size(png.Width, png.Height);
			var frameAmount = 1;

			if (png.EmbeddedData.TryGetValue("FrameSize", out var value))
			{
				// If FrameSize exist, use it and...
				frameSize = FieldLoader.GetValue<Size>("FrameSize", value);

				// ... either use FrameAmount or calculate how many times FrameSize fits into the image.
				if (png.EmbeddedData.TryGetValue("FrameAmount", out value))
					frameAmount = FieldLoader.GetValue<int>("FrameAmount", value);
				else
					frameAmount = png.Width / frameSize.Width * (png.Height / frameSize.Height);
			}
			else if (png.EmbeddedData.TryGetValue("FrameAmount", out value))
			{
				// Otherwise, calculate the number of frames by splitting the image horizontally by FrameAmount.
				frameAmount = FieldLoader.GetValue<int>("FrameAmount", value);
				frameSize = new Size(png.Width / frameAmount, png.Height);
			}

			float2 offset;

			// If Offset property exists, use its value. Otherwise assume the frame is centered.
			if (png.EmbeddedData.TryGetValue("Offset", out value))
				offset = FieldLoader.GetValue<float2>("Offset", value);
			else
				offset = float2.Zero;

			var framesPerRow = png.Width / frameSize.Width;

			var rows = (frameAmount + framesPerRow - 1) / framesPerRow;
			if (png.Width < frameSize.Width * frameAmount / rows || png.Height < frameSize.Height * rows)
				throw new InvalidDataException($"Invalid frame size {frameSize} and frame amount {frameAmount} defined.");

			regions = new List<Rectangle>();
			offsets = new List<float2>();

			for (var i = 0; i < frameAmount; i++)
			{
				var x = i % framesPerRow * frameSize.Width;
				var y = i / framesPerRow * frameSize.Height;

				regions.Add(new Rectangle(x, y, frameSize.Width, frameSize.Height));
				offsets.Add(offset);
			}
		}
	}
}
