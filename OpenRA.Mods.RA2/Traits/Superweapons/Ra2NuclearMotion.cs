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

namespace OpenRA.Mods.RA2.Traits
{
	// RA2 1.006. Integer leptons, one step per original simulation frame.
	public sealed class Ra2NuclearMotion
	{
		public int X { get; private set; }
		public int Y { get; private set; }
		public int Z { get; private set; }
		public double VelocityX { get; private set; }
		public double VelocityY { get; private set; }
		public double VelocityZ { get; private set; }
		readonly int maximumSpeed, detonationAltitude;

		public const int TransitionAltitude = 20000;

		static readonly Lazy<(int AscentFrames, int DescentFrames)> CachedFlightFrames = new(MeasureFlightFrames);

		public static (int AscentFrames, int DescentFrames) FlightFrames => CachedFlightFrames.Value;

		static (int AscentFrames, int DescentFrames) MeasureFlightFrames()
		{
			var up = new Ra2NuclearMotion(0, 0, 0, descending: false);
			var ascent = 0;
			while (!up.Tick())
				ascent++;
			ascent++;

			var down = new Ra2NuclearMotion(0, 0, TransitionAltitude, descending: true);
			var descent = 0;
			while (!down.Tick())
				descent++;
			descent++;

			return (ascent, descent);
		}

		public Ra2NuclearMotion(int x, int y, int z, bool descending)
		{
			X = x;
			Y = y;
			Z = z;
			// RA2 1.006 / YR 1.001 -> WeaponTypeClass::Calculate_Speed:
			// Because GiantNukeDown has ROT=0, [NukePayload] Speed=10 (25) is overwritten
			// with (int)sqrt(Range(30*256=7680) * Gravity(6) * 1.2) = 235 leptons/frame.
			maximumSpeed = descending ? 235 : 255;
			detonationAltitude = descending ? 30000 : 20000;
			const double Angle = 1.5707483884323126;
			var sine = Binary.From(JumpjetMath.Sin(Angle));
			var cosine = Binary.From(JumpjetMath.Cos(Angle));
			var speed = Binary.From(descending ? -1 : 10);
			VelocityX = (sine * cosine * speed).Double;
			VelocityY = (cosine * cosine * speed).Double;
			VelocityZ = (sine * speed).Double;
		}

		double Magnitude()
		{
			var x = Binary.From(VelocityX);
			var y = Binary.From(VelocityY);
			var z = Binary.From(VelocityZ);
			var squared = (x * x + y * y + z * z).Double;
			var stored = (float)squared;
			if (stored > squared) stored = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(stored) - 1);
			return JumpjetMath.Sqrt(stored);
		}

		// Collision with terrain, bridges and map limits is handled by the projectile's caller.
		public bool Tick()
		{
			var speed = (int)Magnitude();
			if (speed < maximumSpeed)
			{
				var scale = Binary.Divide(Binary.From(speed + 1), Binary.From(Magnitude()));
				VelocityX = (scale * Binary.From(VelocityX)).Double;
				VelocityY = (scale * Binary.From(VelocityY)).Double;
				VelocityZ = (scale * Binary.From(VelocityZ)).Double;
			}

			var oldZ = Z;
			X += (int)VelocityX;
			Y += (int)VelocityY;
			Z += (int)VelocityZ;
			return Z > detonationAltitude || oldZ < 0;
		}

		// RA2's x87 control word 0xE7F uses 53 significant bits and truncation for each operation.
		internal readonly struct Binary
		{
			readonly BigInteger significand;
			readonly int exponent;
			Binary(BigInteger significand, int exponent) { this.significand = significand; this.exponent = exponent; }
			static int Bits(BigInteger value)
			{
				var bytes = BigInteger.Abs(value).ToByteArray(isUnsigned: true, isBigEndian: true);
				var bits = (bytes.Length - 1) * 8;
				for (var top = bytes[0]; top != 0; top >>= 1) bits++;
				return bits;
			}
			static Binary Round(BigInteger value, int exponent, int precision)
			{
				if (value.IsZero) return new Binary(0, 0);
				var shift = Math.Max(0, Bits(value) - precision);
				return new Binary((BigInteger.Abs(value) >> shift) * value.Sign, exponent + shift);
			}
			public static Binary From(double value)
			{
				if (value == 0) return new Binary(0, 0);
				var bits = BitConverter.DoubleToInt64Bits(value);
				var integer = new BigInteger((bits & 0xfffffffffffffL) | 0x10000000000000L);
				return new Binary(bits < 0 ? -integer : integer, (int)((bits >> 52) & 2047) - 1075);
			}
			public double Double
			{
				get
				{
					var stored = Round(significand, exponent, 53);
					return Math.ScaleB((double)stored.significand, stored.exponent);
				}
			}
			public static Binary operator *(Binary a, Binary b) => Round(a.significand * b.significand, a.exponent + b.exponent, 53);
			public static Binary operator +(Binary a, Binary b)
			{
				var exponent = Math.Min(a.exponent, b.exponent);
				return Round((a.significand << (a.exponent - exponent)) + (b.significand << (b.exponent - exponent)), exponent, 53);
			}
			public static Binary Divide(Binary a, Binary b)
			{
				var shift = 53 + Bits(b.significand) - Bits(a.significand);
				var numerator = BigInteger.Abs(a.significand);
				var denominator = BigInteger.Abs(b.significand);
				if (shift >= 0) numerator <<= shift;
				else denominator <<= -shift;
				return Round(numerator / denominator * a.significand.Sign * b.significand.Sign, a.exponent - b.exponent - shift, 53);
			}
		}
	}
}
