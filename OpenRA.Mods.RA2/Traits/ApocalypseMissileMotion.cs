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
using Math = OpenRA.Mods.RA2.Traits.ApocalypseMissileMath;

namespace OpenRA.Mods.RA2.Traits
{
	// RA2 1.006 BulletClass::AI and MoveBullet, stock AAHeatSeeker.
	public sealed class ApocalypseMissileMotion
	{
		const double DirectionScale = -10430.060040584269;
		const double RadiansPerDirection = -9.587672516830327e-05;
		double vx, vy, vz, progress;
		readonly int maximumSpeed;
		readonly JumpjetPosition? fuseTarget;
		readonly int arm;
		int fuseDistance;
		int age;
		bool courseLocked = true;
		int flightTicks;

		public JumpjetPosition Position { get; private set; }
		public double VelocityX => vx;
		public double VelocityY => vy;
		public double VelocityZ => vz;
		public bool Detonated { get; private set; }
		public int Facing => Direction(-vy, vx);

		public ApocalypseMissileMotion(JumpjetPosition position, double x, double y, double z, int maximumSpeed = 51,
			JumpjetPosition? fuseTarget = null, int arm = 0)
		{
			Position = position;
			vx = x;
			vy = y;
			vz = z;
			this.maximumSpeed = maximumSpeed;
			this.fuseTarget = fuseTarget;
			this.arm = arm;
			if (fuseTarget.HasValue)
				fuseDistance = Distance(position, fuseTarget.Value);
			Normalize(1);
		}

		static double Length(double x, double y, double z) => Math.Sqrt(Math.Add(Math.Add(Math.Multiply(x, x), Math.Multiply(y, y)), Math.Multiply(z, z)));
		static int Distance(JumpjetPosition a, JumpjetPosition b) => (int)Length(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
		static double HorizontalLength(double x, double y) => Math.Sqrt(Math.Add(Math.Multiply(x, x), Math.Multiply(y, y)));
		static int Direction(double y, double x) => (ushort)(int)Math.Multiply(Math.Add(Math.Atan2(y, x), -System.Math.PI / 2), DirectionScale);
		static double Angle(int direction) => Math.Multiply((short)direction - 16383, RadiansPerDirection);

		// TechnoClass::Fire: guided rounds start on the muzzle heading.
		public static (double X, double Y, double Z) LaunchVector(JumpjetPosition source, JumpjetPosition target, int facing)
		{
			var yaw = Angle(facing);
			var dz = target.Z - source.Z;
			var pitch = 0d;
			if (System.Math.Abs(dz) > 200)
			{
				var distance = (int)HorizontalLength(target.X - source.X, target.Y - source.Y);
				pitch = Angle(Direction(dz - System.Math.Sign(dz) * 20, System.Math.Max(distance, 0.05)));
			}

			var horizontal = Math.Cos(pitch);
			var x = Math.Cos(yaw);
			var y = -Math.Sin(yaw);
			return (Math.Multiply(x, horizontal), Math.Multiply(y, horizontal),
				Math.Multiply(Math.Sin(pitch), HorizontalLength(x, y)));
		}

		static int Turn(int current, int desired, int rate)
		{
			var delta = (short)(desired - current);
			var step = (short)rate;
			return (ushort)(System.Math.Abs((int)delta) <= System.Math.Abs((int)step) ? desired : current + System.Math.Sign(delta) * step);
		}

		void Normalize(double speed)
		{
			if (vx == 0 && vy == 0 && vz == 0)
				vx = 100;

			var multiplier = Math.Divide(speed, Length(vx, vy, vz));
			vx = Math.Multiply(vx, multiplier);
			vy = Math.Multiply(vy, multiplier);
			vz = Math.Multiply(vz, multiplier);
		}

		public int Move(JumpjetPosition? target, int turnRate, bool aircraft, Func<JumpjetPosition, int> floorHeight)
		{
			if (target.HasValue)
				Position = new JumpjetPosition(Position.X + (int)vx, Position.Y + (int)vy, Position.Z + (int)vz);
			var oldPitch = Direction(vz, HorizontalLength(vx, vy));
			var desiredPitch = 8192;
			var pitchRate = turnRate;
			var dx = 0;
			var dy = 0;
			var dz = 0;

			if (target.HasValue)
			{
				dx = target.Value.X - Position.X;
				dy = target.Value.Y - Position.Y;
				dz = target.Value.Z - Position.Z;
				var facing = Turn(Direction(-vy, vx), Direction(-dy, dx), turnRate);
				if (vx == 0 && vy == 0)
					vx = 100;

				var horizontalSpeed = HorizontalLength(vx, vy);
				vx = Math.Multiply(Math.Cos(Angle(facing)), horizontalSpeed);
				vy = -Math.Multiply(Math.Sin(Angle(facing)), horizontalSpeed);
				oldPitch = Direction(vz, HorizontalLength(vx, vy));
				var horizontalDistance = (int)HorizontalLength(dx, dy);
				if (!aircraft && horizontalDistance > 768 && ((turnRate >> 7) + 1 >> 1 & 255) > 1)
				{
					var ahead = new JumpjetPosition(Position.X + 6 * (int)vx, Position.Y + 6 * (int)vy, Position.Z + 6 * (int)vz);
					var height = Position.Z - System.Math.Min((int)Length(dx, dy, dz) / 256, 5) * 104 - floorHeight(ahead);
					Position = new JumpjetPosition(Position.X, Position.Y, Position.Z + (height < -20 ? 18 : height > 20 ? -18 : 0));
					desiredPitch = height < -52 ? 8192 : height > 52 ? 18432 : 16384;
					pitchRate = (short)turnRate / 2;
				}
				else
				{
					desiredPitch = Direction(dz, HorizontalLength(dx, dy));
					pitchRate = (short)(turnRate + 256) / 2;
				}
			}

			var pitch = Turn(oldPitch, desiredPitch, pitchRate);
			var speed = Length(vz, vx, vy);
			var oldAngle = Angle(oldPitch);
			if (oldAngle != 0)
			{
				vx = Math.Divide(vx, Math.Cos(oldAngle));
				vy = Math.Divide(vy, Math.Cos(oldAngle));
			}

			var angle = Angle(pitch);
			vx = Math.Multiply(vx, Math.Cos(angle));
			vy = Math.Multiply(vy, Math.Cos(angle));
			vz = Math.Multiply(Math.Sin(angle), speed);
			if (!target.HasValue)
				Position = new JumpjetPosition(Position.X + (int)vx, Position.Y + (int)vy, Position.Z + (int)vz);
			return target.HasValue ? (int)Length(dx, dy, dz / 4) : (int)Length(vx, vy, vz);
		}

		public void Tick(int frame, int id, JumpjetPosition? target, bool aircraft, Func<JumpjetPosition, int> floorHeight)
		{
			if (Detonated)
				return;

			var speed = Length(vx, vy, vz);
			if (maximumSpeed >= 40 || maximumSpeed <= Math.Add(speed, 0.5))
				courseLocked = false;

			var acceleration = courseLocked ? 1 - frame % 2 : 3;
			if (speed < maximumSpeed)
				Normalize(System.Math.Min(Math.Add(speed, acceleration), maximumSpeed));
			else if (speed > maximumSpeed)
				Normalize(System.Math.Max(0, Math.Add(speed, -acceleration / 2)));

			var phase = Math.Multiply(Math.Multiply((id + frame) % 15, 1.0 / 15), 2 * System.Math.PI);
			var turnRate = (int)Math.Multiply(Math.Add(1.25, Math.Multiply(0.25, Math.Sin(phase))), 80);
			if (target.HasValue && Distance(Position, target.Value) < 256)
				turnRate = (int)(turnRate * 1.5);

			var previous = Position;
			var distance = Move(target, courseLocked ? 0 : (byte)turnRate << 8, aircraft, floorHeight);
			var height = previous.Z - floorHeight(previous);
			Detonated = distance <= Length(vx, vy, vz) * 0.5 || height <= 0 || !target.HasValue && height >= 750;
			if (distance <= Length(vx, vy, vz) * 0.5 && height > 0 && target.HasValue)
				Position = target.Value;

			if (!courseLocked)
			{
				var t = target.GetValueOrDefault();
				var delta = Distance(previous, t) - Distance(Position, t);
				if (flightTicks++ < 60)
					progress += delta;
				else
				{
					progress = Math.Add(Math.Multiply(progress, 59.0 / 60), delta);
					Detonated |= progress >= 0 && progress < 60;
				}
			}

			// FuseClass::Checkup uses the launch target and half the current distance.
			if (!Detonated && age >= arm && fuseTarget.HasValue)
			{
				var halfDistance = Distance(Position, fuseTarget.Value) / 2;
				Detonated = halfDistance < 32 || halfDistance < 256 && halfDistance > fuseDistance;
				if (halfDistance < 32 && target.HasValue)
					Position = target.Value;
				fuseDistance = halfDistance;
			}

			age++;
		}
	}

	// Original _ftol2 leaves x87 at control word 0xE7F: 53 bits, truncate.
	static class ApocalypseMissileMath
	{
		static double Truncate(double rounded, double error)
		{
			if (rounded > 0 && error < 0)
				return System.Math.BitDecrement(rounded);
			if (rounded < 0 && error > 0)
				return System.Math.BitIncrement(rounded);
			return rounded;
		}

		public static double Multiply(double a, double b)
		{
			var result = a * b;
			return Truncate(result, System.Math.FusedMultiplyAdd(a, b, -result));
		}

		public static double Divide(double a, double b)
		{
			var result = a / b;
			var error = System.Math.FusedMultiplyAdd(-result, b, a);
			return Truncate(result, b < 0 ? -error : error);
		}

		public static double Add(double a, double b)
		{
			var result = a + b;
			var tail = result - a;
			return Truncate(result, (a - (result - tail)) + (b - tail));
		}

		public static double Sqrt(double value)
		{
			if (value == 0)
				return 0;
			var bits = BitConverter.SingleToInt32Bits(Ra2MathTables.TruncateToSingle(System.Math.Abs(value)));
			var exponent = (bits >> 23) - 127;
			var mantissa = bits & 0x7fffff;
			if ((exponent & 1) != 0)
				mantissa |= 0x800000;
			return BitConverter.Int32BitsToSingle(JumpjetMath.SqrtValue(mantissa >> 10) + (((exponent >> 1) + 127) << 23));
		}

		public static double Atan2(double y, double x)
		{
			x = Ra2MathTables.TruncateToSingle(x);
			y = Ra2MathTables.TruncateToSingle(y);
			if (x == 0)
				return y == 0 ? 0 : y > 0 ? 1.5707963705062866f : -1.5707963705062866f;
			var index = System.Math.Abs(unchecked((int)(long)Divide(Divide(y, x), .024413354694843292f)));
			var angle = index < 4097 ? (double)JumpjetMath.AtanValue(index) : 1.5707963705062866f;
			if (x < 0)
				angle = Add(System.Math.PI, -angle);
			return y < 0 ? -angle : angle;
		}

		public static double Sin(double radians)
		{
			var raw = (int)Multiply(radians, 2607.594482421875f);
			var index = raw / 2 % 8192;
			if (index < 0)
				index += 8192;
			if ((raw & 1) != 0 && index < 8191)
				index++;
			return JumpjetMath.SinValue(index);
		}

		public static double Cos(double radians)
		{
			var raw = (int)Multiply(radians, 2607.594482421875f);
			var index = raw / 2 % 8192;
			if (index < 0)
				index += 8192;
			index += 2048;
			if ((raw & 1) != 0 && index < 10239)
				index++;
			return JumpjetMath.SinValue(index);
		}
	}
}
