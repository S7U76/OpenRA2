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
using OpenRA.GameRules;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Graphics;
using OpenRA.Mods.Common.Orders;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Allows a unit to be driven berserk by a Yuri Chaos Drone: loses player control and attacks the nearest living unit regardless of allegiance.")]
	public class YrBerserkableInfo : ConditionalTraitInfo
	{
		[GrantedConditionReference]
		[Desc("Condition granted while berserk (rejects player orders and boosts attack frenzy).")]
		public readonly string Condition = "berserk";

		[Desc("Radius within which a berserk unit scans for its nearest target.")]
		public readonly WDist SearchRange = WDist.FromCells(8);

		[Desc("Ticks between berserk retargeting scans.")]
		public readonly int ScanInterval = 8;

		[Desc("Actor IDs ignored as targets while berserk (YR BerserkFriendly=yes, e.g. Chaos Drone).")]
		public readonly HashSet<string> FriendlyActors = new(StringComparer.OrdinalIgnoreCase) { "caos" };

		public override object Create(ActorInitializer init) => new YrBerserkable(this);
	}

	public class YrBerserkable : ConditionalTrait<YrBerserkableInfo>, ITick, IRenderAnnotations, INotifyKilled, INotifyActorDisposing, ISync
	{
		[Sync]
		int remainingTicks;

		[Sync]
		int scanCooldown;

		int berserkToken = Actor.InvalidConditionToken;
		AttackBase[] attackTraits;

		public bool IsBerserk => remainingTicks > 0;
		public int RemainingTicks => remainingTicks;

		public YrBerserkable(YrBerserkableInfo info)
			: base(info)
		{
		}

		protected override void Created(Actor self)
		{
			base.Created(self);
			attackTraits = self.TraitsImplementing<AttackBase>().ToArray();
		}

		public void InflictBerserk(Actor self, int duration)
		{
			if (IsTraitDisabled || self.IsDead || !self.IsInWorld || duration <= 0)
				return;

			var newlyBerserk = remainingTicks <= 0;
			remainingTicks = Math.Max(remainingTicks, duration);

			if (berserkToken == Actor.InvalidConditionToken && !string.IsNullOrEmpty(Info.Condition))
				berserkToken = self.GrantCondition(Info.Condition);

			if (newlyBerserk)
			{
				scanCooldown = 0;
				self.CancelActivity();
			}
		}

		void ClearBerserk(Actor self)
		{
			remainingTicks = 0;
			scanCooldown = 0;
			if (berserkToken != Actor.InvalidConditionToken)
				berserkToken = self.RevokeCondition(berserkToken);
		}

		void ITick.Tick(Actor self)
		{
			if (remainingTicks <= 0)
				return;

			if (self.IsDead || !self.IsInWorld || IsTraitDisabled)
			{
				ClearBerserk(self);
				return;
			}

			if (--remainingTicks <= 0)
			{
				ClearBerserk(self);
				self.CancelActivity();
				return;
			}

			if (--scanCooldown > 0)
				return;

			scanCooldown = Math.Max(1, Info.ScanInterval);
			EngageNearestTarget(self);
		}

		void EngageNearestTarget(Actor self)
		{
			if (attackTraits == null || attackTraits.Length == 0)
				return;

			var attack = attackTraits.FirstOrDefault(a => !a.IsTraitDisabled && !a.IsTraitPaused);
			if (attack == null)
				return;

			Actor best = null;
			var bestDistSq = long.MaxValue;

			foreach (var candidate in self.World.FindActorsInCircle(self.CenterPosition, Info.SearchRange))
			{
				if (candidate == self || candidate.IsDead || !candidate.IsInWorld)
					continue;

				if (Info.FriendlyActors.Contains(candidate.Info.Name))
					continue;

				if (candidate.Owner.NonCombatant)
					continue;

				var target = Target.FromActor(candidate);
				if (!attack.HasAnyValidWeapons(target))
					continue;

				var distSq = (candidate.CenterPosition - self.CenterPosition).HorizontalLengthSquared;
				if (distSq < bestDistSq)
				{
					bestDistSq = distSq;
					best = candidate;
				}
			}

			if (best == null)
				return;

			var forceTarget = Target.FromActor(best);
			var activity = attack.GetAttackActivity(self, AttackSource.Default, forceTarget, true, true);
			if (activity != null)
				self.QueueActivity(false, activity);
		}

		IEnumerable<IRenderable> IRenderAnnotations.RenderAnnotations(Actor self, WorldRenderer wr)
		{
			if (remainingTicks <= 0 || self.IsDead || !self.IsInWorld)
				yield break;

			var pulse = self.World.WorldTick / 4 % 2 == 0;
			var color = pulse ? Color.FromArgb(230, 220, 40, 255) : Color.FromArgb(230, 255, 50, 90);
			yield return new CircleAnnotationRenderable(self.CenterPosition + new WVec(0, 0, 256), new WDist(384), 2, color);
		}

		bool IRenderAnnotations.SpatiallyPartitionable => true;

		void INotifyKilled.Killed(Actor self, AttackInfo e) => ClearBerserk(self);
		void INotifyActorDisposing.Disposing(Actor self) => ClearBerserk(self);
		protected override void TraitDisabled(Actor self) => ClearBerserk(self);
	}

	[Desc("Yuri's Revenge Chaos Drone psychedelic gas warhead: inflicts Berserk status on all susceptible units in radius and spawns the purple gas cloud.")]
	public class YrBerserkWarhead : Warhead
	{
		[Desc("Radius of the hallucinogenic gas cloud.")]
		public readonly WDist Spread = WDist.FromCells(3);

		[Desc("Duration in ticks that affected units remain berserk.")]
		public readonly int Duration = 300;

		[Desc("Optional sprite image played when releasing the chaos gas cloud.")]
		public readonly string EffectImage = "yr-effects";

		[SequenceReference(nameof(EffectImage), allowNullImage: true)]
		public readonly string EffectSequence = "chaos-gas";

		[PaletteReference]
		public readonly string EffectPalette = "effect";

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			var firedBy = args.SourceActor;
			if (firedBy == null || firedBy.World == null)
				return;

			var world = firedBy.World;
			var pos = target.CenterPosition;

			if (!string.IsNullOrEmpty(EffectImage) && !string.IsNullOrEmpty(EffectSequence))
				world.AddFrameEndTask(w => w.Add(new SpriteEffect(pos, w, EffectImage, EffectSequence, EffectPalette)));

			foreach (var actor in world.FindActorsInCircle(pos, Spread))
			{
				if (actor == firedBy || actor.IsDead || !actor.IsInWorld)
					continue;

				var berserkable = actor.TraitOrDefault<YrBerserkable>();
				if (berserkable == null || berserkable.IsTraitDisabled)
					continue;

				berserkable.InflictBerserk(actor, Duration);
			}
		}
	}

	[Desc("Allows a Yuri Chaos Drone to deploy in place and unleash its hallucinogenic gas cloud.")]
	public class YrChaosDeployInfo : TraitInfo
	{
		[WeaponReference]
		[FieldLoader.Require]
		[Desc("Weapon detonated around the Chaos Drone when deployed.")]
		public readonly string Weapon = "YrChaosGas";

		[Desc("Cooldown in ticks between deploy gas bursts.")]
		public readonly int CooldownTicks = 45;

		[CursorReference]
		public readonly string DeployCursor = "deploy";

		[CursorReference]
		public readonly string DeployBlockedCursor = "deploy-blocked";

		[VoiceReference]
		public readonly string Voice = "Attack";

		public override object Create(ActorInitializer init) => new YrChaosDeploy(this);
	}

	public class YrChaosDeploy : IIssueOrder, IResolveOrder, IIssueDeployOrder, IOrderVoice, ITick, ISync
	{
		const string OrderId = "ChaosDeploy";
		readonly YrChaosDeployInfo info;

		[Sync]
		int cooldown;

		public bool CanDeploy => cooldown <= 0;

		public YrChaosDeploy(YrChaosDeployInfo info)
		{
			this.info = info;
		}

		public IEnumerable<IOrderTargeter> Orders
		{
			get { yield return new DeployOrderTargeter(OrderId, 5, () => CanDeploy ? info.DeployCursor : info.DeployBlockedCursor); }
		}

		public Order IssueOrder(Actor self, IOrderTargeter order, in Target target, bool queued)
		{
			return order.OrderID == OrderId ? new Order(OrderId, self, queued) : null;
		}

		Order IIssueDeployOrder.IssueDeployOrder(Actor self, bool queued)
		{
			return new Order(OrderId, self, queued);
		}

		bool IIssueDeployOrder.CanIssueDeployOrder(Actor self, bool queued) => CanDeploy;

		public string VoicePhraseForOrder(Actor self, Order order)
		{
			return order.OrderString == OrderId ? info.Voice : null;
		}

		public void ResolveOrder(Actor self, Order order)
		{
			if (order.OrderString != OrderId || !CanDeploy || self.IsDead || !self.IsInWorld)
				return;

			cooldown = Math.Max(1, info.CooldownTicks);

			if (self.World.Map.Rules.Weapons.TryGetValue(info.Weapon.ToLowerInvariant(), out var weapon))
			{
				if (weapon.Report != null && weapon.Report.Length > 0)
					Game.Sound.Play(SoundType.World, weapon.Report, self.World, self.CenterPosition);

				weapon.Impact(Target.FromPos(self.CenterPosition), self);
			}
		}

		void ITick.Tick(Actor self)
		{
			if (cooldown > 0)
				cooldown--;
		}
	}
}
