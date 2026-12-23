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
using System.Numerics;

namespace OpenRA.Mods.RA2.Graphics
{
	// RA2 1.006:. These are integer RGB565 table operations.
	internal static class RA2LightConvert
	{
		public static (int Scale, int Brightness, int Red, int Green, int Blue) Normalize(
			int brightness, int red, int green, int blue)
		{
			red = Math.Clamp(red, 0, 2000);
			green = Math.Clamp(green, 0, 2000);
			blue = Math.Clamp(blue, 0, 2000);
			if (red == 1000 && green == 1000 && blue == 1000)
				return (65536, Math.Min(2000, brightness), red, green, blue);
			var maximum = Math.Max(red, Math.Max(green, blue));
			var scale = maximum * 65536 / 1000;
			if (scale < 66)
				return (65536, 0, 1000, 1000, 1000);
			// Truncating float-to-int conversion (53-bit precision, rounding toward zero).
			// Only the red-dominant branch retains a floating divisor; the other two truncate it first.
			if (red >= green && red >= blue)
			{
				var divisor = (ulong)red * 0x10624DD2F1A9FCUL;
				var discarded = Math.Max(0, 64 - BitOperations.LeadingZeroCount(divisor) - 53);
				divisor = divisor >> discarded << discarded;
				return (scale, Math.Min(2000, brightness * scale >> 16), 1000,
					(int)(((BigInteger)green << 62) / divisor), (int)(((BigInteger)blue << 62) / divisor));
			}
			if (green >= blue)
				return (scale, Math.Min(2000, brightness * scale >> 16), red * 65536 / scale, 1000, blue * 65536 / scale);
			return (scale, Math.Min(2000, brightness * scale >> 16), red * 65536 / scale, green * 65536 / scale, 1000);
		}

		public static int Quantize(int channel, int detailLevel)
		{
			channel = Math.Clamp(channel, 0, 1000);
			return detailLevel switch { 0 => channel & ~127, 1 => channel & ~63, 2 => channel & ~31, _ => channel };
		}

		static int ChannelFixed(int channel)
		{
			// Preserve the original binary64 constant and x87 truncation (1000 maps to 65535).
			return (int)(((BigInteger)Math.Clamp(channel, 0, 2000) * 0x10C6F7A0B5ED8DUL * 1000) >> 56);
		}

		public static ushort[] Build(ReadOnlySpan<byte> rgb, int rows, int red, int green, int blue, bool unitMask)
		{
			if (rgb.Length != 768 || (rows != 1 && rows != 27 && rows != 53))
				throw new ArgumentException("Expected a 256-color RGB palette and 1, 27 or 53 native shade rows.");
			var r = ChannelFixed(red); var g = ChannelFixed(green); var b = ChannelFixed(blue);
			var fadeRows = Math.Clamp(rows * 30 / 200 - 1, 0, (rows - 1) / 2);
			var result = new ushort[rows * 256];
			for (var row = 0; row < rows; row++)
			{
				var rr = rows == 1 ? r : row * r * 2 / (rows - 1);
				var gg = rows == 1 ? g : row * g * 2 / (rows - 1);
				var bb = rows == 1 ? b : row * b * 2 / (rows - 1);
				var unlit = rows == 1 || row > fadeRows ? 65536 : row * 65536 / fadeRows;
				for (var index = 1; index < 256; index++)
				{
					var exempt = unitMask && index >= 240 && index <= 254;
					var vr = Math.Min(255, rgb[index * 3] * (exempt ? unlit : rr) >> 16);
					var vg = Math.Min(255, rgb[index * 3 + 1] * (exempt ? unlit : gg) >> 16);
					var vb = Math.Min(255, rgb[index * 3 + 2] * (exempt ? unlit : bb) >> 16);
					result[row * 256 + index] = (ushort)((vr >> 3) << 11 | (vg >> 2) << 5 | vb >> 3);
				}
			}
			return result;
		}

		public static (byte Red, byte Green, byte Blue) Expand(ushort packed)
		{
			var r = packed >> 11; var g = packed >> 5 & 63; var b = packed & 31;
			return ((byte)(r << 3 | r >> 2), (byte)(g << 2 | g >> 4), (byte)(b << 3 | b >> 2));
		}
	}
}
