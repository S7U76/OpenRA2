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

using System.Collections.Generic;
using System.Linq;
using OpenRA.Activities;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	// Pure state helper for RA2 1.006 AircraftClass::Mission_Attack for Fighter=yes (ORCA/BEAG):
	// After ammo is spent, flies straight for strictly bounded ROF ticks (default 10) unless near map edge,
	// then immediately breaks off and returns to base (no long FlyAttackRun overshoot).
	public enum Ra2FighterDecision
	{
		ContinueAttack,
		FlyBreakaway,
		ReturnToBase
	}

	public sealed class Ra2FighterBreakawayState
	{
		readonly int maxBreakawayTicks;
		int remainingTicks = -1;

		public bool InBreakaway => remainingTicks >= 0;
		public int RemainingTicks => remainingTicks;

		public Ra2FighterBreakawayState(int maxBreakawayTicks)
		{
			this.maxBreakawayTicks = maxBreakawayTicks < 0 ? 0 : maxBreakawayTicks;
		}

		public Ra2FighterDecision Evaluate(bool hasAmmo, bool atLandAltitude, bool nearMapEdge)
		{
			if (remainingTicks >= 0)
			{
				remainingTicks--;
				if (remainingTicks <= 0 || nearMapEdge)
					return Ra2FighterDecision.ReturnToBase;

				return Ra2FighterDecision.FlyBreakaway;
			}

			if (hasAmmo)
				return Ra2FighterDecision.ContinueAttack;

			if (atLandAltitude || maxBreakawayTicks == 0 || nearMapEdge)
				return Ra2FighterDecision.ReturnToBase;

			remainingTicks = maxBreakawayTicks;
			return Ra2FighterDecision.FlyBreakaway;
		}
	}

	[Desc("RA2 1.006 Fighter=yes attack behavior (AircraftClass::Mission_Attack for Harrier & Black Eagle).")]
	public class AttackRa2FighterInfo : AttackAircraftInfo
	{
		[Desc("Ticks to continue flying straight after ammo hits 0 before breaking off to ReturnToBase (RA2 Maverick ROF=10).")]
		public readonly int PostFireBreakawayTicks = 10;

		public override object Create(ActorInitializer init) { return new AttackRa2Fighter(init.Self, this); }
	}

	public class AttackRa2Fighter : AttackAircraft
	{
		public new readonly AttackRa2FighterInfo Info;

		public AttackRa2Fighter(Actor self, AttackRa2FighterInfo info)
			: base(self, info)
		{
			Info = info;
		}

		public override Activity GetAttackActivity(Actor self, AttackSource source, in Target newTarget, bool allowMove, bool forceAttack, Color? targetLineColor = null)
		{
			return new Ra2FighterAttack(self, source, newTarget, forceAttack, targetLineColor);
		}
	}

	sealed class Ra2FighterAttack : Activity, IActivityNotifyStanceChanged
	{
		readonly Aircraft aircraft;
		readonly AttackRa2Fighter attack;
		readonly Rearmable rearmable;
		readonly AmmoPool[] ammoPools;
		readonly AttackSource source;
		readonly bool forceAttack;
		readonly Color? targetLineColor;
		readonly Ra2FighterBreakawayState breakaway;

		Target target;
		Target lastVisibleTarget;
		WDist lastVisibleMaximumRange;
		BitSet<TargetableType> lastVisibleTargetTypes;
		Player lastVisibleOwner;
		bool useLastVisibleTarget;
		bool hasTicked;
		bool tookOff;
		bool returnToBase;
		WAngle breakawayFacing;

		public Target CurrentTarget => useLastVisibleTarget ? lastVisibleTarget : target;

		public Ra2FighterAttack(Actor self, AttackSource source, in Target target, bool forceAttack, Color? targetLineColor)
		{
			this.source = source;
			this.target = target;
			this.forceAttack = forceAttack;
			this.targetLineColor = targetLineColor;

			aircraft = self.Trait<Aircraft>();
			attack = self.Trait<AttackRa2Fighter>();
			rearmable = self.TraitOrDefault<Rearmable>();
			ammoPools = self.TraitsImplementing<AmmoPool>().ToArray();
			breakaway = new Ra2FighterBreakawayState(attack.Info.PostFireBreakawayTicks);

			if ((target.Type == TargetType.Actor && target.Actor.CanBeViewedByPlayer(self.Owner))
				|| target.Type == TargetType.FrozenActor || target.Type == TargetType.Terrain)
			{
				lastVisibleTarget = Target.FromPos(target.CenterPosition);
				lastVisibleMaximumRange = attack.GetMaximumRangeVersusTarget(target);

				if (target.Type == TargetType.Actor)
				{
					lastVisibleOwner = target.Actor.Owner;
					lastVisibleTargetTypes = target.Actor.GetEnabledTargetTypes();
				}
				else if (target.Type == TargetType.FrozenActor)
				{
					lastVisibleOwner = target.FrozenActor.Owner;
					lastVisibleTargetTypes = target.FrozenActor.TargetTypes;
				}
			}
		}

		bool HasAnyAmmo()
		{
			if (ammoPools.Length == 0)
				return true;

			for (var i = 0; i < ammoPools.Length; i++)
				if (ammoPools[i].HasAmmo)
					return true;

			return false;
		}

		bool IsNearMapEdge(Actor self, WAngle heading)
		{
			var ahead = self.CenterPosition + aircraft.FlyStep(heading) * 5;
			return !self.World.Map.ContainsPlayableCell(self.World.Map.CellContaining(ahead));
		}

		bool TransitionToReturnToBase(Actor self)
		{
			attack.ClearRequestedTarget();

			if (source == AttackSource.AttackMove)
				return true;

			if (attack.Info.AbortOnResupply)
			{
				NextActivity?.Cancel(self);
				Queue(new ReturnToBase(self, null, !aircraft.Info.TakeOffOnResupply));
			}
			else
				QueueChild(new ReturnToBase(self, null, !aircraft.Info.TakeOffOnResupply));

			returnToBase = true;
			return attack.Info.AbortOnResupply;
		}

		public override bool Tick(Actor self)
		{
			returnToBase = false;

			if (aircraft.ForceLanding)
				Cancel(self);

			if (IsCanceling)
				return true;

			// 1. Check post-fire breakaway and empty-ammo immediate RTB.
			var wasInBreakaway = breakaway.InBreakaway;
			var checkHeading = wasInBreakaway ? breakawayFacing : aircraft.Facing;
			var decision = breakaway.Evaluate(HasAnyAmmo(), aircraft.AtLandAltitude, IsNearMapEdge(self, checkHeading));

			if (decision == Ra2FighterDecision.FlyBreakaway)
			{
				if (!wasInBreakaway)
				{
					attack.ClearRequestedTarget();
					breakawayFacing = aircraft.Facing;
				}

				Fly.FlyTick(self, aircraft, breakawayFacing, aircraft.Info.CruiseAltitude);
				return false;
			}

			if (decision == Ra2FighterDecision.ReturnToBase)
				return TransitionToReturnToBase(self);

			if (hasTicked && attack.RequestedTarget.Type == TargetType.Invalid)
				return true;

			if (attack.IsTraitPaused)
				return false;

			target = target.Recalculate(self.Owner, out var targetIsHiddenActor);
			attack.SetRequestedTarget(target, forceAttack);
			hasTicked = true;

			if (!targetIsHiddenActor && target.Type == TargetType.Actor)
			{
				lastVisibleTarget = Target.FromTargetPositions(target);
				lastVisibleMaximumRange = attack.GetMaximumRangeVersusTarget(target);
				lastVisibleOwner = target.Actor.Owner;
				lastVisibleTargetTypes = target.Actor.GetEnabledTargetTypes();
			}
			else if (target.Type == TargetType.FrozenActor && !lastVisibleTarget.IsValidFor(self))
			{
				lastVisibleTarget = Target.FromTargetPositions(target);
				lastVisibleMaximumRange = attack.GetMaximumRangeVersusTarget(target);
				lastVisibleOwner = target.FrozenActor.Owner;
				lastVisibleTargetTypes = target.FrozenActor.TargetTypes;
			}

			// If a visible actor target died, immediately end the attack run (IdleBehavior: ReturnToBase sends us home).
			if (!targetIsHiddenActor && !target.IsValidFor(self))
				return true;

			useLastVisibleTarget = targetIsHiddenActor || !target.IsValidFor(self);
			if (useLastVisibleTarget && !lastVisibleTarget.IsValidFor(self))
				return true;

			if (rearmable != null && !useLastVisibleTarget && attack.Armaments.All(x => x.IsTraitPaused || !x.Weapon.IsValidAgainst(target, self.World, self)))
				return TransitionToReturnToBase(self);

			if (!tookOff && (aircraft.AtLandAltitude || self.World.Map.DistanceAboveTerrain(self.CenterPosition).Length < aircraft.Info.MinAirborneAltitude))
			{
				tookOff = true;
				QueueChild(new TakeOff(self));
				return false;
			}

			var pos = self.CenterPosition;
			if (useLastVisibleTarget)
			{
				if (self.Owner.IsBot && lastVisibleMaximumRange == WDist.Zero)
					return true;

				if (lastVisibleTarget.IsInRange(pos, lastVisibleMaximumRange))
					return true;

				var hiddenDelta = lastVisibleTarget.CenterPosition - pos;
				var hiddenFacing = hiddenDelta.HorizontalLengthSquared != 0 ? hiddenDelta.Yaw : aircraft.Facing;
				Fly.FlyTick(self, aircraft, hiddenFacing, aircraft.Info.CruiseAltitude);
				return false;
			}

			// Steer directly toward the target at CruiseAltitude; AttackFollow.Tick fires once inside range & arc.
			var targetPos = attack.GetTargetPosition(pos, target);
			var delta = targetPos - pos;
			var desiredFacing = delta.HorizontalLengthSquared != 0 ? delta.Yaw : aircraft.Facing;
			Fly.FlyTick(self, aircraft, desiredFacing, aircraft.Info.CruiseAltitude);
			return false;
		}

		protected override void OnLastRun(Actor self)
		{
			attack.ClearRequestedTarget();
		}

		void IActivityNotifyStanceChanged.StanceChanged(Actor self, AutoTarget autoTarget, UnitStance oldStance, UnitStance newStance)
		{
			if (newStance > oldStance || forceAttack)
				return;

			if (!lastVisibleTarget.IsValidFor(self) || !autoTarget.HasValidTargetPriority(self, lastVisibleOwner, lastVisibleTargetTypes))
				attack.ClearRequestedTarget();
		}

		public override IEnumerable<TargetLineNode> TargetLineNodes(Actor self)
		{
			if (targetLineColor != null)
			{
				if (returnToBase && ChildActivity != null)
					foreach (var n in ChildActivity.TargetLineNodes(self))
						yield return n;
				if (!returnToBase || !attack.Info.AbortOnResupply)
					yield return new TargetLineNode(CurrentTarget, targetLineColor.Value);
			}
		}
	}

	[Desc("RA2 1.006 Is_Strafe attack behavior (AircraftClass::Mission_Attack for Hornet & Osprey).")]
	public class AttackRa2StrafeInfo : AttackAircraftInfo
	{
		[Desc("Ticks to continue flying straight over the target after releasing payload before returning to carrier/base.")]
		public readonly int PostReleaseFlyoverTicks = 12;

		public override object Create(ActorInitializer init) { return new AttackRa2Strafe(init.Self, this); }
	}

	public class AttackRa2Strafe : AttackAircraft
	{
		public new readonly AttackRa2StrafeInfo Info;

		public AttackRa2Strafe(Actor self, AttackRa2StrafeInfo info)
			: base(self, info)
		{
			Info = info;
		}

		public override Activity GetAttackActivity(Actor self, AttackSource source, in Target newTarget, bool allowMove, bool forceAttack, Color? targetLineColor = null)
		{
			return new Ra2StrafeAttack(self, source, newTarget, forceAttack, targetLineColor);
		}
	}

	sealed class Ra2StrafeAttack : Activity
	{
		readonly Aircraft aircraft;
		readonly AttackRa2Strafe attack;
		readonly CarrierChild carrierChild;
		readonly AmmoPool[] ammoPools;
		readonly AttackSource source;
		readonly bool forceAttack;
		readonly Color? targetLineColor;
		readonly Ra2FighterBreakawayState flyover;

		Target target;
		bool hasTicked;
		bool tookOff;
		WAngle flyoverFacing;

		public Ra2StrafeAttack(Actor self, AttackSource source, in Target target, bool forceAttack, Color? targetLineColor)
		{
			this.source = source;
			this.target = target;
			this.forceAttack = forceAttack;
			this.targetLineColor = targetLineColor;

			aircraft = self.Trait<Aircraft>();
			attack = self.Trait<AttackRa2Strafe>();
			carrierChild = self.TraitOrDefault<CarrierChild>();
			ammoPools = self.TraitsImplementing<AmmoPool>().ToArray();
			flyover = new Ra2FighterBreakawayState(attack.Info.PostReleaseFlyoverTicks);
		}

		bool HasAnyAmmo()
		{
			if (ammoPools.Length == 0)
				return true;

			for (var i = 0; i < ammoPools.Length; i++)
				if (ammoPools[i].HasAmmo)
					return true;

			return false;
		}

		bool IsNearMapEdge(Actor self, WAngle heading)
		{
			var ahead = self.CenterPosition + aircraft.FlyStep(heading) * 5;
			return !self.World.Map.ContainsPlayableCell(self.World.Map.CellContaining(ahead));
		}

		public override bool Tick(Actor self)
		{
			if (aircraft.ForceLanding)
				Cancel(self);

			if (IsCanceling)
				return true;

			var wasInFlyover = flyover.InBreakaway;
			var checkHeading = wasInFlyover ? flyoverFacing : aircraft.Facing;
			var decision = flyover.Evaluate(HasAnyAmmo(), aircraft.AtLandAltitude, IsNearMapEdge(self, checkHeading));

			if (decision == Ra2FighterDecision.FlyBreakaway)
			{
				if (!wasInFlyover)
				{
					attack.ClearRequestedTarget();
					flyoverFacing = aircraft.Facing;
				}

				Fly.FlyTick(self, aircraft, flyoverFacing, aircraft.Info.CruiseAltitude);
				return false;
			}

			if (decision == Ra2FighterDecision.ReturnToBase)
			{
				attack.ClearRequestedTarget();
				if (carrierChild != null)
				{
					carrierChild.EnterSpawner(self);
					return true;
				}

				if (source != AttackSource.AttackMove)
					Queue(new ReturnToBase(self, null, !aircraft.Info.TakeOffOnResupply));

				return true;
			}

			if (hasTicked && attack.RequestedTarget.Type == TargetType.Invalid)
				return true;

			if (attack.IsTraitPaused)
				return false;

			target = target.Recalculate(self.Owner, out var targetIsHiddenActor);
			if (targetIsHiddenActor || !target.IsValidFor(self))
				return true;

			attack.SetRequestedTarget(target, forceAttack);
			hasTicked = true;

			if (!tookOff && (aircraft.AtLandAltitude || self.World.Map.DistanceAboveTerrain(self.CenterPosition).Length < aircraft.Info.MinAirborneAltitude))
			{
				tookOff = true;
				QueueChild(new TakeOff(self));
				return false;
			}

			var pos = self.CenterPosition;
			var targetPos = attack.GetTargetPosition(pos, target);
			var delta = targetPos - pos;
			var desiredFacing = delta.HorizontalLengthSquared != 0 ? delta.Yaw : aircraft.Facing;
			Fly.FlyTick(self, aircraft, desiredFacing, aircraft.Info.CruiseAltitude);
			return false;
		}

		protected override void OnLastRun(Actor self)
		{
			attack.ClearRequestedTarget();
		}

		public override IEnumerable<TargetLineNode> TargetLineNodes(Actor self)
		{
			if (targetLineColor != null && target.IsValidFor(self))
				yield return new TargetLineNode(target, targetLineColor.Value);
		}
	}
}
