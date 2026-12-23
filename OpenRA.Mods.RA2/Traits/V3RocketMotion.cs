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
	// RA2 1.006 RocketLocomotionClass, in original leptons/frames.
	public sealed class V3RocketMotion
	{
		public JumpjetPosition Position { get; private set; }
		public readonly JumpjetPosition Destination;
		public readonly JumpjetFacing Facing;
		public float Pitch { get; private set; } = Ra2MathTables.TruncateToSingle(.21f * (Math.PI / 2));
		public double Speed { get; private set; }
		public int State { get; private set; } = 2;
		public bool Exploded { get; private set; }
		int frame, curveDistance;

		public V3RocketMotion(JumpjetPosition position, JumpjetPosition destination, int facing)
		{
			Position = position;
			Destination = destination;
			Facing = new JumpjetFacing(facing, 3);
		}

		int Distance()
		{
			var x = Position.X - Destination.X;
			var y = Position.Y - Destination.Y;
			return (int)JumpjetMath.Sqrt(x * x + y * y);
		}

		double TargetPitch()
		{
			var x = Destination.X - Position.X;
			var y = Destination.Y - Position.Y;
			var horizontal = JumpjetMath.Sqrt(x * x + y * y);
			return horizontal > 0 ? JumpjetMath.Atan((Destination.Z - Position.Z) / horizontal) : -Math.PI / 2;
		}

		public void Tick()
		{
			if (Exploded) return;
			switch (State)
			{
				case 2:
					Speed = 0;
					Pitch = Ra2MathTables.TruncateToSingle(.21f * (Math.PI / 2) + (.5f * (Math.PI / 2) - .21f * (Math.PI / 2)) * Math.Min(frame, 60) / 60.0);
					if (frame >= 60) State = 3;
					break;
				case 3:
					Speed = Math.Min(38, Speed + .4f);
					if (Position.Z >= 768)
					{
						State = 4;
						curveDistance = Distance();
					}
					break;
				case 4:
				case 5:
					if (State == 4) Speed = Math.Min(38, Speed + .4f);
					if (JumpjetMath.Position(Position.Z, JumpjetMath.Sin(Pitch) * 256) <= Destination.Z)
					{
						Exploded = true;
						frame++;
						return;
					}
					if (State == 4 && curveDistance != 0)
					{
						var ratio = (double)Distance() / curveDistance;
						Pitch = Ra2MathTables.TruncateToSingle(.5f * (Math.PI / 2) * ratio + TargetPitch() * (1 - ratio));
					}
					else
					{
						var difference = TargetPitch() - Pitch;
						Pitch = Ra2MathTables.TruncateToSingle(Pitch + Math.Clamp(difference, -.05f, .05f));
					}
					Facing.Set(JumpjetLocomotion.Direction(Position, Destination), frame);
					break;
			}

			if (Speed > 0)
			{
				var speed = (int)Speed;
				var horizontal = (int)(JumpjetMath.Cos(Pitch) * speed);
				var angle = ((short)Facing.Current(frame) - 16383) * -9.587672516830327E-05;
				Position = new JumpjetPosition(
					JumpjetMath.Position(Position.X, JumpjetMath.Cos(angle) * horizontal),
					JumpjetMath.Position(Position.Y, -JumpjetMath.Sin(angle) * horizontal),
					JumpjetMath.Position(Position.Z, JumpjetMath.Sin(Pitch) * speed));
			}
			frame++;
		}

		public int CurrentFacing => Facing.Current(frame == 0 ? 0 : frame - 1);
		public JumpjetPosition NosePosition
		{
			get
			{
				var horizontal = (int)(JumpjetMath.Cos(Pitch) * 256);
				var angle = ((short)CurrentFacing - 16383) * -9.587672516830327E-05;
				return new JumpjetPosition(JumpjetMath.Position(Position.X, JumpjetMath.Cos(angle) * horizontal),
					JumpjetMath.Position(Position.Y, -JumpjetMath.Sin(angle) * horizontal),
					JumpjetMath.Position(Position.Z, JumpjetMath.Sin(Pitch) * 256));
			}
		}
		public int Hash => Position.X ^ Position.Y ^ Position.Z ^ BitConverter.SingleToInt32Bits(Pitch) ^ Facing.Hash ^ frame ^ curveDistance;
	}
}
