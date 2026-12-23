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
using System.Buffers.Binary;

namespace OpenRA.Mods.RA2.FileFormats.Mpr
{
	/// <summary>
	/// Bounds-checked Format80 (LCW) decoder for Westwood .mpr packed chunks.
	/// Never throws on truncated or corrupt input.
	/// </summary>
	public static class MprFormat80Decoder
	{
		public static bool TryDecode(ReadOnlySpan<byte> src, Span<byte> dest, out int bytesWritten, out string error)
		{
			bytesWritten = 0;
			error = null;

			if (src.IsEmpty)
			{
				error = "Empty Format80 input.";
				return false;
			}

			var srcIndex = 0;
			var destIndex = 0;
			var relative = false;

			if (src[0] == 0)
			{
				relative = true;
				srcIndex = 1;
			}

			while (srcIndex < src.Length)
			{
				var cmd = src[srcIndex++];

				// 0b0cccpppp + offsetLo: short relative back-reference (3..10 bytes)
				if ((cmd & 0x80) == 0)
				{
					if (srcIndex >= src.Length)
					{
						bytesWritten = destIndex;
						error = "Truncated short back-reference in Format80 stream.";
						return false;
					}

					var second = src[srcIndex++];
					var count = ((cmd & 0x70) >> 4) + 3;
					var rpos = ((cmd & 0x0F) << 8) | second;
					var copyPos = destIndex - rpos;
					if (rpos <= 0 || copyPos < 0)
					{
						bytesWritten = destIndex;
						error = $"Invalid Format80 short back-reference offset {rpos} at output {destIndex}.";
						return false;
					}

					var safeCount = Math.Min(count, dest.Length - destIndex);
					for (var k = 0; k < safeCount; k++)
						dest[destIndex + k] = dest[copyPos + k];

					destIndex += safeCount;
					if (safeCount < count)
					{
						bytesWritten = destIndex;
						error = "Format80 short back-reference exceeded destination buffer.";
						return false;
					}
				}
				else if ((cmd & 0x40) == 0)
				{
					// 0x80 = end of stream; 0b10cccccc = literal copy (1..63 bytes)
					var count = cmd & 0x3F;
					if (count == 0)
					{
						bytesWritten = destIndex;
						return true;
					}

					if (srcIndex + count > src.Length)
					{
						var avail = Math.Min(src.Length - srcIndex, dest.Length - destIndex);
						if (avail > 0)
						{
							src.Slice(srcIndex, avail).CopyTo(dest.Slice(destIndex, avail));
							destIndex += avail;
						}

						bytesWritten = destIndex;
						error = "Truncated literal block in Format80 stream.";
						return false;
					}

					var safeCount = Math.Min(count, dest.Length - destIndex);
					src.Slice(srcIndex, safeCount).CopyTo(dest.Slice(destIndex, safeCount));
					srcIndex += count;
					destIndex += safeCount;
					if (safeCount < count)
					{
						bytesWritten = destIndex;
						error = "Format80 literal block exceeded destination buffer.";
						return false;
					}
				}
				else
				{
					var low6 = cmd & 0x3F;
					if (low6 == 0x3E)
					{
						// 0xFE + uint16 count + byte value: RLE fill
						if (srcIndex + 3 > src.Length)
						{
							bytesWritten = destIndex;
							error = "Truncated RLE command in Format80 stream.";
							return false;
						}

						int count = BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(srcIndex, 2));
						var value = src[srcIndex + 2];
						srcIndex += 3;

						var safeCount = Math.Min(count, dest.Length - destIndex);
						dest.Slice(destIndex, safeCount).Fill(value);
						destIndex += safeCount;
						if (safeCount < count)
						{
							bytesWritten = destIndex;
							error = "Format80 RLE command exceeded destination buffer.";
							return false;
						}
					}
					else
					{
						// 0xFF = uint16 count + uint16 pos; 0xC0..0xFD = (low6 + 3) + uint16 pos
						int count;
						if (low6 == 0x3F)
						{
							if (srcIndex + 4 > src.Length)
							{
								bytesWritten = destIndex;
								error = "Truncated long copy command in Format80 stream.";
								return false;
							}

							count = BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(srcIndex, 2));
							srcIndex += 2;
						}
						else
						{
							if (srcIndex + 2 > src.Length)
							{
								bytesWritten = destIndex;
								error = "Truncated medium copy command in Format80 stream.";
								return false;
							}

							count = low6 + 3;
						}

						int pos = BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(srcIndex, 2));
						srcIndex += 2;

						var copyPos = relative ? destIndex - pos : pos;
						if (copyPos < 0 || copyPos >= destIndex)
						{
							bytesWritten = destIndex;
							error = $"Invalid Format80 copy source {copyPos} at output {destIndex}.";
							return false;
						}

						var safeCount = Math.Min(count, dest.Length - destIndex);
						for (var k = 0; k < safeCount; k++)
							dest[destIndex + k] = dest[copyPos + k];

						destIndex += safeCount;
						if (safeCount < count)
						{
							bytesWritten = destIndex;
							error = "Format80 copy command exceeded destination buffer.";
							return false;
						}
					}
				}
			}

			bytesWritten = destIndex;
			if (destIndex == dest.Length)
				return true;

			error = "Truncated Format80 stream (missing 0x80 terminator).";
			return false;
		}
	}
}
