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

namespace OpenRA.Mods.RA2.Traits
{
	// Keep the original single-precision lookup tables and index rounding.
	public static class JumpjetMath
	{
		static readonly float[] SinTable = Ra2MathTables.BuildSinTable();
		static readonly float[] AtanTable = Ra2MathTables.BuildAtanTable();
		static readonly int[] SqrtTable = Ra2MathTables.BuildSqrtTable();
		internal static float SinValue(int index) => SinTable[index];
		internal static float AtanValue(int index) => AtanTable[index];
		internal static int SqrtValue(int index) => SqrtTable[index];
		public static double Sin(double radians)
		{
			var raw = (int)(radians * 2607.594482421875f);
			var index = raw / 2 % 8192;
			if (index < 0) index += 8192;
			if ((raw & 1) != 0 && index < 8191) index++;
			return SinTable[index];
		}
		public static double Cos(double radians)
		{
			var raw = (int)(radians * 2607.594482421875f);
			var index = raw / 2 % 8192;
			if (index < 0) index += 8192;
			index += 2048;
			if ((raw & 1) != 0 && index < 10239) index++;
			return SinTable[index];
		}

		public static void SinCos(double radians, out double sin, out double cos)
		{
			var raw = (int)(radians * 2607.594482421875f);
			var baseIndex = raw / 2 % 8192;
			if (baseIndex < 0) baseIndex += 8192;
			var odd = (raw & 1) != 0;
			var sinIndex = odd && baseIndex < 8191 ? baseIndex + 1 : baseIndex;
			var cosBase = baseIndex + 2048;
			var cosIndex = odd && cosBase < 10239 ? cosBase + 1 : cosBase;
			sin = SinTable[sinIndex];
			cos = SinTable[cosIndex];
		}
		public static double Atan2(double y, double x)
		{
			x = (float)x; y = (float)y;
			if (x == 0) return y == 0 ? 0 : y > 0 ? 1.5707963705062866f : -1.5707963705062866f;
			var index = Math.Abs((int)(y / x / .024413354694843292f));
			var angle = index < 4097 ? (double)AtanTable[index] : 1.5707963705062866f;
			if (x < 0) angle = Math.PI - angle;
			return y < 0 ? -angle : angle;
		}
		public static double Atan(double value)
		{
			var index = Math.Abs((int)(value / .024413354694843292f));
			var angle = index < 4097 ? (double)AtanTable[index] : 1.5707963705062866f;
			return (float)value < 0 ? -angle : angle;
		}
		public static double Sqrt(double value)
		{
			if (value == 0) return 0;
			var bits = BitConverter.SingleToInt32Bits((float)Math.Abs(value));
			var exponent = (bits >> 23) - 127;
			var mantissa = bits & 0x7fffff;
			if ((exponent & 1) != 0) mantissa |= 0x800000;
			return BitConverter.Int32BitsToSingle(SqrtTable[mantissa >> 10] + (((exponent >> 1) + 127) << 23));
		}
		// x87 retains low bits through the position addition, before truncating to an integer lepton.
		public static int Position(int origin, double offset)
		{
			var sum = origin + offset;
			var result = (int)sum;
			if (sum == result && sum != 0)
			{
				var b = sum - origin;
				var error = (origin - (sum - b)) + (offset - b);
				var halfUlp = Math.ScaleB(1, Math.ILogB(Math.Abs(sum)) - 64);
				if (sum > 0 && error < -halfUlp) result--;
				else if (sum < 0 && error > halfUlp) result++;
			}
			return result;
		}
	}
}
