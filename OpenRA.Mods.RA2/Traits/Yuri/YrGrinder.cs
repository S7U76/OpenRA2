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
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Orders;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Yuri's Revenge Grinder building: accepts owned units, disposes them, and refunds a percentage of their cost.")]
	public class YrGrinderInfo : PausableConditionalTraitInfo
	{
		[Desc("Percentage of the ground vehicle/ship Valued.Cost refunded to the Grinder owner (YR default: 100%).")]
		public readonly int RefundPercentage = 100;

		[Desc("Percentage of the ground infantry Valued.Cost refunded to the Grinder owner when no explicit YrSoylent is set (YR default: 50%).")]
		public readonly int InfantryRefundPercentage = 50;

		[Desc("Allow allied players to send their units into this Grinder.")]
		public readonly bool AllowAllies = false;

		[Desc("Sounds played when a unit is ground.")]
		public readonly string[] GrindSounds = Array.Empty<string>();

		[Desc("Optional condition granted to the Grinder while actively grinding.")]
		[GrantedConditionReference]
		public readonly string GrindingCondition = null;

		[Desc("Duration (in ticks) to keep GrindingCondition active after each unit enters.")]
		public readonly int GrindingDuration = 50;

		public override object Create(ActorInitializer init) => new YrGrinder(this);
	}

	public class YrGrinder : PausableConditionalTrait<YrGrinderInfo>, ITick, ISync
	{
		[Sync]
		int grindingTicks;

		int grindingToken = Actor.InvalidConditionToken;

		public YrGrinder(YrGrinderInfo info)
			: base(info) { }

		public static int CalculateRefund(int cost, int refundPercentage)
		{
			if (cost <= 0 || refundPercentage <= 0)
				return 0;

			return (int)((long)cost * refundPercentage / 100);
		}

		public bool CanAccept(Actor self, Actor unit)
		{
			if (IsTraitDisabled || IsTraitPaused || self.IsDead || !self.IsInWorld)
				return false;

			if (unit == null || unit == self || unit.IsDead || !unit.IsInWorld)
				return false;

			if (unit.Owner == self.Owner)
				return true;

			return Info.AllowAllies && self.Owner.RelationshipWith(unit.Owner) == PlayerRelationship.Ally;
		}

		public int CalculateUnitRefund(ActorInfo unitInfo)
		{
			if (unitInfo == null)
				return 0;

			var soylent = unitInfo.TraitInfoOrDefault<YrSoylentInfo>();
			if (soylent != null && soylent.Value >= 0)
				return soylent.Value;

			var valued = unitInfo.TraitInfoOrDefault<ValuedInfo>();
			var cost = valued?.Cost ?? 0;
			var isInfantry = unitInfo.TraitInfoOrDefault<PassengerInfo>()?.CargoType == "Infantry";
			var pct = isInfantry ? Info.InfantryRefundPercentage : Info.RefundPercentage;
			return CalculateRefund(cost, pct);
		}

		public int Grind(Actor self, Actor unit)
		{
			if (!CanAccept(self, unit))
				return 0;

			var refund = CalculateUnitRefund(unit.Info);

			if (refund > 0)
				self.Owner.PlayerActor.Trait<PlayerResources>().GiveCash(refund);

			if (Info.GrindSounds.Length > 0)
				Game.Sound.Play(SoundType.World, Info.GrindSounds, self.World, self.CenterPosition);

			if (!string.IsNullOrEmpty(Info.GrindingCondition) && Info.GrindingDuration > 0)
			{
				grindingTicks = Info.GrindingDuration;
				if (grindingToken == Actor.InvalidConditionToken)
					grindingToken = self.GrantCondition(Info.GrindingCondition);
			}

			unit.World.AddFrameEndTask(w =>
			{
				if (unit.Disposed)
					return;

				var mc = unit.TraitOrDefault<MindControllable>();
				if (mc?.Master != null)
					mc.UnlinkMaster(unit, mc.Master);

				unit.Dispose();
			});

			return refund;
		}

		void ITick.Tick(Actor self)
		{
			if (grindingTicks <= 0)
				return;

			if (--grindingTicks == 0 && grindingToken != Actor.InvalidConditionToken)
				grindingToken = self.RevokeCondition(grindingToken);
		}

		protected override void TraitDisabled(Actor self)
		{
			grindingTicks = 0;
			if (grindingToken != Actor.InvalidConditionToken)
				grindingToken = self.RevokeCondition(grindingToken);
		}
	}

	[Desc("Explicit YR Soylent cash value refunded when this unit enters a YrGrinder.")]
	public class YrSoylentInfo : TraitInfo<YrSoylent>
	{
		[Desc("Exact cash refunded by YrGrinder (overrides default percentage calculation).")]
		public readonly int Value = -1;
	}

	public class YrSoylent { }

	[Desc("Allows a mobile unit to enter a friendly YrGrinder building for a cash refund.")]
	public class YrGrindableInfo : TraitInfo, Requires<IMoveInfo>
	{
		[CursorReference]
		[Desc("Cursor shown when hovering over a valid Grinder.")]
		public readonly string Cursor = "enter";

		[VoiceReference]
		public readonly string Voice = "Move";

		[Desc("Color of the order target line.")]
		public readonly Color TargetLineColor = Color.Yellow;

		public override object Create(ActorInitializer init) => new YrGrindable(this);
	}

	public class YrGrindable : IIssueOrder, IResolveOrder, IOrderVoice
	{
		const string OrderId = "EnterGrinder";
		readonly YrGrindableInfo info;

		public YrGrindable(YrGrindableInfo info)
		{
			this.info = info;
		}

		public IEnumerable<IOrderTargeter> Orders
		{
			get { yield return new GrindOrderTargeter(info.Cursor); }
		}

		public Order IssueOrder(Actor self, IOrderTargeter order, in Target target, bool queued)
		{
			return order.OrderID == OrderId ? new Order(OrderId, self, target, queued) : null;
		}

		public string VoicePhraseForOrder(Actor self, Order order)
		{
			return order.OrderString == OrderId ? info.Voice : null;
		}

		public void ResolveOrder(Actor self, Order order)
		{
			if (order.OrderString != OrderId)
				return;

			self.QueueActivity(order.Queued, new EnterGrinderActivity(self, order.Target, info.TargetLineColor));
			self.ShowTargetLines();
		}

		sealed class GrindOrderTargeter : UnitOrderTargeter
		{
			readonly string cursor;

			public GrindOrderTargeter(string cursor)
				: base(OrderId, 6, cursor, true, true)
			{
				this.cursor = cursor;
			}

			public override bool CanTargetActor(Actor self, Actor target, TargetModifiers modifiers, ref string cursor)
			{
				var grinder = target.TraitOrDefault<YrGrinder>();
				if (grinder == null || !grinder.CanAccept(target, self))
					return false;

				cursor = this.cursor;
				return true;
			}

			public override bool CanTargetFrozenActor(Actor self, FrozenActor target, TargetModifiers modifiers, ref string cursor) => false;
		}

		sealed class EnterGrinderActivity : Enter
		{
			public EnterGrinderActivity(Actor self, in Target target, Color targetLineColor)
				: base(self, target, targetLineColor) { }

			protected override bool TryStartEnter(Actor self, Actor targetActor)
			{
				var grinder = targetActor.TraitOrDefault<YrGrinder>();
				if (grinder == null || !grinder.CanAccept(targetActor, self))
				{
					Cancel(self, true);
					return false;
				}

				return true;
			}

			protected override void OnEnterComplete(Actor self, Actor targetActor)
			{
				targetActor.TraitOrDefault<YrGrinder>()?.Grind(targetActor, self);
			}
		}
	}
}
