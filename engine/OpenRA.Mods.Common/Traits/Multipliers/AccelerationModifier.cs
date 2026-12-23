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
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Common.Traits
{
	public interface IRa2HoverSteering
	{
		int ReferenceBudget { get; }
		int Bearing(int2 delta);
		int Distance(int2 delta);
		int2 Advance(int2 position, int bearing, int budget);
	}

	[Desc("RA2 ground movement acceleration. Rates are fractions of full speed per 16 ms reference tick.")]
	public sealed class AccelerationModifierInfo : TraitInfo, Requires<MobileInfo>
	{
		[FieldLoader.Require]
		[Desc("Fraction added per reference tick.")]
		public readonly decimal Accel;

		[FieldLoader.Require]
		[Desc("Fraction subtracted per reference tick, including the reference unit's base speed for Drive locomotion.")]
		public readonly decimal Decel;

		[FieldLoader.Require]
		[Desc("Minimum fraction on the first powered step, before capping to the target speed.")]
		public readonly decimal MinimumStartingSpeed;

		[Desc("Use the hover locomotor's approach and braking rules.")]
		public readonly bool Hover = false;

		[Desc("Speed in the original rules for Drive locomotion.")]
		public readonly byte ReferenceDriveSpeed = 0;

		[Desc("Use the original straight Drive track points on flat ground.")]
		public readonly bool StraightDriveTrack = false;

		public override object Create(ActorInitializer init) => new AccelerationModifier(this);
	}

	public sealed class AccelerationModifier : ISpeedModifier, ITick, ISync
	{
		const double DriveApproachSpeed = 0.3f;
		const double HoverApproachSpeed = 0.5;

		readonly AccelerationModifierInfo info;
		readonly double acceleration;
		readonly double deceleration;
		readonly double minimumStartingSpeed;
		double speed;
		bool advanced;

		[Sync]
		WAngle turnFacing;

		[Sync]
		bool stopping;

		[Sync]
		int SpeedHash => speed.GetHashCode();

		internal bool Hover => info.Hover;
		internal bool StraightDriveTrack => info.StraightDriveTrack;
		internal bool IsStopping => stopping;
		internal int ReferenceDriveBudget => Math.Min(255, info.ReferenceDriveSpeed * 256 / 100);
		internal int SlowdownDistance => Hover ? 1024 : 4 * 500;

		public AccelerationModifier(AccelerationModifierInfo info)
		{
			if (info.Accel is <= 0 or > 1 || info.Decel is <= 0 or > 1 ||
				info.MinimumStartingSpeed is < 0 or > 1 || (!info.Hover && info.ReferenceDriveSpeed == 0))
				throw new YamlException("AccelerationModifier requires positive acceleration and braking rates, a starting fraction in [0, 1], and a reference speed for Drive.");

			this.info = info;
			acceleration = (double)info.Accel;
			deceleration = (double)info.Decel;
			minimumStartingSpeed = (double)info.MinimumStartingSpeed;
		}

		int ISpeedModifier.GetSpeedModifier() => Scale(100);

		internal void BeginMove() => stopping = false;
		internal void RequestStop() => stopping = true;
		internal void TurnTowards(WAngle facing) => turnFacing = facing;

		internal int Scale(int amount) => (int)(amount * speed);

		internal int DriveTerrainSpeed(Mobile mobile, Map map, bool downhill)
		{
			var cell = mobile.ToCell;
			var terrainSpeed = mobile.Locomotor.MovementSpeedForCell(cell);
			if (cell.Layer == 0)
			{
				var wheeled = mobile.Locomotor.Info.Name == "wheeled";
				terrainSpeed = map.GetTerrainInfo(cell).Type switch
				{
					"Rail" when !wheeled => 100,
					"Ore" or "Gems" when wheeled => 50,
					_ => terrainSpeed
				};
			}

			return downhill ? terrainSpeed * 120 / 100 : terrainSpeed;
		}

		internal int AdvanceMovement(Actor self, int amount, int terrainPercent, bool nearDestination)
		{
			advanced = true;
			Advance(self.World.Timestep, terrainPercent, nearDestination);
			return Scale(amount);
		}

		// RA2 1.006: MOVE_MOVING_BLOCK returns 1 without zeroing speed.
		internal void HoldSpeed()
		{
			advanced = true;
		}

		internal int AdvanceReferenceHover(int timestep, int amount, int targetPercent)
		{
			advanced = true;
			var accel = timestep > 0 && timestep != Ra2PathTiming.ReferenceTimestep
				? acceleration * timestep / Ra2PathTiming.ReferenceTimestep
				: acceleration;
			var decel = timestep > 0 && timestep != Ra2PathTiming.ReferenceTimestep
				? deceleration * timestep / Ra2PathTiming.ReferenceTimestep
				: deceleration;
			AdvanceTowards(targetPercent / 100.0, accel, decel, clampBrakingToTarget: false);
			return Scale(amount);
		}

		internal void Advance(int timestep, int terrainPercent, bool nearDestination)
		{
			var decel = deceleration * timestep / Ra2PathTiming.ReferenceTimestep;
			var target = Math.Min(terrainPercent, 100) / 100.0;
			if (Hover)
			{
				if (nearDestination || stopping)
					target = Math.Min(target, HoverApproachSpeed);
			}
			else if (stopping)
				target = Math.Min(target, DriveApproachSpeed);
			else if (nearDestination)
			{
				speed = Math.Max(DriveApproachSpeed, AddSpeed(-decel));
				return;
			}

			var accel = acceleration * timestep / Ra2PathTiming.ReferenceTimestep;
			AdvanceTowards(target, accel, decel, clampBrakingToTarget: !Hover);
		}

		void AdvanceTowards(double target, double accel, double decel, bool clampBrakingToTarget)
		{
			if (speed < target)
				speed = Math.Min(target, speed > 0 ? AddSpeed(accel) : Math.Max(accel, minimumStartingSpeed));
			else if (speed > target)
				speed = Math.Max(clampBrakingToTarget ? target : 0, AddSpeed(-decel));
		}

		double AddSpeed(double change)
		{
			// RA2's x87 update truncates the stored speed before converting it into a movement budget.
			var sum = speed + change;
			var roundedChange = sum - speed;
			var remainder = (speed - (sum - roundedChange)) + (change - roundedChange);
			return remainder < 0 ? Math.BitDecrement(sum) : sum;
		}

		void ITick.Tick(Actor self)
		{
			if (advanced)
			{
				advanced = false;
				return;
			}

			var mobile = (Mobile)self.OccupiesSpace;
			if (!stopping && mobile.TurnToMove)
			{
				var delta = (turnFacing - mobile.Facing).Angle;
				if (Hover && delta is > 128 and < 896)
					Advance(self.World.Timestep, 0, false);

				return;
			}

			speed = 0;
			stopping = false;
		}
	}
}
