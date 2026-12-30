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
using OpenRA.GameRules;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Traits;
using Math = OpenRA.Mods.RA2.Traits.ApocalypseMissileMath;

namespace OpenRA.Mods.RA2.Projectiles
{
	// Pure deterministic RA2 1.006 BulletClass::AI + MoveBullet
	// configured for [AirToGroundMissile] (ROT=100, Speed=70, Arm=2, Shadow=no, AG=yes, AA=no).
	public sealed class Ra2AirToGroundMissileMotion
	{
		const double DirectionScale = -10430.060040584269;
		const double RadiansPerDirection = -9.587672516830327e-05;
		public const int MaxFlightTicks = 200;

		double vx, vy, vz, progress;
		readonly int maximumSpeed;
		readonly int rateOfTurn;
		readonly JumpjetPosition fuseTarget;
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
		public int Age => age;
		public int Facing => Direction(-vy, vx);

		public Ra2AirToGroundMissileMotion(JumpjetPosition position, double x, double y, double z,
			int maximumSpeed, int rateOfTurn, JumpjetPosition fuseTarget, int arm)
		{
			Position = position;
			vx = x;
			vy = y;
			vz = z;
			this.maximumSpeed = System.Math.Max(1, maximumSpeed);
			this.rateOfTurn = System.Math.Clamp(rateOfTurn, 1, 200);
			this.fuseTarget = fuseTarget;
			this.arm = arm;
			fuseDistance = Distance(position, fuseTarget);
			Normalize(1);
		}

		static double Length(double x, double y, double z) =>
			Math.Sqrt(Math.Add(Math.Add(Math.Multiply(x, x), Math.Multiply(y, y)), Math.Multiply(z, z)));

		static int Distance(JumpjetPosition a, JumpjetPosition b) =>
			(int)Length(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

		static double HorizontalLength(double x, double y) =>
			Math.Sqrt(Math.Add(Math.Multiply(x, x), Math.Multiply(y, y)));

		static int Direction(double y, double x) =>
			(ushort)(int)Math.Multiply(Math.Add(Math.Atan2(y, x), -System.Math.PI / 2), DirectionScale);

		static double Angle(int direction) =>
			Math.Multiply((short)direction - 16383, RadiansPerDirection);

		// TechnoClass::Fire: launches forward along aircraft heading and angled downward toward the ground target.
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

			var len = Length(vx, vy, vz);
			if (len <= 0)
				return;

			var multiplier = Math.Divide(speed, len);
			vx = Math.Multiply(vx, multiplier);
			vy = Math.Multiply(vy, multiplier);
			vz = Math.Multiply(vz, multiplier);
		}

		int Move(JumpjetPosition target, int turnRate, Func<JumpjetPosition, int> floorHeight)
		{
			Position = new JumpjetPosition(Position.X + (int)vx, Position.Y + (int)vy, Position.Z + (int)vz);

			var dx = target.X - Position.X;
			var dy = target.Y - Position.Y;
			var dz = target.Z - Position.Z;
			var facing = Turn(Direction(-vy, vx), Direction(-dy, dx), turnRate);
			if (vx == 0 && vy == 0)
				vx = 100;

			var horizontalSpeed = HorizontalLength(vx, vy);
			vx = Math.Multiply(Math.Cos(Angle(facing)), horizontalSpeed);
			vy = -Math.Multiply(Math.Sin(Angle(facing)), horizontalSpeed);

			var oldPitch = Direction(vz, HorizontalLength(vx, vy));
			var horizontalDistance = (int)HorizontalLength(dx, dy);
			int desiredPitch;
			int pitchRate;

			if (horizontalDistance > 768 && (((turnRate >> 7) + 1) >> 1 & 255) > 1)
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

			var pitch = Turn(oldPitch, desiredPitch, pitchRate);
			var speed = Length(vz, vx, vy);
			var oldAngle = Angle(oldPitch);
			if (oldAngle != 0)
			{
				var cosOld = Math.Cos(oldAngle);
				if (System.Math.Abs(cosOld) > 1e-6)
				{
					vx = Math.Divide(vx, cosOld);
					vy = Math.Divide(vy, cosOld);
				}
			}

			var angle = Angle(pitch);
			vx = Math.Multiply(vx, Math.Cos(angle));
			vy = Math.Multiply(vy, Math.Cos(angle));
			vz = Math.Multiply(Math.Sin(angle), speed);

			return (int)Length(dx, dy, dz / 4);
		}

		public void Tick(int frame, int id, JumpjetPosition target, Func<JumpjetPosition, int> floorHeight)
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
			var turnRate = (int)Math.Multiply(Math.Add(1.25, Math.Multiply(0.25, Math.Sin(phase))), rateOfTurn);
			if (Distance(Position, target) < 256)
				turnRate = (int)(turnRate * 1.5);

			// Clamp into valid byte range so high ROT (e.g. ROT=100 * 1.5 * 1.5) never wraps on cast.
			var clampedTurn = System.Math.Clamp(turnRate, 1, 255);

			var previous = Position;
			var distance = Move(target, courseLocked ? 0 : clampedTurn << 8, floorHeight);
			var height = previous.Z - floorHeight(previous);
			var currentSpeed = Length(vx, vy, vz);

			Detonated = distance <= currentSpeed * 0.5 || height <= 0 || age >= MaxFlightTicks;
			if (distance <= currentSpeed * 0.5 && height > 0)
				Position = target;

			if (!courseLocked)
			{
				var delta = Distance(previous, target) - Distance(Position, target);
				if (flightTicks++ < 60)
					progress += delta;
				else
				{
					progress = Math.Add(Math.Multiply(progress, 59.0 / 60), delta);
					Detonated |= progress >= 0 && progress < 60;
				}
			}

			// FuseClass::Checkup: arming delay and proximity check on target coordinates.
			if (!Detonated && age >= arm)
			{
				var halfDistance = Distance(Position, fuseTarget) / 2;
				Detonated = halfDistance < 32 || (halfDistance < 256 && halfDistance > fuseDistance);
				if (halfDistance < 32)
					Position = target;
				fuseDistance = halfDistance;
			}

			age++;
		}
	}

	[Desc("RA2 1.006 [AirToGroundMissile] projectile (Harrier Maverick, Black Eagle Maverick2, YR MiG).")]
	public sealed class Ra2AirToGroundMissileInfo : IProjectileInfo
	{
		[Desc("Projectile speed in RA2 leptons/tick (rules.ini Maverick Speed=70).")]
		public readonly int Speed = 70;

		[Desc("Rate of turn in RA2 units (rules.ini AirToGroundMissile ROT=100).")]
		public readonly int RateOfTurn = 100;

		[Desc("Arming ticks before proximity fuse activates (rules.ini Arm=2).")]
		public readonly int Arm = 2;

		[Desc("Missile sprite image (rules.ini Image=DRAGON).")]
		public readonly string Image = "dragon";

		[PaletteReference]
		[Desc("Palette used to render the missile sprite.")]
		public readonly string Palette = "ra";

		[Desc("When true, impacts directly on the guided target actor (matching YR [MIGWH] CellSpread=0 single-target behavior).")]
		public readonly bool DirectHitTarget = false;

		public IProjectile Create(ProjectileArgs args) => new Ra2AirToGroundMissile(this, args);
	}

	sealed class Ra2AirToGroundMissile : IProjectile, ISync
	{
		// LineTrailClass::Update starts each sample at 255 and decays by 16 per tick (art.ini [DRAGON] LineTrailColorDecrement=16).
		const int TrailDecrement = 16;

		readonly Ra2AirToGroundMissileInfo info;
		readonly ProjectileArgs args;
		readonly World world;
		readonly Ra2AirToGroundMissileMotion motion;
		readonly Animation sprite;
		readonly List<(WPos Position, int Strength)> trail = new(16);

		JumpjetPosition lastTargetPosition;

		[Sync] WPos position;
		[Sync] bool detonated;

		public Ra2AirToGroundMissile(Ra2AirToGroundMissileInfo info, ProjectileArgs args)
		{
			this.info = info;
			this.args = args;
			world = args.SourceActor.World;

			var launch = Rocketeer.FromWorld(args.Source);
			lastTargetPosition = Rocketeer.FromWorld(args.PassiveTarget);
			var spawn = new JumpjetPosition(launch.X, launch.Y, System.Math.Max(launch.Z, FloorHeight(launch) + 1));
			position = Rocketeer.ToWorld(spawn);

			var nativeFacing = Ra2MathTables.ToRa2Facing16(args.Facing);
			var (vx, vy, vz) = Ra2AirToGroundMissileMotion.LaunchVector(spawn, lastTargetPosition, nativeFacing);
			motion = new Ra2AirToGroundMissileMotion(spawn, vx, vy, vz, info.Speed, info.RateOfTurn, lastTargetPosition, info.Arm);

			sprite = new Animation(world, info.Image, () => new WAngle(SpriteFrame * 32));
			sprite.Play("idle");
		}

		WAngle Facing => Ra2MathTables.FromRa2Facing16(motion.Facing);

		// BulletClass::ShapeNumber and its 32-entry frame table.
		int SpriteFrame => (28 - ((motion.Facing + 1024) >> 11)) & 31;

		int FloorHeight(JumpjetPosition p)
		{
			var worldPosition = Rocketeer.ToWorld(p);
			return (worldPosition.Z - world.Map.DistanceAboveTerrain(worldPosition).Length) * 104 / 724;
		}

		public void Tick(World world)
		{
			if (!detonated && (trail.Count == 0 || trail[0].Position != position))
				trail.Insert(0, (position, 255));

			for (var i = trail.Count - 1; i >= 0; i--)
			{
				var (point, strength) = trail[i];
				strength -= TrailDecrement;
				if (strength <= 0)
					trail.RemoveAt(i);
				else
					trail[i] = (point, strength);
			}

			if (detonated)
			{
				if (trail.Count == 0)
					world.AddFrameEndTask(w => w.Remove(this));
				return;
			}

			if (args.GuidedTarget.IsValidFor(args.SourceActor))
			{
				var targetWorldPos = args.Weapon.TargetActorCenter
					? args.GuidedTarget.CenterPosition
					: args.GuidedTarget.Positions.PositionClosestTo(position);
				lastTargetPosition = Rocketeer.FromWorld(targetWorldPos);
			}

			motion.Tick(world.WorldTick, (int)(args.SourceActor.ActorID % 15), lastTargetPosition, FloorHeight);
			position = Rocketeer.ToWorld(motion.Position);

			var cell = world.Map.CellContaining(position);
			detonated = motion.Detonated || !world.Map.Contains(cell);
			if (detonated)
			{
				var impact = new WarheadArgs(args)
				{
					ImpactPosition = position,
					ImpactOrientation = WRot.FromYaw(Facing)
				};
				var impactTarget = info.DirectHitTarget && args.GuidedTarget.Type == TargetType.Actor && args.GuidedTarget.IsValidFor(args.SourceActor)
					? args.GuidedTarget
					: Target.FromPos(position);
				args.Weapon.Impact(impactTarget, impact);
			}
		}

		public IEnumerable<IRenderable> Render(WorldRenderer wr)
		{
			for (var i = 0; i < trail.Count - 1; i++)
			{
				var (start, strength) = trail[i];
				var end = trail[i + 1].Position;
				if (!world.FogObscures(start) || !world.FogObscures(end))
					yield return new MissileTrailRenderable(start, end, strength);
			}

			if (!detonated && !world.FogObscures(position))
				foreach (var renderable in sprite.Render(position, wr.Palette(info.Palette)))
					yield return renderable;
		}
	}
}
