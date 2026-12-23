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
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Warheads;
using OpenRA.Primitives;
using OpenRA.Traits;
using Binary = OpenRA.Mods.RA2.Traits.Ra2NuclearMotion.Binary;

namespace OpenRA.Mods.RA2.Traits
{
	public sealed class Ra2NuclearRadiationInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) => new Ra2NuclearRadiation(init.Self.World);
	}

	public sealed class Ra2NuclearRadiation : ITick
	{
		sealed class Site
		{
			public CPos Center;
			public int Spread, Initial, Remaining, Total, LastDecay;
			public int Radius => Spread * 256 + 128;
			public int Steps => Math.Max(1, Total / 90);
		}

		readonly World world;
		readonly List<Site> sites = new();
		readonly Dictionary<CPos, double> levels = new();
		static readonly BitSet<DamageType> DamageTypes = new("Prone100Percent", "RadiationDeath");
		static readonly BitSet<TargetableType> ImmuneToRadiationTypes = new("ImmuneToRadiation");
		// Written ImmuneToRadiation=yes in the selected original rules.ini.
		static readonly HashSet<string> Immune = new(StringComparer.OrdinalIgnoreCase) { "deso", "harv", "horv", "dron", "cmon", "cmin" };

		public Ra2NuclearRadiation(World world) { this.world = world; }

		public void Add(WPos position, int spread = 10, int level = 500)
		{
			if (level <= 0)
				return;

			var p = Rocketeer.FromWorld(position);
			var center = new CPos(p.X / 256, p.Y / 256);
			var site = sites.FirstOrDefault(s => s.Center == center);
			if (site == null)
			{
				site = new Site { Center = center, Spread = spread, Initial = level };
				sites.Add(site);
			}
			else
			{
				Change(site, 2);
				site.Initial = Ra2RadiationMath.RemainingLevel(site.Initial, site.Remaining, site.Total) + level;
			}
			site.Total = site.Remaining = site.Initial;
			site.LastDecay = world.WorldTick;
			Change(site, 0);
		}

		void Change(Site site, int operation)
		{
			var origin = Rocketeer.FromWorld(world.Map.CenterOfCell(site.Center));
			for (var x = site.Center.X - site.Spread; x <= site.Center.X + site.Spread; x++)
				for (var y = site.Center.Y - site.Spread; y <= site.Center.Y + site.Spread; y++)
				{
					var cell = new CPos(x, y);
					if (!world.Map.Contains(cell)) continue;
					var p = Rocketeer.FromWorld(world.Map.CenterOfCell(cell));
					var dx = p.X - origin.X; var dy = p.Y - origin.Y; var dz = p.Z - origin.Z;
					var distance = (int)JumpjetMath.Sqrt((double)dx * dx + (double)dy * dy + (double)dz * dz);
					var amount = operation == 0 ? Ra2RadiationMath.Contribution(site.Initial, site.Radius, distance)
						: operation == 1 ? Ra2RadiationMath.Decay(site.Initial, site.Radius, distance, site.Steps)
						: Ra2RadiationMath.Removal(site.Initial, site.Radius, distance, site.Steps, site.Remaining);
					if (amount == 0) continue;
					levels.TryGetValue(cell, out var old);
					levels[cell] = operation == 0 ? Ra2RadiationMath.Add(old, amount) : Ra2RadiationMath.Subtract(old, amount);
				}
		}

		void ITick.Tick(Actor self)
		{
			// Native RadSite vector updates newest first; deletion does not subtract the field.
			for (var i = sites.Count - 1; i >= 0; i--)
			{
				var site = sites[i];
				site.Remaining--;
				if (world.WorldTick - site.LastDecay >= 90)
				{
					Change(site, 1);
					site.LastDecay = world.WorldTick;
				}
				if (site.Remaining <= 0) sites.RemoveAt(i);
			}

			if (world.WorldTick % 16 != 0 || levels.Count == 0) return;
			foreach (var victim in world.Actors.ToArray())
			{
				if (!victim.IsInWorld || victim.IsDead || victim.Disposed || Immune.Contains(victim.Info.Name) ||
					victim.GetEnabledTargetTypes().Overlaps(ImmuneToRadiationTypes) ||
					(!victim.Info.HasTraitInfo<MobileInfo>() && !victim.Info.HasTraitInfo<AircraftInfo>() && !victim.Info.HasTraitInfo<RocketeerInfo>())) continue;
				var p = Rocketeer.FromWorld(victim.CenterPosition);
				var cell = new CPos(p.X / 256, p.Y / 256);
				if (!levels.TryGetValue(cell, out var level) || (int)Math.Min(level, 500) <= 0) continue;
				var height = world.Map.DistanceAboveTerrain(victim.CenterPosition).Length * 104 / 724;
				if (victim.Location.Layer == CustomMovementLayerType.ElevatedBridge)
				{
					var layer = world.GetCustomMovementLayers()[CustomMovementLayerType.ElevatedBridge];
					height = (victim.CenterPosition.Z - layer.CenterOfCell(victim.Location).Z) * 104 / 724;
				}
				else if (victim.TraitOrDefault<Rocketeer>() is Rocketeer rocketeer && rocketeer.Motion.State == JumpjetState.Grounded &&
					(JumpjetBridgeMap.For(world).Flags(cell) & 0x100) != 0)
					height -= 416;
				if (height >= 208) continue;
				var health = victim.TraitOrDefault<IHealth>();
				var armor = victim.TraitsImplementing<Armor>().SingleOrDefault(a => !a.IsTraitDisabled);
				if (health == null || armor == null) continue;
				var raw = Ra2AreaDamageWarhead.DefendedRaw(victim, victim, Ra2RadiationMath.RawDamage(level), DamageTypes);
				if (raw == 0) continue;
				var amount = Ra2RadiationMath.Damage(raw, Ra2SuperweaponTargets.Armor(victim.Info.Name, armor.Info.Type));
				// OpenRA uses self as the source for unattributed environmental damage; its listeners require an actor.
				health.InflictDamage(victim, victim, new Damage(amount, DamageTypes), true);
			}
		}
	}

	// RadSite and Foot: x87 precision53 with truncation.
	public static class Ra2RadiationMath
	{
		public static double Contribution(int level, int radius, int distance) => distance > radius ? 0
			: (Binary.Divide(Binary.From(radius - distance), Binary.From(radius)) * Binary.From(level)).Double;
		public static double Decay(int level, int radius, int distance, int steps) => distance > radius ? 0
			: Binary.Divide(Binary.Divide(Binary.From(radius - distance), Binary.From(radius)) * Binary.From(level), Binary.From(steps)).Double;
		public static double Add(double current, double amount) => (Binary.From(current) + Binary.From(amount)).Double;
		public static double Subtract(double current, double amount) => Math.Max(0, (Binary.From(current) + Binary.From(-amount)).Double);
		public static double Removal(int level, int radius, int distance, int steps, int remaining) => distance > radius ? 0
			: (Binary.From(Decay(level, radius, distance, steps)) * Binary.From(remaining / 90 + 1)).Double;
		public static int RemainingLevel(int initial, int remaining, int total)
			=> (int)Binary.Divide(Binary.From(initial) * Binary.From(remaining), Binary.From(total)).Double;
		public static int RawDamage(double cellLevel) => (int)(Binary.From((int)Math.Min(cellLevel, 500)) * Binary.From(.2)).Double;
		public static int Damage(int raw, int armor)
		{
			if (armor < 0 || armor > 10) throw new ArgumentOutOfRangeException(nameof(armor));
			var versus = armor == 3 ? .5 : armor == 4 || armor == 5 ? .1 : armor >= 6 && armor <= 8 ? 0 : 1;
			return (int)(Binary.From(raw) * Binary.From(versus)).Double;
		}
	}
}
