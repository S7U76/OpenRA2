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
using OpenRA.GameRules;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Cnc.Traits;
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Original prism tower charge, nearest-tower support and supported damage.")]
	public sealed class AttackPrismInfo : AttackBaseInfo
	{
		public readonly int InitialChargeDelay = 28;
		public readonly int ReloadDelay = 60;
		public readonly int SupportMax = 8;
		public readonly int SupportModifier = 150;
		public readonly int SupportDelay = 60;
		public readonly int SupportHeight = 420;
		public readonly string ChargeAudio = "bpripow.wav";
		[WeaponReference]
		public readonly string SupportWeapon = "PrismSupport";
		public WeaponInfo SupportWeaponInfo { get; private set; }

		public override void RulesetLoaded(Ruleset rules, ActorInfo ai)
		{
			base.RulesetLoaded(rules, ai);
			if (!rules.Weapons.TryGetValue(SupportWeapon.ToLowerInvariant(), out var support))
				throw new YamlException("Missing prism support weapon: " + SupportWeapon);
			SupportWeaponInfo = support;
		}

		public override object Create(ActorInitializer init) => new AttackPrism(init.Self, this);
	}

	public sealed class AttackPrism : AttackBase
	{
		readonly AttackPrismInfo prism;
		[Sync] int supportCount, cooldown, supportCharge = -1;
		[Sync] WPos supportTarget;
		[Sync] bool charging;

		public int SupportCount => supportCount;
		public int DamageModifier => 100 + supportCount * prism.SupportModifier;
		bool Available => !IsTraitDisabled && !IsTraitPaused && !charging && supportCount == 0 && supportCharge < 0
			&& cooldown <= 0 && Armaments.All(a => a.FireDelay <= 0);

		public AttackPrism(Actor self, AttackPrismInfo info) : base(self, info) { prism = info; }

		protected override void Tick(Actor self)
		{
			base.Tick(self);
			if (cooldown > 0)
				cooldown--;
			if (IsTraitDisabled || IsTraitPaused)
			{
				supportCharge = -1;
				return;
			}

			if (supportCharge >= 0 && --supportCharge <= 0)
			{
				var arm = Armaments.First();
				var source = self.CenterPosition + arm.MuzzleOffset(self, arm.Barrels[0]);
				var target = supportTarget;
				var facing = (target - source).Yaw;
				var args = new ProjectileArgs
				{
					Weapon = prism.SupportWeaponInfo, SourceActor = self,
					Source = source, CurrentSource = () => source,
					PassiveTarget = target, GuidedTarget = Target.FromPos(target),
					Facing = facing, CurrentMuzzleFacing = () => facing,
					DamageModifiers = Array.Empty<int>(), InaccuracyModifiers = Array.Empty<int>(), RangeModifiers = Array.Empty<int>()
				};
				self.World.AddFrameEndTask(w => w.Add(prism.SupportWeaponInfo.Projectile.Create(args)));
				supportCharge = -1;
				cooldown = prism.SupportDelay;
			}
		}

		void BeginCharge(Actor self, Target target)
		{
			foreach (var notify in self.TraitsImplementing<INotifyTeslaCharging>())
				notify.Charging(self, target);
			Game.Sound.Play(SoundType.World, prism.ChargeAudio, self.CenterPosition);
		}

		bool RecruitSupport(Actor self)
		{
			if (supportCount >= prism.SupportMax)
				return false;
			var origin = Rocketeer.FromWorld(self.CenterPosition);
			var range = prism.SupportWeaponInfo.Range.Length / 4;
			// BuildingClass: nearest eligible tower owned by the same house; creation order breaks ties.
			var helper = self.World.ActorsWithTrait<AttackPrism>()
				.Where(a => a.Actor != self && a.Actor.Owner == self.Owner && a.Actor.IsInWorld && !a.Actor.IsDead && a.Trait.Available)
				.Select(a =>
				{
					var position = Rocketeer.FromWorld(a.Actor.CenterPosition);
					long dx = position.X - origin.X, dy = position.Y - origin.Y, dz = position.Z - origin.Z;
					return (a.Actor, a.Trait, Distance: dx * dx + dy * dy + dz * dz);
				})
				.Where(a => a.Distance <= (long)range * range).OrderBy(a => a.Distance).ThenBy(a => a.Actor.ActorID).FirstOrDefault();
			if (helper.Actor == null)
				return false;

			supportCount++;
			helper.Trait.supportTarget = self.CenterPosition + new WVec(0, 0,
				Ra2PrismMath.ProjectedHeight(prism.SupportHeight) * self.World.Map.Grid.TileScale / self.World.Map.Grid.TileSize.Height);
			helper.Trait.supportCharge = prism.InitialChargeDelay;
			helper.Trait.BeginCharge(helper.Actor, Target.FromActor(self));
			return true;
		}

		protected override bool CanAttack(Actor self, in Target target) => IsReachableTarget(target, true) && base.CanAttack(self, target);

		public override Activity GetAttackActivity(Actor self, AttackSource source, in Target target, bool allowMove,
			bool forceAttack, OpenRA.Primitives.Color? targetLineColor = null) => new PrismAttack(this, target, forceAttack, targetLineColor);

		sealed class PrismAttack : Activity, IActivityNotifyStanceChanged
		{
			readonly AttackPrism attack;
			readonly Target target;
			readonly bool forceAttack;
			readonly OpenRA.Primitives.Color? targetLineColor;
			int charge;

			public PrismAttack(AttackPrism attack, Target target, bool forceAttack, OpenRA.Primitives.Color? targetLineColor)
			{
				this.attack = attack;
				this.target = target;
				this.forceAttack = forceAttack;
				this.targetLineColor = targetLineColor;
			}

			public override bool Tick(Actor self)
			{
				if (IsCanceling || !self.IsInWorld || attack.IsTraitDisabled || attack.IsTraitPaused
					|| !target.IsValidFor(self) || !attack.IsReachableTarget(target, true))
				{
					attack.charging = false;
					attack.supportCount = 0;
					return true;
				}
				if (attack.cooldown > 0 || attack.supportCharge >= 0 || !attack.CanAttack(self, target))
					return false;
				if (!attack.charging)
				{
					// Original mission returns after recruiting each helper, before the leader starts its own charge.
					if (attack.RecruitSupport(self))
						return false;
					attack.charging = true;
					charge = attack.prism.InitialChargeDelay;
					attack.BeginCharge(self, target);
					return false;
				}
				if (--charge > 0)
					return false;
				attack.DoAttack(self, target);
				attack.cooldown = attack.prism.ReloadDelay;
				attack.supportCount = 0;
				attack.charging = false;
				return false;
			}

			void IActivityNotifyStanceChanged.StanceChanged(Actor self, AutoTarget autoTarget, UnitStance oldStance, UnitStance newStance)
			{
				if (newStance > oldStance || forceAttack)
					return;
				if (target.Type == TargetType.Actor && !autoTarget.HasValidTargetPriority(self, target.Actor.Owner, target.Actor.GetEnabledTargetTypes()))
					Cancel(self, true);
				else if (target.Type == TargetType.FrozenActor && !autoTarget.HasValidTargetPriority(self, target.FrozenActor.Owner, target.FrozenActor.TargetTypes))
					Cancel(self, true);
			}

			public override IEnumerable<TargetLineNode> TargetLineNodes(Actor self)
			{
				if (targetLineColor != null)
					yield return new TargetLineNode(target, targetLineColor.Value);
			}
		}
	}
}
