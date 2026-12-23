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
using System.Linq;

namespace OpenRA.Mods.RA2.Traits
{
	/// <summary>
	/// Deterministic pure-C# builders for the RA2 lookup tables.
	/// Uses software 128-bit decimal arithmetic and IEEE-754 Sqrt so results are
	/// bit-identical across Windows, Linux, and macOS without relying on OS libm.
	/// </summary>
	public static class Ra2MathTables
	{
		// Exact 66-bit x87 internal pi constant decomposed into IEEE-754 double Math.PI plus its 14-bit binary tail.
		static readonly decimal DoublePiExact = ExactDoubleToDecimal(Math.PI);
		static readonly decimal X87Pi66Tail = (decimal)0x234C / 73786976294838206464m;
		static readonly decimal X87Pi66 = DoublePiExact + X87Pi66Tail;
		static readonly decimal HalfPi = X87Pi66 / 2m;
		static readonly decimal TwoPi = X87Pi66 * 2m;

		static decimal ExactDoubleToDecimal(double value)
		{
			if (value == 0.0)
				return 0m;

			var bits = BitConverter.DoubleToInt64Bits(value);
			var negative = bits < 0;
			var exponent = (int)((bits >> 52) & 0x7FF) - 1023;
			var mantissa = (bits & 0xFFFFFFFFFFFFFL) | 0x10000000000000L;
			decimal result = mantissa;
			var shift = exponent - 52;
			while (shift > 0)
			{
				result *= 2m;
				shift--;
			}

			while (shift < 0)
			{
				result /= 2m;
				shift++;
			}

			return negative ? -result : result;
		}

		// Truncates double to float toward zero, matching x87 control word 0xE7F float stores.
		public static float TruncateToSingle(double value)
		{
			var result = (float)value;
			if (result > 0f && result > value)
				return MathF.BitDecrement(result);
			if (result < 0f && result < value)
				return MathF.BitIncrement(result);
			return result;
		}

		// Converts between OpenRA 10-bit WAngle (0=North, CCW) and RA2 16-bit DirStruct (0=North, CW).
		public static int ToRa2Facing16(WAngle facing) => ((896 - facing.Angle) * 64) & 65535;

		public static WAngle FromRa2Facing16(int ra2Facing) => new((896 - ra2Facing / 64) & 1023);

		static float TruncateToSingle(decimal value)
		{
			var result = (float)(double)value;
			if (result > 0f && ExactDoubleToDecimal(result) > value)
				return MathF.BitDecrement(result);
			if (result < 0f && ExactDoubleToDecimal(result) < value)
				return MathF.BitIncrement(result);
			return result;
		}

		static decimal DecimalSqrt(decimal x)
		{
			if (x <= 0m)
				return 0m;

			var guess = (decimal)Math.Sqrt((double)x);
			for (var i = 0; i < 6; i++)
				guess = (guess + x / guess) / 2m;
			return guess;
		}

		static (decimal Sin, decimal Cos) DecimalSinCos(decimal x)
		{
			var turns = decimal.Round(x / TwoPi, MidpointRounding.ToEven);
			var reduced = x - turns * TwoPi;
			var quadrant = (int)decimal.Round(reduced / HalfPi, MidpointRounding.ToEven);
			var angle = reduced - quadrant * HalfPi;

			var a2 = angle * angle;
			var sin = angle;
			var term = angle;
			for (var n = 1; n <= 16; n++)
			{
				term = -term * a2 / ((2 * n) * (2 * n + 1));
				sin += term;
				if (term == 0m)
					break;
			}

			var cos = 1m;
			term = 1m;
			for (var n = 1; n <= 16; n++)
			{
				term = -term * a2 / ((2 * n - 1) * (2 * n));
				cos += term;
				if (term == 0m)
					break;
			}

			return ((quadrant % 4 + 4) % 4) switch
			{
				0 => (sin, cos),
				1 => (cos, -sin),
				2 => (-sin, -cos),
				_ => (-cos, sin)
			};
		}

		static decimal DecimalAtan(decimal x)
		{
			if (x == 0m)
				return 0m;

			var negative = x < 0m;
			if (negative)
				x = -x;

			var invert = x > 1m;
			if (invert)
				x = 1m / x;

			var scale = 1m;
			for (var i = 0; i < 3; i++)
			{
				x /= 1m + DecimalSqrt(1m + x * x);
				scale *= 2m;
			}

			var x2 = x * x;
			var sum = x;
			var term = x;
			for (var n = 1; n <= 24; n++)
			{
				term = -term * x2;
				var add = term / (2 * n + 1);
				sum += add;
				if (add == 0m)
					break;
			}

			var result = sum * scale;
			if (invert)
				result = HalfPi - result;
			return negative ? -result : result;
		}

		static decimal DecimalAsin(decimal x)
		{
			if (x >= 1m)
				return HalfPi;
			if (x <= -1m)
				return -HalfPi;
			return DecimalAtan(x / DecimalSqrt(1m - x * x));
		}

		public static float[] BuildSinTable()
		{
			var table = new float[10240];
			for (var i = 0; i < table.Length; i++)
			{
				var angle = ExactDoubleToDecimal(i * 2.0 * Math.PI / 8192.0);
				var (sin, _) = DecimalSinCos(angle);
				table[i] = TruncateToSingle(sin);
			}

			return table;
		}

		public static float[] BuildAtanTable()
		{
			var table = new float[4097];
			const float Step = 0.024413354694843292f;
			var x = 0f;
			for (var i = 0; i < table.Length; i++)
			{
				table[i] = TruncateToSingle(DecimalAtan(ExactDoubleToDecimal(x)));
				x = TruncateToSingle((double)x + Step);
			}

			return table;
		}

		public static int[] BuildSqrtTable()
		{
			var table = new int[16384];
			for (var k = 0; k < table.Length; k++)
			{
				var value = (1.0 + (k & 8191) / 8192.0) * (k >= 8192 ? 2.0 : 1.0);
				table[k] = BitConverter.SingleToInt32Bits(TruncateToSingle(Math.Sqrt(value))) & 0x7fffff;
			}

			return table;
		}

		public static float[] BuildDefenseAsinTable()
		{
			var table = new float[4097];
			for (var i = 0; i < table.Length; i++)
			{
				var x = (i - 2048m) / 2048m;
				table[i] = TruncateToSingle(DecimalAsin(x));
			}

			return table;
		}

		public static float[] BuildRangeCircleTanTable()
		{
			var table = new float[4096];
			for (var i = 0; i < table.Length; i++)
			{
				var angle = ExactDoubleToDecimal(i * 2.0 * Math.PI / 4096.0);
				var (sin, cos) = DecimalSinCos(angle);
				table[i] = TruncateToSingle(sin / cos);
			}

			return table;
		}

		public static CVec[] BuildPrismCellOffsets()
		{
			var cells = new List<(int Ring, int Y, int XKey, CVec Offset)>(89);
			for (var y = -5; y <= 5; y++)
			{
				for (var x = -5; x <= 5; x++)
				{
					var ring = Math.Max(Math.Abs(x), Math.Abs(y)) + Math.Min(Math.Abs(x), Math.Abs(y)) / 2;
					if (ring > 5)
						continue;

					// Original RA2 CellSpread scans the top row of ring 1 right-to-left.
					var xKey = ring == 1 && y == -1 ? -x : x;
					cells.Add((ring, y, xKey, new CVec(x, y)));
				}
			}

			cells.Sort((a, b) => a.Ring != b.Ring ? a.Ring.CompareTo(b.Ring)
				: a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.XKey.CompareTo(b.XKey));
			return cells.Select(c => c.Offset).ToArray();
		}
	}
}
