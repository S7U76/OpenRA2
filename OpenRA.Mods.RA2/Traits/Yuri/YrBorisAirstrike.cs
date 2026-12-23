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
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Calls in an off-map MiG airstrike squadron when the specified armament paints a building target (Yuri's Revenge Boris).")]
	public sealed class YrBorisAirstrikeInfo : ConditionalTraitInfo
	{
		[ActorReference(typeof(AircraftInfo))]
		[FieldLoader.Require]
		[Desc("Aircraft actor spawned for the airstrike (e.g. bpln).")]
		public readonly string UnitType = null;

		[Desc("Armament name that triggers the airstrike when fired.")]
		public readonly string ArmamentName = "buildings";

		[Desc("Number of aircraft in the airstrike squadron.")]
		public readonly int SquadSize = 2;

		[Desc("Formation spacing between aircraft in the squadron.")]
		public readonly WVec SquadOffset = new(-1536, 1536, 0);

		[Desc("Distance past the map edge where aircraft spawn and exit.")]
		public readonly WDist Cordon = new(5120);

		[Desc("Minimum ticks between airstrike calls.")]
		public readonly int RechargeTime = 100;

		[Desc("Quantized approach directions.")]
		public readonly int QuantizedFacings = 32;

		[Desc("Optional sound played when the airstrike is called.")]
		public readonly string LaunchSound = null;

		public override object Create(ActorInitializer init) => new YrBorisAirstrike(this);
	}

	public sealed class YrBorisAirstrike : ConditionalTrait<YrBorisAirstrikeInfo>, INotifyAttack, ITick
	{
		readonly List<Actor> activeSquad = new();
		bool launchPending;
		int cooldown;

		public YrBorisAirstrike(YrBorisAirstrikeInfo info)
			: base(info) { }

		void ITick.Tick(Actor self)
		{
			if (activeSquad.Count > 0)
			{
				for (var i = activeSquad.Count - 1; i >= 0; i--)
				{
					var plane = activeSquad[i];
					if (plane == null || plane.IsDead || plane.Disposed || !plane.IsInWorld)
						activeSquad.RemoveAt(i);
				}

				// Match YR 1.001 AirstrikeClass: recharge timer only begins counting down once the
				// current MiG squadron has finished its bombing run and exited (or been destroyed).
				return;
			}

			if (!launchPending && cooldown > 0)
				cooldown--;
		}

		void INotifyAttack.PreparingAttack(Actor self, in Target target, Armament a, Barrel barrel) { }

		void INotifyAttack.Attacking(Actor self, in Target target, Armament a, Barrel barrel)
		{
			if (IsTraitDisabled || launchPending || activeSquad.Count > 0 || cooldown > 0 || a == null || a.Info.Name != Info.ArmamentName)
				return;

			if (target.Type == TargetType.Invalid)
				return;

			if (!self.World.Map.Rules.Actors.TryGetValue(Info.UnitType, out var aircraftActorInfo))
				return;

			var aircraftInfo = aircraftActorInfo.TraitInfoOrDefault<AircraftInfo>();
			if (aircraftInfo == null)
				return;

			cooldown = Info.RechargeTime;
			launchPending = true;

			var groundTarget = target.CenterPosition;
			var facing = new WAngle(1024 * self.World.SharedRandom.Next(Info.QuantizedFacings) / Info.QuantizedFacings);
			var altitude = aircraftInfo.CruiseAltitude.Length;
			var attackRotation = WRot.FromYaw(facing);
			var delta = new WVec(0, -1024, 0).Rotate(attackRotation);
			var airTarget = groundTarget + new WVec(0, 0, altitude);
			var startEdge = airTarget - (self.World.Map.DistanceToEdge(airTarget, -delta) + Info.Cordon).Length * delta / 1024;
			var finishEdge = airTarget + (self.World.Map.DistanceToEdge(airTarget, delta) + Info.Cordon).Length * delta / 1024;
			var owner = self.Owner;

			self.World.AddFrameEndTask(w =>
			{
				launchPending = false;
				if (!string.IsNullOrEmpty(Info.LaunchSound))
					Game.Sound.Play(SoundType.World, Info.LaunchSound, groundTarget);

				for (var i = -Info.SquadSize / 2; i <= Info.SquadSize / 2; i++)
				{
					if (i == 0 && (Info.SquadSize & 1) == 0)
						continue;

					var so = Info.SquadOffset;
					var spawnOffset = new WVec(i * so.Y, -Math.Abs(i) * so.X, 0).Rotate(attackRotation);
					var targetOffset = new WVec(i * so.Y, 0, 0).Rotate(attackRotation);

					var plane = w.CreateActor(Info.UnitType, new TypeDictionary
					{
						new CenterPositionInit(startEdge + spawnOffset),
						new OwnerInit(owner),
						new FacingInit(facing),
					});

					activeSquad.Add(plane);

					var bomber = plane.TraitOrDefault<AttackBomber>();
					bomber?.SetTarget(groundTarget);

					plane.QueueActivity(new Fly(plane, Target.FromPos(airTarget + spawnOffset)));
					plane.QueueActivity(new Fly(plane, Target.FromPos(finishEdge + spawnOffset)));
					plane.QueueActivity(new RemoveSelf());
				}
			});
		}
	}
}
