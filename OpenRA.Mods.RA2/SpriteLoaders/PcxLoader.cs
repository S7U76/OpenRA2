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
using OpenRA.Graphics;
using OpenRA.Primitives;

namespace OpenRA.Mods.RA2.SpriteLoaders
{
	public sealed class PcxLoader : ISpriteLoader
	{
		sealed class PcxFrame : ISpriteFrame
		{
			public SpriteFrameType Type => SpriteFrameType.Bgra32;
			public Size Size { get; }
			public Size FrameSize => Size;
			public float2 Offset => float2.Zero;
			public byte[] Data { get; }
			public bool DisableExportPadding => false;

			public PcxFrame(Size size, byte[] bgra)
			{
				Size = size;
				Data = bgra;
			}
		}

		public bool TryParseSprite(Stream s, string filename, out ISpriteFrame[] frames, out TypeDictionary metadata)
		{
			metadata = null;
			frames = null;

			if (s == null || string.IsNullOrEmpty(filename) || !filename.EndsWith(".pcx", StringComparison.OrdinalIgnoreCase))
				return false;

			var startPos = s.Position;
			if (s.Length - startPos < 128)
				return false;

			var header = new byte[128];
			if (s.Read(header, 0, 128) != 128)
			{
				s.Position = startPos;
				return false;
			}

			var manufacturer = header[0];
			var encoding = header[2];
			var bitsPerPixel = header[3];
			var xmin = BitConverter.ToUInt16(header, 4);
			var ymin = BitConverter.ToUInt16(header, 6);
			var xmax = BitConverter.ToUInt16(header, 8);
			var ymax = BitConverter.ToUInt16(header, 10);
			var nPlanes = header[65];
			var bytesPerLine = BitConverter.ToUInt16(header, 66);

			if (manufacturer != 0x0A || (encoding != 0 && encoding != 1) || bitsPerPixel != 8 || (nPlanes != 1 && nPlanes != 3))
			{
				s.Position = startPos;
				return false;
			}

			var width = xmax - xmin + 1;
			var height = ymax - ymin + 1;
			if (width <= 0 || height <= 0 || width > 4096 || height > 4096 || bytesPerLine < width)
			{
				s.Position = startPos;
				return false;
			}

			var remainingLen = (int)(s.Length - s.Position);
			var raw = new byte[remainingLen];
			var totalRead = 0;
			while (totalRead < remainingLen)
			{
				var n = s.Read(raw, totalRead, remainingLen - totalRead);
				if (n <= 0)
					break;
				totalRead += n;
			}

			// Locate optional trailing 256-color VGA palette (0x0C marker + 768 RGB bytes)
			var dataLimit = totalRead;
			var paletteOffset = -1;
			if (nPlanes == 1 && totalRead >= 769 && raw[totalRead - 769] == 0x0C)
			{
				paletteOffset = totalRead - 768;
				dataLimit = totalRead - 769;
			}

			var scanlineBytes = bytesPerLine * nPlanes;
			var decoded = new byte[height * scanlineBytes];
			var srcIdx = 0;
			var dstIdx = 0;

			if (encoding == 0)
			{
				var copyLen = Math.Min(decoded.Length, dataLimit);
				Buffer.BlockCopy(raw, 0, decoded, 0, copyLen);
			}
			else
			{
				while (dstIdx < decoded.Length && srcIdx < dataLimit)
				{
					var b = raw[srcIdx++];
					if ((b & 0xC0) == 0xC0)
					{
						var run = b & 0x3F;
						if (srcIdx >= dataLimit)
							break;
						var val = raw[srcIdx++];
						var end = Math.Min(decoded.Length, dstIdx + run);
						while (dstIdx < end)
							decoded[dstIdx++] = val;
					}
					else
					{
						decoded[dstIdx++] = b;
					}
				}
			}

			var bgra = new byte[width * height * 4];
			if (nPlanes == 1)
			{
				for (var y = 0; y < height; y++)
				{
					var rowStart = y * scanlineBytes;
					var dstRow = y * width * 4;
					for (var x = 0; x < width; x++)
					{
						var idx = decoded[rowStart + x];
						byte r, g, b;
						if (paletteOffset >= 0)
						{
							var p = paletteOffset + idx * 3;
							r = raw[p];
							g = raw[p + 1];
							b = raw[p + 2];
						}
						else
						{
							r = g = b = idx;
						}

						var d = dstRow + x * 4;
						bgra[d] = b;
						bgra[d + 1] = g;
						bgra[d + 2] = r;
						bgra[d + 3] = 255;
					}
				}
			}
			else
			{
				for (var y = 0; y < height; y++)
				{
					var rowR = y * scanlineBytes;
					var rowG = rowR + bytesPerLine;
					var rowB = rowG + bytesPerLine;
					var dstRow = y * width * 4;
					for (var x = 0; x < width; x++)
					{
						var d = dstRow + x * 4;
						bgra[d] = decoded[rowB + x];
						bgra[d + 1] = decoded[rowG + x];
						bgra[d + 2] = decoded[rowR + x];
						bgra[d + 3] = 255;
					}
				}
			}

			frames = new ISpriteFrame[] { new PcxFrame(new Size(width, height), bgra) };
			return true;
		}
	}
}
