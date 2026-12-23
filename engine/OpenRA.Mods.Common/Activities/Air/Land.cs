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
using System.Linq;
using OpenRA.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Common.Activities
{
	public class Land : Activity
	{
		public enum LandStage { Approach, Gather, Descend, Touchdown }

		readonly Aircraft aircraft;
		readonly WVec offset;
		readonly WAngle? desiredFacing;
		readonly bool assignTargetOnFirstRun;
		readonly CPos[] clearCells;
		readonly WDist landRange;
		readonly Color? targetLineColor;

		Target target;
		WPos targetPosition;
		CPos landingCell;
		bool landingInitiated;

		public LandStage Stage { get; private set; } = LandStage.Approach;
		public WPos TargetPosition => targetPosition;
		int gatherTicks;

		public Land(Actor self, WAngle? facing = null, Color? targetLineColor = null)
			: this(self, Target.Invalid, new WDist(-1), WVec.Zero, facing, targetLineColor: targetLineColor)
		{
			assignTargetOnFirstRun = true;
		}

		public Land(Actor self, in Target target, WAngle? facing = null, Color? targetLineColor = null)
			: this(self, target, new WDist(-1), WVec.Zero, facing, targetLineColor: targetLineColor) { }

		public Land(Actor self, in Target target, WDist landRange, WAngle? facing = null, Color? targetLineColor = null)
			: this(self, target, landRange, WVec.Zero, facing, targetLineColor: targetLineColor) { }

		public Land(Actor self, in Target target, in WVec offset, WAngle? facing = null, Color? targetLineColor = null)
			: this(self, target, WDist.Zero, offset, facing, targetLineColor: targetLineColor) { }

		public Land(Actor self, in Target target, WDist landRange, in WVec offset, WAngle? facing = null, CPos[] clearCells = null, Color? targetLineColor = null)
		{
			aircraft = self.Trait<Aircraft>();
			this.target = target;
			this.offset = offset;
			this.clearCells = clearCells ?? Array.Empty<CPos>();
			this.landRange = landRange.Length >= 0 ? landRange : aircraft.Info.LandRange;
			this.targetLineColor = targetLineColor;

			// NOTE: Assigning null to desiredFacing means we should not prefer any particular facing and instead just
			// use whatever facing gives us the most direct path to the landing site.
			if (!facing.HasValue && aircraft.Info.TurnToLand)
				desiredFacing = aircraft.Info.InitialFacing;
			else
				desiredFacing = facing;
		}

		protected override void OnFirstRun(Actor self)
		{
			// When no target is provided we should land in the most direct manner possible.
			// TODO: For fixed-wing aircraft self.Location is not necessarily the most direct landing site.
			if (assignTargetOnFirstRun)
				target = Target.FromCell(self.World, self.Location);

			targetPosition = target.CenterPosition + offset;
			landingCell = self.World.Map.CellContaining(targetPosition);
		}

		public override bool Tick(Actor self)
		{
			if (IsCanceling || target.Type == TargetType.Invalid)
			{
				if (landingInitiated)
				{
					// We must return the actor to a sensible height before continuing.
					// If the aircraft lands when idle and is idle, continue landing,
					// otherwise climb back to CruiseAltitude.
					// TODO: Remove this after fixing all activities to work properly with arbitrary starting altitudes.
					var shouldLand = aircraft.Info.IdleBehavior == IdleBehaviorType.Land;
					var continueLanding = shouldLand && self.CurrentActivity.IsCanceling && self.CurrentActivity.NextActivity == null;
					if (!continueLanding)
					{
						var dat = self.World.Map.DistanceAboveTerrain(aircraft.CenterPosition);
						if (dat > aircraft.LandAltitude && dat < aircraft.Info.CruiseAltitude)
						{
							aircraft.RemoveInfluence();
							QueueChild(new TakeOff(self));
							return false;
						}

						aircraft.RemoveInfluence();
						return true;
					}
				}
				else
				{
					var dat = self.World.Map.DistanceAboveTerrain(aircraft.CenterPosition);
					if (dat > aircraft.LandAltitude && dat < aircraft.Info.CruiseAltitude)
					{
						QueueChild(new TakeOff(self));
						return false;
					}

					return true;
				}
			}

			var pos = aircraft.GetPosition();

			// Reevaluate target position in case the target has moved.
			targetPosition = target.CenterPosition + offset;
			landingCell = self.World.Map.CellContaining(targetPosition);

			if (aircraft.FlightDynamics != null && target.Type == TargetType.Actor)
				return TickFlightDynamics(self);

			// We are already at the landing location on the ground.
			if ((targetPosition - pos).LengthSquared == 0)
			{
				aircraft.IsSettled = true;
				return true;
			}

			// Look for free landing cell
			if (target.Type == TargetType.Terrain && !landingInitiated)
			{
				var newLocation = aircraft.FindLandingLocation(landingCell, landRange);

				// Cannot land so fly towards the last target location instead.
				if (!newLocation.HasValue)
				{
					QueueChild(aircraft.MoveTo(landingCell, 0));
					return true;
				}

				if (newLocation.Value != landingCell)
				{
					target = Target.FromCell(self.World, newLocation.Value);
					targetPosition = target.CenterPosition + offset;
					landingCell = self.World.Map.CellContaining(targetPosition);
				}
			}

			// For VTOL aircraft landing on open terrain (e.g. helicopter landing on ground)
			if (aircraft.Info.VTOL && target.Type == TargetType.Terrain)
			{
				if ((pos - targetPosition).HorizontalLengthSquared != 0)
				{
					// Line up the approach before moving a helicopter that cannot slide.
					if (aircraft.Info.AlignBeforeTerrainLanding && !aircraft.Info.CanSlide)
						QueueChild(new Turn(self, (targetPosition - pos).Yaw));

					QueueChild(new Fly(self, Target.FromPos(targetPosition)));
					return false;
				}

				if (desiredFacing.HasValue && desiredFacing.Value != aircraft.Facing)
				{
					QueueChild(new Turn(self, desiredFacing.Value));
					return false;
				}

				if (!landingInitiated)
				{
					var blockingCells = clearCells.Append(landingCell);
					if (!aircraft.CanLand(blockingCells, target.Actor))
					{
						QueueChild(new FlyIdle(self, 25));
						self.NotifyBlocker(blockingCells);
						return false;
					}

					if (aircraft.Info.LandingSounds.Length > 0)
						Game.Sound.Play(SoundType.World, aircraft.Info.LandingSounds, self.World, aircraft.CenterPosition);

					foreach (var notify in self.TraitsImplementing<INotifyLanding>())
						notify.Landing(self);

					aircraft.AddInfluence(landingCell);
					aircraft.EnteringCell(self);
					landingInitiated = true;
				}

				var landAltitude = self.World.Map.DistanceAboveTerrain(targetPosition) + aircraft.LandAltitude;
				if (Fly.VerticalTakeOffOrLandTick(self, aircraft, aircraft.Facing, landAltitude))
					return false;

				aircraft.IsSettled = true;
				return true;
			}

			// Landing on airfield / pad or conventional plane landing:
			// 1. Approach: aircraft flies back to the landing site at cruising altitude.
			// 2. Gather: aircraft positions itself above its designated pad at cruising altitude,
			//    aligns its facing, and waits for returning peers assigned to the same airfield to gather above.
			// 3. Descend: aircraft descends smoothly and visibly into its parking position.
			// 4. Touchdown: finalizes landing, plays landing sounds, and settles into parking position.
			var d = targetPosition - pos;
			var horizontalDist = d.HorizontalLength;
			var padAltitude = self.World.Map.DistanceAboveTerrain(targetPosition) + aircraft.LandAltitude;
			var currentDat = self.World.Map.DistanceAboveTerrain(aircraft.CenterPosition);
			var cruiseAltitude = aircraft.Info.CruiseAltitude;
			var turnSpeed = aircraft.IdleTurnSpeed ?? aircraft.TurnSpeed;

			// Stage 1: Approach - Fly back to the airfield at cruising altitude
			if (Stage == LandStage.Approach)
			{
				var move = aircraft.Info.CanSlide ? aircraft.FlyStep(d.Yaw) : aircraft.FlyStep(aircraft.Facing);
				var arrivalThreshold = Math.Max(move.HorizontalLength, 128);

				if (horizontalDist <= arrivalThreshold)
				{
					// Arrived directly above the designated parking pad at cruising altitude
					aircraft.SetPosition(self, new WPos(targetPosition.X, targetPosition.Y, aircraft.CenterPosition.Z));
					Stage = LandStage.Gather;
					gatherTicks = 0;
				}
				else
				{
					Fly.FlyTick(self, aircraft, d.Yaw, cruiseAltitude);
					return false;
				}
			}

			// Stage 2: Gather - Hold position above the airfield/pad and wait for returning peers
			if (Stage == LandStage.Gather)
			{
				gatherTicks++;

				// Maintain horizontal position directly above target pad at cruising altitude
				aircraft.SetPosition(self, new WPos(targetPosition.X, targetPosition.Y, aircraft.CenterPosition.Z));

				if (desiredFacing.HasValue)
					aircraft.Facing = Util.TickFacing(aircraft.Facing, desiredFacing.Value, turnSpeed);

				aircraft.Pitch = WAngle.Zero;
				aircraft.Roll = WAngle.Zero;

				const int minGatherTicks = 8;
				const int maxGatherTicks = 50;

				var allPeersGathered = AreAllPeersGathered(self);
				var facingAligned = !desiredFacing.HasValue || aircraft.Facing == desiredFacing.Value;

				if ((allPeersGathered && (gatherTicks >= minGatherTicks || facingAligned)) || gatherTicks >= maxGatherTicks)
				{
					var blockingCells = clearCells.Append(landingCell);
					if (!aircraft.CanLand(blockingCells, target.Actor))
					{
						QueueChild(new FlyIdle(self, 25));
						self.NotifyBlocker(blockingCells);
						return false;
					}

					if (!landingInitiated)
					{
						aircraft.AddInfluence(landingCell);
						aircraft.EnteringCell(self);
						landingInitiated = true;
					}

					Stage = LandStage.Descend;
				}
				else
					return false;
			}

			// Stage 3: Descend - Naturally and visibly descend into the designated parking position
			if (Stage == LandStage.Descend)
			{
				if (desiredFacing.HasValue)
					aircraft.Facing = Util.TickFacing(aircraft.Facing, desiredFacing.Value, turnSpeed);

				aircraft.Pitch = WAngle.Zero;
				aircraft.Roll = WAngle.Zero;

				var remainingAltitude = currentDat.Length - padAltitude.Length;
				var descentRate = Math.Max(aircraft.Info.AltitudeVelocity.Length * 2, cruiseAltitude.Length / 22);

				if (remainingAltitude > descentRate)
				{
					aircraft.SetPosition(self, new WPos(targetPosition.X, targetPosition.Y, aircraft.CenterPosition.Z - descentRate));
					return false;
				}

				Stage = LandStage.Touchdown;
			}

			// Stage 4: Touchdown - Settle into parking position on pad
			var landingAltVec = new WVec(WDist.Zero, WDist.Zero, aircraft.LandAltitude);
			aircraft.SetPosition(self, targetPosition + landingAltVec);

			if (desiredFacing.HasValue)
				aircraft.Facing = desiredFacing.Value;

			aircraft.Pitch = WAngle.Zero;
			aircraft.Roll = WAngle.Zero;
			aircraft.IsSettled = true;

			if (aircraft.Info.LandingSounds.Length > 0)
				Game.Sound.Play(SoundType.World, aircraft.Info.LandingSounds, self.World, aircraft.CenterPosition);

			foreach (var notify in self.TraitsImplementing<INotifyLanding>())
				notify.Landing(self);

			return true;
		}

		bool TickFlightDynamics(Actor self)
		{
			if (!landingInitiated)
			{
				var blockingCells = clearCells.Append(landingCell);
				if (!aircraft.CanLand(blockingCells, target.Actor))
				{
					QueueChild(new FlyIdle(self, 25));
					self.NotifyBlocker(blockingCells);
					return false;
				}

				aircraft.AddInfluence(landingCell);
				aircraft.EnteringCell(self);
				landingInitiated = true;
			}

			if (!aircraft.FlightDynamics.Land(self, targetPosition, desiredFacing))
				return false;

			aircraft.IsSettled = true;
			if (aircraft.Info.LandingSounds.Length > 0)
				Game.Sound.Play(SoundType.World, aircraft.Info.LandingSounds, self.World, aircraft.CenterPosition);
			foreach (var notify in self.TraitsImplementing<INotifyLanding>())
				notify.Landing(self);
			return true;
		}

		bool AreAllPeersGathered(Actor self)
		{
			var clusterRadiusSq = (long)WDist.FromCells(5).Length * WDist.FromCells(5).Length;
			var approachRadiusSq = (long)WDist.FromCells(12).Length * WDist.FromCells(12).Length;

			foreach (var other in self.World.ActorsWithTrait<Aircraft>())
			{
				var otherActor = other.Actor;
				if (otherActor == self || otherActor.IsDead || !otherActor.IsInWorld || otherActor.Owner != self.Owner)
					continue;

				var otherLand = otherActor.CurrentActivity?.ActivitiesImplementing<Land>().FirstOrDefault();
				if (otherLand != null)
				{
					var otherPadPos = otherLand.TargetPosition != WPos.Zero ? otherLand.TargetPosition : (otherLand.target.CenterPosition + otherLand.offset);

					// Is this other aircraft landing at the same airfield / pad cluster?
					var padDistSq = (otherPadPos - targetPosition).HorizontalLengthSquared;
					if (padDistSq > clusterRadiusSq)
						continue;

					// Is this other aircraft close enough to be considered part of the returning group?
					var planeDistSq = (otherActor.CenterPosition - otherPadPos).HorizontalLengthSquared;
					if (planeDistSq > approachRadiusSq)
						continue;

					// If the peer is still approaching (not yet gathered or descending), wait for them
					if (otherLand.Stage == LandStage.Approach)
						return false;
				}
				else
				{
					var otherRtb = otherActor.CurrentActivity?.ActivitiesImplementing<ReturnToBase>().FirstOrDefault();
					if (otherRtb != null)
					{
						var planeDistSq = (otherActor.CenterPosition - targetPosition).HorizontalLengthSquared;
						if (planeDistSq <= approachRadiusSq)
							return false;
					}
				}
			}

			return true;
		}

		public override IEnumerable<TargetLineNode> TargetLineNodes(Actor self)
		{
			if (targetLineColor != null)
				yield return new TargetLineNode(target, targetLineColor.Value);
		}
	}
}
