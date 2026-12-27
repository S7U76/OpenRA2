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
		static readonly Dictionary<string, int> ArmorIndices = BuildArmorIndices();
		readonly Dictionary<string, IniSection> sections;
		readonly Dictionary<string, int> classes = new(StringComparer.OrdinalIgnoreCase);
		readonly Dictionary<IniSection, double[]> versus = new();
		readonly Dictionary<IniSection, double[]> weaponVersus = new();
		readonly Dictionary<ActorInfo, NativeActorData> actorCache = new();
		public IniSection General { get; }

		static Dictionary<string, int> BuildArmorIndices()
		{
			var map = new Dictionary<string, int>(Armors.Length, StringComparer.OrdinalIgnoreCase);
			for (var i = 0; i < Armors.Length; i++)
				map[Armors[i]] = i;
			return map;
		}

		public static int ResolveArmorIndex(string armorName)
		{
			if (string.IsNullOrWhiteSpace(armorName))
				return 0;

			var trimmed = armorName.Trim();
			if (ArmorIndices.TryGetValue(trimmed, out var exact))
				return exact;

			// Map OpenRA2 / external-mod custom armor names onto the closest native RA2 armor slot.
			var lower = trimmed.ToLowerInvariant();
			if (lower.Contains("concrete") || lower.Contains("wall"))
				return 8;
			if (lower.Contains("steel") || lower.Contains("defense") || lower.Contains("turret"))
				return 7;
			if (lower.Contains("wood") || lower.Contains("struct") || lower.Contains("build"))
				return 6;
			if (lower.Contains("heavy") || lower.Contains("tank") || lower.Contains("super"))
				return 5;
			if (lower.Contains("medium") || lower.Contains("harv"))
				return 4;
			if (lower.Contains("light") || lower.Contains("drone") || lower.Contains("air"))
				return 3;
			if (lower.Contains("plate"))
				return 2;
			if (lower.Contains("flak"))
				return 1;
			return 0;
		}

		internal sealed class NativeActorData
		{
			internal IniSection Type;
			internal int Class;
			internal string Armor;
			internal int ArmorIndex;
			internal bool IsJumpjet;
			internal int TurretCount;
			internal bool IsChargeTurret;
			internal bool Gunner;
			internal bool DeployFire;
			internal int DeployFireWeapon;
			internal bool CanBeOccupied;
			internal bool Overpowerable;
			internal bool MissileSpawn;
			internal int NavalTargeting;
			internal int IFVMode;
			internal GrantTimedConditionOnDeployInfo TimedDeployInfo;
			internal IniSection Primary;
			internal IniSection Secondary;
			internal IniSection ElitePrimary;
			internal IniSection EliteSecondary;
			internal bool SecondaryNeverUse;
			internal bool SecondaryAreaFire;
			internal bool? SecondaryAA;
			internal bool EliteSecondaryNeverUse;
			internal bool EliteSecondaryAreaFire;
			internal bool? EliteSecondaryAA;
			internal IniSection[] NormalSlots;
			internal IniSection[] EliteSlots;
			internal IniSection DeployWeapon;
			internal IniSection EliteDeployWeapon;
		}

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

		internal NativeActorData GetActorData(ActorInfo info)
		{
			if (actorCache.TryGetValue(info, out var cached))
				return cached;

			var name = ResolveNativeName(info.Name);
			var hasClass = classes.TryGetValue(name, out var cls);
			var type = hasClass && sections.TryGetValue(name, out var sec) ? sec : null;
			var armor = type != null
				? type.GetValue("Armor", "none")
				: info.TraitInfoOrDefault<ArmorInfo>()?.Type?.ToLowerInvariant() ?? "none";
			var armorIdx = ResolveArmorIndex(armor);

			var data = new NativeActorData
			{
				Type = type,
				Class = hasClass ? cls : 0,
				Armor = armor,
				ArmorIndex = armorIdx,
				IsJumpjet = string.Equals(info.Name, "JUMPJET", StringComparison.OrdinalIgnoreCase),
				TimedDeployInfo = info.TraitInfoOrDefault<GrantTimedConditionOnDeployInfo>()
			};

			if (type != null)
			{
				data.TurretCount = GetInt(type, "TurretCount", 0);
				data.IsChargeTurret = GetBool(type, "IsChargeTurret", false);
				data.Gunner = GetBool(type, "Gunner", false);
				data.DeployFire = GetBool(type, "DeployFire", false);
				data.DeployFireWeapon = GetInt(type, "DeployFireWeapon", 1);
				data.CanBeOccupied = GetBool(type, "CanBeOccupied", false);
				data.Overpowerable = GetBool(type, "Overpowerable", false);
				data.MissileSpawn = GetBool(type, "MissileSpawn", false);
				data.NavalTargeting = GetInt(type, "NavalTargeting", 0);
				data.IFVMode = GetInt(type, "IFVMode", 0);

				if (data.TurretCount > 0)
				{
					data.NormalSlots = new IniSection[15];
					data.EliteSlots = new IniSection[15];
					for (var i = 0; i < 15; i++)
					{
						var key = "Weapon" + (i + 1);
						var normal = ReadWeaponSafe(type, key);
						data.NormalSlots[i] = normal;
						data.EliteSlots[i] = ReadWeaponSafe(type, "Elite" + key) ?? normal;
					}

					data.Primary = data.NormalSlots[0];
					data.ElitePrimary = data.EliteSlots[0];
				}
				else
				{
					data.Primary = ReadWeaponSafe(type, "Primary");
					data.Secondary = ReadWeaponSafe(type, "Secondary");
					data.ElitePrimary = ReadWeaponSafe(type, "ElitePrimary") ?? data.Primary;
					data.EliteSecondary = ReadWeaponSafe(type, "EliteSecondary") ?? data.Secondary;

					if (data.Secondary != null)
					{
						data.SecondaryNeverUse = GetBool(data.Secondary, "NeverUse", false);
						data.SecondaryAreaFire = GetBool(data.Secondary, "AreaFire", false);
						data.SecondaryAA = TryReadProjectileAA(data.Secondary);
					}

					if (data.EliteSecondary != null)
					{
						data.EliteSecondaryNeverUse = GetBool(data.EliteSecondary, "NeverUse", false);
						data.EliteSecondaryAreaFire = GetBool(data.EliteSecondary, "AreaFire", false);
						data.EliteSecondaryAA = TryReadProjectileAA(data.EliteSecondary);
					}

					if (data.DeployFire)
					{
						var dk = data.DeployFireWeapon == 0 ? "Primary" : "Secondary";
						data.DeployWeapon = ReadWeaponSafe(type, dk);
						data.EliteDeployWeapon = ReadWeaponSafe(type, "Elite" + dk) ?? data.DeployWeapon;
					}
				}
			}

			actorCache[info] = data;
			return data;
		}

		IniSection ReadWeaponSafe(IniSection type, string key)
		{
			var name = type?.GetValue(key, null);
			if (string.IsNullOrEmpty(name) || string.Equals(name, "none", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(name, "<none>", StringComparison.OrdinalIgnoreCase))
				return null;
			return TryGetSection(name, out var section) ? section : null;
		}

		bool? TryReadProjectileAA(IniSection weapon)
		{
			var projName = weapon.GetValue("Projectile", null);
			if (string.IsNullOrEmpty(projName) || !TryGetSection(projName, out var projSection))
				return null;
			return GetBool(projSection, "AA", false);
		}

		public int Class(Actor actor)
		{
			return GetActorData(actor.Info).Class;
		}

		public IniSection Type(Actor actor)
		{
			return GetActorData(actor.Info).Type;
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
			var data = GetActorData(shooter.Info);
			if (data.Type == null) { unknown = "Unknown native actor " + shooter.Info.Name; return false; }
			var isElite = shooter.IsConditionActive("rank-elite");

			if (data.TurretCount > 0)
			{
				var index = 0;
				if (!data.IsChargeTurret)
				{
					if (!data.Gunner) { unknown = "Native current weapon index is unavailable."; return false; }
					var cargo = shooter.TraitOrDefault<Cargo>();
					if (cargo == null) { unknown = "Native gunner passenger is unavailable."; return false; }
					if (cargo.PassengerCount > 0)
					{
						Actor passenger = null;
						foreach (var p in cargo.Passengers) { passenger = p; break; }
						if (passenger != null)
						{
							var passengerData = GetActorData(passenger.Info);
							if (passengerData.Type == null) { unknown = "Unknown native passenger " + passenger.Info.Name; return false; }
							index = passengerData.IFVMode;
							if (index < 0 || index >= 15) index = 0;
						}
					}
				}

				weapon = isElite ? data.EliteSlots[index] : data.NormalSlots[index];
				return true;
			}

			if (data.Class == 15 && data.DeployFire)
			{
				var deploy = shooter.TraitOrDefault<GrantConditionOnDeploy>();
				var timed = data.TimedDeployInfo;
				if (deploy == null && timed == null) { unknown = "Native infantry sequence is unavailable."; return false; }
				// Original sequence table: Deploy/Deployed/DeployedFire/DeployedIdle=27..30; Undeploy=31.
				var deployed = deploy != null ? deploy.DeployState is DeployState.Deploying or DeployState.Deployed
					: shooter.IsConditionActive(timed.DeployedCondition) != shooter.IsConditionActive(timed.DeployingCondition);
				if (deployed) { weapon = isElite ? data.EliteDeployWeapon : data.DeployWeapon; return true; }
			}

			var primary = isElite ? data.ElitePrimary : data.Primary;
			var secondary = isElite ? data.EliteSecondary : data.Secondary;
			var secondaryNeverUse = isElite ? data.EliteSecondaryNeverUse : data.SecondaryNeverUse;
			if (primary == null || secondary == null || secondaryNeverUse) { weapon = primary; return true; }
			var secondaryAreaFire = isElite ? data.EliteSecondaryAreaFire : data.SecondaryAreaFire;
			if (secondaryAreaFire) { unknown = "Native Mission 16 is unavailable."; return false; }
			if (data.Class == 6)
			{
				if (data.Overpowerable) { unknown = "Native overpowered state is unavailable; host charged is not equivalent."; return false; }
				var cargo = shooter.TraitOrDefault<Cargo>();
				if (data.CanBeOccupied && cargo?.PassengerCount > 0)
				{
					Actor firstPassenger = null;
					foreach (var p in cargo.Passengers) { firstPassenger = p; break; }
					var side = firstPassenger.Owner.Faction.Side;
					if (side != "Allies" && side != "Soviets") { unknown = "Unknown native garrison occupant side " + side; return false; }
					weapon = side == "Soviets" ? secondary : primary;
					return true;
				}
			}

			if (target == null) { weapon = primary; return true; }
			var targetData = GetActorData(target.Info);
			if (!targetData.IsJumpjet)
			{ unknown = "The native dual-weapon adapter requires a Rocketeer target."; return false; }
			var armorIndex = targetData.ArmorIndex;
			var air = InAir(target);
			var primaryVs = ArmorVsIndex(primary, armorIndex, targetData.Armor);
			var secondaryVs = ArmorVsIndex(secondary, armorIndex, targetData.Armor);
			var aaOpt = isElite ? data.EliteSecondaryAA : data.SecondaryAA;
			var aa = aaOpt ?? GetBool(Section(Required(secondary, "Projectile")), "AA", false);
			var indexForTarget = secondaryVs == 0 ? 0 : primaryVs == 0 || aa && air ? 1 : 0;
			// Aircraft starts false; its only setter is gated by native MissileSpawn.
			if (data.Class == 2 && data.MissileSpawn && indexForTarget != 1)
			{ unknown = "Native aircraft kamikaze state is unavailable."; return false; }
			// Native Rocketeer is non-naval, Organic, and Fly; only naval mode 3 can change its slot.
			if (!air && secondaryVs != 0 && primaryVs != 0 && data.NavalTargeting == 3
				&& target.World.Map.GetTerrainInfo(target.Location).Type is "Water" or "Beach")
			{ unknown = "Native grounded water/bridge targeting state is unavailable."; return false; }
			weapon = indexForTarget == 1 ? secondary : primary;
			return true;
		}

		public bool TryWeaponEffectiveness(Actor shooter, Actor target, out bool hasWeapon, out double effectiveness, out string unknown)
		{
			hasWeapon = false;
			effectiveness = 0;
			var targetData = GetActorData(target.Info);
			if (targetData.Type == null) { unknown = "Unknown native actor " + target.Info.Name; return false; }
			var armorIndex = targetData.ArmorIndex;
			if (TryWeaponFor(shooter, target, out var weapon, out unknown))
			{
				hasWeapon = weapon != null;
				effectiveness = hasWeapon ? ArmorVsIndex(weapon, armorIndex, targetData.Armor) : 0;
				return true;
			}

			var data = GetActorData(shooter.Info);
			if (data.Type == null) return false;
			var isElite = shooter.IsConditionActive("rank-elite");
			if (data.TurretCount > 0)
			{
				var slots = isElite ? data.EliteSlots : data.NormalSlots;
				weapon = slots[0];
				var present = weapon != null;
				var value = present ? ArmorVsIndex(weapon, armorIndex, targetData.Armor) : 0;
				for (var i = 1; i < 15; i++)
				{
					weapon = slots[i];
					if ((weapon != null) != present || (weapon != null && ArmorVsIndex(weapon, armorIndex, targetData.Armor) != value)) return false;
				}

				hasWeapon = present;
				effectiveness = value;
				unknown = null;
				return true;
			}
			else
			{
				var primary = isElite ? data.ElitePrimary : data.Primary;
				var secondary = isElite ? data.EliteSecondary : data.Secondary;
				var present = primary != null;
				var value = present ? ArmorVsIndex(primary, armorIndex, targetData.Armor) : 0;
				if ((secondary != null) != present || (secondary != null && ArmorVsIndex(secondary, armorIndex, targetData.Armor) != value))
					return false;

				hasWeapon = present;
				effectiveness = value;
				unknown = null;
				return true;
			}
		}

		internal void GetGeneralWeaponEffectiveness(Actor shooter, Actor target, bool? targetInAir, out bool hasWeapon, out double effectiveness)
		{
			hasWeapon = false;
			effectiveness = 0;

			var shooterData = GetActorData(shooter.Info);
			if (shooterData.Type == null)
				return;

			var targetData = GetActorData(target.Info);
			var weapon = SelectGeneralNativeWeaponFast(shooterData, shooter, targetData, target, targetInAir);
			if (weapon == null)
				return;

			hasWeapon = true;
			effectiveness = ArmorVsIndex(weapon, targetData.ArmorIndex, targetData.Armor);
		}

		IniSection SelectGeneralNativeWeaponFast(NativeActorData data, Actor shooter, NativeActorData targetData, Actor target, bool? targetInAir)
		{
			var isElite = shooter.IsConditionActive("rank-elite");
			if (data.TurretCount > 0)
			{
				var index = 0;
				if (!data.IsChargeTurret && data.Gunner)
				{
					var cargo = shooter.TraitOrDefault<Cargo>();
					if (cargo != null && cargo.PassengerCount > 0)
					{
						Actor passenger = null;
						foreach (var p in cargo.Passengers) { passenger = p; break; }
						if (passenger != null)
						{
							var passengerData = GetActorData(passenger.Info);
							if (passengerData.Type != null)
							{
								index = passengerData.IFVMode;
								if (index < 0 || index >= 15)
									index = 0;
							}
						}
					}
				}

				return isElite ? data.EliteSlots[index] : data.NormalSlots[index];
			}

			if (data.Class == 15 && data.DeployFire)
			{
				var deploy = shooter.TraitOrDefault<GrantConditionOnDeploy>();
				var timed = data.TimedDeployInfo;
				var deployed = deploy != null
					? deploy.DeployState is DeployState.Deploying or DeployState.Deployed
					: timed != null && shooter.IsConditionActive(timed.DeployedCondition) != shooter.IsConditionActive(timed.DeployingCondition);
				if (deployed)
					return isElite ? data.EliteDeployWeapon : data.DeployWeapon;
			}

			var primary = isElite ? data.ElitePrimary : data.Primary;
			var secondary = isElite ? data.EliteSecondary : data.Secondary;
			var secondaryNeverUse = isElite ? data.EliteSecondaryNeverUse : data.SecondaryNeverUse;
			if (primary == null || secondary == null || secondaryNeverUse)
				return primary;

			if (data.Class == 6 && data.CanBeOccupied)
			{
				var cargo = shooter.TraitOrDefault<Cargo>();
				if (cargo != null && cargo.PassengerCount > 0)
				{
					Actor firstPassenger = null;
					foreach (var p in cargo.Passengers) { firstPassenger = p; break; }
					return firstPassenger.Owner.Faction.Side == "Soviets" ? secondary : primary;
				}
			}

			if (target == null)
				return primary;

			var primaryVs = ArmorVsIndex(primary, targetData.ArmorIndex, targetData.Armor);
			var secondaryVs = ArmorVsIndex(secondary, targetData.ArmorIndex, targetData.Armor);
			var secondaryAA = (isElite ? data.EliteSecondaryAA : data.SecondaryAA) == true;
			var airborne = targetInAir ?? InAir(target);
			var terrainType = target.World.Map.GetTerrainInfo(target.Location).Type;
			var terrain = terrainType == "Water" ? 2 : terrainType == "Beach" ? 6 : 0;

			var selected = SelectWeapon(new WeaponSelection
			{
				Primary = true,
				Secondary = true,
				NeverUse = false,
				AreaFire = isElite ? data.EliteSecondaryAreaFire : data.SecondaryAreaFire,
				Airborne = airborne,
				SecondaryAA = secondaryAA,
				PrimaryVersus = primaryVs,
				SecondaryVersus = secondaryVs,
				TurretCount = 0,
				CurrentWeapon = -1,
				ShooterClass = data.Class,
				TargetClass = targetData.Class,
				HasTarget = true,
				TargetIsTechno = targetData.Class != 0,
				Terrain = terrain,
				OnBridge = target.Location.Layer == CustomMovementLayerType.ElevatedBridge,
				NavalWeapon = -1
			});

			return selected == 1 ? secondary : primary;
		}

		public double ArmorVs(string weapon, string armor) { return ArmorVs(Section(weapon), armor); }
		public double ArmorVs(IniSection weapon, string armor)
		{
			return ArmorVsIndex(weapon, ResolveArmorIndex(armor), armor);
		}

		double ArmorVsIndex(IniSection weapon, int index, string armorName)
		{
			if (index < 0)
				index = ResolveArmorIndex(armorName);
			if (!weaponVersus.TryGetValue(weapon, out var values))
			{
				var warhead = Section(Required(weapon, "Warhead"));
				if (!versus.TryGetValue(warhead, out values))
				{
					// Warhead defaults to eleven 100% entries; uses atoi then x87 *.01.
					var raw = warhead.GetValue("Verses", null);
					values = raw == null ? Enumerable.Repeat(1.0, 11).ToArray() : raw.Split(',').Select(v =>
						v.Contains('%') ? Multiply(int.Parse(v.Trim().TrimEnd('%'), CultureInfo.InvariantCulture), .01)
						: double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
					if (values.Length != 11) throw new InvalidDataException("Native Verses requires eleven armor entries: " + warhead.Name);
					versus.Add(warhead, values);
				}

				weaponVersus[weapon] = values;
			}

			return values[Math.Clamp(index, 0, values.Length - 1)];
		}

		public static bool InAir(Actor actor)
		{
			if (actor.Info.HasTraitInfo<RocketeerInfo>())
			{
				var rocketeer = actor.TraitOrDefault<Rocketeer>();
				if (rocketeer != null)
					return rocketeer.Motion.Position.Z - ((IJumpjetWorld)rocketeer).FloorHeight(rocketeer.Motion.Position) >= 208;
			}

			var position = Rocketeer.FromWorld(actor.CenterPosition);
			var floor = Rocketeer.FromWorld(actor.World.Map.CenterOfCell(actor.Location));
			return position.Z - floor.Z >= 208;
		}
	}
}
