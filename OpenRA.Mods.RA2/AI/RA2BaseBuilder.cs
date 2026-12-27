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
using OpenRA.Mods.RA2.Traits.AresPhobos;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.AI
{
	public enum RA2BuildPlacementRole
	{
		General,
		Refinery,
		Defense,
		NavalYard
	}

	/// <summary>
	/// Native Red Alert 2 / Yuri's Revenge base construction and economy controller.
	/// Mirrors HouseClass::AI_Base_Construction for Allies, Soviets, Yuri, and external mod sides
	/// using rules.ini / rulesmd.ini [AI] and [General] difficulty parameters at 16 ms reference ticks.
	/// </summary>
	public sealed class RA2BaseBuilder
	{
		// Tick cadence at 16 ms reference timestep (~250-500 ms intervals, staggered per player).
		const int BaseTickInterval = 20;
		const int EconomyTickInterval = 45;
		const int RepairScanInterval = 60;
		const int SlaveRelocateScanInterval = 180;
		const int MaxBaseSearchRadius = 24;
		const int MaxResourceScanRadius = 30;
		const int MaxSlaveOreScanRadius = 48;
		const int LocalSlaveOreRadius = 14;

		// Walls and un-garrisoned bunkers are skipped when AIBuildsWalls=no (stock RA2/YR).
		static readonly HashSet<string> SkippedWallAndBunkerTypes = new(StringComparer.OrdinalIgnoreCase)
		{
			"gawall", "nawall", "gafwll", "gagate_a", "gagate_b", "nagate_a", "nagate_b",
			"nabnkr", "natbnk", "gadumy"
		};

		static readonly HashSet<string> KnownSuperweaponTypes = new(StringComparer.OrdinalIgnoreCase)
		{
			"gaweat", "gacsph", "namisl", "nairon", "yappet", "yagntc"
		};

		static readonly HashSet<string> KnownExtraTechTypes = new(StringComparer.OrdinalIgnoreCase)
		{
			"gaorep", "naclon", "yagrnd", "gadept", "nadept"
		};

		static readonly HashSet<string> KnownSupportUtilityTypes = new(StringComparer.OrdinalIgnoreCase)
		{
			"gaspysat", "gagap"
		};

		readonly World world;
		readonly Player player;
		readonly RA2SkirmishAiModule context;
		readonly PowerManager powerManager;
		readonly PlayerResources playerResources;
		readonly IResourceLayer resourceLayer;
		readonly IBotPositionsUpdated[] notifyPositionsUpdated;

		readonly Dictionary<string, int> placementFailures = new(StringComparer.OrdinalIgnoreCase);
		readonly Dictionary<string, int> placementCooldownUntilTick = new(StringComparer.OrdinalIgnoreCase);
		readonly HashSet<uint> configuredRallyProducers = new();

		CPos baseCenter;
		bool hasBaseCenter;
		int baseTickCountdown;
		int economyTickCountdown;
		int repairTickCountdown;
		int slaveRelocateCountdown;
		bool firstTick = true;

		public CPos BaseCenter => baseCenter;
		public bool HasBaseCenter => hasBaseCenter;

		public RA2BaseBuilder(World world, Player player, RA2SkirmishAiModule context)
		{
			this.world = world;
			this.player = player;
			this.context = context;
			powerManager = player.PlayerActor.TraitOrDefault<PowerManager>();
			playerResources = player.PlayerActor.TraitOrDefault<PlayerResources>();
			resourceLayer = world.WorldActor.TraitOrDefault<IResourceLayer>();
			notifyPositionsUpdated = player.PlayerActor.TraitsImplementing<IBotPositionsUpdated>().ToArray();

			// Stagger initial evaluation per bot using deterministic SharedRandom so bots don't spike on the same tick.
			baseTickCountdown = 5 + (int)(player.PlayerActor.ActorID % 11);
			economyTickCountdown = 20 + (int)(player.PlayerActor.ActorID % 17);
			repairTickCountdown = RepairScanInterval;
			slaveRelocateCountdown = SlaveRelocateScanInterval;
		}

		public void Tick(IBot bot)
		{
			var rules = context.Dataset?.Rules;
			if (rules == null)
				return;

			if (firstTick)
			{
				firstTick = false;
				UpdateBaseCenter(rules);
				ManageMcvs(bot, rules, allowMove: false);
			}

			if (--baseTickCountdown <= 0)
			{
				baseTickCountdown = BaseTickInterval;
				UpdateBaseCenter(rules);
				ManageMcvs(bot, rules, allowMove: true);
				TickBuildingQueue(bot, rules);
				TickSupportQueue(bot, rules);
				UpdateRallyPoints(bot);
			}

			if (--economyTickCountdown <= 0)
			{
				economyTickCountdown = EconomyTickInterval;
				ManageEconomyUnits(bot, rules);
			}

			if (--repairTickCountdown <= 0)
			{
				repairTickCountdown = RepairScanInterval;
				ScanDamagedBuildings(bot, rules);
			}

			if (--slaveRelocateCountdown <= 0)
			{
				slaveRelocateCountdown = SlaveRelocateScanInterval;
				RelocateDepletedSlaveMiners(bot);
			}
		}

		public void RespondToAttack(IBot bot, Actor self, AttackInfo e)
		{
			if (self.IsDead || self.Owner != player)
				return;

			if (e.Attacker?.Owner != null && player.RelationshipWith(e.Attacker.Owner) == PlayerRelationship.Neutral)
				return;

			var rules = context.Dataset?.Rules;
			if (rules == null || rules.MaxIQLevels < rules.IQRepairSell)
				return;

			if (playerResources != null && playerResources.Cash + playerResources.Resources < rules.CreditReserve)
				return;

			var rb = self.TraitOrDefault<RepairableBuilding>();
			if (rb != null && !rb.RepairActive && e.DamageState > DamageState.Undamaged)
				bot.QueueOrder(new Order("RepairBuilding", player.PlayerActor, Target.FromActor(self), false));
		}

		void UpdateBaseCenter(RA2AiRulesConfig rules)
		{
			var cy = FindOwnedActors(a => IsConstructionYard(a.Info, rules)).FirstOrDefault();
			if (cy != null)
			{
				SetBaseCenter(cy.Location);
				return;
			}

			if (hasBaseCenter)
				return;

			var mcv = FindOwnedActors(a => IsMcv(a.Info, rules)).FirstOrDefault();
			if (mcv != null)
			{
				SetBaseCenter(mcv.Location);
				return;
			}

			var anyBuilding = FindOwnedActors(a => a.Info.HasTraitInfo<BuildingInfo>()).FirstOrDefault();
			if (anyBuilding != null)
				SetBaseCenter(anyBuilding.Location);
		}

		void SetBaseCenter(CPos cell)
		{
			if (hasBaseCenter && baseCenter == cell)
				return;

			baseCenter = cell;
			hasBaseCenter = true;
			foreach (var n in notifyPositionsUpdated)
			{
				n.UpdatedBaseCenter(cell);
				n.UpdatedDefenseCenter(cell);
			}
		}

		void ManageMcvs(IBot bot, RA2AiRulesConfig rules, bool allowMove)
		{
			var mcvs = FindOwnedActors(a => IsMcv(a.Info, rules)).ToList();
			var existingCys = FindOwnedActors(a => IsConstructionYard(a.Info, rules)).ToList();
			var hasCy = existingCys.Count > 0;

			foreach (var mcv in mcvs)
			{
				if (!mcv.IsIdle)
					continue;

				var transforms = mcv.Info.TraitInfoOrDefault<TransformsInfo>();
				if (transforms == null || !world.Map.Rules.Actors.TryGetValue(transforms.IntoActor, out var cyInfo))
					continue;

				var bi = cyInfo.TraitInfoOrDefault<BuildingInfo>();
				if (bi == null)
					continue;

				// Ultimate AI expansion MCV: deploy near a distant ore field away from existing ConYards.
				if (context.Difficulty.IsUltimate() && hasCy)
				{
					var expCell = FindExpansionMcvDeployCell(mcv, cyInfo, bi, transforms.Offset, existingCys);
					if (expCell.HasValue)
					{
						if (expCell.Value == mcv.Location && world.CanPlaceBuilding(mcv.Location + transforms.Offset, cyInfo, bi, mcv))
						{
							bot.QueueOrder(new Order("DeployTransform", mcv, false));
						}
						else
						{
							bot.QueueOrder(new Order("Move", mcv, Target.FromCell(world, expCell.Value), false));
							bot.QueueOrder(new Order("DeployTransform", mcv, true));
						}

						continue;
					}
				}

				if (world.CanPlaceBuilding(mcv.Location + transforms.Offset, cyInfo, bi, mcv))
				{
					bot.QueueOrder(new Order("DeployTransform", mcv, false));
					continue;
				}

				if (!allowMove)
					continue;

				var target = FindMcvDeployCell(mcv, cyInfo, bi, transforms.Offset);
				if (target.HasValue)
				{
					bot.QueueOrder(new Order("Move", mcv, Target.FromCell(world, target.Value), false));
					bot.QueueOrder(new Order("DeployTransform", mcv, true));
				}
			}

			// Rebuild MCV if we lost all Construction Yards and have no MCVs,
			// OR for Ultimate AI: build a 2nd expansion MCV when local ore is depleted and distant ore exists.
			var wantExpansionMcv = context.Difficulty.IsUltimate()
				&& existingCys.Count == 1
				&& mcvs.Count == 0
				&& GetTotalMoney() >= 4500
				&& hasBaseCenter
				&& !HasOreWithin(baseCenter, 18)
				&& HasDistantOrePatch(existingCys);

			if ((!hasCy && mcvs.Count == 0) || wantExpansionMcv)
			{
				var vq = GetQueue("Vehicle");
				if (vq != null && !vq.AllQueued().Any())
				{
					var mcvBuildable = vq.BuildableItems().FirstOrDefault(a => IsMcv(a, rules));
					if (mcvBuildable != null && vq.CanQueue(mcvBuildable, out _, out _))
						bot.QueueOrder(Order.StartProduction(vq.Actor, mcvBuildable.Name, 1));
				}
			}
		}

		bool HasDistantOrePatch(List<Actor> existingCys)
		{
			if (resourceLayer == null || !hasBaseCenter)
				return false;

			var maxRange = Math.Min(64, world.Map.Grid.MaximumTileSearchRange);
			if (maxRange <= 22)
				return false;

			foreach (var cell in world.Map.FindTilesInAnnulus(baseCenter, 22, maxRange))
			{
				if (resourceLayer.GetResource(cell).Type == null)
					continue;

				var nearExistingCy = existingCys.Any(cy => (cy.Location - cell).LengthSquared < 256);
				if (!nearExistingCy)
					return true;
			}

			return false;
		}

		CPos? FindExpansionMcvDeployCell(Actor mcv, ActorInfo cyInfo, BuildingInfo bi, CVec offset, List<Actor> existingCys)
		{
			if (resourceLayer == null)
				return null;

			CPos? bestOre = null;
			var bestDist = int.MaxValue;
			var origin = hasBaseCenter ? baseCenter : mcv.Location;
			var maxRange = Math.Min(64, world.Map.Grid.MaximumTileSearchRange);
			if (maxRange <= 20)
				return null;

			foreach (var cell in world.Map.FindTilesInAnnulus(origin, 20, maxRange))
			{
				if (resourceLayer.GetResource(cell).Type == null)
					continue;

				if (existingCys.Any(cy => (cy.Location - cell).LengthSquared < 256))
					continue;

				var d = (cell - origin).LengthSquared;
				if (d < bestDist)
				{
					bestDist = d;
					bestOre = cell;
				}
			}

			if (!bestOre.HasValue)
				return null;

			foreach (var cell in world.Map.FindTilesInAnnulus(bestOre.Value, 2, 10))
			{
				if (world.CanPlaceBuilding(cell + offset, cyInfo, bi, mcv))
					return cell;
			}

			return null;
		}

		CPos? FindMcvDeployCell(Actor mcv, ActorInfo cyInfo, BuildingInfo bi, CVec offset)
		{
			var origin = hasBaseCenter ? baseCenter : mcv.Location;
			foreach (var cell in world.Map.FindTilesInAnnulus(origin, 1, 14))
			{
				if (world.CanPlaceBuilding(cell + offset, cyInfo, bi, mcv))
					return cell;
			}

			return null;
		}

		void ManageEconomyUnits(IBot bot, RA2AiRulesConfig rules)
		{
			var mobileSlaveMiners = FindOwnedActors(a => string.Equals(a.Info.Name, "smin", StringComparison.OrdinalIgnoreCase)).ToList();
			var deployedSlaveMiners = FindOwnedActors(a => string.Equals(a.Info.Name, "yarefn", StringComparison.OrdinalIgnoreCase)).ToList();

			if (mobileSlaveMiners.Count > 0 && world.Map.Rules.Actors.TryGetValue("yarefn", out var yarefnInfo))
			{
				var bi = yarefnInfo.TraitInfoOrDefault<BuildingInfo>();
				if (bi != null)
				{
					foreach (var smin in mobileSlaveMiners)
					{
						if (!smin.IsIdle)
							continue;

						var transforms = smin.Info.TraitInfoOrDefault<TransformsInfo>();
						var offset = transforms?.Offset ?? CVec.Zero;
						var deployCell = FindSlaveMinerDeployCell(smin, yarefnInfo, bi, offset, deployedSlaveMiners);
						if (!deployCell.HasValue)
							continue;

						if (deployCell.Value == smin.Location && world.CanPlaceBuilding(smin.Location + offset, yarefnInfo, bi, smin))
						{
							bot.QueueOrder(new Order("DeployTransform", smin, false));
						}
						else
						{
							bot.QueueOrder(new Order("Move", smin, Target.FromCell(world, deployCell.Value), false));
							bot.QueueOrder(new Order("DeployTransform", smin, true));
						}
					}
				}
			}

			var vq = GetQueue("Vehicle");
			if (vq == null || vq.AllQueued().Any())
				return;

			var buildableVehicles = vq.BuildableItems().ToList();
			if (buildableVehicles.Count == 0)
				return;

			// Cap combined deployed (yarefn) + mobile (smin) so Yuri never overbuilds Slave Miners and starves tank production.
			var sminBuildable = buildableVehicles.FirstOrDefault(a => string.Equals(a.Name, "smin", StringComparison.OrdinalIgnoreCase));
			if (sminBuildable != null)
			{
				var targetSlaveMiners = context.Difficulty.IsUltimate()
					? Math.Max(5, context.Difficulty.Select(rules.AISlaveMinerNumber, 4))
					: context.Difficulty.Select(rules.AISlaveMinerNumber, 2);
				var currentSlaveMiners = mobileSlaveMiners.Count + deployedSlaveMiners.Count;
				if (currentSlaveMiners < targetSlaveMiners && CanAffordOrReserve(sminBuildable, rules) && vq.CanQueue(sminBuildable, out _, out _))
				{
					bot.QueueOrder(Order.StartProduction(vq.Actor, sminBuildable.Name, 1));
					return;
				}
			}

			var refineries = FindOwnedActors(a => IsRefinery(a.Info, rules) && !string.Equals(a.Info.Name, "yarefn", StringComparison.OrdinalIgnoreCase)).Count();
			if (refineries > 0)
			{
				var harvPerRef = Math.Max(1, context.Difficulty.Select(rules.HarvestersPerRefinery, 2));
				var harvCap = context.Difficulty.IsUltimate() ? 6 : (context.Difficulty == RA2AiDifficulty.Brutal ? 5 : 4);
				var targetHarvs = Math.Min(refineries * harvPerRef, harvCap);
				var currentHarvs = FindOwnedActors(a => IsStandardHarvester(a.Info, rules)).Count();
				if (currentHarvs < targetHarvs)
				{
					var harvBuildable = buildableVehicles.FirstOrDefault(a => IsStandardHarvester(a, rules));
					if (harvBuildable != null && CanAffordOrReserve(harvBuildable, rules) && vq.CanQueue(harvBuildable, out _, out _))
						bot.QueueOrder(Order.StartProduction(vq.Actor, harvBuildable.Name, 1));
				}
			}
		}

		void RelocateDepletedSlaveMiners(IBot bot)
		{
			if (resourceLayer == null)
				return;

			var deployed = FindOwnedActors(a => string.Equals(a.Info.Name, "yarefn", StringComparison.OrdinalIgnoreCase)).ToList();
			foreach (var miner in deployed)
			{
				if (!miner.IsIdle || !miner.Info.HasTraitInfo<TransformsInfo>())
					continue;

				var hasLocalOre = HasOreWithin(miner.Location, LocalSlaveOreRadius);
				if (hasLocalOre)
					continue;

				if (HasOreWithin(miner.Location, MaxSlaveOreScanRadius))
					bot.QueueOrder(new Order("DeployTransform", miner, false));
			}
		}

		bool HasOreWithin(CPos origin, int radius)
		{
			if (resourceLayer == null)
				return false;

			foreach (var cell in world.Map.FindTilesInAnnulus(origin, 1, radius))
			{
				if (resourceLayer.GetResource(cell).Type != null)
					return true;
			}

			return false;
		}

		CPos? FindSlaveMinerDeployCell(Actor smin, ActorInfo yarefnInfo, BuildingInfo bi, CVec offset, List<Actor> existingDeployed)
		{
			if (resourceLayer == null)
				return world.CanPlaceBuilding(smin.Location + offset, yarefnInfo, bi, smin) ? smin.Location : null;

			CPos? bestOre = null;
			var bestOreDist = int.MaxValue;
			var origin = hasBaseCenter ? baseCenter : smin.Location;

			foreach (var cell in world.Map.FindTilesInAnnulus(origin, 2, MaxSlaveOreScanRadius))
			{
				if (resourceLayer.GetResource(cell).Type == null)
					continue;

				// Spread multiple Slave Miners across distinct patches when possible.
				var crowdPenalty = 0;
				foreach (var other in existingDeployed)
				{
					var d2 = (other.Location - cell).LengthSquared;
					if (d2 < 36)
						crowdPenalty += 400;
				}

				var score = (cell - origin).LengthSquared + crowdPenalty;
				if (score < bestOreDist)
				{
					bestOreDist = score;
					bestOre = cell;
				}
			}

			if (!bestOre.HasValue)
				return world.CanPlaceBuilding(smin.Location + offset, yarefnInfo, bi, smin) ? smin.Location : null;

			// If already close to the chosen ore and can deploy in place, deploy immediately.
			if ((smin.Location - bestOre.Value).LengthSquared <= 25
				&& world.CanPlaceBuilding(smin.Location + offset, yarefnInfo, bi, smin))
				return smin.Location;

			foreach (var cell in world.Map.FindTilesInAnnulus(bestOre.Value, 1, 8))
			{
				if (world.CanPlaceBuilding(cell + offset, yarefnInfo, bi, smin))
					return cell;
			}

			return null;
		}

		void TickBuildingQueue(IBot bot, RA2AiRulesConfig rules)
		{
			var queue = GetQueue("Building");
			if (queue == null || !queue.Enabled)
				return;

			var current = queue.CurrentItem();
			if (current != null)
			{
				if (current.Done)
					TryPlaceCompletedBuilding(bot, queue, current, rules);
				return;
			}

			var buildables = queue.BuildableItems()
				.Where(a => !IsOnPlacementCooldown(a.Name))
				.ToList();
			if (buildables.Count == 0)
				return;

			var ownedBuildingInfos = FindOwnedActors(a => a.Info.HasTraitInfo<BuildingInfo>() || string.Equals(a.Info.Name, "smin", StringComparison.OrdinalIgnoreCase))
				.Select(a => a.Info).ToList();
			var excessPower = GetExcessPower();
			if (context.TacticsManager?.IsForceShieldBlackout == true)
				excessPower = Math.Max(excessPower, ownedBuildingInfos.Sum(GetNetPower));

			var next = ChooseNextPrimaryBuilding(
				rules,
				buildables,
				ownedBuildingInfos,
				excessPower,
				GetTotalMoney(),
				context.Difficulty,
				naval => CanPlaceNavalYard(naval, rules),
				plug => FindPluggableHost(plug).HasValue);
			if (next != null && queue.CanQueue(next, out _, out _))
				bot.QueueOrder(Order.StartProduction(queue.Actor, next.Name, 1));
		}

		void TickSupportQueue(IBot bot, RA2AiRulesConfig rules)
		{
			var queue = GetQueue("Support");
			if (queue == null || !queue.Enabled)
				return;

			var current = queue.CurrentItem();
			if (current != null)
			{
				if (current.Done)
					TryPlaceCompletedBuilding(bot, queue, current, rules);
				return;
			}

			var ownedBuildingInfos = FindOwnedActors(a => a.Info.HasTraitInfo<BuildingInfo>() || string.Equals(a.Info.Name, "smin", StringComparison.OrdinalIgnoreCase))
				.Select(a => a.Info).ToList();

			// Do not spend money on defenses before the basic economy (refinery + barracks) is online.
			// Before War Factory is built, build at most 1 basic defense so cash isn't drained away from tech/factory.
			var hasRefinery = ownedBuildingInfos.Any(b => IsRefinery(b, rules));
			var hasBarracks = ownedBuildingInfos.Any(b => IsBarracks(b, rules));
			if (!hasRefinery || !hasBarracks)
				return;

			var hasWarFactory = ownedBuildingInfos.Any(b => IsWarFactory(b, rules));
			if (!hasWarFactory && ownedBuildingInfos.Count(b => IsBaseDefense(b, rules)) >= 1)
				return;

			var buildables = queue.BuildableItems()
				.Where(a => !IsOnPlacementCooldown(a.Name))
				.ToList();
			if (buildables.Count == 0)
				return;

			var next = ChooseNextSupportBuilding(
				rules,
				buildables,
				ownedBuildingInfos,
				GetExcessPower(),
				GetTotalMoney(),
				context.SideIndex,
				context.Difficulty,
				plug => FindPluggableHost(plug).HasValue);
			if (next != null && queue.CanQueue(next, out _, out _))
				bot.QueueOrder(Order.StartProduction(queue.Actor, next.Name, 1));
		}

		/// <summary>
		/// Deterministic RA2/YR primary Building queue priority cascade (tested directly by unit tests).
		/// </summary>
		public static ActorInfo ChooseNextPrimaryBuilding(
			RA2AiRulesConfig rules,
			IReadOnlyList<ActorInfo> buildables,
			IReadOnlyList<ActorInfo> ownedBuildings,
			int excessPower,
			int totalMoney,
			RA2AiDifficulty difficulty,
			Func<ActorInfo, bool> canPlaceNavalYard = null,
			Func<ActorInfo, bool> canPlacePlug = null)
		{
			if (buildables == null || buildables.Count == 0)
				return null;

			int CountMatching(Func<ActorInfo, bool> pred) => ownedBuildings.Count(pred);
			int CountByName(string name) => ownedBuildings.Count(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));

			var powerPlants = buildables.Where(a => IsPowerPlant(a, rules)).ToList();
			ActorInfo BestPowerPlant()
			{
				if (powerPlants.Count == 0)
					return null;

				// Prefer high-output reactor (e.g. nanrct) if we already have standard power and can afford it, else standard plant.
				var ordered = powerPlants.OrderByDescending(GetNetPower).ToList();
				var best = ordered[0];
				if (ordered.Count > 1 && totalMoney < GetActorCost(best) && totalMoney >= GetActorCost(ordered[^1]))
					return ordered[^1];
				return best;
			}

			ActorInfo EnsurePowerFor(ActorInfo candidate)
			{
				if (candidate == null)
					return null;

				var net = GetNetPower(candidate);
				if (net < 0 && excessPower + net < rules.PowerSurplus)
				{
					var plant = BestPowerPlant();
					if (plant != null)
						return plant;
				}

				return candidate;
			}

			var powerCount = CountMatching(a => IsPowerPlant(a, rules));
			var refineryCount = CountMatching(a => IsRefinery(a, rules));
			var barracksCount = CountMatching(a => IsBarracks(a, rules));
			var warFactoryCount = CountMatching(a => IsWarFactory(a, rules));
			var radarCount = CountMatching(a => IsRadarOrAirfield(a, rules));
			var techCount = CountMatching(a => IsTechCenter(a, rules));
			var navalCount = CountMatching(a => IsNavalYard(a, rules));

			if (powerCount == 0 || excessPower < rules.PowerSurplus)
			{
				var plant = BestPowerPlant();
				if (plant != null)
					return plant;
			}

			if (refineryCount == 0)
			{
				var refInfo = buildables.FirstOrDefault(a => IsRefinery(a, rules));
				if (refInfo != null)
					return EnsurePowerFor(refInfo);
			}

			if (barracksCount == 0)
			{
				var barInfo = buildables.FirstOrDefault(a => IsBarracks(a, rules));
				if (barInfo != null)
					return EnsurePowerFor(barInfo);
			}

			if (warFactoryCount == 0)
			{
				var wfInfo = buildables.FirstOrDefault(a => IsWarFactory(a, rules));
				if (wfInfo != null)
					return EnsurePowerFor(wfInfo);
			}

			var desiredRefineries = difficulty.IsUltimate()
				? Math.Max(4, rules.RefineryLimit)
				: Math.Clamp(1 + difficulty.Select(rules.AIExtraRefineries, 1), 1, Math.Max(1, rules.RefineryLimit));
			if (refineryCount < Math.Min(2, desiredRefineries))
			{
				var refInfo = buildables.FirstOrDefault(a => IsRefinery(a, rules));
				if (refInfo != null)
					return EnsurePowerFor(refInfo);
			}

			if (radarCount == 0)
			{
				var radInfo = buildables.FirstOrDefault(a => IsRadarOrAirfield(a, rules));
				if (radInfo != null)
					return EnsurePowerFor(radInfo);
			}

			// Build unowned subfaction/mod Tier 2 tech structures (e.g. Mental Omega Allied GASCEA/GAMERC/GASCPF,
			// Foehn FANANO/FACYBR/FACLDP) so Tier 3 tech centers & plugs unlock!
			if (difficulty != RA2AiDifficulty.Easy || totalMoney >= 2000)
			{
				var unbuiltTechOrRadar = buildables.FirstOrDefault(a =>
					!a.HasTraitInfo<PlugInfo>()
					&& !IsSuperweaponStructure(a)
					&& !IsPowerPlant(a, rules)
					&& !IsRefinery(a, rules)
					&& !IsBarracks(a, rules)
					&& !IsWarFactory(a, rules)
					&& !IsNavalYard(a, rules)
					&& !IsBaseDefense(a, rules)
					&& !IsExtraTechBuilding(a, rules)
					&& (IsRadarOrAirfield(a, rules) || IsTechCenter(a, rules) || a.HasTraitInfo<AresSuperweaponPowerInfo>())
					&& CountByName(a.Name) == 0);
				if (unbuiltTechOrRadar != null)
					return EnsurePowerFor(unbuiltTechOrRadar);
			}

			// Build Ares/Mental Omega tech Plug upgrades (e.g. Epsilon YAGVLT/YAPVLT/YACVLT, Foehn FACYBR_B/FACLDP_B/FANANO_B)
			// onto ready Pluggable hosts so Tier 3 units and superweapons unlock!
			if (canPlacePlug != null && (difficulty != RA2AiDifficulty.Easy || totalMoney >= 2500))
			{
				var plugCandidate = buildables.FirstOrDefault(a => a.HasTraitInfo<PlugInfo>() && canPlacePlug(a));
				if (plugCandidate != null)
					return EnsurePowerFor(plugCandidate);
			}

			if (techCount == 0 && (difficulty != RA2AiDifficulty.Easy || totalMoney >= 2500))
			{
				var techInfo = buildables.FirstOrDefault(a => IsTechCenter(a, rules) && !a.HasTraitInfo<PlugInfo>());
				if (techInfo != null)
					return EnsurePowerFor(techInfo);
			}

			// Build Building-queue Superweapons (e.g. Foehn FAELEV Great Tempest, FABLST Blasticade) once Tier 3 is online
			if (difficulty != RA2AiDifficulty.Easy || totalMoney >= 5000)
			{
				var primarySw = buildables.FirstOrDefault(a => IsSuperweaponStructure(a) && CountByName(a.Name) == 0);
				if (primarySw != null)
					return EnsurePowerFor(primarySw);
			}

			// Ultimate AI builds a 2nd War Factory immediately after Tech Center when rich, before extra tech/3rd-4th refineries.
			if (difficulty.IsUltimate() && warFactoryCount < 2 && totalMoney >= 3000)
			{
				var wfInfo = buildables.FirstOrDefault(a => IsWarFactory(a, rules));
				if (wfInfo != null)
					return EnsurePowerFor(wfInfo);
			}

			if (refineryCount < desiredRefineries)
			{
				var refInfo = buildables.FirstOrDefault(a => IsRefinery(a, rules));
				if (refInfo != null)
					return EnsurePowerFor(refInfo);
			}

			// Naval Yard on water maps (only if water placement is actually available).
			if (navalCount == 0)
			{
				var navalInfo = buildables.FirstOrDefault(a => IsNavalYard(a, rules));
				if (navalInfo != null && (canPlaceNavalYard == null || canPlaceNavalYard(navalInfo)))
					return EnsurePowerFor(navalInfo);
			}

			if (difficulty != RA2AiDifficulty.Easy || totalMoney >= 3000)
			{
				foreach (var extra in buildables)
				{
					if (!IsExtraTechBuilding(extra, rules))
						continue;
					if (CountByName(extra.Name) >= 1)
						continue;
					return EnsurePowerFor(extra);
				}
			}

			var allowDuplicateProd = difficulty != RA2AiDifficulty.Easy && totalMoney >= rules.AIAlternateProductionCreditCutoff;
			if (allowDuplicateProd)
			{
				var warLimit = difficulty.IsUltimate()
					? (totalMoney >= 6000 ? 4 : 3)
					: Math.Max(1, rules.WarLimit);
				if (warFactoryCount < warLimit)
				{
					var wfInfo = buildables.FirstOrDefault(a => IsWarFactory(a, rules));
					if (wfInfo != null)
						return EnsurePowerFor(wfInfo);
				}

				var barracksLimit = difficulty.IsUltimate()
					? (totalMoney >= 8000 ? 3 : 2)
					: Math.Max(1, rules.BarracksLimit);
				if (barracksCount < barracksLimit)
				{
					var barInfo = buildables.FirstOrDefault(a => IsBarracks(a, rules));
					if (barInfo != null)
						return EnsurePowerFor(barInfo);
				}

				var helipadCount = CountMatching(a => IsHelipad(a, rules));
				var helipadLimit = difficulty.IsUltimate() ? Math.Max(2, rules.HelipadLimit) : Math.Max(1, rules.HelipadLimit);
				if (helipadCount > 0 && helipadCount < helipadLimit)
				{
					var heliInfo = buildables.FirstOrDefault(a => IsHelipad(a, rules));
					if (heliInfo != null)
						return EnsurePowerFor(heliInfo);
				}
			}

			return null;
		}

		/// <summary>
		/// Deterministic RA2/YR Support/Defense queue priority cascade (tested directly by unit tests).
		/// </summary>
		public static ActorInfo ChooseNextSupportBuilding(
			RA2AiRulesConfig rules,
			IReadOnlyList<ActorInfo> buildables,
			IReadOnlyList<ActorInfo> ownedBuildings,
			int excessPower,
			int totalMoney,
			int sideIndex,
			RA2AiDifficulty difficulty,
			Func<ActorInfo, bool> canPlacePlug = null)
		{
			if (buildables == null || buildables.Count == 0)
				return null;

			int CountByName(string name) => ownedBuildings.Count(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
			bool HasPowerFor(ActorInfo a)
			{
				var net = GetNetPower(a);
				return net >= 0 || excessPower + net >= rules.PowerSurplus;
			}

			if (difficulty != RA2AiDifficulty.Easy || totalMoney >= 5000)
			{
				foreach (var sw in buildables)
				{
					if (!IsSuperweaponStructure(sw) || sw.HasTraitInfo<PlugInfo>())
						continue;
					if (CountByName(sw.Name) >= 1)
						continue;
					if (HasPowerFor(sw))
						return sw;
				}
			}

			// Build Support-queue Plug upgrades (e.g. GAAIRC_D, FABARR_B, GAPOWRUP) when a matching Pluggable host is ready
			if (canPlacePlug != null && (difficulty != RA2AiDifficulty.Easy || totalMoney >= 2500))
			{
				var plugCandidate = buildables.FirstOrDefault(a => a.HasTraitInfo<PlugInfo>() && canPlacePlug(a) && HasPowerFor(a));
				if (plugCandidate != null)
					return plugCandidate;
			}

			if (difficulty != RA2AiDifficulty.Easy)
			{
				foreach (var util in buildables)
				{
					if (!KnownSupportUtilityTypes.Contains(util.Name))
						continue;
					if (CountByName(util.Name) >= 1)
						continue;
					if (HasPowerFor(util))
						return util;
				}
			}

			var maxDefenses = rules.GetBaseDefenseCount(sideIndex, difficulty);
			var scaledCap = Math.Min(maxDefenses, Math.Max(2, (int)Math.Ceiling(ownedBuildings.Count * Math.Max(0.25, rules.DefenseRatio))));
			var currentDefenses = ownedBuildings.Count(a => IsBaseDefense(a, rules));
			if (currentDefenses >= scaledCap)
				return null;

			var candidateDefenses = buildables
				.Where(a => !SkippedWallAndBunkerTypes.Contains(a.Name) && IsBaseDefense(a, rules) && HasPowerFor(a))
				.ToList();
			if (candidateDefenses.Count == 0)
				return null;

			// Respect AA limit (AALimit) and balance anti-air vs anti-ground defenses.
			var currentAA = ownedBuildings.Count(a => IsAntiAirDefense(a, rules));
			var aaCandidates = candidateDefenses.Where(a => IsAntiAirDefense(a, rules)).ToList();
			if (aaCandidates.Count > 0 && currentAA < rules.AALimit && currentDefenses >= 2 && currentAA * 3 < currentDefenses)
				return aaCandidates[currentAA % aaCandidates.Count];

			// Prefer higher-tier defenses (Prism Tower / Tesla Coil / Grand Cannon / Psychic Tower) once unlocked, alternating with basic turrets.
			var heavyCandidates = candidateDefenses.Where(a => IsHeavyDefense(a, rules)).ToList();
			var basicCandidates = candidateDefenses.Where(a => !IsAntiAirDefense(a, rules) && !IsHeavyDefense(a, rules)).ToList();

			if (heavyCandidates.Count > 0 && (basicCandidates.Count == 0 || (currentDefenses & 1) == 1))
			{
				var heavyCount = ownedBuildings.Count(a => IsHeavyDefense(a, rules));
				if (heavyCount < rules.TeslaLimit)
					return heavyCandidates[heavyCount % heavyCandidates.Count];
			}

			if (basicCandidates.Count > 0)
				return basicCandidates[currentDefenses % basicCandidates.Count];

			return candidateDefenses[currentDefenses % candidateDefenses.Count];
		}

		void TryPlaceCompletedBuilding(IBot bot, ProductionQueue queue, ProductionItem item, RA2AiRulesConfig rules)
		{
			if (!world.Map.Rules.Actors.TryGetValue(item.Item, out var actorInfo))
				return;

			// Ares PowersUpBuilding / Plug upgrades must be placed via PlacePlug onto an accepting owned Pluggable host
			if (actorInfo.HasTraitInfo<PlugInfo>())
			{
				var plugCell = FindPluggableHost(actorInfo);
				if (!plugCell.HasValue)
				{
					placementCooldownUntilTick[item.Item] = world.WorldTick + Math.Max(200, rules.AIRestrictReplaceTime);
					bot.QueueOrder(Order.CancelProduction(queue.Actor, item.Item, 1));
					return;
				}

				placementFailures[item.Item] = 0;
				bot.QueueOrder(new Order("PlacePlug", player.PlayerActor, Target.FromCell(world, plugCell.Value), false)
				{
					TargetString = item.Item,
					ExtraData = queue.Actor.ActorID,
					SuppressVisualFeedback = true
				});
				return;
			}

			var role = ClassifyPlacementRole(actorInfo, rules);
			var (location, variant) = ChooseBuildLocation(actorInfo, role, rules);

			if (!location.HasValue)
			{
				placementFailures.TryGetValue(item.Item, out var fails);
				fails++;
				placementFailures[item.Item] = fails;

				if (fails >= Math.Max(1, rules.MaximumBuildingPlacementFailures))
				{
					placementFailures[item.Item] = 0;
					placementCooldownUntilTick[item.Item] = world.WorldTick + Math.Max(200, rules.AIRestrictReplaceTime);
					bot.QueueOrder(Order.CancelProduction(queue.Actor, item.Item, 1));
				}

				return;
			}

			placementFailures[item.Item] = 0;
			bot.QueueOrder(new Order("PlaceBuilding", player.PlayerActor, Target.FromCell(world, location.Value), false)
			{
				TargetString = item.Item,
				ExtraLocation = new CPos(variant, 0),
				ExtraData = queue.Actor.ActorID,
				SuppressVisualFeedback = true
			});
		}

		RA2BuildPlacementRole ClassifyPlacementRole(ActorInfo actorInfo, RA2AiRulesConfig rules)
		{
			if (IsNavalYard(actorInfo, rules))
				return RA2BuildPlacementRole.NavalYard;
			if (IsRefinery(actorInfo, rules))
				return RA2BuildPlacementRole.Refinery;
			if (IsBaseDefense(actorInfo, rules))
				return RA2BuildPlacementRole.Defense;
			return RA2BuildPlacementRole.General;
		}

		(CPos? Location, int Variant) ChooseBuildLocation(ActorInfo actorInfo, RA2BuildPlacementRole role, RA2AiRulesConfig rules)
		{
			var bi = actorInfo.TraitInfoOrDefault<BuildingInfo>();
			if (bi == null || !hasBaseCenter)
				return (null, 0);

			var searchRadius = role == RA2BuildPlacementRole.NavalYard
				? Math.Max(MaxBaseSearchRadius, rules.AINavalYardAdjacency)
				: MaxBaseSearchRadius;

			// Collect owned production exit cells so we never block factory/barracks exits.
			var blockedExitCells = CollectProductionExitCells();
			var existingBuildings = FindOwnedActors(a => a.Info.HasTraitInfo<BuildingInfo>()).ToList();

			CPos? targetCell = role switch
			{
				RA2BuildPlacementRole.Refinery => FindNearestResourceCell(baseCenter, MaxResourceScanRadius),
				RA2BuildPlacementRole.Defense => FindClosestEnemyOrMapCenter(baseCenter),
				_ => null
			};

			CPos? bestCell = null;
			var bestScore = long.MaxValue;

			foreach (var cell in world.Map.FindTilesInAnnulus(baseCenter, 1, searchRadius))
			{
				if (!world.CanPlaceBuilding(cell, actorInfo, bi, null))
					continue;

				if (!bi.IsCloseEnoughToBase(world, player, actorInfo, cell))
					continue;

				var score = ScorePlacementCell(cell, actorInfo, bi, role, targetCell, existingBuildings, blockedExitCells, rules.AIBaseSpacing);
				if (score < bestScore)
				{
					bestScore = score;
					bestCell = cell;
				}
			}

			return (bestCell, 0);
		}

		long ScorePlacementCell(
			CPos cell,
			ActorInfo actorInfo,
			BuildingInfo bi,
			RA2BuildPlacementRole role,
			CPos? targetCell,
			List<Actor> existingBuildings,
			HashSet<CPos> blockedExitCells,
			int desiredSpacing)
		{
			long score = 0;

			// Strongly avoid blocking any factory/barracks exit cell.
			foreach (var footprintCell in bi.Tiles(cell))
			{
				if (blockedExitCells.Contains(footprintCell))
					score += 50000;
			}

			switch (role)
			{
				case RA2BuildPlacementRole.Refinery:
					if (targetCell.HasValue)
						score += (long)(cell - targetCell.Value).LengthSquared * 20;
					else
						score += (cell - baseCenter).LengthSquared;
					break;

				case RA2BuildPlacementRole.Defense:
					if (targetCell.HasValue)
						score += (long)(cell - targetCell.Value).LengthSquared * 12;

					// Prefer outer perimeter (at least 4 cells from base center) instead of behind power plants.
					var distCenterSq = (cell - baseCenter).LengthSquared;
					if (distCenterSq < 16)
						score += 400;
					break;

				case RA2BuildPlacementRole.NavalYard:
					score += (cell - baseCenter).LengthSquared;
					break;

				default:
					score += (long)(cell - baseCenter).LengthSquared * 4;

					// Respect AIBaseSpacing (1-cell gap preference between buildings when room is available).
					if (desiredSpacing > 0)
					{
						var minBuildingDistSq = int.MaxValue;
						foreach (var b in existingBuildings)
						{
							var d2 = (b.Location - cell).LengthSquared;
							if (d2 < minBuildingDistSq)
								minBuildingDistSq = d2;
						}

						var minPreferred = (desiredSpacing + 2) * (desiredSpacing + 2);
						if (minBuildingDistSq < minPreferred)
							score += 120;
					}

					break;
			}

			return score;
		}

		HashSet<CPos> CollectProductionExitCells()
		{
			var set = new HashSet<CPos>();
			foreach (var a in FindOwnedActors(x => x.Info.HasTraitInfo<ProductionInfo>()))
			{
				foreach (var exit in a.Info.TraitInfos<ExitInfo>())
				{
					var exitCell = a.Location + exit.ExitCell;
					set.Add(exitCell);
					set.Add(exitCell + new CVec(1, 0));
					set.Add(exitCell + new CVec(0, 1));
					set.Add(exitCell + new CVec(1, 1));
				}
			}

			return set;
		}

		CPos? FindNearestResourceCell(CPos origin, int radius)
		{
			if (resourceLayer == null)
				return null;

			foreach (var cell in world.Map.FindTilesInAnnulus(origin, 1, radius))
			{
				if (resourceLayer.GetResource(cell).Type != null)
					return cell;
			}

			return null;
		}

		CPos FindClosestEnemyOrMapCenter(CPos origin)
		{
			var originPos = world.Map.CenterOfCell(origin);
			Actor closest = null;
			var bestDistSq = long.MaxValue;

			foreach (var a in world.ActorsHavingTrait<Building>())
			{
				if (a.IsDead || a.Disposed || player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy)
					continue;

				var d2 = (a.CenterPosition - originPos).HorizontalLengthSquared;
				if (d2 < bestDistSq)
				{
					bestDistSq = d2;
					closest = a;
				}
			}

			if (closest != null)
				return closest.Location;

			var bounds = world.Map.Bounds;
			return new MPos(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2).ToCPos(world.Map);
		}

		bool CanPlaceNavalYard(ActorInfo navalInfo, RA2AiRulesConfig rules)
		{
			if (!hasBaseCenter)
				return false;

			var bi = navalInfo.TraitInfoOrDefault<BuildingInfo>();
			if (bi == null)
				return false;

			var radius = Math.Max(MaxBaseSearchRadius, rules.AINavalYardAdjacency);
			foreach (var cell in world.Map.FindTilesInAnnulus(baseCenter, 2, radius))
			{
				if (world.CanPlaceBuilding(cell, navalInfo, bi, null) && bi.IsCloseEnoughToBase(world, player, navalInfo, cell))
					return true;
			}

			return false;
		}

		void ScanDamagedBuildings(IBot bot, RA2AiRulesConfig rules)
		{
			if (rules.MaxIQLevels < rules.IQRepairSell)
				return;

			if (playerResources != null && playerResources.Cash + playerResources.Resources < rules.CreditReserve)
				return;

			foreach (var a in FindOwnedActors(x => x.Info.HasTraitInfo<BuildingInfo>()))
			{
				var rb = a.TraitOrDefault<RepairableBuilding>();
				if (rb == null || rb.RepairActive)
					continue;

				var health = a.TraitOrDefault<IHealth>();
				if (health != null && health.DamageState > DamageState.Undamaged)
					bot.QueueOrder(new Order("RepairBuilding", player.PlayerActor, Target.FromActor(a), false));
			}
		}

		void UpdateRallyPoints(IBot bot)
		{
			if (!hasBaseCenter)
				return;

			var enemyDir = FindClosestEnemyOrMapCenter(baseCenter);
			foreach (var a in FindOwnedActors(x => x.Info.HasTraitInfo<RallyPointInfo>()))
			{
				if (!configuredRallyProducers.Add(a.ActorID))
					continue;

				var rally = FindRallyCellNear(a.Location, enemyDir);
				if (rally.HasValue)
					bot.QueueOrder(new Order("SetRallyPoint", a, Target.FromCell(world, rally.Value), false)
					{
						SuppressVisualFeedback = true
					});
			}
		}

		CPos? FindRallyCellNear(CPos producerCell, CPos towardCell)
		{
			CPos? best = null;
			var bestDist = int.MaxValue;
			foreach (var cell in world.Map.FindTilesInAnnulus(producerCell, 3, 7))
			{
				if (!world.Map.ContainsPlayableCell(cell))
					continue;

				var terrain = world.Map.GetTerrainInfo(cell).Type;
				if (terrain is "Water" or "Cliff" or "Rock" or "Impassable")
					continue;

				var d = (cell - towardCell).LengthSquared;
				if (d < bestDist)
				{
					bestDist = d;
					best = cell;
				}
			}

			return best;
		}

		bool IsOnPlacementCooldown(string actorName) =>
			placementCooldownUntilTick.TryGetValue(actorName, out var until) && world.WorldTick < until;

		bool CanAffordOrReserve(ActorInfo actorInfo, RA2AiRulesConfig rules)
		{
			var total = GetTotalMoney();
			return total >= Math.Max(rules.CreditReserve, GetActorCost(actorInfo) / 2);
		}

		int GetExcessPower() => powerManager?.ExcessPower ?? 1000;
		int GetTotalMoney() => playerResources != null ? playerResources.Cash + playerResources.Resources : 0;

		ProductionQueue GetQueue(string queueType) =>
			AIUtils.FindQueues(player, queueType).FirstOrDefault(q => q.Enabled);

		IEnumerable<Actor> FindOwnedActors(Func<Actor, bool> predicate) =>
			world.Actors.Where(a => a.Owner == player && !a.IsDead && !a.Disposed && predicate(a));

		static int GetNetPower(ActorInfo a) =>
			a.TraitInfos<PowerInfo>().Where(p => p.EnabledByDefault).Sum(p => p.Amount);

		static int GetActorCost(ActorInfo a) =>
			a.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;

		public static bool IsConstructionYard(ActorInfo a, RA2AiRulesConfig rules) =>
			rules.BuildConst.Contains(a.Name, StringComparer.OrdinalIgnoreCase);

		public static bool IsMcv(ActorInfo a, RA2AiRulesConfig rules)
		{
			var t = a.TraitInfoOrDefault<TransformsInfo>();
			return t != null && rules.BuildConst.Contains(t.IntoActor, StringComparer.OrdinalIgnoreCase);
		}

		public static bool IsPowerPlant(ActorInfo a, RA2AiRulesConfig rules) =>
			rules.BuildPower.Contains(a.Name, StringComparer.OrdinalIgnoreCase)
			|| (a.HasTraitInfo<BuildingInfo>() && GetNetPower(a) > 0 && !IsConstructionYard(a, rules) && !IsRefinery(a, rules));

		public static bool IsRefinery(ActorInfo a, RA2AiRulesConfig rules) =>
			rules.BuildRefinery.Contains(a.Name, StringComparer.OrdinalIgnoreCase)
			|| a.HasTraitInfo<RefineryInfo>()
			|| string.Equals(a.Name, "yarefn", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(a.Name, "smin", StringComparison.OrdinalIgnoreCase);

		public static bool IsBarracks(ActorInfo a, RA2AiRulesConfig rules) =>
			rules.BuildBarracks.Contains(a.Name, StringComparer.OrdinalIgnoreCase);

		public static bool IsWarFactory(ActorInfo a, RA2AiRulesConfig rules) =>
			rules.BuildWeapons.Contains(a.Name, StringComparer.OrdinalIgnoreCase);

		public static bool IsRadarOrAirfield(ActorInfo a, RA2AiRulesConfig rules) =>
			rules.BuildRadar.Contains(a.Name, StringComparer.OrdinalIgnoreCase)
			|| rules.BuildHelipad.Contains(a.Name, StringComparer.OrdinalIgnoreCase)
			|| string.Equals(a.Name, "yapsis", StringComparison.OrdinalIgnoreCase);

		public static bool IsHelipad(ActorInfo a, RA2AiRulesConfig rules) =>
			rules.BuildHelipad.Contains(a.Name, StringComparer.OrdinalIgnoreCase);

		public static bool IsTechCenter(ActorInfo a, RA2AiRulesConfig rules) =>
			rules.BuildTech.Contains(a.Name, StringComparer.OrdinalIgnoreCase);

		public static bool IsNavalYard(ActorInfo a, RA2AiRulesConfig rules) =>
			rules.BuildNavalYard.Contains(a.Name, StringComparer.OrdinalIgnoreCase);

		public static bool IsExtraTechBuilding(ActorInfo a, RA2AiRulesConfig rules) =>
			KnownExtraTechTypes.Contains(a.Name)
			|| rules.RepairBay.Contains(a.Name, StringComparer.OrdinalIgnoreCase);

		CPos? FindPluggableHost(ActorInfo plugActorInfo)
		{
			var plugInfo = plugActorInfo?.TraitInfoOrDefault<PlugInfo>();
			if (plugInfo == null)
				return null;

			foreach (var host in FindOwnedActors(a => a.IsInWorld && a.Info.HasTraitInfo<PluggableInfo>()))
			{
				var pluggable = host.TraitsImplementing<Pluggable>()
					.FirstOrDefault(p => p.AcceptsPlug(plugInfo.Type));
				if (pluggable != null)
					return host.Location + pluggable.Info.Offset;
			}

			return null;
		}

		public static bool IsSuperweaponStructure(ActorInfo a)
		{
			if (KnownSuperweaponTypes.Contains(a.Name))
				return true;

			if (a.HasTraitInfo<PlugInfo>() || a.HasTraitInfo<ProductionInfo>() || a.HasTraitInfo<RefineryInfo>())
				return false;

			var sw = a.TraitInfoOrDefault<AresSuperweaponPowerInfo>();
			if (sw == null)
				return false;

			var buildable = a.TraitInfoOrDefault<BuildableInfo>();
			if (buildable != null && buildable.BuildLimit == 1 && (GetActorCost(a) >= 2500 || sw.SWType is AresSuperweaponType.Nuke or AresSuperweaponType.LightningStorm or AresSuperweaponType.ChronoSphere or AresSuperweaponType.PsychicDominator or AresSuperweaponType.Protect))
				return true;

			return false;
		}

		public static bool IsAntiAirDefense(ActorInfo a, RA2AiRulesConfig rules) =>
			rules.BuildAA.Contains(a.Name, StringComparer.OrdinalIgnoreCase);

		public static bool IsHeavyDefense(ActorInfo a, RA2AiRulesConfig rules) =>
			rules.BuildDefense.Contains(a.Name, StringComparer.OrdinalIgnoreCase)
			|| rules.BuildPDefense.Contains(a.Name, StringComparer.OrdinalIgnoreCase)
			|| string.Equals(a.Name, "gtgcan", StringComparison.OrdinalIgnoreCase)
			|| string.Equals(a.Name, "yapsyt", StringComparison.OrdinalIgnoreCase);

		public static bool IsBaseDefense(ActorInfo a, RA2AiRulesConfig rules)
		{
			if (SkippedWallAndBunkerTypes.Contains(a.Name) || IsSuperweaponStructure(a))
				return false;

			return rules.AlliedBaseDefenses.Contains(a.Name, StringComparer.OrdinalIgnoreCase)
				|| rules.SovietBaseDefenses.Contains(a.Name, StringComparer.OrdinalIgnoreCase)
				|| rules.ThirdBaseDefenses.Contains(a.Name, StringComparer.OrdinalIgnoreCase)
				|| rules.BuildDefense.Contains(a.Name, StringComparer.OrdinalIgnoreCase)
				|| rules.BuildPDefense.Contains(a.Name, StringComparer.OrdinalIgnoreCase)
				|| rules.BuildAA.Contains(a.Name, StringComparer.OrdinalIgnoreCase)
				|| rules.BuildDummy.Contains(a.Name, StringComparer.OrdinalIgnoreCase)
				|| string.Equals(a.Name, "gtgcan", StringComparison.OrdinalIgnoreCase)
				|| (a.HasTraitInfo<BuildingInfo>() && a.HasTraitInfo<AttackBaseInfo>() && !IsConstructionYard(a, rules) && !IsRefinery(a, rules));
		}

		public static bool IsStandardHarvester(ActorInfo a, RA2AiRulesConfig rules) =>
			!string.Equals(a.Name, "smin", StringComparison.OrdinalIgnoreCase)
			&& (rules.HarvesterUnit.Contains(a.Name, StringComparer.OrdinalIgnoreCase) || a.HasTraitInfo<HarvesterInfo>());
	}
}
