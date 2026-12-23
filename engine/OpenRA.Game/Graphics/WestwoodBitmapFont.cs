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
using System.IO;
using OpenRA.Primitives;

namespace OpenRA.Graphics
{
	// RA2's fonT format stores a Unicode lookup followed by fixed-size, one-bit glyphs.
	public sealed class WestwoodBitmapFont : IFont
	{
		const int HeaderSize = 28;
		const int LookupSize = 65536 * 2;
		readonly byte[] data;
		readonly int pitch, height, count, stride;

		public static bool Matches(byte[] bytes) => bytes.Length >= 4 &&
			bytes[0] == 'f' && bytes[1] == 'o' && bytes[2] == 'n' && bytes[3] == 'T';

		public WestwoodBitmapFont(byte[] bytes)
		{
			if (!Matches(bytes) || bytes.Length < HeaderSize + LookupSize)
				throw new InvalidDataException("Invalid Westwood bitmap font header.");
			using var reader = new BinaryReader(new MemoryStream(bytes, false));
			reader.BaseStream.Position = 8;
			pitch = reader.ReadInt32();
			reader.ReadInt32();
			reader.ReadInt32();
			count = reader.ReadInt32();
			stride = reader.ReadInt32();
			if (pitch < 1 || pitch > 8 || stride < 2 || (stride - 1) % pitch != 0 || count < 1 || count > 65535 ||
				(long)HeaderSize + LookupSize + (long)count * stride != bytes.Length)
				throw new InvalidDataException("Invalid Westwood bitmap font dimensions.");
			height = (stride - 1) / pitch;
			if (height > 128)
				throw new InvalidDataException("Westwood bitmap font is too tall.");
			for (var i = 0; i < count; i++)
				if (bytes[HeaderSize + LookupSize + i * stride] > pitch * 8)
					throw new InvalidDataException("Westwood bitmap glyph exceeds its scanline.");
			data = bytes;
		}

		public FontGlyph CreateGlyph(char c, int size, float deviceScale)
		{
			var lookup = HeaderSize + c * 2;
			var index = data[lookup] | data[lookup + 1] << 8;
			if (index == 0 || index > count)
				return new FontGlyph { Size = new Size(0, 0), Advance = 0 };
			var offset = HeaderSize + LookupSize + (index - 1) * stride;
			var nativeWidth = data[offset];
			var scale = size * deviceScale / height;
			var width = Math.Max(1, (int)Math.Round(nativeWidth * scale));
			var scaledHeight = Math.Max(1, (int)Math.Round(height * scale));
			if (width > 4096 || scaledHeight > 4096)
				throw new InvalidDataException("Westwood bitmap glyph scale is too large.");
			var pixels = new byte[width * scaledHeight];
			for (var y = 0; y < scaledHeight; y++)
				for (var x = 0; x < width; x++)
				{
					var sx = x * nativeWidth / width;
					var sy = y * height / scaledHeight;
					if ((data[offset + 1 + sy * pitch + sx / 8] & (0x80 >> (sx % 8))) != 0)
						pixels[y * width + x] = 255;
				}
			return new FontGlyph
			{
				Size = new Size(width, scaledHeight), Offset = new int2(0, -scaledHeight),
				Advance = (nativeWidth + 1) * scale, Data = pixels
			};
		}

		public void Dispose() { }
	}
}
