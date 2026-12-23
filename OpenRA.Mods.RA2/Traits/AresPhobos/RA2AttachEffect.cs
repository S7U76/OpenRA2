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
	public sealed class RA2AttachEffectSpec
	{
		public string Id { get; init; } = "default";
		public int Duration { get; init; } = 150;
		public bool Cumulative { get; init; }
		public int MaxStack { get; init; } = 1;
		public int SpeedMultiplier { get; init; } = 100;
		public int ArmorMultiplier { get; init; } = 100;
		public int FirepowerMultiplier { get; init; } = 100;
		public int ROFMultiplier { get; init; } = 100;
		public int HealPerStep { get; init; } = 0;
		public int HealInterval { get; init; } = 15;
		public bool ImmuneToEMP { get; init; }
		public bool DisableWeapons { get; init; }
		public bool DisableMove { get; init; }
		public Color? TintColor { get; init; }
	}

	public sealed class RA2AttachEffectInstance
	{
		public RA2AttachEffectSpec Spec { get; }
		public int RemainingTicks { get; set; }
		public int HealCounter { get; set; }
		public Actor SourceActor { get; set; }

		public RA2AttachEffectInstance(RA2AttachEffectSpec spec, Actor sourceActor)
		{
			Spec = spec;
			RemainingTicks = Math.Max(1, spec.Duration);
			SourceActor = sourceActor;
		}
	}

	[Desc("Stackable Ares/Phobos AttachEffect (AE.*) manager supporting speed, armor, firepower, ROF multipliers, periodic heal/DoT, EMP immunity, weapon/move disable, and visual tint.")]
	public class RA2AttachEffectManagerInfo : TraitInfo
	{
		[Desc("Optional passive AttachEffect ID granted automatically on creation.")]
		public readonly string InitialEffectId = null;

		public readonly int InitialSpeedMultiplier = 100;
		public readonly int InitialArmorMultiplier = 100;
		public readonly int InitialFirepowerMultiplier = 100;
		public readonly int InitialROFMultiplier = 100;
		public readonly int InitialHealPerStep = 0;
		public readonly int InitialHealInterval = 15;
		public readonly bool InitialImmuneToEMP = false;

		public override object Create(ActorInitializer init) => new RA2AttachEffectManager(init.Self, this);
	}

	public class RA2AttachEffectManager : ITick, ISpeedModifier, IDamageModifier, IFirepowerModifier, IReloadModifier, IRenderAnnotations, ISync
	{
		readonly Actor self;
		readonly RA2AttachEffectManagerInfo info;
		readonly List<RA2AttachEffectInstance> activeEffects = new();

		[Sync]
		public int ActiveEffectCount => activeEffects.Count;

		public IReadOnlyList<RA2AttachEffectInstance> ActiveEffects => activeEffects;

		public bool IsImmuneToEmp => info.InitialImmuneToEMP || activeEffects.Any(e => e.Spec.ImmuneToEMP);
		public bool WeaponsDisabled => activeEffects.Any(e => e.Spec.DisableWeapons);
		public bool MoveDisabled => activeEffects.Any(e => e.Spec.DisableMove);

		public RA2AttachEffectManager(Actor self, RA2AttachEffectManagerInfo info)
		{
			this.self = self;
			this.info = info;
		}

		public void Attach(RA2AttachEffectSpec spec, Actor sourceActor = null)
		{
			if (spec == null || spec.Duration <= 0 || (self != null && self.IsDead))
				return;

			var existing = activeEffects.Where(e => e.Spec.Id.Equals(spec.Id, StringComparison.OrdinalIgnoreCase)).ToList();
			if (!spec.Cumulative)
			{
				if (existing.Count > 0)
				{
					existing[0].RemainingTicks = Math.Max(existing[0].RemainingTicks, spec.Duration);
					existing[0].SourceActor = sourceActor ?? existing[0].SourceActor;
					return;
				}
			}
			else
			{
				var maxStack = Math.Max(1, spec.MaxStack);
				if (existing.Count >= maxStack)
				{
					// Refresh the oldest stack
					var oldest = existing.OrderBy(e => e.RemainingTicks).First();
					oldest.RemainingTicks = Math.Max(oldest.RemainingTicks, spec.Duration);
					oldest.SourceActor = sourceActor ?? oldest.SourceActor;
					return;
				}
			}

			activeEffects.Add(new RA2AttachEffectInstance(spec, sourceActor));
		}

		public void RemoveById(string effectId)
		{
			if (string.IsNullOrEmpty(effectId))
				return;

			activeEffects.RemoveAll(e => e.Spec.Id.Equals(effectId, StringComparison.OrdinalIgnoreCase));
		}

		public void ClearAll() => activeEffects.Clear();

		void ITick.Tick(Actor self)
		{
			if (self.IsDead)
				return;

			var health = self.TraitOrDefault<IHealth>();

			// Passive self-heal if configured on actor
			if (info.InitialHealPerStep != 0 && info.InitialHealInterval > 0 && health != null
				&& self.World.WorldTick % info.InitialHealInterval == 0)
			{
				ApplyHealOrDamage(self, health, info.InitialHealPerStep, self);
			}

			for (var i = activeEffects.Count - 1; i >= 0; i--)
			{
				var inst = activeEffects[i];
				if (inst.Spec.HealPerStep != 0 && inst.Spec.HealInterval > 0 && health != null)
				{
					if (++inst.HealCounter >= inst.Spec.HealInterval)
					{
						inst.HealCounter = 0;
						var src = inst.SourceActor != null && !inst.SourceActor.IsDead ? inst.SourceActor : self;
						ApplyHealOrDamage(self, health, inst.Spec.HealPerStep, src);
					}
				}

				if (--inst.RemainingTicks <= 0)
					activeEffects.RemoveAt(i);
			}
		}

		static void ApplyHealOrDamage(Actor self, IHealth health, int healPerStep, Actor source)
		{
			// Positive HealPerStep heals (negative OpenRA Damage); negative HealPerStep deals DoT damage
			if (healPerStep > 0)
				health.InflictDamage(self, source, new Damage(-healPerStep), true);
			else if (healPerStep < 0)
				health.InflictDamage(self, source, new Damage(-healPerStep), false);
		}

		public int ComputeSpeedModifier()
		{
			if (MoveDisabled)
				return 0;

			var pct = (double)Math.Max(1, info.InitialSpeedMultiplier);
			foreach (var e in activeEffects)
				pct *= Math.Clamp(e.Spec.SpeedMultiplier, 0, 1000) / 100.0;

			return Math.Clamp((int)Math.Round(pct), 0, 1000);
		}

		public int ComputeDamageModifier()
		{
			// ArmorMultiplier > 100 means STRONGER armor (less incoming damage: damage * 100 / ArmorMultiplier)
			var armorPct = (double)Math.Max(1, info.InitialArmorMultiplier);
			foreach (var e in activeEffects)
				armorPct *= Math.Clamp(e.Spec.ArmorMultiplier, 10, 1000) / 100.0;

			if (Math.Abs(armorPct - 100.0) < 0.01)
				return 100;

			return Math.Clamp((int)Math.Round(10000.0 / armorPct), 1, 1000);
		}

		public int ComputeFirepowerModifier()
		{
			if (WeaponsDisabled)
				return 0;

			var pct = (double)Math.Max(0, info.InitialFirepowerMultiplier);
			foreach (var e in activeEffects)
				pct *= Math.Clamp(e.Spec.FirepowerMultiplier, 0, 1000) / 100.0;

			return Math.Clamp((int)Math.Round(pct), 0, 1000);
		}

		public int ComputeReloadModifier()
		{
			if (WeaponsDisabled)
				return 10000;

			var pct = (double)Math.Max(10, info.InitialROFMultiplier);
			foreach (var e in activeEffects)
				pct *= Math.Clamp(e.Spec.ROFMultiplier, 10, 1000) / 100.0;

			return Math.Clamp((int)Math.Round(pct), 10, 10000);
		}

		int ISpeedModifier.GetSpeedModifier() => ComputeSpeedModifier();
		int IDamageModifier.GetDamageModifier(Actor attacker, Damage damage) => ComputeDamageModifier();
		int IFirepowerModifier.GetFirepowerModifier() => ComputeFirepowerModifier();
		int IReloadModifier.GetReloadModifier() => ComputeReloadModifier();

		bool IRenderAnnotations.SpatiallyPartitionable => true;

		IEnumerable<IRenderable> IRenderAnnotations.RenderAnnotations(Actor self, WorldRenderer wr)
		{
			if (activeEffects.Count == 0 || !self.IsInWorld || self.IsDead || self.World.FogObscures(self))
				yield break;

			Color? tint = null;
			foreach (var e in activeEffects)
			{
				if (e.Spec.TintColor.HasValue)
				{
					tint = e.Spec.TintColor.Value;
					break;
				}
			}

			if (!tint.HasValue)
				yield break;

			yield return new AttachEffectBadgeRenderable(self, tint.Value, activeEffects.Count);
		}

		sealed class AttachEffectBadgeRenderable : IRenderable, IFinalizedRenderable
		{
			readonly Actor actor;
			readonly Color tint;
			readonly int stackCount;

			public AttachEffectBadgeRenderable(Actor actor, Color tint, int stackCount)
			{
				this.actor = actor;
				this.tint = tint;
				this.stackCount = stackCount;
			}

			public WPos Pos => actor.CenterPosition;
			public int ZOffset => 11;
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
				var cr = Game.Renderer.RgbaColorRenderer;
				var pips = Math.Min(stackCount, 5);
				var startX = center.X - (pips * 5) / 2f;
				for (var i = 0; i < pips; i++)
				{
					var tl = new float2(startX + i * 5, center.Y - 32);
					cr.FillRect(tl - new float2(1, 1), tl + new float2(4, 4), Color.FromArgb(180, 0, 0, 0));
					cr.FillRect(tl, tl + new float2(3, 3), tint);
				}
			}
		}
	}

	[Desc("Warhead that applies a stackable Ares/Phobos AttachEffect (AE.*) to valid targets within splash radius.")]
	public class RA2AttachEffectWarhead : Warhead
	{
		public readonly string EffectId = "ae-default";
		public readonly int Duration = 150;
		public readonly bool Cumulative = false;
		public readonly int MaxStack = 1;
		public readonly int SpeedMultiplier = 100;
		public readonly int ArmorMultiplier = 100;
		public readonly int FirepowerMultiplier = 100;
		public readonly int ROFMultiplier = 100;
		public readonly int HealPerStep = 0;
		public readonly int HealInterval = 15;
		public readonly bool ImmuneToEMP = false;
		public readonly bool DisableWeapons = false;
		public readonly bool DisableMove = false;
		public readonly Color? TintColor = null;
		public readonly WDist Range = new(512);

		public RA2AttachEffectSpec BuildSpec() => new()
		{
			Id = EffectId,
			Duration = Duration,
			Cumulative = Cumulative,
			MaxStack = MaxStack,
			SpeedMultiplier = SpeedMultiplier,
			ArmorMultiplier = ArmorMultiplier,
			FirepowerMultiplier = FirepowerMultiplier,
			ROFMultiplier = ROFMultiplier,
			HealPerStep = HealPerStep,
			HealInterval = HealInterval,
			ImmuneToEMP = ImmuneToEMP,
			DisableWeapons = DisableWeapons,
			DisableMove = DisableMove,
			TintColor = TintColor
		};

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			var firedBy = args.SourceActor;
			if (firedBy == null || Duration <= 0)
				return;

			var spec = BuildSpec();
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

				victim.TraitOrDefault<RA2AttachEffectManager>()?.Attach(spec, firedBy);
			}
		}
	}
}
