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
	[Desc("Yuri's Revenge Gattling spin-up mechanic: ramps fire rate and stage conditions while firing, then winds down when idle.")]
	public class YrGattlingInfo : PausableConditionalTraitInfo
	{
		[Desc("Armament names that spin up the Gattling barrel when firing.")]
		public readonly HashSet<string> ArmamentNames = new() { "primary", "secondary" };

		[Desc("Charge thresholds (in ticks) for entering each Gattling stage.")]
		public readonly int[] StageThresholds = { 0, 120, 240 };

		[Desc("Reload percentage per stage (100 = base ROF, lower = faster firing).")]
		public readonly int[] StageReloadModifiers = { 100, 65, 40 };

		[Desc("Optional conditions granted per active stage (index matches stage).")]
		[GrantedConditionReference]
		public readonly string[] StageConditions = Array.Empty<string>();

		[Desc("Maximum charge value.")]
		public readonly int MaxCharge = 360;

		[Desc("Charge gained per tick while firing.")]
		public readonly int RateUp = 1;

		[Desc("Charge lost per tick while not firing.")]
		public readonly int RateDown = 1;

		[Desc("Ticks after the last shot before spin-down begins.")]
		public readonly int SpinUpGraceTicks = 20;

		public override void RulesetLoaded(Ruleset rules, ActorInfo ai)
		{
			base.RulesetLoaded(rules, ai);

			if (StageThresholds.Length == 0)
				throw new YamlException("YrGattling.StageThresholds must contain at least one entry.");

			if (StageReloadModifiers.Length != StageThresholds.Length)
				throw new YamlException("YrGattling.StageReloadModifiers must match StageThresholds length.");

			if (StageConditions.Length > 0 && StageConditions.Length != StageThresholds.Length)
				throw new YamlException("YrGattling.StageConditions must be empty or match StageThresholds length.");
		}

		public override object Create(ActorInitializer init) => new YrGattling(this);
	}

	public class YrGattling : PausableConditionalTrait<YrGattlingInfo>, INotifyAttack, ITick, IReloadModifier, ISync
	{
		[Sync]
		int charge;

		[Sync]
		int stage;

		[Sync]
		int lastFireTick = int.MinValue;

		int stageConditionToken = Actor.InvalidConditionToken;

		public int Charge => charge;
		public int Stage => stage;
		public bool IsSpinning => !IsTraitDisabled && !IsTraitPaused && charge > 0;

		public YrGattling(YrGattlingInfo info)
			: base(info) { }

		public static int StepCharge(int current, bool firing, int rateUp, int rateDown, int maxCharge)
		{
			var next = firing ? current + Math.Max(0, rateUp) : current - Math.Max(0, rateDown);
			return Math.Clamp(next, 0, Math.Max(0, maxCharge));
		}

		public static int ComputeStage(int currentCharge, int[] thresholds)
		{
			var active = 0;
			for (var i = 1; i < thresholds.Length; i++)
			{
				if (currentCharge >= thresholds[i])
					active = i;
			}

			return active;
		}

		protected override void Created(Actor self)
		{
			base.Created(self);
			UpdateStageCondition(self, 0);
		}

		void INotifyAttack.PreparingAttack(Actor self, in Target target, Armament a, Barrel barrel) { }

		void INotifyAttack.Attacking(Actor self, in Target target, Armament a, Barrel barrel)
		{
			if (IsTraitDisabled || IsTraitPaused)
				return;

			if (!Info.ArmamentNames.Contains(a.Info.Name))
				return;

			lastFireTick = self.World.WorldTick;
		}

		void ITick.Tick(Actor self)
		{
			if (IsTraitDisabled || IsTraitPaused)
				return;

			var firing = lastFireTick != int.MinValue && self.World.WorldTick - lastFireTick <= Info.SpinUpGraceTicks;
			charge = StepCharge(charge, firing, Info.RateUp, Info.RateDown, Info.MaxCharge);

			var nextStage = ComputeStage(charge, Info.StageThresholds);
			if (nextStage != stage)
			{
				stage = nextStage;
				UpdateStageCondition(self, stage);
			}
		}

		void UpdateStageCondition(Actor self, int activeStage)
		{
			if (stageConditionToken != Actor.InvalidConditionToken)
				stageConditionToken = self.RevokeCondition(stageConditionToken);

			if (activeStage >= 0 && activeStage < Info.StageConditions.Length && !string.IsNullOrEmpty(Info.StageConditions[activeStage]))
				stageConditionToken = self.GrantCondition(Info.StageConditions[activeStage]);
		}

		int IReloadModifier.GetReloadModifier()
		{
			if (IsTraitDisabled)
				return 100;

			return Info.StageReloadModifiers[Math.Clamp(stage, 0, Info.StageReloadModifiers.Length - 1)];
		}

		protected override void TraitDisabled(Actor self)
		{
			charge = 0;
			stage = 0;
			lastFireTick = int.MinValue;
			if (stageConditionToken != Actor.InvalidConditionToken)
				stageConditionToken = self.RevokeCondition(stageConditionToken);
		}
	}
}
