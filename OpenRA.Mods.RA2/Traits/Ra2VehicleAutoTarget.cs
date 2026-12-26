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
				var buildingInfo = actor.TraitInfoOrDefault<BuildingInfo>();
				var isBuilding = buildingInfo != null;
				var buildingRadius = isBuilding ? (buildingInfo.Dimensions.X + buildingInfo.Dimensions.Y) * 64 : 0;
				var isRocketeer = actor.HasTraitInfo<RocketeerInfo>();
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
						Armor = type.GetValue("Armor", "none"),
						BuildingRadius = buildingRadius,
						IsRocketeer = isRocketeer,
						IsBuilding = isBuilding
					});
					continue;
				}

				// Fallback profile for YR/mod combat actors not listed in the loaded rules*.ini so tanks never ignore them!
				var healthInfo = actor.TraitInfoOrDefault<HealthInfo>();
				if (healthInfo == null || !actor.HasTraitInfo<ITargetableInfo>())
					continue;
				if (!actor.HasTraitInfo<ValuedInfo>() && !actor.HasTraitInfo<AttackBaseInfo>() && !actor.HasTraitInfo<MobileInfo>() && !actor.HasTraitInfo<AircraftInfo>())
					continue;

				var fallbackKind = isBuilding ? 6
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
					Armor = armorType,
					BuildingRadius = buildingRadius,
					IsRocketeer = isRocketeer,
					IsBuilding = isBuilding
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
		Player cachedThreatOwner;
		RocketeerPlayerThreatData cachedThreatData;
		bool hasIfvRepairCondition;
		bool hasElevatedBridgeLayer;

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
			hasIfvRepairCondition = self.Info.TraitInfos<CargoInfo>().Any(c => c.PassengerConditions.Values.Contains("ifv-repair"));
			if (info.Loaded)
			{
				disguiseDetection = RocketeerDisguiseDetection.For(self.World, info.Shared.DetectorRanges, info.Shared.Profiles);
				bridges = JumpjetBridgeMap.For(self.World);
				var layers = self.World.GetCustomMovementLayers();
				hasElevatedBridgeLayer = layers != null && layers.Length > CustomMovementLayerType.ElevatedBridge
					&& layers[CustomMovementLayerType.ElevatedBridge] != null;
			}
		}

		bool IAutoTargetProvider.IsScanOnCooldown(Actor self)
		{
			return info.Loaded && !hasIfvRepairCondition && self.World.WorldTick < nextScanTick;
		}

		bool IAutoTargetProvider.TryScanForTarget(Actor self, AutoTarget autoTarget, bool allowMove, bool allowTurn, bool ignoreScanInterval, out Target target)
		{
			target = Target.Invalid;
			if (!info.Loaded)
				return false;

			// Engineer IFV targets friendly damaged vehicles for repair rather than enemies.
			if (hasIfvRepairCondition && self.IsConditionActive("ifv-repair"))
				return false;

			if (!info.CanPassiveAcquire || autoTarget.Stance < UnitStance.Defend || !autoTarget.HasActiveAttackBase())
				return true;

			// (Target_Something_Nearby): retain an existing valid, in-range, legal target without switching.
			for (var i = 0; i < overrideAutoTarget.Length; i++)
			{
				if (overrideAutoTarget[i].TryGetAutoTargetOverride(self, out var existing) && IsRetainedTargetValid(self, autoTarget, existing, allowMove, allowTurn))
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

			var attackBases = autoTarget.AllAttackBases;
			for (var i = 0; i < attackBases.Length; i++)
			{
				var ab = attackBases[i];
				if (ab.IsTraitDisabled || ab.UnforcedAttackTargetStances() == PlayerRelationship.None)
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
			AttackBase ab = null;
			var attackBases = autoTarget.AllAttackBases;
			for (var i = 0; i < attackBases.Length; i++)
			{
				var candidate = attackBases[i];
				if (!candidate.IsTraitDisabled && candidate.HasAnyValidWeapons(attackerTarget))
				{
					ab = candidate;
					break;
				}
			}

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
			for (var i = 0; i < attackBases.Length; i++)
			{
				var attackBase = attackBases[i];
				if (!attackBase.IsTraitDisabled)
					attackBase.AttackTarget(attackerTarget, AttackSource.AutoTarget, false, autoTarget.AllowMove);
			}

			return true;
		}

		struct DisableAutoTargetVisitor : ITraitVisitor<IDisableEnemyAutoTarget>
		{
			public Actor Target;
			public Actor Self;
			public bool Disabled;

			public bool Visit(IDisableEnemyAutoTarget trait)
			{
				if (trait.DisableEnemyAutoTarget(Target, Self))
				{
					Disabled = true;
					return false;
				}

				return true;
			}
		}

		struct AttackFollowAimVisitor : ITraitVisitor<AttackFollow>
		{
			public Actor Candidate;
			public bool Aiming;

			public bool Visit(AttackFollow af)
			{
				if (af.IsTraitDisabled)
					return true;

				if ((af.RequestedTarget.Type == TargetType.Actor && af.RequestedTarget.Actor == Candidate)
					|| (af.OpportunityTarget.Type == TargetType.Actor && af.OpportunityTarget.Actor == Candidate))
				{
					Aiming = true;
					return false;
				}

				return true;
			}
		}

		RocketeerPlayerThreatData GetThreatData()
		{
			var owner = self.Owner;
			if (cachedThreatOwner != owner)
			{
				cachedThreatOwner = owner;
				cachedThreatData = owner.PlayerActor.TraitOrDefault<RocketeerPlayerThreatData>();
			}

			return cachedThreatData;
		}

		static bool IsDisabledByAutoTargetTrait(Actor target, Actor self)
		{
			if (!target.World.HasAnyTrait<IDisableEnemyAutoTarget>())
				return false;

			var visitor = new DisableAutoTargetVisitor { Target = target, Self = self };
			target.VisitTraits<IDisableEnemyAutoTarget, DisableAutoTargetVisitor>(ref visitor);
			return visitor.Disabled;
		}

		bool IsRetainedTargetValid(Actor self, AutoTarget autoTarget, in Target existing, bool allowMove, bool allowTurn)
		{
			if (!existing.IsValidFor(self))
				return false;

			Player targetOwner = null;
			if (existing.Type == TargetType.Actor)
			{
				var actor = existing.Actor;
				if (actor.IsDead || !actor.IsInWorld || actor.Owner.IsAlliedWith(self.Owner) || !actor.CanBeViewedByPlayer(self.Owner))
					return false;

				if (actor.EffectiveOwner is Mirage && !actor.AppearsHostileTo(self))
					return false;

				if (IsDisabledByAutoTargetTrait(actor, self))
					return false;

				targetOwner = actor.Owner;
			}
			else if (existing.Type == TargetType.FrozenActor)
				targetOwner = existing.FrozenActor.Owner;

			var selfPos = self.CenterPosition;
			var attackBases = autoTarget.AllAttackBases;
			for (var i = 0; i < attackBases.Length; i++)
			{
				var ab = attackBases[i];
				if (ab.IsTraitDisabled)
					continue;

				var valid = false;
				var cached = ab.CachedArmaments;
				if (cached != null)
				{
					if (existing.Type != TargetType.Terrain && existing.Type != TargetType.Invalid && !existing.RequiresForceFire)
					{
						for (var j = 0; j < cached.Length; j++)
						{
							var a = cached[j];
							if (!ab.CanArmamentTarget(a, existing, false, targetOwner))
								continue;

							if (!allowMove &&
								(!existing.IsInRange(selfPos, a.MaxRange()) ||
								(a.Weapon.MinRange != WDist.Zero && existing.IsInRange(selfPos, a.Weapon.MinRange))))
								continue;

							valid = true;
							break;
						}
					}
				}
				else
				{
					foreach (var a in ab.ChooseArmamentsForTarget(existing, false))
					{
						if (!allowMove &&
							(!existing.IsInRange(selfPos, a.MaxRange()) ||
							(a.Weapon.MinRange != WDist.Zero && existing.IsInRange(selfPos, a.Weapon.MinRange))))
							continue;

						valid = true;
						break;
					}
				}

				if (!valid)
					continue;

				if (!allowTurn && !ab.TargetInFiringArc(self, existing, ab.Info.FacingTolerance))
					continue;

				return true;
			}

			return false;
		}

		struct VehicleScanContext
		{
			public WPos SelfPos;
			public JumpjetPosition FromPos;
			public bool BridgeFrom;
			public bool OnBridgeFrom;
			public bool SelfInAir;
			public bool IgnoreUnarmedBuildings;
			public bool HasAnyDisableEnemyAutoTarget;
			public Player PreferredEnemy;
			public Armament[] CachedArmaments;
			public int MaxWeaponRangeLeptons;
			public int MaxAirDeltaWDist;
		}

		struct VehicleThreatScanner : NativeThreatSearch.IThreatCellScanner, NativeThreatSearch.ICellCandidateScorer
		{
			public Ra2VehicleAutoTarget OwnerTrait;
			public Actor Self;
			public Player SelfOwner;
			public AutoTarget AutoTarget;
			public AttackBase AttackBase;
			public Map Map;
			public IActorMap ActorMap;
			public OpenRA.Traits.ActorMapInfluenceNode[] GroundInfluenceArr;
			public int MapWidth;
			public int MapHeight;
			public bool IsIso;
			public Dictionary<ActorInfo, RocketeerNativeTargetsInfo.Profile> Profiles;
			public int GuardRadiusLeptons;
			public bool AllowMove;
			public bool AllowTurn;
			public bool HasBridgeActors;
			public VehicleScanContext Context;

			public int Kind(Actor a) => Profiles.TryGetValue(a.Info, out var p) ? p.Kind : 0;

			public bool IsAllied(Actor a) => a.Owner == SelfOwner || a.Owner.IsAlliedWith(SelfOwner);

			public int? Score(Actor a) => OwnerTrait.EvaluateAndScore(Self, AutoTarget, AttackBase, a, GuardRadiusLeptons, AllowMove, AllowTurn, in Context, hasCachedTraits: false, cachedRocketeer: null, cachedHealth: null);

			public int? ScoreAir(in RocketeerAirTracker.AirEntry entry)
			{
				var a = entry.Actor;
				if (a == Self || a.Owner == SelfOwner || a.Owner.IsAlliedWith(SelfOwner))
					return null;

				var pos = a.CenterPosition;
				var dx = pos.X - Context.SelfPos.X;
				if (dx > Context.MaxAirDeltaWDist || dx < -Context.MaxAirDeltaWDist)
					return null;
				var dy = pos.Y - Context.SelfPos.Y;
				if (dy > Context.MaxAirDeltaWDist || dy < -Context.MaxAirDeltaWDist)
					return null;

				return OwnerTrait.EvaluateAndScore(Self, AutoTarget, AttackBase, a, GuardRadiusLeptons, AllowMove, AllowTurn, in Context, hasCachedTraits: true, entry.Rocketeer, entry.Health);
			}

			public (Actor Actor, int Score) ScanGroundCell(CPos cell)
			{
				if (GroundInfluenceArr != null && IsIso && !HasBridgeActors)
				{
					if (cell.X < cell.Y)
						return (null, 0);

					var u = (cell.X - cell.Y) >> 1;
					var v = cell.X + cell.Y;
					if ((uint)u >= (uint)MapWidth || (uint)v >= (uint)MapHeight)
						return (null, 0);

					var head = GroundInfluenceArr[v * MapWidth + u];
					if (head == null)
						return (null, 0);

					if (head.Next == null)
					{
						var a = head.Actor;
						if (a == Self || a.Owner == SelfOwner || a.Owner.IsAlliedWith(SelfOwner))
							return (null, 0);

						if (!Map.ContainsPlayableCell(cell))
							return (null, 0);

						if (Kind(a) == 0)
							return (null, 0);

						var singleScore = Score(a);
						return singleScore.HasValue ? (a, singleScore.Value) : (null, 0);
					}

					var anyNonAllied = false;
					for (var node = head; node != null; node = node.Next)
					{
						var a = node.Actor;
						if (a != Self && a.Owner != SelfOwner && !a.Owner.IsAlliedWith(SelfOwner))
						{
							anyNonAllied = true;
							break;
						}
					}

					if (!anyNonAllied || !Map.ContainsPlayableCell(cell))
						return (null, 0);

					return NativeThreatSearch.FindInCell(Self, head, ref this);
				}

				if (!Map.ContainsPlayableCell(cell))
					return (null, 0);

				if (HasBridgeActors)
				{
					var upperCell = new CPos(cell.X, cell.Y, CustomMovementLayerType.ElevatedBridge);
					if (ActorMap.AnyActorsAt(upperCell))
						return NativeThreatSearch.FindInCell(Self, ActorMap.GetActorsAt(upperCell), ref this);
				}

				if (!ActorMap.AnyActorsAt(cell))
					return (null, 0);

				return NativeThreatSearch.FindInCell(Self, ActorMap.GetActorsAt(cell), ref this);
			}
		}

		Actor ScanGreatestThreat(Actor self, AutoTarget autoTarget, AttackBase ab, bool allowMove, bool allowTurn)
		{
			var maxRange = ab.GetMaximumRange();
			var maxRangeLeptons = maxRange.Length / 4;
			if (maxRangeLeptons <= 0)
				return null;

			var guardRadiusLeptons = allowMove && info.GuardRange > 0 ? info.GuardRange * 256 : 0;
			var scanCells = guardRadiusLeptons == 0 ? maxRangeLeptons / 256 + 1 : info.GuardRange;
			var canTargetAir = false;
			var cachedArmaments = ab.CachedArmaments;
			if (cachedArmaments != null)
			{
				for (var i = 0; i < cachedArmaments.Length; i++)
				{
					var arm = cachedArmaments[i];
					if (!arm.IsTraitDisabled && arm.Weapon.ValidTargets.Contains("Air"))
					{
						canTargetAir = true;
						break;
					}
				}
			}
			else
			{
				foreach (var arm in ab.Armaments)
				{
					if (!arm.IsTraitDisabled && arm.Weapon.ValidTargets.Contains("Air"))
					{
						canTargetAir = true;
						break;
					}
				}
			}

			var actorMap = self.World.ActorMap;
			var concreteMap = actorMap as ActorMap;
			var hasNonAlliedGround = concreteMap == null || concreteMap.HasAnyNonAlliedInCellRange(self.Location, scanCells, self.Owner);
			if (!canTargetAir && !hasNonAlliedGround)
				return null;

			var map = self.World.Map;
			var selfPos = self.CenterPosition;
			var fromCell = self.Location;
			var fromPos = Rocketeer.FromWorld(selfPos);
			var fromCenterZ = map.CenterOfCell(fromCell).Z;
			var bridgeFrom = (bridges.Flags(fromCell) & 0x100) != 0;
			var context = new VehicleScanContext
			{
				SelfPos = selfPos,
				FromPos = fromPos,
				BridgeFrom = bridgeFrom,
				OnBridgeFrom = bridgeFrom && selfPos.Z >= fromCenterZ + 4 * 724,
				SelfInAir = (fromPos.Z - (int)((long)fromCenterZ * 104 / 724)) >= 208,
				IgnoreUnarmedBuildings = !self.Owner.IsBot && self.Owner.Playable
					&& autoTarget.Stance < UnitStance.AttackAnything
					&& !self.IsConditionActive("assault-move"),
				HasAnyDisableEnemyAutoTarget = self.World.HasAnyTrait<IDisableEnemyAutoTarget>(),
				PreferredEnemy = GetThreatData()?.ReadPreferredEnemy(),
				CachedArmaments = cachedArmaments,
				MaxWeaponRangeLeptons = maxRangeLeptons,
				MaxAirDeltaWDist = (guardRadiusLeptons > 0 ? guardRadiusLeptons * 4 : maxRange.Length) + 1024
			};

			var airTracker = canTargetAir ? RocketeerAirTracker.For(self.World) : null;
			var scanner = new VehicleThreatScanner
			{
				OwnerTrait = this,
				Self = self,
				SelfOwner = self.Owner,
				AutoTarget = autoTarget,
				AttackBase = ab,
				Map = map,
				ActorMap = actorMap,
				GroundInfluenceArr = concreteMap?.RawGroundInfluence,
				MapWidth = map.MapSize.X,
				MapHeight = map.MapSize.Y,
				IsIso = map.Grid.Type == MapGridType.RectangularIsometric,
				Profiles = info.Shared.Profiles,
				GuardRadiusLeptons = guardRadiusLeptons,
				AllowMove = allowMove,
				AllowTurn = allowTurn,
				HasBridgeActors = hasElevatedBridgeLayer && (concreteMap == null || concreteMap.HasElevatedBridgeActors),
				Context = context
			};

			return NativeThreatSearch.Find(fromCell, scanCells, airTracker, ref scanner, airOnly: !hasNonAlliedGround);
		}

		int? EvaluateAndScore(Actor self, AutoTarget autoTarget, AttackBase ab, Actor target, int radiusLeptons, bool allowMove, bool allowTurn, in VehicleScanContext ctx, bool hasCachedTraits, Rocketeer cachedRocketeer, IHealth cachedHealth)
		{
			if (target == self || target.IsDead || !target.IsInWorld || !info.Shared.Profiles.TryGetValue(target.Info, out var profile))
				return null;

			if (target.Owner.IsAlliedWith(self.Owner))
				return null;

			if (!profile.Legal || target.Owner.NonCombatant || (profile.Insignificant && profile.Kind != 6))
				return null;

			if (profile.Kind == 6 && profile.Invisible)
				return null;

			var targetRocketeer = hasCachedTraits ? cachedRocketeer : (profile.IsRocketeer ? target.TraitOrDefault<Rocketeer>() : null);
			var targetPos = targetRocketeer != null ? targetRocketeer.HostPosition : Rocketeer.FromWorld(target.CenterPosition);
			if (radiusLeptons > 0 && !RocketeerWeaponRange.Contains(ctx.FromPos, targetPos, radiusLeptons))
				return null;

			var targetValue = Target.FromActor(target);
			var hasValidWeapon = false;
			var inWeaponRange = false;
			var maxValidRange = WDist.Zero;
			var maxFallbackRange = WDist.Zero;
			var cachedArmaments = ctx.CachedArmaments;
			if (cachedArmaments != null)
			{
				if (!targetValue.RequiresForceFire)
				{
					var targetOwner = target.Owner;
					for (var i = 0; i < cachedArmaments.Length; i++)
					{
						var arm = cachedArmaments[i];
						if (!ab.CanArmamentTarget(arm, targetValue, false, targetOwner))
							continue;

						hasValidWeapon = true;
						var armMax = arm.MaxRange();
						if (armMax > maxFallbackRange)
							maxFallbackRange = armMax;
						if (!arm.IsTraitPaused && armMax > maxValidRange)
							maxValidRange = armMax;

						if (!inWeaponRange && targetValue.IsInRange(ctx.SelfPos, armMax) &&
							(arm.Weapon.MinRange == WDist.Zero || !targetValue.IsInRange(ctx.SelfPos, arm.Weapon.MinRange)))
							inWeaponRange = true;
					}
				}
			}
			else
			{
				foreach (var arm in ab.ChooseArmamentsForTarget(targetValue, false))
				{
					hasValidWeapon = true;
					var armMax = arm.MaxRange();
					if (armMax > maxFallbackRange)
						maxFallbackRange = armMax;
					if (!arm.IsTraitPaused && armMax > maxValidRange)
						maxValidRange = armMax;

					if (!inWeaponRange && targetValue.IsInRange(ctx.SelfPos, armMax) &&
						(arm.Weapon.MinRange == WDist.Zero || !targetValue.IsInRange(ctx.SelfPos, arm.Weapon.MinRange)))
						inWeaponRange = true;
				}
			}

			if (!hasValidWeapon)
				return null;

			if (!inWeaponRange && (!allowMove || radiusLeptons == 0))
				return null;

			if (!target.CanBeViewedByPlayer(self.Owner))
				return null;

			if (ctx.HasAnyDisableEnemyAutoTarget)
			{
				var visitor = new DisableAutoTargetVisitor { Target = target, Self = self };
				target.VisitTraits<IDisableEnemyAutoTarget, DisableAutoTargetVisitor>(ref visitor);
				if (visitor.Disabled)
					return null;
			}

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

			if (!allowTurn && !ab.TargetInFiringArc(self, targetValue, ab.Info.FacingTolerance))
				return null;

			var health = hasCachedTraits ? cachedHealth : target.TraitOrDefault<IHealth>();
			if (health == null || health.HP == 0 || profile.Strength <= 0)
				return null;

			var targetCell = target.Location;
			var targetCenterZ = self.World.Map.CenterOfCell(targetCell).Z;
			var inAir = targetRocketeer != null
				? targetRocketeer.Motion.Position.Z - ((IJumpjetWorld)targetRocketeer).FloorHeight(targetRocketeer.Motion.Position) >= 208
				: (targetPos.Z - (int)((long)targetCenterZ * 104 / 724)) >= 208;
			if ((0x80C6 & (1 << profile.Kind)) == 0 && !inAir)
				return null;

			if (ctx.BridgeFrom && (bridges.Flags(targetCell) & 0x100) != 0)
			{
				var onBridgeTarget = target.CenterPosition.Z >= targetCenterZ + 4 * 724;
				if (ctx.OnBridgeFrom != onBridgeTarget)
					return null;
			}

			info.Shared.Native.GetGeneralWeaponEffectiveness(target, self, ctx.SelfInAir, out var targetHasWeapon, out var targetVersus);
			if (ctx.IgnoreUnarmedBuildings && profile.Kind == 6 && !inAir && (!targetHasWeapon || profile.Threat == 0))
				return null;

			info.Shared.Native.GetGeneralWeaponEffectiveness(self, target, inAir, out var hasMyWeapon, out var myVersus);

			var weaponRangeWDist = maxValidRange != WDist.Zero ? maxValidRange : maxFallbackRange;
			var weaponRangeLeptons = weaponRangeWDist.Length / 4;
			if (weaponRangeLeptons <= 0)
				weaponRangeLeptons = ctx.MaxWeaponRangeLeptons;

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
				HasTargetWeapon = targetHasWeapon,
				TargetAimsAtSelf = IsAimingAt(target, self),
				SelectedEnemy = ctx.PreferredEnemy != null && target.Owner == ctx.PreferredEnemy
			};

			var score = (int)RocketeerTargetScore.Calculate(ctx.FromPos, targetPos, values);
			return score == 0 ? null : Math.Max(1, score);
		}

		double ComputeRawScore(Actor self, AttackBase ab, Actor target)
		{
			if (!info.Shared.Profiles.TryGetValue(target.Info, out var profile))
				return 0;

			var health = target.TraitOrDefault<IHealth>();
			if (health == null || profile.Strength <= 0)
				return 0;

			info.Shared.Native.GetGeneralWeaponEffectiveness(self, target, null, out var hasMyWeapon, out var myVersus);
			info.Shared.Native.GetGeneralWeaponEffectiveness(target, self, null, out var hasTargetWeapon, out var targetVersus);

			var fromPos = Rocketeer.FromWorld(self.CenterPosition);
			var targetPos = profile.IsRocketeer ? (target.TraitOrDefault<Rocketeer>()?.HostPosition ?? Rocketeer.FromWorld(target.CenterPosition)) : Rocketeer.FromWorld(target.CenterPosition);
			var weaponRangeLeptons = ab.GetMaximumRangeVersusTarget(Target.FromActor(target)).Length / 4;
			if (weaponRangeLeptons <= 0)
				weaponRangeLeptons = ab.GetMaximumRange().Length / 4;

			var preferredEnemy = GetThreatData()?.ReadPreferredEnemy();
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
			var visitor = new AttackFollowAimVisitor { Candidate = candidate };
			shooter.VisitTraits<AttackFollow, AttackFollowAimVisitor>(ref visitor);
			if (visitor.Aiming)
				return true;

			return shooter.CurrentActivity?.TargetsActor(shooter, candidate) == true;
		}

		static bool IsTargetInArmamentRange(Actor self, AttackBase ab, in Target target)
		{
			var selfPos = self.CenterPosition;
			var cached = ab.CachedArmaments;
			if (cached != null)
			{
				if (target.Type == TargetType.Terrain || target.Type == TargetType.Invalid || target.RequiresForceFire)
					return false;

				Player owner = null;
				if (target.Type == TargetType.FrozenActor)
					owner = target.FrozenActor.Owner;
				else if (target.Type == TargetType.Actor)
					owner = target.Actor.Owner;

				for (var i = 0; i < cached.Length; i++)
				{
					var arm = cached[i];
					if (ab.CanArmamentTarget(arm, target, false, owner)
						&& target.IsInRange(selfPos, arm.MaxRange())
						&& (arm.Weapon.MinRange == WDist.Zero || !target.IsInRange(selfPos, arm.Weapon.MinRange)))
						return true;
				}

				return false;
			}

			foreach (var arm in ab.ChooseArmamentsForTarget(target, false))
				if (target.IsInRange(selfPos, arm.MaxRange()) &&
					(arm.Weapon.MinRange == WDist.Zero || !target.IsInRange(selfPos, arm.Weapon.MinRange)))
					return true;

			return false;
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
