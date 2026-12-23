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
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Warheads;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Traits;
using OpenRA.Primitives;

namespace OpenRA.Mods.RA2.Warheads
{
	[Desc("RA2 1.006 cell collection and damage calculation.")]
	public sealed class Ra2AreaDamageWarhead : SpreadDamageWarhead
	{
		public readonly bool Nuclear = false;
		public readonly float CellSpread = 0;
		public readonly float PercentAtMax = 0;
		public readonly int[] ArmorPercentages = Array.Empty<int>();
		public readonly bool Psychic = false;
		public readonly bool DestroysOre = false;

		static readonly int[] CellCounts = { 1, 9, 21, 37, 61, 89, 121, 161, 205, 253, 309 };

		public override void DoImpact(in Target target, WarheadArgs args)
		{
			if (target.Type != TargetType.Invalid)
				DoImpact(target.CenterPosition, args.SourceActor, args);
		}

		static bool IsRankDamageMultiplier(IDamageModifier m)
		{
			if (m is DamageMultiplier multiplier && multiplier.Info.RequiresCondition != null)
			{
				foreach (var v in multiplier.Info.RequiresCondition.Variables)
					if (v == "rank-veteran" || v == "rank-elite")
						return true;
			}

			return false;
		}

		internal static int DefendedRaw(Actor victim, Actor firedBy, int raw, BitSet<DamageType> damageTypes)
		{
			var level = victim.TraitOrDefault<GainsExperience>()?.Level ?? 0;
			var damage = new Damage(raw, damageTypes);
			var scaled = (decimal)raw;
			foreach (var m in victim.TraitsImplementing<IDamageModifier>())
			{
				if (IsRankDamageMultiplier(m))
					continue;

				var p = m.GetDamageModifier(firedBy, damage);
				if (p == 0)
					return 0;

				scaled *= p / 100m;
			}

			foreach (var m in victim.Owner.PlayerActor.TraitsImplementing<IDamageModifier>())
			{
				if (IsRankDamageMultiplier(m))
					continue;

				var p = m.GetDamageModifier(firedBy, damage);
				if (p == 0)
					return 0;

				scaled *= p / 100m;
			}

			raw = (int)scaled;
			if (Ra2SuperweaponTargets.Stronger(victim.Info.Name, level))
				raw = (int)(raw / 1.5);

			return Math.Max(raw, 1);
		}

		static int Distance(JumpjetPosition a, JumpjetPosition b)
		{
			var x = (double)a.X - b.X;
			var y = (double)a.Y - b.Y;
			var z = (double)a.Z - b.Z;
			return (int)JumpjetMath.Sqrt(x * x + y * y + z * z);
		}

		protected override void DoImpact(WPos pos, Actor firedBy, WarheadArgs args)
		{
			var world = firedBy.World;
			var origin = Rocketeer.FromWorld(pos);
			var center = new CPos(origin.X / 256, origin.Y / 256);
			var customSpread = CellSpread > 0;
			var radius = customSpread ? (int)(CellSpread * 256) : Nuclear ? 2560 : 512;
			var count = customSpread ? CellCounts[Math.Clamp((int)(CellSpread + .99), 0, CellCounts.Length - 1)] : Nuclear ? 309 : 21;
			var baseDamage = customSpread ? OpenRA.Mods.Common.Util.ApplyPercentageModifiers(Damage, args.DamageModifiers) : Damage;
			var nativeRules = Psychic ? RocketeerTargetRules.For(Game.ModData) : null;
			var resources = DestroysOre ? world.WorldActor.Trait<IResourceLayer>() : null;
			var floor = Rocketeer.FromWorld(world.Map.CenterOfCell(center)).Z;
			var upper = (JumpjetBridgeMap.For(world).Flags(center) & 0x100) != 0 && origin.Z > floor + 208;
			var hits = new List<(Actor Actor, int Distance)>();

			if (origin.Z > floor)
			{
				foreach (var victim in world.Actors)
				{
					if (!victim.IsInWorld || victim.IsDead || !IsValidAgainst(victim, firedBy) ||
						(!victim.Info.HasTraitInfo<AircraftInfo>() && !victim.Info.HasTraitInfo<RocketeerInfo>()))
						continue;
					// Landed actors already belong to a ground cell list.
					if (world.ActorMap.GetActorsAt(victim.Location).Contains(victim))
						continue;
					var distance = Distance(origin, Rocketeer.FromWorld(victim.CenterPosition));
					if (distance <= radius)
						Add(victim, distance);
				}
			}


			// Match DamageArea's snapshot: death callbacks must not change later collection.
			for (var i = 0; i < count; i++)
			{
				var offset = Ra2SuperweaponTargets.Cells[i];
				var cell = new CPos(center.X + offset.X, center.Y + offset.Y);
				if (!world.Map.Contains(cell))
					continue;

				if (resources != null && baseDamage >= 10)
				{
					var resource = resources.GetResource(cell);
					if (resource.Type != null)
						resources.RemoveResource(resource.Type, cell, baseDamage / 10);
				}

				var query = upper ? new CPos(cell.X, cell.Y, CustomMovementLayerType.ElevatedBridge) : cell;
				foreach (var victim in world.ActorMap.GetActorsAt(query))
				{
					if (!victim.IsInWorld || victim.IsDead || !IsValidAgainst(victim, firedBy))
						continue;

					int distance;
					if (victim.Info.HasTraitInfo<BuildingInfo>())
					{
						var cellCenter = Rocketeer.FromWorld(world.Map.CenterOfCell(cell));
						distance = Distance(origin, cellCenter);
						if (i == 0)
							distance = Math.Abs(origin.Z - cellCenter.Z) > 208 ? distance - 208 : 0;
					}
					else
						distance = Distance(origin, Rocketeer.FromWorld(victim.CenterPosition));

					Add(victim, distance);
				}
			}


			foreach (var hit in hits)
			{
				var victim = hit.Actor;
				if (victim.IsDead || victim.Disposed || !victim.IsInWorld)
					continue;
				if (Psychic && RocketeerTargetRules.GetBool(nativeRules.Type(victim), "ImmuneToPsionics", false))
					continue;
				Armor armor = null;
				foreach (var a in victim.TraitsImplementing<Armor>())
				{
					if (!a.IsTraitDisabled)
					{
						if (armor != null)
							throw new InvalidOperationException("Sequence contains more than one matching element");
						armor = a;
					}
				}

				if (armor == null)
					continue;
				var armorIndex = Ra2SuperweaponTargets.Armor(victim.Info.Name, armor.Info.Type);
				var raw = DefendedRaw(victim, firedBy, baseDamage, DamageTypes);
				if (raw == 0) continue;
				var amount = customSpread
					? Ra2SuperweaponRules.Damage(raw, hit.Distance, radius, PercentAtMax,
						armorIndex < ArmorPercentages.Length ? ApocalypseMissileMath.Multiply(ArmorPercentages[armorIndex], .01) : 1)
					: Ra2SuperweaponRules.Damage(Nuclear, raw, hit.Distance, armorIndex);
				if (customSpread && amount == 0)
					continue;
				victim.Trait<IHealth>().InflictDamage(victim, firedBy, new Damage(amount, DamageTypes), true);
			}

			void Add(Actor victim, int distance)
			{
				if (Ra2SuperweaponTargets.IsAircraft(victim.Info.Name))
				{
					var p = Rocketeer.FromWorld(victim.CenterPosition);
					var ground = Rocketeer.FromWorld(world.Map.CenterOfCell(victim.Location)).Z;
					if (p.Z - ground >= 208)
						distance /= 2;
				}
				if (distance <= radius)
					hits.Add((victim, distance));
			}
		}
	}
}
