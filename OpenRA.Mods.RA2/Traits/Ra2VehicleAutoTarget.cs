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
using System.Runtime.CompilerServices;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.FileFormats;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Classic RA2 vehicle auto-target and retaliation scoring.")]
	public sealed class Ra2VehicleAutoTargetInfo : TraitInfo, IRulesetLoaded, Requires<AutoTargetInfo>, Requires<AttackBaseInfo>
	{
		internal sealed class SharedRuleSet
		{
			internal RocketeerTargetRules Native;
			internal Dictionary<ActorInfo, RocketeerNativeTargetsInfo.Profile> Profiles;
			internal Dictionary<ActorInfo, (int Range, bool Powered)> DetectorRanges;
			internal int ScanDelay;
			internal bool PlayerReturnFire;
			internal double EnemyHouseBonus;
		}

		static readonly ConditionalWeakTable<Ruleset, SharedRuleSet> SharedCache = new();

		internal SharedRuleSet Shared;
		internal RocketeerTargetScore.Coefficients Coefficients;
		internal bool Loaded;
		internal bool CanPassiveAcquire;
		internal bool CanRetaliate;
		internal bool DetectsDisguise;
		internal int GuardRange;
		internal int Sight;

		public override object Create(ActorInitializer init) { return new Ra2VehicleAutoTarget(init.Self, this); }

		public void RulesetLoaded(Ruleset rules, ActorInfo info)
		{
			var fs = Game.ModData?.DefaultFileSystem;
			if (fs == null || (!fs.Exists("rulesmd.ini") && !fs.Exists("rules.ini")))
				return;

			Shared = SharedCache.GetValue(rules, r => BuildShared(r));
			if (!Shared.Profiles.ContainsKey(info) || !Shared.Native.TryGetSection(info.Name, out var source))
				return;

			Loaded = true;
			CanPassiveAcquire = RocketeerTargetRules.GetBool(source, "CanPassiveAquire", true);
			CanRetaliate = RocketeerTargetRules.GetBool(source, "CanRetaliate", true);
			DetectsDisguise = RocketeerTargetRules.GetBool(source, "DetectDisguise", false);
			GuardRange = RocketeerTargetRules.GetInt(source, "GuardRange", 0);
			Sight = RocketeerTargetRules.GetInt(source, "Sight", 0);
			Coefficients = ReadCoefficients(Shared.Native, source);
		}

		static RocketeerTargetScore.Coefficients ReadCoefficients(RocketeerTargetRules native, IniSection type)
		{
			double Read(string key) => RocketeerTargetRules.GetDouble(type, key, RocketeerTargetRules.GetDouble(native.General, key + "Default"));
			return new RocketeerTargetScore.Coefficients
			{
				MyEffectiveness = Read("MyEffectivenessCoefficient"),
				TargetEffectiveness = Read("TargetEffectivenessCoefficient"),
				SpecialThreat = Read("TargetSpecialThreatCoefficient"),
				Strength = Read("TargetStrengthCoefficient"),
				Distance = Read("TargetDistanceCoefficient")
			};
		}

		static SharedRuleSet BuildShared(Ruleset rules)
		{
			var native = RocketeerTargetRules.For(Game.ModData);
			var kinds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
			foreach (var (list, kind) in new[] { ("VehicleTypes", 1), ("AircraftTypes", 2), ("BuildingTypes", 6), ("InfantryTypes", 15) })
				foreach (var entry in native.Section(list))
					kinds[entry.Value] = kind;

			var profiles = new Dictionary<ActorInfo, RocketeerNativeTargetsInfo.Profile>();
			var detectors = new Dictionary<ActorInfo, (int, bool)>();
			foreach (var actor in rules.Actors.Values)
			{
				var nativeName = RocketeerTargetRules.ResolveNativeName(actor.Name);
				if (kinds.TryGetValue(nativeName, out var kind) && native.TryGetSection(nativeName, out var type))
				{
					var detection = RocketeerTargetRules.GetInt(type, "DetectDisguiseRange", 0);
					if (kind == 6 && detection > 0)
						detectors.Add(actor, (detection, RocketeerTargetRules.GetBool(type, "Powered", false)));

					profiles.Add(actor, new RocketeerNativeTargetsInfo.Profile
					{
						Kind = kind,
						Strength = RocketeerTargetRules.GetInt(type, "Strength", actor.TraitInfoOrDefault<HealthInfo>()?.HP ?? 100),
						Power = kind == 6 ? RocketeerTargetRules.GetInt(type, "Power", 0) : 0,
						Threat = RocketeerTargetRules.GetInt(type, "ThreatPosed", 0),
						Legal = RocketeerTargetRules.GetBool(type, "LegalTarget", true),
						Insignificant = RocketeerTargetRules.GetBool(type, "Insignificant", false),
						Invisible = kind == 6 && RocketeerTargetRules.GetBool(type, "InvisibleInGame", false),
						Special = RocketeerTargetRules.GetDouble(type, "SpecialThreatValue", 0),
						Armor = type.GetValue("Armor", "none")
					});
					continue;
				}

				// Fallback profile for YR/mod combat actors not listed in the loaded rules*.ini so tanks never ignore them!
				var healthInfo = actor.TraitInfoOrDefault<HealthInfo>();
				if (healthInfo == null || !actor.HasTraitInfo<ITargetableInfo>())
					continue;
				if (!actor.HasTraitInfo<ValuedInfo>() && !actor.HasTraitInfo<AttackBaseInfo>() && !actor.HasTraitInfo<MobileInfo>() && !actor.HasTraitInfo<AircraftInfo>())
					continue;

				var fallbackKind = actor.HasTraitInfo<BuildingInfo>() ? 6
					: actor.HasTraitInfo<AircraftInfo>() ? 2
					: actor.TraitInfoOrDefault<MobileInfo>()?.Locomotor == "foot" ? 15
					: 1;
				var armorType = actor.TraitInfoOrDefault<ArmorInfo>()?.Type?.ToLowerInvariant() ?? "none";
				var fallbackThreat = actor.HasTraitInfo<AttackBaseInfo>() ? 25 : 0;

				profiles.Add(actor, new RocketeerNativeTargetsInfo.Profile
				{
					Kind = fallbackKind,
					Strength = Math.Max(1, healthInfo.HP),
					Power = fallbackKind == 6 ? actor.TraitInfos<PowerInfo>().Sum(p => p.Amount) : 0,
					Threat = fallbackThreat,
					Legal = true,
					Insignificant = false,
					Invisible = false,
					Special = 0,
					Armor = armorType
				});
			}

			return new SharedRuleSet
			{
				Native = native,
				Profiles = profiles,
				DetectorRanges = detectors,
				ScanDelay = RocketeerTargetRules.GetInt(native.General, "NormalTargetingDelay"),
				PlayerReturnFire = RocketeerTargetRules.GetBool(native.General, "PlayerReturnFire", false),
				EnemyHouseBonus = RocketeerTargetRules.GetDouble(native.General, "EnemyHouseThreatBonus")
			};
		}
	}

	public sealed class Ra2VehicleAutoTarget : IAutoTargetProvider, INotifyCreated, ISync, IGameSaveTraitData
	{
		readonly Actor self;
		readonly Ra2VehicleAutoTargetInfo info;
		IOverrideAutoTarget[] overrideAutoTarget;
		RocketeerDisguiseDetection disguiseDetection;
		JumpjetBridgeMap bridges;

		[Sync]
		int nextScanTick;

		public Ra2VehicleAutoTarget(Actor self, Ra2VehicleAutoTargetInfo info)
		{
			this.self = self;
			this.info = info;
		}

		void INotifyCreated.Created(Actor self)
		{
			overrideAutoTarget = self.TraitsImplementing<IOverrideAutoTarget>().ToArray();
			if (info.Loaded)
			{
				disguiseDetection = RocketeerDisguiseDetection.For(self.World, info.Shared.DetectorRanges, info.Shared.Profiles);
				bridges = JumpjetBridgeMap.For(self.World);
			}
		}

		bool IAutoTargetProvider.TryScanForTarget(Actor self, AutoTarget autoTarget, bool allowMove, bool allowTurn, bool ignoreScanInterval, out Target target)
		{
			target = Target.Invalid;
			if (!info.Loaded)
				return false;

			// Engineer IFV targets friendly damaged vehicles for repair rather than enemies.
			if (self.IsConditionActive("ifv-repair"))
				return false;

			if (!info.CanPassiveAcquire || autoTarget.Stance < UnitStance.Defend || !autoTarget.ActiveAttackBases.Any())
				return true;

			// (Target_Something_Nearby): retain an existing valid, in-range, legal target without switching.
			foreach (var oat in overrideAutoTarget)
			{
				if (oat.TryGetAutoTargetOverride(self, out var existing) && IsRetainedTargetValid(self, autoTarget, existing, allowMove, allowTurn))
				{
					target = existing;
					return true;
				}
			}

			if (!ignoreScanInterval && self.World.WorldTick < nextScanTick)
				return true;

			if (!ignoreScanInterval)
			{
				// NormalTargetingDelay (27) + rng(0..2) native RA2 frames.
				var frames = info.Shared.ScanDelay + self.World.SharedRandom.Next(3);
				nextScanTick = self.World.WorldTick + Ra2PathTiming.ToTicks(frames, self.World.Timestep);
			}

			foreach (var ab in autoTarget.ActiveAttackBases)
			{
				if (ab.UnforcedAttackTargetStances() == PlayerRelationship.None)
					continue;

				var candidate = ScanGreatestThreat(self, autoTarget, ab, allowMove, allowTurn);
				if (candidate != null)
				{
					target = Target.FromActor(candidate);
					return true;
				}
			}

			return true;
		}

		bool IAutoTargetProvider.TryHandleDamaged(Actor self, AutoTarget autoTarget, AttackInfo e)
		{
			if (!info.Loaded)
				return false;

			if (autoTarget.IsTraitDisabled || autoTarget.Stance < UnitStance.ReturnFire || !info.CanRetaliate)
				return true;

			if (self.IsDead || e.Damage.Value < 0)
				return true;

			var attacker = e.Attacker;
			if (attacker == null || attacker.Disposed)
				return true;

			if (!attacker.IsInWorld)
			{
				var passenger = attacker.TraitOrDefault<Passenger>();
				if (passenger?.Transport != null)
					attacker = passenger.Transport;
				else
					return true;
			}

			if (attacker.IsDead || !attacker.IsInWorld || attacker.Owner.IsAlliedWith(self.Owner) || attacker.AppearsFriendlyTo(self))
				return true;

			if (attacker.EffectiveOwner is Mirage ? attacker.AppearsFriendlyTo(self) : disguiseDetection.IsConcealed(attacker, self.Owner) && !info.DetectsDisguise)
				return true;

			var attackerTarget = Target.FromActor(attacker);
			var ab = autoTarget.ActiveAttackBases.FirstOrDefault(a => a.HasAnyValidWeapons(attackerTarget));
			if (ab == null)
				return true;

			Target currentTarget = Target.Invalid;
			foreach (var oat in overrideAutoTarget)
			{
				if (oat.TryGetAutoTargetOverride(self, out var existing) && existing.IsValidFor(self))
				{
					currentTarget = existing;
					break;
				}
			}

			var human = !self.Owner.IsBot && self.Owner.Playable;
			var hasCurrent = currentTarget.IsValidFor(self);
			// Mission mapping for (CanRetaliate): Guard=5 when idle, Move=2 when moving/busy, Attack=1 when targeting.
			var mission = hasCurrent ? 1 : self.IsIdle ? 5 : 2;
			var compare = !human && currentTarget.Type == TargetType.Actor && currentTarget.Actor != null && !currentTarget.Actor.IsDead;

			if (!NativeRocketeerTargeting.Retaliates(
				human,
				mission,
				hasCurrent,
				info.CanRetaliate,
				info.Shared.PlayerReturnFire,
				false,
				true,
				compare ? ComputeRawScore(self, ab, currentTarget.Actor) : 0,
				compare ? ComputeRawScore(self, ab, attacker) : 0))
				return true;

			var inRange = IsTargetInArmamentRange(self, ab, attackerTarget);
			if (human && !inRange)
			{
				// human Guard retaliation requires attacker within weapon range OR Sight + 0.5 cells.
				if (!autoTarget.AllowMove && !inRange)
					return true;

				var fromPos = Rocketeer.FromWorld(self.CenterPosition);
				var targetPos = Rocketeer.FromWorld(attacker.CenterPosition);
				if (!NativeRocketeerTargeting.WithinSight(fromPos, targetPos, info.Sight))
					return true;
			}

			if (!autoTarget.AllowMove && !inRange)
				return true;

			autoTarget.Aggressor = attacker;
			foreach (var attackBase in autoTarget.ActiveAttackBases)
				attackBase.AttackTarget(attackerTarget, AttackSource.AutoTarget, false, autoTarget.AllowMove);

			return true;
		}

		bool IsRetainedTargetValid(Actor self, AutoTarget autoTarget, in Target existing, bool allowMove, bool allowTurn)
		{
			if (!existing.IsValidFor(self))
				return false;

			if (existing.Type == TargetType.Actor)
			{
				var actor = existing.Actor;
				if (actor.IsDead || !actor.IsInWorld || actor.Owner.IsAlliedWith(self.Owner) || !actor.CanBeViewedByPlayer(self.Owner))
					return false;

				if (actor.EffectiveOwner is Mirage && !actor.AppearsHostileTo(self))
					return false;

				foreach (var deat in actor.TraitsImplementing<IDisableEnemyAutoTarget>())
					if (deat.DisableEnemyAutoTarget(actor, self))
						return false;
			}

			foreach (var ab in autoTarget.ActiveAttackBases)
			{
				var valid = false;
				foreach (var a in ab.ChooseArmamentsForTarget(existing, false))
				{
					if (!allowMove &&
						(!existing.IsInRange(self.CenterPosition, a.MaxRange()) ||
						(a.Weapon.MinRange != WDist.Zero && existing.IsInRange(self.CenterPosition, a.Weapon.MinRange))))
						continue;

					valid = true;
					break;
				}

				if (!valid)
					continue;

				if (!allowTurn && !ab.TargetInFiringArc(self, existing, ab.Info.FacingTolerance))
					continue;

				return true;
			}

			return false;
		}

		Actor ScanGreatestThreat(Actor self, AutoTarget autoTarget, AttackBase ab, bool allowMove, bool allowTurn)
		{
			var maxRange = ab.GetMaximumRange();
			var maxRangeLeptons = maxRange.Length / 4;
			if (maxRangeLeptons <= 0)
				return null;

			var guardRadiusLeptons = allowMove && info.GuardRange > 0 ? info.GuardRange * 256 : 0;
			var scanCells = guardRadiusLeptons == 0 ? maxRangeLeptons / 256 + 1 : info.GuardRange;
			var canTargetAir = ab.Armaments.Any(a => !a.IsTraitDisabled && a.Weapon.ValidTargets.Contains("Air"));
			IEnumerable<Actor> airborne = canTargetAir ? RocketeerAirTracker.For(self.World).Query(self.Location, scanCells) : Array.Empty<Actor>();
			var map = self.World.Map;
			var actorMap = self.World.ActorMap;
			var layers = self.World.GetCustomMovementLayers();
			var hasBridgeLayer = layers.Length > CustomMovementLayerType.ElevatedBridge && layers[CustomMovementLayerType.ElevatedBridge] != null;

			return NativeThreatSearch.Find(
				self.Location,
				scanCells,
				airborne,
				actor => EvaluateAndScore(self, autoTarget, ab, actor, guardRadiusLeptons, allowMove, allowTurn),
				cell =>
				{
					if (!map.ContainsPlayableCell(cell))
						return (null, 0);

					var lower = actorMap.GetActorsAt(cell);
					var upper = hasBridgeLayer ? actorMap.GetActorsAt(new CPos(cell.X, cell.Y, CustomMovementLayerType.ElevatedBridge)) : Enumerable.Empty<Actor>();
					return NativeThreatSearch.FindInCell(
						self,
						lower,
						upper,
						a => info.Shared.Profiles.TryGetValue(a.Info, out var p) ? p.Kind : 0,
						a => a.Owner.IsAlliedWith(self.Owner),
						a => EvaluateAndScore(self, autoTarget, ab, a, guardRadiusLeptons, allowMove, allowTurn));
				});
		}

		int? EvaluateAndScore(Actor self, AutoTarget autoTarget, AttackBase ab, Actor target, int radiusLeptons, bool allowMove, bool allowTurn)
		{
			if (target == self || target.IsDead || !target.IsInWorld || !info.Shared.Profiles.TryGetValue(target.Info, out var profile))
				return null;

			if (target.Owner.IsAlliedWith(self.Owner) || !target.CanBeViewedByPlayer(self.Owner))
				return null;

			foreach (var deat in target.TraitsImplementing<IDisableEnemyAutoTarget>())
				if (deat.DisableEnemyAutoTarget(target, self))
					return null;

			var disguise = target.EffectiveOwner;
			if (disguise is Mirage)
			{
				if (!target.AppearsHostileTo(self))
					return null;
			}
			else if (disguise?.Disguised == true)
			{
				if (disguiseDetection.IsConcealed(target, self.Owner) && !info.DetectsDisguise)
					return null;
			}

			var targetValue = Target.FromActor(target);
			var armaments = ab.ChooseArmamentsForTarget(targetValue, false);
			var hasValidWeapon = false;
			var inWeaponRange = false;
			foreach (var arm in armaments)
			{
				hasValidWeapon = true;
				if (targetValue.IsInRange(self.CenterPosition, arm.MaxRange()) &&
					(arm.Weapon.MinRange == WDist.Zero || !targetValue.IsInRange(self.CenterPosition, arm.Weapon.MinRange)))
				{
					inWeaponRange = true;
					break;
				}
			}

			if (!hasValidWeapon)
				return null;

			if (!allowMove && !inWeaponRange)
				return null;

			if (!allowTurn && !ab.TargetInFiringArc(self, targetValue, ab.Info.FacingTolerance))
				return null;

			var fromCell = self.Location;
			var targetCell = target.Location;
			var fromFlags = bridges.Flags(fromCell);
			var targetFlags = bridges.Flags(targetCell);
			var fromPos = Rocketeer.FromWorld(self.CenterPosition);
			var targetPos = target.TraitOrDefault<Rocketeer>()?.HostPosition ?? Rocketeer.FromWorld(target.CenterPosition);
			GetTargetWeaponEffectiveness(target, self, out var targetHasWeapon, out _);

			// Human players in Guard (Defend) ignore unarmed buildings; AttackAnything / AssaultMove permits them.
			var ignoreUnarmedBuildings = !self.Owner.IsBot && self.Owner.Playable
				&& autoTarget.Stance < UnitStance.AttackAnything
				&& !self.IsConditionActive("assault-move");

			var filterState = new NativeThreatFilter.State
			{
				Kind = profile.Kind,
				FireError = 0,
				HP = target.TraitOrDefault<IHealth>()?.HP ?? 0,
				Mask = 0x80C6,
				Radius = radiusLeptons,
				OnMap = true,
				LegalTarget = profile.Legal,
				Insignificant = profile.Insignificant,
				Passive = target.Owner.NonCombatant,
				IgnoredBuilding = profile.Invisible,
				InAir = RocketeerTargetRules.InAir(target),
				Human = ignoreUnarmedBuildings,
				TargetWeapon = targetHasWeapon,
				TargetThreatPosed = profile.Threat,
				WeaponRange = inWeaponRange,
				BridgeFrom = (fromFlags & 0x100) != 0,
				BridgeTarget = (targetFlags & 0x100) != 0,
				OnBridgeFrom = self.CenterPosition.Z >= self.World.Map.CenterOfCell(fromCell).Z + 4 * 724,
				OnBridgeTarget = target.CenterPosition.Z >= self.World.Map.CenterOfCell(targetCell).Z + 4 * 724,
				From = fromPos,
				Position = targetPos
			};

			if (!NativeThreatFilter.Accept(filterState))
				return null;

			var score = (int)ComputeRawScore(self, ab, target);
			return score == 0 ? null : Math.Max(1, score);
		}

		double ComputeRawScore(Actor self, AttackBase ab, Actor target)
		{
			if (!info.Shared.Profiles.TryGetValue(target.Info, out var profile))
				return 0;

			var health = target.TraitOrDefault<IHealth>();
			if (health == null || profile.Strength <= 0)
				return 0;

			GetTargetWeaponEffectiveness(self, target, out var hasMyWeapon, out var myVersus);
			GetTargetWeaponEffectiveness(target, self, out var hasTargetWeapon, out var targetVersus);

			var fromPos = Rocketeer.FromWorld(self.CenterPosition);
			var targetPos = target.TraitOrDefault<Rocketeer>()?.HostPosition ?? Rocketeer.FromWorld(target.CenterPosition);
			var weaponRangeLeptons = ab.GetMaximumRangeVersusTarget(Target.FromActor(target)).Length / 4;
			if (weaponRangeLeptons <= 0)
				weaponRangeLeptons = ab.GetMaximumRange().Length / 4;

			var preferredEnemy = self.Owner.PlayerActor.TraitOrDefault<RocketeerPlayerThreatData>()?.ReadPreferredEnemy();
			var values = new RocketeerTargetScore.Values
			{
				Coefficients = info.Coefficients,
				TargetClass = profile.Kind,
				TargetHP = health.HP,
				TargetStrength = profile.Strength,
				WeaponRange = weaponRangeLeptons,
				GuardRange = info.GuardRange * 256,
				MyVersus = myVersus,
				TargetVersus = targetVersus,
				SpecialThreat = profile.Special,
				EnemyHouseBonus = info.Shared.EnemyHouseBonus,
				HasTargetType = true,
				HasMyWeapon = hasMyWeapon,
				HasTargetWeapon = hasTargetWeapon,
				TargetAimsAtSelf = IsAimingAt(target, self),
				SelectedEnemy = preferredEnemy != null && target.Owner == preferredEnemy
			};

			return RocketeerTargetScore.Calculate(fromPos, targetPos, values);
		}

		static bool IsAimingAt(Actor shooter, Actor candidate)
		{
			foreach (var af in shooter.TraitsImplementing<AttackFollow>())
			{
				if (af.IsTraitDisabled)
					continue;
				if (af.RequestedTarget.Type == TargetType.Actor && af.RequestedTarget.Actor == candidate)
					return true;
				if (af.OpportunityTarget.Type == TargetType.Actor && af.OpportunityTarget.Actor == candidate)
					return true;
			}

			return shooter.CurrentActivity?.GetTargets(shooter).Any(t => t.Type == TargetType.Actor && t.Actor == candidate) == true;
		}

		static bool IsTargetInArmamentRange(Actor self, AttackBase ab, in Target target)
		{
			foreach (var arm in ab.ChooseArmamentsForTarget(target, false))
				if (target.IsInRange(self.CenterPosition, arm.MaxRange()) &&
					(arm.Weapon.MinRange == WDist.Zero || !target.IsInRange(self.CenterPosition, arm.Weapon.MinRange)))
					return true;

			return false;
		}

		void GetTargetWeaponEffectiveness(Actor shooter, Actor target, out bool hasWeapon, out double effectiveness)
		{
			hasWeapon = false;
			effectiveness = 0;

			var native = info.Shared.Native;
			var targetType = native.Type(target);
			var armor = targetType != null
				? targetType.GetValue("Armor", "none")
				: target.Info.TraitInfoOrDefault<ArmorInfo>()?.Type?.ToLowerInvariant() ?? "none";
			var weapon = SelectGeneralNativeWeapon(native, shooter, target, armor);
			if (weapon == null)
				return;

			hasWeapon = true;
			effectiveness = native.ArmorVs(weapon, armor);
		}

		static IniSection SelectGeneralNativeWeapon(RocketeerTargetRules native, Actor shooter, Actor target, string targetArmor)
		{
			var type = native.Type(shooter);
			if (type == null)
				return null;

			IniSection ReadSlot(int index)
			{
				var key = RocketeerTargetRules.GetInt(type, "TurretCount", 0) > 0 ? "Weapon" + (index + 1) : index == 0 ? "Primary" : "Secondary";
				var elite = shooter.IsConditionActive("rank-elite") ? ReadWeaponSection(native, type, "Elite" + key) : null;
				return elite ?? ReadWeaponSection(native, type, key);
			}

			var turrets = RocketeerTargetRules.GetInt(type, "TurretCount", 0);
			if (turrets > 0)
			{
				var index = 0;
				if (!RocketeerTargetRules.GetBool(type, "IsChargeTurret", false) && RocketeerTargetRules.GetBool(type, "Gunner", false))
				{
					var cargo = shooter.TraitOrDefault<Cargo>();
					var passenger = cargo?.Passengers.FirstOrDefault();
					if (passenger != null)
					{
						var passengerType = native.Type(passenger);
						if (passengerType != null)
						{
							index = RocketeerTargetRules.GetInt(passengerType, "IFVMode", 0);
							if (index < 0 || index >= 15)
								index = 0;
						}
					}
				}

				return ReadSlot(index);
			}

			var shooterClass = native.Class(shooter);
			if (shooterClass == 15 && RocketeerTargetRules.GetBool(type, "DeployFire", false))
			{
				var deploy = shooter.TraitOrDefault<GrantConditionOnDeploy>();
				var timed = shooter.Info.TraitInfoOrDefault<GrantTimedConditionOnDeployInfo>();
				var deployed = deploy != null
					? deploy.DeployState is DeployState.Deploying or DeployState.Deployed
					: timed != null && shooter.IsConditionActive(timed.DeployedCondition) != shooter.IsConditionActive(timed.DeployingCondition);
				if (deployed)
					return ReadSlot(RocketeerTargetRules.GetInt(type, "DeployFireWeapon", 1));
			}

			var primary = ReadSlot(0);
			var secondary = ReadSlot(1);
			if (primary == null || secondary == null || RocketeerTargetRules.GetBool(secondary, "NeverUse", false))
				return primary;

			if (shooterClass == 6)
			{
				var cargo = shooter.TraitOrDefault<Cargo>();
				if (RocketeerTargetRules.GetBool(type, "CanBeOccupied", false) && cargo?.PassengerCount > 0)
					return cargo.Passengers.First().Owner.Faction.Side == "Soviets" ? secondary : primary;
			}

			if (target == null)
				return primary;

			var primaryVs = native.ArmorVs(primary, targetArmor);
			var secondaryVs = native.ArmorVs(secondary, targetArmor);
			var projName = secondary.GetValue("Projectile", null);
			var secondaryAA = !string.IsNullOrEmpty(projName) && RocketeerTargetRules.GetBool(native.Section(projName), "AA", false);
			var airborne = RocketeerTargetRules.InAir(target);
			var terrainType = target.World.Map.GetTerrainInfo(target.Location).Type;
			var terrain = terrainType == "Water" ? 2 : terrainType == "Beach" ? 6 : 0;

			var selected = RocketeerTargetRules.SelectWeapon(new RocketeerTargetRules.WeaponSelection
			{
				Primary = true,
				Secondary = true,
				NeverUse = false,
				AreaFire = RocketeerTargetRules.GetBool(secondary, "AreaFire", false),
				Airborne = airborne,
				SecondaryAA = secondaryAA,
				PrimaryVersus = primaryVs,
				SecondaryVersus = secondaryVs,
				TurretCount = 0,
				CurrentWeapon = -1,
				ShooterClass = shooterClass,
				TargetClass = native.Class(target),
				HasTarget = true,
				TargetIsTechno = native.Class(target) != 0,
				Terrain = terrain,
				OnBridge = target.Location.Layer == CustomMovementLayerType.ElevatedBridge,
				NavalWeapon = -1
			});

			return selected == 1 ? secondary : primary;
		}

		static IniSection ReadWeaponSection(RocketeerTargetRules native, IniSection type, string key)
		{
			var name = type?.GetValue(key, null);
			return string.IsNullOrEmpty(name) || string.Equals(name, "none", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(name, "<none>", StringComparison.OrdinalIgnoreCase) ? null : native.Section(name);
		}

		List<MiniYamlNode> IGameSaveTraitData.IssueTraitData(Actor actor)
		{
			return new List<MiniYamlNode>
			{
				new MiniYamlNode("WorldTick", FieldSaver.FormatValue(actor.World.WorldTick)),
				new MiniYamlNode("NextScanTick", FieldSaver.FormatValue(nextScanTick))
			};
		}

		void IGameSaveTraitData.ResolveTraitData(Actor actor, List<MiniYamlNode> data)
		{
			if (actor.World.IsReplay)
				return;

			var nodes = data.ToDictionary(n => n.Key, n => n.Value.Value);
			if (FieldLoader.GetValue<int>("WorldTick", nodes["WorldTick"]) != actor.World.WorldTick)
				return;

			nextScanTick = FieldLoader.GetValue<int>("NextScanTick", nodes["NextScanTick"]);
		}
	}
}
