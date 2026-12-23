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
using OpenRA.Effects;
using OpenRA.GameRules;
using OpenRA.Graphics;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits.AresPhobos
{
	[Desc("Phobos Interceptor trait: automatically intercepts and destroys incoming hostile missiles/rockets within GuardRange.")]
	public class PhobosInterceptorInfo : ConditionalTraitInfo
	{
		[Desc("Maximum interception range (Interceptor.GuardRange).")]
		public readonly WDist GuardRange = WDist.FromCells(8);

		[Desc("Minimum interception range (Interceptor.MinimumGuardRange).")]
		public readonly WDist MinimumGuardRange = WDist.Zero;

		[Desc("Ticks between interceptions.")]
		public readonly int ReloadDelay = 15;

		[Desc("Probability (0..100) that an interception attempt succeeds.")]
		public readonly int InterceptChance = 100;

		[Desc("Damage dealt to the intercepted missile actor (0 = instant kill).")]
		public readonly int InterceptDamage = 0;

		[Desc("Optional interception beam color.")]
		public readonly Color BeamColor = Color.FromArgb(120, 235, 255);

		[Desc("Target types treated as interceptable missiles/projectiles.")]
		public readonly BitSet<TargetableType> InterceptableTypes = new("Missile", "Rocket");

		public override object Create(ActorInitializer init) => new PhobosInterceptor(init.Self, this);
	}

	public class PhobosInterceptor : ConditionalTrait<PhobosInterceptorInfo>, ITick, ISync
	{
		readonly Actor self;

		[Sync]
		int reloadTicks;

		[Sync]
		public int InterceptedCount { get; private set; }

		public PhobosInterceptor(Actor self, PhobosInterceptorInfo info)
			: base(info)
		{
			this.self = self;
		}

		public bool TryInterceptActor(Actor candidate)
		{
			if (IsTraitDisabled || reloadTicks > 0 || candidate == null || candidate.IsDead || !candidate.IsInWorld)
				return false;

			if (self.Owner.RelationshipWith(candidate.Owner) != PlayerRelationship.Enemy)
				return false;

			var isMissile = candidate.TraitOrDefault<Ra2InterceptableMissile>() != null
				|| (!Info.InterceptableTypes.IsEmpty && candidate.GetEnabledTargetTypes().Overlaps(Info.InterceptableTypes));
			if (!isMissile)
				return false;

			var distSq = (candidate.CenterPosition - self.CenterPosition).HorizontalLengthSquared;
			if (distSq > Info.GuardRange.LengthSquared || distSq < Info.MinimumGuardRange.LengthSquared)
				return false;

			reloadTicks = Math.Max(1, Info.ReloadDelay);

			var chance = Math.Clamp(Info.InterceptChance, 0, 100);
			if (chance < 100 && self.World.SharedRandom.Next(100) >= chance)
				return false;

			var startPos = self.CenterPosition;
			var endPos = candidate.CenterPosition;
			self.World.AddFrameEndTask(w => w.Add(new InterceptorBeamEffect(startPos, endPos, Info.BeamColor, 6)));

			if (Info.InterceptDamage > 0 && candidate.TraitOrDefault<IHealth>() != null)
				candidate.InflictDamage(self, new Damage(Info.InterceptDamage));
			else
				candidate.Kill(self);

			InterceptedCount++;
			return true;
		}

		void ITick.Tick(Actor self)
		{
			if (reloadTicks > 0)
				reloadTicks--;

			if (IsTraitDisabled || reloadTicks > 0 || !self.IsInWorld || self.IsDead)
				return;

			var emp = self.TraitOrDefault<AresEmpDisable>();
			if (emp != null && emp.IsEmpDisabled)
				return;

			foreach (var candidate in self.World.FindActorsOnCircle(self.CenterPosition, Info.GuardRange))
			{
				if (TryInterceptActor(candidate))
					break;
			}
		}

		sealed class InterceptorBeamEffect : IEffect, IEffectAnnotation
		{
			readonly WPos start;
			readonly WPos end;
			readonly Color color;
			int remaining;

			public InterceptorBeamEffect(WPos start, WPos end, Color color, int duration)
			{
				this.start = start;
				this.end = end;
				this.color = color;
				remaining = Math.Max(1, duration);
			}

			public void Tick(World world)
			{
				if (--remaining <= 0)
					world.AddFrameEndTask(w => w.Remove(this));
			}

			public IEnumerable<IRenderable> Render(WorldRenderer wr) => Array.Empty<IRenderable>();

			public IEnumerable<IRenderable> RenderAnnotation(WorldRenderer wr)
			{
				yield return new BeamLineRenderable(start, end, color);
			}

			sealed class BeamLineRenderable : IRenderable, IFinalizedRenderable
			{
				readonly WPos start;
				readonly WPos end;
				readonly Color color;

				public BeamLineRenderable(WPos start, WPos end, Color color)
				{
					this.start = start;
					this.end = end;
					this.color = color;
				}

				public WPos Pos => start;
				public int ZOffset => 20;
				public bool IsDecoration => true;
				public IRenderable WithZOffset(int offset) => this;
				public IRenderable OffsetBy(in WVec offset) => this;
				public IRenderable AsDecoration() => this;
				public IFinalizedRenderable PrepareRender(WorldRenderer wr) => this;
				public Rectangle ScreenBounds(WorldRenderer wr) => Rectangle.Empty;
				public void RenderDebugGeometry(WorldRenderer wr) { }

				public void Render(WorldRenderer wr)
				{
					var p1 = wr.Viewport.WorldToViewPx(wr.ScreenPxPosition(start));
					var p2 = wr.Viewport.WorldToViewPx(wr.ScreenPxPosition(end));
					Game.Renderer.RgbaColorRenderer.DrawLine(p1, p2, 2f, color);
				}
			}
		}
	}

	[Desc("Phobos Crit.* extended SpreadDamageWarhead supporting Crit.Chance, Crit.ExtraDamage, Crit.Warhead, and house/target filtering.")]
	public class PhobosCritDamageWarhead : SpreadDamageWarhead
	{
		[Desc("Critical hit chance percentage (0..100, Crit.Chance).")]
		public readonly int CritChance = 0;

		[Desc("Extra damage inflicted on critical hit (Crit.ExtraDamage).")]
		public readonly int CritExtraDamage = 0;

		[WeaponReference]
		[Desc("Optional extra weapon/warhead detonated on critical hit (Crit.Warhead).")]
		public readonly string CritWeapon = null;

		[Desc("House relationships eligible for critical hits (Crit.Affects).")]
		public readonly PlayerRelationship CritAffectsHouse = PlayerRelationship.Enemy;

		[Desc("Target types eligible for critical hits. Empty = any.")]
		public readonly BitSet<TargetableType> CritAffectsTarget = default;

		protected override void InflictDamage(Actor victim, Actor firedBy, HitShape shape, WarheadArgs args)
		{
			base.InflictDamage(victim, firedBy, shape, args);

			if (CritChance <= 0 || victim == null || victim.IsDead || firedBy == null)
				return;

			var rel = firedBy.Owner.RelationshipWith(victim.Owner);
			if (!CritAffectsHouse.HasRelationship(rel))
				return;

			if (!CritAffectsTarget.IsEmpty && !victim.GetEnabledTargetTypes().Overlaps(CritAffectsTarget))
				return;

			var roll = CritChance >= 100 ? 0 : firedBy.World.SharedRandom.Next(100);
			if (roll >= CritChance)
				return;

			if (CritExtraDamage > 0)
				victim.InflictDamage(firedBy, new Damage(CritExtraDamage, DamageTypes));

			if (!string.IsNullOrEmpty(CritWeapon)
				&& firedBy.World.Map.Rules.Weapons.TryGetValue(CritWeapon.ToLowerInvariant(), out var extraWeapon))
			{
				var pos = victim.CenterPosition;
				firedBy.World.AddFrameEndTask(w => extraWeapon.Impact(Target.FromPos(pos), firedBy));
			}
		}
	}

	[Desc("Ares KillDriver=yes warhead: neutralizes vehicle crew, transferring the vehicle to Neutral and disabling it until re-crewed.")]
	public class AresKillDriverWarhead : Warhead
	{
		public readonly WDist Range = new(512);
		public readonly bool DisableNeutralizedVehicle = true;

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			var firedBy = args.SourceActor;
			if (firedBy == null)
				return;

			var neutral = firedBy.World.Players.FirstOrDefault(p => p.InternalName.Equals("Neutral", StringComparison.OrdinalIgnoreCase))
				?? firedBy.World.Players.FirstOrDefault(p => p.NonCombatant);
			if (neutral == null)
				return;

			var pos = target.CenterPosition;
			var victims = Range.Length > 0
				? firedBy.World.FindActorsOnCircle(pos, Range)
				: (target.Type == TargetType.Actor && target.Actor != null ? new[] { target.Actor } : Array.Empty<Actor>());

			foreach (var victim in victims)
			{
				if (victim == null || victim.IsDead || !victim.IsInWorld)
					continue;

				if (!IsValidAgainst(victim, firedBy))
					continue;

				if (!victim.GetEnabledTargetTypes().Contains("Vehicle"))
					continue;

				victim.ChangeOwner(neutral);
				victim.CancelActivity();
				if (DisableNeutralizedVehicle)
					victim.TraitOrDefault<AresEmpDisable>()?.ApplyEmp(int.MaxValue / 4, 0, firedBy);
			}
		}
	}

	[Desc("Ares Abductor=yes warhead: abducts valid enemy units into attacker's Cargo (or removes & rewards value).")]
	public class AresAbductorWarhead : Warhead
	{
		public readonly WDist Range = new(512);
		public readonly bool RefundCostOnAbduct = false;

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			var firedBy = args.SourceActor;
			if (firedBy == null || firedBy.IsDead)
				return;

			var pos = target.CenterPosition;
			var victims = Range.Length > 0
				? firedBy.World.FindActorsOnCircle(pos, Range)
				: (target.Type == TargetType.Actor && target.Actor != null ? new[] { target.Actor } : Array.Empty<Actor>());

			foreach (var victim in victims)
			{
				if (victim == null || victim.IsDead || !victim.IsInWorld || victim == firedBy)
					continue;

				if (!IsValidAgainst(victim, firedBy))
					continue;

				var cargo = firedBy.TraitOrDefault<Cargo>();
				var passenger = victim.TraitOrDefault<Passenger>();
				if (cargo != null && passenger != null && cargo.HasSpace(passenger.Info.Weight))
				{
					victim.World.AddFrameEndTask(w =>
					{
						if (victim.IsDead || firedBy.IsDead)
							return;
						w.Remove(victim);
						victim.ChangeOwner(firedBy.Owner);
						cargo.Load(firedBy, victim);
					});
				}
				else
				{
					if (RefundCostOnAbduct)
					{
						var val = victim.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
						if (val > 0)
							firedBy.Owner.PlayerActor.TraitOrDefault<PlayerResources>()?.GiveCash(val);
					}

					victim.World.AddFrameEndTask(w =>
					{
						if (!victim.IsDead)
							victim.Dispose();
					});
				}

				break;
			}
		}
	}

	[Desc("Ares Hijacker warhead: hijacks/captures an enemy vehicle for the attacker's player.")]
	public class AresHijackerWarhead : Warhead
	{
		public readonly WDist Range = new(512);
		public readonly bool ConsumeAttacker = true;

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			var firedBy = args.SourceActor;
			if (firedBy == null || firedBy.IsDead)
				return;

			var pos = target.CenterPosition;
			var victims = Range.Length > 0
				? firedBy.World.FindActorsOnCircle(pos, Range)
				: (target.Type == TargetType.Actor && target.Actor != null ? new[] { target.Actor } : Array.Empty<Actor>());

			foreach (var victim in victims)
			{
				if (victim == null || victim.IsDead || !victim.IsInWorld || victim == firedBy)
					continue;

				if (!IsValidAgainst(victim, firedBy))
					continue;

				if (!victim.GetEnabledTargetTypes().Contains("Vehicle"))
					continue;

				victim.ChangeOwner(firedBy.Owner);
				victim.CancelActivity();
				victim.TraitOrDefault<AresEmpDisable>()?.ApplyEmp(-100000);

				if (ConsumeAttacker && !firedBy.IsDead)
					firedBy.World.AddFrameEndTask(w => { if (!firedBy.IsDead) firedBy.Dispose(); });

				break;
			}
		}
	}

	[Desc("Ares ReverseEngineersVictims=yes trait: killing an enemy unit unlocks 'reverse.<actorName>' prerequisite for the attacker's player.")]
	public class AresReverseEngineerInfo : TraitInfo
	{
		[Desc("Prefix for granted tech-tree prerequisites (default 'reverse.').")]
		public readonly string PrerequisitePrefix = "reverse.";

		public override object Create(ActorInitializer init) => new AresReverseEngineer(this);
	}

	public class AresReverseEngineer : INotifyAppliedDamage, ITechTreePrerequisite
	{
		readonly AresReverseEngineerInfo info;
		readonly HashSet<string> unlocked = new(StringComparer.OrdinalIgnoreCase);

		public IEnumerable<string> ProvidesPrerequisites => unlocked;

		public AresReverseEngineer(AresReverseEngineerInfo info)
		{
			this.info = info;
		}

		public void RecordVictim(Actor self, string victimActorName)
		{
			if (string.IsNullOrWhiteSpace(victimActorName))
				return;

			var prereq = info.PrerequisitePrefix + victimActorName.Trim().ToLowerInvariant();
			if (unlocked.Add(prereq))
				self.Owner?.PlayerActor?.TraitOrDefault<TechTree>()?.ActorChanged(self);
		}

		void INotifyAppliedDamage.AppliedDamage(Actor self, Actor damaged, AttackInfo e)
		{
			if (damaged == null || e.DamageState != DamageState.Dead)
				return;

			if (self.Owner.RelationshipWith(damaged.Owner) == PlayerRelationship.Enemy)
				RecordVictim(self, damaged.Info.Name);
		}
	}

	[Desc("Ares ConvertsTo / Convert.* trait: transforms an actor into another actor type on water/land transition or damage threshold.")]
	public class AresConvertsToInfo : ConditionalTraitInfo
	{
		[Desc("Actor ID to convert into when entering water (Convert.Water).")]
		public readonly string ConvertWater = null;

		[Desc("Actor ID to convert into when entering land (Convert.Land).")]
		public readonly string ConvertLand = null;

		[Desc("Actor ID to convert into when HP drops to or below DamageThresholdPercent (Convert.Damage / ConvertsTo).")]
		public readonly string ConvertOnDamage = null;

		[Desc("HP percentage threshold (1..100) for ConvertOnDamage.")]
		public readonly int DamageThresholdPercent = 50;

		public override object Create(ActorInitializer init) => new AresConvertsTo(init.Self, this);
	}

	public class AresConvertsTo : ConditionalTrait<AresConvertsToInfo>, ITick, INotifyDamage
	{
		readonly Actor self;
		bool converting;

		public AresConvertsTo(Actor self, AresConvertsToInfo info)
			: base(info)
		{
			this.self = self;
		}

		public bool TriggerConvert(string targetActorType)
		{
			if (converting || IsTraitDisabled || string.IsNullOrWhiteSpace(targetActorType) || self.IsDead || !self.IsInWorld)
				return false;

			var norm = targetActorType.Trim().ToLowerInvariant();
			if (norm.Equals(self.Info.Name, StringComparison.OrdinalIgnoreCase))
				return false;

			if (!self.World.Map.Rules.Actors.ContainsKey(norm))
				return false;

			converting = true;
			var owner = self.Owner;
			var cell = self.Location;
			var facing = self.TraitOrDefault<IFacing>()?.Facing ?? WAngle.FromFacing(128);
			var health = self.TraitOrDefault<IHealth>();
			var hpPct = health != null && health.MaxHP > 0 ? Math.Clamp((int)(health.HP * 100L / health.MaxHP), 1, 100) : 100;

			self.World.AddFrameEndTask(w =>
			{
				if (self.IsDead)
					return;

				self.Dispose();
				w.CreateActor(norm, new TypeDictionary
				{
					new OwnerInit(owner),
					new LocationInit(cell),
					new FacingInit(facing),
					new HealthInit(hpPct)
				});
			});

			return true;
		}

		void INotifyDamage.Damaged(Actor self, AttackInfo e)
		{
			if (converting || IsTraitDisabled || string.IsNullOrEmpty(Info.ConvertOnDamage))
				return;

			var health = self.TraitOrDefault<IHealth>();
			if (health == null || health.IsDead || health.MaxHP <= 0)
				return;

			var pct = (int)(health.HP * 100L / health.MaxHP);
			if (pct <= Info.DamageThresholdPercent)
				TriggerConvert(Info.ConvertOnDamage);
		}

		void ITick.Tick(Actor self)
		{
			if (converting || IsTraitDisabled || !self.IsInWorld || self.IsDead)
				return;

			if (string.IsNullOrEmpty(Info.ConvertWater) && string.IsNullOrEmpty(Info.ConvertLand))
				return;

			var tileType = self.World.Map.GetTerrainInfo(self.Location).Type;
			var isWater = string.Equals(tileType, "Water", StringComparison.OrdinalIgnoreCase);

			if (isWater && !string.IsNullOrEmpty(Info.ConvertWater))
				TriggerConvert(Info.ConvertWater);
			else if (!isWater && !string.IsNullOrEmpty(Info.ConvertLand))
				TriggerConvert(Info.ConvertLand);
		}
	}
}
