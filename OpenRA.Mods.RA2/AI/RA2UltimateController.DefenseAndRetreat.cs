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
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.AI
{
	public sealed partial class RA2UltimateController
	{
		void ManageBaseGuards(IBot bot, RA2AiRulesConfig rules)
		{
			guardActorIds.Clear();

			var keyBuildings = world.Actors
				.Where(a => a.Owner == player && !a.IsDead && !a.Disposed && a.IsInWorld && a.Info.HasTraitInfo<BuildingInfo>()
					&& (RA2BaseBuilder.IsTechCenter(a.Info, rules)
						|| RA2BaseBuilder.IsConstructionYard(a.Info, rules)
						|| RA2BaseBuilder.IsSuperweaponStructure(a.Info)))
				.ToList();

			if (keyBuildings.Count == 0)
				return;

			var guards = world.Actors
				.Where(a => a.Owner == player && !a.IsDead && !a.Disposed && a.IsInWorld && KnownBaseGuards.Contains(a.Info.Name))
				.Take(3)
				.ToList();

			for (var i = 0; i < guards.Count; i++)
			{
				var guard = guards[i];
				guardActorIds.Add(guard.ActorID);
				if (!guard.IsIdle)
					continue;

				var anchor = keyBuildings[i % keyBuildings.Count];
				if ((guard.Location - anchor.Location).LengthSquared > 36)
					RA2ScriptRunner.IssueSmartMoveOrder(bot, world, guard, anchor.Location, attackMove: true);
			}
		}

		int CountUnclaimedNeutralTech(RA2AiRulesConfig rules)
		{
			var count = 0;
			foreach (var a in world.Actors)
			{
				if (a.IsDead || a.Disposed || !a.IsInWorld || !a.Owner.NonCombatant)
					continue;
				if (!a.Info.HasTraitInfo<BuildingInfo>() || !a.Info.HasTraitInfo<CapturableInfo>())
					continue;
				if (rules.NeutralTechBuildings.Contains(a.Info.Name, StringComparer.OrdinalIgnoreCase)
					|| a.Info.Name.StartsWith("caoild", StringComparison.OrdinalIgnoreCase)
					|| a.Info.Name.StartsWith("caairp", StringComparison.OrdinalIgnoreCase))
					count++;
			}

			return count;
		}

		int GetTotalMoney() => playerResources != null ? playerResources.Cash + playerResources.Resources : 0;

		static int GetCost(ActorInfo a) => a.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;

		void ManageDamagedRetreat(IBot bot, RA2AiRulesConfig rules)
		{
			var depots = world.Actors
				.Where(a => a.Owner == player && !a.IsDead && !a.Disposed && a.IsInWorld && a.Info.HasTraitInfo<BuildingInfo>()
					&& (rules.RepairBay.Contains(a.Info.Name, StringComparer.OrdinalIgnoreCase)
						|| string.Equals(a.Info.Name, "gadept", StringComparison.OrdinalIgnoreCase)
						|| string.Equals(a.Info.Name, "nadept", StringComparison.OrdinalIgnoreCase)))
				.ToList();

			var grinders = world.Actors
				.Where(a => a.Owner == player && !a.IsDead && !a.Disposed && a.IsInWorld && string.Equals(a.Info.Name, "yagrnd", StringComparison.OrdinalIgnoreCase))
				.ToList();

			if (depots.Count == 0 && grinders.Count == 0)
			{
				retreatingActorIds.Clear();
				return;
			}

			var aliveRetreating = new HashSet<uint>();
			foreach (var unit in world.Actors)
			{
				if (unit.Owner != player || unit.IsDead || unit.Disposed || !unit.IsInWorld)
					continue;
				if (unit.Info.HasTraitInfo<BuildingInfo>() || !unit.Info.HasTraitInfo<MobileInfo>() || !unit.Info.HasTraitInfo<AttackBaseInfo>())
					continue;
				if (RA2BaseBuilder.IsMcv(unit.Info, rules) || RA2BaseBuilder.IsStandardHarvester(unit.Info, rules) || string.Equals(unit.Info.Name, "smin", StringComparison.OrdinalIgnoreCase))
					continue;

				var cost = GetCost(unit.Info);
				if (cost < 900)
					continue;

				var health = unit.TraitOrDefault<IHealth>();
				if (health == null || health.MaxHP <= 0)
					continue;

				var hpPct = (int)((long)health.HP * 100 / health.MaxHP);
				var wasRetreating = retreatingActorIds.Contains(unit.ActorID);

				if (wasRetreating)
				{
					if (hpPct >= RejoinHpPercent)
						continue;

					aliveRetreating.Add(unit.ActorID);
					if (unit.IsIdle)
						IssueRetreatOrder(bot, unit, depots, grinders, hpPct);
					continue;
				}

				if (depots.Count > 0 && hpPct < RetreatHpPercent)
				{
					var repairable = unit.Info.TraitInfoOrDefault<RepairableInfo>();
					var matchingDepot = repairable != null
						? depots.FirstOrDefault(d => repairable.RepairActors.Contains(d.Info.Name))
						: null;
					if (matchingDepot != null)
					{
						aliveRetreating.Add(unit.ActorID);
						deathballActorIds.Remove(unit.ActorID);
						raiderActorIds.Remove(unit.ActorID);
						IssueSmartRetreatTargetOrder(bot, unit, "Repair", matchingDepot);
					}
				}
				else if (depots.Count == 0 && grinders.Count > 0 && hpPct < GrinderSalvageHpPercent)
				{
					// Yuri salvage: reclaim full credits from critically damaged expensive vehicles instead of losing them.
					var nearestGrinder = grinders.MinBy(g => (g.Location - unit.Location).LengthSquared);
					if (nearestGrinder != null)
					{
						aliveRetreating.Add(unit.ActorID);
						deathballActorIds.Remove(unit.ActorID);
						raiderActorIds.Remove(unit.ActorID);
						IssueSmartRetreatTargetOrder(bot, unit, "EnterGrinder", nearestGrinder);
					}
				}
			}

			retreatingActorIds.Clear();
			foreach (var id in aliveRetreating)
				retreatingActorIds.Add(id);
		}

		void IssueRetreatOrder(IBot bot, Actor unit, List<Actor> depots, List<Actor> grinders, int hpPct)
		{
			if (depots.Count > 0)
			{
				var repairable = unit.Info.TraitInfoOrDefault<RepairableInfo>();
				var matchingDepot = repairable != null
					? depots.Where(d => repairable.RepairActors.Contains(d.Info.Name)).MinBy(d => (d.Location - unit.Location).LengthSquared)
					: null;
				if (matchingDepot != null)
				{
					IssueSmartRetreatTargetOrder(bot, unit, "Repair", matchingDepot);
					return;
				}
			}

			if (grinders.Count > 0 && hpPct < GrinderSalvageHpPercent)
			{
				var nearestGrinder = grinders.MinBy(g => (g.Location - unit.Location).LengthSquared);
				if (nearestGrinder != null)
					IssueSmartRetreatTargetOrder(bot, unit, "EnterGrinder", nearestGrinder);
			}
		}

		void IssueSmartRetreatTargetOrder(IBot bot, Actor unit, string orderName, Actor facility)
		{
			if (RA2ScriptRunner.UsesChronoTeleportMovement(unit.Info) && (unit.Location - facility.Location).LengthSquared > 9)
			{
				RA2ScriptRunner.IssueSmartMoveOrder(bot, world, unit, facility.Location, attackMove: false);
				bot.QueueOrder(new Order(orderName, unit, Target.FromActor(facility), true));
				return;
			}

			bot.QueueOrder(new Order(orderName, unit, Target.FromActor(facility), false));
		}

		void ApplyFocusFire(IBot bot, RA2AiRulesConfig rules)
		{
			// Collect live enemy targets once per tick.
			var enemies = new List<Actor>();
			foreach (var a in world.Actors)
			{
				if (!RA2ScriptRunner.IsTargetableInPlayableMap(world, a))
					continue;
				if (a.Owner.NonCombatant || player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy)
					continue;
				if (!a.Info.HasTraitInfo<IHealthInfo>())
					continue;

				enemies.Add(a);
			}

			if (enemies.Count == 0)
				return;

			// Prune stale throttle entries.
			if (lastFocusOrders.Count > 200)
				lastFocusOrders.Clear();

			var attackers = new List<Actor>();
			foreach (var a in world.Actors)
			{
				if (a.Owner != player || a.IsDead || a.Disposed || !a.IsInWorld || a.OccupiesSpace == null)
					continue;
				if (a.Info.HasTraitInfo<BuildingInfo>() || !a.Info.HasTraitInfo<AttackBaseInfo>() || !a.Info.HasTraitInfo<IMoveInfo>())
					continue;
				if (retreatingActorIds.Contains(a.ActorID) || guardActorIds.Contains(a.ActorID)
					|| earlyRushActorIds.Contains(a.ActorID) || transportReservedIds.Contains(a.ActorID))
					continue;

				attackers.Add(a);
			}

			if (attackers.Count < 2)
				return;

			// Group nearby attackers into tactical clusters (8-cell buckets) so each fighting group focuses 1 target together.
			var buckets = new Dictionary<(int Bx, int By), List<Actor>>();
			foreach (var unit in attackers)
			{
				var key = (unit.Location.X >> 3, unit.Location.Y >> 3);
				if (!buckets.TryGetValue(key, out var list))
				{
					list = new List<Actor>();
					buckets[key] = list;
				}

				list.Add(unit);
			}

			foreach (var group in buckets.Values)
			{
				if (group.Count < 2)
					continue;

				var anchor = group[0].Location;
				Actor bestTarget = null;
				var bestScore = double.NegativeInfinity;

				foreach (var enemy in enemies)
				{
					var d2 = (enemy.Location - anchor).LengthSquared;
					if (d2 > 81) // 9-cell active engagement radius so flanking squads don't get distracted mid-march
						continue;

					var score = ScoreFocusTarget(enemy, d2, rules);
					if (score > bestScore)
					{
						bestScore = score;
						bestTarget = enemy;
					}
				}

				if (bestTarget == null)
					continue;

				foreach (var unit in group)
				{
					if (!CanActorAttackTarget(unit, bestTarget))
						continue;

					if (lastFocusOrders.TryGetValue(unit.ActorID, out var prev)
						&& prev.TargetId == bestTarget.ActorID
						&& world.WorldTick - prev.IssuedTick < 45)
						continue;

					lastFocusOrders[unit.ActorID] = (bestTarget.ActorID, world.WorldTick);
					if (RA2ScriptRunner.UsesChronoTeleportMovement(unit.Info) || RA2ScriptRunner.CanDemolishTarget(unit, bestTarget))
						RA2ScriptRunner.IssueSmartAttackOrder(bot, world, unit, bestTarget);
					else
						bot.QueueOrder(new Order("Attack", unit, Target.FromActor(bestTarget), false));
				}
			}
		}

		/// <summary>
		/// Scores an enemy actor for Focus Fire: prioritizes high-DPS/high-value threats and low-HP kills.
		/// </summary>
		public static double ScoreFocusTarget(Actor enemy, int distSq, RA2AiRulesConfig rules)
		{
			if (enemy == null)
				return double.NegativeInfinity;

			var score = (double)GetCost(enemy.Info);
			if (HighPriorityFocusTargets.Contains(enemy.Info.Name))
				score += 1800.0;
			else if (RA2BaseBuilder.IsStandardHarvester(enemy.Info, rules) || string.Equals(enemy.Info.Name, "yarefn", StringComparison.OrdinalIgnoreCase))
				score += 900.0;
			else if (enemy.Info.HasTraitInfo<BuildingInfo>() && RA2BaseBuilder.IsBaseDefense(enemy.Info, rules))
				score += 700.0;
			else if (!enemy.Info.HasTraitInfo<BuildingInfo>() && enemy.Info.HasTraitInfo<AttackBaseInfo>())
				score += 450.0;

			// Finish off wounded targets fast to eliminate enemy DPS immediately.
			var health = enemy.TraitOrDefault<IHealth>();
			if (health != null && health.MaxHP > 0)
			{
				var missingFraction = 1.0 - (double)health.HP / health.MaxHP;
				score += missingFraction * 1200.0;
			}

			score -= distSq * 4.0;
			return score;
		}

		void ManageHarvesterRaids(IBot bot, RA2AiRulesConfig rules)
		{
			// Find all live enemy harvesters / deployed Slave Miners.
			var enemyHarvesters = new List<Actor>();
			var enemyDefenses = new List<CPos>();
			foreach (var a in world.Actors)
			{
				if (!RA2ScriptRunner.IsTargetableInPlayableMap(world, a))
					continue;
				if (a.Owner.NonCombatant || player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy)
					continue;

				if (RA2BaseBuilder.IsStandardHarvester(a.Info, rules)
					|| string.Equals(a.Info.Name, "smin", StringComparison.OrdinalIgnoreCase)
					|| string.Equals(a.Info.Name, "yarefn", StringComparison.OrdinalIgnoreCase))
				{
					enemyHarvesters.Add(a);
				}
				else if (a.Info.HasTraitInfo<BuildingInfo>() && RA2BaseBuilder.IsBaseDefense(a.Info, rules))
				{
					enemyDefenses.Add(a.Location);
				}
			}

			if (enemyHarvesters.Count == 0)
			{
				raiderActorIds.Clear();
				return;
			}

			var teamAssigned = CollectTeamMemberIds();
			var liveRaiders = new List<Actor>();
			var candidatePool = new List<Actor>();

			foreach (var a in world.Actors)
			{
				if (a.Owner != player || a.IsDead || a.Disposed || !a.IsInWorld)
					continue;
				if (a.Info.HasTraitInfo<BuildingInfo>() || !a.Info.HasTraitInfo<AttackBaseInfo>() || !a.Info.HasTraitInfo<IMoveInfo>())
					continue;
				if (retreatingActorIds.Contains(a.ActorID) || guardActorIds.Contains(a.ActorID)
					|| earlyRushActorIds.Contains(a.ActorID) || transportReservedIds.Contains(a.ActorID))
					continue;

				if (raiderActorIds.Contains(a.ActorID))
				{
					liveRaiders.Add(a);
					continue;
				}

				if (!teamAssigned.Contains(a.ActorID) && !deathballActorIds.Contains(a.ActorID) && KnownRaiderUnits.Contains(a.Info.Name))
					candidatePool.Add(a);
			}

			// Recruit up to MaxHarvesterRaiders fast units once we have a modest army
			// (hold off on recruiting before the Minute 2-3 Early Rush fires on land maps so it isn't starved).
			var holdForEarlyRush = !earlyRushLaunched && !cachedEnemyLandUnreachable && world.WorldTick <= EarlyRushMaxTick;
			if (!holdForEarlyRush && liveRaiders.Count < MaxHarvesterRaiders && candidatePool.Count >= 3)
			{
				foreach (var cand in candidatePool)
				{
					if (liveRaiders.Count >= MaxHarvesterRaiders)
						break;
					liveRaiders.Add(cand);
				}
			}

			raiderActorIds.Clear();
			foreach (var r in liveRaiders)
				raiderActorIds.Add(r.ActorID);

			if (liveRaiders.Count == 0)
				return;

			// Pick the most exposed enemy harvester (farthest from enemy base defenses).
			Actor targetHarv = null;
			var bestExposure = int.MinValue;
			foreach (var h in enemyHarvesters)
			{
				var minDefDist = enemyDefenses.Count > 0
					? enemyDefenses.Min(d => (d - h.Location).LengthSquared)
					: 10000;
				if (minDefDist > bestExposure)
				{
					bestExposure = minDefDist;
					targetHarv = h;
				}
			}

			if (targetHarv == null)
				return;

			foreach (var raider in liveRaiders)
			{
				if (!raider.IsIdle && (raider.Location - targetHarv.Location).LengthSquared <= 81)
					continue;

				if (RA2ScriptRunner.UsesChronoTeleportMovement(raider.Info) || RA2ScriptRunner.CanDemolishTarget(raider, targetHarv))
					RA2ScriptRunner.IssueSmartAttackOrder(bot, world, raider, targetHarv);
				else if (CanActorAttackTarget(raider, targetHarv))
					bot.QueueOrder(new Order("Attack", raider, Target.FromActor(targetHarv), false));
				else
					RA2ScriptRunner.IssueSmartMoveOrder(bot, world, raider, targetHarv.Location, attackMove: true);
			}
		}

		void ManageAirStrikes(IBot bot, RA2AiRulesConfig rules)
		{
			var readyPlanes = new List<Actor>();
			foreach (var a in world.Actors)
			{
				if (a.Owner != player || a.IsDead || a.Disposed || !a.IsInWorld || !a.IsIdle)
					continue;
				if (!rules.PadAircraft.Contains(a.Info.Name, StringComparer.OrdinalIgnoreCase))
					continue;

				// Only dispatch pad aircraft (Harrier / Black Eagle) that have ammo ready.
				var ammoPools = a.TraitsImplementing<AmmoPool>().ToList();
				if (ammoPools.Count > 0 && ammoPools.All(p => !p.HasAmmo))
					continue;

				readyPlanes.Add(a);
			}

			if (readyPlanes.Count == 0)
				return;

			// Pick highest-value enemy armor/hero/harvester/superweapon target for immediate airstrike.
			Actor bestTarget = null;
			var bestScore = double.NegativeInfinity;
			foreach (var e in world.Actors)
			{
				if (!RA2ScriptRunner.IsTargetableInPlayableMap(world, e))
					continue;
				if (e.Owner.NonCombatant || player.RelationshipWith(e.Owner) != PlayerRelationship.Enemy)
					continue;
				if (!e.Info.HasTraitInfo<IHealthInfo>() || !CanActorAttackTarget(readyPlanes[0], e))
					continue;

				var score = ScoreFocusTarget(e, 0, rules);
				if (score > bestScore)
				{
					bestScore = score;
					bestTarget = e;
				}
			}

			if (bestTarget == null)
				return;

			foreach (var plane in readyPlanes)
			{
				if (CanActorAttackTarget(plane, bestTarget))
					bot.QueueOrder(new Order("Attack", plane, Target.FromActor(bestTarget), false));
			}
		}

		void ManageDeathballWaves(IBot bot, RA2AiRulesConfig rules)
		{
			var teamAssigned = CollectTeamMemberIds();
			var waveUnits = new List<Actor>();

			foreach (var a in world.Actors)
			{
				if (a.Owner != player || a.IsDead || a.Disposed || !a.IsInWorld || a.OccupiesSpace == null)
					continue;
				if (a.Info.HasTraitInfo<BuildingInfo>() || !a.Info.HasTraitInfo<AttackBaseInfo>() || !a.Info.HasTraitInfo<IMoveInfo>())
					continue;
				if (RA2BaseBuilder.IsMcv(a.Info, rules)
					|| RA2BaseBuilder.IsStandardHarvester(a.Info, rules)
					|| string.Equals(a.Info.Name, "smin", StringComparison.OrdinalIgnoreCase)
					|| rules.PadAircraft.Contains(a.Info.Name, StringComparer.OrdinalIgnoreCase))
					continue;
				if (guardActorIds.Contains(a.ActorID)
					|| raiderActorIds.Contains(a.ActorID)
					|| retreatingActorIds.Contains(a.ActorID)
					|| earlyRushActorIds.Contains(a.ActorID)
					|| transportReservedIds.Contains(a.ActorID)
					|| KnownNavalCombatUnits.Contains(a.Info.Name)
					|| IsAmphibiousTransport(a.Info.Name)
					|| string.Equals(a.Info.Name, "shad", StringComparison.OrdinalIgnoreCase))
					continue;

				if (deathballActorIds.Contains(a.ActorID))
				{
					waveUnits.Add(a);
				}
				else if (!teamAssigned.Contains(a.ActorID))
				{
					// Absorb unassigned counter-produced units into the Deathball wave.
					waveUnits.Add(a);
				}
			}

			deathballActorIds.Clear();
			foreach (var u in waveUnits)
				deathballActorIds.Add(u.ActorID);

			if (waveUnits.Count == 0)
			{
				wavePhase = WavePhase.Staging;
				waveFlankWaypoint = null;
				waveAssaultTarget = null;
				return;
			}

			// Emergency defense override: if our own base is under attack while staging, immediately crush the attackers!
			if (wavePhase == WavePhase.Staging && context.ScriptRunner != null && context.ScriptRunner.IsBaseUnderAttack && context.ScriptRunner.LastBaseThreatCell.HasValue)
			{
				var threatCell = context.ScriptRunner.LastBaseThreatCell.Value;
				var nearestThreat = world.Actors
					.Where(a => RA2ScriptRunner.IsTargetableInPlayableMap(world, a)
						&& !a.Owner.NonCombatant && player.RelationshipWith(a.Owner) == PlayerRelationship.Enemy
						&& (a.Location - threatCell).LengthSquared <= 100)
					.FirstOrDefault();
				foreach (var u in waveUnits)
				{
					if (u.IsIdle)
						IssueWaveOrder(bot, u, threatCell, nearestThreat, assault: nearestThreat != null);
				}

				return;
			}

			if (wavePhase == WavePhase.Staging)
			{
				var allyThreat = FindAlliedBaseThreat();
				if (allyThreat.HasValue && waveUnits.Count >= 3)
				{
					var (allyThreatCell, allyAttacker) = allyThreat.Value;
					var defendersToSend = Math.Max(3, waveUnits.Count / 2);
					var sent = 0;
					foreach (var u in waveUnits)
					{
						if (sent >= defendersToSend)
							break;
						if (u.IsIdle)
							IssueWaveOrder(bot, u, allyThreatCell, allyAttacker, assault: allyAttacker != null);
						sent++;
					}

					return;
				}
			}

			var alliedPush = FindAttackingAlliedController();
			var primaryEnemy = alliedPush?.CurrentTargetEnemy != null
				&& alliedPush.CurrentTargetEnemy.WinState != WinState.Lost
				&& player.RelationshipWith(alliedPush.CurrentTargetEnemy) == PlayerRelationship.Enemy
				? alliedPush.CurrentTargetEnemy
				: FindPrimaryEnemy();
			primaryTargetEnemy = primaryEnemy;
			if (primaryEnemy == null)
				return;

			var enemyCore = FindEnemyCoreBuilding(primaryEnemy, rules);
			if (enemyCore == null)
				return;

			var baseCenter = context.BaseBuilder != null && context.BaseBuilder.HasBaseCenter
				? context.BaseBuilder.BaseCenter
				: waveUnits[0].Location;

			if (wavePhase == WavePhase.Staging)
			{
				var enemyLowPower = primaryEnemy.PlayerActor.TraitOrDefault<PowerManager>()?.PowerState is PowerState.Low or PowerState.Critical;
				var ownBaseUnderAttack = context.ScriptRunner != null && context.ScriptRunner.IsBaseUnderAttack;
				var joinAlliedPush = ShouldJoinAlliedPush(waveUnits.Count, ownBaseUnderAttack, alliedPush != null);
				var launchThreshold = enemyLowPower ? AggressiveDeathballSize : MinDeathballSize;

				if (waveUnits.Count >= launchThreshold || joinAlliedPush)
				{
					var enemyDefenses = world.Actors
						.Where(a => a.Owner == primaryEnemy && !a.IsDead && !a.Disposed && a.IsInWorld
							&& a.Info.HasTraitInfo<BuildingInfo>() && RA2BaseBuilder.IsBaseDefense(a.Info, rules))
						.Select(a => a.Location)
						.ToList();

					waveAssaultTarget = enemyCore.Location;
					waveFlankWaypoint = ComputeWeakestFlankWaypoint(
						baseCenter,
						enemyCore.Location,
						enemyDefenses,
						c => IsPassableFlankCell(c));
					wavePhase = WavePhase.Flanking;
					wavePhaseEnteredTick = world.WorldTick;

					var friendlyShore = cachedEnemyLandUnreachable ? FindFriendlyLandingCellNear(baseCenter) ?? baseCenter : baseCenter;
					var moveDest = waveFlankWaypoint ?? enemyCore.Location;
					foreach (var u in waveUnits)
						IssueIslandAwareWaveOrder(bot, u, moveDest, enemyCore, friendlyShore, assault: false);
				}
				else
				{
					// Rally at a forward staging point between our base and the enemy (or friendly shore on island maps).
					var rally = cachedEnemyLandUnreachable
						? FindFriendlyLandingCellNear(baseCenter) ?? baseCenter
						: ComputeForwardRallyPoint(baseCenter, enemyCore.Location);
					foreach (var u in waveUnits)
					{
						// On island maps, ground units that already landed on the enemy island should immediately attack instead of trying to walk home.
						if (cachedEnemyLandUnreachable && !u.Info.HasTraitInfo<AircraftInfo>() && IsOnEnemySideOfMap(u.Location, baseCenter, enemyCore.Location))
						{
							if (u.IsIdle)
								IssueWaveOrder(bot, u, enemyCore.Location, enemyCore, assault: true);
							continue;
						}

						if (u.IsIdle && (u.Location - rally).LengthSquared > 64)
							IssueWaveOrder(bot, u, rally, null, assault: false);
					}
				}

				return;
			}

			if (wavePhase == WavePhase.Flanking)
			{
				var wp = waveFlankWaypoint ?? enemyCore.Location;
				var friendlyShore = cachedEnemyLandUnreachable ? FindFriendlyLandingCellNear(baseCenter) ?? baseCenter : baseCenter;
				var arrived = waveUnits.Count(u => (u.Location - wp).LengthSquared <= 144);
				if (arrived * 2 >= waveUnits.Count || world.WorldTick - wavePhaseEnteredTick > 650)
				{
					wavePhase = WavePhase.Assaulting;
					wavePhaseEnteredTick = world.WorldTick;
					waveAssaultTarget = enemyCore.Location;
					foreach (var u in waveUnits)
						IssueIslandAwareWaveOrder(bot, u, enemyCore.Location, enemyCore, friendlyShore, assault: true);
				}
				else
				{
					foreach (var u in waveUnits)
					{
						if (u.IsIdle)
							IssueIslandAwareWaveOrder(bot, u, wp, enemyCore, friendlyShore, assault: false);
					}
				}

				return;
			}

			// WavePhase.Assaulting: push through enemy core until wave is spent, then restage.
			if (waveUnits.Count < 4)
			{
				wavePhase = WavePhase.Staging;
				waveFlankWaypoint = null;
				waveAssaultTarget = null;
				return;
			}

			waveAssaultTarget = enemyCore.Location;
			var shoreFallback = cachedEnemyLandUnreachable ? FindFriendlyLandingCellNear(baseCenter) ?? baseCenter : baseCenter;
			foreach (var u in waveUnits)
			{
				if (u.IsIdle)
					IssueIslandAwareWaveOrder(bot, u, enemyCore.Location, enemyCore, shoreFallback, assault: true);
			}
		}

		void IssueWaveOrder(IBot bot, Actor unit, CPos cell, Actor assaultTarget, bool assault)
		{
			cell = RA2ScriptRunner.ClampToPlayableCell(world, cell);
			var playableTarget = RA2ScriptRunner.IsTargetableInPlayableMap(world, assaultTarget) ? assaultTarget : null;

			// Chrono units (cleg, ccomand, civan) MUST teleport via PortableChronoTeleport instead of walking!
			if (RA2ScriptRunner.UsesChronoTeleportMovement(unit.Info))
			{
				if (assault && playableTarget != null && CanActorAttackTarget(unit, playableTarget))
					RA2ScriptRunner.IssueSmartAttackOrder(bot, world, unit, playableTarget);
				else
					RA2ScriptRunner.IssueSmartMoveOrder(bot, world, unit, cell, attackMove: false);
				return;
			}

			// C4 commandos assaulting a demolishable building should plant C4 instead of firing small arms.
			if (assault && playableTarget != null && RA2ScriptRunner.CanDemolishTarget(unit, playableTarget))
			{
				bot.QueueOrder(new Order("C4", unit, Target.FromActor(playableTarget), false));
				return;
			}

			// Aircraft (Kirov, Siege Chopper, Harrier, Disc) and ground/naval units without AttackMoveInfo
			// (Yuri, Mastermind, V3, Terror Drone, Dog, Demolition Truck, Terrorist, Crazy Ivan, Aegis, Carrier, Dreadnought)
			// silently ignore AttackMove orders; dispatch Attack or Move directly instead.
			if (unit.Info.HasTraitInfo<AircraftInfo>() || !RA2ScriptRunner.SupportsAttackMove(unit.Info))
			{
				if (assault && playableTarget != null && CanActorAttackTarget(unit, playableTarget))
					bot.QueueOrder(new Order("Attack", unit, Target.FromActor(playableTarget), false));
				else
					bot.QueueOrder(new Order("Move", unit, Target.FromCell(world, cell), false));
				return;
			}

			bot.QueueOrder(new Order("AttackMove", unit, Target.FromCell(world, cell), false));
		}

		/// <summary>
		/// Computes the weakest defensive flank around an enemy base center (pure static helper, unit-tested directly).
		/// Evaluates 4 cardinal approach points at radius 14 and picks the passable side with the fewest turrets.
		/// </summary>
		public static CPos ComputeWeakestFlankWaypoint(
			CPos ownBase,
			CPos enemyBase,
			IReadOnlyList<CPos> enemyDefenses,
			Func<CPos, bool> isPassable)
		{
			const int FlankRadius = 14;
			var offsets = new[]
			{
				new CVec(0, -FlankRadius),
				new CVec(FlankRadius, 0),
				new CVec(0, FlankRadius),
				new CVec(-FlankRadius, 0)
			};

			var bestCell = enemyBase;
			var bestPenalty = double.PositiveInfinity;

			foreach (var offset in offsets)
			{
				var candidate = enemyBase + offset;
				if (isPassable != null && !isPassable(candidate))
					continue;

				var turretsNearFlank = 0;
				if (enemyDefenses != null)
				{
					foreach (var def in enemyDefenses)
					{
						if ((def - candidate).LengthSquared <= 144) // within 12 cells of approach vector
							turretsNearFlank++;
					}
				}

				// Heavily penalize turrets (1000 each), with gentle tie-breaking by travel distance from our base.
				var travelDist = Math.Sqrt((candidate - ownBase).LengthSquared);
				var penalty = turretsNearFlank * 1000.0 + travelDist * 5.0;
				if (penalty < bestPenalty)
				{
					bestPenalty = penalty;
					bestCell = candidate;
				}
			}

			return bestCell;
		}

		bool IsPassableFlankCell(CPos cell)
		{
			if (!world.Map.ContainsPlayableCell(cell))
				return false;

			var terrain = world.Map.GetTerrainInfo(cell).Type;
			return terrain is not ("Water" or "Cliff" or "Rock" or "Impassable");
		}

		CPos ComputeForwardRallyPoint(CPos ownBase, CPos enemyBase)
		{
			var dx = enemyBase.X - ownBase.X;
			var dy = enemyBase.Y - ownBase.Y;
			var len = Math.Sqrt(dx * dx + dy * dy);
			if (len < 12.0)
				return ownBase;

			var candidate = new CPos(
				ownBase.X + (int)Math.Round(dx / len * 10.0),
				ownBase.Y + (int)Math.Round(dy / len * 10.0));

			return IsPassableFlankCell(candidate) ? candidate : ownBase;
		}

		Player FindPrimaryEnemy()
		{
			Player best = null;
			var bestBuildings = -1;
			foreach (var p in world.Players)
			{
				if (p.NonCombatant || p.Spectating || p.WinState == WinState.Lost || player.RelationshipWith(p) != PlayerRelationship.Enemy)
					continue;

				var count = world.Actors.Count(a => a.Owner == p && !a.IsDead && !a.Disposed && a.Info.HasTraitInfo<BuildingInfo>());
				if (count > bestBuildings)
				{
					bestBuildings = count;
					best = p;
				}
			}

			return best;
		}

		Actor FindEnemyCoreBuilding(Player enemy, RA2AiRulesConfig rules)
		{
			Actor best = null;
			var bestScore = int.MinValue;
			foreach (var a in world.Actors)
			{
				if (a.Owner != enemy || !RA2ScriptRunner.IsTargetableInPlayableMap(world, a))
					continue;
				if (!a.Info.HasTraitInfo<BuildingInfo>())
					continue;

				var score = GetCost(a.Info);
				if (RA2BaseBuilder.IsConstructionYard(a.Info, rules))
					score += 4000;
				else if (RA2BaseBuilder.IsSuperweaponStructure(a.Info))
					score += 3500;
				else if (RA2BaseBuilder.IsWarFactory(a.Info, rules))
					score += 2500;
				else if (RA2BaseBuilder.IsPowerPlant(a.Info, rules))
					score += 1500;

				if (score > bestScore)
				{
					bestScore = score;
					best = a;
				}
			}

			return best ?? world.Actors.FirstOrDefault(a => a.Owner == enemy && RA2ScriptRunner.IsTargetableInPlayableMap(world, a));
		}

		HashSet<uint> CollectTeamMemberIds()
		{
			var assigned = new HashSet<uint>();
			if (context.TeamManager != null)
			{
				foreach (var team in context.TeamManager.ActiveTeams)
					foreach (var m in team.Members)
						assigned.Add(m.ActorID);
			}

			return assigned;
		}

		public List<(CPos Center, int Radius)> FindIncomingEnemySuperweaponZones()
		{
			var zones = new List<(CPos Center, int Radius)>();

			foreach (var eff in world.Effects)
			{
				if (eff is Ra2NukeLaunch nuke && !nuke.Detonated && nuke.FiredBy != null
					&& player.RelationshipWith(nuke.FiredBy) == PlayerRelationship.Enemy)
				{
					zones.Add((world.Map.CellContaining(nuke.TargetPosition), 9));
				}
			}

			var wc = world.WorldActor.TraitOrDefault<Ra2WeatherController>();
			if (wc != null && wc.IsStormActive && wc.ActiveTargetCell.HasValue && wc.ActiveOwner != null
				&& player.RelationshipWith(wc.ActiveOwner) == PlayerRelationship.Enemy)
			{
				zones.Add((wc.ActiveTargetCell.Value, 9));
			}

			return zones;
		}

		void ManageSuperweaponDodging(IBot bot)
		{
			var zones = FindIncomingEnemySuperweaponZones();
			if (zones.Count == 0)
				return;

			foreach (var unit in world.Actors)
			{
				if (unit.Owner != player || unit.IsDead || unit.Disposed || !unit.IsInWorld || unit.OccupiesSpace == null)
					continue;
				if (unit.Info.HasTraitInfo<BuildingInfo>() || !unit.Info.HasTraitInfo<IMoveInfo>())
					continue;

				foreach (var (center, radius) in zones)
				{
					if ((unit.Location - center).LengthSquared > radius * radius)
						continue;

					var escape = ComputeDodgeEscapeCell(unit.Location, center, radius + 4, IsPassableFlankCell);
					if (escape.HasValue)
						RA2ScriptRunner.IssueSmartMoveOrder(bot, world, unit, escape.Value, attackMove: false);
					break;
				}
			}
		}

		/// <summary>
		/// Computes a passable escape cell radially away from a superweapon impact zone (unit-tested directly).
		/// </summary>
		public static CPos? ComputeDodgeEscapeCell(CPos unitCell, CPos dangerCenter, int safeDistance, Func<CPos, bool> isPassable)
		{
			var dx = unitCell.X - dangerCenter.X;
			var dy = unitCell.Y - dangerCenter.Y;
			if (dx == 0 && dy == 0)
				dx = 1;

			var len = Math.Sqrt(dx * dx + dy * dy);
			var ux = dx / len;
			var uy = dy / len;

			// Try direct radial escape first, then +/- 45 deg angles if blocked by cliff/water.
			var angles = new[] { 0.0, 0.785398, -0.785398, 1.570796, -1.570796 };
			foreach (var a in angles)
			{
				var cos = Math.Cos(a);
				var sin = Math.Sin(a);
				var rx = ux * cos - uy * sin;
				var ry = ux * sin + uy * cos;
				var candidate = new CPos(
					dangerCenter.X + (int)Math.Round(rx * safeDistance),
					dangerCenter.Y + (int)Math.Round(ry * safeDistance));

				if (isPassable == null || isPassable(candidate))
					return candidate;
			}

			return null;
		}

		static bool CanActorAttackTarget(Actor attacker, Actor target)
		{
			if (RA2ScriptRunner.CanDemolishTarget(attacker, target))
				return true;

			if (!attacker.Info.HasTraitInfo<AttackBaseInfo>())
				return false;

			var targetTypes = target.GetEnabledTargetTypes();
			if (targetTypes.IsEmpty)
				return false;

			foreach (var arm in attacker.TraitsImplementing<Armament>())
			{
				if (arm.IsTraitDisabled)
					continue;
				if (arm.Weapon.IsValidTarget(targetTypes))
					return true;
			}

			return false;
		}


		/// <summary>
		/// Pure decision helper (unit-tested): determines whether this Ultimate bot should synchronize
		/// and launch its staging wave alongside an attacking allied Ultimate bot.
		/// </summary>
		public static bool ShouldJoinAlliedPush(int ownStagingCount, bool ownBaseUnderAttack, bool allyAttacking, int minSyncSize = AggressiveDeathballSize) =>
			allyAttacking && !ownBaseUnderAttack && ownStagingCount >= minSyncSize;

		/// <summary>
		/// Pure decision helper (unit-tested): determines whether to trigger the one-time minute 2-3 Early Rush.
		/// </summary>
		public static bool ShouldLaunchEarlyRush(int worldTick, bool alreadyLaunched, bool ownBaseUnderAttack, bool enemyLandUnreachable, int fastUnitCount) =>
			!alreadyLaunched
			&& !ownBaseUnderAttack
			&& !enemyLandUnreachable
			&& worldTick >= EarlyRushMinTick
			&& worldTick <= EarlyRushMaxTick
			&& fastUnitCount >= EarlyRushSquadSize;

		public static bool IsAmphibiousTransport(string actorName) =>
			!string.IsNullOrEmpty(actorName) && KnownAmphibiousTransports.Contains(actorName);

		/// <summary>
		/// Pure passenger priority scorer for Battle Fortress (bfrt) and IFV (fv) smart loading (unit-tested).
		/// Returns &lt;= 0 for disallowed or undesirable pairings.
		/// </summary>
		public static int ScoreCombatTransportPassenger(string transportName, string passengerName)
		{
			if (string.IsNullOrEmpty(transportName) || string.IsNullOrEmpty(passengerName))
				return 0;

			var p = passengerName.ToLowerInvariant();
			if (string.Equals(transportName, "bfrt", StringComparison.OrdinalIgnoreCase))
			{
				return p switch
				{
					"cleg" => 100,
					"ggi" => 95,
					"snipe" => 90,
					"tany" or "boris" or "ghost" => 85,
					"yuri" or "yuripr" or "yuriprime" or "deso" or "shk" or "virus" => 80,
					"e1" or "e2" or "init" or "flakt" => 50,
					_ => 0
				};
			}

			if (string.Equals(transportName, "fv", StringComparison.OrdinalIgnoreCase))
			{
				return p switch
				{
					"snipe" => 100,
					"cleg" => 95,
					"ggi" => 90,
					"deso" or "shk" or "yuri" or "virus" => 85,
					"tany" or "ghost" or "boris" => 80,
					"engineer" or "sengineer" or "yeng" => 65,
					_ => 0
				};
			}

			return 0;
		}

		RA2UltimateController FindAttackingAlliedController()
		{
			foreach (var p in world.Players)
			{
				if (p == player || p.NonCombatant || p.Spectating || p.WinState == WinState.Lost)
					continue;
				if (player.RelationshipWith(p) != PlayerRelationship.Ally)
					continue;

				var allyAi = p.PlayerActor.TraitOrDefault<RA2SkirmishAiModule>();
				var allyUlt = allyAi?.UltimateController;
				if (allyUlt != null && allyUlt.IsAttacking)
					return allyUlt;
			}

			return null;
		}

		(CPos ThreatCell, Actor Attacker)? FindAlliedBaseThreat()
		{
			foreach (var p in world.Players)
			{
				if (p == player || p.NonCombatant || p.Spectating || p.WinState == WinState.Lost)
					continue;
				if (player.RelationshipWith(p) != PlayerRelationship.Ally)
					continue;

				var allyAi = p.PlayerActor.TraitOrDefault<RA2SkirmishAiModule>();
				if (allyAi?.ScriptRunner != null && allyAi.ScriptRunner.IsBaseUnderAttack && allyAi.ScriptRunner.LastBaseThreatCell.HasValue)
				{
					var cell = RA2ScriptRunner.ClampToPlayableCell(world, allyAi.ScriptRunner.LastBaseThreatCell.Value);
					var attacker = world.Actors.FirstOrDefault(a =>
						RA2ScriptRunner.IsTargetableInPlayableMap(world, a)
						&& !a.Owner.NonCombatant
						&& player.RelationshipWith(a.Owner) == PlayerRelationship.Enemy
						&& (a.Location - cell).LengthSquared <= 144);
					return (cell, attacker);
				}

				var allyBuildings = world.Actors
					.Where(a => a.Owner == p && !a.IsDead && !a.Disposed && a.IsInWorld && a.Info.HasTraitInfo<BuildingInfo>())
					.ToList();
				if (allyBuildings.Count == 0)
					continue;

				foreach (var enemy in world.Actors)
				{
					if (!RA2ScriptRunner.IsTargetableInPlayableMap(world, enemy))
						continue;
					if (enemy.Owner.NonCombatant || player.RelationshipWith(enemy.Owner) != PlayerRelationship.Enemy)
						continue;
					if (enemy.Info.HasTraitInfo<BuildingInfo>() || !enemy.Info.HasTraitInfo<AttackBaseInfo>())
						continue;

					if (allyBuildings.Any(b => (b.Location - enemy.Location).LengthSquared <= 196))
						return (RA2ScriptRunner.ClampToPlayableCell(world, enemy.Location), enemy);
				}
			}

			return null;
		}

		void ManageEarlyRush(IBot bot, RA2AiRulesConfig rules)
		{
			// Maintain active early rush squad until destroyed or early-game window expires.
			if (earlyRushLaunched)
			{
				if (earlyRushActorIds.Count == 0)
					return;

				if (world.WorldTick > EarlyRushMaxTick + 1800)
				{
					earlyRushActorIds.Clear();
					return;
				}

				var rushers = world.Actors
					.Where(a => a.Owner == player && !a.IsDead && !a.Disposed && a.IsInWorld && earlyRushActorIds.Contains(a.ActorID))
					.ToList();
				earlyRushActorIds.Clear();
				foreach (var r in rushers)
					earlyRushActorIds.Add(r.ActorID);

				if (rushers.Count == 0)
					return;

				var target = FindEarlyRushTarget(rules);
				if (target == null)
					return;

				foreach (var r in rushers)
				{
					if (r.IsIdle)
						IssueWaveOrder(bot, r, target.Location, target, assault: true);
				}

				return;
			}

			var ownBaseUnderAttack = context.ScriptRunner != null && context.ScriptRunner.IsBaseUnderAttack;
			if (world.WorldTick > EarlyRushMaxTick || cachedEnemyLandUnreachable)
			{
				earlyRushActorIds.Clear();
				return;
			}

			if (ownBaseUnderAttack)
				return;

			// Reserve early fast units into earlyRushActorIds during the staging window so RA2TeamManager
			// doesn't siphon them away before the coordinated 4-unit Minute 2-3 Early Rush fires.
			var teamAssigned = CollectTeamMemberIds();
			var fastCandidates = new List<Actor>();
			foreach (var a in world.Actors)
			{
				if (a.Owner != player || a.IsDead || a.Disposed || !a.IsInWorld || a.OccupiesSpace == null)
					continue;
				if (!KnownEarlyRushUnits.Contains(a.Info.Name) || !a.Info.HasTraitInfo<AttackBaseInfo>())
					continue;
				if (guardActorIds.Contains(a.ActorID) || retreatingActorIds.Contains(a.ActorID) || transportReservedIds.Contains(a.ActorID))
					continue;
				if (!earlyRushActorIds.Contains(a.ActorID) && teamAssigned.Contains(a.ActorID))
					continue;

				fastCandidates.Add(a);
			}

			earlyRushActorIds.Clear();
			foreach (var u in fastCandidates.Take(6))
				earlyRushActorIds.Add(u.ActorID);

			if (!ShouldLaunchEarlyRush(world.WorldTick, earlyRushLaunched, ownBaseUnderAttack, cachedEnemyLandUnreachable, earlyRushActorIds.Count))
				return;

			var rushTarget = FindEarlyRushTarget(rules);
			if (rushTarget == null)
				return;

			earlyRushLaunched = true;
			foreach (var u in fastCandidates.Take(6))
			{
				deathballActorIds.Remove(u.ActorID);
				raiderActorIds.Remove(u.ActorID);
				IssueWaveOrder(bot, u, rushTarget.Location, rushTarget, assault: true);
			}
		}

		Actor FindEarlyRushTarget(RA2AiRulesConfig rules)
		{
			// Prioritize enemy harvesters / Slave Miners first, then Power Plants / Refineries.
			Actor best = null;
			var bestScore = int.MinValue;
			foreach (var a in world.Actors)
			{
				if (!RA2ScriptRunner.IsTargetableInPlayableMap(world, a))
					continue;
				if (a.Owner.NonCombatant || player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy)
					continue;
				if (!a.Info.HasTraitInfo<IHealthInfo>())
					continue;

				var score = 0;
				if (RA2BaseBuilder.IsStandardHarvester(a.Info, rules) || string.Equals(a.Info.Name, "smin", StringComparison.OrdinalIgnoreCase))
					score = 500;
				else if (RA2BaseBuilder.IsPowerPlant(a.Info, rules))
					score = 350;
				else if (RA2BaseBuilder.IsRefinery(a.Info, rules) || string.Equals(a.Info.Name, "yarefn", StringComparison.OrdinalIgnoreCase))
					score = 300;
				else if (a.Info.HasTraitInfo<BuildingInfo>())
					score = 150;
				else
					continue;

				if (score > bestScore)
				{
					bestScore = score;
					best = a;
				}
			}

			return best;
		}

		bool HasUnderfilledBattleFortress()
		{
			foreach (var a in world.Actors)
			{
				if (a.Owner != player || a.IsDead || a.Disposed || !a.IsInWorld)
					continue;
				if (!string.Equals(a.Info.Name, "bfrt", StringComparison.OrdinalIgnoreCase))
					continue;

				var cargo = a.TraitOrDefault<Cargo>();
				if (cargo != null && cargo.HasSpace(1))
					return true;
			}

			return false;
		}

		bool HasLoadingDropTransport()
		{
			foreach (var kv in transportMissions)
			{
				if (kv.Value.State == TransportOpState.Loading)
					return true;
			}

			return false;
		}

		static int CountOwnedAmphibiousTransports(IReadOnlyDictionary<string, int> ownedCounts)
		{
			var total = 0;
			foreach (var name in KnownAmphibiousTransports)
				if (ownedCounts.TryGetValue(name, out var c))
					total += c;
			return total;
		}
	}
}
