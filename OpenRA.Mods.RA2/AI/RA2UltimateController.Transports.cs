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
		void ManageCombatTransportLoading(IBot bot, RA2AiRulesConfig rules)
		{
			// Load Battle Fortresses (bfrt) with high-value open-topped infantry (GGI, Chrono Legionnaire, Sniper, etc.)
			// and load empty IFVs (fv) with specialist infantry when anti-air coverage is healthy.
			var transports = new List<(Actor Actor, Cargo Cargo)>();
			var ownAntiAir = 0;
			var hasDamagedHeavyArmor = false;
			foreach (var a in world.Actors)
			{
				if (a.Owner != player || a.IsDead || a.Disposed || !a.IsInWorld)
					continue;

				if (KnownAntiAirVehicles.Contains(a.Info.Name) || KnownAntiAirInfantry.Contains(a.Info.Name))
					ownAntiAir++;

				if (KnownHeavyArmor.Contains(a.Info.Name))
				{
					var hp = a.TraitOrDefault<IHealth>();
					if (hp != null && hp.DamageState >= DamageState.Medium)
						hasDamagedHeavyArmor = true;
				}

				if (string.Equals(a.Info.Name, "bfrt", StringComparison.OrdinalIgnoreCase)
					|| string.Equals(a.Info.Name, "fv", StringComparison.OrdinalIgnoreCase))
				{
					var cargo = a.TraitOrDefault<Cargo>();
					if (cargo != null && cargo.HasSpace(1))
						transports.Add((a, cargo));
				}
			}

			if (transports.Count == 0)
				return;

			if (lastBoardOrders.Count > 200)
				lastBoardOrders.Clear();

			var aaShortage = LastThreatProfile.AirUnits >= 2 && ownAntiAir < LastThreatProfile.AirUnits + 2;
			var availableInfantry = world.Actors
				.Where(a => a.Owner == player && !a.IsDead && !a.Disposed && a.IsInWorld
					&& a.TraitOrDefault<Passenger>() != null
					&& !guardActorIds.Contains(a.ActorID)
					&& !transportReservedIds.Contains(a.ActorID)
					&& !earlyRushActorIds.Contains(a.ActorID))
				.ToList();

			if (availableInfantry.Count == 0)
				return;

			foreach (var (transport, cargo) in transports)
			{
				var isIfv = string.Equals(transport.Info.Name, "fv", StringComparison.OrdinalIgnoreCase);
				if (isIfv && (cargo.PassengerCount > 0 || aaShortage))
					continue;

				var slotsLeft = Math.Max(0, cargo.Info.MaxWeight - cargo.PassengerCount);
				if (slotsLeft == 0)
					continue;

				var maxBoardDistSq = transport.IsIdle ? 400 : 100;
				var candidates = availableInfantry
					.Where(inf => !transportReservedIds.Contains(inf.ActorID)
						&& (inf.Location - transport.Location).LengthSquared <= maxBoardDistSq
						&& CanCargoAcceptPassenger(cargo, inf))
					.Select(inf =>
					{
						var score = ScoreCombatTransportPassenger(transport.Info.Name, inf.Info.Name);
						if (isIfv && KnownEngineers.Contains(inf.Info.Name) && !hasDamagedHeavyArmor)
							score = 0;
						return (Infantry: inf, Score: score, DistSq: (inf.Location - transport.Location).LengthSquared);
					})
					.Where(x => x.Score > 0)
					.OrderByDescending(x => x.Score)
					.ThenBy(x => x.DistSq)
					.Take(slotsLeft)
					.ToList();

				foreach (var cand in candidates)
				{
					transportReservedIds.Add(cand.Infantry.ActorID);
					deathballActorIds.Remove(cand.Infantry.ActorID);
					IssueThrottledBoardOrder(bot, cand.Infantry, transport);
				}
			}
		}

		void ManageNighthawkDrops(IBot bot, RA2AiRulesConfig rules)
		{
			var nighthawks = world.Actors
				.Where(a => a.Owner == player && !a.IsDead && !a.Disposed && a.IsInWorld
					&& string.Equals(a.Info.Name, "shad", StringComparison.OrdinalIgnoreCase))
				.ToList();

			PruneDeadTransportMissions();
			if (nighthawks.Count == 0)
				return;

			var enemy = primaryTargetEnemy ?? FindPrimaryEnemy();
			var enemyCore = enemy != null ? FindEnemyCoreBuilding(enemy, rules) : null;
			var homeBase = context.BaseBuilder != null && context.BaseBuilder.HasBaseCenter
				? RA2ScriptRunner.ClampToPlayableCell(world, context.BaseBuilder.BaseCenter)
				: RA2ScriptRunner.ClampToPlayableCell(world, nighthawks[0].Location);

			foreach (var shad in nighthawks)
			{
				transportReservedIds.Add(shad.ActorID);
				var cargo = shad.TraitOrDefault<Cargo>();
				if (cargo == null)
					continue;

				if (!transportMissions.TryGetValue(shad.ActorID, out var mission))
				{
					mission = new TransportMission { State = TransportOpState.Loading, StateEnteredTick = world.WorldTick };
					transportMissions[shad.ActorID] = mission;
				}

				switch (mission.State)
				{
					case TransportOpState.Loading:
					{
						var readyToLaunch = cargo.PassengerCount >= 3
							|| (cargo.PassengerCount >= 1 && world.WorldTick - mission.StateEnteredTick > 360);
						if (readyToLaunch && enemyCore != null)
						{
							var dropCell = FindSafeDropZoneNear(enemyCore.Location, minRadius: 4, maxRadius: 11);
							if (dropCell.HasValue)
							{
								mission.DropCell = dropCell.Value;
								mission.State = TransportOpState.Inserting;
								mission.StateEnteredTick = world.WorldTick;
								RA2ScriptRunner.IssueSmartMoveOrder(bot, world, shad, dropCell.Value, attackMove: false);
								break;
							}
						}

						if (cargo.HasSpace(1))
							RecruitDropPassengers(bot, shad, cargo, maxPassengers: 4, includeVehicles: false);
						break;
					}

					case TransportOpState.Inserting:
					{
						if (cargo.PassengerCount == 0)
						{
							mission.State = TransportOpState.Returning;
							mission.StateEnteredTick = world.WorldTick;
							RA2ScriptRunner.IssueSmartMoveOrder(bot, world, shad, homeBase, attackMove: false);
							break;
						}

						var dest = mission.DropCell ?? enemyCore?.Location;
						if (!dest.HasValue)
						{
							mission.State = TransportOpState.Returning;
							mission.StateEnteredTick = world.WorldTick;
							break;
						}

						var safeDest = RA2ScriptRunner.ClampToPlayableCell(world, dest.Value);
						var closeToDrop = (shad.Location - safeDest).LengthSquared <= 25;
						if (closeToDrop && cargo.CanUnload())
						{
							mission.State = TransportOpState.Unloading;
							mission.StateEnteredTick = world.WorldTick;
							bot.QueueOrder(new Order("Unload", shad, false));
						}
						else if (closeToDrop && shad.IsIdle && !cargo.CanUnload())
						{
							// Drop cell became obstructed; pick an alternate clear landing spot nearby.
							var alt = FindSafeDropZoneNear(safeDest, minRadius: 2, maxRadius: 8);
							if (alt.HasValue)
							{
								mission.DropCell = alt.Value;
								RA2ScriptRunner.IssueSmartMoveOrder(bot, world, shad, alt.Value, attackMove: false);
							}
						}
						else if (shad.IsIdle)
						{
							if (world.WorldTick - mission.StateEnteredTick > 500)
							{
								var alt = FindSafeDropZoneNear(enemyCore?.Location ?? safeDest, minRadius: 4, maxRadius: 14);
								if (alt.HasValue)
									mission.DropCell = alt.Value;
								mission.StateEnteredTick = world.WorldTick;
							}

							RA2ScriptRunner.IssueSmartMoveOrder(bot, world, shad, mission.DropCell ?? safeDest, attackMove: false);
						}

						break;
					}

					case TransportOpState.Unloading:
					{
						if (cargo.PassengerCount == 0 || world.WorldTick - mission.StateEnteredTick > 260)
						{
							mission.State = TransportOpState.Returning;
							mission.StateEnteredTick = world.WorldTick;
							mission.DropCell = null;
							RA2ScriptRunner.IssueSmartMoveOrder(bot, world, shad, homeBase, attackMove: false);
						}
						else if (shad.IsIdle && cargo.CanUnload())
						{
							bot.QueueOrder(new Order("Unload", shad, false));
						}

						break;
					}

					case TransportOpState.Returning:
					{
						if ((shad.Location - homeBase).LengthSquared <= 100 || world.WorldTick - mission.StateEnteredTick > 700)
						{
							mission.State = TransportOpState.Loading;
							mission.StateEnteredTick = world.WorldTick;
						}
						else if (shad.IsIdle)
						{
							RA2ScriptRunner.IssueSmartMoveOrder(bot, world, shad, homeBase, attackMove: false);
						}

						break;
					}
				}
			}
		}

		void ManageAmphibiousAssaults(IBot bot, RA2AiRulesConfig rules)
		{
			var transports = world.Actors
				.Where(a => a.Owner == player && !a.IsDead && !a.Disposed && a.IsInWorld && IsAmphibiousTransport(a.Info.Name))
				.ToList();

			if (transports.Count == 0)
				return;

			var enemy = primaryTargetEnemy ?? FindPrimaryEnemy();
			var enemyCore = enemy != null ? FindEnemyCoreBuilding(enemy, rules) : null;
			var homeBase = context.BaseBuilder != null && context.BaseBuilder.HasBaseCenter
				? RA2ScriptRunner.ClampToPlayableCell(world, context.BaseBuilder.BaseCenter)
				: RA2ScriptRunner.ClampToPlayableCell(world, transports[0].Location);
			var friendlyShore = FindFriendlyLandingCellNear(homeBase) ?? homeBase;

			foreach (var tr in transports)
			{
				transportReservedIds.Add(tr.ActorID);
				var cargo = tr.TraitOrDefault<Cargo>();
				if (cargo == null)
					continue;

				if (!transportMissions.TryGetValue(tr.ActorID, out var mission))
				{
					mission = new TransportMission { State = TransportOpState.Loading, StateEnteredTick = world.WorldTick };
					transportMissions[tr.ActorID] = mission;
				}

				switch (mission.State)
				{
					case TransportOpState.Loading:
					{
						var readyToCross = cargo.PassengerCount >= 3
							|| !cargo.HasSpace(3)
							|| (cargo.PassengerCount >= 1 && world.WorldTick - mission.StateEnteredTick > 400);
						if (readyToCross && enemyCore != null)
						{
							var beachCell = FindEnemyBeachLandingCell(enemyCore.Location, cargo, tr);
							if (beachCell.HasValue)
							{
								mission.DropCell = beachCell.Value;
								mission.State = TransportOpState.Inserting;
								mission.StateEnteredTick = world.WorldTick;
								RA2ScriptRunner.IssueSmartMoveOrder(bot, world, tr, beachCell.Value, attackMove: false);
								break;
							}
						}

						// Move empty transport onto friendly land/shore so ground units can board cleanly.
						if (tr.IsIdle && (tr.Location - friendlyShore).LengthSquared > 36)
							RA2ScriptRunner.IssueSmartMoveOrder(bot, world, tr, friendlyShore, attackMove: false);
						else if (cargo.HasSpace(1))
							RecruitDropPassengers(bot, tr, cargo, maxPassengers: 5, includeVehicles: true);
						break;
					}

					case TransportOpState.Inserting:
					{
						if (cargo.PassengerCount == 0)
						{
							mission.State = TransportOpState.Returning;
							mission.StateEnteredTick = world.WorldTick;
							RA2ScriptRunner.IssueSmartMoveOrder(bot, world, tr, friendlyShore, attackMove: false);
							break;
						}

						var beach = mission.DropCell;
						if (!beach.HasValue)
						{
							mission.State = TransportOpState.Returning;
							mission.StateEnteredTick = world.WorldTick;
							break;
						}

						var safeBeach = RA2ScriptRunner.ClampToPlayableCell(world, beach.Value);
						var nearBeach = (tr.Location - safeBeach).LengthSquared <= 36;
						if (nearBeach && cargo.CanUnload())
						{
							mission.State = TransportOpState.Unloading;
							mission.StateEnteredTick = world.WorldTick;
							bot.QueueOrder(new Order("Unload", tr, false));
						}
						else if (tr.IsIdle)
						{
							if (world.WorldTick - mission.StateEnteredTick > 500 && enemyCore != null)
							{
								var altBeach = FindEnemyBeachLandingCell(enemyCore.Location, cargo, tr);
								if (altBeach.HasValue)
									mission.DropCell = altBeach.Value;
								mission.StateEnteredTick = world.WorldTick;
							}

							RA2ScriptRunner.IssueSmartMoveOrder(bot, world, tr, mission.DropCell ?? safeBeach, attackMove: false);
						}

						break;
					}

					case TransportOpState.Unloading:
					{
						if (cargo.PassengerCount == 0 || world.WorldTick - mission.StateEnteredTick > 280)
						{
							mission.State = TransportOpState.Returning;
							mission.StateEnteredTick = world.WorldTick;
							mission.DropCell = null;
							RA2ScriptRunner.IssueSmartMoveOrder(bot, world, tr, friendlyShore, attackMove: false);
						}
						else if (tr.IsIdle && cargo.CanUnload())
						{
							bot.QueueOrder(new Order("Unload", tr, false));
						}

						break;
					}

					case TransportOpState.Returning:
					{
						if ((tr.Location - friendlyShore).LengthSquared <= 64 || world.WorldTick - mission.StateEnteredTick > 900)
						{
							mission.State = TransportOpState.Loading;
							mission.StateEnteredTick = world.WorldTick;
						}
						else if (tr.IsIdle)
						{
							RA2ScriptRunner.IssueSmartMoveOrder(bot, world, tr, friendlyShore, attackMove: false);
						}

						break;
					}
				}
			}
		}

		void ManageNavalFleet(IBot bot, RA2AiRulesConfig rules)
		{
			var ships = world.Actors
				.Where(a => a.Owner == player && !a.IsDead && !a.Disposed && a.IsInWorld
					&& KnownNavalCombatUnits.Contains(a.Info.Name)
					&& a.Info.HasTraitInfo<AttackBaseInfo>())
				.ToList();
			if (ships.Count == 0)
				return;

			// Pick highest-priority naval or coastal enemy target (ships, Naval Yards, coastal buildings).
			Actor bestTarget = null;
			var bestScore = int.MinValue;
			foreach (var e in world.Actors)
			{
				if (!RA2ScriptRunner.IsTargetableInPlayableMap(world, e))
					continue;
				if (e.Owner.NonCombatant || player.RelationshipWith(e.Owner) != PlayerRelationship.Enemy)
					continue;
				if (!e.Info.HasTraitInfo<IHealthInfo>())
					continue;

				var isShip = KnownNavalCombatUnits.Contains(e.Info.Name) || IsAmphibiousTransport(e.Info.Name);
				var isNavalYard = RA2BaseBuilder.IsNavalYard(e.Info, rules);
				var isCoastalBuilding = e.Info.HasTraitInfo<BuildingInfo>() && HasWaterNearCell(e.Location, 10);

				var score = isNavalYard ? 1000
					: isShip ? 800
					: isCoastalBuilding ? 500
					: 0;
				if (score == 0)
					continue;

				if (score > bestScore)
				{
					bestScore = score;
					bestTarget = e;
				}
			}

			if (bestTarget == null)
				return;

			foreach (var ship in ships)
			{
				if (!ship.IsIdle)
					continue;

				if (CanActorAttackTarget(ship, bestTarget))
					bot.QueueOrder(new Order("Attack", ship, Target.FromActor(bestTarget), false));
				else
					RA2ScriptRunner.IssueSmartMoveOrder(bot, world, ship, bestTarget.Location, attackMove: false);
			}
		}

		void RecruitDropPassengers(IBot bot, Actor transport, Cargo cargo, int maxPassengers, bool includeVehicles)
		{
			var slotsNeeded = Math.Max(0, maxPassengers - cargo.PassengerCount);
			if (slotsNeeded == 0)
				return;

			var candidates = new List<(Actor Unit, int Priority, int DistSq)>();
			foreach (var a in world.Actors)
			{
				if (a.Owner != player || a.IsDead || a.Disposed || !a.IsInWorld || a == transport)
					continue;
				if (!CanCargoAcceptPassenger(cargo, a))
					continue;
				if (guardActorIds.Contains(a.ActorID) || retreatingActorIds.Contains(a.ActorID) || transportReservedIds.Contains(a.ActorID))
					continue;
				if (RA2BaseBuilder.IsMcv(a.Info, context.Dataset.Rules)
					|| RA2BaseBuilder.IsStandardHarvester(a.Info, context.Dataset.Rules)
					|| string.Equals(a.Info.Name, "smin", StringComparison.OrdinalIgnoreCase))
					continue;

				var isVehicle = a.Info.TraitInfoOrDefault<MobileInfo>()?.Locomotor != "foot";
				if (isVehicle && !includeVehicles)
					continue;

				var d2 = (a.Location - transport.Location).LengthSquared;
				if (d2 > 900) // within 30 cells
					continue;

				var prio = KnownEngineers.Contains(a.Info.Name) ? 120
					: KnownHeroes.Contains(a.Info.Name) ? 110
					: isVehicle ? 95
					: a.Info.HasTraitInfo<AttackBaseInfo>() ? 70 : 0;
				if (prio == 0)
					continue;

				candidates.Add((a, prio, d2));
			}

			var picked = 0;
			foreach (var c in candidates.OrderByDescending(x => x.Priority).ThenBy(x => x.DistSq))
			{
				if (picked >= slotsNeeded)
					break;

				transportReservedIds.Add(c.Unit.ActorID);
				deathballActorIds.Remove(c.Unit.ActorID);
				IssueThrottledBoardOrder(bot, c.Unit, transport);
				picked++;
			}
		}

		static bool CanCargoAcceptPassenger(Cargo cargo, Actor unit)
		{
			if (cargo == null || unit == null)
				return false;

			var passenger = unit.TraitOrDefault<Passenger>();
			if (passenger == null)
				return false;

			if (!cargo.Info.Types.Contains(passenger.Info.CargoType))
				return false;

			return cargo.CanLoad(unit);
		}

		void IssueThrottledBoardOrder(IBot bot, Actor unit, Actor transport)
		{
			if (lastBoardOrders.TryGetValue(unit.ActorID, out var prev)
				&& prev.TransportId == transport.ActorID
				&& world.WorldTick - prev.IssuedTick < 80
				&& !unit.IsIdle)
				return;

			lastBoardOrders[unit.ActorID] = (transport.ActorID, world.WorldTick);
			bot.QueueOrder(new Order("EnterTransport", unit, Target.FromActor(transport), false));
		}

		void IssueIslandAwareWaveOrder(IBot bot, Actor unit, CPos dest, Actor enemyCore, CPos friendlyShore, bool assault)
		{
			if (cachedEnemyLandUnreachable && !unit.Info.HasTraitInfo<AircraftInfo>())
			{
				var baseCenter = context.BaseBuilder != null && context.BaseBuilder.HasBaseCenter
					? context.BaseBuilder.BaseCenter
					: friendlyShore;
				if (!IsOnEnemySideOfMap(unit.Location, baseCenter, enemyCore.Location))
				{
					if ((unit.Location - friendlyShore).LengthSquared > 64)
						IssueWaveOrder(bot, unit, friendlyShore, null, assault: false);
					return;
				}
			}

			IssueWaveOrder(bot, unit, dest, enemyCore, assault);
		}

		static bool IsOnEnemySideOfMap(CPos unitCell, CPos ownBase, CPos enemyBase) =>
			(unitCell - enemyBase).LengthSquared < (unitCell - ownBase).LengthSquared;

		void UpdateIslandDetection(RA2AiRulesConfig rules)
		{
			if (world.WorldTick - islandCheckTick < 600)
				return;

			islandCheckTick = world.WorldTick;
			if (context.BaseBuilder == null || !context.BaseBuilder.HasBaseCenter)
			{
				cachedEnemyLandUnreachable = false;
				return;
			}

			var enemy = FindPrimaryEnemy();
			var enemyCore = enemy != null ? FindEnemyCoreBuilding(enemy, rules) : null;
			if (enemyCore == null)
			{
				cachedEnemyLandUnreachable = false;
				return;
			}

			var pathFinder = world.WorldActor.TraitOrDefault<IPathFinder>();
			var landLocomotor = world.WorldActor.TraitsImplementing<Locomotor>()
				.FirstOrDefault(l => string.Equals(l.Info.Name, "tracked", StringComparison.OrdinalIgnoreCase)
					|| string.Equals(l.Info.Name, "wheeled", StringComparison.OrdinalIgnoreCase)
					|| string.Equals(l.Info.Name, "foot", StringComparison.OrdinalIgnoreCase));
			if (pathFinder == null || landLocomotor == null)
			{
				cachedEnemyLandUnreachable = false;
				return;
			}

			var start = FindPassableLandCellNear(context.BaseBuilder.BaseCenter, 8);
			var goal = FindPassableLandCellNear(enemyCore.Location, 8);
			if (!start.HasValue || !goal.HasValue)
			{
				cachedEnemyLandUnreachable = false;
				return;
			}

			cachedEnemyLandUnreachable = !pathFinder.PathExistsForLocomotor(landLocomotor, start.Value, goal.Value);
		}

		CPos? FindPassableLandCellNear(CPos origin, int maxRadius)
		{
			if (IsPassableFlankCell(origin))
				return origin;

			foreach (var c in world.Map.FindTilesInAnnulus(origin, 1, maxRadius))
				if (IsPassableFlankCell(c))
					return c;

			return null;
		}

		CPos? FindSafeDropZoneNear(CPos enemyCore, int minRadius, int maxRadius)
		{
			var enemyDefenses = world.Actors
				.Where(a => !a.IsDead && !a.Disposed && a.IsInWorld && a.Info.HasTraitInfo<BuildingInfo>()
					&& player.RelationshipWith(a.Owner) == PlayerRelationship.Enemy
					&& RA2BaseBuilder.IsBaseDefense(a.Info, context.Dataset.Rules))
				.Select(a => a.Location)
				.ToList();

			CPos? best = null;
			var bestPenalty = int.MaxValue;
			foreach (var c in world.Map.FindTilesInAnnulus(enemyCore, minRadius, maxRadius))
			{
				if (!IsPassableFlankCell(c))
					continue;
				if (world.ActorMap.AnyActorsAt(c))
					continue;

				var nearbyDef = enemyDefenses.Count(d => (d - c).LengthSquared <= 64);
				var penalty = nearbyDef * 500 + (c - enemyCore).LengthSquared;
				if (penalty < bestPenalty)
				{
					bestPenalty = penalty;
					best = c;
				}
			}

			return best;
		}

		CPos? FindFriendlyLandingCellNear(CPos baseCenter)
		{
			var maxSearch = Math.Min(36, world.Map.Grid.MaximumTileSearchRange);
			for (var waterRadius = 1; waterRadius <= 2; waterRadius++)
			{
				CPos? best = null;
				var bestDist = int.MaxValue;
				foreach (var c in world.Map.FindTilesInAnnulus(baseCenter, 2, maxSearch))
				{
					if (!IsPassableFlankCell(c) || !HasWaterNearCell(c, waterRadius))
						continue;

					var d = (c - baseCenter).LengthSquared;
					if (d < bestDist)
					{
						bestDist = d;
						best = c;
					}
				}

				if (best.HasValue)
					return best;
			}

			return null;
		}

		CPos? FindEnemyBeachLandingCell(CPos enemyCore, Cargo cargo, Actor transport = null)
		{
			var unloadTerrains = cargo.Info.UnloadTerrainTypes;
			var maxSearch = Math.Min(48, world.Map.Grid.MaximumTileSearchRange);
			var pathFinder = transport != null ? world.WorldActor.TraitOrDefault<IPathFinder>() : null;
			var locomotor = transport?.TraitOrDefault<Mobile>()?.Locomotor;

			for (var waterRadius = 1; waterRadius <= 2; waterRadius++)
			{
				var candidates = new List<(CPos Cell, int DistSq)>();
				foreach (var c in world.Map.FindTilesInAnnulus(enemyCore, 3, maxSearch))
				{
					if (!world.Map.ContainsPlayableCell(c))
						continue;

					var terrain = world.Map.GetTerrainInfo(c).Type;
					if (unloadTerrains.Count > 0 ? !unloadTerrains.Contains(terrain) : !IsPassableFlankCell(c))
						continue;

					if (!HasWaterNearCell(c, waterRadius) || world.ActorMap.AnyActorsAt(c))
						continue;

					candidates.Add((c, (c - enemyCore).LengthSquared));
				}

				candidates.Sort((a, b) => a.DistSq.CompareTo(b.DistSq));
				var checkedReachability = 0;
				foreach (var cand in candidates)
				{
					if (pathFinder != null && locomotor != null && transport != null && checkedReachability < 12)
					{
						checkedReachability++;
						if (!pathFinder.PathExistsForLocomotor(locomotor, transport.Location, cand.Cell))
							continue;
					}

					return cand.Cell;
				}
			}

			return null;
		}

		bool HasWaterNearCell(CPos cell, int radius)
		{
			foreach (var c in world.Map.FindTilesInAnnulus(cell, 1, radius))
			{
				if (!world.Map.Contains(c))
					continue;

				if (string.Equals(world.Map.GetTerrainInfo(c).Type, "Water", StringComparison.OrdinalIgnoreCase))
					return true;
			}

			return false;
		}

		void PruneDeadTransportMissions()
		{
			if (transportMissions.Count == 0)
				return;

			var alive = new HashSet<uint>();
			foreach (var a in world.Actors)
				if (a.Owner == player && !a.IsDead && !a.Disposed && a.IsInWorld && transportMissions.ContainsKey(a.ActorID))
					alive.Add(a.ActorID);

			foreach (var id in transportMissions.Keys.Where(k => !alive.Contains(k)).ToList())
				transportMissions.Remove(id);
		}
	}
}
