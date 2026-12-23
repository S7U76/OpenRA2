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
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	public class RA2PlaneDynamicsInfo : TraitInfo, Requires<AircraftInfo>
	{
		public override object Create(ActorInitializer init) { return new RA2PlaneDynamics(); }
	}

	public enum RA2PlanePhase { Parked, TakeOff, Flight, Approach, Landing }

	// RA2 1.006 FlyLocomotion:.
	public sealed class RA2PlaneMotion
	{
		public JumpjetPosition Position { get; private set; }
		public readonly JumpjetFacing Facing;
		public double Throttle { get; private set; }
		public RA2PlanePhase Phase;
		public int LastFrame { get; private set; } = -1;
		public int Speed => NativeSpeed(35, Throttle);

		public RA2PlaneMotion(JumpjetPosition position, int facing)
		{
			Position = position;
			Facing = new JumpjetFacing(facing, 3);
		}

		public void SetPosition(JumpjetPosition position) { Position = position; }
		public static double ChangeThrottle(double current, double desired)
		{
			return current < desired ? Math.Min(desired, AddTowardZero(current, 0.1)) : Math.Max(desired, AddTowardZero(current, -0.1));
		}

		public static int DescentStep(int remaining) { return Math.Max(20, Math.Min(50, remaining / 20)); }
		public static int AscentStep(int remaining) { return Math.Min(20, remaining); }
		static double AddTowardZero(double origin, double offset)
		{
			// The plane's ftol helper leaves x87 in double precision with rounding toward zero.
			var sum = origin + offset;
			var b = sum - origin;
			var error = (origin - (sum - b)) + (offset - b);
			if (sum > 0 && error < 0)
				sum = Math.BitDecrement(sum);
			else if (sum < 0 && error > 0)
				sum = Math.BitIncrement(sum);
			return sum;
		}

		public static int NativeSpeed(int maximum, double throttle)
		{
			var product = maximum * throttle;
			var error = Math.FusedMultiplyAdd(maximum, throttle, -product);
			return (int)(error < 0 ? Math.BitDecrement(product) : product);
		}
		public static double ApproachThrottle(int distance)
		{
			return distance < 128 ? 0 : distance < 512 ? 0.5 : distance < 768 ? 0.75 : 1;
		}

		public void Step(int frame, int direction, int altitude, double throttle, int maximumSpeed, bool translate)
		{
			// Activities can complete and start another activity during the same simulation tick.
			if (frame == LastFrame)
				return;
			LastFrame = frame;
			var angle = ((short)Facing.Current(frame) - 16383) * -9.587672516830327E-05;
			var step = translate ? NativeSpeed(maximumSpeed, Throttle) : 0;
			var z = Position.Z;
			if (z < altitude)
				z += AscentStep(altitude - z);
			else if (z > altitude)
				z = Math.Max(altitude, z - DescentStep(z - altitude));
			Position = new JumpjetPosition((int)AddTowardZero(Position.X, JumpjetMath.Cos(angle) * step),
				(int)AddTowardZero(Position.Y, -JumpjetMath.Sin(angle) * step), z);
			Throttle = ChangeThrottle(Throttle, throttle);
			Facing.Set(direction, frame);
		}

		public void StartInFlight()
		{
			Phase = RA2PlanePhase.Flight;
			Throttle = 1.0;
		}

		public void FinishLanding(JumpjetPosition position)
		{
			Position = position;
			Throttle = 0;
			Phase = RA2PlanePhase.Parked;
		}

		public int Hash
		{
			get
			{
				var bits = BitConverter.DoubleToInt64Bits(Throttle);
				return Position.X ^ Position.Y ^ Position.Z ^ Facing.Hash ^ (int)bits ^ (int)(bits >> 32) ^ (int)Phase ^ LastFrame;
			}
		}
	}

	public sealed class RA2PlaneCrashSpeedInit : ValueActorInit<int>, ISingleInstanceInit
	{
		public RA2PlaneCrashSpeedInit(int value) : base(value) { }
	}

	public sealed class RA2PlaneDynamics : IAircraftFlightDynamics, INotifyCreated, IDeathActorInitModifier, ISync
	{
		Aircraft aircraft;
		WPos lastWorldPosition;
		WPos landingTarget;
		[Sync] int movementHash;
		public RA2PlaneMotion Motion { get; private set; }
		public int MovementSpeed => aircraft.MovementSpeed == 0 ? 0 : Math.Max(1, RA2PlaneMotion.NativeSpeed(MaximumSpeed, Motion.Throttle) * 4);

		void IDeathActorInitModifier.ModifyDeathActorInit(Actor self, TypeDictionary init)
		{
			if (Motion != null)
				init.Add(new RA2PlaneCrashSpeedInit(RA2PlaneMotion.NativeSpeed(MaximumSpeed, Motion.Throttle) * 4));
		}

		void INotifyCreated.Created(Actor self)
		{
			aircraft = self.Trait<Aircraft>();
			lastWorldPosition = aircraft.CenterPosition;
			Motion = new RA2PlaneMotion(Rocketeer.FromWorld(lastWorldPosition), NativeFacing(aircraft.Facing));
			if (self.World.Map.DistanceAboveTerrain(lastWorldPosition).Length > aircraft.LandAltitude.Length)
			{
				Motion.StartInFlight();
				aircraft.IsSettled = false;
				movementHash = Motion.Hash;
			}
		}

		static int NativeFacing(WAngle facing) { return Ra2MathTables.ToRa2Facing16(facing); }
		static int NativeHeight(int height) { return (int)Math.Round((double)height * 104 / 724); }
		int MaximumSpeed => aircraft.MovementSpeed / 4;
		void ReadPosition()
		{
			if (aircraft.CenterPosition != lastWorldPosition)
				Motion.SetPosition(Rocketeer.FromWorld(aircraft.CenterPosition));
		}

		void Apply(Actor self)
		{
			lastWorldPosition = Rocketeer.ToWorld(Motion.Position);
			aircraft.SetPosition(self, lastWorldPosition);
			aircraft.Facing = Ra2MathTables.FromRa2Facing16(Motion.Facing.Current(self.World.WorldTick));
			aircraft.Pitch = WAngle.Zero;
			aircraft.Roll = WAngle.Zero;
			aircraft.IsSettled = Motion.Phase == RA2PlanePhase.Parked;
			movementHash = Motion.Hash;
		}

		public void Fly(Actor self, WAngle facing, WDist altitude, in WVec moveOverride)
		{
			if (aircraft.MovementSpeed == 0)
				return;

			ReadPosition();
			Motion.Phase = RA2PlanePhase.Flight;
			var ground = aircraft.CenterPosition.Z - self.World.Map.DistanceAboveTerrain(aircraft.CenterPosition).Length;
			var height = NativeHeight(ground + altitude.Length);
			var speed = moveOverride == WVec.Zero ? MaximumSpeed
				: (int)Math.Round((double)MaximumSpeed * moveOverride.HorizontalLength / aircraft.MovementSpeed);
			Motion.Step(self.World.WorldTick, NativeFacing(facing), height, 1, speed, true);
			Apply(self);
		}

		public bool TakeOff(Actor self)
		{
			if (aircraft.MovementSpeed == 0)
				return false;

			ReadPosition();
			Motion.Phase = RA2PlanePhase.TakeOff;
			var altitude = NativeHeight(self.World.Map.DistanceAboveTerrain(aircraft.CenterPosition).Length);
			var ground = Motion.Position.Z - altitude;
			var cruise = NativeHeight(aircraft.Info.CruiseAltitude.Length);
			Motion.Step(self.World.WorldTick, NativeFacing(aircraft.Facing), ground + cruise, 1, MaximumSpeed, true);
			Apply(self);
			// Fly steers toward the order immediately while continuing the climb.
			return true;
		}

		public bool Land(Actor self, WPos position, WAngle? facing)
		{
			if (aircraft.MovementSpeed == 0)
				return false;

			if (Motion.LastFrame == self.World.WorldTick)
				return Motion.Phase == RA2PlanePhase.Parked;

			ReadPosition();
			var target = Rocketeer.FromWorld(position + new WVec(0, 0, aircraft.LandAltitude.Length));
			if (landingTarget != position || Motion.Phase != RA2PlanePhase.Approach && Motion.Phase != RA2PlanePhase.Landing)
			{
				landingTarget = position;
				Motion.Phase = RA2PlanePhase.Approach;
			}

			var dx = target.X - Motion.Position.X;
			var dy = target.Y - Motion.Position.Y;
			var distance = (int)JumpjetMath.Sqrt((double)dx * dx + (double)dy * dy);
			var direction = distance < 256 && facing.HasValue ? NativeFacing(facing.Value) : JumpjetLocomotion.Direction(Motion.Position, target);
			if (distance < 128 && Motion.Throttle < 0.05)
				Motion.Phase = RA2PlanePhase.Landing;
			var landing = Motion.Phase == RA2PlanePhase.Landing;
			var altitude = landing ? target.Z : target.Z + NativeHeight(aircraft.Info.CruiseAltitude.Length);
			Motion.Step(self.World.WorldTick, direction, altitude, landing ? 0 : RA2PlaneMotion.ApproachThrottle(distance), MaximumSpeed, !landing);
			if (landing && distance > 0)
			{
				var length = Math.Min(5, distance);
				var current = Motion.Position;
				Motion.SetPosition(new JumpjetPosition(current.X + dx * length / distance, current.Y + dy * length / distance, current.Z));
			}

			Apply(self);
			if (!landing || Motion.Position.Z > target.Z || distance > 5 || Motion.Facing.Current(self.World.WorldTick) != direction)
				return false;
			Motion.FinishLanding(target);
			Apply(self);
			// Preserve the exact subcell docking offset across the two coordinate systems.
			lastWorldPosition = position + new WVec(0, 0, aircraft.LandAltitude.Length);
			aircraft.SetPosition(self, lastWorldPosition);
			if (facing.HasValue)
				aircraft.Facing = facing.Value;
			return true;
		}
	}
}
