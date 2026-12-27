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
using OpenRA.Mods.RA2.Mods;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.AI
{
	public sealed class RA2ActiveTeam
	{
		public int Id { get; }
		public string TriggerId { get; }
		public RA2AiTeamType TeamType { get; }
		public RA2AiTaskForce TaskForce { get; }
		public RA2AiScriptType Script { get; }
		public bool IsBaseDefense { get; }
		public int CreatedTick { get; }

		public bool Launched { get; set; }
		public bool Succeeded { get; set; }
		public int ScriptStepIndex { get; set; }
		public bool StepIssued { get; set; }
		public int StepStartedTick { get; set; }
		public int WaitUntilTick { get; set; }
		public Actor StepTargetActor { get; set; }
		public CPos? StepTargetCell { get; set; }

		public List<Actor> Members { get; } = new();

		public void AdvanceStep(int nextIndex, int currentTick)
		{
			ScriptStepIndex = nextIndex;
			StepIssued = false;
			StepStartedTick = currentTick;
			WaitUntilTick = 0;
			StepTargetActor = null;
			StepTargetCell = null;
		}

		public RA2ActiveTeam(
			int id,
			string triggerId,
			RA2AiTeamType teamType,
			RA2AiTaskForce taskForce,
			RA2AiScriptType script,
			bool isBaseDefense,
			int createdTick)
		{
			Id = id;
			TriggerId = triggerId ?? "";
			TeamType = teamType;
			TaskForce = taskForce;
			Script = script;
			IsBaseDefense = isBaseDefense;
			CreatedTick = createdTick;
		}

		public int TotalTargetCount
		{
			get
			{
				var sum = 0;
				foreach (var (count, _) in TaskForce.Units)
					sum += count;
				return sum;
			}
		}

		public int MissingCountFor(string actorId)
		{
			var resolved = RA2TeamManager.ResolveUnitAlias(actorId);
			var target = 0;
			foreach (var (count, id) in TaskForce.Units)
				if (string.Equals(RA2TeamManager.ResolveUnitAlias(id), resolved, StringComparison.OrdinalIgnoreCase))
					target += count;

			if (target <= 0)
				return 0;

			var have = 0;
			foreach (var m in Members)
				if (string.Equals(m.Info.Name, resolved, StringComparison.OrdinalIgnoreCase))
					have++;

			return Math.Max(0, target - have);
		}

		public bool IsFull
		{
			get
			{
				foreach (var (count, id) in TaskForce.Units)
				{
					if (MissingCountFor(id) > 0)
						return false;
				}

				return Members.Count > 0;
			}
		}
	}

	/// <summary>
	/// Native Red Alert 2 / Yuri's Revenge AITrigger evaluator, dynamic weight adjuster,
	/// team recruiter, and multi-queue TaskForce producer.
	/// Drives combat production directly from ai.ini / aimd.ini / aimo.ini for Easy, Medium, and Brutal.
	/// </summary>
	public sealed class RA2TeamManager
	{
		static readonly string[] CombatQueueTypes = { "Infantry", "Vehicle", "Ship", "Aircraft" };

		const int RecruitAndProduceInterval = 25;
		const int DefenseTriggerCheckInterval = 90;
		const int PartialLaunchTicks = 600;

		readonly World world;
		readonly Player player;
		readonly RA2SkirmishAiModule context;
		readonly PlayerResources playerResources;
		readonly SupportPowerManager supportPowerManager;

		readonly Dictionary<string, double> triggerWeights = new(StringComparer.OrdinalIgnoreCase);
		readonly List<RA2ActiveTeam> activeTeams = new();
		readonly Dictionary<uint, RA2ActiveTeam> actorTeamMap = new();

		int nextTeamId = 1;
		int recruitCountdown;
		int defenseCheckCountdown;
		int nextOffensiveTeamTick;
		bool initializedSchedule;

		public IReadOnlyList<RA2ActiveTeam> ActiveTeams => activeTeams;

		public RA2TeamManager(World world, Player player, RA2SkirmishAiModule context)
		{
			this.world = world;
			this.player = player;
			this.context = context;
			playerResources = player.PlayerActor.TraitOrDefault<PlayerResources>();
			supportPowerManager = player.PlayerActor.TraitOrDefault<SupportPowerManager>();

			recruitCountdown = 15 + (int)(player.PlayerActor.ActorID % 13);
			defenseCheckCountdown = 45 + (int)(player.PlayerActor.ActorID % 19);
		}

		public void Tick(IBot bot)
		{
			var dataset = context.Dataset;
			if (dataset == null || dataset.Ai.AITriggers.Count == 0)
				return;

			var rules = dataset.Rules;
			if (!initializedSchedule)
			{
				initializedSchedule = true;
				var initialDelay = Math.Max(300, context.Difficulty.Select(rules.TeamDelays, 2500) / 4);
				nextOffensiveTeamTick = world.WorldTick + initialDelay;
			}

			PruneTeams(rules);

			if (--defenseCheckCountdown <= 0)
			{
				defenseCheckCountdown = DefenseTriggerCheckInterval;
				EnsureDefensiveTeams(dataset);
			}

			if (world.WorldTick >= nextOffensiveTeamTick)
			{
				if (!TryCreateOffensiveTeam(dataset))
				{
					// Retry soon if no factory/trigger was ready yet (do not sleep a full TeamDelay while opening base is still building).
					nextOffensiveTeamTick = world.WorldTick + 120;
				}
				else
				{
					var baseDelay = Math.Max(300, context.Difficulty.Select(rules.TeamDelays, 2500));

					// When Ultimate/Brutal/Medium has healthy cash reserves and no unlaunched backlog, keep factories busy.
					var totalMoney = GetTotalMoney();
					var unlaunchedCount = activeTeams.Count(t => !t.Launched);
					if (context.Difficulty.IsUltimate())
					{
						baseDelay = unlaunchedCount == 0 ? 220 : 450;
					}
					else if (unlaunchedCount == 0 && totalMoney >= rules.AIAlternateProductionCreditCutoff * 2)
					{
						if (context.Difficulty == RA2AiDifficulty.Brutal)
							baseDelay = Math.Min(baseDelay, 400);
						else if (context.Difficulty == RA2AiDifficulty.Medium)
							baseDelay = Math.Min(baseDelay, 800);
					}

					nextOffensiveTeamTick = world.WorldTick + baseDelay;
				}
			}

			if (--recruitCountdown <= 0)
			{
				recruitCountdown = RecruitAndProduceInterval;
				RecruitIdleUnits(rules);
				UpdateTeamAssemblyAndLaunches(rules);
				ProduceMissingTeamUnits(bot, rules);
			}
		}

		public double GetTriggerWeight(RA2AiTrigger trigger)
		{
			if (triggerWeights.TryGetValue(trigger.Id, out var w))
				return w;

			triggerWeights[trigger.Id] = trigger.Weight;
			return trigger.Weight;
		}

		public void AdjustTriggerWeight(RA2AiTrigger trigger, bool succeeded, RA2AiRulesConfig rules)
		{
			if (trigger == null || rules == null)
				return;

			var current = GetTriggerWeight(trigger);
			var delta = succeeded ? rules.AITriggerSuccessWeightDelta : rules.AITriggerFailureWeightDelta;
			var updated = Math.Clamp(current + delta, trigger.MinWeight, trigger.MaxWeight);
			triggerWeights[trigger.Id] = updated;
		}

		public static bool EvaluateComparison(int actual, int expected, RA2AiCompareOp op) => op switch
		{
			RA2AiCompareOp.LessThan => actual < expected,
			RA2AiCompareOp.LessOrEqual => actual <= expected,
			RA2AiCompareOp.Equal => actual == expected,
			RA2AiCompareOp.GreaterOrEqual => actual >= expected,
			RA2AiCompareOp.GreaterThan => actual > expected,
			RA2AiCompareOp.NotEqual => actual != expected,
			_ => false
		};

		public static bool EvaluateCondition(
			RA2AiTrigger trigger,
			int totalMoney,
			Func<string, int> countOwnerActors,
			Func<string, int> countEnemyActors,
			Func<string, int> countNeutralActors,
			Func<bool> enemyYellowPower,
			Func<bool> enemyRedPower,
			Func<bool> ironCurtainReady,
			Func<bool> chronosphereReady)
		{
			if (trigger == null)
				return false;

			return trigger.ConditionType switch
			{
				RA2AiTriggerConditionType.Pool => true,
				RA2AiTriggerConditionType.EnemyOwns => EvaluateComparison(
					string.IsNullOrEmpty(trigger.ConditionObject) ? 0 : countEnemyActors(trigger.ConditionObject),
					trigger.CompareCount,
					trigger.CompareOperator),
				RA2AiTriggerConditionType.OwnerOwns => EvaluateComparison(
					string.IsNullOrEmpty(trigger.ConditionObject) ? 0 : countOwnerActors(trigger.ConditionObject),
					trigger.CompareCount,
					trigger.CompareOperator),
				RA2AiTriggerConditionType.EnemyYellowPower => enemyYellowPower(),
				RA2AiTriggerConditionType.EnemyRedPower => enemyRedPower(),
				RA2AiTriggerConditionType.OwnerHasMoney => EvaluateComparison(totalMoney, trigger.CompareCount, trigger.CompareOperator),
				RA2AiTriggerConditionType.IronCurtainReady => ironCurtainReady(),
				RA2AiTriggerConditionType.ChronosphereReady => chronosphereReady(),
				RA2AiTriggerConditionType.NeutralOwns => EvaluateComparison(
					string.IsNullOrEmpty(trigger.ConditionObject) ? 0 : countNeutralActors(trigger.ConditionObject),
					trigger.CompareCount,
					trigger.CompareOperator),
				_ => false
			};
		}

		public static RA2AiTrigger PickWeightedTrigger(
			IReadOnlyList<(RA2AiTrigger Trigger, double Weight)> candidates,
			Func<double, double> nextDouble)
		{
			if (candidates == null || candidates.Count == 0)
				return null;

			var totalWeight = 0.0;
			foreach (var (_, w) in candidates)
				if (w > 0)
					totalWeight += w;

			if (totalWeight <= 0)
				return candidates[0].Trigger;

			var roll = nextDouble(totalWeight);
			var acc = 0.0;
			foreach (var (t, w) in candidates)
			{
				if (w <= 0)
					continue;

				acc += w;
				if (roll <= acc)
					return t;
			}

			return candidates[^1].Trigger;
		}

		void EnsureDefensiveTeams(RA2SkirmishAiDataset dataset)
		{
			var rules = dataset.Rules;
			var minDef = context.Difficulty.Select(rules.MinimumAIDefensiveTeams, 1);
			var maxDef = context.Difficulty.Select(rules.MaximumAIDefensiveTeams, 2);
			var currentDef = activeTeams.Count(t => t.IsBaseDefense);
			if (currentDef >= maxDef)
				return;

			var desiredDef = currentDef < minDef ? minDef : (GetTotalMoney() >= rules.AIAlternateProductionCreditCutoff ? maxDef : minDef);
			if (currentDef >= desiredDef)
				return;

			TrySpawnTeamFromTriggers(dataset, defenseOnly: true);
		}

		bool TryCreateOffensiveTeam(RA2SkirmishAiDataset dataset)
		{
			var totalCap = context.Difficulty.Select(dataset.Rules.TotalAITeamCap, 30);
			if (activeTeams.Count >= totalCap)
				return false;

			return TrySpawnTeamFromTriggers(dataset, defenseOnly: false);
		}

		bool TrySpawnTeamFromTriggers(RA2SkirmishAiDataset dataset, bool defenseOnly)
		{
			var buildableSet = CollectAllBuildableUnitNames();
			var ownedCounts = CollectOwnedUnitCounts();
			if (buildableSet.Count == 0 && ownedCounts.Count == 0)
				return false;

			var vehicleQueue = AIUtils.FindQueues(player, "Vehicle").FirstOrDefault(q => q.Enabled);
			var vehicleBuildableSet = vehicleQueue != null
				? new HashSet<string>(vehicleQueue.BuildableItems().Select(a => a.Name), StringComparer.OrdinalIgnoreCase)
				: null;
			var vehicleQueueIdle = vehicleQueue != null && !vehicleQueue.AllQueued().Any();

			var countryIni = player?.Faction?.InternalName != null && RA2SideRegistry.TryGetCountry(player.Faction.InternalName, out var cDef)
				? cDef.IniName
				: null;
			var candidates = new List<(RA2AiTrigger Trigger, double Weight)>();
			foreach (var trigger in dataset.GetEligibleTriggers(context.SideIndex, context.Difficulty, countryIni))
			{
				if (!dataset.Ai.TeamTypes.TryGetValue(trigger.Team1Id, out var teamType))
					continue;

				var isDef = trigger.IsBaseDefense || teamType.IsBaseDefense;
				if (defenseOnly != isDef)
					continue;

				if (!CanCreateTeamType(teamType, dataset.Ai, buildableSet, ownedCounts))
					continue;

				if (!IsTriggerConditionMet(trigger, dataset.Rules))
					continue;

				var weight = GetTriggerWeight(trigger);
				if (weight > 0)
				{
					// Prefer vehicle/armor teams when the War Factory is online and idle so Brutal/Medium pump out tanks.
					if (!defenseOnly && vehicleQueueIdle && vehicleBuildableSet != null
						&& dataset.Ai.TaskForces.TryGetValue(teamType.TaskForceId, out var tf)
						&& tf.Units.Any(u => vehicleBuildableSet.Contains(ResolveUnitAlias(u.ActorId))))
					{
						weight *= 2.5;
					}

					candidates.Add((trigger, weight));
				}
			}

			if (candidates.Count == 0)
				return false;

			// Bots run only on the host inside Sync.RunUnsynced; use LocalRandom so SharedRandom stays synced across clients.
			var picked = PickWeightedTrigger(candidates, max => world.LocalRandom.NextFloat() * max);
			if (picked == null)
				return false;

			SpawnTeamForTrigger(picked, picked.Team1Id, dataset);

			if (!string.IsNullOrEmpty(picked.Team2Id)
				&& dataset.Ai.TeamTypes.TryGetValue(picked.Team2Id, out var team2)
				&& CanCreateTeamType(team2, dataset.Ai, buildableSet, ownedCounts))
			{
				SpawnTeamForTrigger(picked, picked.Team2Id, dataset);
			}

			return true;
		}

		void SpawnTeamForTrigger(RA2AiTrigger trigger, string teamTypeId, RA2SkirmishAiDataset dataset)
		{
			if (!dataset.Ai.TeamTypes.TryGetValue(teamTypeId, out var teamType))
				return;
			if (!dataset.Ai.TaskForces.TryGetValue(teamType.TaskForceId, out var taskForce) || taskForce.Units.Count == 0)
				return;

			dataset.Ai.ScriptTypes.TryGetValue(teamType.ScriptId, out var script);
			var isDef = trigger.IsBaseDefense || teamType.IsBaseDefense;

			var team = new RA2ActiveTeam(nextTeamId++, trigger.Id, teamType, taskForce, script, isDef, world.WorldTick);
			activeTeams.Add(team);
		}

		bool CanCreateTeamType(
			RA2AiTeamType teamType,
			RA2ModAiDocument aiDoc,
			HashSet<string> buildableSet,
			Dictionary<string, int> ownedCounts)
		{
			if (string.IsNullOrEmpty(teamType.TaskForceId) || !aiDoc.TaskForces.TryGetValue(teamType.TaskForceId, out var tf) || tf.Units.Count == 0)
				return false;

			var activeSameType = activeTeams.Count(t => string.Equals(t.TeamType.Id, teamType.Id, StringComparison.OrdinalIgnoreCase));
			if (teamType.Max > 0 && activeSameType >= teamType.Max)
				return false;

			// Every unit type required by the TaskForce must exist in map rules and be buildable (or already owned).
			// Skip TaskForces containing economy units (harvesters/MCVs/Slave Miners) because RA2BaseBuilder manages them
			// directly and RecruitIdleUnits intentionally never pulls economy units into combat teams.
			foreach (var (_, unitId) in tf.Units)
			{
				var resolved = ResolveUnitAlias(unitId);
				if (!world.Map.Rules.Actors.TryGetValue(resolved, out var actorInfo))
					return false;

				if (RA2BaseBuilder.IsMcv(actorInfo, context.Dataset.Rules)
					|| RA2BaseBuilder.IsStandardHarvester(actorInfo, context.Dataset.Rules)
					|| string.Equals(resolved, "smin", StringComparison.OrdinalIgnoreCase))
					return false;

				if (!buildableSet.Contains(resolved) && (!ownedCounts.TryGetValue(resolved, out var cnt) || cnt <= 0))
					return false;
			}

			return true;
		}

		bool IsTriggerConditionMet(RA2AiTrigger trigger, RA2AiRulesConfig rules)
		{
			return EvaluateCondition(
				trigger,
				GetTotalMoney(),
				CountOwnedActorsByName,
				CountEnemyActorsByName,
				CountNeutralActorsByName,
				() => AnyEnemyPowerState(PowerState.Low),
				() => AnyEnemyPowerState(PowerState.Critical),
				() => IsMinorSuperweaponNearReady("IronCurtain", rules.AIMinorSuperReadyPercent),
				() => IsMinorSuperweaponNearReady("Chronoshift", rules.AIMinorSuperReadyPercent));
		}

		void RecruitIdleUnits(RA2AiRulesConfig rules)
		{
			var recruitingTeams = activeTeams
				.Where(t => !t.Launched || t.TeamType.Reinforce)
				.OrderByDescending(t => t.TeamType.Priority)
				.ThenBy(t => t.CreatedTick)
				.ToList();

			if (recruitingTeams.Count == 0)
				return;

			foreach (var actor in world.Actors)
			{
				if (actor.Owner != player || actor.IsDead || actor.Disposed)
					continue;

				if (actor.Info.HasTraitInfo<BuildingInfo>())
					continue;

				if (RA2BaseBuilder.IsMcv(actor.Info, rules)
					|| RA2BaseBuilder.IsStandardHarvester(actor.Info, rules)
					|| string.Equals(actor.Info.Name, "smin", StringComparison.OrdinalIgnoreCase)
					|| context.UltimateController?.IsReservedUnit(actor.ActorID) == true)
					continue;

				if (actorTeamMap.TryGetValue(actor.ActorID, out var existingTeam))
				{
					// Only steal from another team if that team explicitly allows recruitment and is lower priority.
					if (!existingTeam.TeamType.AreTeamMembersRecruitable)
						continue;
				}

				foreach (var team in recruitingTeams)
				{
					if (existingTeam == team)
						continue;

					if (existingTeam != null && existingTeam.TeamType.Priority >= team.TeamType.Priority)
						continue;

					if (team.MissingCountFor(actor.Info.Name) <= 0)
						continue;

					if (existingTeam != null)
						existingTeam.Members.Remove(actor);

					team.Members.Add(actor);
					actorTeamMap[actor.ActorID] = team;
					break;
				}
			}
		}

		void UpdateTeamAssemblyAndLaunches(RA2AiRulesConfig rules)
		{
			foreach (var team in activeTeams)
			{
				if (team.Launched)
					continue;

				if (team.IsFull)
				{
					team.Launched = true;
					continue;
				}

				var age = world.WorldTick - team.CreatedTick;

				// Non-Full teams launch once at least half of their TaskForce is ready after PartialLaunchTicks.
				if (!team.TeamType.Full && age >= PartialLaunchTicks && team.Members.Count >= Math.Max(1, team.TotalTargetCount / 2))
				{
					team.Launched = true;
					continue;
				}

				// DissolveUnfilledTeamDelay (5000 ticks): launch whatever we have, or dissolve if empty.
				if (age >= Math.Max(600, rules.DissolveUnfilledTeamDelay) && team.Members.Count > 0)
					team.Launched = true;
			}
		}

		void ProduceMissingTeamUnits(IBot bot, RA2AiRulesConfig rules)
		{
			var pendingTeams = activeTeams
				.Where(t => !t.Launched || t.TeamType.Reinforce)
				.OrderByDescending(t => t.TeamType.Priority)
				.ThenBy(t => t.CreatedTick)
				.ToList();

			if (pendingTeams.Count == 0)
				return;

			var totalMoney = GetTotalMoney();
			if (totalMoney < rules.CreditReserve)
				return;

			foreach (var queueType in CombatQueueTypes)
			{
				var queue = AIUtils.FindQueues(player, queueType).FirstOrDefault(q => q.Enabled);
				if (queue == null || queue.AllQueued().Any())
					continue;

				var buildables = queue.BuildableItems().ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);
				if (buildables.Count == 0)
					continue;

				ActorInfo chosen = null;
				foreach (var team in pendingTeams)
				{
					foreach (var (_, rawId) in team.TaskForce.Units)
					{
						var unitId = ResolveUnitAlias(rawId);
						if (team.MissingCountFor(unitId) <= 0)
							continue;

						if (buildables.TryGetValue(unitId, out var actorInfo) && queue.CanQueue(actorInfo, out _, out _))
						{
							chosen = actorInfo;
							break;
						}
					}

					if (chosen != null)
						break;
				}

				if (chosen != null)
					bot.QueueOrder(Order.StartProduction(queue.Actor, chosen.Name, 1));
			}
		}

		void PruneTeams(RA2AiRulesConfig rules)
		{
			for (var i = activeTeams.Count - 1; i >= 0; i--)
			{
				var team = activeTeams[i];
				for (var m = team.Members.Count - 1; m >= 0; m--)
				{
					var member = team.Members[m];
					if (member == null || member.IsDead || member.Disposed || member.Owner != player)
					{
						if (member != null && actorTeamMap.TryGetValue(member.ActorID, out var mapped) && mapped == team)
							actorTeamMap.Remove(member.ActorID);
						team.Members.RemoveAt(m);
					}
				}

				var expiredEmpty = !team.Launched && team.Members.Count == 0
					&& world.WorldTick - team.CreatedTick >= Math.Max(600, rules.DissolveUnfilledTeamDelay);
				var wipedOut = team.Launched && team.Members.Count == 0;

				if (expiredEmpty || wipedOut)
				{
					if (!string.IsNullOrEmpty(team.TriggerId))
					{
						var trigger = context.Dataset?.Ai.AITriggers.FirstOrDefault(t =>
							string.Equals(t.Id, team.TriggerId, StringComparison.OrdinalIgnoreCase));
						if (trigger != null)
							AdjustTriggerWeight(trigger, team.Succeeded, rules);
					}

					activeTeams.RemoveAt(i);
				}
			}
		}

		HashSet<string> CollectAllBuildableUnitNames()
		{
			var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var queueType in CombatQueueTypes)
			{
				foreach (var queue in AIUtils.FindQueues(player, queueType))
				{
					if (!queue.Enabled)
						continue;
					foreach (var b in queue.BuildableItems())
						set.Add(b.Name);
				}
			}

			return set;
		}

		Dictionary<string, int> CollectOwnedUnitCounts()
		{
			var dict = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
			foreach (var a in world.Actors)
			{
				if (a.Owner != player || a.IsDead || a.Disposed || a.Info.HasTraitInfo<BuildingInfo>())
					continue;

				dict[a.Info.Name] = dict.TryGetValue(a.Info.Name, out var c) ? c + 1 : 1;
			}

			return dict;
		}

		int CountOwnedActorsByName(string name)
		{
			var resolved = ResolveUnitAlias(name);
			var count = 0;
			foreach (var a in world.Actors)
				if (a.Owner == player && !a.IsDead && !a.Disposed && string.Equals(a.Info.Name, resolved, StringComparison.OrdinalIgnoreCase))
					count++;
			return count;
		}

		int CountEnemyActorsByName(string name)
		{
			var resolved = ResolveUnitAlias(name);
			var count = 0;
			foreach (var a in world.Actors)
				if (!a.IsDead && !a.Disposed && player.RelationshipWith(a.Owner) == PlayerRelationship.Enemy
					&& string.Equals(a.Info.Name, resolved, StringComparison.OrdinalIgnoreCase))
					count++;
			return count;
		}

		int CountNeutralActorsByName(string name)
		{
			var resolved = ResolveUnitAlias(name);
			var count = 0;
			foreach (var a in world.Actors)
				if (!a.IsDead && !a.Disposed && a.Owner.NonCombatant
					&& string.Equals(a.Info.Name, resolved, StringComparison.OrdinalIgnoreCase))
					count++;
			return count;
		}

		bool AnyEnemyPowerState(PowerState state)
		{
			foreach (var p in world.Players)
			{
				if (p.WinState != WinState.Undefined || player.RelationshipWith(p) != PlayerRelationship.Enemy)
					continue;

				var pm = p.PlayerActor.TraitOrDefault<PowerManager>();
				if (pm != null && pm.PowerState == state)
					return true;
			}

			return false;
		}

		bool IsMinorSuperweaponNearReady(string orderNameSubstring, double readyFraction)
		{
			if (supportPowerManager == null)
				return false;

			foreach (var kv in supportPowerManager.Powers)
			{
				if (!kv.Key.Contains(orderNameSubstring, StringComparison.OrdinalIgnoreCase))
					continue;

				var sp = kv.Value;
				if (sp.Disabled || sp.TotalTicks <= 0)
					continue;

				var progress = 1.0 - (double)sp.RemainingTicks / sp.TotalTicks;
				if (progress >= readyFraction)
					return true;
			}

			return false;
		}

		int GetTotalMoney() => playerResources != null ? playerResources.Cash + playerResources.Resources : 0;

		public static string ResolveUnitAlias(string rawId)
		{
			if (string.IsNullOrWhiteSpace(rawId))
				return "";

			var lower = rawId.Trim().ToLowerInvariant();
			return lower switch
			{
				"adog" => "dog",
				"sengineer" => "engineer",
				"yengineer" => "yeng",
				_ => lower
			};
		}
	}
}
