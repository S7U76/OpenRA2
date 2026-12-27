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
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits.AresPhobos
{
	[Desc("Ares EMP.* disability receiver. Halts movement, firing, production, and power output while rendering electric EMP sparks.")]
	public class AresEmpDisableInfo : TraitInfo
	{
		[Desc("If true, this actor is immune to EMP effects (ImmuneToEMP=yes).")]
		public readonly bool ImmuneToEMP = false;

		[Desc("Optional cumulative EMP threshold before disable triggers (EMP.Threshold). 0 = instant.")]
		public readonly int Threshold = 0;

		[GrantedConditionReference]
		[Desc("Condition granted while EMP disabled (automatically pauses PauseOnCondition: emp-disabled traits).")]
		public readonly string Condition = "emp-disabled";

		[Desc("Color of visual EMP sparks and countdown bar.")]
		public readonly Color SparkColor = Color.FromArgb(90, 235, 255);

		public override object Create(ActorInitializer init) => new AresEmpDisable(init.Self, this);
	}

	public class AresEmpDisable : ITick, ISpeedModifier, IReloadModifier, IWeaponDisableModifier, ISupportPowerBlocker, ISelectionBar, IRenderAnnotations, INotifyRemovedFromWorld, ISync
	{
		readonly Actor self;
		public readonly AresEmpDisableInfo Info;

		[Sync]
		public int RemainingTicks { get; private set; }

		[Sync]
		int maxDuration = 1;

		[Sync]
		int accumulatedThreshold;

		int conditionToken = Actor.InvalidConditionToken;
		bool suppressedPower;

		public bool IsEmpDisabled => RemainingTicks > 0;

		public AresEmpDisable(Actor self, AresEmpDisableInfo info)
		{
			this.self = self;
			Info = info;
		}

		public bool IsImmune()
		{
			if (Info.ImmuneToEMP)
				return true;

			var ae = self?.TraitOrDefault<RA2AttachEffectManager>();
			return ae != null && ae.IsImmuneToEmp;
		}

		/// <summary>
		/// Applies Ares EMP.Duration with optional EMP.Cap.
		/// Positive duration sets/extends EMP up to cap; negative duration reduces or clears EMP.
		/// </summary>
		public bool ApplyEmp(int duration, int cap = 0, Actor attacker = null)
		{
			if (duration == 0 || (self != null && self.IsDead))
				return false;

			if (duration < 0)
			{
				RemainingTicks = Math.Max(0, RemainingTicks + duration);
				if (RemainingTicks == 0)
					EndEmpState();
				return true;
			}

			if (IsImmune())
				return false;

			if (Info.Threshold > 0 && RemainingTicks <= 0)
			{
				accumulatedThreshold += duration;
				if (accumulatedThreshold < Info.Threshold)
					return false;
				accumulatedThreshold = 0;
			}

			var next = cap > 0
				? Math.Min(cap, RemainingTicks + duration)
				: Math.Max(RemainingTicks, duration);

			if (next <= 0)
				return false;

			var wasDisabled = RemainingTicks > 0;
			RemainingTicks = next;
			maxDuration = Math.Max(maxDuration, RemainingTicks);

			if (!wasDisabled)
				BeginEmpState();

			return true;
		}

		void BeginEmpState()
		{
			if (self == null)
				return;

			if (!string.IsNullOrEmpty(Info.Condition) && conditionToken == Actor.InvalidConditionToken)
				conditionToken = self.GrantCondition(Info.Condition);

			// Immediately halt movement & weapon activities
			self.CancelActivity();

			// Temporarily suppress positive power generation for EMP'd power plants
			var pm = self.Owner?.PlayerActor?.TraitOrDefault<PowerManager>();
			if (pm != null && self.TraitsImplementing<Power>().Any(p => !p.IsTraitDisabled && p.Info.Amount > 0))
			{
				pm.RemoveActor(self);
				suppressedPower = true;
			}
		}

		void EndEmpState()
		{
			if (self != null && conditionToken != Actor.InvalidConditionToken)
				conditionToken = self.RevokeCondition(conditionToken);

			if (suppressedPower)
			{
				if (self != null && self.IsInWorld && !self.IsDead)
					self.Owner?.PlayerActor?.TraitOrDefault<PowerManager>()?.UpdateActor(self);
				suppressedPower = false;
			}

			maxDuration = 1;
		}

		void ITick.Tick(Actor self)
		{
			if (RemainingTicks <= 0)
				return;

			// Ensure actors can't start new attack/move orders while EMP'd
			if (self.CurrentActivity != null && !self.CurrentActivity.IsCanceling)
				self.CancelActivity();

			if (--RemainingTicks <= 0)
			{
				RemainingTicks = 0;
				EndEmpState();
			}
		}

		void INotifyRemovedFromWorld.RemovedFromWorld(Actor self)
		{
			suppressedPower = false;
		}

		int ISpeedModifier.GetSpeedModifier() => IsEmpDisabled ? 0 : 100;
		int IReloadModifier.GetReloadModifier() => IsEmpDisabled ? 10000 : 100;
		bool IWeaponDisableModifier.IsWeaponDisabled() => IsEmpDisabled;
		bool ISupportPowerBlocker.IsSupportPowerBlocked() => IsEmpDisabled;

		float ISelectionBar.GetValue() => IsEmpDisabled ? (float)RemainingTicks / Math.Max(1, maxDuration) : 0f;
		Color ISelectionBar.GetColor() => Info.SparkColor;
		bool ISelectionBar.DisplayWhenEmpty => false;

		bool IRenderAnnotations.SpatiallyPartitionable => true;

		IEnumerable<IRenderable> IRenderAnnotations.RenderAnnotations(Actor self, WorldRenderer wr)
		{
			if (!IsEmpDisabled || !self.IsInWorld || self.IsDead || self.World.FogObscures(self))
				yield break;

			yield return new EmpSparkRenderable(self, Info.SparkColor);
		}

		sealed class EmpSparkRenderable : IRenderable, IFinalizedRenderable
		{
			readonly Actor actor;
			readonly Color sparkColor;

			public EmpSparkRenderable(Actor actor, Color sparkColor)
			{
				this.actor = actor;
				this.sparkColor = sparkColor;
			}

			public WPos Pos => actor.CenterPosition;
			public int ZOffset => 12;
			public bool IsDecoration => true;
			public IRenderable WithZOffset(int offset) => this;
			public IRenderable OffsetBy(in WVec offset) => this;
			public IRenderable AsDecoration() => this;
			public IFinalizedRenderable PrepareRender(WorldRenderer wr) => this;
			public Rectangle ScreenBounds(WorldRenderer wr) => Rectangle.Empty;
			public void RenderDebugGeometry(WorldRenderer wr) { }

			public void Render(WorldRenderer wr)
			{
				if (!actor.IsInWorld || actor.IsDead)
					return;

				var center = wr.Viewport.WorldToViewPx(wr.ScreenPxPosition(actor.CenterPosition));
				var phase = (actor.World.WorldTick + (int)actor.ActorID * 7) % 16;
				var cr = Game.Renderer.RgbaColorRenderer;

				// Deterministic crackling electric arcs around the disabled actor
				for (var i = 0; i < 3; i++)
				{
					var angle = (phase * 0.45f) + i * 2.1f;
					var r1 = 6f + (i * 3);
					var r2 = 14f + ((phase + i * 5) % 6);
					var p1 = new float2(center.X + MathF.Cos(angle) * r1, center.Y - 6 + MathF.Sin(angle) * (r1 * 0.6f));
					var pMid = new float2(center.X + MathF.Cos(angle + 0.25f) * ((r1 + r2) * 0.5f), center.Y - 10 + MathF.Sin(angle - 0.2f) * (r1 * 0.5f));
					var p2 = new float2(center.X + MathF.Cos(angle + 0.1f) * r2, center.Y - 6 + MathF.Sin(angle + 0.1f) * (r2 * 0.6f));

					cr.DrawLine(p1, pMid, 1.5f, sparkColor);
					cr.DrawLine(pMid, p2, 1.5f, Color.White);
				}
			}
		}
	}

	[Desc("Ares EMP.* Warhead that disables vehicles, buildings, and non-immune targets within splash radius.")]
	public class AresEmpWarhead : Warhead
	{
		[Desc("EMP disable duration in ticks (EMP.Duration). Negative values reduce/clear EMP.")]
		public readonly int Duration = 150;

		[Desc("Maximum stacked EMP duration cap in ticks (EMP.Cap). 0 = use max(current, duration).")]
		public readonly int Cap = 0;

		[Desc("Splash radius (from CellSpread).")]
		public readonly WDist Range = new(1024);

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			var firedBy = args.SourceActor;
			if (firedBy == null || Duration == 0)
				return;

			var pos = target.CenterPosition;
			var actors = Range.Length > 0
				? firedBy.World.FindActorsOnCircle(pos, Range)
				: (target.Type == TargetType.Actor && target.Actor != null ? new[] { target.Actor } : Array.Empty<Actor>());

			foreach (var victim in actors)
			{
				if (victim == null || victim.IsDead || !victim.IsInWorld)
					continue;

				if (!IsValidAgainst(victim, firedBy))
					continue;

				var emp = victim.TraitOrDefault<AresEmpDisable>();
				emp?.ApplyEmp(Duration, Cap, firedBy);
			}
		}
	}
}
