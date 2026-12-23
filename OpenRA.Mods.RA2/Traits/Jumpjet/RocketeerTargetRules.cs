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
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using OpenRA.Mods.Common.FileFormats;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	public sealed class RocketeerTargetRules
	{
		public readonly struct WeaponSelection
		{
			public bool Primary { get; init; }
			public bool Secondary { get; init; }
			public bool NeverUse { get; init; }
			public bool AreaFire { get; init; }
			public bool Mission16 { get; init; }
			public bool Airborne { get; init; }
			public bool SecondaryAA { get; init; }
			public double PrimaryVersus { get; init; }
			public double SecondaryVersus { get; init; }
			public int TurretCount { get; init; }
			public int CurrentWeapon { get; init; }
			public int ShooterClass { get; init; }
			public int TargetClass { get; init; }
			public bool Overpowered { get; init; }
			public int GarrisonCount { get; init; }
			public int OccupantSide { get; init; }
			public bool AircraftFlag5B2 { get; init; }
			public bool TargetOwned { get; init; }
			public bool ElectricAssault { get; init; }
			public bool TargetOverpowerable { get; init; }
			public int Terrain { get; init; }
			public bool OnBridge { get; init; }
			public int NavalWeapon { get; init; }
			public bool HasTarget { get; init; }
			public bool TargetIsTechno { get; init; }
		}

		// The original decisions, with actor/world services supplied as explicit inputs.
		public static int SelectWeapon(in WeaponSelection state)
		{
			if (state.TurretCount > 0) return state.CurrentWeapon == -1 ? 0 : state.CurrentWeapon;
			if (!state.Secondary || !state.Primary || state.NeverUse) return 0;
			if (state.AreaFire && state.Mission16) return 1;
			if (state.ShooterClass == 6 && state.Overpowered) return 1;
			if (state.ShooterClass == 6 && state.GarrisonCount > 0) return state.OccupantSide == 1 ? 1 : 0;
			if (!state.HasTarget) return 0;
			if (state.TargetClass == 6 && state.TargetOwned && state.ElectricAssault && state.TargetOverpowerable) return 1;
			if (state.ShooterClass == 2 && state.AircraftFlag5B2) return 1;
			if (state.TargetIsTechno)
			{
				if (state.SecondaryVersus == 0) return 0;
				if (state.PrimaryVersus == 0) return 1;
				if ((state.Terrain == 2 || state.Terrain == 6) && !state.Airborne && !state.OnBridge)
					return state.NavalWeapon == -1 ? 0 : state.NavalWeapon;
			}

			return state.SecondaryAA && state.Airborne ? 1 : 0;
		}

		static readonly ConditionalWeakTable<ModData, RocketeerTargetRules> Mods = new();
		static readonly string[] Armors = { "none", "flak", "plate", "light", "medium", "heavy", "wood", "steel", "concrete", "special_1", "special_2" };
		readonly Dictionary<string, IniSection> sections;
		readonly Dictionary<string, int> classes = new(StringComparer.OrdinalIgnoreCase);
		readonly Dictionary<IniSection, double[]> versus = new();
		public IniSection General { get; }

		static readonly Dictionary<string, string> NativeNameAliases = new(StringComparer.OrdinalIgnoreCase)
		{
			["yuriprime"] = "YURIPR",
			["yeng"] = "YENGINEER",
			["yapsis"] = "NAPSIS"
		};

		public static string ResolveNativeName(string actorName) =>
			!string.IsNullOrEmpty(actorName) && NativeNameAliases.TryGetValue(actorName, out var alias) ? alias : actorName;

		public static RocketeerTargetRules For(ModData data)
		{
			return Mods.GetValue(data, d =>
			{
				var isYr = string.Equals(d.Manifest?.Id, "yr", StringComparison.OrdinalIgnoreCase);
				var rulesFile = isYr && d.DefaultFileSystem.Exists("rulesmd.ini") ? "rulesmd.ini" : "rules.ini";
				return new RocketeerTargetRules(new IniFile(d.DefaultFileSystem.Open(rulesFile)));
			});
		}

		public RocketeerTargetRules(IniFile rules)
		{
			sections = rules.Sections.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
			General = Section("General");
			foreach (var (list, category) in new[] { ("VehicleTypes", 1), ("AircraftTypes", 2), ("BuildingTypes", 6), ("InfantryTypes", 15) })
				foreach (var entry in Section(list))
					classes.TryAdd(entry.Value, category);
		}

		public int Class(Actor actor)
		{
			var name = ResolveNativeName(actor.Info.Name);
			return classes.TryGetValue(name, out var value) ? value : 0;
		}

		public IniSection Type(Actor actor)
		{
			var name = ResolveNativeName(actor.Info.Name);
			return classes.ContainsKey(name) && sections.TryGetValue(name, out var section) ? section : null;
		}

		public bool TryGetSection(string name, out IniSection section)
		{
			var resolved = ResolveNativeName(name);
			return sections.TryGetValue(resolved, out section);
		}

		public IniSection Section(string name) { return sections[ResolveNativeName(name)]; }

		static string Required(IniSection section, string key)
		{
			return section?.GetValue(key, null) ?? throw new InvalidDataException($"Missing native rule [{section?.Name ?? "unknown"}] {key}.");
		}

		public static int GetInt(IniSection section, string key, int? defaultValue = null)
		{
			var raw = section?.GetValue(key, null);
			return raw == null && defaultValue.HasValue ? defaultValue.Value : int.Parse(raw ?? Required(section, key), CultureInfo.InvariantCulture);
		}

		static double Multiply(double a, double b)
		{
			var value = a * b;
			var error = Math.FusedMultiplyAdd(a, b, -value);
			return value > 0 && error < 0 ? Math.BitDecrement(value) : value < 0 && error > 0 ? Math.BitIncrement(value) : value;
		}

		public static double GetDouble(IniSection section, string key, double? defaultValue = null)
		{
			var raw = section?.GetValue(key, null);
			if (raw == null && defaultValue.HasValue) return defaultValue.Value;
			raw ??= Required(section, key);
			// INIClass reads %f, promotes to double, then scales percentages.
			var value = (double)float.Parse(raw.TrimEnd('%'), CultureInfo.InvariantCulture);
			return raw.Contains('%') ? Multiply(value, .01) : value;
		}

		public static bool GetBool(IniSection section, string key, bool? defaultValue = null)
		{
			var raw = section?.GetValue(key, null);
			// INIClass dispatches the uppercase first character.
			return raw?.Length > 0 ? char.ToUpperInvariant(raw[0]) switch
			{
				'1' or 'T' or 'Y' => true,
				'0' or 'F' or 'N' => false,
				_ => defaultValue ?? throw new InvalidDataException($"Unknown native boolean [{section.Name}] {key}={raw}.")
			} : defaultValue ?? throw new InvalidDataException($"Missing native boolean [{section?.Name ?? "unknown"}] {key}.");
		}

		public RocketeerTargetScore.Coefficients Coefficients(Actor actor, bool ownerFlag)
		{
			var type = Type(actor) ?? throw new InvalidDataException("Unknown native actor " + actor.Info.Name);
			double Read(string key)
			{
				return ownerFlag ? GetDouble(type, key, GetDouble(General, key + "Default")) : GetDouble(General, "Dumb" + key);
			}

			return new RocketeerTargetScore.Coefficients
			{
				MyEffectiveness = Read("MyEffectivenessCoefficient"),
				TargetEffectiveness = Read("TargetEffectivenessCoefficient"),
				SpecialThreat = Read("TargetSpecialThreatCoefficient"),
				Strength = Read("TargetStrengthCoefficient"),
				Distance = Read("TargetDistanceCoefficient")
			};
		}

		public double SpecialThreat(Actor actor)
		{
			var type = Type(actor) ?? throw new InvalidDataException("Unknown native actor " + actor.Info.Name);
			// TechnoType constructor initializes SpecialThreatValue to zero.
			return GetDouble(type, "SpecialThreatValue", 0);
		}

		public (IniSection Primary, IniSection Secondary, IniSection ElitePrimary, IniSection EliteSecondary) RawWeapons(Actor actor)
		{
			var type = Type(actor);
			return (ReadWeapon(type, "Primary"), ReadWeapon(type, "Secondary"), ReadWeapon(type, "ElitePrimary"), ReadWeapon(type, "EliteSecondary"));
		}

		IniSection ReadWeapon(IniSection type, string key)
		{
			var name = type?.GetValue(key, null);
			// WeaponType lookup returns null for both native none spellings.
			return string.IsNullOrEmpty(name) || string.Equals(name, "none", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(name, "<none>", StringComparison.OrdinalIgnoreCase) ? null : Section(name);
		}

		IniSection WeaponAt(Actor shooter, IniSection type, int index)
		{
			var key = GetInt(type, "TurretCount", 0) > 0 ? "Weapon" + (index + 1) : index == 0 ? "Primary" : "Secondary";
			// TechnoClass::GetWeapon falls back when the elite slot has no weapon.
			return (shooter.IsConditionActive("rank-elite") ? ReadWeapon(type, "Elite" + key) : null) ?? ReadWeapon(type, key);
		}

		// A known null is an unarmed native slot; false means a required native state is absent from the host.
		public bool TryWeaponFor(Actor shooter, Actor target, out IniSection weapon, out string unknown)
		{
			weapon = null;
			unknown = null;
			var type = Type(shooter);
			if (type == null) { unknown = "Unknown native actor " + shooter.Info.Name; return false; }
			var turrets = GetInt(type, "TurretCount", 0);

			if (turrets > 0)
			{
				var index = 0;
				if (!GetBool(type, "IsChargeTurret", false))
				{
					if (!GetBool(type, "Gunner", false)) { unknown = "Native current weapon index is unavailable."; return false; }
					var cargo = shooter.TraitOrDefault<Cargo>();
					if (cargo == null) { unknown = "Native gunner passenger is unavailable."; return false; }
					var passenger = cargo.Passengers.FirstOrDefault();
					if (passenger != null)
					{
						var passengerType = Type(passenger);
						if (passengerType == null) { unknown = "Unknown native passenger " + passenger.Info.Name; return false; }
						index = GetInt(passengerType, "IFVMode", 0);
						if (index < 0 || index >= 15) index = 0;
					}
				}

				weapon = WeaponAt(shooter, type, index);
				return true;
			}

			if (Class(shooter) == 15 && GetBool(type, "DeployFire", false))
			{
				var deploy = shooter.TraitOrDefault<GrantConditionOnDeploy>();
				var timed = shooter.Info.TraitInfoOrDefault<GrantTimedConditionOnDeployInfo>();
				if (deploy == null && timed == null) { unknown = "Native infantry sequence is unavailable."; return false; }
				// Original sequence table: Deploy/Deployed/DeployedFire/DeployedIdle=27..30; Undeploy=31.
				var deployed = deploy != null ? deploy.DeployState is DeployState.Deploying or DeployState.Deployed
					: shooter.IsConditionActive(timed.DeployedCondition) != shooter.IsConditionActive(timed.DeployingCondition);
				if (deployed) { weapon = WeaponAt(shooter, type, GetInt(type, "DeployFireWeapon", 1)); return true; }
			}

			var primary = WeaponAt(shooter, type, 0);
			var secondary = WeaponAt(shooter, type, 1);
			if (primary == null || secondary == null || GetBool(secondary, "NeverUse", false)) { weapon = primary; return true; }
			if (GetBool(secondary, "AreaFire", false)) { unknown = "Native Mission 16 is unavailable."; return false; }
			if (Class(shooter) == 6)
			{
				if (GetBool(type, "Overpowerable", false)) { unknown = "Native overpowered state is unavailable; host charged is not equivalent."; return false; }
				var cargo = shooter.TraitOrDefault<Cargo>();
				if (GetBool(type, "CanBeOccupied", false) && cargo?.PassengerCount > 0)
				{
					var side = cargo.Passengers.First().Owner.Faction.Side;
					if (side != "Allies" && side != "Soviets") { unknown = "Unknown native garrison occupant side " + side; return false; }
					weapon = side == "Soviets" ? secondary : primary;
					return true;
				}
			}

			if (target == null) { weapon = primary; return true; }
			if (!string.Equals(target.Info.Name, "JUMPJET", StringComparison.OrdinalIgnoreCase))
			{ unknown = "The native dual-weapon adapter requires a Rocketeer target."; return false; }
			var armor = Type(target)?.GetValue("Armor", "none");
			var air = InAir(target);
			var primaryVs = ArmorVs(primary, armor);
			var secondaryVs = ArmorVs(secondary, armor);
			var aa = GetBool(Section(Required(secondary, "Projectile")), "AA", false);
			var indexForTarget = secondaryVs == 0 ? 0 : primaryVs == 0 || aa && air ? 1 : 0;
			// Aircraft starts false; its only setter is gated by native MissileSpawn.
			if (Class(shooter) == 2 && GetBool(type, "MissileSpawn", false) && indexForTarget != 1)
			{ unknown = "Native aircraft kamikaze state is unavailable."; return false; }
			// Native Rocketeer is non-naval, Organic, and Fly; only naval mode 3 can change its slot.
			if (!air && secondaryVs != 0 && primaryVs != 0 && GetInt(type, "NavalTargeting", 0) == 3
				&& target.World.Map.GetTerrainInfo(target.Location).Type is "Water" or "Beach")
			{ unknown = "Native grounded water/bridge targeting state is unavailable."; return false; }
			weapon = indexForTarget == 1 ? secondary : primary;
			return true;
		}

		public bool TryWeaponEffectiveness(Actor shooter, Actor target, out bool hasWeapon, out double effectiveness, out string unknown)
		{
			hasWeapon = false;
			effectiveness = 0;
			var targetType = Type(target);
			if (targetType == null) { unknown = "Unknown native actor " + target.Info.Name; return false; }
			var armor = targetType.GetValue("Armor", "none");
			if (TryWeaponFor(shooter, target, out var weapon, out unknown))
			{
				hasWeapon = weapon != null;
				effectiveness = hasWeapon ? ArmorVs(weapon, armor) : 0;
				return true;
			}

			var type = Type(shooter);
			if (type == null) return false;
			weapon = WeaponAt(shooter, type, 0);
			var present = weapon != null;
			var value = present ? ArmorVs(weapon, armor) : 0;
			// Threat score only observes slot presence and Verses, so equivalent possibilities need no invented weapon.
			var slots = GetInt(type, "TurretCount", 0) > 0 ? 15 : 2;
			for (var i = 1; i < slots; i++)
			{
				weapon = WeaponAt(shooter, type, i);
				if ((weapon != null) != present || (weapon != null && ArmorVs(weapon, armor) != value)) return false;
			}

			hasWeapon = present;
			effectiveness = value;
			unknown = null;
			return true;
		}

		public double ArmorVs(string weapon, string armor) { return ArmorVs(Section(weapon), armor); }
		public double ArmorVs(IniSection weapon, string armor)
		{
			var index = Array.FindIndex(Armors, a => string.Equals(a, armor, StringComparison.OrdinalIgnoreCase));
			if (index < 0) throw new InvalidDataException("Unknown native armor " + armor);
			var warhead = Section(Required(weapon, "Warhead"));
			if (!versus.TryGetValue(warhead, out var values))
			{
				// Warhead defaults to eleven 100% entries; uses atoi then x87 *.01.
				var raw = warhead.GetValue("Verses", null);
				values = raw == null ? Enumerable.Repeat(1.0, 11).ToArray() : raw.Split(',').Select(v =>
					v.Contains('%') ? Multiply(int.Parse(v.Trim().TrimEnd('%'), CultureInfo.InvariantCulture), .01)
					: double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
				if (values.Length != 11) throw new InvalidDataException("Native Verses requires eleven armor entries: " + warhead.Name);
				versus.Add(warhead, values);
			}

			return values[index];
		}

		public static bool InAir(Actor actor)
		{
			var rocketeer = actor.TraitOrDefault<Rocketeer>();
			if (rocketeer != null)
				return rocketeer.Motion.Position.Z - ((IJumpjetWorld)rocketeer).FloorHeight(rocketeer.Motion.Position) >= 208;
			var position = Rocketeer.FromWorld(actor.CenterPosition);
			var floor = Rocketeer.FromWorld(actor.World.Map.CenterOfCell(actor.Location));
			return position.Z - floor.Z >= 208;
		}
	}
}
