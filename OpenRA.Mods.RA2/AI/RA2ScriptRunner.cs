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
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.AI
{
	/// <summary>
	/// Executes RA2 / YR ScriptTypes opcodes for launched teams, handles BaseUnderAttack
	/// defensive mobilization, last-stand AllToHunt, and idle combat unit dispatch.
	/// Replaces OpenRA's generic SquadManagerBotModule.
	/// </summary>
	public sealed class RA2ScriptRunner
	{
		const int ScriptTickInterval = 20;
		const int OrphanSweepInterval = 75;
		const int BaseUnderAttackMemoryTicks = 450; // ~7.2s at 16ms
		const int GatherTimeoutTicks = 500;
		const int LoadWaitTimeoutTicks = 400;
		const int AttackStepTimeoutTicks = 1200;

		readonly World world;
		readonly Player player;
		readonly RA2SkirmishAiModule context;

		int scriptCountdown;
		int orphanSweepCountdown;
		Actor lastBaseAttacker;
		CPos? lastBaseThreatCell;
		int lastBaseAttackedTick = -10000;

		public bool IsBaseUnderAttack => lastBaseThreatCell.HasValue && world.WorldTick - lastBaseAttackedTick <= BaseUnderAttackMemoryTicks;
		public CPos? LastBaseThreatCell => lastBaseThreatCell;

		public RA2ScriptRunner(World world, Player player, RA2SkirmishAiModule context)
		{
			this.world = world;
			this.player = player;
			this.context = context;
			scriptCountdown = 10 + (int)(player.PlayerActor.ActorID % 11);
			orphanSweepCountdown = 60 + (int)(player.PlayerActor.ActorID % 23);
		}

		public void RespondToAttack(IBot bot, Actor self, AttackInfo e)
		{
			if (self.IsDead || self.Owner != player || e.Attacker == null || e.Attacker.IsDead || e.Attacker.Disposed)
				return;

			if (player.RelationshipWith(e.Attacker.Owner) != PlayerRelationship.Enemy)
				return;

			var rules = context.Dataset?.Rules;
			if (rules == null)
				return;

			var isImportant = self.Info.HasTraitInfo<BuildingInfo>()
				|| RA2BaseBuilder.IsStandardHarvester(self.Info, rules)
				|| RA2BaseBuilder.IsMcv(self.Info, rules)
				|| string.Equals(self.Info.Name, "smin", StringComparison.OrdinalIgnoreCase);

			if (!isImportant)
				return;

			var hasPlayableAttacker = IsTargetableInPlayableMap(world, e.Attacker);
			lastBaseAttacker = hasPlayableAttacker ? e.Attacker : null;
			var rawThreatCell = hasPlayableAttacker
				? e.Attacker.Location
				: (self.OccupiesSpace != null ? self.Location : lastBaseThreatCell);
			lastBaseThreatCell = rawThreatCell.HasValue ? ClampToPlayableCell(world, rawThreatCell.Value) : null;
			lastBaseAttackedTick = world.WorldTick;
		}

		public void Tick(IBot bot)
		{
			var dataset = context.Dataset;
			if (dataset == null)
				return;

			var rules = dataset.Rules;

			if (--scriptCountdown <= 0)
			{
				scriptCountdown = ScriptTickInterval;

				if (ShouldTriggerAllToHunt(rules))
				{
					ExecuteAllToHunt(bot, rules);
					return;
				}

				var teams = context.TeamManager?.ActiveTeams;
				if (teams != null)
				{
					foreach (var team in teams)
					{
						if (team.Members.Count == 0)
							continue;

						if (!team.Launched)
						{
							RallyAssemblingTeam(bot, team);
							continue;
						}

						if (team.IsBaseDefense && IsBaseUnderAttack)
						{
							DefendBaseWithTeam(bot, team);
							continue;
						}

						TickLaunchedTeamScript(bot, team, rules);
					}
				}
			}

			if (--orphanSweepCountdown <= 0)
			{
				orphanSweepCountdown = OrphanSweepInterval;
				SweepIdleOrphanCombatUnits(bot, rules);
			}
		}

		void RallyAssemblingTeam(IBot bot, RA2ActiveTeam team)
		{
			var baseBuilder = context.BaseBuilder;
			if (baseBuilder == null || !baseBuilder.HasBaseCenter)
				return;

			var center = baseBuilder.BaseCenter;
			foreach (var member in team.Members)
			{
				if (!member.IsIdle)
					continue;

				if ((member.Location - center).LengthSquared > 100)
					IssueSmartMoveOrder(bot, world, member, center, attackMove: true);
			}
		}

		void DefendBaseWithTeam(IBot bot, RA2ActiveTeam team)
		{
			var targetActor = IsTargetableInPlayableMap(world, lastBaseAttacker)
				? lastBaseAttacker
				: null;
			var targetCell = targetActor?.Location ?? lastBaseThreatCell ?? context.BaseBuilder?.BaseCenter;
			if (!targetCell.HasValue)
				return;

			foreach (var member in team.Members)
			{
				if (member.IsDead || member.Disposed)
					continue;

				// Only re-order idle defenders so moving defenders don't reset their pathfinder every 25 ticks.
				if (!member.IsIdle)
					continue;

				if (targetActor != null && CanActorAttackTarget(member, targetActor))
					IssueSmartAttackOrder(bot, world, member, targetActor);
				else
					IssueSmartMoveOrder(bot, world, member, targetCell.Value, attackMove: true);
			}
		}

		void TickLaunchedTeamScript(IBot bot, RA2ActiveTeam team, RA2AiRulesConfig rules)
		{
			var steps = team.Script?.Steps;
			if (steps == null || steps.Count == 0 || team.ScriptStepIndex >= steps.Count)
			{
				ExecuteFallbackBehavior(bot, team, rules);
				return;
			}

			// Guard against infinite instant loops: at most 4 zero-duration opcodes per tick.
			for (var iter = 0; iter < 4 && team.ScriptStepIndex < steps.Count; iter++)
			{
				var (action, arg) = steps[team.ScriptStepIndex];
				if (team.StepStartedTick == 0)
					team.StepStartedTick = world.WorldTick;

				var done = ExecuteScriptStep(bot, team, action, arg, rules);
				if (!done)
					break;

				if (action == 6)
				{
					// Jump to 1-based step index (clamped safely).
					var targetStep = Math.Clamp(arg - 1, 0, Math.Max(0, steps.Count - 1));
					team.AdvanceStep(targetStep, world.WorldTick);
					break;
				}

				team.AdvanceStep(team.ScriptStepIndex + 1, world.WorldTick);
			}
		}

		bool ExecuteScriptStep(IBot bot, RA2ActiveTeam team, int action, int arg, RA2AiRulesConfig rules)
		{
			var teamCenter = ComputeTeamCenter(team);

			switch (action)
			{
				case 0: // Attack Target Category (0..11)
					return ExecuteAttackCategoryStep(bot, team, arg, teamCenter, rules);

				case 5: // Guard / Wait for N seconds (at 16ms reference timestep: ~60 ticks/sec)
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						var waitTicks = Math.Clamp(arg * 60, 30, 1800);
						team.WaitUntilTick = world.WorldTick + waitTicks;
						IssueAreaGuardOrders(bot, team, teamCenter, rules);
					}

					return world.WorldTick >= team.WaitUntilTick;
				}

				case 6: // Jump to line (handled by caller)
					return true;

				case 8: // Unload Transport
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						var anyTransport = false;
						foreach (var m in team.Members)
						{
							if (m.TraitOrDefault<Cargo>() is { PassengerCount: > 0 })
							{
								anyTransport = true;
								bot.QueueOrder(new Order("Unload", m, false));
							}
						}

						if (!anyTransport)
							return true;
					}

					var stillLoaded = team.Members.Any(m => m.TraitOrDefault<Cargo>() is { PassengerCount: > 0 });
					if (!stillLoaded || world.WorldTick - team.StepStartedTick > 250)
					{
						if (team.TeamType.TransportsReturnOnUnload && context.BaseBuilder != null && context.BaseBuilder.HasBaseCenter)
						{
							var homeCell = ClampToPlayableCell(world, context.BaseBuilder.BaseCenter);
							foreach (var m in team.Members)
								if (m.TraitOrDefault<Cargo>() != null)
									bot.QueueOrder(new Order("Move", m, Target.FromCell(world, homeCell), false));
						}

						return true;
					}

					return false;
				}

				case 9: // Deploy (GI, GGI, Siege Chopper, Desolator, Yuri, MCV)
				{
					foreach (var m in team.Members)
					{
						var deployOrder = ResolveDeployOrder(m.Info);
						if (deployOrder == null)
							continue;

						if (deployOrder == "YrSiegeDeploy")
						{
							var siege = m.TraitOrDefault<YrSiegeChopperDeploy>();
							if (siege != null && !siege.IsDeployed)
								bot.QueueOrder(new Order(deployOrder, m, false));
						}
						else if (deployOrder == "GrantConditionOnDeploy")
						{
							var deploy = m.TraitOrDefault<GrantConditionOnDeploy>();
							if (deploy != null && deploy.DeployState == DeployState.Undeployed)
								bot.QueueOrder(new Order(deployOrder, m, false));
						}
						else
							bot.QueueOrder(new Order(deployOrder, m, false));
					}

					return true;
				}

				case 11: // Assign Mission (1/15=Attack/Hunt, 5/11=Guard/AreaGuard, 10=Harvest)
				{
					if (arg is 1 or 15)
						return ExecuteAttackCategoryStep(bot, team, 1, teamCenter, rules);

					if (!team.StepIssued)
					{
						team.StepIssued = true;
						IssueAreaGuardOrders(bot, team, teamCenter, rules);
						team.WaitUntilTick = world.WorldTick + 360;
					}

					return world.WorldTick >= team.WaitUntilTick;
				}

				case 14: // Load onto Transport
				{
					var transports = team.Members.Where(m => m.TraitOrDefault<Cargo>() != null).ToList();
					if (transports.Count == 0)
						return true;

					if (!team.StepIssued)
					{
						team.StepIssued = true;
						var ti = 0;
						foreach (var m in team.Members)
						{
							if (m.TraitOrDefault<Passenger>() == null || m.TraitOrDefault<Cargo>() != null)
								continue;

							var transport = transports[ti % transports.Count];
							ti++;
							bot.QueueOrder(new Order("EnterTransport", m, Target.FromActor(transport), false));
						}
					}

					return true;
				}

				case 21: // Scatter
				{
					foreach (var m in team.Members)
					{
						if (UsesChronoTeleportMovement(m.Info))
						{
							var warpCell = FindPassableLandNear(world, m.Location, minRadius: 2, maxRadius: 4);
							if (warpCell.HasValue)
								bot.QueueOrder(new Order("PortableChronoTeleport", m, Target.FromCell(world, warpCell.Value), false));
						}
						else
							bot.QueueOrder(new Order("Scatter", m, false));
					}

					return true;
				}

				case 43: // Wait Until Loaded
				{
					var hasTransport = team.Members.Any(m => m.TraitOrDefault<Cargo>() != null);
					if (!hasTransport)
						return true;

					var passengersOutside = team.Members.Any(m => m.TraitOrDefault<Passenger>() != null && m.TraitOrDefault<Cargo>() == null && m.IsInWorld);
					return !passengersOutside || world.WorldTick - team.StepStartedTick > LoadWaitTimeoutTicks;
				}

				case 46: // Attack Specific Building Type: (mode << 16) | buildingTypeIndex
					return ExecuteSpecificBuildingStep(bot, team, arg, teamCenter, rules, moveOnly: false);

				case 47: // Move To Specific Building Type: (mode << 16) | buildingTypeIndex
					return ExecuteSpecificBuildingStep(bot, team, arg, teamCenter, rules, moveOnly: true);

				case 49: // Register AITrigger Success
					team.Succeeded = true;
					return true;

				case 53: // Gather Outside Enemy Base
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepTargetCell = ComputeEnemyStagingPoint(teamCenter, rules);
						if (team.StepTargetCell.HasValue)
							IssueGroupMoveOrAttackMove(bot, team, team.StepTargetCell.Value, attackMove: true);
					}

					if (!team.StepTargetCell.HasValue)
						return true;

					return AreMostMembersNear(team, team.StepTargetCell.Value, 10)
						|| world.WorldTick - team.StepStartedTick > GatherTimeoutTicks;
				}

				case 54: // Gather At Friendly Base
				{
					var baseCenter = context.BaseBuilder != null && context.BaseBuilder.HasBaseCenter
						? context.BaseBuilder.BaseCenter
						: teamCenter;

					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepTargetCell = baseCenter;
						IssueGroupMoveOrAttackMove(bot, team, baseCenter, attackMove: true);
					}

					return AreMostMembersNear(team, baseCenter, 10)
						|| world.WorldTick - team.StepStartedTick > GatherTimeoutTicks;
				}

				case 55: // Iron Curtain on team
				{
					var cast = context.TacticsManager == null || context.TacticsManager.TryCastIronCurtainOnTeam(bot, team);
					return cast || world.WorldTick - team.StepStartedTick > 150;
				}

				case 57: // Chronoshift team to category arg, then attack category arg
				{
					if (!team.StepIssued)
						context.TacticsManager?.TryChronoshiftTeam(bot, team, arg, rules);

					return ExecuteAttackCategoryStep(bot, team, arg, teamCenter, rules);
				}

				case 58: // Move To Friendly Building Type: (mode << 16) | buildingTypeIndex
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						var bName = rules.ResolveBuildingTypeIndex(arg);
						var friendly = FindOwnBuildingByType(bName, teamCenter);
						var dest = friendly?.Location ?? (context.BaseBuilder != null && context.BaseBuilder.HasBaseCenter
							? context.BaseBuilder.BaseCenter
							: teamCenter);
						team.StepTargetCell = dest;
						IssueGroupMoveOrAttackMove(bot, team, dest, attackMove: true);
					}

					if (!team.StepTargetCell.HasValue)
						return true;

					return AreMostMembersNear(team, team.StepTargetCell.Value, 8)
						|| world.WorldTick - team.StepStartedTick > GatherTimeoutTicks;
				}

				case 61: // Yuri Unit Hunter
					return ExecuteAttackCategoryStep(bot, team, 5, teamCenter, rules);

				case 62: // Yuri Enter Bio Reactor (yapowr) or move to guard it
				{
					var reactor = FindOwnBuildingByType("yapowr", teamCenter);
					if (reactor != null)
						IssueGroupMoveOrAttackMove(bot, team, reactor.Location, attackMove: true);
					return true;
				}

				case 63: // Garrison nearby civilian building if available, then proceed
					context.TacticsManager?.TryGarrisonNearbyCivilianBuilding(bot, team);
					return true;

				default:
					return true;
			}
		}

		bool ExecuteAttackCategoryStep(IBot bot, RA2ActiveTeam team, int category, CPos origin, RA2AiRulesConfig rules)
		{
			if (!team.StepIssued || team.StepTargetActor == null || team.StepTargetActor.IsDead || team.StepTargetActor.Disposed)
			{
				var target = FindTargetByCategory(category, origin, rules);
				if (target == null)
					return true;

				team.StepIssued = true;
				team.StepTargetActor = target;
				team.StepTargetCell = target.Location;
				IssueTeamEngagementOrders(bot, team, target, category == 11);
				return false;
			}

			// Re-engage idle members so nobody stalls mid-assault.
			if (team.Members.All(m => m.IsIdle))
			{
				if (team.StepTargetActor != null && !team.StepTargetActor.IsDead && !team.StepTargetActor.Disposed)
					IssueTeamEngagementOrders(bot, team, team.StepTargetActor, category == 11);
				else
					return true;
			}

			return world.WorldTick - team.StepStartedTick > AttackStepTimeoutTicks;
		}

		bool ExecuteSpecificBuildingStep(IBot bot, RA2ActiveTeam team, int rawArg, CPos origin, RA2AiRulesConfig rules, bool moveOnly)
		{
			if (!team.StepIssued)
			{
				var buildingName = rules.ResolveBuildingTypeIndex(rawArg);
				var targetMode = (rawArg >> 16) & 0xFFFF;
				var target = FindEnemyBuildingByType(buildingName, targetMode, origin)
					?? FindTargetByCategory(2, origin, rules);

				if (target == null)
					return true;

				team.StepIssued = true;
				team.StepTargetActor = target;
				team.StepTargetCell = target.Location;

				if (moveOnly)
					IssueMoveOrSpecialistOrder(bot, team, target);
				else
					IssueTeamEngagementOrders(bot, team, target, preferCapture: false);

				return false;
			}

			if (team.StepTargetActor == null || team.StepTargetActor.IsDead || team.StepTargetActor.Disposed
				|| team.StepTargetActor.Owner == player)
				return true;

			if (moveOnly && team.StepTargetCell.HasValue && AreMostMembersNear(team, team.StepTargetCell.Value, 6))
				return true;

			if (team.Members.All(m => m.IsIdle))
				return true;

			return world.WorldTick - team.StepStartedTick > AttackStepTimeoutTicks;
		}

		void ExecuteFallbackBehavior(IBot bot, RA2ActiveTeam team, RA2AiRulesConfig rules)
		{
			if (team.IsBaseDefense)
			{
				var guardCell = context.BaseBuilder != null && context.BaseBuilder.HasBaseCenter
					? context.BaseBuilder.BaseCenter
					: ComputeTeamCenter(team);
				IssueAreaGuardOrders(bot, team, guardCell, rules);
				return;
			}

			var idleMembers = team.Members.Where(m => m.IsIdle).ToList();
			if (idleMembers.Count == 0)
				return;

			var origin = ComputeTeamCenter(team);
			var target = FindTargetByCategory(1, origin, rules);
			if (target == null)
				return;

			foreach (var m in idleMembers)
			{
				if (CanActorAttackTarget(m, target))
					IssueSmartAttackOrder(bot, world, m, target);
				else
					IssueSmartMoveOrder(bot, world, m, target.Location, attackMove: false);
			}
		}

		void IssueTeamEngagementOrders(IBot bot, RA2ActiveTeam team, Actor target, bool preferCapture)
		{
			foreach (var m in team.Members)
			{
				if (m.IsDead || m.Disposed || !m.IsInWorld)
					continue;

				// Engineers capture neutral/enemy buildings instead of standing idle with no weapon.
				if ((preferCapture || !m.Info.HasTraitInfo<AttackBaseInfo>()) && m.Info.HasTraitInfo<CapturesInfo>() && target.Info.HasTraitInfo<CapturableInfo>())
				{
					bot.QueueOrder(new Order("CaptureActor", m, Target.FromActor(target), false));
					continue;
				}

				// Spies infiltrate enemy buildings.
				if (m.Info.HasTraitInfo<InfiltratesInfo>() && target.Info.HasTraitInfo<BuildingInfo>())
				{
					bot.QueueOrder(new Order("Infiltrate", m, Target.FromActor(target), false));
					continue;
				}

				// Transports move close to the target.
				if (m.TraitOrDefault<Cargo>() != null && !m.Info.HasTraitInfo<AttackBaseInfo>())
				{
					bot.QueueOrder(new Order("Move", m, Target.FromCell(world, ClampToPlayableCell(world, target.Location)), false));
					continue;
				}

				if (CanActorAttackTarget(m, target))
					IssueSmartAttackOrder(bot, world, m, target);
				else
					IssueSmartMoveOrder(bot, world, m, target.Location, attackMove: false);
			}
		}

		void IssueMoveOrSpecialistOrder(IBot bot, RA2ActiveTeam team, Actor target)
		{
			foreach (var m in team.Members)
			{
				if (m.IsDead || m.Disposed || !m.IsInWorld)
					continue;

				if (m.Info.HasTraitInfo<CapturesInfo>() && target.Info.HasTraitInfo<CapturableInfo>())
					bot.QueueOrder(new Order("CaptureActor", m, Target.FromActor(target), false));
				else if (m.Info.HasTraitInfo<InfiltratesInfo>() && target.Info.HasTraitInfo<BuildingInfo>())
					bot.QueueOrder(new Order("Infiltrate", m, Target.FromActor(target), false));
				else
					IssueSmartMoveOrder(bot, world, m, target.Location, attackMove: false);
			}
		}

		void IssueGroupMoveOrAttackMove(IBot bot, RA2ActiveTeam team, CPos cell, bool attackMove)
		{
			foreach (var m in team.Members)
			{
				if (m.IsDead || m.Disposed || !m.IsInWorld)
					continue;

				IssueSmartMoveOrder(bot, world, m, cell, attackMove);
			}
		}

		void IssueAreaGuardOrders(IBot bot, RA2ActiveTeam team, CPos center, RA2AiRulesConfig rules)
		{
			foreach (var m in team.Members)
			{
				if (m.IsDead || m.Disposed || !m.IsInWorld || !m.IsIdle)
					continue;

				if ((m.Location - center).LengthSquared > 64)
				{
					IssueSmartMoveOrder(bot, world, m, center, attackMove: true);
				}
				else if (m.Info.HasTraitInfo<GrantConditionOnDeployInfo>() && m.Info.Name is "e1" or "ggi" or "deso")
				{
					// Auto-deploy guarding GIs/GGIs/Desolators (mirrors AIAutoDeployFrameDelay).
					var deploy = m.TraitOrDefault<GrantConditionOnDeploy>();
					if (deploy != null && deploy.DeployState == DeployState.Undeployed)
						bot.QueueOrder(new Order("GrantConditionOnDeploy", m, false));
				}
			}
		}

		bool ShouldTriggerAllToHunt(RA2AiRulesConfig rules)
		{
			var hasBaseOrFactory = false;
			foreach (var a in world.Actors)
			{
				if (a.Owner != player || a.IsDead || a.Disposed)
					continue;

				if (RA2BaseBuilder.IsConstructionYard(a.Info, rules)
					|| RA2BaseBuilder.IsMcv(a.Info, rules)
					|| RA2BaseBuilder.IsBarracks(a.Info, rules)
					|| RA2BaseBuilder.IsWarFactory(a.Info, rules)
					|| RA2BaseBuilder.IsNavalYard(a.Info, rules))
				{
					hasBaseOrFactory = true;
					break;
				}
			}

			return !hasBaseOrFactory;
		}

		void ExecuteAllToHunt(IBot bot, RA2AiRulesConfig rules)
		{
			var origin = context.BaseBuilder != null && context.BaseBuilder.HasBaseCenter
				? context.BaseBuilder.BaseCenter
				: CPos.Zero;
			var target = FindTargetByCategory(1, origin, rules);
			if (target == null)
				return;

			foreach (var a in world.Actors)
			{
				if (a.Owner != player || a.IsDead || a.Disposed || !a.IsIdle)
					continue;

				if (a.Info.HasTraitInfo<BuildingInfo>() || !a.Info.HasTraitInfo<AttackBaseInfo>())
					continue;

				if (RA2BaseBuilder.IsStandardHarvester(a.Info, rules) || string.Equals(a.Info.Name, "smin", StringComparison.OrdinalIgnoreCase))
					continue;

				IssueSmartAttackOrder(bot, world, a, target);
			}
		}

		void SweepIdleOrphanCombatUnits(IBot bot, RA2AiRulesConfig rules)
		{
			// Ultimate AI orchestrates unassigned combat units via staged Deathball waves and Harvester Raid squads.
			if (context.Difficulty.IsUltimate())
				return;

			var assigned = new HashSet<uint>();
			if (context.TeamManager != null)
			{
				foreach (var team in context.TeamManager.ActiveTeams)
					foreach (var m in team.Members)
						assigned.Add(m.ActorID);
			}

			var idleOrphans = new List<Actor>();
			foreach (var a in world.Actors)
			{
				if (a.Owner != player || a.IsDead || a.Disposed || !a.IsIdle || assigned.Contains(a.ActorID))
					continue;

				if (a.Info.HasTraitInfo<BuildingInfo>() || !a.Info.HasTraitInfo<AttackBaseInfo>())
					continue;

				if (RA2BaseBuilder.IsMcv(a.Info, rules)
					|| RA2BaseBuilder.IsStandardHarvester(a.Info, rules)
					|| string.Equals(a.Info.Name, "smin", StringComparison.OrdinalIgnoreCase)
					|| context.UltimateController?.IsReservedGuard(a.ActorID) == true)
					continue;

				idleOrphans.Add(a);
			}

			if (idleOrphans.Count == 0)
				return;

			// If base is under attack, mobilize idle orphans immediately to defend.
			if (IsBaseUnderAttack && lastBaseThreatCell.HasValue)
			{
				foreach (var u in idleOrphans)
					IssueSmartMoveOrder(bot, world, u, lastBaseThreatCell.Value, attackMove: true);

				return;
			}

			// If a sizable group of unassigned units accumulates (e.g. starting units / team survivors), send them to hunt.
			var threshold = context.Difficulty == RA2AiDifficulty.Easy ? 8 : 5;
			if (idleOrphans.Count >= threshold)
			{
				var target = FindTargetByCategory(1, idleOrphans[0].Location, rules);
				if (target != null)
				{
					foreach (var u in idleOrphans)
						IssueSmartAttackOrder(bot, world, u, target);
				}
			}
		}

		static bool HasTraitNamed(ActorInfo info, string traitTypeName)
		{
			if (info == null)
				return false;

			foreach (var ti in info.TraitInfos<TraitInfo>())
			{
				if (ti.GetType().Name == traitTypeName)
					return true;
			}

			return false;
		}

		public static bool SupportsAttackMove(ActorInfo info) =>
			info != null && info.HasTraitInfo<IMoveInfo>() && HasTraitNamed(info, "AttackMoveInfo");

		static bool SupportsAttackMove(Actor a) => SupportsAttackMove(a?.Info);

		public static bool CanDemolishTarget(Actor unit, Actor target)
		{
			if (unit == null || target == null || !HasTraitNamed(unit.Info, "DemolitionInfo"))
				return false;

			foreach (var d in target.TraitsImplementing<IDemolishable>())
			{
				if (d.IsValidTarget(target, unit))
					return true;
			}

			return false;
		}

		public static string ResolveDeployOrder(ActorInfo info)
		{
			if (info == null || HasTraitNamed(info, "KillsSelfInfo"))
				return null;

			if (info.HasTraitInfo<YrSiegeChopperDeployInfo>())
				return "YrSiegeDeploy";

			if (info.HasTraitInfo<GrantTimedConditionOnDeployInfo>())
				return "GrantTimedConditionOnDeploy";

			if (info.HasTraitInfo<TransformsInfo>())
				return "DeployTransform";

			var convInfo = info.TraitInfoOrDefault<AresConvertsToInfo>();
			if (convInfo != null && (!string.IsNullOrWhiteSpace(convInfo.ConvertOnScript) || !string.IsNullOrWhiteSpace(convInfo.ConvertOnDeploy)))
				return AresConvertsTo.DeployOrderName;

			if (info.HasTraitInfo<GrantConditionOnDeployInfo>())
				return "GrantConditionOnDeploy";

			return null;
		}

		public static bool MatchesAttackCategory(ActorInfo info, int category, RA2AiRulesConfig rules)
		{
			var isBuilding = info.HasTraitInfo<BuildingInfo>();
			return category switch
			{
				0 or 1 or 8 => true,
				2 => isBuilding,
				3 => RA2BaseBuilder.IsStandardHarvester(info, rules)
					|| string.Equals(info.Name, "smin", StringComparison.OrdinalIgnoreCase)
					|| RA2BaseBuilder.IsRefinery(info, rules),
				4 => !isBuilding && info.HasTraitInfo<MobileInfo>() && info.TraitInfoOrDefault<MobileInfo>()?.Locomotor == "foot",
				5 => !isBuilding && info.HasTraitInfo<MobileInfo>() && info.TraitInfoOrDefault<MobileInfo>()?.Locomotor != "foot",
				6 => isBuilding && (RA2BaseBuilder.IsWarFactory(info, rules)
					|| RA2BaseBuilder.IsBarracks(info, rules)
					|| RA2BaseBuilder.IsNavalYard(info, rules)
					|| RA2BaseBuilder.IsConstructionYard(info, rules)),
				7 => isBuilding && RA2BaseBuilder.IsBaseDefense(info, rules),
				9 => isBuilding && RA2BaseBuilder.IsPowerPlant(info, rules),
				10 => isBuilding && info.HasTraitInfo<AttackGarrisonedInfo>(),
				11 => isBuilding && rules.NeutralTechBuildings.Contains(info.Name, StringComparer.OrdinalIgnoreCase),
				_ => true
			};
		}

		Actor FindTargetByCategory(int category, CPos origin, RA2AiRulesConfig rules)
		{
			var originPos = world.Map.CenterOfCell(origin);
			Actor best = null;
			var bestDistSq = long.MaxValue;
			Actor fallback = null;
			var fallbackDistSq = long.MaxValue;

			foreach (var a in world.Actors)
			{
				if (!IsTargetableInPlayableMap(world, a))
					continue;

				var isNeutralTech = category == 11 && a.Owner.NonCombatant
					&& rules.NeutralTechBuildings.Contains(a.Info.Name, StringComparer.OrdinalIgnoreCase);

				if (!isNeutralTech)
				{
					if (player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy)
						continue;

					// Ignore invisible/untargetable utility actors.
					if (!a.Info.HasTraitInfo<IHealthInfo>())
						continue;
				}

				var d2 = (a.CenterPosition - originPos).HorizontalLengthSquared;
				if (MatchesAttackCategory(a.Info, category, rules))
				{
					if (d2 < bestDistSq)
					{
						bestDistSq = d2;
						best = a;
					}
				}
				else if (!isNeutralTech && d2 < fallbackDistSq)
				{
					fallbackDistSq = d2;
					fallback = a;
				}
			}

			return best ?? (category == 11 ? null : fallback);
		}

		Actor FindEnemyBuildingByType(string buildingName, int targetMode, CPos origin)
		{
			if (string.IsNullOrEmpty(buildingName))
				return null;

			var originPos = world.Map.CenterOfCell(origin);
			var matches = new List<Actor>();
			foreach (var a in world.Actors)
			{
				if (!IsTargetableInPlayableMap(world, a))
					continue;

				if (player.RelationshipWith(a.Owner) != PlayerRelationship.Enemy && !a.Owner.NonCombatant)
					continue;

				if (string.Equals(a.Info.Name, buildingName, StringComparison.OrdinalIgnoreCase))
					matches.Add(a);
			}

			if (matches.Count == 0)
				return null;

			// Target modes in RA2 op 46/47: 0/1 = least/greatest threat (closest), 2 = closest, 3 = farthest.
			return targetMode == 3
				? matches.MaxBy(a => (a.CenterPosition - originPos).HorizontalLengthSquared)
				: matches.MinBy(a => (a.CenterPosition - originPos).HorizontalLengthSquared);
		}

		Actor FindOwnBuildingByType(string buildingName, CPos origin)
		{
			if (string.IsNullOrEmpty(buildingName))
				return null;

			var originPos = world.Map.CenterOfCell(origin);
			Actor best = null;
			var bestDistSq = long.MaxValue;
			foreach (var a in world.Actors)
			{
				if (a.Owner != player || a.IsDead || a.Disposed || !a.IsInWorld)
					continue;

				if (!string.Equals(a.Info.Name, buildingName, StringComparison.OrdinalIgnoreCase))
					continue;

				var d2 = (a.CenterPosition - originPos).HorizontalLengthSquared;
				if (d2 < bestDistSq)
				{
					bestDistSq = d2;
					best = a;
				}
			}

			return best;
		}

		CPos? ComputeEnemyStagingPoint(CPos origin, RA2AiRulesConfig rules)
		{
			var enemyTarget = FindTargetByCategory(2, origin, rules) ?? FindTargetByCategory(1, origin, rules);
			if (enemyTarget == null)
				return null;

			var safeDist = Math.Clamp(rules.AISafeDistance, 8, 22);
			var baseOrigin = context.BaseBuilder != null && context.BaseBuilder.HasBaseCenter
				? context.BaseBuilder.BaseCenter
				: origin;

			var dx = baseOrigin.X - enemyTarget.Location.X;
			var dy = baseOrigin.Y - enemyTarget.Location.Y;
			var len = Math.Sqrt(dx * dx + dy * dy);
			if (len < 1.0)
				return enemyTarget.Location;

			var sx = enemyTarget.Location.X + (int)Math.Round(dx / len * safeDist);
			var sy = enemyTarget.Location.Y + (int)Math.Round(dy / len * safeDist);
			var candidate = new CPos(sx, sy);

			if (world.Map.ContainsPlayableCell(candidate))
				return candidate;

			return ClampToPlayableCell(world, enemyTarget.Location);
		}

		CPos ComputeTeamCenter(RA2ActiveTeam team)
		{
			if (team.Members.Count == 0)
				return context.BaseBuilder != null && context.BaseBuilder.HasBaseCenter ? context.BaseBuilder.BaseCenter : CPos.Zero;

			long sx = 0, sy = 0;
			foreach (var m in team.Members)
			{
				sx += m.Location.X;
				sy += m.Location.Y;
			}

			return new CPos((int)(sx / team.Members.Count), (int)(sy / team.Members.Count));
		}

		static bool AreMostMembersNear(RA2ActiveTeam team, CPos target, int radius)
		{
			if (team.Members.Count == 0)
				return true;

			var r2 = radius * radius;
			var near = 0;
			foreach (var m in team.Members)
				if ((m.Location - target).LengthSquared <= r2)
					near++;

			return near * 2 >= team.Members.Count;
		}

		public static bool UsesChronoTeleportMovement(ActorInfo info)
		{
			if (info == null)
				return false;

			if (string.Equals(info.Name, "cleg", StringComparison.OrdinalIgnoreCase))
				return true;

			foreach (var ti in info.TraitInfos<TraitInfo>())
			{
				var t = ti.GetType();
				if (t.Name == "PortableChronoInfo")
				{
					var field = t.GetField("TeleportOnMove");
					if (field != null && field.GetValue(ti) is true)
						return true;
				}
			}

			return false;
		}

		public static bool IsTargetableInPlayableMap(World world, Actor actor) =>
			actor != null
			&& !actor.IsDead
			&& !actor.Disposed
			&& actor.IsInWorld
			&& actor.OccupiesSpace != null
			&& world.Map.ContainsPlayableCell(actor.Location);

		/// <summary>
		/// Clamps a projected isometric MPos coordinate strictly inside UsableBounds (pure helper, unit-tested).
		/// Accounts for Map.ContainsPlayableCell's staggered odd-row check: 2 * u + (v &amp; 1) &lt; 2 * Right - 1.
		/// </summary>
		public static (int U, int V) ClampUvToUsableBounds(int u, int v, Primitives.Rectangle usable)
		{
			if (usable.Width <= 0 || usable.Height <= 0)
				return (u, v);

			var maxV = usable.Bottom - 1;
			var clampedV = Math.Clamp(v, usable.Top, maxV);
			var maxU = (clampedV & 1) != 0 ? usable.Right - 2 : usable.Right - 1;
			if (maxU < usable.Left)
				maxU = usable.Left;

			var clampedU = Math.Clamp(u, usable.Left, maxU);
			return (clampedU, clampedV);
		}

		/// <summary>
		/// Guarantees any AI movement destination stays strictly within the playable map bounds so
		/// aircraft and other units are never ordered into unplayable border margins or off-map.
		/// </summary>
		public static CPos ClampToPlayableCell(World world, CPos cell)
		{
			var map = world.Map;
			if (map.ContainsPlayableCell(cell))
				return cell;

			if (map.Grid.Type != MapGridType.RectangularIsometric)
				return map.Clamp(cell);

			var usable = map.UsableBounds;
			if (usable.Width <= 0 || usable.Height <= 0)
				return map.Clamp(cell);

			var uv = cell.ToMPos(map);
			var (u, v) = ClampUvToUsableBounds(uv.U, uv.V, usable);
			var candidate = new MPos(u, v).ToCPos(map);
			if (map.ContainsPlayableCell(candidate))
				return candidate;

			// Near the top edge, high terrain/ramps shift the playable check downward by Height[uv] (+1 on ramps).
			// Step V inward toward the vertical center until ContainsPlayableCell accepts the cell.
			var centerV = usable.Top + usable.Height / 2;
			var stepV = v <= centerV ? 1 : -1;
			for (var i = 1; i <= map.Grid.MaximumTerrainHeight + 6; i++)
			{
				var testV = Math.Clamp(v + stepV * i, usable.Top, usable.Bottom - 1);
				var (tu, tv) = ClampUvToUsableBounds(u, testV, usable);
				var stepped = new MPos(tu, tv).ToCPos(map);
				if (map.ContainsPlayableCell(stepped))
					return stepped;
			}

			foreach (var nearby in map.FindTilesInCircle(candidate, 6))
				if (map.ContainsPlayableCell(nearby))
					return nearby;

			return new MPos(usable.Left + usable.Width / 2, centerV).ToCPos(map);
		}

		public static void IssueSmartMoveOrder(IBot bot, World world, Actor unit, CPos cell, bool attackMove)
		{
			cell = ClampToPlayableCell(world, cell);

			if (UsesChronoTeleportMovement(unit.Info))
			{
				if ((unit.Location - cell).LengthSquared <= 4)
					return;

				var warpCell = FindPassableLandNear(world, cell) ?? cell;
				bot.QueueOrder(new Order("PortableChronoTeleport", unit, Target.FromCell(world, warpCell), false));
				return;
			}

			if (unit.Info.HasTraitInfo<AircraftInfo>())
			{
				bot.QueueOrder(new Order("Move", unit, Target.FromCell(world, cell), false));
				return;
			}

			var orderName = attackMove && SupportsAttackMove(unit) ? "AttackMove" : "Move";
			bot.QueueOrder(new Order(orderName, unit, Target.FromCell(world, cell), false));
		}

		public static int GetChronoAttackRangeCells(Actor unit, bool wantsC4)
		{
			if (wantsC4)
				return 1;

			var maxRangeCells = 0;
			if (unit != null)
			{
				foreach (var arm in unit.TraitsImplementing<Armament>())
				{
					if (arm.IsTraitDisabled)
						continue;
					var cells = arm.MaxRange().Length / 1024;
					if (cells > maxRangeCells)
						maxRangeCells = cells;
				}
			}

			return Math.Max(1, maxRangeCells);
		}

		public static void IssueSmartAttackOrder(IBot bot, World world, Actor unit, Actor target)
		{
			if (!IsTargetableInPlayableMap(world, target))
				return;

			var targetCell = ClampToPlayableCell(world, target.Location);
			var wantsC4 = CanDemolishTarget(unit, target);
			var attackOrder = wantsC4 ? "C4" : "Attack";

			if (UsesChronoTeleportMovement(unit.Info))
			{
				// Chrono units (cleg, ccomand, civan) MUST teleport into weapon/C4 range instead of walking on foot!
				var rangeCells = GetChronoAttackRangeCells(unit, wantsC4);
				var maxEngageDistSq = rangeCells * rangeCells;
				if ((unit.Location - targetCell).LengthSquared > maxEngageDistSq)
				{
					var maxWarpRadius = Math.Clamp(rangeCells, 1, 4);
					var warpCell = FindPassableLandNear(world, targetCell, minRadius: 1, maxRadius: maxWarpRadius);
					if (warpCell.HasValue)
					{
						bot.QueueOrder(new Order("PortableChronoTeleport", unit, Target.FromCell(world, warpCell.Value), false));
						bot.QueueOrder(new Order(attackOrder, unit, Target.FromActor(target), true));
						return;
					}
				}

				bot.QueueOrder(new Order(attackOrder, unit, Target.FromActor(target), false));
				return;
			}

			if (wantsC4)
			{
				bot.QueueOrder(new Order("C4", unit, Target.FromActor(target), false));
				return;
			}

			if (unit.Info.HasTraitInfo<AircraftInfo>() || !SupportsAttackMove(unit.Info))
			{
				if (CanActorAttackTarget(unit, target))
					bot.QueueOrder(new Order("Attack", unit, Target.FromActor(target), false));
				else
					bot.QueueOrder(new Order("Move", unit, Target.FromCell(world, targetCell), false));
				return;
			}

			bot.QueueOrder(new Order("AttackMove", unit, Target.FromCell(world, targetCell), false));
		}

		static CPos? FindPassableLandNear(World world, CPos origin, int minRadius = 0, int maxRadius = 4)
		{
			if (minRadius == 0 && world.Map.ContainsPlayableCell(origin))
			{
				var t0 = world.Map.GetTerrainInfo(origin).Type;
				if (t0 is not ("Water" or "Cliff" or "Rock" or "Impassable"))
					return origin;
			}

			foreach (var cell in world.Map.FindTilesInAnnulus(origin, Math.Max(1, minRadius), maxRadius))
			{
				if (!world.Map.ContainsPlayableCell(cell))
					continue;
				var terrain = world.Map.GetTerrainInfo(cell).Type;
				if (terrain is not ("Water" or "Cliff" or "Rock" or "Impassable"))
					return cell;
			}

			return null;
		}

		static bool CanActorAttackTarget(Actor attacker, Actor target)
		{
			if (CanDemolishTarget(attacker, target))
				return true;

			if (!attacker.Info.HasTraitInfo<AttackBaseInfo>())
				return false;

			var targetTargetables = target.GetEnabledTargetTypes();
			if (targetTargetables.IsEmpty)
				return false;

			foreach (var arm in attacker.TraitsImplementing<Armament>())
			{
				if (arm.IsTraitDisabled)
					continue;
				if (arm.Weapon.IsValidTarget(targetTargetables))
					return true;
			}

			return false;
		}
	}
}
