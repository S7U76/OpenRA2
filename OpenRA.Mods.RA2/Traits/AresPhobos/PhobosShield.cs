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
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits.AresPhobos
{
	[Desc("Phobos Shield.* energy shield absorbing incoming damage before unit HP, with respawn, self-healing, passthrough, and shield bar rendering.")]
	public class PhobosShieldInfo : ConditionalTraitInfo
	{
		[Desc("Maximum shield HP (Shield.Strength).")]
		public readonly int Strength = 300;

		[Desc("Initial shield HP on spawn (defaults to Strength if <= 0).")]
		public readonly int InitialStrength = 0;

		[Desc("Logical shield armor type name (Shield.Armor).")]
		public readonly string Armor = "None";

		[Desc("Amount of shield HP restored when respawning after break (Shield.Respawn). 0 disables respawn.")]
		public readonly int Respawn = 0;

		[Desc("Ticks required to respawn after shield breaks (Shield.Respawn.Rate).")]
		public readonly int RespawnRate = 250;

		[Desc("Amount of shield HP healed (positive) or drained (negative) per self-heal tick (Shield.SelfHealing).")]
		public readonly int SelfHealing = 0;

		[Desc("Ticks between self-healing steps (Shield.SelfHealing.Rate).")]
		public readonly int SelfHealingRate = 25;

		[Desc("Percentage of incoming damage absorbed by the shield (0..100, Shield.AbsorbPercent).")]
		public readonly int AbsorbPercent = 100;

		[Desc("Percentage of incoming damage that passes directly through to unit HP (0..100, Shield.PassThrough).")]
		public readonly int PassThrough = 0;

		[Desc("If true, excess damage beyond remaining shield HP on break does not bleed into unit HP (Shield.AbsorbOverDamage).")]
		public readonly bool AbsorbOverDamage = false;

		[Desc("If true, warheads marked Shield.Penetrate bypass this shield.")]
		public readonly bool CanBePenetrated = true;

		[Desc("Number of visual pips for the shield bar (Shield.Pips).")]
		public readonly int Pips = 0;

		[Desc("Color of the shield bar rendered above the actor.")]
		public readonly Color BarColor = Color.FromArgb(64, 216, 255);

		[Desc("Optional idle sprite image while shield is active (Shield.IdleAnim).")]
		public readonly string IdleAnim = null;

		[Desc("Optional break effect sprite image played when shield breaks (Shield.BreakAnim).")]
		public readonly string BreakAnim = null;

		[Desc("Optional sequence name for BreakAnim.")]
		public readonly string BreakAnimSequence = "idle";

		[PaletteReference]
		public readonly string EffectPalette = "effect";

		[WeaponReference]
		[Desc("Optional weapon detonated at actor position when shield breaks (Shield.BreakWeapon).")]
		public readonly string BreakWeapon = null;

		[Desc("DamageType name used by Shield.Penetrate warheads to bypass penetrable shields.")]
		public readonly string PenetrateDamageType = "ShieldPenetrate";

		public override object Create(ActorInitializer init) => new PhobosShield(init.Self, this);
	}

	public class PhobosShield : ConditionalTrait<PhobosShieldInfo>, IDamageModifier, ITick, IRender, ISelectionBar, IRenderAnnotations, ISync
	{
		readonly Actor self;
		readonly BitSet<DamageType> penetrateDamageTypes;
		Animation idleAnim;

		[Sync]
		public int CurrentStrength { get; private set; }

		[Sync]
		int respawnTimer;

		[Sync]
		int selfHealTimer;

		public int MaxStrength => Math.Max(1, Info.Strength);
		public bool IsBroken => CurrentStrength <= 0;
		public bool IsActive => !IsTraitDisabled && CurrentStrength > 0;

		public PhobosShield(Actor self, PhobosShieldInfo info)
			: base(info)
		{
			this.self = self;
			CurrentStrength = info.InitialStrength > 0 ? Math.Min(info.InitialStrength, MaxStrength) : MaxStrength;
			penetrateDamageTypes = !string.IsNullOrEmpty(info.PenetrateDamageType)
				? new BitSet<DamageType>(info.PenetrateDamageType)
				: default;

			if (!string.IsNullOrEmpty(info.IdleAnim) && self != null
				&& self.World.Map.Sequences.Images.Contains(info.IdleAnim)
				&& self.World.Map.Sequences.HasSequence(info.IdleAnim, "idle"))
			{
				idleAnim = new Animation(self.World, info.IdleAnim);
				idleAnim.PlayRepeating("idle");
			}
		}

		public void BreakShield(Actor attacker = null, int? customRespawnDuration = null)
		{
			if (CurrentStrength <= 0)
				return;

			CurrentStrength = 0;
			OnShieldBroken(attacker, customRespawnDuration);
		}

		public void ModifyStrength(int delta, Actor attacker = null)
		{
			if (delta == 0)
				return;

			var wasActive = CurrentStrength > 0;
			CurrentStrength = (CurrentStrength + delta).Clamp(0, MaxStrength);
			if (wasActive && CurrentStrength == 0)
				OnShieldBroken(attacker, null);
			else if (!wasActive && CurrentStrength > 0)
				respawnTimer = 0;
		}

		public int AbsorbIncomingDamage(Actor attacker, Damage damage)
		{
			if (IsTraitDisabled || CurrentStrength <= 0 || damage.Value <= 0)
				return 100;

			if (Info.CanBePenetrated && !penetrateDamageTypes.IsEmpty && damage.DamageTypes.Overlaps(penetrateDamageTypes))
				return 100;

			var totalDamage = damage.Value;
			var passThroughPct = Math.Clamp(Info.PassThrough, 0, 100);
			var absorbPct = Math.Clamp(Info.AbsorbPercent, 0, 100);

			// Effective damage routed through the shield vs directly passing through to HP
			var directPassThrough = (int)Math.Round(totalDamage * (passThroughPct / 100.0));
			var shieldEligible = Math.Max(0, totalDamage - directPassThrough);
			var intendedAbsorb = (int)Math.Round(shieldEligible * (absorbPct / 100.0));
			var unabsorbedBase = Math.Max(0, shieldEligible - intendedAbsorb);

			int actualAbsorbed;
			int overflowToHp = 0;

			if (intendedAbsorb >= CurrentStrength)
			{
				actualAbsorbed = CurrentStrength;
				overflowToHp = Info.AbsorbOverDamage ? 0 : (intendedAbsorb - CurrentStrength);
				CurrentStrength = 0;
				OnShieldBroken(attacker, null);
			}
			else
			{
				actualAbsorbed = intendedAbsorb;
				CurrentStrength -= actualAbsorbed;
			}

			var hpDamage = Math.Clamp(directPassThrough + unabsorbedBase + overflowToHp, 0, totalDamage);
			if (hpDamage == 0)
				return 0;

			return Math.Clamp((int)Math.Round(hpDamage * 100.0 / totalDamage), 0, 100);
		}

		int IDamageModifier.GetDamageModifier(Actor attacker, Damage damage)
		{
			return AbsorbIncomingDamage(attacker, damage);
		}

		void OnShieldBroken(Actor attacker, int? customRespawnDuration)
		{
			if (Info.Respawn > 0)
				respawnTimer = Math.Max(1, customRespawnDuration ?? Info.RespawnRate);

			if (self == null || !self.IsInWorld)
				return;

			if (!string.IsNullOrEmpty(Info.BreakAnim) && !string.IsNullOrEmpty(Info.BreakAnimSequence)
				&& self.World.Map.Sequences.Images.Contains(Info.BreakAnim)
				&& self.World.Map.Sequences.HasSequence(Info.BreakAnim, Info.BreakAnimSequence))
			{
				var pos = self.CenterPosition;
				self.World.AddFrameEndTask(w =>
					w.Add(new SpriteEffect(pos, w, Info.BreakAnim, Info.BreakAnimSequence, Info.EffectPalette)));
			}

			if (!string.IsNullOrEmpty(Info.BreakWeapon)
				&& self.World.Map.Rules.Weapons.TryGetValue(Info.BreakWeapon.ToLowerInvariant(), out var weapon))
			{
				var pos = self.CenterPosition;
				var firer = attacker != null && !attacker.IsDead ? attacker : self;
				self.World.AddFrameEndTask(w => weapon.Impact(Target.FromPos(pos), firer));
			}
		}

		void ITick.Tick(Actor self)
		{
			if (IsTraitDisabled)
				return;

			if (CurrentStrength <= 0)
			{
				if (Info.Respawn > 0)
				{
					if (respawnTimer <= 0)
						respawnTimer = Math.Max(1, Info.RespawnRate);

					if (--respawnTimer <= 0)
					{
						CurrentStrength = Math.Min(MaxStrength, Info.Respawn);
						selfHealTimer = 0;
					}
				}

				return;
			}

			idleAnim?.Tick();

			if (Info.SelfHealing != 0 && Info.SelfHealingRate > 0)
			{
				if (++selfHealTimer >= Info.SelfHealingRate)
				{
					selfHealTimer = 0;
					ModifyStrength(Info.SelfHealing, null);
				}
			}
		}

		float ISelectionBar.GetValue() => IsTraitDisabled ? 0f : (float)CurrentStrength / MaxStrength;
		Color ISelectionBar.GetColor() => Info.BarColor;
		bool ISelectionBar.DisplayWhenEmpty => false;

		IEnumerable<IRenderable> IRender.Render(Actor self, WorldRenderer wr)
		{
			if (idleAnim == null || IsTraitDisabled || CurrentStrength <= 0 || !self.IsInWorld || self.IsDead || self.World.FogObscures(self))
				yield break;

			var pal = wr.Palette(Info.EffectPalette);
			foreach (var r in idleAnim.Render(self.CenterPosition, WVec.Zero, 1024, pal))
				yield return r;
		}

		IEnumerable<Rectangle> IRender.ScreenBounds(Actor self, WorldRenderer wr) => Array.Empty<Rectangle>();

		bool IRenderAnnotations.SpatiallyPartitionable => true;

		IEnumerable<IRenderable> IRenderAnnotations.RenderAnnotations(Actor self, WorldRenderer wr)
		{
			if (IsTraitDisabled || CurrentStrength <= 0 || !self.IsInWorld || self.IsDead)
				yield break;

			var selected = self.World.Selection.Contains(self);
			if (!selected && CurrentStrength >= MaxStrength)
				yield break;

			if (self.World.FogObscures(self))
				yield break;

			yield return new ShieldBarAnnotationRenderable(self, this, Info.BarColor, Info.Pips);
		}

		sealed class ShieldBarAnnotationRenderable : IRenderable, IFinalizedRenderable
		{
			readonly Actor actor;
			readonly PhobosShield shield;
			readonly Color color;
			readonly int pips;

			public ShieldBarAnnotationRenderable(Actor actor, PhobosShield shield, Color color, int pips)
			{
				this.actor = actor;
				this.shield = shield;
				this.color = color;
				this.pips = pips;
			}

			public WPos Pos => actor.CenterPosition;
			public int ZOffset => 10;
			public bool IsDecoration => true;
			public IRenderable WithZOffset(int offset) => this;
			public IRenderable OffsetBy(in WVec offset) => this;
			public IRenderable AsDecoration() => this;
			public IFinalizedRenderable PrepareRender(WorldRenderer wr) => this;
			public Rectangle ScreenBounds(WorldRenderer wr) => Rectangle.Empty;
			public void RenderDebugGeometry(WorldRenderer wr) { }

			public void Render(WorldRenderer wr)
			{
				if (!actor.IsInWorld || actor.IsDead || shield.CurrentStrength <= 0)
					return;

				var pos = wr.Viewport.WorldToViewPx(wr.ScreenPxPosition(actor.CenterPosition));
				var width = pips > 0 ? Math.Clamp(pips * 4, 20, 64) : 32;
				var height = 4;
				var topLeft = new float2(pos.X - width / 2f, pos.Y - 26);
				var bottomRight = topLeft + new float2(width, height);

				var cr = Game.Renderer.RgbaColorRenderer;
				cr.FillRect(topLeft - new float2(1, 1), bottomRight + new float2(1, 1), Color.FromArgb(200, 0, 0, 0));

				var frac = Math.Clamp((float)shield.CurrentStrength / shield.MaxStrength, 0f, 1f);
				var fillW = Math.Max(1f, width * frac);
				cr.FillRect(topLeft, new float2(topLeft.X + fillW, bottomRight.Y), color);
			}
		}
	}

	[Desc("Phobos Warhead modifier for Shield.Break, Shield.ModifyStrength, and Shield.Respawn.Duration.")]
	public class PhobosShieldWarhead : Warhead
	{
		[Desc("Splash radius to apply shield effects.")]
		public readonly WDist Range = new(512);

		[Desc("If true, instantly breaks any active PhobosShield on affected targets (Shield.Break).")]
		public readonly bool Break = false;

		[Desc("Direct change to shield strength: positive heals, negative drains (Shield.ModifyStrength).")]
		public readonly int ModifyStrength = 0;

		[Desc("Optional custom respawn duration override in ticks when breaking a shield (Shield.Respawn.Duration).")]
		public readonly int RespawnDuration = 0;

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			var firedBy = args.SourceActor;
			if (firedBy == null)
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

				var shield = victim.TraitOrDefault<PhobosShield>();
				if (shield == null || shield.IsTraitDisabled)
					continue;

				if (Break)
					shield.BreakShield(firedBy, RespawnDuration > 0 ? RespawnDuration : null);
				else if (ModifyStrength != 0)
					shield.ModifyStrength(ModifyStrength, firedBy);
			}
		}
	}
}
