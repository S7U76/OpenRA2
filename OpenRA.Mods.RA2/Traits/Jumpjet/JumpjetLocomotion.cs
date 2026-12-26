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
	// Coordinates, angles, speeds and timers in this file use RA2 units, not OpenRA units.
	public readonly struct JumpjetPosition
	{
		public readonly int X, Y, Z;
		public JumpjetPosition(int x, int y, int z) { X = x; Y = y; Z = z; }
		public bool SameCell(JumpjetPosition other) { return X / 256 == other.X / 256 && Y / 256 == other.Y / 256; }
	}

	public interface IJumpjetWorld
	{
		int FloorHeight(JumpjetPosition position);
		int ObstacleHeight(JumpjetPosition position);
		bool IsBridge(JumpjetPosition position);
		bool CellOccupied(JumpjetPosition position);
		void OccupyCell(JumpjetPosition position);
		void ReleaseCell();
		JumpjetPosition Scatter(JumpjetPosition position);
	}

	// FacingClass: a 16-bit direction and an integer interpolation timer.
	public sealed class JumpjetFacing
	{
		public int Desired { get; private set; }
		int start, started, duration;
		readonly int rate;
		public JumpjetFacing(int direction, int turnRate)
		{
			start = Desired = direction & 65535;
			rate = Math.Min(turnRate, 127) << 8;
		}

		public int Current(int frame)
		{
			var remaining = Math.Max(0, duration - (frame - started));
			var difference = (short)(Desired - start);
			return remaining > 0 && duration > 0 ? (Desired - difference / duration * remaining) & 65535 : Desired;
		}

		public void Set(int direction, int frame)
		{
			direction &= 65535;
			if (Desired == direction)
				return;
			start = Current(frame);
			Desired = direction;
			duration = rate > 0 ? Math.Abs((int)(short)(Desired - start)) / rate : 0;
			started = frame;
		}

		public void SetCurrent(int direction, int frame)
		{
			start = Desired = direction & 65535;
			started = frame;
			duration = 0;
		}

		public int Difference8(int frame) { return ((((ushort)(Desired - Current(frame)) >> 7) + 1) >> 1) & 255; }
		public int Hash => Desired ^ start ^ started ^ duration;
	}

	public enum JumpjetState { Grounded, Ascending, Hovering, Cruising, Descending, Crashing, Crashed }

	public sealed class JumpjetLocomotion
	{
		public readonly int TurnRate, MaximumSpeed, CruiseHeight, Deviation;
		public readonly float Climb, Crash, Acceleration, Wobbles;
		public readonly bool NoWobbles, BalloonHover;
		public readonly JumpjetFacing Facing;
		public JumpjetPosition Position { get; private set; }
		public JumpjetPosition Destination { get; private set; }
		public JumpjetState State { get; private set; }
		public double Speed { get; private set; }
		public double DesiredSpeed { get; private set; }
		public int DesiredHeight { get; private set; }
		public bool Moving { get; private set; }
		public bool HasTarget { get; set; }
		double wobblePhase;

		const double RadiansPerDirection = -9.587672516830327E-05;
		const double DirectionsPerRadian = -10430.060040584269;
		static readonly int[] OffsetX = { 0, 256, 256, 256, 0, -256, -256, -256 };
		static readonly int[] OffsetY = { -256, -256, 0, 256, 256, 256, 0, -256 };

		public JumpjetLocomotion(JumpjetPosition position, int facing, int turnRate = 4, int speed = 30,
			float climb = 20, float crash = 25, int height = 500, float acceleration = 2,
			float wobbles = .01f, int deviation = 1, bool noWobbles = true, bool balloonHover = true, int groundHeight = 0)
		{
			Position = Destination = position;
			TurnRate = turnRate;
			MaximumSpeed = speed;
			Climb = climb;
			Crash = crash;
			CruiseHeight = height;
			Acceleration = acceleration;
			Wobbles = wobbles;
			Deviation = deviation;
			NoWobbles = noWobbles;
			BalloonHover = balloonHover;
			Facing = new JumpjetFacing(facing, turnRate);
			State = position.Z <= groundHeight ? JumpjetState.Grounded : JumpjetState.Hovering;
			DesiredHeight = position.Z <= groundHeight ? 0 : height;
		}

		public void SetPosition(JumpjetPosition position) { Position = position; }
		internal void SetUnresolvedDestination(JumpjetPosition destination) { Destination = destination; }

		// ILocomotion::Move_To,. Arrival-cell selection belongs to the map adapter.
		public void MoveTo(JumpjetPosition destination)
		{
			Destination = destination;
			Moving = true;
			if (State == JumpjetState.Descending)
			{
				State = JumpjetState.Ascending;
				DesiredHeight = CruiseHeight;
			}
		}

		public static int Direction(JumpjetPosition from, JumpjetPosition to)
		{
			if (from.X == to.X && from.Y == to.Y)
				return 0;
			return (int)((JumpjetMath.Atan2(from.Y - to.Y, to.X - from.X) - Math.PI / 2) * DirectionsPerRadian) & 65535;
		}

		public void Tick(int frame, IJumpjetWorld world)
		{
			// Process runs before the state handler in the original.
			Process(frame, world);
			switch (State)
			{
				case JumpjetState.Grounded:
					if (Moving)
					{
						Speed = DesiredSpeed = 0;
						DesiredHeight = CruiseHeight;
						State = JumpjetState.Ascending;
					}
					break;
				case JumpjetState.Ascending:
					StateAscent(frame, world);
					break;
				case JumpjetState.Hovering:
					StateHover(frame, world);
					break;
				case JumpjetState.Cruising:
					StateMoving(frame, world);
					break;
				case JumpjetState.Descending:
					DesiredHeight = 0;
					if (Position.Z <= world.FloorHeight(Position))
						State = JumpjetState.Grounded;
					break;
			}
		}

		void StateAscent(int frame, IJumpjetWorld world)
		{
			var height = Position.Z - world.FloorHeight(Position);
			if (world.IsBridge(Position) && height >= 416) height -= 416;
			if (height >= DesiredHeight)
			{
				Settle(world);
				return;
			}

			if (height > DesiredHeight / 4)
			{
				DesiredSpeed = MaximumSpeed;
				Facing.Set(Direction(Position, Destination), frame);
			}
		}

		void StateHover(int frame, IJumpjetWorld world)
		{
			if (!Moving)
				return;
			if (Destination.X == Position.X && Destination.Y == Position.Y)
			{
				if (!HasTarget)
				{
					State = BalloonHover ? JumpjetState.Hovering : JumpjetState.Descending;
				}
				return;
			}

			Facing.Set(Direction(Position, Destination), frame);
			world.ReleaseCell();
			State = JumpjetState.Cruising;
		}

		void StateMoving(int frame, IJumpjetWorld world)
		{
			Facing.Set(Direction(Position, Destination), frame);
			var previousPosition = Position;
			var difference = Facing.Difference8(frame);
			var dx = Position.X - Destination.X;
			var dy = Position.Y - Destination.Y;
			var distance = (int)JumpjetMath.Sqrt((double)dx * dx + (double)dy * dy);
			if (distance < 20)
			{
				Speed = DesiredSpeed = 0;
				Position = new JumpjetPosition(Destination.X, Destination.Y, Position.Z);
				if (!HasTarget && !BalloonHover)
				{
					DesiredHeight = 0;
					State = JumpjetState.Descending;
				}
				else
					Settle(world, previousPosition);
			}
			else if (distance < MaximumSpeed)
			{
				DesiredSpeed = MaximumSpeed / 8;
				if (!HasTarget)
					DesiredHeight = CruiseHeight / 2;
			}
			else if (distance < MaximumSpeed * 2)
			{
				DesiredSpeed = MaximumSpeed / 4;
				if (!HasTarget)
					DesiredHeight = CruiseHeight / 2;
				if (difference > TurnRate)
					DesiredSpeed = Math.Max(1, MaximumSpeed / 10);
			}
			else if (distance < MaximumSpeed * 50 / TurnRate)
			{
				DesiredSpeed = MaximumSpeed / 2;
				if (!HasTarget)
					DesiredHeight = (int)(CruiseHeight * .75);
				if (difference > TurnRate * 5)
					DesiredSpeed = Math.Max(1, MaximumSpeed / 5);
			}
			else
			{
				DesiredSpeed = MaximumSpeed;
				DesiredHeight = CruiseHeight;
			}

			if (BalloonHover)
				DesiredHeight = CruiseHeight;
		}

		void Settle(IJumpjetWorld world, JumpjetPosition? scatterOrigin = null)
		{
			if (world.CellOccupied(Position))
			{
				MoveTo(world.Scatter(scatterOrigin ?? Position));
				State = JumpjetState.Cruising;
			}
			else
			{
				world.OccupyCell(Position);
				State = JumpjetState.Hovering;
			}
		}

		public static JumpjetPosition AdjacentCell(JumpjetPosition position, int direction)
		{
			return new JumpjetPosition(position.X / 256 * 256 + 128 + OffsetX[direction],
				position.Y / 256 * 256 + 128 + OffsetY[direction], 0);
		}

		int HeightAhead(int frame, IJumpjetWorld world, bool currentIsBridge)
		{
			var current = world.ObstacleHeight(Position);
			if (currentIsBridge)
				current += 416;
			if (Speed <= 0)
				return current;
			var direction = (((Facing.Current(frame) >> 12) + 1) >> 1) & 7;
			var next = new JumpjetPosition(Position.X + OffsetX[direction], Position.Y + OffsetY[direction], Position.Z);
			var height = world.ObstacleHeight(next);
			if (world.IsBridge(next))
				current += 416; // Original adds the next bridge to the current sample.
			return height > current ? height : (height + current) / 2;
		}

		void Process(int frame, IJumpjetWorld world)
		{
			if (DesiredSpeed > Speed)
				Speed = Math.Min(MaximumSpeed, Speed + Acceleration);
			if (DesiredSpeed < Speed)
				Speed = Math.Max(0, Speed - Acceleration * 1.5);

			if (!NoWobbles && (State == JumpjetState.Hovering || State == JumpjetState.Cruising))
				wobblePhase += Math.PI * 2 / (15 / Wobbles);
			else
				wobblePhase = 0;

			var desiredHeight = wobblePhase == 0 ? DesiredHeight : (int)(JumpjetMath.Sin(wobblePhase) * Deviation + DesiredHeight);
			var floor = world.FloorHeight(Position);
			var isBridge = world.IsBridge(Position);
			if (isBridge && Position.Z >= floor + 416)
				floor += 416;
			var sameCell = Position.SameCell(Destination);
			var surface = State == JumpjetState.Grounded || State == JumpjetState.Descending || (sameCell && !BalloonHover)
				? floor : HeightAhead(frame, world, isBridge);
			var relative = Position.Z - surface;
			var z = Position.Z;
			if (relative < desiredHeight)
				z = relative + Climb > desiredHeight ? z + desiredHeight - relative : (int)(z + Climb);
			else if (relative > desiredHeight)
			{
				z = relative - Climb < desiredHeight ? z + desiredHeight - relative : (int)(z - Climb);
				z = Math.Max(floor, z);
				relative = Math.Max(0, relative);
			}

			if ((!sameCell && relative < desiredHeight / 2) || relative < desiredHeight / 4)
				Speed = 0;

			var step = (int)Speed;
			if (step != 0)
			{
				var angle = ((short)Facing.Current(frame) - 16383) * RadiansPerDirection;
				JumpjetMath.SinCos(angle, out var sin, out var cos);
				Position = new JumpjetPosition(JumpjetMath.Position(Position.X, cos * step), JumpjetMath.Position(Position.Y, -sin * step), z);
			}
			else if (z != Position.Z)
				Position = new JumpjetPosition(Position.X, Position.Y, z);
		}

		public int Hash
		{
			get
			{
				var bits = BitConverter.DoubleToInt64Bits(Speed) ^ BitConverter.DoubleToInt64Bits(DesiredSpeed) ^ BitConverter.DoubleToInt64Bits(wobblePhase);
				return Position.X ^ Position.Y ^ Position.Z ^ Destination.X ^ Destination.Y ^ Destination.Z ^ (Moving ? 1 : 0) ^ (HasTarget ? 2 : 0) ^ DesiredHeight ^ Facing.Hash ^ (int)State ^ (int)bits ^ (int)(bits >> 32);
			}
		}
	}
}
