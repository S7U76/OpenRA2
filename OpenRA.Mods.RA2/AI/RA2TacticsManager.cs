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
using OpenRA.Mods.Cnc.Traits;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Mods.RA2.Traits.AresPhobos;
using OpenRA.Mods.RA2.Traits.SupportPowers;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.AI
{
	/// <summary>
	/// Native Red Alert 2 / Yuri's Revenge tactical controller.
	/// Handles all superweapons (Nuke, Lightning Storm, Chronosphere, Iron Curtain, Psychic Dominator,
	/// Genetic Mutator, Force Shield, Paratroopers, Spy Plane, custom Ares SWs), Spy disguises and infiltration,
	/// Engineer neutral tech capture, civilian building garrisoning, and transport return-on-unload.
	/// Replaces OpenRA's legacy SupportPowerBotModule.
	/// </summary>
	public sealed class RA2TacticsManager
	{
		const int SuperweaponTickInterval = 45;
		const int SpecialistTickInterval = 60;
		const int BlastScanRadius = 5;

		readonly World world;
		readonly Player player;
		readonly RA2SkirmishAiModule context;
		readonly SupportPowerManager supportPowerManager;

		int superweaponCountdown;
		int specialistCountdown;
		int forceShieldCooldownUntilTick;

		public bool IsForceShieldBlackout => world.WorldTick < forceShieldCooldownUntilTick;

		public RA2TacticsManager(World world, Player player, RA2SkirmishAiModule context)
		{
			this.world = world;
			this.player = player;
			this.context = context;
			supportPowerManager = player.PlayerActor.TraitOrDefault<SupportPowerManager>();
			superweaponCountdown = 30 + (int)(player.PlayerActor.ActorID % 17);
			specialistCountdown = 40 + (int)(player.PlayerActor.ActorID % 19);
		}

		public void Tick(IBot bot)
		{
			var rules = context.Dataset?.Rules;
			if (rules == null)
				return;

			if (--superweaponCountdown <= 0)
			{
				superweaponCountdown = SuperweaponTickInterval;
				TickSuperweapons(bot, rules);
			}

			if (--specialistCountdown <= 0)
			{
				specialistCountdown = SpecialistTickInterval;
				ManageSpies(bot);
				ManageIdleEngineers(bot, rules);
			}
		}

		/// <summary>
		/// Called by RA2ScriptRunner op 55 (Iron Curtain team wait): casts Iron Curtain on the team if ready.
		/// Returns true if cast or unavailable so the team proceeds cleanly.
		/// </summary>
		public bool TryCastIronCurtainOnTeam(IBot bot, RA2ActiveTeam team)
		{
			if (supportPowerManager == null || team == null || team.Members.Count == 0)
				return true;

			var armored = team.Members.Where(IsArmoredVehicle).ToList();
			if (armored.Count == 0)
				return true;

			var power = FindReadyPower(p => p.Info is GrantExternalConditionPowerInfo);
			if (power == null)
				return false;

			var center = ComputeActorClusterCenter(armored);
			bot.QueueOrder(new Order(power.Key, player.PlayerActor, Target.FromCell(world, center), false)
			{
				SuppressVisualFeedback = true
			});
			return true;
		}

		/// <summary>
		/// Called by RA2ScriptRunner op 57 (Chronoshift team to category): teleports armored team near target category.
		/// </summary>
		public bool TryChronoshiftTeam(IBot bot, RA2ActiveTeam team, int targetCategory, RA2AiRulesConfig rules)
		{
			if (supportPowerManager == null || team == null || team.Members.Count == 0)
				return false;

			var armored = team.Members.Where(IsArmoredVehicle).ToList();
			if (armored.Count == 0)
				return false;

			var power = FindReadyPower(p => p.Info is ChronoshiftPowerInfo);
			if (power == null)
				return false;

			var sourceCell = ComputeActorClusterCenter(armored);
			var destCell = FindChronoDestinationNearCategory(targetCategory, rules);
			if (!destCell.HasValue)
				return false;

			bot.QueueOrder(new Order(power.Key, player.PlayerActor, Target.FromCell(world, destCell.Value), false)
			{
				ExtraLocation = sourceCell,
				SuppressVisualFeedback = true
			});
			return true;
		}

		/// <summary>
		/// Called by RA2ScriptRunner op 63: attempts to garrison a nearby empty/friendly civilian building with team infantry.
		/// </summary>
		public bool TryGarrisonNearbyCivilianBuilding(IBot bot, RA2ActiveTeam team, int maxRadius = 10)
		{
			if (team == null || team.Members.Count == 0)
				return false;

			var garrisonInfantry = team.Members
				.Where(m => m.IsInWorld && !m.IsDead && m.TraitOrDefault<Passenger>() != null
					&& m.Info.HasTraitInfo<AttackBaseInfo>() && m.Info.Name is "e1" or "e2" or "init" or "ggi")
				.ToList();
			if (garrisonInfantry.Count == 0)
				return false;

			var center = ComputeActorClusterCenter(garrisonInfantry);
			var maxDistSq = maxRadius * maxRadius;
			Actor bestBuilding = null;
			var bestDistSq = int.MaxValue;

			foreach (var a in world.Actors)
			{
				if (a.IsDead || a.Disposed || !a.IsInWorld)
					continue;

				if (!a.Info.HasTraitInfo<AttackGarrisonedInfo>())
					continue;

				if (!a.Owner.NonCombatant && a.Owner != player)
					continue;

				var cargo = a.TraitOrDefault<Cargo>();
				if (cargo == null || cargo.PassengerCount >= cargo.Info.MaxWeight)
					continue;

				var d2 = (a.Location - center).LengthSquared;
				if (d2 <= maxDistSq && d2 < bestDistSq)
				{
					bestDistSq = d2;
					bestBuilding = a;
				}
			}

			if (bestBuilding == null)
				return false;

			var slots = Math.Max(0, bestBuilding.Trait<Cargo>().Info.MaxWeight - bestBuilding.Trait<Cargo>().PassengerCount);
			for (var i = 0; i < Math.Min(slots, garrisonInfantry.Count); i++)
				bot.QueueOrder(new Order("EnterTransport", garrisonInfantry[i], Target.FromActor(bestBuilding), false));

			return true;
		}

		void TickSuperweapons(IBot bot, RA2AiRulesConfig rules)
		{
			if (supportPowerManager == null || rules.MaxIQLevels < rules.IQSuperWeapons)
				return;

			foreach (var kv in supportPowerManager.Powers)
			{
				var instance = kv.Value;
				if (instance.Disabled || !instance.Ready)
					continue;

				var orderName = kv.Key;
				var info = instance.Info;

				if (info is YrForceShieldPowerInfo)
				{
					TryUseForceShield(bot, orderName, rules);
					continue;
				}

				if (info is YrGeneticMutatorPowerInfo)
				{
					var infTarget = FindBestEnemyInfantryCluster();
					if (infTarget.HasValue)
						FireSingleTargetPower(bot, orderName, infTarget.Value);
					continue;
				}

				if (info is AresSuperweaponPowerInfo aresInfo)
				{
					TryUseAresSuperweapon(bot, orderName, instance, aresInfo, rules);
					continue;
				}

				if (info is Ra2NukePowerInfo or NukePowerInfo or WeatherControlSupportPowerInfo
					or YrPsychicDominatorPowerInfo)
				{
					var target = FindBestSuperweaponTarget(rules);
					if (target.HasValue)
					{
						FireSingleTargetPower(bot, orderName, target.Value);

						// Ultimate combo: immediately push the staged Deathball wave as enemy power/defenses go down!
						if (context.Difficulty.IsUltimate())
							context.UltimateController?.TriggerImmediateWavePush();
					}

					continue;
				}

				if (info is ParatroopersPowerInfo)
				{
					var drop = FindParatrooperDropCell();
					if (drop.HasValue)
						FireSingleTargetPower(bot, orderName, drop.Value);
					continue;
				}

				if (info is AirstrikePowerInfo)
				{
					var recon = FindBestSuperweaponTarget(rules);
					if (recon.HasValue)
						FireSingleTargetPower(bot, orderName, recon.Value);
					continue;
				}

				if (info is GrantExternalConditionPowerInfo && context.Difficulty != RA2AiDifficulty.Easy)
				{
					var minArmor = context.Difficulty.IsUltimate() ? 2 : 3;
					var groupCell = FindForwardArmoredCluster(minCount: minArmor);
					if (groupCell.HasValue)
						FireSingleTargetPower(bot, orderName, groupCell.Value);
					continue;
				}

				if (info is ChronoshiftPowerInfo && context.Difficulty != RA2AiDifficulty.Easy)
				{
					var minTanks = context.Difficulty.IsUltimate() ? 2 : 3;
					var sourceCell = FindIdleOrAttackingTankCluster(minCount: minTanks);
					CPos? destCell = null;
					if (sourceCell.HasValue)
					{
						destCell = context.Difficulty.IsUltimate()
							? FindUltimateChronoBacklineCell(rules)
								?? FindChronoDestinationNearCategory(9, rules)
								?? FindChronoDestinationNearCategory(6, rules)
							: FindChronoDestinationNearCategory(9, rules) ?? FindChronoDestinationNearCategory(6, rules);
					}

					if (sourceCell.HasValue && destCell.HasValue)
					{
						bot.QueueOrder(new Order(orderName, player.PlayerActor, Target.FromCell(world, destCell.Value), false)
						{
							ExtraLocation = sourceCell.Value,
							SuppressVisualFeedback = true
						});

						if (context.Difficulty.IsUltimate())
							context.UltimateController?.TriggerImmediateWavePush();
					}
				}
			}
		}

		void TryUseAresSuperweapon(IBot bot, string orderName, SupportPowerInstance instance, AresSuperweaponPowerInfo info, RA2AiRulesConfig rules)
		{
			var samplePower = instance.Instances.OfType<AresSuperweaponPower>()
				.FirstOrDefault(p => !p.IsTraitDisabled && !p.IsTraitPaused);
			if (samplePower == null || !samplePower.AreAuxConditionsMet(player) || !samplePower.CanAfford(player))
				return;

			if (info.TargetSelf)
			{
				FireSingleTargetPower(bot, orderName, samplePower.Self.Location);
				return;
			}

			if (info.DeliverAtOwner)
			{
				if (info.AITargeting != AresAITargetingMode.None)
					FireSingleTargetPower(bot, orderName, samplePower.Self.Location);
				return;
			}

			if (info.AITargeting == AresAITargetingMode.None)
				return;

			if (info.SWType == AresSuperweaponType.ChronoSphere)
			{
				if (context.Difficulty == RA2AiDifficulty.Easy)
					return;

				var minTanks = context.Difficulty.IsUltimate() ? 2 : 3;
				var sourceCell = FindIdleOrAttackingTankCluster(minCount: minTanks);
				if (!sourceCell.HasValue)
					return;

				var destCell = context.Difficulty.IsUltimate()
					? FindUltimateChronoBacklineCell(rules)
						?? FindChronoDestinationNearCategory(9, rules)
						?? FindChronoDestinationNearCategory(6, rules)
					: FindChronoDestinationNearCategory(9, rules) ?? FindChronoDestinationNearCategory(6, rules);

				if (destCell.HasValue && !samplePower.IsTargetInhibited(world, player, world.Map.CenterOfCell(destCell.Value)))
				{
					bot.QueueOrder(new Order(orderName, player.PlayerActor, Target.FromCell(world, destCell.Value), false)
					{
						ExtraLocation = sourceCell.Value,
						SuppressVisualFeedback = true
					});
					if (context.Difficulty.IsUltimate())
						context.UltimateController?.TriggerImmediateWavePush();
				}

				return;
			}

			if (info.SWType == AresSuperweaponType.Protect
				|| info.AITargeting is AresAITargetingMode.IronCurtain or AresAITargetingMode.ForceShield or AresAITargetingMode.Self or AresAITargetingMode.Base)
			{
				if (info.PowerOutageDuration > 0 || info.AITargeting == AresAITargetingMode.ForceShield)
				{
					TryUseForceShield(bot, orderName, rules);
					return;
				}

				var minArmor = context.Difficulty.IsUltimate() ? 2 : 3;
				var friendlyCell = FindForwardArmoredCluster(minCount: minArmor) ?? (context.BaseBuilder?.HasBaseCenter == true ? context.BaseBuilder.BaseCenter : (CPos?)null);
				if (friendlyCell.HasValue && !samplePower.IsTargetInhibited(world, player, world.Map.CenterOfCell(friendlyCell.Value)))
					FireSingleTargetPower(bot, orderName, friendlyCell.Value);
				return;
			}

			if (info.SWType is AresSuperweaponType.UnitDelivery or AresSuperweaponType.DropPod
				|| info.AITargeting == AresAITargetingMode.ParaDrop)
			{
				var drop = FindParatrooperDropCell();
				if (drop.HasValue && !samplePower.IsTargetInhibited(world, player, world.Map.CenterOfCell(drop.Value)))
					FireSingleTargetPower(bot, orderName, drop.Value);
				return;
			}

			if (info.SWType == AresSuperweaponType.GeneticMutator || info.AITargeting == AresAITargetingMode.GeneticMutator)
			{
				var infTarget = FindBestEnemyInfantryCluster() ?? FindBestSuperweaponTarget(rules);
				if (infTarget.HasValue && !samplePower.IsTargetInhibited(world, player, world.Map.CenterOfCell(infTarget.Value)))
					FireSingleTargetPower(bot, orderName, infTarget.Value);
				return;
			}

			var target = FindBestSuperweaponTarget(rules);
			if (target.HasValue && !samplePower.IsTargetInhibited(world, player, world.Map.CenterOfCell(target.Value)))
			{
				FireSingleTargetPower(bot, orderName, target.Value);
				if (context.Difficulty.IsUltimate())
					context.UltimateController?.TriggerImmediateWavePush();
			}
		}

		void TryUseForceShield(IBot bot, string orderName, RA2AiRulesConfig rules)
		{
			if (world.WorldTick < forceShieldCooldownUntilTick)
				return;

			var baseUnderAttack = context.ScriptRunner != null && context.ScriptRunner.IsBaseUnderAttack;
			Actor endangered = null;

			// Ultimate AI pre-emptive Force Shield: if an incoming enemy superweapon targets our key buildings, shield BEFORE impact!
			if (context.Difficulty.IsUltimate() && context.UltimateController != null)
			{
				var dangerZones = context.UltimateController.FindIncomingEnemySuperweaponZones();
				if (dangerZones.Count > 0)
				{
					foreach (var a in world.Actors)
					{
						if (a.Owner != player || a.IsDead || a.Disposed || !a.Info.HasTraitInfo<BuildingInfo>())
							continue;

						var isKey = RA2BaseBuilder.IsConstructionYard(a.Info, rules)
							|| RA2BaseBuilder.IsTechCenter(a.Info, rules)
							|| RA2BaseBuilder.IsWarFactory(a.Info, rules)
							|| RA2BaseBuilder.IsSuperweaponStructure(a.Info);
						if (!isKey)
							continue;

						if (dangerZones.Any(z => (a.Location - z.Center).LengthSquared <= z.Radius * z.Radius))
						{
							endangered = a;
							break;
						}
					}
				}
			}

			if (endangered == null)
			{
				foreach (var a in world.Actors)
				{
					if (a.Owner != player || a.IsDead || a.Disposed || !a.Info.HasTraitInfo<BuildingInfo>())
						continue;

					var isKey = RA2BaseBuilder.IsConstructionYard(a.Info, rules)
						|| RA2BaseBuilder.IsTechCenter(a.Info, rules)
						|| RA2BaseBuilder.IsWarFactory(a.Info, rules)
						|| RA2BaseBuilder.IsSuperweaponStructure(a.Info);
					if (!isKey)
						continue;

					var health = a.TraitOrDefault<IHealth>();
					if (health != null && health.DamageState >= DamageState.Medium)
					{
						endangered = a;
						break;
					}
				}
			}

			if (!baseUnderAttack && endangered == null)
				return;

			// Roll AISuperDefenseProbability (Ultimate=100, Brutal=90, Medium=50, Easy=10).
			var prob = context.Difficulty.IsUltimate() ? 100 : context.Difficulty.Select(rules.AISuperDefenseProbability, 50);
			if (world.LocalRandom.Next(100) >= prob)
			{
				forceShieldCooldownUntilTick = world.WorldTick + Math.Max(50, rules.AISuperDefenseFrames * 4);
				return;
			}

			var targetCell = endangered?.Location ?? context.BaseBuilder?.BaseCenter;
			if (!targetCell.HasValue)
				return;

			forceShieldCooldownUntilTick = world.WorldTick + Math.Max(150, rules.AISuperDefenseFrames * 6);
			FireSingleTargetPower(bot, orderName, targetCell.Value);
		}

		void FireSingleTargetPower(IBot bot, string orderName, CPos cell)
		{
			bot.QueueOrder(new Order(orderName, player.PlayerActor, Target.FromCell(world, cell), false)
			{
				SuppressVisualFeedback = true
			});
		}

		/// <summary>
		/// Scores an enemy structure/unit using original rules.ini AIIonCannon*Value priority weights.
		/// </summary>
		public static int ScoreSuperweaponActorValue(ActorInfo info, RA2AiRulesConfig rules, RA2AiDifficulty difficulty)
		{
			if (info == null || rules == null)
				return 0;

			if (difficulty.IsUltimate())
			{
				// Ultimate precision targeting: eliminate enemy Superweapons, ConYard, Power grid, and War Factories first.
				if (RA2BaseBuilder.IsSuperweaponStructure(info))
					return 240;
				if (RA2BaseBuilder.IsConstructionYard(info, rules))
					return 210;
				if (RA2BaseBuilder.IsPowerPlant(info, rules))
					return 160;
				if (RA2BaseBuilder.IsWarFactory(info, rules) || RA2BaseBuilder.IsTechCenter(info, rules))
					return 150;
				if (RA2BaseBuilder.IsRefinery(info, rules))
					return 110;
				if (RA2BaseBuilder.IsBaseDefense(info, rules))
					return 75;
				if (info.HasTraitInfo<BuildingInfo>())
					return 45;

				var ultCost = info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
				return Math.Max(10, ultCost / 30);
			}

			if (RA2BaseBuilder.IsSuperweaponStructure(info))
				return 140;
			if (RA2BaseBuilder.IsTechCenter(info, rules))
				return difficulty.Select(rules.AIIonCannonTechCenterValue, 100);
			if (RA2BaseBuilder.IsWarFactory(info, rules))
				return difficulty.Select(rules.AIIonCannonWarFactoryValue, 100);
			if (RA2BaseBuilder.IsPowerPlant(info, rules))
				return difficulty.Select(rules.AIIonCannonPowerValue, 60);
			if (RA2BaseBuilder.IsConstructionYard(info, rules))
				return difficulty.Select(rules.AIIonCannonConYardValue, 10);
			if (RA2BaseBuilder.IsBaseDefense(info, rules))
				return difficulty.Select(rules.AIIonCannonBaseDefenseValue, 35);
			if (RA2BaseBuilder.IsHelipad(info, rules) || RA2BaseBuilder.IsRadarOrAirfield(info, rules))
				return difficulty.Select(rules.AIIonCannonHelipadValue, 20);
			if (RA2BaseBuilder.IsRefinery(info, rules))
				return 45;
			if (info.HasTraitInfo<BuildingInfo>())
				return 25;

			var cost = info.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
			return Math.Max(5, cost / 50);
		}

		CPos? FindBestSuperweaponTarget(RA2AiRulesConfig rules)
		{
			var enemies = new List<Actor>();
			var friendlies = new List<Actor>();
			foreach (var a in world.Actors)
			{
				if (!RA2ScriptRunner.IsTargetableInPlayableMap(world, a) || !a.Info.HasTraitInfo<IHealthInfo>())
					continue;

				var rel = player.RelationshipWith(a.Owner);
				if (rel == PlayerRelationship.Enemy)
					enemies.Add(a);
				else if (rel == PlayerRelationship.Ally)
					friendlies.Add(a);
			}

			if (enemies.Count == 0)
				return null;

			// Evaluate cluster score centered on each enemy building (and high-value enemy units).
			var r2 = BlastScanRadius * BlastScanRadius;
			CPos? bestCell = null;
			var bestScore = 0;

			foreach (var candidate in enemies)
			{
				if (!candidate.Info.HasTraitInfo<BuildingInfo>() && enemies.Count > 20)
					continue;

				var c = candidate.Location;
				var score = 0;
				foreach (var e in enemies)
				{
					if ((e.Location - c).LengthSquared <= r2)
						score += ScoreSuperweaponActorValue(e.Info, rules, context.Difficulty);
				}

				// Avoid nuking our own or allied units/buildings.
				foreach (var f in friendlies)
				{
					if ((f.Location - c).LengthSquared <= r2 + 9)
						score -= 200;
				}

				if (score > bestScore)
				{
					bestScore = score;
					bestCell = c;
				}
			}

			return bestScore >= 40 ? bestCell : null;
		}

		CPos? FindBestEnemyInfantryCluster()
		{
			var enemyInfantry = new List<Actor>();
			foreach (var a in world.Actors)
			{
				if (!RA2ScriptRunner.IsTargetableInPlayableMap(world, a) || player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy)
					continue;

				if (!a.Info.HasTraitInfo<BuildingInfo>() && a.Info.TraitInfoOrDefault<MobileInfo>()?.Locomotor == "foot")
					enemyInfantry.Add(a);
			}

			if (enemyInfantry.Count < 3)
				return null;

			CPos? best = null;
			var bestCount = 0;
			foreach (var inf in enemyInfantry)
			{
				var count = enemyInfantry.Count(other => (other.Location - inf.Location).LengthSquared <= 25);
				if (count > bestCount)
				{
					bestCount = count;
					best = inf.Location;
				}
			}

			return bestCount >= 3 ? best : null;
		}

		CPos? FindParatrooperDropCell()
		{
			var enemyBuildings = world.Actors
				.Where(a => !a.IsDead && !a.Disposed && a.IsInWorld
					&& a.Info.HasTraitInfo<BuildingInfo>()
					&& player.RelationshipWith(a.Owner) == PlayerRelationship.Enemy)
				.ToList();
			if (enemyBuildings.Count == 0)
				return null;

			var anchor = enemyBuildings[world.LocalRandom.Next(enemyBuildings.Count)].Location;
			foreach (var cell in world.Map.FindTilesInAnnulus(anchor, 3, 8))
			{
				if (IsPassableLandCell(cell))
					return cell;
			}

			return null;
		}

		CPos? FindUltimateChronoBacklineCell(RA2AiRulesConfig rules)
		{
			Actor bestCore = null;
			var bestScore = int.MinValue;
			foreach (var a in world.Actors)
			{
				if (a.IsDead || a.Disposed || !a.IsInWorld || !a.Info.HasTraitInfo<BuildingInfo>())
					continue;
				if (player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy)
					continue;

				var score = ScoreSuperweaponActorValue(a.Info, rules, RA2AiDifficulty.Ultimate);
				if (score > bestScore)
				{
					bestScore = score;
					bestCore = a;
				}
			}

			if (bestCore == null)
				return null;

			foreach (var cell in world.Map.FindTilesInAnnulus(bestCore.Location, 2, 7))
			{
				if (IsPassableLandCell(cell))
					return cell;
			}

			return null;
		}

		CPos? FindChronoDestinationNearCategory(int category, RA2AiRulesConfig rules)
		{
			var targets = world.Actors
				.Where(a => !a.IsDead && !a.Disposed && a.IsInWorld
					&& player.RelationshipWith(a.Owner) == PlayerRelationship.Enemy
					&& RA2ScriptRunner.MatchesAttackCategory(a.Info, category, rules))
				.ToList();
			if (targets.Count == 0)
				return null;

			var anchor = targets[world.LocalRandom.Next(targets.Count)].Location;
			foreach (var cell in world.Map.FindTilesInAnnulus(anchor, 2, 6))
			{
				if (IsPassableLandCell(cell))
					return cell;
			}

			return null;
		}

		CPos? FindForwardArmoredCluster(int minCount)
		{
			var baseCenter = context.BaseBuilder != null && context.BaseBuilder.HasBaseCenter
				? context.BaseBuilder.BaseCenter
				: CPos.Zero;

			var armored = world.Actors
				.Where(a => a.Owner == player && IsArmoredVehicle(a) && (a.Location - baseCenter).LengthSquared > 225)
				.ToList();
			if (armored.Count < minCount)
				return null;

			foreach (var v in armored)
			{
				var cluster = armored.Where(o => (o.Location - v.Location).LengthSquared <= 16).ToList();
				if (cluster.Count >= minCount)
					return ComputeActorClusterCenter(cluster);
			}

			return null;
		}

		CPos? FindIdleOrAttackingTankCluster(int minCount)
		{
			var armored = world.Actors.Where(a => a.Owner == player && IsArmoredVehicle(a)).ToList();
			if (armored.Count < minCount)
				return null;

			foreach (var v in armored)
			{
				var cluster = armored.Where(o => (o.Location - v.Location).LengthSquared <= 16).ToList();
				if (cluster.Count >= minCount)
					return ComputeActorClusterCenter(cluster);
			}

			return null;
		}

		void ManageSpies(IBot bot)
		{
			var spies = world.Actors
				.Where(a => a.Owner == player && !a.IsDead && !a.Disposed && a.IsInWorld && a.Info.HasTraitInfo<InfiltratesInfo>())
				.ToList();
			if (spies.Count == 0)
				return;

			var enemyInfantry = world.Actors
				.Where(a => !a.IsDead && !a.Disposed && a.IsInWorld
					&& player.RelationshipWith(a.Owner) == PlayerRelationship.Enemy
					&& a.Info.TraitInfoOrDefault<MobileInfo>()?.Locomotor == "foot"
					&& a.Info.Name is not ("dog" or "adog" or "spy"))
				.ToList();

			var enemyInfiltratables = world.Actors
				.Where(a => !a.IsDead && !a.Disposed && a.IsInWorld
					&& player.RelationshipWith(a.Owner) == PlayerRelationship.Enemy
					&& a.Info.HasTraitInfo<BuildingInfo>())
				.OrderByDescending(a => a.Info.Name is "gatech" or "natech" or "yatech" ? 100
					: a.Info.Name is "gapowr" or "napowr" or "nanrct" or "yapowr" ? 80
					: a.Info.Name is "garefn" or "narefn" or "yarefn" ? 70 : 40)
				.ToList();

			foreach (var spy in spies)
			{
				var isDisguised = spy.EffectiveOwner != null && spy.EffectiveOwner.Disguised;
				if (!isDisguised && enemyInfantry.Count > 0)
				{
					var template = enemyInfantry[world.LocalRandom.Next(enemyInfantry.Count)];
					bot.QueueOrder(new Order("Disguise", spy, Target.FromActor(template), false));
					continue;
				}

				if (spy.IsIdle && enemyInfiltratables.Count > 0)
				{
					var target = enemyInfiltratables[0];
					bot.QueueOrder(new Order("Infiltrate", spy, Target.FromActor(target), false));
				}
			}
		}

		void ManageIdleEngineers(IBot bot, RA2AiRulesConfig rules)
		{
			var idleEngineers = world.Actors
				.Where(a => a.Owner == player && !a.IsDead && !a.Disposed && a.IsInWorld && a.IsIdle && a.Info.HasTraitInfo<CapturesInfo>())
				.ToList();
			if (idleEngineers.Count == 0)
				return;

			var neutralTech = world.Actors
				.Where(a => !a.IsDead && !a.Disposed && a.IsInWorld
					&& a.Owner.NonCombatant
					&& a.Info.HasTraitInfo<CapturableInfo>()
					&& rules.NeutralTechBuildings.Contains(a.Info.Name, StringComparer.OrdinalIgnoreCase))
				.ToList();
			if (neutralTech.Count == 0)
				return;

			foreach (var eng in idleEngineers)
			{
				var target = neutralTech.MinBy(t => (t.Location - eng.Location).LengthSquared);
				if (target != null)
					bot.QueueOrder(new Order("CaptureActor", eng, Target.FromActor(target), false));
			}
		}

		SupportPowerInstance FindReadyPower(Func<SupportPowerInstance, bool> predicate)
		{
			foreach (var kv in supportPowerManager.Powers)
			{
				if (!kv.Value.Disabled && kv.Value.Ready && predicate(kv.Value))
					return kv.Value;
			}

			return null;
		}

		bool IsPassableLandCell(CPos cell)
		{
			if (!world.Map.ContainsPlayableCell(cell))
				return false;

			var terrain = world.Map.GetTerrainInfo(cell).Type;
			return terrain is not ("Water" or "Cliff" or "Rock" or "Impassable" or "Tree");
		}

		static bool IsArmoredVehicle(Actor a)
		{
			if (a == null || a.IsDead || a.Disposed || !a.IsInWorld)
				return false;

			if (a.Info.HasTraitInfo<BuildingInfo>() || !a.Info.HasTraitInfo<AttackBaseInfo>())
				return false;

			var mobile = a.Info.TraitInfoOrDefault<MobileInfo>();
			return mobile != null && mobile.Locomotor != "foot";
		}

		static CPos ComputeActorClusterCenter(IReadOnlyList<Actor> actors)
		{
			long sx = 0, sy = 0;
			foreach (var a in actors)
			{
				sx += a.Location.X;
				sy += a.Location.Y;
			}

			return new CPos((int)(sx / actors.Count), (int)(sy / actors.Count));
		}
	}
}
