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
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Mods.RA2.Projectiles;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Warheads
{
	[Desc("Original Rocketeer SSA arithmetic and zero-spread collection; host Handicap/immunity are separate compatibility factors.")]
	public sealed class RocketeerSSAWarhead : DamageWarhead, IRulesetLoaded<WeaponInfo>
	{
		readonly struct Profile
		{
			internal readonly int Kind, Armor;
			internal readonly bool VeteranStronger, EliteStronger;
			internal Profile(int kind, int armor, bool veteran, bool elite) { Kind = kind; Armor = armor; VeteranStronger = veteran; EliteStronger = elite; }
		}
		readonly Dictionary<ActorInfo, Profile> profiles = new();
		readonly HashSet<ActorInfo> mapped = new();

		[ThreadStatic]
		static List<Actor> scratchGround;

		struct AirHitVisitor : RocketeerAirTracker.IAirVisitor
		{
			public RocketeerSSAWarhead Warhead;
			public Actor FiredBy;
			public JumpjetPosition Origin;
			public WPos OriginWorld;
			public List<(Actor Victim, int Distance)> Hits;
			public bool Curtain;

			public void Visit(Actor victim)
			{
				if (!victim.IsInWorld || victim.IsDead || victim.Disposed)
					return;

				var pos = victim.CenterPosition;
				var dx = pos.X - OriginWorld.X;
				if (dx > 64 || dx < -64)
					return;
				var dy = pos.Y - OriginWorld.Y;
				if (dy > 64 || dy < -64)
					return;

				if (NativeRocketeerDamage.ImpactDistance(Origin, Position(victim), Origin, 1, false) == 0 && Warhead.Eligible(victim, FiredBy))
				{
					Hits.Add((victim, 0));
					Curtain |= victim.IsConditionActive("invulnerability");
				}
			}
		}

		struct TakeCoverProneVisitor : ITraitVisitor<TakeCover>
		{
			public Actor FiredBy;
			public Damage Damage;
			public bool Prone;

			public bool Visit(TakeCover t)
			{
				if (((IDamageModifier)t).GetDamageModifier(FiredBy, Damage) != 100)
				{
					Prone = true;
					return false;
				}

				return true;
			}
		}

		struct HandicapDamageVisitor : ITraitVisitor<HandicapDamageMultiplier>
		{
			public Actor FiredBy;
			public decimal Scaled;

			public bool Visit(HandicapDamageMultiplier m)
			{
				Scaled *= ((IDamageModifier)m).GetDamageModifier(FiredBy, null) / 100m;
				return true;
			}
		}

		struct ImmunityVisitor : ITraitVisitor<IDamageModifier>
		{
			public Actor FiredBy;
			public Damage Damage;
			public bool Immune;

			public bool Visit(IDamageModifier m)
			{
				if (m.GetDamageModifier(FiredBy, Damage) == 0)
				{
					Immune = true;
					return false;
				}

				return true;
			}
		}
		void IRulesetLoaded<WeaponInfo>.RulesetLoaded(Ruleset rules, WeaponInfo weapon)
		{
			if (!ReferenceEquals(weapon, rules.Weapons["20mm"]) && !ReferenceEquals(weapon, rules.Weapons["20mme"])) throw new YamlException("RocketeerSSA is restricted to20mm/20mmE.");
			var native = RocketeerTargetRules.For(Game.ModData);
			var armors = new[] { "none", "flak", "plate", "light", "medium", "heavy", "wood", "steel", "concrete", "special_1", "special_2" };
			foreach (var (list, kind) in new[] { ("VehicleTypes", 1), ("AircraftTypes", 2), ("BuildingTypes", 6), ("InfantryTypes", 15) })
				foreach (var entry in native.Section(list))
				{
					if (!rules.Actors.TryGetValue(entry.Value.ToLowerInvariant(), out var actor) || !actor.HasTraitInfo<IHealthInfo>()) continue;
					var type = native.Section(entry.Value);
					var armor = Array.FindIndex(armors, a => string.Equals(a, type.GetValue("Armor", "none"), StringComparison.OrdinalIgnoreCase));
					bool Strong(string key) { return type.GetValue(key, "").Split(',').Any(a => string.Equals(a.Trim(), "STRONGER", StringComparison.OrdinalIgnoreCase)); }
					if (armor < 0) throw new YamlException("Unknown native Rocketeer victim armor: " + actor.Name);
					profiles[actor] = new Profile(kind, armor, Strong("VeteranAbilities"), Strong("EliteAbilities"));
				}
			foreach (var source in rules.Actors.Values.Where(a => a.HasTraitInfo<RocketeerNativeTargetsInfo>()))
				foreach (var actor in source.TraitInfo<RocketeerNativeTargetsInfo>().AdditionalBuildings(rules))
				{
					var armor = Array.FindIndex(armors, a => string.Equals(a, actor.TraitInfo<ArmorInfo>().Type, StringComparison.OrdinalIgnoreCase));
					if (armor < 0) throw new YamlException("Unknown mapped Rocketeer victim armor: " + actor.Name);
					profiles[actor] = new Profile(6, armor, false, false);
					mapped.Add(actor);
				}
		}
		public override void DoImpact(in Target target, WarheadArgs args)
		{
			if (target.Type != TargetType.Invalid) DoImpact(target.CenterPosition, args.SourceActor, args);
		}
		static JumpjetPosition Position(Actor actor)
		{
			if (actor.Info.HasTraitInfo<RocketeerInfo>())
			{
				var r = actor.TraitOrDefault<Rocketeer>();
				if (r != null)
					return r.HostPosition;
			}

			return Rocketeer.FromWorld(actor.CenterPosition);
		}

		bool Eligible(Actor victim, Actor firedBy)
		{
			return victim.IsInWorld && !victim.IsDead && !victim.Disposed
				&& (!mapped.Contains(victim.Info) || (!victim.Owner.NonCombatant && firedBy.Owner.RelationshipWith(victim.Owner) == PlayerRelationship.Enemy))
				&& (victim == firedBy ? IsValidTarget(victim.GetEnabledTargetTypes()) : IsValidAgainst(victim, firedBy));
		}

		protected override void DoImpact(WPos pos, Actor firedBy, WarheadArgs args)
		{
			if (!firedBy.Info.HasTraitInfo<RocketeerInfo>()) throw new InvalidOperationException("Only Rocketeer may fire RocketeerSSA.");
			var world = firedBy.World;
			var origin = args is RocketeerShotArgs shot ? shot.NativeImpact : Rocketeer.FromWorld(pos);
			var cell = Rocketeer.HostCell(world, origin);
			var floor = Rocketeer.FromWorld(world.Map.CenterOfCell(cell)).Z;
			var hits = new List<(Actor Victim, int Distance)>(4);
			var curtain = false;
			if (origin.Z > floor)
			{
				var visitor = new AirHitVisitor
				{
					Warhead = this,
					FiredBy = firedBy,
					Origin = origin,
					OriginWorld = Rocketeer.ToWorld(origin),
					Hits = hits,
					Curtain = false
				};
				RocketeerAirTracker.For(world).VisitQuery(cell, 0, ref visitor);
				curtain |= visitor.Curtain;
			}

			var upper = (JumpjetBridgeMap.For(world).Flags(cell) & 0x100) != 0 && origin.Z > floor + 208;
			var query = upper ? new CPos(cell.X, cell.Y, CustomMovementLayerType.ElevatedBridge) : cell;
			var center = Rocketeer.FromWorld(world.Map.CenterOfCell(cell));
			var ground = scratchGround ??= new List<Actor>(8);
			ground.Clear();
			if (world.ActorMap.AnyActorsAt(query))
			{
				foreach (var a in world.ActorMap.GetActorsAt(query))
					ground.Add(a);
			}

			// Classic cell occupancy prepends units and appends buildings; ActorMap prepends both.
			for (var i = 0; i < ground.Count; i++)
			{
				var victim = ground[i];
				if (victim == firedBy || !profiles.TryGetValue(victim.Info, out var profile) || profile.Kind == 6)
					continue;
				if (!Eligible(victim, firedBy))
					continue;

				var distance = NativeRocketeerDamage.ImpactDistance(origin, Position(victim), center, profile.Kind, false);
				// a nearby Iron Curtain restricts receivers even outside the zero-radius hit.
				curtain |= distance < 85 && victim.IsConditionActive("invulnerability");
				hits.Add((victim, distance));
			}

			for (var i = ground.Count - 1; i >= 0; i--)
			{
				var victim = ground[i];
				if (victim == firedBy || !profiles.TryGetValue(victim.Info, out var profile) || profile.Kind != 6)
					continue;
				if (!Eligible(victim, firedBy))
					continue;

				var distance = NativeRocketeerDamage.ImpactDistance(origin, Position(victim), center, profile.Kind, false);
				curtain |= distance < 85 && victim.IsConditionActive("invulnerability");
				hits.Add((victim, distance));
			}

			// Mod bridges have empty footprints: only the explicitly selected mapped target supplements cell contents.
			var directed = args.WeaponTarget.Type == TargetType.Actor ? args.WeaponTarget.Actor : null;
			if (directed != null && mapped.Contains(directed.Info) && !ground.Contains(directed) && Eligible(directed, firedBy))
			{
				var distance = NativeRocketeerDamage.ImpactDistance(origin, Position(directed), center, 6, false);
				if (distance == 0) hits.Add((directed, distance));
				curtain |= distance < 85 && directed.IsConditionActive("invulnerability");
			}

			ground.Clear();

			if (hits.Count == 0)
				return;

			var raw = args is RocketeerShotArgs captured ? captured.OriginalDamage : CaptureOriginalDamage(Damage, firedBy);
			var sourceHandicap = args is RocketeerShotArgs snapshot ? snapshot.SourceHandicap : SourceHandicapCompatibility(firedBy);
			// DamageArea snapshots every victim before calling any receiver/death notification.
			for (var i = 0; i < hits.Count; i++)
			{
				var hit = hits[i];
				var victim = hit.Victim;
				if (!Eligible(victim, firedBy) || !profiles.TryGetValue(victim.Info, out var profile)) continue;
				if (curtain && !victim.IsConditionActive("invulnerability")) continue;
				// Re-read airborne state after earlier receiver callbacks.
				var distance = profile.Kind == 2 && RocketeerTargetRules.InAir(victim) ? hit.Distance / 2 : hit.Distance;
				if (distance > 0) continue;
				var damage = new Damage(raw, DamageTypes);
				var proneVisitor = new TakeCoverProneVisitor { FiredBy = firedBy, Damage = damage };
				victim.VisitTraits<TakeCover, TakeCoverProneVisitor>(ref proneVisitor);
				var level = victim.TraitOrDefault<GainsExperience>()?.Level ?? 0;
				var stronger = level >= 1 && (profile.VeteranStronger || (level >= 2 && profile.EliteStronger));
				var amount = NativeRocketeerDamage.ApplyProne(raw, proneVisitor.Prone);
				amount = NativeRocketeerDamage.ApplyDefense(amount, 1, victim.IsConditionActive("crate-damage") ? 1.5 : 1, stronger);
				amount = NativeRocketeerDamage.ApplyVerses(amount, profile.Armor);
				amount = ApplyHandicapCompatibility(amount, sourceHandicap, firedBy, victim);
				amount = ApplyImmunityCompatibility(amount, firedBy, victim, damage);
				victim.Trait<IHealth>().InflictDamage(victim, firedBy, new Damage(amount, DamageTypes), true);
			}
		}
		// User-selected mod factors, applied only after the complete original Prone/defense/STRONGER/Verses chain.
		internal static int CaptureOriginalDamage(int damage, Actor firedBy)
		{
			var ranked = firedBy.IsConditionActive("rank-veteran") || firedBy.IsConditionActive("rank-elite");
			return NativeRocketeerDamage.ApplyFirepower(damage, 1, firedBy.IsConditionActive("crate-firepower") ? 2 : 1, ranked);
		}
		internal static int SourceHandicapCompatibility(Actor firedBy)
		{
			var source = firedBy.TraitOrDefault<HandicapFirepowerMultiplier>();
			return source == null ? 100 : ((IFirepowerModifier)source).GetFirepowerModifier();
		}
		internal static int ApplyHandicapCompatibility(int amount, Actor firedBy, Actor victim) { return ApplyHandicapCompatibility(amount, SourceHandicapCompatibility(firedBy), firedBy, victim); }
		static int ApplyHandicapCompatibility(int amount, int sourceHandicap, Actor firedBy, Actor victim)
		{
			var visitor = new HandicapDamageVisitor { FiredBy = firedBy, Scaled = (decimal)amount * (sourceHandicap / 100m) };
			victim.VisitTraits<HandicapDamageMultiplier, HandicapDamageVisitor>(ref visitor);
			return (int)visitor.Scaled;
		}
		internal static int ApplyImmunityCompatibility(int amount, Actor firedBy, Actor victim, Damage damage)
		{
			var visitor = new ImmunityVisitor { FiredBy = firedBy, Damage = damage };
			victim.VisitTraits<IDamageModifier, ImmunityVisitor>(ref visitor);
			if (visitor.Immune)
				return 0;
			victim.Owner.PlayerActor.VisitTraits<IDamageModifier, ImmunityVisitor>(ref visitor);
			return visitor.Immune ? 0 : amount;
		}
	}
}
