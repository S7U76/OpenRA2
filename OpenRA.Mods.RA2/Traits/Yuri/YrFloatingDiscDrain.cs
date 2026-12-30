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
using OpenRA.Activities;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Orders;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	public enum YrDrainType
	{
		Disable,
		Power,
		Cash,
		Superweapon
	}

	[Desc("Marks a building as drainable by a Yuri Floating Disc (disables defenses, blacks out power plants, steals cash from refineries, or drains superweapon charge).")]
	public class YrDrainableInfo : ConditionalTraitInfo
	{
		[Desc("Type of drain effect applied while a Floating Disc hovers over this building.")]
		public readonly YrDrainType DrainType = YrDrainType.Disable;

		[GrantedConditionReference]
		[Desc("Condition granted to this building while drained (default 'power-outage' disables defenses and pauses superweapons).")]
		public readonly string DrainedCondition = "power-outage";

		[Desc("Ticks between cash drain pulses for DrainType.Cash (YR DrainMoneyFrameDelay=30).")]
		public readonly int CashInterval = 30;

		[Desc("Credits stolen per pulse for DrainType.Cash (YR DrainMoneyAmount=30).")]
		public readonly int CashAmount = 30;

		[Desc("Ticks of base power outage maintained while draining a Power Plant.")]
		public readonly int PowerOutageRefreshTicks = 15;

		[Desc("Ticks between draining 1 tick of superweapon charge (YR ChargeToDrainRatio=0.333 -> every 3 ticks).")]
		public readonly int SuperweaponDrainInterval = 3;

		public override object Create(ActorInitializer init) => new YrDrainable(this);
	}

	public class YrDrainable : ConditionalTrait<YrDrainableInfo>, ITick, INotifyKilled, INotifyActorDisposing, ISync
	{
		readonly List<Actor> activeDrainers = new();
		int drainedToken = Actor.InvalidConditionToken;

		[Sync]
		int drainTickCounter;

		public bool IsDrained => activeDrainers.Count > 0;

		public YrDrainable(YrDrainableInfo info)
			: base(info)
		{
		}

		public bool CanBeDrainedBy(Actor self, Actor drainer)
		{
			if (IsTraitDisabled || self.IsDead || !self.IsInWorld || drainer == null || drainer.IsDead)
				return false;

			return drainer.Owner.RelationshipWith(self.Owner) == PlayerRelationship.Enemy;
		}

		public void BeginDrain(Actor self, Actor drainer)
		{
			if (!CanBeDrainedBy(self, drainer))
				return;

			if (!activeDrainers.Contains(drainer))
				activeDrainers.Add(drainer);

			if (drainedToken == Actor.InvalidConditionToken && !string.IsNullOrEmpty(Info.DrainedCondition)
				&& (Info.DrainType == YrDrainType.Disable || Info.DrainType == YrDrainType.Superweapon || Info.DrainType == YrDrainType.Power))
			{
				drainedToken = self.GrantCondition(Info.DrainedCondition);
			}

			if (Info.DrainType == YrDrainType.Power)
				self.Owner.PlayerActor.TraitOrDefault<PowerManager>()?.TriggerPowerOutage(Info.PowerOutageRefreshTicks);
		}

		public void EndDrain(Actor self, Actor drainer)
		{
			activeDrainers.Remove(drainer);
			if (activeDrainers.Count == 0)
				ClearDrainedState(self);
		}

		void ClearDrainedState(Actor self)
		{
			activeDrainers.Clear();
			drainTickCounter = 0;

			if (drainedToken != Actor.InvalidConditionToken)
				drainedToken = self.RevokeCondition(drainedToken);
		}

		void ITick.Tick(Actor self)
		{
			if (activeDrainers.Count == 0)
				return;

			if (IsTraitDisabled || self.IsDead || !self.IsInWorld)
			{
				ClearDrainedState(self);
				return;
			}

			for (var i = activeDrainers.Count - 1; i >= 0; i--)
			{
				var d = activeDrainers[i];
				if (d == null || d.IsDead || !d.IsInWorld || d.Owner.RelationshipWith(self.Owner) != PlayerRelationship.Enemy)
					activeDrainers.RemoveAt(i);
			}

			if (activeDrainers.Count == 0)
			{
				ClearDrainedState(self);
				return;
			}

			drainTickCounter++;

			switch (Info.DrainType)
			{
				case YrDrainType.Power:
					self.Owner.PlayerActor.TraitOrDefault<PowerManager>()?.TriggerPowerOutage(Info.PowerOutageRefreshTicks);
					break;

				case YrDrainType.Cash:
					if (Info.CashInterval > 0 && drainTickCounter >= Info.CashInterval)
					{
						drainTickCounter = 0;
						var victimRes = self.Owner.PlayerActor.TraitOrDefault<PlayerResources>();
						var drainer = activeDrainers[0];
						var drainerRes = drainer.Owner.PlayerActor.TraitOrDefault<PlayerResources>();
						if (victimRes != null && drainerRes != null && Info.CashAmount > 0)
						{
							var available = victimRes.Cash + victimRes.Resources;
							var stolen = Math.Min(Info.CashAmount, available);
							if (stolen > 0 && victimRes.TakeCash(stolen))
							{
								drainerRes.GiveCash(stolen);
								if (drainer.Owner.IsAlliedWith(self.World.RenderPlayer))
									self.World.AddFrameEndTask(w => w.Add(new FloatingText(self.CenterPosition, drainer.Owner.Color, stolen, 30)));
							}
						}
					}

					break;

				case YrDrainType.Superweapon:
					if (Info.SuperweaponDrainInterval > 0 && drainTickCounter >= Info.SuperweaponDrainInterval)
					{
						drainTickCounter = 0;
						var spm = self.Owner.PlayerActor.TraitOrDefault<SupportPowerManager>();
						if (spm != null)
						{
							foreach (var sp in self.TraitsImplementing<SupportPower>())
							{
								if (spm.Powers.TryGetValue(sp.Info.OrderName, out var instance))
									instance.Charge(-1);
							}
						}
					}

					break;
			}
		}

		void INotifyKilled.Killed(Actor self, AttackInfo e) => ClearDrainedState(self);
		void INotifyActorDisposing.Disposing(Actor self) => ClearDrainedState(self);
		protected override void TraitDisabled(Actor self) => ClearDrainedState(self);
	}

	[Desc("Yuri's Revenge Floating Disc DrainWeapon: flies over drainable enemy buildings to shut down power, steal cash, or disable defenses/superweapons.")]
	public class YrFloatingDiscDrainInfo : TraitInfo, Requires<AircraftInfo>
	{
		[Desc("Horizontal proximity within which the Floating Disc locks on and begins draining.")]
		public readonly WDist DrainRange = WDist.FromCells(2);

		[CursorReference]
		public readonly string Cursor = "attack";

		[VoiceReference]
		public readonly string DrainVoice = "Action";

		[Desc("Color of the drain order target line.")]
		public readonly Color TargetLineColor = Color.FromArgb(200, 180, 64, 255);

		[Desc("Image containing the looping tractor beam animation.")]
		public readonly string BeamImage = "yr-effects";

		[SequenceReference(nameof(BeamImage), allowNullImage: true)]
		public readonly string BeamSequence = "diskray";

		[PaletteReference]
		public readonly string BeamPalette = "effect";

		[Desc("Looping sound files played periodically while actively draining.")]
		public readonly string[] DrainLoopSounds = { "vflolo4a.wav", "vflolo5a.wav", "vflolo5b.wav", "vflolo6a.wav" };

		[Desc("Ticks between drain loop sound pulses.")]
		public readonly int SoundInterval = 45;

		public override object Create(ActorInitializer init) => new YrFloatingDiscDrain(init.Self, this);
	}

	public class YrFloatingDiscDrain : IIssueOrder, IResolveOrder, IOrderVoice, ITick, IRender, INotifyKilled, INotifyActorDisposing
	{
		public const string OrderId = "DrainBuilding";

		readonly YrFloatingDiscDrainInfo info;
		readonly Animation beamAnim;
		Actor activeTarget;
		int soundCooldown;

		public Actor ActiveDrainTarget => activeTarget;
		public bool IsDraining => activeTarget != null && !activeTarget.IsDead && activeTarget.IsInWorld;

		public YrFloatingDiscDrain(Actor self, YrFloatingDiscDrainInfo info)
		{
			this.info = info;
			if (!string.IsNullOrEmpty(info.BeamImage) && !string.IsNullOrEmpty(info.BeamSequence))
			{
				beamAnim = new Animation(self.World, info.BeamImage);
				beamAnim.PlayRepeating(info.BeamSequence);
			}
		}

		public IEnumerable<IOrderTargeter> Orders
		{
			get { yield return new DrainOrderTargeter(info.Cursor); }
		}

		public Order IssueOrder(Actor self, IOrderTargeter order, in Target target, bool queued)
		{
			return order.OrderID == OrderId ? new Order(OrderId, self, target, queued) : null;
		}

		public string VoicePhraseForOrder(Actor self, Order order)
		{
			return order.OrderString == OrderId ? info.DrainVoice : null;
		}

		public void ResolveOrder(Actor self, Order order)
		{
			if (order.OrderString != OrderId)
			{
				// Any other explicit player order interrupts an active drain.
				if (!order.Queued && activeTarget != null)
					StopDraining(self);

				return;
			}

			self.QueueActivity(order.Queued, new DrainBuildingActivity(order.Target, this, info.DrainRange, info.TargetLineColor));
			self.ShowTargetLines();
		}

		internal void StartDraining(Actor self, Actor target)
		{
			if (activeTarget == target)
				return;

			StopDraining(self);

			var drainable = target.TraitOrDefault<YrDrainable>();
			if (drainable == null || !drainable.CanBeDrainedBy(target, self))
				return;

			activeTarget = target;
			soundCooldown = 0;
			drainable.BeginDrain(target, self);
		}

		internal void StopDraining(Actor self)
		{
			if (activeTarget != null && !activeTarget.Disposed)
				activeTarget.TraitOrDefault<YrDrainable>()?.EndDrain(activeTarget, self);

			activeTarget = null;
			soundCooldown = 0;
		}

		void ITick.Tick(Actor self)
		{
			if (activeTarget == null)
				return;

			if (self.IsDead || !self.IsInWorld || activeTarget.IsDead || !activeTarget.IsInWorld
				|| (activeTarget.CenterPosition - self.CenterPosition).HorizontalLengthSquared > (long)info.DrainRange.Length * info.DrainRange.Length * 2)
			{
				StopDraining(self);
				return;
			}

			var drainable = activeTarget.TraitOrDefault<YrDrainable>();
			if (drainable == null || !drainable.CanBeDrainedBy(activeTarget, self))
			{
				StopDraining(self);
				return;
			}

			beamAnim?.Tick();

			if (info.DrainLoopSounds.Length > 0 && --soundCooldown <= 0)
			{
				soundCooldown = Math.Max(10, info.SoundInterval);
				Game.Sound.Play(SoundType.World, info.DrainLoopSounds, self.World, self.CenterPosition);
			}
		}

		IEnumerable<IRenderable> IRender.Render(Actor self, WorldRenderer wr)
		{
			if (!IsDraining || beamAnim == null || self.IsDead)
				yield break;

			var palette = wr.Palette(info.BeamPalette);
			var midPos = new WPos(
				self.CenterPosition.X,
				self.CenterPosition.Y,
				(self.CenterPosition.Z + activeTarget.CenterPosition.Z) / 2);

			foreach (var r in beamAnim.Render(midPos, palette))
				yield return r;
		}

		IEnumerable<Rectangle> IRender.ScreenBounds(Actor self, WorldRenderer wr)
		{
			yield break;
		}

		void INotifyKilled.Killed(Actor self, AttackInfo e) => StopDraining(self);
		void INotifyActorDisposing.Disposing(Actor self) => StopDraining(self);

		sealed class DrainOrderTargeter : UnitOrderTargeter
		{
			readonly string cursor;

			public DrainOrderTargeter(string cursor)
				: base(OrderId, 7, cursor, true, true)
			{
				this.cursor = cursor;
			}

			public override bool CanTargetActor(Actor self, Actor target, TargetModifiers modifiers, ref string cursor)
			{
				if (modifiers.HasModifier(TargetModifiers.ForceAttack))
					return false;

				var drainable = target.TraitOrDefault<YrDrainable>();
				if (drainable == null || !drainable.CanBeDrainedBy(target, self))
					return false;

				cursor = this.cursor;
				return true;
			}

			public override bool CanTargetFrozenActor(Actor self, FrozenActor target, TargetModifiers modifiers, ref string cursor) => false;
		}

		sealed class DrainBuildingActivity : Activity
		{
			readonly Target target;
			readonly YrFloatingDiscDrain drain;
			readonly WDist drainRange;
			readonly Color targetLineColor;
			bool approaching;

			public DrainBuildingActivity(in Target target, YrFloatingDiscDrain drain, WDist drainRange, Color targetLineColor)
			{
				this.target = target;
				this.drain = drain;
				this.drainRange = drainRange;
				this.targetLineColor = targetLineColor;
			}

			public override bool Tick(Actor self)
			{
				if (IsCanceling || target.Type != TargetType.Actor || target.Actor == null || target.Actor.IsDead || !target.Actor.IsInWorld)
				{
					drain.StopDraining(self);
					return true;
				}

				var drainable = target.Actor.TraitOrDefault<YrDrainable>();
				if (drainable == null || !drainable.CanBeDrainedBy(target.Actor, self))
				{
					drain.StopDraining(self);
					return true;
				}

				var horizDistSq = (target.Actor.CenterPosition - self.CenterPosition).HorizontalLengthSquared;
				var rangeSq = (long)drainRange.Length * drainRange.Length;
				if (horizDistSq > rangeSq)
				{
					drain.StopDraining(self);
					if (!approaching)
					{
						approaching = true;
						QueueChild(new Fly(self, target, WDist.FromCells(1), null, targetLineColor));
					}
					else
					{
						approaching = false;
					}

					return false;
				}

				approaching = false;
				drain.StartDraining(self, target.Actor);
				return false;
			}

			protected override void OnLastRun(Actor self)
			{
				drain.StopDraining(self);
			}

			public override IEnumerable<TargetLineNode> TargetLineNodes(Actor self)
			{
				yield return new TargetLineNode(target, targetLineColor);
			}
		}
	}
}
