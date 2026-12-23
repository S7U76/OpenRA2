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
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.FileFormats;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	public sealed class RocketeerNativeTargetsInfo : TraitInfo, IRulesetLoaded, Requires<RocketeerInfo>, Requires<RocketeerAttackInfo>, Requires<AutoTargetInfo>
	{
		[Desc("Additional unarmed Building actors, using their actual mod Health and Armor for Rocketeer damage only.")]
		public readonly string[] AdditionalBuildingTargets = Array.Empty<string>();
		[Desc("Additional buildings with native INI sections eligible for the unchanged native acquisition filter.")]
		public readonly string[] NativeBuildingTargets = Array.Empty<string>();
		[Desc("Actors excluded from Rocketeer orders, firing and damage, including UI previews.")]
		public readonly string[] ExcludedTargetActors = Array.Empty<string>();

		internal IEnumerable<ActorInfo> AdditionalBuildings(Ruleset rules)
		{
			foreach (var name in AdditionalBuildingTargets)
			{
				if (!rules.Actors.TryGetValue(name, out var actor) || !actor.HasTraitInfo<BuildingInfo>()
					|| actor.TraitInfoOrDefault<HealthInfo>()?.HP is not > 0 || actor.TraitInfoOrDefault<ArmorInfo>()?.Type == null
					|| actor.TraitInfos<ArmamentInfo>().Any() || ExcludedTargetActors.Contains(name))
					throw new YamlException("Rocketeer mapping requires an unarmed Building with explicit Health/Armor: " + name);
				yield return actor;
			}
		}
		internal sealed class Profile
		{
			internal int Kind, Strength, Threat, Power;
			internal bool Legal, Insignificant, Invisible;
			internal double Special;
			internal string Armor;
		}

		internal Dictionary<ActorInfo, Profile> Profiles;
		internal Dictionary<ActorInfo, (int Range, bool Powered)> DetectorRanges;
		internal bool DetectsDisguise;
		internal RocketeerTargetRules Native;
		internal int ScanDelay;
		internal bool CanPassiveAcquire, CanRetaliate, PlayerReturnFire;
		internal int Sight;
		internal bool ScanOnIdle;
		public override object Create(ActorInitializer init) { return new RocketeerNativeTargets(init.Self, this); }

		public void RulesetLoaded(Ruleset rules, ActorInfo info)
		{
			Native = RocketeerTargetRules.For(Game.ModData);
			ScanDelay = RocketeerTargetRules.GetInt(Native.General, "NormalTargetingDelay");
			var source = Native.Section("JUMPJET");
			DetectsDisguise = RocketeerTargetRules.GetBool(source, "DetectDisguise", false);
			CanPassiveAcquire = RocketeerTargetRules.GetBool(source, "CanPassiveAquire", true);
			CanRetaliate = RocketeerTargetRules.GetBool(source, "CanRetaliate", true);
			PlayerReturnFire = RocketeerTargetRules.GetBool(Native.General, "PlayerReturnFire", false);
			Sight = RocketeerTargetRules.GetInt(source, "Sight");
			ScanOnIdle = info.TraitInfo<AutoTargetInfo>().ScanOnIdle;
			var kinds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
			foreach (var (list, kind) in new[] { ("VehicleTypes", 1), ("AircraftTypes", 2), ("BuildingTypes", 6), ("InfantryTypes", 15) })
				foreach (var entry in Native.Section(list)) kinds[entry.Value] = kind;
			var buildings = AdditionalBuildings(rules).ToDictionary(a => a.Name);
			foreach (var name in NativeBuildingTargets)
			{
				if (kinds.ContainsKey(name))
					continue;
				if (!buildings.TryGetValue(name, out var actor))
					throw new YamlException("Native custom building must be an additional unarmed building: " + name);
				var section = Native.Section(name);
				if (RocketeerTargetRules.GetInt(section, "Strength") != actor.TraitInfo<HealthInfo>().HP
					|| !string.Equals(section.GetValue("Armor", null), actor.TraitInfo<ArmorInfo>().Type, StringComparison.OrdinalIgnoreCase))
					throw new YamlException("Native custom building Health/Armor differs from mod data: " + name);
				kinds.Add(name, 6);
			}
			Profiles = new Dictionary<ActorInfo, Profile>();
			DetectorRanges = new Dictionary<ActorInfo, (int, bool)>();
			foreach (var actor in rules.Actors.Values)
			{
				var nativeName = RocketeerTargetRules.ResolveNativeName(actor.Name);
				if (kinds.TryGetValue(nativeName, out var kind) && Native.TryGetSection(nativeName, out var type))
				{
					var detection = RocketeerTargetRules.GetInt(type, "DetectDisguiseRange", 0);
					if (kind == 6 && detection > 0)
						DetectorRanges.Add(actor, (detection, RocketeerTargetRules.GetBool(type, "Powered", false)));
					Profiles.Add(actor, new Profile
					{
						Kind = kind, Strength = RocketeerTargetRules.GetInt(type, "Strength", actor.TraitInfoOrDefault<HealthInfo>()?.HP ?? 100),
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

				var healthInfo = actor.TraitInfoOrDefault<HealthInfo>();
				if (healthInfo == null || !actor.HasTraitInfo<ITargetableInfo>())
					continue;
				if (!actor.HasTraitInfo<ValuedInfo>() && !actor.HasTraitInfo<AttackBaseInfo>() && !actor.HasTraitInfo<MobileInfo>() && !actor.HasTraitInfo<AircraftInfo>())
					continue;

				var fallbackKind = actor.HasTraitInfo<BuildingInfo>() ? 6
					: actor.HasTraitInfo<AircraftInfo>() ? 2
					: actor.TraitInfoOrDefault<MobileInfo>()?.Locomotor == "foot" ? 15
					: 1;
				Profiles.Add(actor, new Profile
				{
					Kind = fallbackKind,
					Strength = Math.Max(1, healthInfo.HP),
					Power = fallbackKind == 6 ? actor.TraitInfos<PowerInfo>().Sum(p => p.Amount) : 0,
					Threat = actor.HasTraitInfo<AttackBaseInfo>() ? 25 : 0,
					Legal = true,
					Insignificant = false,
					Invisible = false,
					Special = 0,
					Armor = actor.TraitInfoOrDefault<ArmorInfo>()?.Type?.ToLowerInvariant() ?? "none"
				});
			}
		}
	}

	// Rocketeer-only native acquisition and retaliation adapter.
	public sealed class RocketeerNativeTargets : IOverrideAutoTarget, INotifyIdle, INotifyDamage, ITick, ISync, IGameSaveTraitData, IIssueOrder
	{
		readonly Actor self;
		readonly Rocketeer movement;
		readonly RocketeerNativeTargetsInfo info;
		readonly RocketeerAirTracker air;
		readonly AutoTarget autoTarget;
		readonly RocketeerAttack attackTrait;
		readonly RocketeerDisguiseDetection disguiseDetection;
		readonly RocketeerTargetScore.Coefficients coefficients;
		readonly double enemyBonus;
		readonly int primaryRangeLeptons;
		readonly bool hasElevatedBridgeLayer;
		readonly Func<Actor, int> kindFunc;
		readonly Func<Actor, bool> alliedFunc;
		[Sync] int nextScanFrame;
		[Sync] Actor pendingRetaliation;
		[Sync] int retaliationTick = -1;
		OpenRA.Activities.Activity pendingActivity;

		public RocketeerNativeTargets(Actor self, RocketeerNativeTargetsInfo info)
		{
			this.self = self;
			this.info = info;
			movement = self.Trait<Rocketeer>();
			air = RocketeerAirTracker.For(self.World);
			autoTarget = self.Trait<AutoTarget>();
			attackTrait = self.Trait<RocketeerAttack>();
			disguiseDetection = RocketeerDisguiseDetection.For(self.World, info.DetectorRanges, info.Profiles);
			coefficients = info.Native.Coefficients(self, true);
			enemyBonus = RocketeerTargetRules.GetDouble(info.Native.General, "EnemyHouseThreatBonus");
			var weapon = info.Native.RawWeapons(self).Primary;
			primaryRangeLeptons = RocketeerTargetRules.GetInt(weapon, "Range") * 256;
			var layers = self.World.GetCustomMovementLayers();
			var upper = CustomMovementLayerType.ElevatedBridge;
			hasElevatedBridgeLayer = layers.Length > upper && layers[upper] != null;
			kindFunc = a => info.Profiles.TryGetValue(a.Info, out var profile) ? profile.Kind : 0;
			alliedFunc = a => a.Owner.IsAlliedWith(self.Owner);
		}

		internal bool Allows(in Target target)
		{
			var actor = target.Type == TargetType.Actor ? target.Actor.Info : target.Type == TargetType.FrozenActor ? target.FrozenActor.Info : null;
			if (actor == null) return true;
			if (info.ExcludedTargetActors.Contains(actor.Name)) return false;
			var owner = target.Type == TargetType.Actor ? target.Actor.Owner : target.FrozenActor.Owner;
			return !info.AdditionalBuildingTargets.Contains(actor.Name)
				|| !owner.NonCombatant && self.Owner.RelationshipWith(owner) == PlayerRelationship.Enemy;
		}

		// Block excluded actors at the UI boundary without changing their own targeting traits.
		sealed class ExcludedTargeter : IOrderTargeter
		{
			readonly RocketeerNativeTargets native;
			internal ExcludedTargeter(RocketeerNativeTargets native) { this.native = native; }
			public string OrderID => null;
			public int OrderPriority => int.MaxValue;
			public bool IsQueued => false;
			public bool CanTarget(Actor actor, in Target target, ref TargetModifiers modifiers, ref string cursor)
			{
				if (native.Allows(target)) return false;
				cursor = "attack-blocked";
				return true;
			}
			public bool TargetOverridesSelection(Actor actor, in Target target, List<Actor> actorsAt, CPos cell, TargetModifiers modifiers) => true;
		}
		IEnumerable<IOrderTargeter> IIssueOrder.Orders { get { yield return new ExcludedTargeter(this); } }
		Order IIssueOrder.IssueOrder(Actor actor, IOrderTargeter order, in Target target, bool queued) => null;

		bool TargetWeapon(Actor target, out bool armed, out double versus, out string unknown)
		{
			if (info.AdditionalBuildingTargets.Contains(target.Info.Name))
			{
				// Rules loading verified there is no Armament; no native weapon/Verses value is fabricated.
				armed = false; versus = 0; unknown = null;
				return true;
			}
			return info.Native.TryWeaponEffectiveness(target, self, out armed, out versus, out unknown);
		}

		bool IOverrideAutoTarget.TryGetAutoTargetOverride(Actor actor, out Target target)
		{
			// AutoTarget also calls this from Damaged: this override must have no scan or RNG side effects.
			target = Target.Invalid;
			return true;
		}

		internal Target Poll(in Target current)
		{
			if (movement.IsTraitDisabled || autoTarget.IsTraitDisabled || attackTrait.IsTraitDisabled || !info.CanPassiveAcquire
				|| autoTarget.Stance < UnitStance.Defend || !movement.IsNativeStep || movement.NativeFrame < nextScanFrame)
				return current;
			nextScanFrame = movement.NativeFrame + info.ScanDelay + self.World.SharedRandom.Next(3);
			// keeps the current target; reload and out-of-range errors do not select a better target.
			if (current.IsValidFor(self) && current.Type == TargetType.Actor && !current.Actor.IsDead
				&& !current.Actor.Owner.IsAlliedWith(self.Owner)
				&& (current.Actor.EffectiveOwner is not Mirage || current.Actor.AppearsHostileTo(self))
				&& attackTrait.HasAnyValidWeapons(current)) return current;
			var candidate = Scan();
			return candidate == null ? Target.Invalid : Target.FromActor(candidate);
		}

		internal Target PollAttackMove(in Target current)
		{
			if (!movement.IsNativeStep || movement.NativeFrame < nextScanFrame) return current;
			// Foot keeps an in-range acquired target without resetting 0x148 or drawing RNG.
			if (current.IsValidFor(self) && attackTrait.HasAnyValidWeapons(current)
				&& RocketeerWeaponRange.Contains(self, current, attackTrait.GetMaximumRange())) return current;
			return Poll(Target.Invalid);
		}

		void INotifyIdle.TickIdle(Actor actor)
		{
			if (!actor.IsIdle || movement.IsTraitDisabled || !movement.IsNativeStep) return;
			attackTrait.PollGuard(movement.NativeFrame, actor.World.SharedRandom.Next);
			var target = info.ScanOnIdle ? Poll(Target.Invalid) : Target.Invalid;
			if (target.IsValidFor(actor)) actor.QueueActivity(attackTrait.GetAttackActivity(actor, AttackSource.AutoTarget, target, false, false));
		}

		internal RocketeerAttackActivity CurrentAttack(OpenRA.Activities.Activity activity)
		{
			// Queued NextActivity orders are not the current native target.
			if (activity?.IsCanceling != false) return null;
			return activity as RocketeerAttackActivity ?? (activity as RocketeerAttackMoveActivity)?.CurrentAttack
				?? (activity as RocketeerRetaliationActivity)?.CurrentAttack;
		}

		void ITick.Tick(Actor actor)
		{
			if (retaliationTick == actor.World.WorldTick) return;
			pendingRetaliation = null; pendingActivity = null;
		}

		void INotifyDamage.Damaged(Actor actor, AttackInfo e)
		{
			var attacker = e.Attacker;
			if (movement.IsTraitDisabled || autoTarget.IsTraitDisabled || autoTarget.Stance < UnitStance.ReturnFire
				|| actor.IsDead || e.Damage.Value < 0 || attacker == null || attacker.IsDead || !attacker.IsInWorld) return;
			var previous = retaliationTick == actor.World.WorldTick ? pendingActivity : self.CurrentActivity;
			var active = CurrentAttack(previous);
			var current = retaliationTick == actor.World.WorldTick && pendingRetaliation != null
				? Target.FromActor(pendingRetaliation) : active?.CurrentTarget ?? Target.Invalid;
			var human = !actor.Owner.IsBot && actor.Owner.Playable;
			var mission = active != null ? (active.Passive ? 5 : 1) : actor.IsIdle ? 5 : 2;
			var target = Target.FromActor(attacker);
			var attack = actor.Trait<RocketeerAttack>();
			if (!info.CanRetaliate || human && current.IsValidFor(actor) || attacker.Owner.IsAlliedWith(actor.Owner)
				|| (attacker.EffectiveOwner is Mirage ? attacker.AppearsFriendlyTo(actor) : disguiseDetection.IsConcealed(attacker, actor.Owner))
				|| !attack.HasAnyValidWeapons(target)) return;
			var weapon = info.Native.RawWeapons(actor).Primary;
			if (RocketeerTargetRules.GetInt(weapon, "Damage", 0) + RocketeerTargetRules.GetInt(weapon, "AmbientDamage", 0) <= 0) return;
			var compare = !human && current.Type == TargetType.Actor && current.IsValidFor(actor);
			if (!NativeRocketeerTargeting.Retaliates(human, mission, current.IsValidFor(actor), info.CanRetaliate,
				info.PlayerReturnFire, false, true, compare ? RawScore(current.Actor) : 0, compare ? RawScore(attacker) : 0)) return;
			var inRange = RocketeerWeaponRange.Contains(actor, target, attack.GetMaximumRange());
			if (human && !inRange && !NativeRocketeerTargeting.WithinSight(movement.HostPosition,
				attacker.TraitOrDefault<Rocketeer>()?.HostPosition ?? Rocketeer.FromWorld(attacker.CenterPosition), info.Sight)) return;
			attack.OverrideMission(1);
			pendingRetaliation = attacker; retaliationTick = actor.World.WorldTick;
			if (previous is RocketeerAttackMoveActivity attackMove) { attackMove.Retaliate(actor, target, true); pendingActivity = attackMove; }
			else
			{
				// and Foot restore keep one interrupted mission, target and destination.
				var resume = (previous as RocketeerRetaliationActivity)?.Resume(actor)
					?? active?.Resume(actor) ?? (previous as RocketeerMove)?.Resume(actor);
				var activity = new RocketeerRetaliationActivity(attack.GetAttackActivity(actor, AttackSource.Default, target, true, false), resume);
				if (previous?.NextActivity != null) activity.Queue(previous.NextActivity);
				actor.QueueActivity(false, activity);
				pendingActivity = activity;
			}
		}

		List<MiniYamlNode> IGameSaveTraitData.IssueTraitData(Actor actor)
		{
			return new List<MiniYamlNode>
			{
				new MiniYamlNode("WorldTick", FieldSaver.FormatValue(actor.World.WorldTick)),
				new MiniYamlNode("NextScanFrame", FieldSaver.FormatValue(nextScanFrame)),
				new MiniYamlNode("RetaliationTick", FieldSaver.FormatValue(retaliationTick)),
				new MiniYamlNode("PendingRetaliation", FieldSaver.FormatValue(pendingRetaliation?.ActorID ?? uint.MaxValue))
			};
		}

		void IGameSaveTraitData.ResolveTraitData(Actor actor, List<MiniYamlNode> data)
		{
			if (actor.World.IsReplay) return;
			var nodes = data.ToDictionary(n => n.Key, n => n.Value.Value);
			if (FieldLoader.GetValue<int>("WorldTick", nodes["WorldTick"]) != actor.World.WorldTick) return;
			nextScanFrame = FieldLoader.GetValue<int>("NextScanFrame", nodes["NextScanFrame"]);
			if (nodes.TryGetValue("RetaliationTick", out var tick)) retaliationTick = FieldLoader.GetValue<int>("RetaliationTick", tick);
			if (nodes.TryGetValue("PendingRetaliation", out var pending))
				pendingRetaliation = actor.World.GetActorById(FieldLoader.GetValue<uint>("PendingRetaliation", pending));
		}

		internal Actor Scan(bool guardArea = false)
		{
			var range = primaryRangeLeptons;
			var radius = guardArea ? Math.Min(range * 2, 4096) : 0;
			var cells = radius == 0 ? range / 256 + 1 : radius / 256;
			return NativeThreatSearch.Find(self.Location, cells, air.Query(self.Location, cells),
				actor => Score(actor, radius, 0x80C6), cell =>
				{
					if (!self.World.Map.ContainsPlayableCell(cell)) return (null, 0);
					return ScanCell(cell, radius);
				});
		}

		internal (Actor Actor, int Score) ScanCell(CPos cell, int radius)
		{
			var upper = CustomMovementLayerType.ElevatedBridge;
			var upperCell = new CPos(cell.X, cell.Y, upper);
			var hasUpper = hasElevatedBridgeLayer && (air.HasGroundContents(upperCell) || self.World.ActorMap.AnyActorsAt(upperCell));
			var hasLower = air.HasGroundContents(cell) || self.World.ActorMap.AnyActorsAt(cell);
			if (!hasUpper && !hasLower)
				return (null, 0);

			var above = hasUpper ? air.GroundAt(upperCell) : Enumerable.Empty<Actor>();
			var below = hasLower ? air.GroundAt(cell) : Enumerable.Empty<Actor>();
			return NativeThreatSearch.FindInCell(self, below, above,
				kindFunc, alliedFunc, a => Score(a, radius, 0x80C6));
		}

		internal int? Score(Actor target, int radius, int mask)
		{
			if (target == self || target.IsDead || !target.IsInWorld || !info.Profiles.TryGetValue(target.Info, out var profile)) return null;
			if (target.Owner.IsAlliedWith(self.Owner) || !target.CanBeViewedByPlayer(self.Owner)) return null;
			var disguise = target.EffectiveOwner;
			// User-approved exception: preserve OpenRA Mirage state and apparent hostility, with no shadow state or timer.
			if (disguise is Mirage)
			{
				if (!target.AppearsHostileTo(self)) return null;
			}
			else if (disguise?.Disguised == true)
			{
				// Original non-Mirage Infantry has no DisguiseWhenStill fire timer; its 0x184 timer stays zero.
				if (disguiseDetection.IsConcealed(target, self.Owner)
					&& !info.DetectsDisguise) return null;
			}
			if (!TargetWeapon(target, out var targetWeapon, out var targetVersus, out _))
			{
				targetWeapon = target.Info.HasTraitInfo<AttackBaseInfo>();
				targetVersus = targetWeapon ? 1.0 : 0.0;
			}
			var point = target.TraitOrDefault<Rocketeer>()?.HostPosition ?? Rocketeer.FromWorld(target.CenterPosition);
			var armament = self.TraitsImplementing<RocketeerArmament>().First(a => !a.IsTraitDisabled);
			var targetValue = Target.FromActor(target);
			var fromCell = self.Location;
			var targetCell = target.Location;
			var bridges = JumpjetBridgeMap.For(self.World);
			var fromFlags = bridges.Flags(fromCell);
			var targetFlags = bridges.Flags(targetCell);
			var health = target.TraitOrDefault<IHealth>();
			if (health == null) return null;
			var state = new NativeThreatFilter.State
			{
				Kind = profile.Kind, FireError = armament.Weapon.IsValidAgainst(targetValue, self.World, self) ? 0 : 5,
				HP = health.HP, Mask = mask, Radius = radius,
				OnMap = true, LegalTarget = profile.Legal, Insignificant = profile.Insignificant,
				Passive = target.Owner.NonCombatant, IgnoredBuilding = profile.Invisible,
				InAir = RocketeerTargetRules.InAir(target), Human = !self.Owner.IsBot && self.Owner.Playable,
				TargetWeapon = targetWeapon, TargetThreatPosed = profile.Threat,
				WeaponRange = RocketeerWeaponRange.Contains(self, targetValue, armament.MaxRange()),
				BridgeFrom = (fromFlags & 0x100) != 0, BridgeTarget = (targetFlags & 0x100) != 0,
				OnBridgeFrom = self.CenterPosition.Z >= self.World.Map.CenterOfCell(fromCell).Z + 4 * 724,
				OnBridgeTarget = target.CenterPosition.Z >= self.World.Map.CenterOfCell(targetCell).Z + 4 * 724,
				From = movement.HostPosition, Position = point
			};
			if (!NativeThreatFilter.Accept(state)) return null;
			var score = (int)RawScore(target);
			return score == 0 ? null : Math.Max(1, score);
		}

		internal double RawScore(Actor target)
		{
			if (!info.Profiles.TryGetValue(target.Info, out var profile)) return 0;
			if (!TargetWeapon(target, out var targetWeapon, out var targetVersus, out _))
			{
				targetWeapon = target.Info.HasTraitInfo<AttackBaseInfo>();
				targetVersus = targetWeapon ? 1.0 : 0.0;
			}
			var health = target.TraitOrDefault<IHealth>();
			if (health == null) return 0;
			var armament = self.TraitsImplementing<RocketeerArmament>().First(a => !a.IsTraitDisabled);
			var point = target.TraitOrDefault<Rocketeer>()?.HostPosition ?? Rocketeer.FromWorld(target.CenterPosition);
			var values = new RocketeerTargetScore.Values
			{
				Coefficients = coefficients, TargetClass = profile.Kind, TargetHP = health.HP, TargetStrength = profile.Strength,
				WeaponRange = armament.Weapon.Range.Length / 4, MyVersus = info.Native.ArmorVs("20mm", profile.Armor),
				TargetVersus = targetVersus, SpecialThreat = profile.Special, EnemyHouseBonus = enemyBonus,
				HasTargetType = true, HasMyWeapon = true, HasTargetWeapon = targetWeapon,
				TargetAimsAtSelf = target.CurrentActivity?.GetTargets(target).Any(t => t.Type == TargetType.Actor && t.Actor == self) == true,
				SelectedEnemy = target.Owner == self.Owner.PlayerActor.Trait<RocketeerPlayerThreatData>().ReadPreferredEnemy(movement)
			};
			return RocketeerTargetScore.Calculate(movement.HostPosition, point, values);
		}
	}

	internal static class NativeRocketeerTargeting
	{
		// Ordinary armed JUMPJET,. Native Team flags are the approved OpenRA squad exception.
		internal static bool Retaliates(bool human, int mission, bool hasCurrent, bool canRetaliate,
			bool playerReturnFire, bool allied, bool validWeapon, double currentScore, double attackerScore)
		{
			return canRetaliate && !allied && validWeapon && (!human || !hasCurrent)
				&& (!human || playerReturnFire || mission == 5 || mission == 11 || mission == 25)
				&& (human || !hasCurrent || attackerScore >= currentScore);
		}

		internal static bool WithinSight(JumpjetPosition from, JumpjetPosition target, int sight)
		{
			var x = (double)from.X - target.X; var y = (double)from.Y - target.Y; var z = (double)from.Z - target.Z;
			return (int)JumpjetMath.Sqrt(x * x + z * z + y * y) <= (sight + .5) * 256;
		}
	}
}
