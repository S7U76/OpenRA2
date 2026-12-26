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
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Common.Activities
{
	/* non-turreted attack */
	public class Attack : Activity, IActivityNotifyStanceChanged, IRa2ScatterableAttack
	{
		[Flags]
		protected enum AttackStatus { UnableToAttack, NeedsToTurn, NeedsToMove, Attacking }

		readonly AttackFrontal[] allAttackTraits;
		RevealsShroud[] revealsShroud;
		readonly IMove move;
		readonly Mobile mobile;
		readonly IFacing facing;
		readonly IPositionable positionable;
		readonly bool forceAttack;
		readonly Color? targetLineColor;

		protected Target target;
		public Target CurrentTarget => useLastVisibleTarget ? lastVisibleTarget : target;
		Target lastVisibleTarget;
		WDist lastVisibleMaximumRange;
		BitSet<TargetableType> lastVisibleTargetTypes;
		Player lastVisibleOwner;
		bool useLastVisibleTarget;
		bool wasMovingWithinRange;
		bool firedSingleShot;
		MoveWithinRange lastClassicApproach;
		CPos lastClassicApproachStartCell;
		int classicApproachWaitTicks;
		int classicBlockedAttempts;
		int unreachablePathAttempts;
		int unreachableBackoffTicks;

		bool IRa2ScatterableAttack.TryQueueScatterMove(Actor self, Activity moveActivity)
		{
			if (IsCanceling || ChildActivity != null)
				return false;

			QueueChild(moveActivity);
			return true;
		}

		WDist minRange;
		WDist maxRange;
		AttackStatus attackStatus = AttackStatus.UnableToAttack;

		public Attack(Actor self, in Target target, bool allowMovement, bool forceAttack, Color? targetLineColor = null)
		{
			this.target = target;
			this.targetLineColor = targetLineColor;
			this.forceAttack = forceAttack;

			allAttackTraits = self.TraitsImplementing<AttackFrontal>().ToArray();
			facing = self.Trait<IFacing>();
			positionable = self.Trait<IPositionable>();

			var iMove = self.TraitOrDefault<IMove>();
			mobile = iMove as Mobile;
			move = allowMovement ? iMove : null;

			// The target may become hidden between the initial order request and the first tick (e.g. if queued)
			// Moving to any position (even if quite stale) is still better than immediately giving up
			if ((target.Type == TargetType.Actor && target.Actor.CanBeViewedByPlayer(self.Owner))
			    || target.Type == TargetType.FrozenActor || target.Type == TargetType.Terrain)
			{
				lastVisibleTarget = Target.FromPos(target.CenterPosition);

				var minMaxRange = WDist.MaxValue;
				var foundAttack = false;
				for (var i = 0; i < allAttackTraits.Length; i++)
				{
					var at = allAttackTraits[i];
					if (at.IsTraitDisabled)
						continue;

					var r = at.GetMaximumRangeVersusTarget(target);
					if (!foundAttack || r < minMaxRange)
					{
						minMaxRange = r;
						foundAttack = true;
					}
				}

				if (foundAttack)
					lastVisibleMaximumRange = minMaxRange;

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

		protected virtual Target RecalculateTarget(Actor self, out bool targetIsHiddenActor)
		{
			return target.Recalculate(self.Owner, out targetIsHiddenActor);
		}

		public override bool Tick(Actor self)
		{
			if (IsCanceling || firedSingleShot)
				return true;

			var anyActiveAttack = false;
			for (var i = 0; i < allAttackTraits.Length; i++)
			{
				if (!allAttackTraits[i].IsTraitDisabled)
				{
					anyActiveAttack = true;
					break;
				}
			}

			if (!anyActiveAttack)
			{
				Cancel(self);
				return false;
			}

			target = RecalculateTarget(self, out var targetIsHiddenActor);

			if (!targetIsHiddenActor && target.Type == TargetType.Actor)
			{
				lastVisibleTarget = Target.FromTargetPositions(target);
				var minMaxRange = WDist.MaxValue;
				var foundAttack = false;
				for (var i = 0; i < allAttackTraits.Length; i++)
				{
					var at = allAttackTraits[i];
					if (at.IsTraitDisabled)
						continue;

					var r = at.GetMaximumRangeVersusTarget(target);
					if (!foundAttack || r < minMaxRange)
					{
						minMaxRange = r;
						foundAttack = true;
					}
				}

				if (foundAttack)
					lastVisibleMaximumRange = minMaxRange;

				lastVisibleOwner = target.Actor.Owner;
				lastVisibleTargetTypes = target.Actor.GetEnabledTargetTypes();
			}

			useLastVisibleTarget = targetIsHiddenActor || !target.IsValidFor(self);

			// If we are ticking again after previously sequencing a MoveWithRange then that move must have completed
			// Either we are in range and can see the target, or we've lost track of it and should give up
			if (wasMovingWithinRange && targetIsHiddenActor)
				return true;

			// Target is hidden or dead, and we don't have a fallback position to move towards
			if (useLastVisibleTarget && !lastVisibleTarget.IsValidFor(self))
				return true;

			wasMovingWithinRange = false;
			var pos = self.CenterPosition;
			var checkTarget = useLastVisibleTarget ? lastVisibleTarget : target;

			// We don't know where the target actually is, so move to where we last saw it
			if (useLastVisibleTarget)
			{
				// We've reached the assumed position but it is not there or we can't move any further - give up
				if (checkTarget.IsInRange(pos, lastVisibleMaximumRange) || move == null || lastVisibleMaximumRange == WDist.Zero)
					return true;

				// Move towards the last known position
				wasMovingWithinRange = true;
				QueueChild(move.MoveWithinRange(target, WDist.Zero, lastVisibleMaximumRange, checkTarget.CenterPosition, Color.Red));
				return false;
			}

			attackStatus = AttackStatus.UnableToAttack;

			for (var i = 0; i < allAttackTraits.Length; i++)
			{
				var attack = allAttackTraits[i];
				if (attack.IsTraitDisabled)
					continue;

				var status = TickAttack(self, attack);
				attack.IsAiming = status == AttackStatus.Attacking || status == AttackStatus.NeedsToTurn;
				if (firedSingleShot)
					return false;
			}

			if (attackStatus.HasFlag(AttackStatus.NeedsToMove))
				wasMovingWithinRange = true;

			if (attackStatus >= AttackStatus.NeedsToTurn)
				return false;

			return true;
		}

		protected override void OnLastRun(Actor self)
		{
			for (var i = 0; i < allAttackTraits.Length; i++)
				if (!allAttackTraits[i].IsTraitDisabled)
					allAttackTraits[i].IsAiming = false;
		}

		protected virtual AttackStatus TickAttack(Actor self, AttackFrontal attack)
		{
			if (!target.IsValidFor(self))
				return AttackStatus.UnableToAttack;

			if (attack.Info.AttackRequiresEnteringCell && !positionable.CanEnterCell(target.Actor.Location, null, BlockedByActor.None))
				return AttackStatus.UnableToAttack;

			if (!attack.Info.TargetFrozenActors && !forceAttack && target.Type == TargetType.FrozenActor)
			{
				// Try to move within range, drop the target otherwise
				if (move == null)
					return AttackStatus.UnableToAttack;

				revealsShroud ??= self.TraitsImplementing<RevealsShroud>().ToArray();
				RevealsShroud rs = null;
				var bestSight = WDist.Zero;
				for (var i = 0; i < revealsShroud.Length; i++)
				{
					var s = revealsShroud[i];
					if (!s.IsTraitDisabled && (rs == null || s.Range > bestSight))
					{
						rs = s;
						bestSight = s.Range;
					}
				}

				// Default to 2 cells if there are no active traits
				var sightRange = rs != null ? bestSight : WDist.FromCells(2);

				attackStatus |= AttackStatus.NeedsToMove;
				QueueChild(attack.MoveWithinRange(self, move, target, WDist.Zero, sightRange, target.CenterPosition, Color.Red));
				return AttackStatus.NeedsToMove;
			}

			// Drop the target once none of the weapons are effective against it
			List<Armament> fallbackArmaments = null;
			var cachedArmaments = attack.CachedArmaments;
			Player targetOwner = null;
			var hasValidArmament = false;
			var hasActiveArmament = false;
			var activeMinRange = WDist.Zero;
			var activeMaxRange = WDist.MaxValue;
			var fallbackMinRange = WDist.Zero;
			var fallbackMaxRange = WDist.Zero;

			if (cachedArmaments != null)
			{
				if (forceAttack || (target.Type != TargetType.Terrain && target.Type != TargetType.Invalid && !target.RequiresForceFire))
				{
					if (target.Type == TargetType.FrozenActor)
						targetOwner = target.FrozenActor.Owner;
					else if (target.Type == TargetType.Actor)
						targetOwner = target.Actor.Owner;

					for (var i = 0; i < cachedArmaments.Length; i++)
					{
						var a = cachedArmaments[i];
						if (!attack.CanArmamentTarget(a, target, forceAttack, targetOwner))
							continue;

						hasValidArmament = true;
						var aMin = a.Weapon.MinRange;
						var aMax = a.MaxRange();
						if (aMin > fallbackMinRange)
							fallbackMinRange = aMin;
						if (aMax > fallbackMaxRange)
							fallbackMaxRange = aMax;

						if (!a.IsTraitPaused)
						{
							if (!hasActiveArmament || aMin > activeMinRange)
								activeMinRange = aMin;
							if (!hasActiveArmament || aMax < activeMaxRange)
								activeMaxRange = aMax;
							hasActiveArmament = true;
						}
					}
				}
			}
			else
			{
				fallbackArmaments = attack.ChooseArmamentsForTarget(target, forceAttack).ToList();
				for (var i = 0; i < fallbackArmaments.Count; i++)
				{
					var a = fallbackArmaments[i];
					hasValidArmament = true;
					var aMin = a.Weapon.MinRange;
					var aMax = a.MaxRange();
					if (aMin > fallbackMinRange)
						fallbackMinRange = aMin;
					if (aMax > fallbackMaxRange)
						fallbackMaxRange = aMax;

					if (!a.IsTraitPaused)
					{
						if (!hasActiveArmament || aMin > activeMinRange)
							activeMinRange = aMin;
						if (!hasActiveArmament || aMax < activeMaxRange)
							activeMaxRange = aMax;
						hasActiveArmament = true;
					}
				}
			}

			if (!hasValidArmament)
				return AttackStatus.UnableToAttack;

			// Update ranges. Exclude paused armaments except when ALL weapons are paused
			// (e.g. out of ammo), in which case use the paused, valid weapon with highest range.
			if (hasActiveArmament)
			{
				minRange = activeMinRange;
				maxRange = activeMaxRange;
			}
			else
			{
				minRange = fallbackMinRange;
				maxRange = fallbackMaxRange;
			}

			var pos = self.CenterPosition;
			if (!target.IsInRange(pos, maxRange)
				|| (minRange.Length != 0 && target.IsInRange(pos, minRange))
				|| (mobile != null && !mobile.CanInteractWithGroundLayer(self)))
			{
				// Try to move within range, drop the target otherwise
				if (move == null)
					return AttackStatus.UnableToAttack;

				if (attack.Info.UseClassicAttackApproach)
				{
					if (lastClassicApproach != null)
					{
						var noCell = lastClassicApproach.ClassicApproachNoCell;
						var pathFailed = lastClassicApproach.ClassicPathFailed;
						var stoppedShort = lastClassicApproach.ClassicDestination.HasValue && self.Location != lastClassicApproach.ClassicDestination.Value;
						lastClassicApproach = null;

						if (noCell || pathFailed)
							return AttackStatus.UnableToAttack;

						if (stoppedShort && self.Location == lastClassicApproachStartCell)
						{
							if (++classicBlockedAttempts >= 10)
								return AttackStatus.UnableToAttack;
						}
						else
							classicBlockedAttempts = 0;

						var waitFrames = 14 + self.World.SharedRandom.Next(3);
						classicApproachWaitTicks = move is Mobile { UsesRa2GroundMovement: true }
							? waitFrames
							: Ra2PathTiming.ToTicks(waitFrames, self.World.Timestep);
					}

					if (classicApproachWaitTicks > 0)
					{
						classicApproachWaitTicks--;
						attackStatus |= AttackStatus.NeedsToMove;
						return AttackStatus.NeedsToMove;
					}
				}
				else
				{
					if (lastClassicApproach != null)
					{
						var noPath = lastClassicApproach.PathNotFound;
						lastClassicApproach = null;
						if (noPath)
						{
							// Avoid full-map A* thrashing every tick when attacking targets unreachable by this locomotor
							// (e.g. naval bombardment ships ordered against inland targets beyond weapon range).
							if (++unreachablePathAttempts >= 3)
								return AttackStatus.UnableToAttack;

							unreachableBackoffTicks = 25;
						}
						else
							unreachablePathAttempts = 0;
					}

					if (unreachableBackoffTicks > 0)
					{
						unreachableBackoffTicks--;
						attackStatus |= AttackStatus.NeedsToMove;
						return AttackStatus.NeedsToMove;
					}
				}

				attackStatus |= AttackStatus.NeedsToMove;
				lastClassicApproachStartCell = self.Location;
				var checkTarget = useLastVisibleTarget ? lastVisibleTarget : target;
				var moveActivity = attack.MoveWithinRange(self, move, target, minRange, maxRange, checkTarget.CenterPosition, Color.Red);
				lastClassicApproach = moveActivity as MoveWithinRange;
				QueueChild(moveActivity);
				return AttackStatus.NeedsToMove;
			}

			lastClassicApproach = null;
			classicBlockedAttempts = 0;
			classicApproachWaitTicks = 0;
			unreachablePathAttempts = 0;
			unreachableBackoffTicks = 0;

			if (!attack.TargetInFiringArc(self, target, attack.Info.FacingTolerance))
			{
				// Mirror Turn activity checks.
				if (mobile == null || (!mobile.IsTraitDisabled && !mobile.IsTraitPaused))
				{
					// Don't queue a Turn activity: Executing a child takes an additional tick during which the target may have moved again.
					facing.Facing = Util.TickFacing(facing.Facing, (attack.GetTargetPosition(pos, target) - pos).Yaw, facing.TurnSpeed);

					// Check again if we turned enough and directly continue attacking if we did.
					if (!attack.TargetInFiringArc(self, target, attack.Info.FacingTolerance))
					{
						attackStatus |= AttackStatus.NeedsToTurn;
						return AttackStatus.NeedsToTurn;
					}
				}
				else
				{
					attackStatus |= AttackStatus.NeedsToTurn;
					return AttackStatus.NeedsToTurn;
				}
			}

			attackStatus |= AttackStatus.Attacking;
			if (cachedArmaments != null && GetType() == typeof(Attack))
			{
				if (!attack.IsTraitPaused)
				{
					for (var i = 0; i < cachedArmaments.Length; i++)
					{
						var a = cachedArmaments[i];
						if (!attack.CanArmamentTarget(a, target, forceAttack, targetOwner))
							continue;

						if (a.CheckFire(self, facing, target) != null && attack.Info.SingleShot)
						{
							firedSingleShot = true;
							break;
						}
					}
				}
			}
			else
				DoAttack(self, attack, fallbackArmaments ?? attack.ChooseArmamentsForTarget(target, forceAttack));

			return AttackStatus.Attacking;
		}

		protected virtual void DoAttack(Actor self, AttackFrontal attack, IEnumerable<Armament> armaments)
		{
			if (attack.IsTraitPaused)
				return;

			foreach (var a in armaments)
				if (a.CheckFire(self, facing, target) != null && attack.Info.SingleShot)
				{
					firedSingleShot = true;
					break;
				}
		}

		void IActivityNotifyStanceChanged.StanceChanged(Actor self, AutoTarget autoTarget, UnitStance oldStance, UnitStance newStance)
		{
			// Cancel non-forced targets when switching to a more restrictive stance if they are no longer valid for auto-targeting
			if (newStance > oldStance || forceAttack)
				return;

			// If lastVisibleTarget is invalid we could never view the target in the first place, so we just drop it here too
			if (!lastVisibleTarget.IsValidFor(self) || !autoTarget.HasValidTargetPriority(self, lastVisibleOwner, lastVisibleTargetTypes))
				target = Target.Invalid;
		}

		public override IEnumerable<Target> GetTargets(Actor self)
		{
			if (CurrentTarget.IsValidFor(self))
				yield return CurrentTarget;
		}

		public override bool TargetsActor(Actor self, Actor target)
		{
			var current = CurrentTarget;
			return current.Type == TargetType.Actor && current.Actor == target && current.IsValidFor(self);
		}

		public override IEnumerable<TargetLineNode> TargetLineNodes(Actor self)
		{
			if (targetLineColor != null)
				yield return new TargetLineNode(CurrentTarget, targetLineColor.Value);
		}
	}
}
