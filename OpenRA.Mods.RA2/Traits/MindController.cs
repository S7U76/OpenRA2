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
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("This actor can mind control other actors.")]
	public class MindControllerInfo : PausableConditionalTraitInfo, Requires<ArmamentInfo>, Requires<HealthInfo>
	{
		[Desc("Name of the armaments that grant this condition.")]
		public readonly HashSet<string> ArmamentNames = new() { "primary" };

		[Desc("Up to how many units can this unit control?",
			"Use 0 or negative numbers for infinite.")]
		public readonly int Capacity = 1;

		[Desc("If the capacity is reached, discard the oldest mind controlled unit and control the new one",
			"If false, controlling new units is forbidden after capacity is reached.")]
		public readonly bool DiscardOldest = true;

		[Desc("Condition to grant to self when controlling actors. Can stack up by the number of enslaved actors. You can use this to forbid firing of the dummy MC weapon.")]
		[GrantedConditionReference]
		[FieldLoader.Require]
		public readonly string ControllingCondition = null;

		[Desc("The sound played when the unit is mindcontrolled.")]
		public readonly string[] Sounds = Array.Empty<string>();

		[Desc("YR Mastermind overload thresholds (e.g. 3, 6, 10, 50). Empty disables overload damage.")]
		public readonly int[] OverloadCounts = Array.Empty<int>();

		[Desc("Damage dealt to self per overload tick at each threshold tier (e.g. 0, 50, 100, 500).")]
		public readonly int[] OverloadDamages = Array.Empty<int>();

		[Desc("Tick intervals between overload damage pulses at each tier (e.g. 30, 60, 60, 60).")]
		public readonly int[] OverloadFrames = Array.Empty<int>();

		[Desc("Phobos MindControlRangeLimit: maximum distance before a mind-controlled slave breaks free. Zero disables range limit.")]
		public readonly WDist MindControlRangeLimit = WDist.Zero;

		public override object Create(ActorInitializer init) { return new MindController(this); }
	}

	public class MindController : PausableConditionalTrait<MindControllerInfo>, INotifyAttack, INotifyKilled, INotifyActorDisposing, ITick, ISync
	{
		readonly List<Actor> slaves = new();

		readonly Stack<int> controllingTokens = new();

		[Sync]
		int overloadTicks;

		public IEnumerable<Actor> Slaves => slaves;

		public MindController(MindControllerInfo info)
			: base(info) { }

		void StackControllingCondition(Actor self, string condition)
		{
			if (string.IsNullOrEmpty(condition))
				return;

			controllingTokens.Push(self.GrantCondition(condition));
		}

		void UnstackControllingCondition(Actor self, string condition)
		{
			if (string.IsNullOrEmpty(condition) || controllingTokens.Count == 0)
				return;

			self.RevokeCondition(controllingTokens.Pop());
		}

		public void UnlinkSlave(Actor self, Actor slave)
		{
			if (slaves.Contains(slave))
			{
				slaves.Remove(slave);
				UnstackControllingCondition(self, Info.ControllingCondition);
			}
		}

		void INotifyAttack.PreparingAttack(Actor self, in Target target, Armament a, Barrel barrel) { }

		void INotifyAttack.Attacking(Actor self, in Target target, Armament a, Barrel barrel)
		{
			if (IsTraitDisabled || IsTraitPaused)
				return;

			if (!Info.ArmamentNames.Contains(a.Info.Name))
				return;

			if (target.Actor == null || !target.IsValidFor(self))
				return;

			if (self.Owner.RelationshipWith(target.Actor.Owner) == PlayerRelationship.Ally)
				return;

			var mindControllable = target.Actor.TraitOrDefault<MindControllable>();

			if (mindControllable == null)
			{
				throw new InvalidOperationException(
					$"`{self.Info.Name}` tried to mindcontrol `{target.Actor.Info.Name}`, but the latter does not have the necessary trait!");
			}

			if (mindControllable.IsTraitDisabled || mindControllable.IsTraitPaused || mindControllable.IsPermanent)
				return;

			var newSize = mindControllable.Size;
			if (Info.Capacity > 0 && newSize > Info.Capacity)
				return;

			static int GetSlaveSize(Actor slave)
			{
				var mc = slave.TraitOrDefault<MindControllable>();
				return mc != null ? mc.Size : 1;
			}

			int TotalUsedSize()
			{
				var sum = 0;
				for (var i = 0; i < slaves.Count; i++)
					sum += GetSlaveSize(slaves[i]);

				return sum;
			}

			if (Info.Capacity > 0 && !Info.DiscardOldest && TotalUsedSize() + newSize > Info.Capacity)
				return;

			slaves.Add(target.Actor);
			StackControllingCondition(self, Info.ControllingCondition);
			mindControllable.LinkMaster(target.Actor, self);

			if (Info.Sounds.Length != 0)
				Game.Sound.Play(SoundType.World, Info.Sounds.Random(self.World.SharedRandom), self.CenterPosition);

			if (Info.Capacity > 0 && Info.DiscardOldest)
			{
				var evictCount = CountOldestToEvict(slaves, Info.Capacity, GetSlaveSize);
				for (var i = 0; i < evictCount && slaves.Count > 1; i++)
				{
					var oldest = slaves[0];
					UnlinkSlave(self, oldest);
					oldest.TraitOrDefault<MindControllable>()?.RevokeMindControl(oldest);
				}
			}
		}

		public static int CountOldestToEvict<T>(IReadOnlyList<T> currentSlaves, int capacity, Func<T, int> getSize)
		{
			if (capacity <= 0 || currentSlaves.Count <= 1)
				return 0;

			var totalSize = 0;
			for (var i = 0; i < currentSlaves.Count; i++)
				totalSize += Math.Max(1, getSize(currentSlaves[i]));

			var evictCount = 0;
			while (evictCount < currentSlaves.Count - 1 && totalSize > capacity)
			{
				totalSize -= Math.Max(1, getSize(currentSlaves[evictCount]));
				evictCount++;
			}

			return evictCount;
		}

		void ReleaseSlaves(Actor self)
		{
			var toRelease = slaves.ToArray();
			slaves.Clear();
			while (controllingTokens.Count != 0)
				UnstackControllingCondition(self, Info.ControllingCondition);

			foreach (var s in toRelease)
			{
				if (s.IsDead || s.Disposed)
					continue;

				s.TraitOrDefault<MindControllable>()?.RevokeMindControl(s);
			}
		}

		void ITick.Tick(Actor self)
		{
			if (self.IsDead)
			{
				overloadTicks = 0;
				return;
			}

			if (Info.MindControlRangeLimit.Length > 0 && slaves.Count > 0)
			{
				var limitSq = Info.MindControlRangeLimit.LengthSquared;
				for (var i = slaves.Count - 1; i >= 0; i--)
				{
					var slave = slaves[i];
					if (slave.IsDead || !slave.IsInWorld)
						continue;

					if ((slave.CenterPosition - self.CenterPosition).HorizontalLengthSquared > limitSq)
						slave.TraitOrDefault<MindControllable>()?.RevokeMindControl(slave);
				}
			}

			if (Info.OverloadCounts.Length == 0 || Info.OverloadDamages.Length == 0 || Info.OverloadFrames.Length == 0)
			{
				overloadTicks = 0;
				return;
			}

			var count = slaves.Count;
			var tier = -1;
			for (var i = 0; i < Info.OverloadCounts.Length; i++)
			{
				if (count <= Info.OverloadCounts[i])
				{
					tier = i;
					break;
				}
			}

			if (tier < 0)
				tier = Info.OverloadCounts.Length - 1;

			var dmg = tier < Info.OverloadDamages.Length ? Info.OverloadDamages[tier] : Info.OverloadDamages[^1];
			var interval = tier < Info.OverloadFrames.Length ? Info.OverloadFrames[tier] : Info.OverloadFrames[^1];

			if (dmg <= 0 || interval <= 0)
			{
				overloadTicks = 0;
				return;
			}

			if (++overloadTicks >= interval)
			{
				overloadTicks = 0;
				self.InflictDamage(self, new Damage(dmg));
			}
		}

		void INotifyKilled.Killed(Actor self, AttackInfo e)
		{
			ReleaseSlaves(self);
		}

		void INotifyActorDisposing.Disposing(Actor self)
		{
			ReleaseSlaves(self);
		}

		protected override void TraitDisabled(Actor self)
		{
			ReleaseSlaves(self);
		}
	}
}
