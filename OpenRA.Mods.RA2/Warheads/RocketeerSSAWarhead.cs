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
		static JumpjetPosition Position(Actor actor) { return actor.TraitOrDefault<Rocketeer>()?.HostPosition ?? Rocketeer.FromWorld(actor.CenterPosition); }
		protected override void DoImpact(WPos pos, Actor firedBy, WarheadArgs args)
		{
			if (!firedBy.Info.HasTraitInfo<RocketeerInfo>()) throw new InvalidOperationException("Only Rocketeer may fire RocketeerSSA.");
			var world = firedBy.World;
			var origin = args is RocketeerShotArgs shot ? shot.NativeImpact : Rocketeer.FromWorld(pos);
			var cell = Rocketeer.HostCell(world, origin);
			var floor = Rocketeer.FromWorld(world.Map.CenterOfCell(cell)).Z;
			var hits = new List<(Actor Victim, int Distance)>();
			var curtain = false;
			if (origin.Z > floor)
				foreach (var victim in RocketeerAirTracker.For(world).Query(cell, 0))
					if (Eligible(victim) && NativeRocketeerDamage.ImpactDistance(origin, Position(victim), origin, 1, false) == 0)
					{
						hits.Add((victim, 0));
						curtain |= victim.IsConditionActive("invulnerability");
					}
			var upper = (JumpjetBridgeMap.For(world).Flags(cell) & 0x100) != 0 && origin.Z > floor + 208;
			var query = upper ? new CPos(cell.X, cell.Y, CustomMovementLayerType.ElevatedBridge) : cell;
			var center = Rocketeer.FromWorld(world.Map.CenterOfCell(cell));
			var ground = world.ActorMap.GetActorsAt(query).ToList();
			bool Building(Actor victim) { return profiles.TryGetValue(victim.Info, out var profile) && profile.Kind == 6; }
			// Native0x473B30 prepends units and appends buildings; ActorMap prepends both.
			foreach (var victim in ground.Where(v => !Building(v)).Concat(ground.Where(Building).Reverse()))
				if (victim != firedBy && Eligible(victim) && profiles.TryGetValue(victim.Info, out var profile))
				{
					var distance = NativeRocketeerDamage.ImpactDistance(origin, Position(victim), center, profile.Kind, false);
					// a nearby Iron Curtain restricts receivers even outside the zero-radius hit.
					curtain |= distance < 85 && victim.IsConditionActive("invulnerability");
					hits.Add((victim, distance));
				}

			// Mod bridges have empty footprints: only the explicitly selected mapped target supplements cell contents.
			var directed = args.WeaponTarget.Type == TargetType.Actor ? args.WeaponTarget.Actor : null;
			if (directed != null && mapped.Contains(directed.Info) && !ground.Contains(directed) && Eligible(directed))
			{
				var distance = NativeRocketeerDamage.ImpactDistance(origin, Position(directed), center, 6, false);
				if (distance == 0) hits.Add((directed, distance));
				curtain |= distance < 85 && directed.IsConditionActive("invulnerability");
			}

			var raw = args is RocketeerShotArgs captured ? captured.OriginalDamage : CaptureOriginalDamage(Damage, firedBy);
			var sourceHandicap = args is RocketeerShotArgs snapshot ? snapshot.SourceHandicap : SourceHandicapCompatibility(firedBy);
			// DamageArea snapshots every victim before calling any receiver/death notification.
			foreach (var hit in hits)
			{
				var victim = hit.Victim;
				if (!Eligible(victim) || !profiles.TryGetValue(victim.Info, out var profile)) continue;
				if (curtain && !victim.IsConditionActive("invulnerability")) continue;
				// Original0x47EA40 reads airborne state after earlier receiver callbacks.
				var distance = profile.Kind == 2 && RocketeerTargetRules.InAir(victim) ? hit.Distance / 2 : hit.Distance;
				if (distance > 0) continue;
				var damage = new Damage(raw, DamageTypes);
				var prone = victim.TraitsImplementing<TakeCover>().Any(t => ((IDamageModifier)t).GetDamageModifier(firedBy, damage) != 100);
				var level = victim.TraitOrDefault<GainsExperience>()?.Level ?? 0;
				var stronger = level >= 1 && (profile.VeteranStronger || level >= 2 && profile.EliteStronger);
				var amount = NativeRocketeerDamage.ApplyProne(raw, prone);
				amount = NativeRocketeerDamage.ApplyDefense(amount, 1, victim.IsConditionActive("crate-damage") ? 1.5 : 1, stronger);
				amount = NativeRocketeerDamage.ApplyVerses(amount, profile.Armor);
				amount = ApplyHandicapCompatibility(amount, sourceHandicap, firedBy, victim);
				amount = ApplyImmunityCompatibility(amount, firedBy, victim, damage);
				victim.Trait<IHealth>().InflictDamage(victim, firedBy, new Damage(amount, DamageTypes), true);
			}
			bool Eligible(Actor victim)
			{
				return victim.IsInWorld && !victim.IsDead && !victim.Disposed
					&& (!mapped.Contains(victim.Info) || !victim.Owner.NonCombatant && firedBy.Owner.RelationshipWith(victim.Owner) == PlayerRelationship.Enemy)
					&& (victim == firedBy ? IsValidTarget(victim.GetEnabledTargetTypes()) : IsValidAgainst(victim, firedBy));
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
			var source = firedBy.TraitsImplementing<HandicapFirepowerMultiplier>().SingleOrDefault();
			return source == null ? 100 : ((IFirepowerModifier)source).GetFirepowerModifier();
		}
		internal static int ApplyHandicapCompatibility(int amount, Actor firedBy, Actor victim) { return ApplyHandicapCompatibility(amount, SourceHandicapCompatibility(firedBy), firedBy, victim); }
		static int ApplyHandicapCompatibility(int amount, int sourceHandicap, Actor firedBy, Actor victim)
		{
			var receiver = victim.TraitsImplementing<HandicapDamageMultiplier>().Select(m => ((IDamageModifier)m).GetDamageModifier(firedBy, null));
			return Util.ApplyPercentageModifiers(amount, receiver.Prepend(sourceHandicap));
		}
		internal static int ApplyImmunityCompatibility(int amount, Actor firedBy, Actor victim, Damage damage)
		{
			var immune = victim.TraitsImplementing<IDamageModifier>().Concat(victim.Owner.PlayerActor.TraitsImplementing<IDamageModifier>())
				.Any(m => m.GetDamageModifier(firedBy, damage) == 0);
			return immune ? 0 : amount;
		}
	}
}
