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
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Handles RA2/YR temporal erasure (Chrono Legionnaire): freezes target without dealing HP damage, disables building operations, unfreezes immediately when attackers detach, and erases target silently when warp completes.")]
	public class Ra2TemporalTargetInfo : TraitInfo
	{
		[GrantedConditionReference]
		[Desc("Condition granted while target is being warped out (visual opacity and movement freeze).")]
		public readonly string Condition = "chronodisable";

		[GrantedConditionReference]
		[Desc("Condition granted while target is temporally frozen to pause weapons, production, radar, and support powers.")]
		public readonly string FrozenCondition = PausableConditionalTraitInfo.TemporalFrozenCondition;

		[Desc("Sprite image for the periodic temporal sparkle effect.")]
		public readonly string SparkleImage = "explosion";

		[SequenceReference(nameof(SparkleImage), allowNullImage: true)]
		[Desc("Sequence for the periodic temporal sparkle effect.")]
		public readonly string SparkleSequence = "chronosk";

		[PaletteReference]
		public readonly string SparklePalette = "effect";

		[Desc("Ticks between sparkle effects while being warped out.")]
		public readonly int SparkleInterval = 25;

		[Desc("Multiplier applied to MaxHP to compute total warp countdown (RA2/YR uses MaxHP * 10).")]
		public readonly int WarpHealthMultiplier = 10;

		public override object Create(ActorInitializer init) { return new Ra2TemporalTarget(this); }
	}

	public class Ra2TemporalTarget : IActiveTick, IPowerModifier, IDamageModifier, INotifyKilled, INotifyActorDisposing
	{
		sealed class AttackerEntry
		{
			public int WarpPower;
			public int LastEngageTick;
		}

		readonly Ra2TemporalTargetInfo info;
		Dictionary<Actor, AttackerEntry> attackers;

		bool isWarping;
		bool erasing;
		int warpRemaining;
		int sparkleTicks;
		int conditionToken = Actor.InvalidConditionToken;
		int frozenToken = Actor.InvalidConditionToken;

		public bool IsWarpingOut => isWarping;

		public Ra2TemporalTarget(Ra2TemporalTargetInfo info)
		{
			this.info = info;
		}

		public void Engage(Actor self, Actor attacker, int warpPower)
		{
			if (self.IsDead || self.Disposed || !self.IsInWorld || attacker == null || attacker.IsDead || attacker.Disposed)
				return;

			if (self.IsConditionActive("invulnerability"))
				return;

			attackers ??= new Dictionary<Actor, AttackerEntry>(1);

			if (attackers.TryGetValue(attacker, out var entry))
			{
				entry.WarpPower = Math.Max(1, warpPower);
				entry.LastEngageTick = self.World.WorldTick;
			}
			else
			{
				attackers[attacker] = new AttackerEntry
				{
					WarpPower = Math.Max(1, warpPower),
					LastEngageTick = self.World.WorldTick
				};
			}

			if (!isWarping)
			{
				isWarping = true;
				var health = self.TraitOrDefault<IHealth>();
				warpRemaining = Math.Max(1, (health?.MaxHP ?? 100) * info.WarpHealthMultiplier);
				sparkleTicks = 0;

				if (!string.IsNullOrEmpty(info.Condition) && conditionToken == Actor.InvalidConditionToken)
					conditionToken = self.GrantCondition(info.Condition);

				if (!string.IsNullOrEmpty(info.FrozenCondition) && frozenToken == Actor.InvalidConditionToken)
					frozenToken = self.GrantCondition(info.FrozenCondition);

				self.CancelActivity();
				self.Owner.PlayerActor.TraitOrDefault<PowerManager>()?.UpdateActor(self);
				self.World.AddActiveTick(self, this);
			}
		}

		static bool IsStillTargeting(Actor attacker, Actor target, int lastEngageTick)
		{
			if (attacker.IsDead || attacker.Disposed || !attacker.IsInWorld)
				return false;

			if (attacker.IsConditionActive("chronodisable"))
				return false;

			// Allow a short grace window on the tick Engage was called before checking activity targets.
			if (attacker.World.WorldTick - lastEngageTick <= 2)
				return true;

			var activity = attacker.CurrentActivity;
			if (activity == null)
				return false;

			foreach (var act in activity.ActivitiesImplementing<OpenRA.Activities.Activity>())
			{
				if (act.IsCanceling)
					continue;

				foreach (var t in act.GetTargets(attacker))
				{
					if (t.Type == TargetType.Actor && t.Actor == target)
						return true;
				}
			}

			return false;
		}

		void IActiveTick.ActiveTick(Actor self)
		{
			if (!isWarping)
			{
				self.World.RemoveActiveTick(this);
				return;
			}

			if (self.IsDead || self.Disposed || !self.IsInWorld || self.IsConditionActive("invulnerability"))
			{
				LetGo(self);
				return;
			}

			List<Actor> toRemove = null;
			Actor lastAttacker = null;
			var totalWarpPower = 0;

			foreach (var kv in attackers)
			{
				if (!IsStillTargeting(kv.Key, self, kv.Value.LastEngageTick))
				{
					toRemove ??= new List<Actor>();
					toRemove.Add(kv.Key);
				}
				else
				{
					totalWarpPower += kv.Value.WarpPower;
					lastAttacker = kv.Key;
				}
			}

			if (toRemove != null)
			{
				foreach (var a in toRemove)
					attackers.Remove(a);
			}

			if (attackers.Count == 0 || totalWarpPower <= 0)
			{
				LetGo(self);
				return;
			}

			if (sparkleTicks-- <= 0)
			{
				sparkleTicks = info.SparkleInterval;
				if (!string.IsNullOrEmpty(info.SparkleImage) && !string.IsNullOrEmpty(info.SparkleSequence)
					&& self.World.Map.Sequences.HasSequence(info.SparkleImage, info.SparkleSequence))
				{
					var pos = self.CenterPosition;
					self.World.AddFrameEndTask(w => w.Add(new SpriteEffect(pos, w, info.SparkleImage, info.SparkleSequence, info.SparklePalette)));
				}
			}

			var stepScale = Math.Max(1, (self.World.Timestep + 8) / 16);
			warpRemaining -= totalWarpPower * stepScale;
			if (warpRemaining <= 0)
			{
				erasing = true;
				LetGo(self);
				self.Kill(lastAttacker ?? self, new BitSet<DamageType>("TemporalErase"));
			}
		}

		void LetGo(Actor self)
		{
			attackers?.Clear();
			isWarping = false;
			warpRemaining = 0;
			self.World.RemoveActiveTick(this);

			if (conditionToken != Actor.InvalidConditionToken)
				conditionToken = self.RevokeCondition(conditionToken);

			if (frozenToken != Actor.InvalidConditionToken)
				frozenToken = self.RevokeCondition(frozenToken);

			if (!self.Disposed)
				self.Owner.PlayerActor.TraitOrDefault<PowerManager>()?.UpdateActor(self);
		}

		int IPowerModifier.GetPowerModifier()
		{
			return isWarping ? 0 : 100;
		}

		int IDamageModifier.GetDamageModifier(Actor attacker, Damage damage)
		{
			return isWarping && !erasing ? 0 : 100;
		}

		void INotifyKilled.Killed(Actor self, AttackInfo e)
		{
			if (isWarping)
				LetGo(self);
		}

		void INotifyActorDisposing.Disposing(Actor self)
		{
			attackers?.Clear();
			if (isWarping)
			{
				isWarping = false;
				self?.World?.RemoveActiveTick(this);
			}
		}
	}
}
