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

		struct DamageModifierVisitor : ITraitVisitor<IDamageModifier>
		{
			public Actor FiredBy;
			public Damage Damage;
			public decimal Scaled;
			public bool Zeroed;

			public bool Visit(IDamageModifier m)
			{
				if (IsRankDamageMultiplier(m))
					return true;

				var p = m.GetDamageModifier(FiredBy, Damage);
				if (p == 0)
				{
					Zeroed = true;
					return false;
				}

				Scaled *= p / 100m;
				return true;
			}
		}

		struct SingleArmorVisitor : ITraitVisitor<Armor>
		{
			public Armor ActiveArmor;

			public bool Visit(Armor a)
			{
				if (!a.IsTraitDisabled)
				{
					if (ActiveArmor != null)
						throw new InvalidOperationException("Sequence contains more than one matching element");
					ActiveArmor = a;
				}

				return true;
			}
		}

		struct AirAreaDamageVisitor : ActorMap.IActorVisitor
		{
			public Ra2AreaDamageWarhead Warhead;
			public World World;
			public Actor FiredBy;
			public JumpjetPosition Origin;
			public int Radius;
			public List<(Actor Actor, int Distance)> Hits;

			public void Visit(Actor victim)
			{
				if (!victim.IsInWorld || victim.IsDead)
					return;
				if (!victim.Info.HasTraitInfo<AircraftInfo>() && !victim.Info.HasTraitInfo<RocketeerInfo>())
					return;
				if (!Warhead.IsValidAgainst(victim, FiredBy))
					return;
				if (ContainsActorAt(World.ActorMap, victim.Location, victim))
					return;
				var distance = Distance(Origin, Rocketeer.FromWorld(victim.CenterPosition));
				if (distance <= Radius)
					AddHit(World, Hits, victim, distance, Radius);
			}
		}

		static bool ContainsActorAt(IActorMap actorMap, CPos cell, Actor target)
		{
			if (!actorMap.AnyActorsAt(cell))
				return false;

			foreach (var a in actorMap.GetActorsAt(cell))
				if (a == target)
					return true;

			return false;
		}

		static void AddHit(World world, List<(Actor Actor, int Distance)> hits, Actor victim, int distance, int radius)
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

		internal static int DefendedRaw(Actor victim, Actor firedBy, int raw, BitSet<DamageType> damageTypes)
		{
			var level = victim.TraitOrDefault<GainsExperience>()?.Level ?? 0;
			var damage = new Damage(raw, damageTypes);
			var visitor = new DamageModifierVisitor { FiredBy = firedBy, Damage = damage, Scaled = raw };
			victim.VisitTraits<IDamageModifier, DamageModifierVisitor>(ref visitor);
			if (visitor.Zeroed)
				return 0;

			victim.Owner.PlayerActor.VisitTraits<IDamageModifier, DamageModifierVisitor>(ref visitor);
			if (visitor.Zeroed)
				return 0;

			raw = (int)visitor.Scaled;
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
				if (world.ActorMap is ActorMap am)
				{
					var airVisitor = new AirAreaDamageVisitor
					{
						Warhead = this,
						World = world,
						FiredBy = firedBy,
						Origin = origin,
						Radius = radius,
						Hits = hits
					};
					am.VisitActorsInCircle(pos, new WDist(radius * 4 + 1024), ref airVisitor);
					if (hits.Count > 1)
						hits.Sort((a, b) => a.Actor.ActorID.CompareTo(b.Actor.ActorID));
				}
				else
				{
					foreach (var victim in world.Actors)
					{
						if (!victim.IsInWorld || victim.IsDead || !IsValidAgainst(victim, firedBy) ||
							(!victim.Info.HasTraitInfo<AircraftInfo>() && !victim.Info.HasTraitInfo<RocketeerInfo>()))
							continue;
						// Landed actors already belong to a ground cell list.
						if (ContainsActorAt(world.ActorMap, victim.Location, victim))
							continue;
						var distance = Distance(origin, Rocketeer.FromWorld(victim.CenterPosition));
						if (distance <= radius)
							AddHit(world, hits, victim, distance, radius);
					}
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
				if (!world.ActorMap.AnyActorsAt(query))
					continue;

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

					AddHit(world, hits, victim, distance, radius);
				}
			}


			for (var i = 0; i < hits.Count; i++)
			{
				var hit = hits[i];
				var victim = hit.Actor;
				if (victim.IsDead || victim.Disposed || !victim.IsInWorld)
					continue;
				if (Psychic && RocketeerTargetRules.GetBool(nativeRules.Type(victim), "ImmuneToPsionics", false))
					continue;
				var armorVisitor = new SingleArmorVisitor();
				victim.VisitTraits<Armor, SingleArmorVisitor>(ref armorVisitor);
				var armor = armorVisitor.ActiveArmor;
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
		}
	}
}
