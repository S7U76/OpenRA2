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

namespace OpenRA.Mods.RA2.FileFormats.Bink
{
	public sealed class BinkBitReader
	{
		readonly byte[] data;
		readonly int offset;
		readonly int totalBits;
		int bitPos;

		public BinkBitReader(byte[] data, int offset, int length)
		{
			this.data = data;
			this.offset = offset;
			totalBits = length * 8;
			bitPos = 0;
		}

		public int BitPos => bitPos;
		public int BitsLeft => totalBits - bitPos;

		public uint ReadBits(int n)
		{
			if (n <= 0)
				return 0;

			uint result = 0;
			var shift = 0;
			var rem = n;
			while (rem > 0)
			{
				if (bitPos >= totalBits)
				{
					bitPos += rem;
					break;
				}

				var byteIdx = offset + (bitPos >> 3);
				var bitInByte = bitPos & 7;
				var take = Math.Min(rem, 8 - bitInByte);
				var mask = (1u << take) - 1u;
				var bits = ((uint)data[byteIdx] >> bitInByte) & mask;
				result |= bits << shift;
				bitPos += take;
				shift += take;
				rem -= take;
			}

			return result;
		}

		public int ReadBit()
		{
			if (bitPos >= totalBits)
			{
				bitPos++;
				return 0;
			}

			var b = (data[offset + (bitPos >> 3)] >> (bitPos & 7)) & 1;
			bitPos++;
			return b;
		}

		public uint PeekBits(int n)
		{
			var saved = bitPos;
			var val = ReadBits(n);
			bitPos = saved;
			return val;
		}

		public void SkipBits(int n)
		{
			bitPos += n;
		}

		public void Align32()
		{
			var rem = (-bitPos) & 31;
			if (rem != 0)
				bitPos += rem;
		}
	}
}
