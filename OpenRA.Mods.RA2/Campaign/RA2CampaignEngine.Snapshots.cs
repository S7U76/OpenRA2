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
using System.Text;
using OpenRA.Activities;
using OpenRA.Effects;
using OpenRA.Graphics;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Traits.Render;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Mods.RA2.AI;
using OpenRA.Mods.RA2.Effects;
using OpenRA.Mods.RA2.Traits.AresPhobos;
using OpenRA.Primitives;
using OpenRA.Traits;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Campaign
{
	public sealed partial class RA2CampaignEngine
	{
		void TickAITriggers()
		{
			if (data.AITriggers.Count == 0)
				return;

			// Scale classic TeamDelays (15Hz/25Hz scale) to current simulation rate so 16ms campaigns don't spawn 4x too fast.
			var rawDelay = data.TeamDelays[(int)Difficulty];
			var delay = Math.Max(300, rawDelay * TicksPerCampaignSecond / 25);

			foreach (var kv in playersByHouseIndex)
			{
				var aiPlayer = kv.Value;
				if (aiPlayer == HumanPlayer || aiPlayer.NonCombatant)
					continue;
				if (!productionEnabledHouses.Contains(aiPlayer) && !autoCreateEnabledHouses.Contains(aiPlayer))
					continue;
				if (aiNextTeamTick.TryGetValue(aiPlayer, out var nextTick) && currentTick < nextTick)
					continue;

				aiNextTeamTick[aiPlayer] = currentTick + delay;

				if (CountHouseMobileAndAir(aiPlayer) >= MaxAiHouseMobileUnits)
					continue;

				var eligible = new List<CampaignAITriggerData>();
				var totalWeight = 0f;
				foreach (var ait in data.AITriggers)
				{
					if (!ait.Enabled || !IsDifficultyAllowed(ait.Easy, ait.Normal, ait.Hard))
						continue;

					if (!DoesAITriggerMatchPlayer(aiPlayer, ait))
						continue;

					if (ait.TechLevel > 0 && houseDataByPlayer.TryGetValue(aiPlayer, out var aiHd) && aiHd.TechLevel < ait.TechLevel)
						continue;

					if (!EvaluateAITriggerCondition(aiPlayer, ait))
						continue;

					if (!data.TeamTypes.TryGetValue(ait.Team1Id, out var tt))
						continue;

					if (teamTypeActiveCount.GetValueOrDefault(tt.Id) >= Math.Max(1, tt.Max))
						continue;

					// Enforce TeamType.Max against still-living AI-spawned members even after short scripts
					// (e.g. Base Defense 11,11 -> 49,0 or Garrison 64,0) finish and disband their ActiveTeam.
					if (data.TaskForces.TryGetValue(tt.TaskForceId, out var tfCheck))
					{
						var tfSize = 0;
						foreach (var entry in tfCheck.Entries)
							tfSize += Math.Max(0, entry.Count);
						if (tfSize > 0 && CountLivingAISpawnedForTeamType(tt.Id) >= Math.Max(1, tt.Max) * tfSize)
							continue;
					}

					eligible.Add(ait);
					totalWeight += Math.Max(1f, ait.Weight);
				}

				if (eligible.Count == 0)
					continue;

				var roll = world.SharedRandom.Next((int)Math.Max(1, totalWeight));
				CampaignAITriggerData chosen = eligible[0];
				var acc = 0f;
				foreach (var e in eligible)
				{
					acc += Math.Max(1f, e.Weight);
					if (roll < acc)
					{
						chosen = e;
						break;
					}
				}

				// Pick a real ProductionInfo factory owned by aiPlayer matching the TaskForce (infantry/vehicle/naval/air).
				var factory = FindProductionFactoryForTeam(aiPlayer, chosen);
				if (factory != null)
				{
					SpawnAITeamAtFactory(chosen.Team1Id, factory);
					if (!string.IsNullOrEmpty(chosen.Team2Id))
						SpawnAITeamAtFactory(chosen.Team2Id, factory);
				}
			}
		}

		bool DoesAITriggerMatchPlayer(Player aiPlayer, CampaignAITriggerData ait)
		{
			if (!string.IsNullOrEmpty(ait.OwnerHouse) &&
				!ait.OwnerHouse.Equals("<all>", StringComparison.OrdinalIgnoreCase))
				return ResolvePlayer(ait.OwnerHouse) == aiPlayer;

			if (ait.Side <= 0)
				return true;

			var side = aiPlayer.Faction.Side ?? "";
			return ait.Side switch
			{
				1 => side.Equals("Allies", StringComparison.OrdinalIgnoreCase),
				2 => side.Equals("Soviets", StringComparison.OrdinalIgnoreCase),
				3 => side.Equals("Yuri", StringComparison.OrdinalIgnoreCase),
				_ => true
			};
		}

		int CountLivingAISpawnedForTeamType(string teamTypeId)
		{
			if (!aiSpawnedActorsByTeamType.TryGetValue(teamTypeId, out var list) || list.Count == 0)
				return 0;

			list.RemoveAll(a => a == null || a.IsDead || a.Disposed || !a.IsInWorld);
			return list.Count;
		}

		Actor FindProductionFactoryForTeam(Player aiPlayer, CampaignAITriggerData ait)
		{
			// For owner-condition triggers where ConditionObject itself is a ProductionInfo factory (e.g. YABRCK/YAWEAP), prefer it.
			if (ait.ConditionType == 1 && !string.IsNullOrEmpty(ait.ConditionObject))
			{
				var direct = world.Actors.FirstOrDefault(a =>
					!a.IsDead && a.IsInWorld && a.Owner == aiPlayer &&
					a.Info.HasTraitInfo<ProductionInfo>() &&
					a.Info.Name.Equals(ait.ConditionObject, StringComparison.OrdinalIgnoreCase));
				if (direct != null)
					return direct;
			}

			var wantsInfantry = false;
			var wantsVehicle = false;
			var wantsNaval = false;
			var wantsAir = false;
			if (data.TeamTypes.TryGetValue(ait.Team1Id, out var tt) &&
				data.TaskForces.TryGetValue(tt.TaskForceId, out var tf))
			{
				foreach (var entry in tf.Entries)
				{
					if (!world.Map.Rules.Actors.TryGetValue(entry.ActorType, out var ai))
						continue;
					if (ai.HasTraitInfo<AircraftInfo>())
						wantsAir = true;
					else if (ai.HasTraitInfo<WithInfantryBodyInfo>())
						wantsInfantry = true;
					else if (ai.TraitInfoOrDefault<MobileInfo>() is { } mi && IsNavalLocomotor(mi.Locomotor))
						wantsNaval = true;
					else if (ai.HasTraitInfo<MobileInfo>())
						wantsVehicle = true;
				}
			}

			Actor fallback = null;
			foreach (var a in world.Actors)
			{
				if (a.IsDead || !a.IsInWorld || a.Owner != aiPlayer || !a.Info.HasTraitInfo<ProductionInfo>())
					continue;

				fallback ??= a;
				var prod = a.Info.TraitInfoOrDefault<ProductionInfo>();
				if (prod == null)
					continue;

				if (wantsAir && prod.Produces.Any(p => p.Equals("Aircraft", StringComparison.OrdinalIgnoreCase)))
					return a;
				if (wantsNaval && prod.Produces.Any(p => p.Equals("Ship", StringComparison.OrdinalIgnoreCase)))
					return a;
				if (wantsVehicle && prod.Produces.Any(p => p.Equals("Vehicle", StringComparison.OrdinalIgnoreCase)))
					return a;
				if (wantsInfantry && !wantsVehicle && !wantsNaval && !wantsAir && prod.Produces.Any(p => p.Equals("Infantry", StringComparison.OrdinalIgnoreCase)))
					return a;
			}

			return fallback;
		}

		static bool IsConstructionYardType(string actorType)
		{
			return actorType.Equals("gacnst", StringComparison.OrdinalIgnoreCase) ||
				actorType.Equals("nacnst", StringComparison.OrdinalIgnoreCase) ||
				actorType.Equals("yacnst", StringComparison.OrdinalIgnoreCase);
		}

		int GetBaseNodeBuildDelay()
		{
			var baseTicks = Difficulty switch
			{
				CampaignDifficulty.Easy => 350,
				CampaignDifficulty.Hard => 180,
				_ => 250
			};
			return Math.Max(100, baseTicks * TicksPerCampaignSecond / 25);
		}

		void TickBaseNodeProduction()
		{
			if (currentTick % 25 != 0)
				return;

			var baseDelay = GetBaseNodeBuildDelay();
			foreach (var kv in playersByHouseIndex)
			{
				var aiPlayer = kv.Value;
				if (aiPlayer == HumanPlayer || aiPlayer.NonCombatant)
					continue;
				if (!houseDataByPlayer.TryGetValue(aiPlayer, out var hd) || hd.BaseNodes.Count == 0)
					continue;

				var startedWithCy = housesStartedWithConYard.Contains(aiPlayer);
				var productionActive = productionEnabledHouses.Contains(aiPlayer) ||
					(startedWithCy && autoCreateEnabledHouses.Contains(aiPlayer));
				if (!productionActive)
					continue;

				if (aiNextBaseNodeTick.TryGetValue(aiPlayer, out var nextTick) && currentTick < nextTick)
					continue;

				if (startedWithCy)
				{
					var hasLivingCy = world.Actors.Any(a =>
						!a.IsDead && a.IsInWorld && a.Owner == aiPlayer && IsConstructionYardType(a.Info.Name));
					if (!hasLivingCy)
						continue;
				}

				var res = aiPlayer.PlayerActor.TraitOrDefault<PlayerResources>();
				foreach (var node in hd.BaseNodes)
				{
					if (!world.Map.Rules.Actors.TryGetValue(node.ActorType, out var bAi))
						continue;

					var bi = bAi.TraitInfoOrDefault<BuildingInfo>();
					if (bi == null || !world.Map.Contains(node.Cell))
						continue;

					// Skip if this house already has this building at/near this BaseNode
					var alreadyBuilt = world.Actors.Any(a =>
						!a.IsDead && a.IsInWorld && a.Owner == aiPlayer &&
						a.Info.Name.Equals(node.ActorType, StringComparison.OrdinalIgnoreCase) &&
						(a.Location - node.Cell).LengthSquared <= 4);
					if (alreadyBuilt)
						continue;

					// Skip if another building occupies the footprint
					var blocked = false;
					foreach (var c in bi.Tiles(node.Cell))
					{
						if (!world.Map.Contains(c))
						{
							blocked = true;
							break;
						}

						if (world.ActorMap.GetActorsAt(c).Any(a => !a.IsDead && a.IsInWorld && a.Info.HasTraitInfo<BuildingInfo>()))
						{
							blocked = true;
							break;
						}
					}

					if (blocked)
						continue;

					var cost = bAi.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
					if (startedWithCy && res != null && cost > 0)
					{
						if (!res.TakeCash(cost))
							continue;
					}

					CreateCampaignActor(aiPlayer, node.ActorType, node.Cell, addToWorld: true);
					aiNextBaseNodeTick[aiPlayer] = currentTick + baseDelay;
					break;
				}
			}
		}

		bool EvaluateAITriggerCondition(Player owner, CampaignAITriggerData ait)
		{
			switch (ait.ConditionType)
			{
				case -1:
					return true;

				case 0: // Enemy owns ConditionObject
					if (string.IsNullOrEmpty(ait.ConditionObject) || HumanPlayer == null)
						return false;
					return CompareCount(CountLivingActorOfType(HumanPlayer, ait.ConditionObject), ait.ComparatorOp, ait.ComparatorCount);

				case 1: // Owner owns ConditionObject
					if (string.IsNullOrEmpty(ait.ConditionObject))
						return false;
					return CompareCount(CountLivingActorOfType(owner, ait.ConditionObject), ait.ComparatorOp, ait.ComparatorCount);

				case 2: // Enemy Yellow/Low Power
				{
					var pm = HumanPlayer?.PlayerActor.TraitOrDefault<PowerManager>();
					return pm != null && pm.PowerState != PowerState.Normal;
				}

				case 3: // Enemy Red/Critical Power
				{
					var pm = HumanPlayer?.PlayerActor.TraitOrDefault<PowerManager>();
					return pm != null && pm.PowerState == PowerState.Critical;
				}

				case 4: // Enemy Money compares to ComparatorCount
				{
					var res = HumanPlayer?.PlayerActor.TraitOrDefault<PlayerResources>();
					return res != null && CompareCount(res.Cash + res.Resources, ait.ComparatorOp, ait.ComparatorCount);
				}

				case 5: // Owner Iron Curtain Ready
				{
					var spm = owner.PlayerActor.TraitOrDefault<SupportPowerManager>();
					return spm != null && spm.Powers.Values.Any(p => p.Ready && p.Key.Contains("IronCurtain", StringComparison.OrdinalIgnoreCase));
				}

				case 6: // Owner Chronosphere Ready
				{
					var spm = owner.PlayerActor.TraitOrDefault<SupportPowerManager>();
					return spm != null && spm.Powers.Values.Any(p => p.Ready && p.Key.Contains("Chrono", StringComparison.OrdinalIgnoreCase));
				}

				case 7: // Neutral owns ConditionObject
				{
					if (string.IsNullOrEmpty(ait.ConditionObject))
						return false;
					var neutral = world.Players.FirstOrDefault(p => p.InternalName.Equals("Neutral", StringComparison.OrdinalIgnoreCase));
					return neutral != null && CompareCount(CountLivingActorOfType(neutral, ait.ConditionObject), ait.ComparatorOp, ait.ComparatorCount);
				}

				default:
					return false;
			}
		}

		static bool CompareCount(int actual, int op, int target)
		{
			return op switch
			{
				0 => actual < target,
				1 => actual <= target,
				2 => actual == target,
				3 => actual >= target,
				4 => actual > target,
				5 => actual != target,
				_ => actual >= target
			};
		}

		void SpawnAITeamAtFactory(string teamTypeId, Actor factory)
		{
			if (!data.TeamTypes.TryGetValue(teamTypeId, out var tt) || !data.TaskForces.TryGetValue(tt.TaskForceId, out var tf))
				return;

			var owner = factory.Owner;
			var spawnOrigin = factory.Location + new CVec(1, 2);
			var team = new ActiveTeam
			{
				Id = nextTeamId++,
				TeamType = tt,
				Script = data.Scripts.TryGetValue(tt.ScriptId, out var sc) ? sc : null,
				Owner = owner,
				StepIndex = 0,
				StepStartedTick = currentTick
			};

			var idx = 0;
			foreach (var entry in tf.Entries)
			{
				for (var i = 0; i < entry.Count; i++)
				{
					var cell = FindNearbySpawnCell(spawnOrigin, entry.ActorType, idx++);
					var actor = CreateCampaignActor(owner, entry.ActorType, cell, addToWorld: true);
					if (actor != null)
						team.Members.Add(actor);
				}
			}

			if (team.Members.Count > 0)
			{
				activeTeams.Add(team);
				teamTypeActiveCount[tt.Id] = teamTypeActiveCount.GetValueOrDefault(tt.Id) + 1;
				if (!aiSpawnedActorsByTeamType.TryGetValue(tt.Id, out var spawnedList))
				{
					spawnedList = new List<Actor>();
					aiSpawnedActorsByTeamType[tt.Id] = spawnedList;
				}

				spawnedList.AddRange(team.Members);
				actorCountsDirty = true;
			}
		}

		void OrderActorAttackMoveTo(Actor actor, CPos cell)
		{
			if (actor.Info.HasTraitInfo<AircraftInfo>() || RA2ScriptRunner.UsesChronoTeleportMovement(actor.Info))
			{
				OrderActorMoveTo(actor, cell);
				return;
			}

			var mobile = actor.TraitOrDefault<Mobile>();
			if (mobile != null && actor.Info.HasTraitInfo<AttackBaseInfo>())
			{
				var dest = world.Map.ContainsPlayableCell(cell)
					? cell
					: FindNearestPlayableCell(cell, mobile, 12);
				if (!world.Map.ContainsPlayableCell(actor.Location))
				{
					OrderActorMoveTo(actor, dest);
					return;
				}

				actor.QueueActivity(false, new AttackMoveActivity(actor, () => mobile.MoveTo(dest, 2)));
				return;
			}

			OrderActorMoveTo(actor, cell);
		}

		static string cachedArtMoviesModId;

		static List<string> GetArtMoviesTable()
		{
			var modId = Game.ModData?.Manifest.Id ?? "";
			if (cachedArtMovies != null && cachedArtMoviesModId == modId)
				return cachedArtMovies;

			var list = new List<string>();
			try
			{
				var fs = Game.ModData?.DefaultFileSystem;
				System.IO.Stream stream = null;
				if (fs != null)
				{
					if (modId.Equals("yr", StringComparison.OrdinalIgnoreCase))
						fs.TryOpen("artmd.ini", out stream);
					if (stream == null)
						fs.TryOpen("art.ini", out stream);
				}

				if (stream != null)
				{
					using (stream)
					using (var reader = new System.IO.StreamReader(stream))
					{
						var inMovies = false;
						string rawLine;
						while ((rawLine = reader.ReadLine()) != null)
						{
							var semi = rawLine.IndexOf(';');
							var line = (semi >= 0 ? rawLine.Substring(0, semi) : rawLine).Trim();
							if (line.Length == 0)
								continue;

							if (line[0] == '[' && line[^1] == ']')
							{
								if (inMovies)
									break;

								inMovies = line.Equals("[Movies]", StringComparison.OrdinalIgnoreCase);
								continue;
							}

							if (!inMovies)
								continue;

							var eq = line.IndexOf('=');
							if (eq <= 0)
								continue;

							var val = line.Substring(eq + 1).Trim();
							if (!string.IsNullOrEmpty(val))
								list.Add(val);
						}
					}
				}
			}
			catch
			{
				// Ignore missing art.ini in minimal test environments
			}

			cachedArtMovies = list;
			cachedArtMoviesModId = modId;
			return cachedArtMovies;
		}

		static string ResolveMovieName(int movieIndex, string rawParam)
		{
			var table = GetArtMoviesTable();
			if (movieIndex >= 0 && movieIndex < table.Count)
				return table[movieIndex];

			if (!string.IsNullOrWhiteSpace(rawParam) &&
				!int.TryParse(rawParam.Trim(), out _) &&
				!rawParam.Trim().Equals("none", StringComparison.OrdinalIgnoreCase) &&
				!rawParam.Trim().Equals("<none>", StringComparison.OrdinalIgnoreCase))
				return rawParam.Trim();

			return null;
		}

		void QueueSafeHunt(Actor actor)
		{
			if (actor == null || actor.IsDead || !actor.IsInWorld)
				return;

			if (!actor.Info.HasTraitInfo<IMoveInfo>())
				return;

			var atks = actor.TraitsImplementing<AttackBase>().ToArray();
			if (atks.Length == 1)
			{
				// Preserve any in-progress off-map CampaignEntryDrag, and smoothly drag stranded off-playable-bounds
				// units (e.g. elevated northern border units like yr-soviet-03 init#1345) onto a playable cell first
				// so PathFinder can actually route them into the map instead of stranding them off-screen.
				if (IsActorEnteringFromOffMap(actor))
				{
					actor.QueueActivity(true, new Hunt(actor));
					return;
				}

				if (!world.Map.ContainsPlayableCell(actor.Location) && actor.TraitOrDefault<Mobile>() is { } mobile)
				{
					var entry = FindNearestPlayableEntryCell(actor.Location, actor.Location, mobile);
					if (entry.HasValue)
					{
						var endPos = world.Map.CenterOfCell(entry.Value);
						actor.QueueActivity(false, new CampaignEntryDrag(mobile, entry.Value, endPos));
						actor.QueueActivity(true, new Hunt(actor));
						return;
					}
				}

				actor.QueueActivity(false, new Hunt(actor));
				return;
			}

			if (atks.Length > 1)
			{
				var target = FindBestTargetNearCell(actor.Owner, actor.Location, 256);
				if (target != null)
					OrderActorAttackOrMove(actor, target);
			}
		}

		void OrderHouseAllToHunt(Player house)
		{
			foreach (var a in world.Actors)
			{
				if (a.IsDead || !a.IsInWorld || a.Owner != house)
					continue;
				WakeActor(a);
				if (a.Info.HasTraitInfo<AttackBaseInfo>() && a.Info.HasTraitInfo<IMoveInfo>())
					QueueSafeHunt(a);
			}
		}

		void EnsureActorCountsFresh()
		{
			if (!actorCountsDirty && actorCountsRefreshTick >= 0 && currentTick - actorCountsRefreshTick < 30)
				return;

			actorCountsDirty = false;
			actorCountsRefreshTick = currentTick;

			cachedHouseFactories.Clear();
			cachedHouseBuildings.Clear();
			cachedHouseNavalUnits.Clear();
			cachedHouseLandUnits.Clear();
			cachedHouseMobileAndAir.Clear();
			cachedOwnerActorTypes.Clear();
			cachedGlobalActorTypes.Clear();
			cachedOwnerActorTypeCounts.Clear();
			cachedGlobalActorTypeCounts.Clear();

			void CountActor(Actor a, bool checkCargo)
			{
				if (a.IsDead)
					return;

				var owner = GetEffectiveOwner(a);
				var typeName = a.Info.Name.ToLowerInvariant();
				cachedGlobalActorTypes.Add(typeName);
				cachedGlobalActorTypeCounts[typeName] = cachedGlobalActorTypeCounts.GetValueOrDefault(typeName) + 1;
				if (owner != null)
				{
					cachedOwnerActorTypes.Add((owner, typeName));
					cachedOwnerActorTypeCounts[(owner, typeName)] = cachedOwnerActorTypeCounts.GetValueOrDefault((owner, typeName)) + 1;
				}

				if (owner == null)
					return;

				var hasHealth = a.Info.HasTraitInfo<IHealthInfo>();
				if (a.Info.HasTraitInfo<BuildingInfo>())
				{
					if (a.Info.HasTraitInfo<ProductionInfo>())
						cachedHouseFactories[owner] = cachedHouseFactories.GetValueOrDefault(owner) + 1;
					if (hasHealth && a.Info.HasTraitInfo<MustBeDestroyedInfo>())
						cachedHouseBuildings[owner] = cachedHouseBuildings.GetValueOrDefault(owner) + 1;
				}

				var hasMobile = a.Info.HasTraitInfo<MobileInfo>();
				var hasAir = a.Info.HasTraitInfo<AircraftInfo>();
				if (hasHealth)
				{
					if (hasMobile || hasAir)
						cachedHouseMobileAndAir[owner] = cachedHouseMobileAndAir.GetValueOrDefault(owner) + 1;
					if (hasMobile)
					{
						if (IsNavalActor(a))
							cachedHouseNavalUnits[owner] = cachedHouseNavalUnits.GetValueOrDefault(owner) + 1;
						else
							cachedHouseLandUnits[owner] = cachedHouseLandUnits.GetValueOrDefault(owner) + 1;
					}
				}

				if (checkCargo && a.Info.HasTraitInfo<CargoInfo>())
				{
					var cargo = a.TraitOrDefault<Cargo>();
					if (cargo != null && !cargo.IsEmpty())
					{
						foreach (var p in cargo.Passengers)
						{
							if (p == null || p.IsDead || p.Owner == null || !p.Info.HasTraitInfo<IHealthInfo>())
								continue;

							var pOwner = p.Owner;
							var pType = p.Info.Name.ToLowerInvariant();
							cachedGlobalActorTypes.Add(pType);
							cachedGlobalActorTypeCounts[pType] = cachedGlobalActorTypeCounts.GetValueOrDefault(pType) + 1;
							cachedOwnerActorTypes.Add((pOwner, pType));
							cachedOwnerActorTypeCounts[(pOwner, pType)] = cachedOwnerActorTypeCounts.GetValueOrDefault((pOwner, pType)) + 1;

							cachedHouseMobileAndAir[pOwner] = cachedHouseMobileAndAir.GetValueOrDefault(pOwner) + 1;
							if (p.Info.HasTraitInfo<MobileInfo>() && !IsNavalActor(p))
								cachedHouseLandUnits[pOwner] = cachedHouseLandUnits.GetValueOrDefault(pOwner) + 1;
						}
					}
				}
			}

			foreach (var a in world.Actors)
				if (a.IsInWorld)
					CountActor(a, checkCargo: true);

			foreach (var a in pendingAddedActors)
				if (a != null && !a.IsDead && !a.Disposed && !a.IsInWorld)
					CountActor(a, checkCargo: false);

			foreach (var a in stagedOffMapActors)
				CountActor(a, checkCargo: false);
		}

		int CountHouseFactories(Player player)
		{
			if (player == null)
				return 0;
			EnsureActorCountsFresh();
			return cachedHouseFactories.GetValueOrDefault(player);
		}

		int CountHouseBuildings(Player player)
		{
			if (player == null)
				return 0;
			EnsureActorCountsFresh();
			return cachedHouseBuildings.GetValueOrDefault(player);
		}

		string FindTagForTrigger(string triggerId)
		{
			foreach (var kv in data.Tags)
				if (kv.Value.TriggerId.Equals(triggerId, StringComparison.OrdinalIgnoreCase))
					return kv.Key;
			return null;
		}

		static bool IsNavalLocomotor(string loco)
		{
			if (string.IsNullOrEmpty(loco))
				return false;

			return loco.Equals("naval", StringComparison.OrdinalIgnoreCase) ||
				loco.Equals("naval_small", StringComparison.OrdinalIgnoreCase) ||
				loco.Equals("sub", StringComparison.OrdinalIgnoreCase) ||
				loco.Equals("lcraft", StringComparison.OrdinalIgnoreCase) ||
				loco.Equals("lcraft_heavy", StringComparison.OrdinalIgnoreCase);
		}

		static bool IsNavalActor(Actor a)
		{
			var mi = a.Info.TraitInfoOrDefault<MobileInfo>();
			return mi != null && IsNavalLocomotor(mi.Locomotor);
		}

		int CountHouseNavalUnits(Player player)
		{
			if (player == null)
				return 0;
			EnsureActorCountsFresh();
			return cachedHouseNavalUnits.GetValueOrDefault(player);
		}

		int CountHouseLandUnits(Player player)
		{
			if (player == null)
				return 0;
			EnsureActorCountsFresh();
			return cachedHouseLandUnits.GetValueOrDefault(player);
		}

		int CountHouseMobileAndAir(Player player)
		{
			if (player == null)
				return 0;
			EnsureActorCountsFresh();
			return cachedHouseMobileAndAir.GetValueOrDefault(player);
		}

		bool HasLivingActorOfType(Player owner, string actorType)
		{
			if (string.IsNullOrEmpty(actorType))
				return false;
			EnsureActorCountsFresh();
			var key = actorType.ToLowerInvariant();
			return owner != null
				? cachedOwnerActorTypes.Contains((owner, key))
				: cachedGlobalActorTypes.Contains(key);
		}

		int CountLivingActorOfType(Player owner, string actorType)
		{
			if (string.IsNullOrEmpty(actorType))
				return 0;
			EnsureActorCountsFresh();
			var key = actorType.ToLowerInvariant();
			return owner != null
				? cachedOwnerActorTypeCounts.GetValueOrDefault((owner, key))
				: cachedGlobalActorTypeCounts.GetValueOrDefault(key);
		}

		// Public helpers for thin Lua override layer / automated verification / Campaign QA Panel / Phobos variables
		public bool GetLocalVariable(int index) => localVars.TryGetValue(index, out var v) && v;
		public void SetLocalVariable(int index, bool value)
		{
			localVars[index] = value;
			localIntVars[index] = value ? (localIntVars.TryGetValue(index, out var cur) && cur != 0 ? cur : 1) : 0;
		}

		public int GetLocalIntVariable(int index) => localIntVars.TryGetValue(index, out var v) ? v : (GetLocalVariable(index) ? 1 : 0);
		public void SetLocalIntVariable(int index, int value)
		{
			localIntVars[index] = value;
			localVars[index] = value != 0;
		}

		public bool GetGlobalVariable(int index) => globalVars.TryGetValue(index, out var v) && v;
		public void SetGlobalVariable(int index, bool value)
		{
			globalVars[index] = value;
			globalIntVars[index] = value ? (globalIntVars.TryGetValue(index, out var cur) && cur != 0 ? cur : 1) : 0;
		}

		public int GetGlobalIntVariable(int index) => globalIntVars.TryGetValue(index, out var v) ? v : (GetGlobalVariable(index) ? 1 : 0);
		public void SetGlobalIntVariable(int index, int value)
		{
			globalIntVars[index] = value;
			globalVars[index] = value != 0;
		}
		public bool IsTriggerEnabled(string id) => triggers.TryGetValue(id, out var t) && t.Enabled;
		public bool HasTriggerFired(string id) => triggers.TryGetValue(id, out var t) && t.HasFired;
		public int ActiveTeamCount => activeTeams.Count;
		public int CurrentTick => currentTick;

		void RecordWarning(string msg)
		{
			if (seenWarnings.Add(msg))
			{
				recentWarnings.Add($"[t={currentTick}] {msg}");
				if (recentWarnings.Count > 60)
					recentWarnings.RemoveAt(0);
				OnDiagnosticWarning?.Invoke(msg);
			}
		}

		void RecordTriggerFire(string id, string name)
		{
			recentTriggerLog.Add($"[t={currentTick}] {id} ({name})");
			if (recentTriggerLog.Count > 60)
				recentTriggerLog.RemoveAt(0);
		}

		public bool ForceFireTriggerForQA(string triggerId)
		{
			if (!triggers.TryGetValue(triggerId, out var tr))
				return false;

			var tagId = FindTagForTrigger(tr.Data.Id);
			var rep = !string.IsNullOrEmpty(tagId) && data.Tags.TryGetValue(tagId, out var t) ? t.RepeatMode : 0;
			tr.HasFired = true;
			if (rep != 2)
			{
				tr.Enabled = false;
				tr.Destroyed = true;
			}
			else
			{
				tr.EnabledTick = currentTick;
				Array.Clear(tr.EventLatched, 0, tr.EventLatched.Length);
			}

			ExecuteTriggerActions(tr, tagId, null);
			RecordTriggerFire(tr.Data.Id, $"{tr.Data.Name} [QA-FORCED]");
			OnTriggerFired?.Invoke(tr.Data.Id, tr.Data.Name);
			return true;
		}

		public void SimulateCellTagEnterForQA(string tagId, Player actorOwner)
		{
			if (actorOwner == null || !houseDataByPlayer.TryGetValue(actorOwner, out var hd))
				return;

			var sampleActor = world.Actors.FirstOrDefault(a => !a.IsDead && a.IsInWorld && a.Owner == actorOwner);
			SpringTagEvent(tagId, 1, sampleActor, hd.Index);
		}

		public List<(int Index, string Name, bool Value)> GetLocalVariablesSnapshot()
		{
			var list = new List<(int, string, bool)>();
			var keys = new SortedSet<int>(data.LocalVariables.Keys);
			foreach (var k in localVars.Keys)
				keys.Add(k);
			foreach (var idx in keys)
			{
				var name = data.LocalVariables.TryGetValue(idx, out var info) ? info.Name : $"Local_{idx}";
				var val = localVars.TryGetValue(idx, out var v) && v;
				list.Add((idx, name, val));
			}

			return list;
		}

		public List<ActiveTeamSnapshot> GetActiveTeamSnapshots()
		{
			var list = new List<ActiveTeamSnapshot>(activeTeams.Count);
			for (var i = 0; i < activeTeams.Count; i++)
			{
				var tm = activeTeams[i];
				var aliveMembers = 0;
				for (var m = 0; m < tm.Members.Count; m++)
					if (tm.Members[m] != null && !tm.Members[m].IsDead && tm.Members[m].IsInWorld)
						aliveMembers++;

				var cargoCount = tm.TransportActor != null && !tm.TransportActor.IsDead
					? (tm.TransportActor.TraitOrDefault<Cargo>()?.PassengerCount ?? 0)
					: 0;
				var totalSteps = tm.Script?.Steps.Count ?? 0;
				var stepAct = tm.Script != null && tm.StepIndex >= 0 && tm.StepIndex < totalSteps
					? tm.Script.Steps[tm.StepIndex].Action
					: -1;

				list.Add(new ActiveTeamSnapshot(
					tm.Id,
					tm.TeamType?.Name ?? tm.TeamType?.Id ?? "?",
					tm.Owner?.InternalName ?? "?",
					tm.Script?.Name ?? tm.Script?.Id ?? "-",
					tm.StepIndex,
					totalSteps,
					stepAct,
					aliveMembers,
					tm.IsTransportTeam,
					cargoCount,
					currentTick - tm.StepStartedTick));
			}

			return list;
		}

		public void DebugSpawnTeamType(string teamTypeId)
		{
			SpawnReinforcementTeam(teamTypeId, -1, forceAtWaypoint: false);
		}

		public List<TriggerSnapshot> GetTriggerSnapshots()
		{
			var list = new List<TriggerSnapshot>(triggerOrder.Count);
			for (var i = 0; i < triggerOrder.Count; i++)
			{
				var tr = triggerOrder[i];
				var tagId = FindTagForTrigger(tr.Data.Id);
				var rep = !string.IsNullOrEmpty(tagId) && data.Tags.TryGetValue(tagId, out var tag) ? tag.RepeatMode : 0;
				var evParts = new List<string>(tr.Data.Events.Count);
				var blocking = new List<string>();
				for (var e = 0; e < tr.Data.Events.Count; e++)
				{
					var ev = tr.Data.Events[e];
					var ok = tr.Enabled && !tr.Destroyed && EvaluateEventCondition(tr, e);
					var desc = $"E{ev.Type}({ev.Param2Raw})";
					evParts.Add(ok ? $"{desc}=OK" : desc);
					if (tr.Enabled && !tr.Destroyed && !ok)
						blocking.Add(DescribeEventWait(tr, e));
				}

				var actParts = new List<string>(tr.Data.Actions.Count);
				for (var a = 0; a < tr.Data.Actions.Count; a++)
				{
					var act = tr.Data.Actions[a];
					actParts.Add($"A{act.Type}({act.Param1Raw})");
				}

				list.Add(new TriggerSnapshot(
					tr.Data.Id,
					tr.Data.Name,
					tr.Data.House,
					tr.Enabled,
					tr.Destroyed,
					tr.HasFired,
					rep,
					string.Join(", ", evParts),
					string.Join(", ", actParts),
					string.Join(" & ", blocking)));
			}

			return list;
		}

		string DescribeEventWait(TriggerRuntime tr, int index)
		{
			var ev = tr.Data.Events[index];
			return ev.Type switch
			{
				1 => $"Wait EnteredBy(H={ev.Param2Int})",
				2 => "Wait SpiedBy",
				4 => "Wait Discovered",
				6 => "Wait Attacked",
				7 => "Wait DestroyedByPlayer",
				9 => $"Wait DestroyedUnitsAll({tr.Data.House})",
				10 => $"Wait DestroyedBldgsAll({tr.Data.House})",
				11 => $"Wait DestroyedAll({tr.Data.House})",
				13 => $"Timer {Math.Max(0, ev.Param2Int * ClassicEventTicksPerUnit - (currentTick - tr.EnabledTick)) / ClassicEventTicksPerUnit}s left",
				14 => $"MissionTimer({missionTimerTicks / TicksPerCampaignSecond}s)",
				19 => $"Wait BuildBldg({ev.Param2Int})",
				20 => $"Wait BuildUnit({ev.Param2Int})",
				21 => $"Wait BuildInf({ev.Param2Int})",
				22 => $"Wait BuildAir({ev.Param2Int})",
				27 => $"Wait Global[{ev.Param2Int}]=1",
				29 => "Wait DestroyedByAnybody",
				31 => "Wait BridgeDestroyed",
				32 => $"Wait BldgExists({ev.Param2Int})",
				36 => $"Wait Local[{ev.Param2Int}]=1",
				37 => $"Wait Local[{ev.Param2Int}]=0",
				44 => "Wait Attacked/Captured",
				47 => $"ScenarioTime {Math.Max(0, ev.Param2Int * ClassicEventTicksPerUnit - currentTick) / ClassicEventTicksPerUnit}s left",
				48 => "Wait DestroyedByAnything",
				55 => $"Wait NavalDestroyed({tr.Data.House})",
				56 => $"Wait LandDestroyed({tr.Data.House})",
				57 => $"Wait BldgGone({ev.Param2Int})",
				_ => $"Wait E{ev.Type}({ev.Param2Raw})"
			};
		}

		public string BuildBugReportDump()
		{
			var sb = new StringBuilder();
			sb.AppendLine("=== RA2/YR CAMPAIGN QA BUG DUMP ===");
			sb.AppendLine($"Map: {world.Map.Title} ({System.IO.Path.GetFileName(world.Map.Package.Name)})");
			sb.AppendLine($"Tick: {currentTick} (~{currentTick / TicksPerCampaignSecond}s) | Difficulty: {Difficulty} | Side: {info.CampaignSide}");
			sb.AppendLine($"HumanPlayer: {HumanPlayer?.InternalName} | WinState: {HumanPlayer?.WinState} | InputLocked: {InputLocked}");
			sb.AppendLine($"MissionTimer: active={missionTimerActive} running={missionTimerRunning} ticks={missionTimerTicks} text='{missionTimerText}'");
			sb.AppendLine($"ActorsInWorld: {world.Actors.Count(a => !a.IsDead && a.IsInWorld)} | ActiveTeams: {activeTeams.Count}");
			sb.AppendLine();

			sb.AppendLine("--- DIAGNOSTIC WARNINGS ---");
			if (recentWarnings.Count == 0)
				sb.AppendLine("(none)");
			else
				foreach (var w in recentWarnings)
					sb.AppendLine("  " + w);
			sb.AppendLine();

			sb.AppendLine("--- LOCAL VARIABLES ---");
			foreach (var lv in GetLocalVariablesSnapshot())
				sb.AppendLine($"  [{lv.Index}] {lv.Name} = {lv.Value}");
			sb.AppendLine();

			sb.AppendLine("--- RECENT FIRED TRIGGERS (last 30) ---");
			for (var i = Math.Max(0, recentTriggerLog.Count - 30); i < recentTriggerLog.Count; i++)
				sb.AppendLine("  " + recentTriggerLog[i]);
			sb.AppendLine();

			sb.AppendLine("--- ACTIVE / WAITING ENABLED TRIGGERS ---");
			foreach (var tr in GetTriggerSnapshots().Where(t => t.Enabled && !t.Destroyed))
				sb.AppendLine($"  {tr.Id} | {tr.Name} | House={tr.House} | Waiting: {tr.BlockingReason} | Acts: {tr.ActionsSummary}");
			sb.AppendLine();

			sb.AppendLine("--- ACTIVE TEAMS ---");
			foreach (var tm in GetActiveTeamSnapshots())
				sb.AppendLine($"  #{tm.Id} {tm.TeamName} ({tm.OwnerName}) | Script={tm.ScriptName} step {tm.StepIndex}/{tm.TotalSteps}(act={tm.CurrentStepAction}) | Members={tm.MemberCount} Cargo={tm.CargoCount} Stuck={tm.StuckTicks}t");

			return sb.ToString();
		}

		void RecomputeSyncHash()
		{
			var h = currentTick * 31 + (int)Difficulty * 17 + activeTeams.Count * 13 +
				sleepingActors.Count * 5 + aiNextBaseNodeTick.Count * 3 +
				(missionTimerActive ? missionTimerTicks * 7 : 0);
			foreach (var kv in localVars)
				if (kv.Value)
					h ^= 1 << (kv.Key & 30);
			foreach (var kv in globalVars)
				if (kv.Value)
					h ^= 1 << ((kv.Key + 7) & 30);

			for (var i = 0; i < triggerOrder.Count; i++)
			{
				var tr = triggerOrder[i];
				var bits = (tr.Enabled ? 1 : 0) | (tr.Destroyed ? 2 : 0) | (tr.HasFired ? 4 : 0);
				h = unchecked(h * 16777619 ^ (bits + i));
			}

			syncHash = h;
		}
	}
}
