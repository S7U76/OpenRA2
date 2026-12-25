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
using OpenRA.Activities;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Common.Activities
{
	public class TakeOff : Activity
	{
		readonly Aircraft aircraft;

		public TakeOff(Actor self)
		{
			aircraft = self.Trait<Aircraft>();
		}

		protected override void OnFirstRun(Actor self)
		{
			if (aircraft.ForceLanding)
				return;

			if (aircraft.HasInfluence())
				aircraft.RemoveInfluence();

			if (self.World.Map.DistanceAboveTerrain(aircraft.CenterPosition).Length > aircraft.Info.MinAirborneAltitude)
				return;

			if (aircraft.Info.TakeoffSounds.Length > 0)
				Game.Sound.Play(SoundType.World, aircraft.Info.TakeoffSounds, self.World, aircraft.CenterPosition);

			foreach (var notify in self.TraitsImplementing<INotifyTakeOff>())
				notify.TakeOff(self);
		}

		public override bool Tick(Actor self)
		{
			// Refuse to take off if it would land immediately again.
			if (aircraft.ForceLanding)
			{
				Cancel(self);
				return true;
			}

			if (aircraft.FlightDynamics != null)
				return aircraft.FlightDynamics.TakeOff(self);

			var dat = self.World.Map.DistanceAboveTerrain(aircraft.CenterPosition);
			var targetAltitude = aircraft.Info.CruiseAltitude.Length;

			if (dat.Length < targetAltitude)
			{
				// VTOL aircraft climb at their configured AltitudeVelocity; runway aircraft without FlightDynamics climb quickly.
				var climbRate = aircraft.Info.VTOL
					? Math.Max(1, aircraft.Info.AltitudeVelocity.Length)
					: Math.Max(aircraft.Info.AltitudeVelocity.Length * 2, targetAltitude / 20);
				var deltaZ = Math.Min(climbRate, targetAltitude - dat.Length);

				if (aircraft.Info.VTOL)
				{
					// VTOL vertical takeoff
					aircraft.SetPosition(self, aircraft.CenterPosition + new WVec(0, 0, deltaZ));
				}
				else
				{
					// Forward takeoff run along pad heading while climbing quickly
					var fwd = aircraft.FlyStep(aircraft.MovementSpeed * 3 / 4, aircraft.Facing);
					aircraft.SetPosition(self, aircraft.CenterPosition + new WVec(fwd.X, fwd.Y, deltaZ));

					// Pitch up during climb
					if (aircraft.Info.PitchSpeed != WAngle.Zero || aircraft.Info.MaximumPitch != WAngle.Zero)
						aircraft.Pitch = Util.TickFacing(aircraft.Pitch, -aircraft.Info.MaximumPitch,
							aircraft.Info.PitchSpeed != WAngle.Zero ? aircraft.Info.PitchSpeed : new WAngle(16));
				}

				return false;
			}

			// Reached cruising altitude: level out and transition to normal flight
			aircraft.Pitch = WAngle.Zero;
			return true;
		}
	}
}
