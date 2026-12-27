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
	[Flags]
	public enum AttachEffectDiscardOn
	{
		None = 0,
		Entry = 1 << 0,
		Move = 1 << 1,
		Stationary = 1 << 2,
		Firing = 1 << 3,
		Damaged = 1 << 4
	}

	public enum AttachEffectCumulativeMode
	{
		None = 0,
		Yes = 1,
		Attacker = 2
	}

	public sealed class RA2AttachEffectSpec
	{
		public string Id { get; init; } = "default";
		public int Duration { get; init; } = 150;
		public bool Cumulative { get; init; }
		public AttachEffectCumulativeMode CumulativeMode { get; init; } = AttachEffectCumulativeMode.None;
		public bool RefreshAll { get; init; }
		public int MaxStack { get; init; } = 1;
		public string[] Groups { get; init; } = Array.Empty<string>();
		public AttachEffectDiscardOn DiscardOn { get; init; } = AttachEffectDiscardOn.None;
		public int SpeedMultiplier { get; init; } = 100;
		public int ArmorMultiplier { get; init; } = 100;
		public int FirepowerMultiplier { get; init; } = 100;
		public int ROFMultiplier { get; init; } = 100;
		public int RangeMultiplier { get; init; } = 100;
		public int HealPerStep { get; init; } = 0;
		public int HealInterval { get; init; } = 15;
		public bool ImmuneToEMP { get; init; }
		public bool DisableWeapons { get; init; }
		public bool DisableMove { get; init; }
		public string Animation { get; init; } = null;
		public string AnimationPalette { get; init; } = "effect";
		public Color? TintColor { get; init; }
	}

	public sealed class RA2AttachEffectInstance
	{
		public RA2AttachEffectSpec Spec { get; }
		public int RemainingTicks { get; set; }
		public int HealCounter { get; set; }
		public Actor SourceActor { get; set; }
		public Animation ActiveAnimation { get; set; }

		public RA2AttachEffectInstance(RA2AttachEffectSpec spec, Actor sourceActor, World world = null)
		{
			Spec = spec;
			RemainingTicks = Math.Max(1, spec.Duration);
			SourceActor = sourceActor;
			if (world != null && !string.IsNullOrEmpty(spec.Animation)
				&& world.Map.Sequences.Images.Contains(spec.Animation)
				&& world.Map.Sequences.HasSequence(spec.Animation, "idle"))
			{
				ActiveAnimation = new Animation(world, spec.Animation);
				ActiveAnimation.PlayRepeating("idle");
			}
		}
	}

	[Desc("Stackable Ares/Phobos AttachEffect (AE.*) manager supporting speed, armor, firepower, ROF, weapon range multipliers, periodic heal/DoT, EMP immunity, weapon/move disable, DiscardOn, Groups, animations, and visual tint.")]
	public class RA2AttachEffectManagerInfo : TraitInfo
	{
		[Desc("Optional passive AttachEffect ID granted automatically on creation.")]
		public readonly string InitialEffectId = null;

		public readonly int InitialSpeedMultiplier = 100;
		public readonly int InitialArmorMultiplier = 100;
		public readonly int InitialFirepowerMultiplier = 100;
		public readonly int InitialROFMultiplier = 100;
		public readonly int InitialRangeMultiplier = 100;
		public readonly int InitialHealPerStep = 0;
		public readonly int InitialHealInterval = 15;
		public readonly bool InitialImmuneToEMP = false;
		public readonly string InitialAnimation = null;
		public readonly string InitialAnimationPalette = "effect";

		public override object Create(ActorInitializer init) => new RA2AttachEffectManager(init.Self, this);
	}

	public class RA2AttachEffectManager : ITick, ISpeedModifier, IDamageModifier, IFirepowerModifier, IReloadModifier, IRangeModifier, IWeaponDisableModifier, INotifyAttack, INotifyDamage, INotifyEnteredCargo, IRender, IRenderAnnotations, ISync
	{
		readonly Actor self;
		readonly RA2AttachEffectManagerInfo info;
		readonly List<RA2AttachEffectInstance> activeEffects = new();
		Animation initialAnim;
		CPos? lastLocation;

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
			if (self != null && !string.IsNullOrEmpty(info.InitialAnimation)
				&& self.World.Map.Sequences.Images.Contains(info.InitialAnimation)
				&& self.World.Map.Sequences.HasSequence(info.InitialAnimation, "idle"))
			{
				initialAnim = new Animation(self.World, info.InitialAnimation);
				initialAnim.PlayRepeating("idle");
			}
		}

		public void Attach(RA2AttachEffectSpec spec, Actor sourceActor = null)
		{
			if (spec == null || spec.Duration <= 0 || (self != null && self.IsDead))
				return;

			var mode = spec.CumulativeMode != AttachEffectCumulativeMode.None
				? spec.CumulativeMode
				: (spec.Cumulative ? AttachEffectCumulativeMode.Yes : AttachEffectCumulativeMode.None);

			var existing = activeEffects.Where(e => e.Spec.Id.Equals(spec.Id, StringComparison.OrdinalIgnoreCase)).ToList();
			if (mode == AttachEffectCumulativeMode.None)
			{
				if (existing.Count > 0)
				{
					existing[0].RemainingTicks = Math.Max(existing[0].RemainingTicks, spec.Duration);
					existing[0].SourceActor = sourceActor ?? existing[0].SourceActor;
					return;
				}
			}
			else if (mode == AttachEffectCumulativeMode.Attacker)
			{
				var sameAttacker = existing.FirstOrDefault(e => e.SourceActor == sourceActor);
				if (sameAttacker != null)
				{
					sameAttacker.RemainingTicks = Math.Max(sameAttacker.RemainingTicks, spec.Duration);
					if (spec.RefreshAll)
						foreach (var inst in existing)
							inst.RemainingTicks = Math.Max(inst.RemainingTicks, spec.Duration);
					return;
				}

				var maxStack = Math.Max(1, spec.MaxStack);
				if (existing.Count >= maxStack)
				{
					var oldest = existing.OrderBy(e => e.RemainingTicks).First();
					oldest.RemainingTicks = Math.Max(oldest.RemainingTicks, spec.Duration);
					oldest.SourceActor = sourceActor ?? oldest.SourceActor;
					return;
				}
			}
			else
			{
				if (spec.RefreshAll)
					foreach (var inst in existing)
						inst.RemainingTicks = Math.Max(inst.RemainingTicks, spec.Duration);

				var maxStack = Math.Max(1, spec.MaxStack);
				if (existing.Count >= maxStack)
				{
					var oldest = existing.OrderBy(e => e.RemainingTicks).First();
					oldest.RemainingTicks = Math.Max(oldest.RemainingTicks, spec.Duration);
					oldest.SourceActor = sourceActor ?? oldest.SourceActor;
					return;
				}
			}

			activeEffects.Add(new RA2AttachEffectInstance(spec, sourceActor, self?.World));
		}

		public void RemoveById(string effectId)
		{
			if (string.IsNullOrEmpty(effectId))
				return;

			activeEffects.RemoveAll(e => e.Spec.Id.Equals(effectId, StringComparison.OrdinalIgnoreCase));
		}

		public void RemoveByGroup(string groupName)
		{
			if (string.IsNullOrEmpty(groupName))
				return;

			activeEffects.RemoveAll(e => e.Spec.Groups != null
				&& e.Spec.Groups.Any(g => g.Equals(groupName, StringComparison.OrdinalIgnoreCase)));
		}

		public void DiscardMatching(AttachEffectDiscardOn condition)
		{
			if (condition == AttachEffectDiscardOn.None || activeEffects.Count == 0)
				return;

			activeEffects.RemoveAll(e => (e.Spec.DiscardOn & condition) != 0);
		}

		public void ClearAll() => activeEffects.Clear();

		void INotifyAttack.PreparingAttack(Actor self, in Target target, Armament a, Barrel barrel) { }
		void INotifyAttack.Attacking(Actor self, in Target target, Armament a, Barrel barrel) => DiscardMatching(AttachEffectDiscardOn.Firing);
		void INotifyDamage.Damaged(Actor self, AttackInfo e)
		{
			if (e.Damage.Value > 0)
				DiscardMatching(AttachEffectDiscardOn.Damaged);
		}
		void INotifyEnteredCargo.OnEnteredCargo(Actor self, Actor cargo) => DiscardMatching(AttachEffectDiscardOn.Entry);

		void ITick.Tick(Actor self)
		{
			if (self.IsDead)
				return;

			initialAnim?.Tick();
			if (self.IsInWorld)
			{
				var cur = self.Location;
				if (lastLocation.HasValue)
				{
					if (cur != lastLocation.Value)
						DiscardMatching(AttachEffectDiscardOn.Move);
					else
						DiscardMatching(AttachEffectDiscardOn.Stationary);
				}

				lastLocation = cur;
			}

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
				inst.ActiveAnimation?.Tick();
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

		public int ComputeRangeModifier()
		{
			var pct = (double)Math.Max(10, info.InitialRangeMultiplier);
			foreach (var e in activeEffects)
				pct *= Math.Clamp(e.Spec.RangeMultiplier, 10, 1000) / 100.0;

			return Math.Clamp((int)Math.Round(pct), 10, 1000);
		}

		public bool HasActiveEffect(string id)
		{
			if (string.IsNullOrWhiteSpace(id))
				return activeEffects.Count > 0;

			foreach (var e in activeEffects)
			{
				if (e.Spec.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
					return true;
			}

			return false;
		}

		int ISpeedModifier.GetSpeedModifier() => ComputeSpeedModifier();
		int IDamageModifier.GetDamageModifier(Actor attacker, Damage damage) => ComputeDamageModifier();
		int IFirepowerModifier.GetFirepowerModifier() => ComputeFirepowerModifier();
		int IReloadModifier.GetReloadModifier() => ComputeReloadModifier();
		int IRangeModifier.GetRangeModifier() => ComputeRangeModifier();
		bool IWeaponDisableModifier.IsWeaponDisabled() => WeaponsDisabled;

		IEnumerable<IRenderable> IRender.Render(Actor self, WorldRenderer wr)
		{
			if (!self.IsInWorld || self.IsDead || self.World.FogObscures(self))
				yield break;

			if (initialAnim != null)
			{
				var pal = wr.Palette(info.InitialAnimationPalette);
				foreach (var r in initialAnim.Render(self.CenterPosition, WVec.Zero, 1024, pal))
					yield return r;
			}

			foreach (var e in activeEffects)
			{
				if (e.ActiveAnimation == null)
					continue;

				var pal = wr.Palette(string.IsNullOrEmpty(e.Spec.AnimationPalette) ? "effect" : e.Spec.AnimationPalette);
				foreach (var r in e.ActiveAnimation.Render(self.CenterPosition, WVec.Zero, 1024, pal))
					yield return r;
			}
		}

		IEnumerable<Rectangle> IRender.ScreenBounds(Actor self, WorldRenderer wr) => Array.Empty<Rectangle>();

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
		public readonly AttachEffectCumulativeMode CumulativeMode = AttachEffectCumulativeMode.None;
		public readonly bool RefreshAll = false;
		public readonly int MaxStack = 1;
		public readonly string[] Groups = Array.Empty<string>();
		public readonly AttachEffectDiscardOn DiscardOn = AttachEffectDiscardOn.None;
		public readonly int SpeedMultiplier = 100;
		public readonly int ArmorMultiplier = 100;
		public readonly int FirepowerMultiplier = 100;
		public readonly int ROFMultiplier = 100;
		public readonly int RangeMultiplier = 100;
		public readonly int HealPerStep = 0;
		public readonly int HealInterval = 15;
		public readonly bool ImmuneToEMP = false;
		public readonly bool DisableWeapons = false;
		public readonly bool DisableMove = false;
		public readonly string Animation = null;
		public readonly string AnimationPalette = "effect";
		public readonly string[] RemoveEffectIds = Array.Empty<string>();
		public readonly string[] RemoveGroups = Array.Empty<string>();
		public readonly Color? TintColor = null;
		public readonly WDist Range = new(512);

		public RA2AttachEffectSpec BuildSpec() => new()
		{
			Id = EffectId,
			Duration = Duration,
			Cumulative = Cumulative,
			CumulativeMode = CumulativeMode,
			RefreshAll = RefreshAll,
			MaxStack = MaxStack,
			Groups = Groups,
			DiscardOn = DiscardOn,
			SpeedMultiplier = SpeedMultiplier,
			ArmorMultiplier = ArmorMultiplier,
			FirepowerMultiplier = FirepowerMultiplier,
			ROFMultiplier = ROFMultiplier,
			RangeMultiplier = RangeMultiplier,
			HealPerStep = HealPerStep,
			HealInterval = HealInterval,
			ImmuneToEMP = ImmuneToEMP,
			DisableWeapons = DisableWeapons,
			DisableMove = DisableMove,
			Animation = Animation,
			AnimationPalette = AnimationPalette,
			TintColor = TintColor
		};

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			var firedBy = args.SourceActor;
			if (firedBy == null)
				return;

			var hasRemove = RemoveEffectIds.Length > 0 || RemoveGroups.Length > 0;
			if (Duration <= 0 && !hasRemove)
				return;

			var spec = Duration > 0 ? BuildSpec() : null;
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

				var mgr = victim.TraitOrDefault<RA2AttachEffectManager>();
				if (mgr == null)
					continue;

				foreach (var rid in RemoveEffectIds)
					mgr.RemoveById(rid);
				foreach (var grp in RemoveGroups)
					mgr.RemoveByGroup(grp);

				if (spec != null)
					mgr.Attach(spec, firedBy);
			}
		}
	}
}
