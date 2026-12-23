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
		RA2EnemyThreatProfile AnalyzeEnemyThreats(RA2AiRulesConfig rules)
		{
			var air = 0;
			var armor = 0;
			var infantry = 0;
			var defenses = 0;
			var superweapons = 0;
			var harvesters = 0;

			foreach (var a in world.Actors)
			{
				if (a.IsDead || a.Disposed || !a.IsInWorld)
					continue;
				if (a.Owner.NonCombatant || player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy)
					continue;

				var name = a.Info.Name;
				if (a.Info.HasTraitInfo<BuildingInfo>())
				{
					if (RA2BaseBuilder.IsSuperweaponStructure(a.Info))
						superweapons++;
					else if (RA2BaseBuilder.IsBaseDefense(a.Info, rules))
						defenses++;
					else if (string.Equals(name, "yarefn", StringComparison.OrdinalIgnoreCase))
						harvesters++;
					continue;
				}

				if (RA2BaseBuilder.IsStandardHarvester(a.Info, rules) || string.Equals(name, "smin", StringComparison.OrdinalIgnoreCase))
				{
					harvesters++;
					continue;
				}

				if (KnownAirUnits.Contains(name) || a.Info.HasTraitInfo<AircraftInfo>())
					air++;
				else if (KnownHeavyArmor.Contains(name) || (a.Info.HasTraitInfo<MobileInfo>() && (a.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0) >= 650))
					armor++;
				else if (a.Info.HasTraitInfo<MobileInfo>() && a.Info.HasTraitInfo<AttackBaseInfo>())
					infantry++;
			}

			return new RA2EnemyThreatProfile(air, armor, infantry, defenses, superweapons, harvesters);
		}

		void TickCounterProduction(IBot bot, RA2AiRulesConfig rules, RA2EnemyThreatProfile threats)
		{
			var cash = GetTotalMoney();
			if (cash < rules.CreditReserve)
				return;

			var ownedCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
			var totalCombatInfantry = 0;
			var totalAntiAir = 0;
			var totalGuards = 0;
			var totalEngineers = 0;
			var standardRefineries = 0;
			var standardHarvesters = 0;
			var totalSlaveMiners = 0;

			foreach (var a in world.Actors)
			{
				if (a.Owner != player || a.IsDead || a.Disposed || !a.IsInWorld)
					continue;

				var name = a.Info.Name;
				ownedCounts.TryGetValue(name, out var c);
				ownedCounts[name] = c + 1;

				if (a.Info.HasTraitInfo<BuildingInfo>())
				{
					if (string.Equals(name, "yarefn", StringComparison.OrdinalIgnoreCase))
						totalSlaveMiners++;
					else if (RA2BaseBuilder.IsRefinery(a.Info, rules))
						standardRefineries++;
					continue;
				}

				if (RA2BaseBuilder.IsStandardHarvester(a.Info, rules))
					standardHarvesters++;
				else if (string.Equals(name, "smin", StringComparison.OrdinalIgnoreCase))
					totalSlaveMiners++;

				if (KnownEngineers.Contains(name))
					totalEngineers++;
				if (KnownBaseGuards.Contains(name))
					totalGuards++;
				if (KnownAntiAirVehicles.Contains(name) || KnownAntiAirInfantry.Contains(name))
					totalAntiAir++;

				if (a.Info.HasTraitInfo<AttackBaseInfo>() && (a.Info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0) <= 600)
					totalCombatInfantry++;
			}

			// Emergency harvester protection: if we have refineries but 0 harvesters, reserve cash to replace a harvester immediately!
			var criticalHarvesterShortage = (standardRefineries > 0 && standardHarvesters == 0)
				|| (standardRefineries == 0 && totalSlaveMiners == 0 && ownedCounts.ContainsKey("yaweap"));

			// Aircraft queue: always keep airfields/pads busy (unless starving for a replacement harvester).
			if (!criticalHarvesterShortage)
			{
				foreach (var aq in AIUtils.FindQueues(player, "Aircraft").Where(q => q.Enabled))
				{
					if (aq.AllQueued().Any())
						continue;

					var buildables = aq.BuildableItems().ToList();
					if (buildables.Count == 0)
						continue;

					var pick = buildables.OrderByDescending(GetCost).FirstOrDefault();
					if (pick != null && cash >= GetCost(pick) / 2 && aq.CanQueue(pick, out _, out _))
						bot.QueueOrder(Order.StartProduction(aq.Actor, pick.Name, 1));
				}
			}

			var vq = AIUtils.FindQueues(player, "Vehicle").FirstOrDefault(q => q.Enabled);
			if (vq != null && !vq.AllQueued().Any())
			{
				var allVehicles = vq.BuildableItems().ToList();
				var desiredHarvs = standardRefineries > 0 ? Math.Min(standardRefineries * 2, 6) : 0;
				var needHarvester = desiredHarvs > 0 && standardHarvesters < desiredHarvs
					&& (standardHarvesters < 2 || cash >= 1600);
				var sminInfo = allVehicles.FirstOrDefault(a => string.Equals(a.Name, "smin", StringComparison.OrdinalIgnoreCase));
				var needSlaveMiner = sminInfo != null && totalSlaveMiners < 5 && (totalSlaveMiners < 2 || cash >= 1800);

				if (needHarvester)
				{
					var harvInfo = allVehicles.FirstOrDefault(a => RA2BaseBuilder.IsStandardHarvester(a, rules));
					if (harvInfo != null && cash >= Math.Max(rules.CreditReserve, GetCost(harvInfo) / 2) && vq.CanQueue(harvInfo, out _, out _))
						bot.QueueOrder(Order.StartProduction(vq.Actor, harvInfo.Name, 1));
				}
				else if (needSlaveMiner)
				{
					if (cash >= Math.Max(rules.CreditReserve, GetCost(sminInfo) / 2) && vq.CanQueue(sminInfo, out _, out _))
						bot.QueueOrder(Order.StartProduction(vq.Actor, sminInfo.Name, 1));
				}
				else if (!criticalHarvesterShortage)
				{
					var buildables = allVehicles
						.Where(a => !RA2BaseBuilder.IsMcv(a, rules)
							&& !RA2BaseBuilder.IsStandardHarvester(a, rules)
							&& !string.Equals(a.Name, "smin", StringComparison.OrdinalIgnoreCase))
						.ToList();

					if (buildables.Count > 0)
					{
						ActorInfo pick = null;

						// (with a replacement cooldown so the AI doesn't repeatedly feed helicopters into heavy enemy AA).
						if (world.WorldTick >= 4500 && world.WorldTick >= nextNighthawkBuildTick && cash >= 2600
							&& (!ownedCounts.TryGetValue("shad", out var shadCount) || shadCount == 0))
						{
							pick = buildables.FirstOrDefault(a => string.Equals(a.Name, "shad", StringComparison.OrdinalIgnoreCase));
							if (pick != null)
								nextNighthawkBuildTick = world.WorldTick + 3000;
						}

						if (pick == null && cachedEnemyLandUnreachable)
						{
							var airAssault = buildables.Where(a => a.HasTraitInfo<AircraftInfo>() && a.HasTraitInfo<AttackBaseInfo>()).ToList();
							if (airAssault.Count > 0 && world.LocalRandom.Next(100) < 65)
								pick = airAssault[world.LocalRandom.Next(airAssault.Count)];
						}

						pick ??= ChooseCounterVehicle(buildables, threats, ownedCounts, totalAntiAir, cash, n => world.LocalRandom.Next(n));
						if (pick != null && cash >= Math.Max(rules.CreditReserve, GetCost(pick) / 2) && vq.CanQueue(pick, out _, out _))
							bot.QueueOrder(Order.StartProduction(vq.Actor, pick.Name, 1));
					}
				}
			}

			var iq = AIUtils.FindQueues(player, "Infantry").FirstOrDefault(q => q.Enabled);
			if (iq != null && !iq.AllQueued().Any() && !criticalHarvesterShortage)
			{
				var buildables = iq.BuildableItems().ToList();
				if (buildables.Count > 0)
				{
					ActorInfo infPick = null;

					// Priority A: Early Engineer rush for unclaimed neutral Oil Derricks / Airports / Hospitals.
					var unclaimedTech = CountUnclaimedNeutralTech(rules);
					if (unclaimedTech > 0 && totalEngineers < Math.Min(3, unclaimedTech) && cash >= 500)
						infPick = buildables.FirstOrDefault(a => KnownEngineers.Contains(a.Name));

					// Priority B: Anti-spy / anti-engineer base guards (Dogs / Brutes).
					if (infPick == null && totalGuards < 2 && cash >= 250)
						infPick = buildables.FirstOrDefault(a => KnownBaseGuards.Contains(a.Name));

					// Priority C: Unique faction Hero units (Tanya, Boris, Yuri Prime) when unlocked.
					if (infPick == null && cash >= 1500)
					{
						infPick = buildables.FirstOrDefault(a => KnownHeroes.Contains(a.Name)
							&& (!ownedCounts.TryGetValue(a.Name, out var hc) || hc == 0));
					}

					// Priority C2: Train specialist passengers (GGI / Chrono Legionnaire / Sniper) when an owned Battle Fortress has open ports,
					// or 1 engineer if an Allied Nighthawk is waiting to load a drop squad.
					if (infPick == null && cash >= 600 && HasUnderfilledBattleFortress())
					{
						infPick = buildables.FirstOrDefault(a => string.Equals(a.Name, "ggi", StringComparison.OrdinalIgnoreCase))
							?? buildables.FirstOrDefault(a => string.Equals(a.Name, "cleg", StringComparison.OrdinalIgnoreCase))
							?? buildables.FirstOrDefault(a => string.Equals(a.Name, "snipe", StringComparison.OrdinalIgnoreCase));
					}

					if (infPick == null && totalEngineers < 2 && cash >= 500 && HasLoadingDropTransport())
						infPick = buildables.FirstOrDefault(a => KnownEngineers.Contains(a.Name));

					// Priority D: Counter-infantry (cap normal infantry unless rich so armor stays priority).
					if (infPick == null && (totalCombatInfantry < 16 || cash >= 3500))
						infPick = ChooseCounterInfantry(buildables, threats, ownedCounts, totalAntiAir, cash, n => world.LocalRandom.Next(n));

					if (infPick != null && cash >= Math.Max(rules.CreditReserve, GetCost(infPick) / 2) && iq.CanQueue(infPick, out _, out _))
						bot.QueueOrder(Order.StartProduction(iq.Actor, infPick.Name, 1));
				}
			}

			var sq = AIUtils.FindQueues(player, "Ship").FirstOrDefault(q => q.Enabled);
			if (sq != null && !sq.AllQueued().Any() && cash >= 1000)
			{
				var allShips = sq.BuildableItems().ToList();
				var ownedTransports = CountOwnedAmphibiousTransports(ownedCounts);
				ActorInfo shipPick = null;

				if (cachedEnemyLandUnreachable && ownedTransports < 2)
					shipPick = allShips.FirstOrDefault(a => IsAmphibiousTransport(a.Name));
				else if (!cachedEnemyLandUnreachable && ownedTransports == 0 && cash >= 3000 && world.WorldTick >= 6000)
					shipPick = allShips.FirstOrDefault(a => IsAmphibiousTransport(a.Name));

				if (shipPick == null && cash >= 1500)
				{
					var buildables = allShips
						.Where(a => a.HasTraitInfo<AttackBaseInfo>())
						.OrderByDescending(GetCost)
						.ToList();
					if (buildables.Count > 0)
					{
						shipPick = threats.AirUnits >= 2
							? buildables.FirstOrDefault(a => string.Equals(a.Name, "aegis", StringComparison.OrdinalIgnoreCase)) ?? buildables[0]
							: buildables[world.LocalRandom.Next(Math.Min(3, buildables.Count))];
					}
				}

				if (shipPick != null && sq.CanQueue(shipPick, out _, out _))
					bot.QueueOrder(Order.StartProduction(sq.Actor, shipPick.Name, 1));
			}
		}

		/// <summary>
		/// Deterministic dynamic counter-vehicle selector (unit-tested directly).
		/// </summary>
		public static ActorInfo ChooseCounterVehicle(
			IReadOnlyList<ActorInfo> buildables,
			RA2EnemyThreatProfile threats,
			IReadOnlyDictionary<string, int> ownedCounts,
			int currentAntiAir,
			int cash,
			Func<int, int> nextRandom)
		{
			if (buildables == null || buildables.Count == 0)
				return null;

			ActorInfo PickFrom(List<ActorInfo> pool)
			{
				if (pool.Count == 0)
					return null;
				if (pool.Count == 1)
					return pool[0];
				return pool[nextRandom(pool.Count)];
			}

			var affordable = buildables.Where(a => GetCost(a) <= Math.Max(1500, cash)).ToList();
			var source = affordable.Count > 0 ? affordable : buildables.ToList();

			if (threats.AirUnits >= 2 && currentAntiAir < threats.AirUnits + 2)
			{
				var aaPool = source.Where(a => KnownAntiAirVehicles.Contains(a.Name)).ToList();
				if (aaPool.Count > 0)
					return PickFrom(aaPool);
			}

			if (threats.BaseDefenses >= 5)
			{
				var siegePool = source.Where(a => KnownSiegeVehicles.Contains(a.Name)).ToList();
				if (siegePool.Count > 0 && nextRandom(100) < 45)
					return PickFrom(siegePool);
			}

			if (threats.Infantry >= 10 && threats.HeavyArmor < 4)
			{
				var aiPool = source.Where(a => KnownAntiInfantryVehicles.Contains(a.Name)).ToList();
				if (aiPool.Count > 0 && nextRandom(100) < 50)
					return PickFrom(aiPool);
			}

			var elitePool = source
				.Where(a => KnownEliteArmor.Contains(a.Name))
				.OrderByDescending(GetCost)
				.ToList();
			if (elitePool.Count > 0)
			{
				// Prefer top 3 highest-tier armor units so Ultimate fields terrifying late-game armies.
				var topTier = elitePool.Take(Math.Min(3, elitePool.Count)).ToList();
				return PickFrom(topTier);
			}

			var combatFallback = source
				.Where(a => a.HasTraitInfo<AttackBaseInfo>())
				.OrderByDescending(GetCost)
				.Take(3)
				.ToList();
			return PickFrom(combatFallback) ?? source[0];
		}

		/// <summary>
		/// Deterministic dynamic counter-infantry selector (unit-tested directly).
		/// </summary>
		public static ActorInfo ChooseCounterInfantry(
			IReadOnlyList<ActorInfo> buildables,
			RA2EnemyThreatProfile threats,
			IReadOnlyDictionary<string, int> ownedCounts,
			int currentAntiAir,
			int cash,
			Func<int, int> nextRandom)
		{
			if (buildables == null || buildables.Count == 0)
				return null;

			ActorInfo PickFrom(List<ActorInfo> pool)
			{
				if (pool.Count == 0)
					return null;
				if (pool.Count == 1)
					return pool[0];
				return pool[nextRandom(pool.Count)];
			}

			var combat = buildables
				.Where(a => a.HasTraitInfo<AttackBaseInfo>() && !KnownEngineers.Contains(a.Name) && !KnownBaseGuards.Contains(a.Name))
				.ToList();
			if (combat.Count == 0)
				return null;

			if (threats.AirUnits >= 2 && currentAntiAir < threats.AirUnits + 2)
			{
				var aaPool = combat.Where(a => KnownAntiAirInfantry.Contains(a.Name)).ToList();
				if (aaPool.Count > 0)
					return PickFrom(aaPool);
			}

			if (threats.Infantry >= 8)
			{
				var antiInf = combat.Where(a => KnownAntiInfantryInfantry.Contains(a.Name)).ToList();
				if (antiInf.Count > 0 && nextRandom(100) < 55)
					return PickFrom(antiInf);
			}

			if (threats.HeavyArmor >= 3)
			{
				var antiArmor = combat.Where(a => KnownAntiArmorInfantry.Contains(a.Name)).ToList();
				if (antiArmor.Count > 0 && nextRandom(100) < 65)
					return PickFrom(antiArmor);
			}

			// High-value versatile infantry (Rocketeers, GGI, Desolator, Yuri, Brute, GI/Conscript/Initiate).
			var topInf = combat.OrderByDescending(GetCost).Take(Math.Min(4, combat.Count)).ToList();
			return PickFrom(topInf);
		}
	}
}
