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
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("RA2 1.006 Dolphin SonicZap 50-step AmbientDamage line trace: " +
		"traces 50 steps (t = i/49) from shooter to target, stops if terrain elevation intercepts the beam, " +
		"and applies AmbientDamage (10 normal / 15 elite) once per shot to every deduplicated water/underwater actor " +
		"within RailgunDamageRadius (128 leptons = 512 WDist) perpendicular to the line.")]
	public sealed class Ra2SonicAmbientBeamInfo : TraitInfo
	{
		[Desc("AmbientDamage applied per shot by normal SonicZap (RA2 rules.ini [SonicZap] AmbientDamage=10).")]
		public readonly int AmbientDamage = 10;

		[Desc("AmbientDamage applied per shot by elite SonicZapE (RA2 rules.ini [SonicZapE] AmbientDamage=15).")]
		public readonly int EliteAmbientDamage = 15;

		[Desc("Corridor half-width perpendicular to beam line (RA2 Rules->RailgunDamageRadius = 128 leptons = 512 WDist).")]
		public readonly WDist CorridorRadius = new(512);

		[Desc("DamageTypes applied (must include Sonic to knock off Giant Squids).")]
		public readonly BitSet<DamageType> DamageTypes = new("Prone50Percent", "TriggerProne", "ExplosionDeath", "Sonic");

		[Desc("Valid target types affected along the sonic corridor.")]
		public readonly BitSet<TargetableType> ValidTargets = new("Water", "Underwater", "SquidGrabbed");

		[Desc("Target types immune to friendly sonic waves (RA2 [DLPH] TypeImmune=yes).")]
		public readonly BitSet<TargetableType> InvalidAllyTargets = new("ImmuneToAllySonic");

		[Desc("Heavy armor modifier percent (RA2 [SonicWarhead] Heavy=80%).")]
		public readonly int HeavyVersus = 80;

		[Desc("Concrete armor modifier percent (RA2 [SonicWarhead] Concrete=60%).")]
		public readonly int ConcreteVersus = 60;

		[Desc("Friendly fire damage percent (50% on allied ships, 0% on allied Dolphins via TypeImmune).")]
		public readonly int AllyDamagePercent = 50;

		public override object Create(ActorInitializer init) => new Ra2SonicAmbientBeam(this);
	}

	public sealed class Ra2SonicAmbientBeam : INotifyAttack
	{
		readonly Ra2SonicAmbientBeamInfo info;

		public Ra2SonicAmbientBeam(Ra2SonicAmbientBeamInfo info)
		{
			this.info = info;
		}

		void INotifyAttack.PreparingAttack(Actor self, in Target target, Armament a, Barrel barrel) { }

		void INotifyAttack.Attacking(Actor self, in Target target, Armament a, Barrel barrel)
		{
			if (self.IsDead || !self.IsInWorld || target.Type == TargetType.Invalid)
				return;

			var weaponName = a.Info.Weapon;
			if (!weaponName.StartsWith("SonicZap", StringComparison.OrdinalIgnoreCase))
				return;

			var isElite = weaponName.Equals("SonicZapE", StringComparison.OrdinalIgnoreCase);
			var isRescue = weaponName.Equals("SonicZapRescue", StringComparison.OrdinalIgnoreCase);
			var baseDamage = isElite ? info.EliteAmbientDamage : info.AmbientDamage;
			if (baseDamage <= 0)
				return;

			var start = self.CenterPosition;
			var end = target.CenterPosition;
			var primaryActor = target.Type == TargetType.Actor ? target.Actor : null;

			var dx = (double)(end.X - start.X);
			var dy = (double)(end.Y - start.Y);
			var dz = (double)(end.Z - start.Z);
			var lineLenSq = dx * dx + dy * dy + dz * dz;
			var lineLen = Math.Sqrt(lineLenSq);
			var radius = (double)info.CorridorRadius.Length;

			var world = self.World;
			var map = world.Map;
			var hits = new List<Actor>();
			var seen = new HashSet<uint>();
			var visitedCells = new HashSet<CPos>();
			var startCell = map.CellContaining(start);
			var hitPrimary = false;

			// 50 steps (i = 0..49, t = i / 49.0 = i * 0.020408163).
			const int Steps = 50;
			for (var i = 0; i < Steps; i++)
			{
				var t = i / 49.0;
				var px = start.X + (int)(dx * t);
				var py = start.Y + (int)(dy * t);
				var pz = start.Z + (int)(dz * t);
				var samplePos = new WPos(px, py, pz);
				var cell = map.CellContaining(samplePos);

				if (cell == startCell || !map.Contains(cell) || !visitedCells.Add(cell))
					continue;

				foreach (var candidate in world.FindActorsInCircle(samplePos, info.CorridorRadius))
				{
					if (candidate == self || candidate.IsDead || !candidate.IsInWorld || !seen.Add(candidate.ActorID))
						continue;

					if (candidate == primaryActor)
						hitPrimary = true;

					if (candidate != primaryActor && lineLen > 1.0)
					{
						var cp = candidate.CenterPosition;
						var vx = (double)(cp.X - start.X);
						var vy = (double)(cp.Y - start.Y);
						var vz = (double)(cp.Z - start.Z);
						var proj = (vx * dx + vy * dy + vz * dz) / lineLenSq;
						if (proj < 0.0 || proj > 1.05)
							continue;

						var perpX = vx - proj * dx;
						var perpY = vy - proj * dy;
						var perpZ = vz - proj * dz;
						var perpDist = Math.Sqrt(perpX * perpX + perpY * perpY + perpZ * perpZ);
						if (perpDist >= radius)
							continue;
					}

					hits.Add(candidate);
				}

				// stop if beam hits higher terrain elevation (e.g. island/cliff blocking water wave).
				if (map.DistanceAboveTerrain(samplePos).Length < -64)
					break;
			}

			// always include primary target if still valid and not already collected.
			if (!hitPrimary && primaryActor != null && !primaryActor.IsDead && primaryActor.IsInWorld && seen.Add(primaryActor.ActorID))
				hits.Add(primaryActor);

			foreach (var victim in hits)
			{
				var targetTypes = victim.GetEnabledTargetTypes();
				if (!targetTypes.Overlaps(info.ValidTargets))
					continue;

				var rel = self.Owner.RelationshipWith(victim.Owner);
				var isAlly = rel == PlayerRelationship.Ally;
				if (isAlly && targetTypes.Overlaps(info.InvalidAllyTargets))
					continue;

				if (isRescue && !isAlly)
					continue;

				var dmg = baseDamage;
				if (isAlly)
					dmg = dmg * info.AllyDamagePercent / 100;

				var armor = victim.TraitOrDefault<Armor>();
				if (armor != null)
				{
					if (armor.Info.Type.Equals("Heavy", StringComparison.OrdinalIgnoreCase))
						dmg = dmg * info.HeavyVersus / 100;
					else if (armor.Info.Type.Equals("Concrete", StringComparison.OrdinalIgnoreCase))
						dmg = dmg * info.ConcreteVersus / 100;
				}

				if (dmg <= 0)
					dmg = 1;

				victim.InflictDamage(self, new Damage(dmg, info.DamageTypes));
			}
		}
	}
}
