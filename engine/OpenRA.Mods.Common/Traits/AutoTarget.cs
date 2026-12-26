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
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Common.Traits
{
	public enum UnitStance { HoldFire, ReturnFire, Defend, AttackAnything }

	[RequireExplicitImplementation]
	public interface IActivityNotifyStanceChanged : IActivityInterface
	{
		void StanceChanged(Actor self, AutoTarget autoTarget, UnitStance oldStance, UnitStance newStance);
	}

	[RequireExplicitImplementation]
	public interface INotifyStanceChanged
	{
		void StanceChanged(Actor self, AutoTarget autoTarget, UnitStance oldStance, UnitStance newStance);
	}

	public interface IAutoTargetProvider
	{
		bool TryScanForTarget(Actor self, AutoTarget autoTarget, bool allowMove, bool allowTurn, bool ignoreScanInterval, out Target target);
		bool TryHandleDamaged(Actor self, AutoTarget autoTarget, AttackInfo e);
		bool IsScanOnCooldown(Actor self) => false;
	}

	[Desc("The actor will automatically engage the enemy when it is in range.")]
	public class AutoTargetInfo : ConditionalTraitInfo, Requires<AttackBaseInfo>, IEditorActorOptions
	{
		[Desc("It will try to hunt down the enemy if it is set to AttackAnything.")]
		public readonly bool AllowMovement = true;

		[Desc("It will try to pivot to face the enemy if stance is not HoldFire.")]
		public readonly bool AllowTurning = true;

		[Desc("Scan for new targets when idle.")]
		public readonly bool ScanOnIdle = true;

		[Desc("Set to a value >1 to override weapons maximum range for this.")]
		public readonly int ScanRadius = -1;

		[Desc("Possible values are HoldFire, ReturnFire, Defend and AttackAnything.",
			"Used for computer-controlled players, both Lua-scripted and regular Skirmish AI alike.")]
		public readonly UnitStance InitialStanceAI = UnitStance.AttackAnything;

		[Desc("Possible values are HoldFire, ReturnFire, Defend and AttackAnything. Used for human players.")]
		public readonly UnitStance InitialStance = UnitStance.Defend;

		[GrantedConditionReference]
		[Desc("The condition to grant to self while in the HoldFire stance.")]
		public readonly string HoldFireCondition = null;

		[GrantedConditionReference]
		[Desc("The condition to grant to self while in the ReturnFire stance.")]
		public readonly string ReturnFireCondition = null;

		[GrantedConditionReference]
		[Desc("The condition to grant to self while in the Defend stance.")]
		public readonly string DefendCondition = null;

		[GrantedConditionReference]
		[Desc("The condition to grant to self while in the AttackAnything stance.")]
		public readonly string AttackAnythingCondition = null;

		[FieldLoader.Ignore]
		public readonly Dictionary<UnitStance, string> ConditionByStance = new();

		[Desc("Allow the player to change the unit stance.")]
		public readonly bool EnableStances = true;

		[Desc("Ticks to wait until next AutoTarget: attempt.")]
		public readonly int MinimumScanTimeInterval = 3;

		[Desc("Ticks to wait until next AutoTarget: attempt.")]
		public readonly int MaximumScanTimeInterval = 8;

		[Desc("Display order for the stance dropdown in the map editor")]
		public readonly int EditorStanceDisplayOrder = 1;

		public override object Create(ActorInitializer init) { return new AutoTarget(init, this); }

		public override void RulesetLoaded(Ruleset rules, ActorInfo info)
		{
			base.RulesetLoaded(rules, info);

			if (HoldFireCondition != null)
				ConditionByStance[UnitStance.HoldFire] = HoldFireCondition;

			if (ReturnFireCondition != null)
				ConditionByStance[UnitStance.ReturnFire] = ReturnFireCondition;

			if (DefendCondition != null)
				ConditionByStance[UnitStance.Defend] = DefendCondition;

			if (AttackAnythingCondition != null)
				ConditionByStance[UnitStance.AttackAnything] = AttackAnythingCondition;
		}

		IEnumerable<EditorActorOption> IEditorActorOptions.ActorOptions(ActorInfo ai, World world)
		{
			// Indexed by UnitStance
			var stances = new[] { "holdfire", "returnfire", "defend", "attackanything" };

			var labels = new Dictionary<string, string>()
			{
				{ "holdfire", "Hold Fire" },
				{ "returnfire", "Return Fire" },
				{ "defend", "Defend" },
				{ "attackanything", "Attack Anything" },
			};

			yield return new EditorActorDropdown("Stance", EditorStanceDisplayOrder, labels,
				actor =>
				{
					var init = actor.GetInitOrDefault<StanceInit>(this);
					var stance = init?.Value ?? InitialStance;
					return stances[(int)stance];
				},
				(actor, value) => actor.ReplaceInit(new StanceInit(this, (UnitStance)stances.IndexOf(value))));
		}
	}

	public class AutoTarget : ConditionalTrait<AutoTargetInfo>, INotifyIdle, INotifyDamage, IActiveTick, IResolveOrder, ISync, INotifyOwnerChanged
	{
		public readonly IEnumerable<AttackBase> ActiveAttackBases;
		readonly AttackBase[] allAttackBases;

		readonly bool allowMovement;

		public bool HasActiveAttackBase()
		{
			for (var i = 0; i < allAttackBases.Length; i++)
				if (!allAttackBases[i].IsTraitDisabled)
					return true;

			return false;
		}

		public AttackBase[] AllAttackBases => allAttackBases;

		[Sync]
		int nextScanTime = 0;

		public UnitStance Stance { get; private set; }
		public bool AllowMove => allowMovement && Stance > UnitStance.Defend;

		[Sync]
		public Actor Aggressor;

		// NOT SYNCED: do not refer to this anywhere other than UI code
		public UnitStance PredictedStance;
		IOverrideAutoTarget[] overrideAutoTarget;
		INotifyStanceChanged[] notifyStanceChanged;
		IAutoTargetProvider autoTargetProvider;
		AutoTargetPriority[] sortedTargetPriorities;
		int conditionToken = Actor.InvalidConditionToken;

		public void SetStance(Actor self, UnitStance value)
		{
			if (Stance == value)
				return;

			var oldStance = Stance;
			Stance = PredictedStance = value;
			ApplyStanceCondition(self);

			foreach (var nsc in notifyStanceChanged)
				nsc.StanceChanged(self, this, oldStance, Stance);

			if (self.CurrentActivity != null)
				foreach (var a in self.CurrentActivity.ActivitiesImplementing<IActivityNotifyStanceChanged>())
					a.StanceChanged(self, this, oldStance, Stance);
		}

		void ApplyStanceCondition(Actor self)
		{
			if (conditionToken != Actor.InvalidConditionToken)
				conditionToken = self.RevokeCondition(conditionToken);

			if (Info.ConditionByStance.TryGetValue(Stance, out var condition))
				conditionToken = self.GrantCondition(condition);
		}

		public AutoTarget(ActorInitializer init, AutoTargetInfo info)
			: base(info)
		{
			var self = init.Self;
			allAttackBases = self.TraitsImplementing<AttackBase>().ToArray();
			ActiveAttackBases = allAttackBases.Where(t => !t.IsTraitDisabled);

			Stance = init.GetValue<StanceInit, UnitStance>(self.Owner.IsBot || !self.Owner.Playable ? info.InitialStanceAI : info.InitialStance);

			PredictedStance = Stance;

			allowMovement = Info.AllowMovement && self.TraitOrDefault<IMove>() != null;
		}

		protected override void Created(Actor self)
		{
			// AutoTargetPriority and their Priorities are fixed - so we can safely cache them sorted.
			// IsTraitDisabled can change over time, and is checked directly during iteration.
			sortedTargetPriorities =
				self.TraitsImplementing<AutoTargetPriority>()
					.OrderByDescending(ati => ati.Info.Priority).ToArray();

			overrideAutoTarget = self.TraitsImplementing<IOverrideAutoTarget>().ToArray();
			notifyStanceChanged = self.TraitsImplementing<INotifyStanceChanged>().ToArray();
			autoTargetProvider = self.TraitOrDefault<IAutoTargetProvider>();
			ApplyStanceCondition(self);

			base.Created(self);
		}

		void INotifyOwnerChanged.OnOwnerChanged(Actor self, Player oldOwner, Player newOwner)
		{
			SetStance(self, self.Owner.IsBot || !self.Owner.Playable ? Info.InitialStanceAI : Info.InitialStance);
		}

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			if (order.OrderString == "SetUnitStance" && Info.EnableStances)
				SetStance(self, (UnitStance)order.ExtraData);
		}

		void INotifyDamage.Damaged(Actor self, AttackInfo e)
		{
			if (autoTargetProvider != null && autoTargetProvider.TryHandleDamaged(self, this, e))
				return;

			if (IsTraitDisabled || !self.IsIdle || Stance < UnitStance.ReturnFire)
				return;

			// Don't retaliate against healers
			if (e.Damage.Value < 0)
				return;

			var attacker = e.Attacker;
			if (attacker.Disposed)
				return;

			// Don't change targets when there is a target overriding auto-targeting
			foreach (var oat in overrideAutoTarget)
				if (oat.TryGetAutoTargetOverride(self, out _))
					return;

			if (!attacker.IsInWorld)
			{
				// If the aggressor is in a transport, then attack the transport instead
				var passenger = attacker.TraitOrDefault<Passenger>();
				if (passenger != null && passenger.Transport != null)
					attacker = passenger.Transport;
			}

			// Don't fire at an invisible enemy when we can't move to reveal it
			if (!AllowMove && !attacker.CanBeViewedByPlayer(self.Owner))
				return;

			// Not a lot we can do about things we can't hurt... although maybe we should automatically run away?
			var attackerAsTarget = Target.FromActor(attacker);
			var hasValidWeapons = false;
			for (var i = 0; i < allAttackBases.Length; i++)
			{
				var ab = allAttackBases[i];
				if (!ab.IsTraitDisabled && ab.HasAnyValidWeapons(attackerAsTarget))
				{
					hasValidWeapons = true;
					break;
				}
			}

			if (!hasValidWeapons)
				return;

			// Don't retaliate against own units force-firing on us. It's usually not what the player wanted.
			if (attacker.AppearsFriendlyTo(self))
				return;

			// Respect AutoAttack priorities.
			if (Stance > UnitStance.ReturnFire)
			{
				var autoTarget = ScanForTarget(self, AllowMove, true);

				if (autoTarget.Type != TargetType.Invalid)
					attacker = autoTarget.Actor;
			}

			Aggressor = attacker;

			Attack(Target.FromActor(Aggressor), AllowMove);
		}

		void INotifyIdle.TickIdle(Actor self)
		{
			if (IsTraitDisabled || !Info.ScanOnIdle || Stance < UnitStance.Defend)
				return;

			if (CanSkipScanIfNoOverride(self))
				return;

			var allowTurn = Info.AllowTurning && Stance > UnitStance.HoldFire;
			ScanAndAttack(self, AllowMove, allowTurn);
		}

		void IActiveTick.ActiveTick(Actor self)
		{
			if (IsTraitDisabled)
				return;

			if (nextScanTime > 0 && --nextScanTime == 0)
				self.World.RemoveActiveTick(this);
			else if (nextScanTime <= 0)
				self.World.RemoveActiveTick(this);
		}

		public bool CanSkipOpportunityScan(Actor self, IOverrideAutoTarget caller)
		{
			if (overrideAutoTarget.Length > 1 || (overrideAutoTarget.Length == 1 && !ReferenceEquals(overrideAutoTarget[0], caller)))
				return false;

			return autoTargetProvider != null ? autoTargetProvider.IsScanOnCooldown(self) : nextScanTime > 0;
		}

		public bool CanSkipScanIfNoOverride(Actor self)
		{
			if (autoTargetProvider != null ? !autoTargetProvider.IsScanOnCooldown(self) : nextScanTime <= 0)
				return false;

			for (var i = 0; i < overrideAutoTarget.Length; i++)
				if (overrideAutoTarget[i].TryGetAutoTargetOverride(self, out _))
					return false;

			return true;
		}

		public Target ScanForTarget(Actor self, bool allowMove, bool allowTurn, bool ignoreScanInterval = false)
		{
			if (autoTargetProvider != null && autoTargetProvider.TryScanForTarget(self, this, allowMove, allowTurn, ignoreScanInterval, out var provided))
				return provided;

			if ((ignoreScanInterval || nextScanTime <= 0) && HasActiveAttackBase())
			{
				foreach (var oat in overrideAutoTarget)
					if (oat.TryGetAutoTargetOverride(self, out var existingTarget))
						return existingTarget;

				if (!ignoreScanInterval)
				{
					nextScanTime = self.World.SharedRandom.Next(Info.MinimumScanTimeInterval, Info.MaximumScanTimeInterval);
					if (nextScanTime > 0)
						self.World.AddActiveTick(self, this);
				}

				for (var i = 0; i < allAttackBases.Length; i++)
				{
					var ab = allAttackBases[i];
					if (ab.IsTraitDisabled)
						continue;

					// If we can't attack right now, there's no need to try and find a target.
					var attackStances = ab.UnforcedAttackTargetStances();
					if (attackStances != PlayerRelationship.None)
					{
						var range = Info.ScanRadius > 0 ? WDist.FromCells(Info.ScanRadius) : ab.GetMaximumRange();
						return ChooseTarget(self, ab, attackStances, range, allowMove, allowTurn);
					}
				}
			}

			return Target.Invalid;
		}

		public void ScanAndAttack(Actor self, bool allowMove, bool allowTurn)
		{
			var target = ScanForTarget(self, allowMove, allowTurn);
			if (target.Type != TargetType.Invalid)
				Attack(target, allowMove);
		}

		void Attack(in Target target, bool allowMove)
		{
			for (var i = 0; i < allAttackBases.Length; i++)
			{
				var ab = allAttackBases[i];
				if (!ab.IsTraitDisabled)
					ab.AttackTarget(target, AttackSource.AutoTarget, false, allowMove);
			}
		}

		public bool HasValidTargetPriority(Actor self, Player owner, BitSet<TargetableType> targetTypes)
		{
			if (owner == null || Stance <= UnitStance.ReturnFire)
				return false;

			var relationship = self.Owner.RelationshipWith(owner);
			for (var i = 0; i < sortedTargetPriorities.Length; i++)
			{
				var tp = sortedTargetPriorities[i];
				if (tp.IsTraitDisabled)
					continue;

				var ati = tp.Info;

				// Incompatible relationship
				if (!ati.ValidRelationships.HasRelationship(relationship))
					continue;

				// Incompatible target types
				if (!ati.ValidTargets.Overlaps(targetTypes) || ati.InvalidTargets.Overlaps(targetTypes))
					continue;

				return true;
			}

			return false;
		}

		struct DisableAutoTargetVisitor : ITraitVisitor<IDisableEnemyAutoTarget>
		{
			public Actor Target;
			public Actor Attacker;
			public bool Disabled;

			public bool Visit(IDisableEnemyAutoTarget trait)
			{
				if (trait.DisableEnemyAutoTarget(Target, Attacker))
				{
					Disabled = true;
					return false;
				}

				return true;
			}
		}

		struct EnemyBoxTargetVisitor : ActorMap.IActorVisitor
		{
			public AutoTarget AutoTarget;
			public Actor Self;
			public AttackBase AttackBase;
			public Armament[] CachedArmaments;
			public WPos Origin;
			public long RangeSq;
			public bool AllowMove;
			public bool AllowTurn;
			public bool CheckDisableAutoTarget;
			public Target ChosenTarget;
			public int ChosenTargetPriority;
			public int ChosenTargetRange;

			public void Visit(Actor actor)
			{
				if ((actor.CenterPosition - Origin).HorizontalLengthSquared > RangeSq)
					return;

				if (!actor.AppearsHostileTo(Self))
					return;

				var targetTypes = actor.GetEnabledTargetTypes();
				if ((CheckDisableAutoTarget && PreventsAutoTarget(Self, actor)) || !actor.CanBeViewedByPlayer(Self.Owner))
					return;

				AutoTarget.ConsiderTarget(
					Self, AttackBase, CachedArmaments, Target.FromActor(actor), actor.Owner, targetTypes,
					AllowMove, AllowTurn, Origin, ref ChosenTarget, ref ChosenTargetPriority, ref ChosenTargetRange);
			}
		}

		void ConsiderTarget(
			Actor self, AttackBase ab, Armament[] cachedArmaments, in Target target, Player owner, BitSet<TargetableType> targetTypes,
			bool allowMove, bool allowTurn, WPos selfPos, ref Target chosenTarget, ref int chosenTargetPriority, ref int chosenTargetRange)
		{
			var relationship = self.Owner.RelationshipWith(owner);
			var bestPriority = int.MinValue;
			for (var i = 0; i < sortedTargetPriorities.Length; i++)
			{
				var tp = sortedTargetPriorities[i];
				if (tp.IsTraitDisabled)
					continue;

				var ati = tp.Info;
				if (ati.Priority < chosenTargetPriority || ati.Priority <= bestPriority)
					continue;

				if (!ati.ValidRelationships.HasRelationship(relationship))
					continue;

				if (!ati.ValidTargets.Overlaps(targetTypes) || ati.InvalidTargets.Overlaps(targetTypes))
					continue;

				bestPriority = ati.Priority;
				break;
			}

			if (bestPriority == int.MinValue)
				return;

			// Make sure that we can actually fire on the actor
			var hasArmament = false;
			if (cachedArmaments != null)
			{
				if (target.Type != TargetType.Terrain && target.Type != TargetType.Invalid && !target.RequiresForceFire)
				{
					for (var i = 0; i < cachedArmaments.Length; i++)
					{
						var arm = cachedArmaments[i];
						if (!ab.CanArmamentTarget(arm, target, false, owner))
							continue;

						if (!allowMove &&
							(!target.IsInRange(selfPos, arm.MaxRange()) ||
							(arm.Weapon.MinRange != WDist.Zero && target.IsInRange(selfPos, arm.Weapon.MinRange))))
							continue;

						hasArmament = true;
						break;
					}
				}
			}
			else
			{
				foreach (var arm in ab.ChooseArmamentsForTarget(target, false))
				{
					if (!allowMove &&
						(!target.IsInRange(selfPos, arm.MaxRange()) ||
						target.IsInRange(selfPos, arm.Weapon.MinRange)))
						continue;

					hasArmament = true;
					break;
				}
			}

			if (!hasArmament)
				return;

			if (!allowTurn && !ab.TargetInFiringArc(self, target, ab.Info.FacingTolerance))
				return;

			var targetRange = (target.CenterPosition - selfPos).Length;
			if (chosenTarget.Type == TargetType.Invalid || chosenTargetPriority < bestPriority
				|| (chosenTargetPriority == bestPriority && targetRange < chosenTargetRange))
			{
				chosenTarget = target;
				chosenTargetPriority = bestPriority;
				chosenTargetRange = targetRange;
			}
		}

		Target ChooseTarget(Actor self, AttackBase ab, PlayerRelationship attackStances, WDist scanRange, bool allowMove, bool allowTurn)
		{
			var chosenTarget = Target.Invalid;
			var chosenTargetPriority = int.MinValue;
			var chosenTargetRange = 0;

			var hasActivePriority = false;
			for (var i = 0; i < sortedTargetPriorities.Length; i++)
				if (!sortedTargetPriorities[i].IsTraitDisabled)
				{
					hasActivePriority = true;
					break;
				}

			if (!hasActivePriority)
				return chosenTarget;

			var cachedArmaments = ab.CachedArmaments;
			var origin = self.CenterPosition;
			var checkDisableAutoTarget = self.World.HasAnyTrait<IDisableEnemyAutoTarget>();

			if (attackStances == PlayerRelationship.Enemy && self.World.ActorMap is ActorMap am)
			{
				var enemyMask = am.EnemyOwnerMask(self.Owner);
				var vec = new WVec(scanRange, scanRange, WDist.Zero);
				var boxMin = origin - vec;
				var boxMax = origin + vec;
				if (am.HasAnyActorInBox(boxMin, boxMax, enemyMask))
				{
					var visitor = new EnemyBoxTargetVisitor
					{
						AutoTarget = this,
						Self = self,
						AttackBase = ab,
						CachedArmaments = cachedArmaments,
						Origin = origin,
						RangeSq = scanRange.LengthSquared,
						AllowMove = allowMove,
						AllowTurn = allowTurn,
						CheckDisableAutoTarget = checkDisableAutoTarget,
						ChosenTarget = chosenTarget,
						ChosenTargetPriority = chosenTargetPriority,
						ChosenTargetRange = chosenTargetRange
					};
					am.VisitActorsInBox(boxMin, boxMax, enemyMask, ref visitor);
					chosenTarget = visitor.ChosenTarget;
					chosenTargetPriority = visitor.ChosenTargetPriority;
					chosenTargetRange = visitor.ChosenTargetRange;
				}
			}
			else
			{
				foreach (var actor in self.World.FindActorsInCircle(origin, scanRange))
				{
					// PERF: Most units can only attack enemy units. Bail early before Target.FromActor and targeting checks.
					if (attackStances == PlayerRelationship.Enemy && !actor.AppearsHostileTo(self))
						continue;

					var targetTypes = actor.GetEnabledTargetTypes();
					if ((checkDisableAutoTarget && PreventsAutoTarget(self, actor)) || !actor.CanBeViewedByPlayer(self.Owner))
						continue;

					ConsiderTarget(
						self, ab, cachedArmaments, Target.FromActor(actor), actor.Owner, targetTypes,
						allowMove, allowTurn, origin, ref chosenTarget, ref chosenTargetPriority, ref chosenTargetRange);
				}
			}

			if ((allowMove || ab.Info.TargetFrozenActors) && self.Owner.FrozenActorLayer.HasFrozenActors)
			{
				foreach (var frozen in self.Owner.FrozenActorLayer.FrozenActorsInCircle(self.World, origin, scanRange))
				{
					if (attackStances == PlayerRelationship.Enemy && self.Owner.RelationshipWith(frozen.Owner) == PlayerRelationship.Ally)
						continue;

					if (self.Owner.IsBot && frozen.Actor == null)
						continue;

					ConsiderTarget(
						self, ab, cachedArmaments, Target.FromFrozenActor(frozen), frozen.Owner, frozen.TargetTypes,
						allowMove, allowTurn, origin, ref chosenTarget, ref chosenTargetPriority, ref chosenTargetRange);
				}
			}

			return chosenTarget;
		}

		static bool PreventsAutoTarget(Actor attacker, Actor target)
		{
			var visitor = new DisableAutoTargetVisitor { Target = target, Attacker = attacker };
			target.VisitTraits<IDisableEnemyAutoTarget, DisableAutoTargetVisitor>(ref visitor);
			return visitor.Disabled;
		}
	}

	public class StanceInit : ValueActorInit<UnitStance>, ISingleInstanceInit
	{
		public StanceInit(TraitInfo info, UnitStance value)
			: base(info, value) { }
	}
}
