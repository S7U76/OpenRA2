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
using OpenRA.Mods.RA2.FileFormats.Mpr;
using OpenRA.Mods.RA2.Traits.AresPhobos;
using OpenRA.Primitives;
using OpenRA.Traits;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Campaign
{
	public sealed partial class RA2CampaignEngine
	{
		void DisbandTeam(ActiveTeam team)
		{
			if (team.Disbanded)
				return;

			team.Disbanded = true;
			if (teamTypeActiveCount.TryGetValue(team.TeamType.Id, out var c) && c > 0)
				teamTypeActiveCount[team.TeamType.Id] = c - 1;
		}

		void CreateTeamRecruit(string teamTypeId)
		{
			if (!data.TeamTypes.TryGetValue(teamTypeId, out var tt))
				return;
			if (!data.TaskForces.TryGetValue(tt.TaskForceId, out var tf))
				return;

			var owner = ResolvePlayer(tt.House);
			if (owner == null)
				return;

			var ownerTeamByActor = new Dictionary<uint, ActiveTeam>();
			var busyIds = new HashSet<uint>();
			foreach (var at in activeTeams)
			{
				if (at.Disbanded)
					continue;
				var canSteal = (tt.Recruiter && (at.TeamType.AreTeamMembersRecruitable || at.TeamType.Priority < tt.Priority)) ||
					(owner == HumanPlayer && at.Owner == HumanPlayer && at.CreatedTick < currentTick);
				foreach (var m in at.Members)
				{
					if (m != null && !m.IsDead)
					{
						if (!canSteal)
							busyIds.Add(m.ActorID);
						else
							ownerTeamByActor[m.ActorID] = at;
					}
				}
			}

			var team = new ActiveTeam
			{
				Id = nextTeamId++,
				TeamType = tt,
				Script = data.Scripts.TryGetValue(tt.ScriptId, out var sc) ? sc : null,
				Owner = owner,
				StepIndex = 0,
				StepStartedTick = currentTick,
				CreatedTick = currentTick
			};

			foreach (var entry in tf.Entries)
			{
				var needed = entry.Count;

				// Prefer off-map staged actors waiting for scripted CreateTeam entry
				for (var s = 0; s < stagedOffMapActors.Count && needed > 0; s++)
				{
					var staged = stagedOffMapActors[s];
					if (staged.IsDead || staged.Disposed)
					{
						stagedOffMapActors.RemoveAt(s--);
						continue;
					}

					if (staged.Owner != owner || busyIds.Contains(staged.ActorID))
						continue;
					if (!staged.Info.Name.Equals(entry.ActorType, StringComparison.OrdinalIgnoreCase))
						continue;

					stagedOffMapActors.RemoveAt(s--);
					actorCountsDirty = true;
					var actorToAdd = staged;
					world.AddFrameEndTask(w =>
					{
						if (!actorToAdd.IsDead && !actorToAdd.Disposed && !actorToAdd.IsInWorld)
							w.Add(actorToAdd);
					});

					WakeActor(staged);
					team.Members.Add(staged);
					busyIds.Add(staged.ActorID);
					if (!string.IsNullOrEmpty(tt.TagId))
						AttachTag(staged, tt.TagId);
					needed--;
				}

				foreach (var a in world.Actors)
				{
					if (needed <= 0)
						break;
					if (a.IsDead || !a.IsInWorld || a.Owner != owner || busyIds.Contains(a.ActorID))
						continue;
					if (!a.Info.Name.Equals(entry.ActorType, StringComparison.OrdinalIgnoreCase))
						continue;

					if (ownerTeamByActor.TryGetValue(a.ActorID, out var oldTeam))
					{
						oldTeam.Members.Remove(a);
						oldTeam.TransportActors.Remove(a);
					}

					WakeActor(a);
					team.Members.Add(a);
					busyIds.Add(a.ActorID);
					if (!string.IsNullOrEmpty(tt.TagId))
						AttachTag(a, tt.TagId);
					needed--;
				}

				// Recruit Giant Squids currently pending frame-end release from a just-killed ship (e.g. SP2.1_Destroy_AlliedDef)
				for (var s = pendingReleasedSquids.Count - 1; s >= 0 && needed > 0; s--)
				{
					var squid = pendingReleasedSquids[s];
					if (squid == null || squid.IsDead || squid.Disposed)
					{
						pendingReleasedSquids.RemoveAt(s);
						continue;
					}

					if (squid.Owner != owner || busyIds.Contains(squid.ActorID))
						continue;
					if (!squid.Info.Name.Equals(entry.ActorType, StringComparison.OrdinalIgnoreCase))
						continue;

					if (ownerTeamByActor.TryGetValue(squid.ActorID, out var oldTeam))
					{
						oldTeam.Members.Remove(squid);
						oldTeam.TransportActors.Remove(squid);
					}

					WakeActor(squid);
					team.Members.Add(squid);
					busyIds.Add(squid.ActorID);
					if (!string.IsNullOrEmpty(tt.TagId))
						AttachTag(squid, tt.TagId);
					needed--;
				}

				// Also detach and recruit Giant Squids still mid-grapple on another ship if needed to fill the team
				if (needed > 0)
				{
					foreach (var pair in world.ActorsWithTrait<Traits.Ra2SquidParasiteVictim>())
					{
						if (needed <= 0)
							break;
						var grabbed = pair.Trait.AttachedSquid;
						if (grabbed == null || grabbed.IsDead || grabbed.Disposed || grabbed.Owner != owner || busyIds.Contains(grabbed.ActorID))
							continue;
						if (!grabbed.Info.Name.Equals(entry.ActorType, StringComparison.OrdinalIgnoreCase))
							continue;

						pair.Trait.ReleaseSquid(pair.Actor, stunned: false);
						if (ownerTeamByActor.TryGetValue(grabbed.ActorID, out var oldTeam))
						{
							oldTeam.Members.Remove(grabbed);
							oldTeam.TransportActors.Remove(grabbed);
						}

						WakeActor(grabbed);
						team.Members.Add(grabbed);
						busyIds.Add(grabbed.ActorID);
						if (!string.IsNullOrEmpty(tt.TagId))
							AttachTag(grabbed, tt.TagId);
						needed--;
					}
				}
			}

			if (team.Members.Count > 0)
			{
				activeTeams.Add(team);
				teamTypeActiveCount[tt.Id] = teamTypeActiveCount.GetValueOrDefault(tt.Id) + 1;
			}
		}

		void SpawnReinforcementTeam(string teamTypeId, int actionWaypointIndex, bool forceAtWaypoint)
		{
			if (!data.TeamTypes.TryGetValue(teamTypeId, out var tt))
				return;
			if (!data.TaskForces.TryGetValue(tt.TaskForceId, out var tf))
				return;

			var owner = ResolvePlayer(tt.House);
			if (owner == null)
				return;

			var targetWpIdx = actionWaypointIndex >= 0 ? actionWaypointIndex : tt.WaypointIndex;
			CPos dropCell;
			if (targetWpIdx >= 0 && data.Waypoints.TryGetValue(targetWpIdx, out var wpCell))
				dropCell = wpCell;
			else
				dropCell = GetEdgeSpawnCell(owner, null);

			var team = new ActiveTeam
			{
				Id = nextTeamId++,
				TeamType = tt,
				Script = data.Scripts.TryGetValue(tt.ScriptId, out var sc) ? sc : null,
				Owner = owner,
				StepIndex = 0,
				StepStartedTick = currentTick,
				CreatedTick = currentTick
			};

			// Case 1: Paradrop (Droppod=yes in RA2 -> pdplane paradrops TaskForce infantry/ground units at dropCell;
			// aircraft-only TaskForces like soviet-07 orca spawn flying directly instead of loading into pdplane)
			var hasAircraftOnly = tf.Entries.Count > 0 && tf.Entries.All(e =>
				world.Map.Rules.Actors.TryGetValue(e.ActorType, out var ai) && ai.HasTraitInfo<AircraftInfo>());
			if (tt.Droppod && !hasAircraftOnly && world.Map.Rules.Actors.ContainsKey("pdplane"))
			{
				SpawnParadropTeam(team, tf, dropCell);
				return;
			}

			// Determine spawn location
			CPos spawnCell = dropCell;
			if (!forceAtWaypoint && tt.WaypointIndex < 0 && actionWaypointIndex < 0)
				spawnCell = GetEdgeSpawnCell(owner, dropCell);

			// Case 2: Loaded Transport (Full=yes with a Cargo actor capable of carrying the other TaskForce entries, e.g. 4 HTK + 1 SAPC -> SAPC)
			var transportEntry = tt.Full ? SelectTransportEntry(tf) : null;
			var initialFacing = ResolveInitialTeamFacing(team.Script, spawnCell);

			// Share per-tick spawn reservations across all reinforcement teams spawned on the same tick
			// (e.g. yr-allies-06 Setpiece2_SovietsArrive spawning 4 naval teams at WP 58/59 simultaneously).
			var reservedVehicles = tickSpawnReservedVehicles;
			var reservedInfantry = tickSpawnReservedInfantry;

			if (transportEntry != null)
			{
				var transports = new List<(Actor Actor, Cargo Cargo)>();
				for (var tIdx = 0; tIdx < Math.Max(1, transportEntry.Count); tIdx++)
				{
					var tCell = FindNearbySpawnCell(spawnCell, transportEntry.ActorType, tIdx, reservedVehicles, reservedInfantry, out _);
					var transActor = CreateCampaignActor(owner, transportEntry.ActorType, tCell, addToWorld: true, initialFacing: initialFacing);
					if (transActor != null)
					{
						team.TransportActors.Add(transActor);
						team.Members.Add(transActor);
						if (!string.IsNullOrEmpty(tt.TagId))
							AttachTag(transActor, tt.TagId);
						transports.Add((transActor, transActor.TraitOrDefault<Cargo>()));
					}
				}

				if (transports.Count > 0)
				{
					team.IsTransportTeam = true;
					team.TransportActor = transports[0].Actor;

					var overflowIdx = transports.Count;
					foreach (var entry in tf.Entries)
					{
						if (entry == transportEntry)
							continue;
						for (var i = 0; i < entry.Count; i++)
						{
							var passenger = CreateCampaignActor(owner, entry.ActorType, spawnCell, addToWorld: false);
							if (passenger == null)
								continue;

							if (!string.IsNullOrEmpty(tt.TagId))
								AttachTag(passenger, tt.TagId);

							var loaded = false;
							if (passenger.Info.HasTraitInfo<PassengerInfo>())
							{
								foreach (var (tActor, tCargo) in transports)
								{
									if (tCargo != null && tCargo.CanLoad(passenger))
									{
										tCargo.Load(tActor, passenger);
										team.PendingPassengers.Add(passenger);
										loaded = true;
										break;
									}
								}
							}

							if (!loaded)
							{
								var pCell = FindNearbySpawnCell(spawnCell, entry.ActorType, overflowIdx++, reservedVehicles, reservedInfantry, out var pSub);
								var pos = passenger.TraitOrDefault<IPositionable>();
								if (pos != null)
								{
									var sub = pSub != SubCell.Invalid ? pSub : pos.GetAvailableSubCell(pCell);
									pos.SetPosition(passenger, pCell, sub != SubCell.Invalid ? sub : SubCell.Any);
								}

								world.AddFrameEndTask(w =>
								{
									if (!passenger.IsDead && !passenger.IsInWorld)
										w.Add(passenger);
								});
								team.Members.Add(passenger);
							}
						}
					}

					RunImmediateLeadingVariableSteps(team);
					activeTeams.Add(team);
					teamTypeActiveCount[tt.Id] = teamTypeActiveCount.GetValueOrDefault(tt.Id) + 1;
				}

				return;
			}

			// Case 3: Standard spawn of all TaskForce entries
			var offsetIdx = 0;
			foreach (var entry in tf.Entries)
			{
				for (var i = 0; i < entry.Count; i++)
				{
					var cell = FindNearbySpawnCell(spawnCell, entry.ActorType, offsetIdx++, reservedVehicles, reservedInfantry, out _);
					var actor = CreateCampaignActor(owner, entry.ActorType, cell, addToWorld: true, initialFacing: initialFacing);
					if (actor != null)
					{
						if (!string.IsNullOrEmpty(tt.TagId))
							AttachTag(actor, tt.TagId);
						team.Members.Add(actor);
					}
				}
			}

			if (team.Members.Count > 0)
			{
				RunImmediateLeadingVariableSteps(team);
				activeTeams.Add(team);
				teamTypeActiveCount[tt.Id] = teamTypeActiveCount.GetValueOrDefault(tt.Id) + 1;
			}
		}

		CampaignTaskForceEntry SelectTransportEntry(CampaignTaskForceData tf)
		{
			if (tf.Entries.Count <= 1)
				return null;

			CampaignTaskForceEntry best = null;
			var bestAllCarryable = false;
			var bestCarryableCount = 0;
			var bestMaxWeight = -1;
			var bestCount = int.MaxValue;

			foreach (var candidate in tf.Entries)
			{
				if (!world.Map.Rules.Actors.TryGetValue(candidate.ActorType, out var candAi))
					continue;
				var cargoInfo = candAi.TraitInfoOrDefault<CargoInfo>();
				if (cargoInfo == null || cargoInfo.MaxWeight <= 0)
					continue;

				var otherEntries = 0;
				var carryableEntries = 0;
				foreach (var other in tf.Entries)
				{
					if (other == candidate)
						continue;
					otherEntries++;
					if (!world.Map.Rules.Actors.TryGetValue(other.ActorType, out var otherAi))
						continue;
					var passInfo = otherAi.TraitInfoOrDefault<PassengerInfo>();
					if (passInfo != null && cargoInfo.Types.Contains(passInfo.CargoType) && passInfo.Weight <= cargoInfo.MaxWeight)
						carryableEntries++;
				}

				if (carryableEntries == 0)
					continue;

				var allCarryable = carryableEntries == otherEntries;
				var isBetter = best == null ||
					(allCarryable != bestAllCarryable ? allCarryable :
					carryableEntries != bestCarryableCount ? carryableEntries > bestCarryableCount :
					cargoInfo.MaxWeight != bestMaxWeight ? cargoInfo.MaxWeight > bestMaxWeight :
					candidate.Count < bestCount);

				if (isBetter)
				{
					best = candidate;
					bestAllCarryable = allCarryable;
					bestCarryableCount = carryableEntries;
					bestMaxWeight = cargoInfo.MaxWeight;
					bestCount = candidate.Count;
				}
			}

			return best;
		}

		void SpawnParadropTeam(ActiveTeam team, CampaignTaskForceData tf, CPos dropCell)
		{
			var owner = team.Owner;
			var targetPos = world.Map.CenterOfCell(dropCell);
			var pdInfo = world.Map.Rules.Actors["pdplane"].TraitInfo<AircraftInfo>();
			var altitude = pdInfo.CruiseAltitude.Length;
			targetPos += new WVec(0, 0, altitude);

			// Determine approach direction & spawn origin (UseTransportOrigin=yes spawns at TransportWaypoint per RA2 1.006)
			WPos startEdge;
			if (team.TeamType.TransportWaypointIndex >= 0 && data.Waypoints.TryGetValue(team.TeamType.TransportWaypointIndex, out var transCell))
			{
				var fromPos = world.Map.CenterOfCell(transCell) + new WVec(0, 0, altitude);
				if (team.TeamType.UseTransportOrigin)
				{
					startEdge = fromPos;
				}
				else
				{
					var dir = targetPos - fromPos;
					if (dir.HorizontalLengthSquared < 1024)
						dir = new WVec(0, 1024, 0);
					var yaw = dir.Yaw;
					var delta = new WVec(0, -1024, 0).Rotate(WRot.FromYaw(yaw));
					startEdge = targetPos - (world.Map.DistanceToEdge(targetPos, -delta) + new WDist(4096)).Length * delta / 1024;
				}
			}
			else
			{
				var edgeCell = GetEdgeSpawnCell(owner, dropCell);
				var fromPos = world.Map.CenterOfCell(edgeCell) + new WVec(0, 0, altitude);
				var dir = targetPos - fromPos;
				if (dir.HorizontalLengthSquared < 1024)
					dir = new WVec(0, 1024, 0);
				var delta = new WVec(0, -1024, 0).Rotate(WRot.FromYaw(dir.Yaw));
				startEdge = targetPos - (world.Map.DistanceToEdge(targetPos, -delta) + new WDist(4096)).Length * delta / 1024;
			}

			var flightDir = targetPos - startEdge;
			var facing = flightDir.HorizontalLengthSquared > 0 ? flightDir.Yaw : WAngle.Zero;
			var stepVec = new WVec(0, -1024, 0).Rotate(WRot.FromYaw(facing));
			var finishEdge = targetPos + (world.Map.DistanceToEdge(targetPos, stepVec) + new WDist(4096)).Length * stepVec / 1024;

			var passengers = new List<Actor>();
			foreach (var entry in tf.Entries)
			{
				for (var i = 0; i < entry.Count; i++)
				{
					var p = CreateCampaignActor(owner, entry.ActorType, dropCell, addToWorld: false);
					if (p != null)
					{
						if (!string.IsNullOrEmpty(team.TeamType.TagId))
							AttachTag(p, team.TeamType.TagId);
						passengers.Add(p);
						team.Members.Add(p);
					}
				}
			}

			if (passengers.Count == 0)
				return;

			// Split across pdplane sorties respecting Cargo.MaxWeight, calling cargo.Load directly like ParatroopersPower.
			var pdCargoMax = world.Map.Rules.Actors["pdplane"].TraitInfoOrDefault<CargoInfo>()?.MaxWeight ?? 10;
			if (pdCargoMax <= 0)
				pdCargoMax = 10;

			var batches = new List<List<Actor>>();
			var curBatch = new List<Actor>();
			var curWeight = 0;
			foreach (var p in passengers)
			{
				var pw = p.Info.TraitInfoOrDefault<PassengerInfo>()?.Weight ?? 1;
				if (curBatch.Count > 0 && curWeight + pw > pdCargoMax)
				{
					batches.Add(curBatch);
					curBatch = new List<Actor>();
					curWeight = 0;
				}

				curBatch.Add(p);
				curWeight += pw;
			}

			if (curBatch.Count > 0)
				batches.Add(curBatch);

			var lateral = new WVec(1024, 0, 0).Rotate(WRot.FromYaw(facing));
			for (var b = 0; b < batches.Count; b++)
			{
				var batch = batches[b];
				var offset = (b - (batches.Count - 1) / 2) * lateral;
				var plane = world.CreateActor(false, "pdplane", new TypeDictionary
				{
					new CenterPositionInit(startEdge + offset),
					new OwnerInit(owner),
					new FacingInit(facing)
				});

				var targetWithOff = targetPos + offset;
				var finishWithOff = finishEdge + offset;
				world.AddFrameEndTask(w =>
				{
					w.Add(plane);
					var drop = plane.TraitOrDefault<ParaDrop>();
					var cargo = plane.TraitOrDefault<Cargo>();
					if (drop != null && cargo != null)
					{
						drop.SetLZ(dropCell, true, 5, WDist.FromCells(4), WDist.Zero);
						foreach (var p in batch)
						{
							if (p.Info.HasTraitInfo<PassengerInfo>() && p.Info.HasTraitInfo<ParachutableInfo>())
								cargo.Load(plane, p);
							else
							{
								var safeCell = FindNearbySpawnCell(dropCell, p.Info.Name, 0);
								p.TraitOrDefault<IPositionable>()?.SetPosition(p, safeCell);
								w.Add(p);
							}
						}
					}
					else
					{
						foreach (var p in batch)
							w.Add(p);
					}

					plane.QueueActivity(new Fly(plane, Target.FromPos(targetWithOff)));
					plane.QueueActivity(new Fly(plane, Target.FromPos(finishWithOff)));
					plane.QueueActivity(new RemoveSelf());
				});
			}

			activeTeams.Add(team);
			teamTypeActiveCount[team.TeamType.Id] = teamTypeActiveCount.GetValueOrDefault(team.TeamType.Id) + 1;
		}

		WAngle? ResolveInitialTeamFacing(CampaignScriptData script, CPos spawnCell)
		{
			if (script == null)
				return null;

			foreach (var step in script.Steps)
			{
				if (step.Action is 1 or 3 or 16 or 59 && data.Waypoints.TryGetValue(step.Argument, out var destCell))
				{
					var delta = world.Map.CenterOfCell(destCell) - world.Map.CenterOfCell(spawnCell);
					if (delta.HorizontalLengthSquared > 0)
						return delta.Yaw;
				}
			}

			return null;
		}

		Actor CreateCampaignActor(Player owner, string actorType, CPos cell, bool addToWorld, WAngle? initialFacing = null)
		{
			if (!world.Map.Rules.Actors.TryGetValue(actorType, out var ai))
			{
				RecordWarning($"MissingActorType:{actorType}");
				return null;
			}

			var td = new TypeDictionary
			{
				new OwnerInit(owner),
				new LocationInit(cell)
			};

			var airInfo = ai.TraitInfoOrDefault<AircraftInfo>();
			if (airInfo != null)
			{
				var pos = world.Map.CenterOfCell(cell) + new WVec(0, 0, airInfo.CruiseAltitude.Length);
				td.Add(new CenterPositionInit(pos));
				if (initialFacing.HasValue)
					td.Add(new FacingInit(initialFacing.Value));
			}
			else if (initialFacing.HasValue && ai.HasTraitInfo<MobileInfo>())
			{
				td.Add(new FacingInit(initialFacing.Value));
			}

			var actor = world.CreateActor(false, actorType, td);
			if (addToWorld)
			{
				pendingAddedActors.Add(actor);
				actorCountsDirty = true;
				var preventImmediateCrash = airInfo != null && airInfo.CrashIfNoResupplier;
				world.AddFrameEndTask(w =>
				{
					w.Add(actor);
					if (preventImmediateCrash && !actor.IsDead && actor.IsInWorld)
					{
						// Keep newly spawned scripted fighters (e.g. ORCA/BEAG) airborne past their 1-tick
						// AssociateWithAirfieldActivity until TickActiveTeams issues their script step,
						// preventing AirportBound ReturnToBase self-destruction on spawn.
						actor.QueueActivity(true, new FlyIdle(actor, 2));
					}
				});
			}

			return actor;
		}

		CPos FindNearbySpawnCell(CPos origin, string actorType, int index)
		{
			return FindNearbySpawnCell(origin, actorType, index, null, null, out _);
		}

		CPos FindNearbySpawnCell(
			CPos origin,
			string actorType,
			int index,
			HashSet<CPos> reservedVehicleCells,
			Dictionary<CPos, int> reservedInfantryCounts,
			out SubCell assignedSubCell)
		{
			assignedSubCell = SubCell.FullCell;

			if (!world.Map.Rules.Actors.TryGetValue(actorType, out var ai))
				return origin;

			var mobileInfo = ai.TraitInfoOrDefault<MobileInfo>();
			if (mobileInfo == null)
				return origin;

			var sharesCell = mobileInfo.LocomotorInfo.SharesCell;
			var originPlayable = world.Map.ContainsPlayableCell(origin);
			var maxRadius = Math.Clamp(Math.Max(6, (index + 7) / 4 + 3), 6, 12);

			bool IsCellAvailable(CPos c, bool strictOccupancy, out SubCell sub)
			{
				sub = SubCell.FullCell;
				if (!world.Map.Contains(c))
					return false;
				if (originPlayable && !world.Map.ContainsPlayableCell(c))
					return false;

				var check = strictOccupancy ? BlockedByActor.All : BlockedByActor.Immovable;
				if (!mobileInfo.CanEnterCell(world, null, c, check: check))
					return false;

				if (sharesCell)
				{
					if (reservedVehicleCells != null && reservedVehicleCells.Contains(c))
						return false;

					var count = reservedInfantryCounts != null && reservedInfantryCounts.TryGetValue(c, out var cur) ? cur : 0;
					if (count >= 3)
						return false;

					sub = (SubCell)(count + 1);
					return true;
				}
				else
				{
					if (reservedVehicleCells != null && reservedVehicleCells.Contains(c))
						return false;
					if (reservedInfantryCounts != null && reservedInfantryCounts.ContainsKey(c))
						return false;
					return true;
				}
			}

			void Reserve(CPos c)
			{
				if (sharesCell)
				{
					if (reservedInfantryCounts != null)
						reservedInfantryCounts[c] = reservedInfantryCounts.GetValueOrDefault(c) + 1;
				}
				else
				{
					reservedVehicleCells?.Add(c);
				}
			}

			// Pass 1: strictly unoccupied passable cells, expanding from origin
			if (IsCellAvailable(origin, strictOccupancy: true, out var origSub))
			{
				assignedSubCell = origSub;
				Reserve(origin);
				return origin;
			}

			for (var r = 1; r <= maxRadius; r++)
			{
				foreach (var c in world.Map.FindTilesInAnnulus(origin, r, r))
				{
					if (IsCellAvailable(c, strictOccupancy: true, out var sub))
					{
						assignedSubCell = sub;
						Reserve(c);
						return c;
					}
				}
			}

			// Pass 2: fallback ignoring mobile actors (only checking static terrain & our batch reservation)
			for (var r = 0; r <= maxRadius; r++)
			{
				var cells = r == 0 ? new[] { origin } : world.Map.FindTilesInAnnulus(origin, r, r).ToArray();
				foreach (var c in cells)
				{
					if (IsCellAvailable(c, strictOccupancy: false, out var sub))
					{
						assignedSubCell = sub;
						Reserve(c);
						return c;
					}
				}
			}

			return origin;
		}

		CPos GetEdgeSpawnCell(Player owner, CPos? nearCell)
		{
			var bounds = world.Map.Bounds;
			var edge = houseDataByPlayer.TryGetValue(owner, out var hd) ? hd.Edge : "North";
			var u = nearCell.HasValue ? nearCell.Value.ToMPos(world.Map).U : (bounds.Left + bounds.Right) / 2;
			var v = nearCell.HasValue ? nearCell.Value.ToMPos(world.Map).V : (bounds.Top + bounds.Bottom) / 2;

			MPos mp = edge.ToLowerInvariant() switch
			{
				"south" => new MPos(Math.Clamp(u, bounds.Left + 1, bounds.Right - 2), bounds.Bottom - 2),
				"east" => new MPos(bounds.Right - 2, Math.Clamp(v, bounds.Top + 1, bounds.Bottom - 2)),
				"west" => new MPos(bounds.Left + 1, Math.Clamp(v, bounds.Top + 1, bounds.Bottom - 2)),
				_ => new MPos(Math.Clamp(u, bounds.Left + 1, bounds.Right - 2), bounds.Top + 1)
			};

			return mp.ToCPos(world.Map);
		}

		void TickActiveTeams()
		{
			for (var i = activeTeams.Count - 1; i >= 0; i--)
			{
				var team = activeTeams[i];
				if (team.Disbanded)
				{
					activeTeams.RemoveAt(i);
					continue;
				}

				// Prune dead members
				team.Members.RemoveAll(m => m == null || m.IsDead);
				if (team.Members.Count == 0 && team.PendingPassengers.All(p => p == null || p.IsDead))
				{
					DisbandTeam(team);
					activeTeams.RemoveAt(i);
					continue;
				}

				if (team.Script == null || team.StepIndex >= team.Script.Steps.Count)
				{
					HandleCompletedAircraftTeam(team);
					DisbandTeam(team);
					activeTeams.RemoveAt(i);
					continue;
				}

				// Wait until at least one member is actually in the world (e.g. after paradrop lands)
				var inWorldMembers = team.Members.Where(m => m.IsInWorld).ToList();
				if (inWorldMembers.Count == 0)
					continue;

				ExecuteTeamScriptStep(team, inWorldMembers);
			}
		}

		void ExecuteTeamScriptStep(ActiveTeam team, List<Actor> members)
		{
			var step = team.Script.Steps[team.StepIndex];

			switch (step.Action)
			{
				case 0: // Attack nearest target class (1=anything, 2=buildings, 4=infantry, 5=vehicles)
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						var target = FindNearestEnemyByClass(team.Owner, members[0].CenterPosition, step.Argument);
						foreach (var m in members)
						{
							if (target != null)
								OrderActorAttackOrMove(m, target);
							else if (m.Info.HasTraitInfo<AttackBaseInfo>() && m.Info.HasTraitInfo<IMoveInfo>())
								QueueSafeHunt(m);
						}
					}
					else if (currentTick - team.StepStartedTick >= 60 && members.All(m => m.IsIdle))
					{
						AdvanceScriptStep(team);
					}

					break;
				}

				case 1: // Attack Waypoint (attack nearest enemy near waypoint, or bombard waypoint)
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						if (data.Waypoints.TryGetValue(step.Argument, out var wpCell))
						{
							var wpPos = world.Map.CenterOfCell(wpCell);
							var target = FindBestTargetNearCell(team.Owner, wpCell, 6);
							foreach (var m in members)
							{
								if (target != null)
									OrderActorAttackOrMove(m, target, forceAttack: true);
								else
								{
									var atks = m.TraitsImplementing<AttackBase>().ToArray();
									if (atks.Length > 0)
										foreach (var atk in atks)
											atk.AttackTarget(Target.FromPos(wpPos), AttackSource.Default, false, true, true);
									else
										OrderActorMoveTo(m, wpCell);
								}
							}
						}
					}
					else if (currentTick - team.StepStartedTick >= 45 && members.All(m => m.IsIdle))
					{
						AdvanceScriptStep(team);
					}

					break;
				}

				case 2: // GoBerzerk
				{
					foreach (var m in members)
						OrderActorGoBerzerk(m);
					AdvanceScriptStep(team);
					break;
				}

				case 4: // Move to Cell (arg = (Y << 16) | X or packed RA2 coord)
				{
					var cx = step.Argument & 0xFFFF;
					var cy = (step.Argument >> 16) & 0xFFFF;
					if (MprMapMapper.TryConvertRa2Cell(cx, cy, data.Ra2Width, world.Map.MapSize.X, world.Map.MapSize.Y, out var destCell, out _))
					{
						if (!team.StepIssued)
						{
							team.StepIssued = true;
							team.StepStartedTick = currentTick;
							foreach (var m in members)
								OrderActorMoveTo(m, destCell, 2);
						}
						else if (members.Any(m => (m.Location - destCell).LengthSquared <= 9) || currentTick - team.StepStartedTick > 900)
							AdvanceScriptStep(team);
					}
					else
						AdvanceScriptStep(team);

					break;
				}

				case 7: // PlayerWins
					ExecuteWinLose(-1, isWin: true);
					AdvanceScriptStep(team);
					break;

				case 3: // Move to Waypoint
				{
					if (!data.Waypoints.TryGetValue(step.Argument, out var wpCell))
					{
						AdvanceScriptStep(team);
						return;
					}

					var nextIsLeave = team.StepIndex + 1 < team.Script.Steps.Count &&
						team.Script.Steps[team.StepIndex + 1].Action == 37;
					var isOffMapExit = nextIsLeave && !world.Map.ContainsPlayableCell(wpCell);

					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						var near = team.IsTransportTeam ? 0 : (isOffMapExit ? 1 : 2);
						var usedEntryCells = new HashSet<CPos>();
						HashSet<CPos> reservedExitCells = null;
						if (isOffMapExit)
						{
							reservedExitCells = new HashSet<CPos>();
							foreach (var kv in assignedExitEdgeCells)
								reservedExitCells.Add(kv.Value);
						}

						var orderedMembers = isOffMapExit
							? members.OrderBy(m => (m.Location - wpCell).LengthSquared).ToList()
							: members;

						for (var mIdx = 0; mIdx < orderedMembers.Count; mIdx++)
						{
							var member = orderedMembers[mIdx];
							if (isOffMapExit && member.TraitOrDefault<Mobile>() is { } exitMob)
							{
								var edgeCell = FindBestPlayableExitCell(wpCell, member.Location, exitMob, 14, reservedExitCells);
								assignedExitEdgeCells[member.ActorID] = edgeCell;
								reservedExitCells.Add(edgeCell);
								OrderActorMoveTo(member, edgeCell, near, columnIndex: mIdx, reservedEntryCells: usedEntryCells);
							}
							else
							{
								OrderActorMoveTo(member, wpCell, near, columnIndex: mIdx, reservedEntryCells: usedEntryCells);
							}
						}
					}
					else
					{
						var defaultTargetCell = world.Map.ContainsPlayableCell(wpCell)
							? wpCell
							: (members[0].TraitOrDefault<Mobile>() is { } leadMob ? FindNearestPlayableCell(wpCell, leadMob, 12) : wpCell);
						var arriveDistSq = team.IsTransportTeam ? 2 : 9;
						var elapsed = currentTick - team.StepStartedTick;
						bool arrived;
						if (nextIsLeave)
						{
							// Hand each exiting unit off to smooth off-map CampaignExitDrag individually as soon as IT reaches
							// its edge cell so early arrivals glide out immediately instead of stopping dead and blocking trailing ships.
							var edgeDistSq = isOffMapExit ? 16 : arriveDistSq;
							var allArrivedOrExiting = true;
							foreach (var m in members)
							{
								if (IsActorExitingOffMap(m))
									continue;

								var mTarget = assignedExitEdgeCells.TryGetValue(m.ActorID, out var assigned) ? assigned : defaultTargetCell;
								var dSq = (m.Location - mTarget).LengthSquared;
								var memberReady = dSq <= edgeDistSq || (dSq <= 36 && elapsed > 45 && m.IsIdle);
								if (memberReady && isOffMapExit && m.TraitOrDefault<Mobile>() != null)
								{
									StartActorOffMapExit(m, wpCell, defaultTargetCell);
									continue;
								}

								if (!memberReady)
									allArrivedOrExiting = false;
							}

							arrived = allArrivedOrExiting;

							// If an exiting unit (e.g. departing transport surrounded by unloaded troops) stalled inland, nudge & re-path.
							if (!arrived && elapsed > 25 && elapsed % 25 == 0)
							{
								foreach (var m in members)
								{
									if (!m.IsIdle || !m.IsInWorld || IsActorExitingOffMap(m))
										continue;
									var mTarget = assignedExitEdgeCells.TryGetValue(m.ActorID, out var assigned) ? assigned : defaultTargetCell;
									if ((m.Location - mTarget).LengthSquared <= edgeDistSq)
										continue;

									if (m.Info.HasTraitInfo<CargoInfo>())
										NudgeBlockingFriendlyUnits(m);
									OrderActorMoveTo(m, mTarget, isOffMapExit ? 1 : 2);
								}
							}
						}
						else
						{
							arrived = members.Any(m => (m.Location - defaultTargetCell).LengthSquared <= arriveDistSq) ||
								(elapsed > 30 && members.All(m => m.IsIdle));
						}

						if (arrived || elapsed > 1200)
							AdvanceScriptStep(team);
					}

					break;
				}

				case 5: // Guard for N (0 = guard indefinitely)
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						team.StepWaitUntilTick = step.Argument > 0 ? currentTick + step.Argument * ClassicEventTicksPerUnit : int.MaxValue;
					}
					else if (currentTick >= team.StepWaitUntilTick)
					{
						AdvanceScriptStep(team);
					}

					break;
				}

				case 6: // Jump to line N (1-based in RA2 scripts)
				{
					team.StepIndex = Math.Clamp(step.Argument - 1, 0, Math.Max(0, team.Script.Steps.Count - 1));
					team.StepIssued = false;
					team.StepStartedTick = currentTick;
					break;
				}

				case 8: // Unload transport (RA2/YR modes: 0=KeepTrans+KeepUnits, 1=KeepTrans+LoseUnits, 2=LoseTrans+KeepUnits, 3=LoseBoth)
				{
					var transports = team.TransportActors.Count > 0
						? team.TransportActors.Where(t => t != null && !t.IsDead).ToList()
						: (team.TransportActor != null && !team.TransportActor.IsDead
							? new List<Actor> { team.TransportActor }
							: new List<Actor>());

					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						foreach (var trans in transports)
						{
							if (!trans.IsInWorld)
								continue;

							var cargo = trans.TraitOrDefault<Cargo>();
							if (cargo != null && !cargo.IsEmpty())
							{
								if (!cargo.CanUnload())
								{
									var beachCell = FindUnloadBeachCell(trans, cargo);
									if (beachCell.HasValue)
									{
										OrderActorMoveTo(trans, beachCell.Value, 0);
										trans.QueueActivity(true, new UnloadCargo(trans, WDist.FromCells(3)));
									}
									else
										trans.QueueActivity(false, new UnloadCargo(trans, WDist.FromCells(3)));
								}
								else
									trans.QueueActivity(false, new UnloadCargo(trans, WDist.FromCells(3)));
							}
						}
					}
					else
					{
						var timedOut = currentTick - team.StepStartedTick > 120 ||
							(currentTick - team.StepStartedTick > 25 && transports.All(t => t.IsIdle));
						if (timedOut)
						{
							foreach (var trans in transports)
							{
								var cargo = trans.TraitOrDefault<Cargo>();
								if (cargo != null && !cargo.IsEmpty())
									ForceUnloadRemainingCargo(trans, cargo);
							}
						}

						var allEmpty = transports.All(t =>
						{
							var c = t.TraitOrDefault<Cargo>();
							return c == null || c.IsEmpty();
						}) || timedOut;

						if (allEmpty)
						{
							var unloaded = team.PendingPassengers.Where(p => p != null && !p.IsDead).ToList();
							team.PendingPassengers.Clear();

							switch (step.Argument)
							{
								case 0: // Keep Transports, Keep Units
									team.Members.Clear();
									team.Members.AddRange(transports);
									team.Members.AddRange(unloaded);
									AdvanceScriptStep(team);
									break;

								case 1: // Keep Transports, Lose Units (units released to house; transports continue script e.g. leave map)
									team.Members.Clear();
									team.Members.AddRange(transports);
									AdvanceScriptStep(team);
									break;

								case 3: // Lose Transports, Lose Units (release both & disband team)
									team.IsTransportTeam = false;
									team.TransportActor = null;
									team.TransportActors.Clear();
									team.Members.Clear();
									DisbandTeam(team);
									break;

								default: // 2 = Lose Transports, Keep Units
									team.IsTransportTeam = false;
									team.TransportActor = null;
									team.TransportActors.Clear();
									team.Members.Clear();
									team.Members.AddRange(unloaded);
									if (team.Members.Count == 0)
										DisbandTeam(team);
									else
										AdvanceScriptStep(team);
									break;
							}
						}
					}

					break;
				}

				case 9: // Deploy / Toggle Deploy (GI deploy/undeploy, MCV deploy)
				{
					foreach (var m in members)
					{
						var deploy = m.TraitOrDefault<GrantConditionOnDeploy>();
						if (deploy != null)
						{
							if (deploy.DeployState == DeployState.Undeployed)
								deploy.Deploy();
							else if (deploy.DeployState == DeployState.Deployed)
								deploy.Undeploy();
						}
						else if (m.TraitOrDefault<Transforms>() is { } trf)
							trf.DeployTransform(false);
					}

					AdvanceScriptStep(team);
					break;
				}

				case 10: // FollowFriendlies (move toward nearest friendly combat unit)
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						var friendly = world.Actors.FirstOrDefault(a =>
							!a.IsDead && a.IsInWorld && a.Owner == team.Owner && !members.Contains(a) &&
							a.Info.HasTraitInfo<AttackBaseInfo>());
						if (friendly != null)
						{
							foreach (var m in members)
								OrderActorMoveTo(m, friendly.Location);
						}
						else
							AdvanceScriptStep(team);
					}
					else if (currentTick - team.StepStartedTick >= 60)
						AdvanceScriptStep(team);
					break;
				}

				case 11: // Assign Mission (0=Sleep,1=Attack,5=Guard,6=Sticky,10=Harvest,11=AreaGuard,13=Stop,15=Hunt,25=Patrol)
				{
					switch (step.Argument)
					{
						case 15: // Hunt
						case 1: // Attack
							foreach (var m in members)
								if (m.Info.HasTraitInfo<AttackBaseInfo>() && m.Info.HasTraitInfo<IMoveInfo>())
									QueueSafeHunt(m);
							break;

						case 10: // Harvest
							foreach (var m in members)
							{
								var harv = m.TraitOrDefault<Harvester>();
								if (harv != null)
									m.QueueActivity(false, new FindAndDeliverResources(m));
							}

							break;

						case 0: // Sleep
							foreach (var m in members)
								PutActorToSleep(m);
							break;

						case 5: // Guard
						case 6: // Sticky
						case 11: // Area Guard
						case 14: // Ambush
						case 25: // Patrol
							foreach (var m in members)
							{
								WakeActor(m);
								m.CancelActivity();
							}

							break;

						case 13: // Stop
						case 28: // Wait
							foreach (var m in members)
								m.CancelActivity();
							break;
					}

					AdvanceScriptStep(team);
					break;
				}

				case 12: // Set Global Variable
					SetGlobalVariable(step.Argument, true);
					AdvanceScriptStep(team);
					break;

				case 15: // Spy on enemy building
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						var spyTarget = world.Actors
							.Where(a => !a.IsDead && a.IsInWorld && team.Owner.RelationshipWith(a.Owner) == PlayerRelationship.Enemy
								&& a.Info.HasTraitInfo<BuildingInfo>())
							.OrderBy(a => (a.CenterPosition - members[0].CenterPosition).HorizontalLengthSquared)
							.FirstOrDefault();
						if (spyTarget != null)
						{
							foreach (var m in members)
							{
								var sentInfiltrate = false;
								foreach (var resolver in m.TraitsImplementing<IResolveOrder>())
								{
									if (resolver.GetType().Name.Contains("Infiltrate", StringComparison.OrdinalIgnoreCase))
									{
										resolver.ResolveOrder(m, new Order("Infiltrate", m, Target.FromActor(spyTarget), false));
										sentInfiltrate = true;
										break;
									}
								}

								if (!sentInfiltrate)
									OrderActorMoveTo(m, spyTarget.Location);
							}
						}
						else
							AdvanceScriptStep(team);
					}
					else if (currentTick - team.StepStartedTick >= 60 && members.All(m => m.IsIdle))
						AdvanceScriptStep(team);
					break;
				}

				case 22: // GotoNearbyShroud
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						var origin = members[0].Location;
						CPos? shroudCell = null;
						for (var r = 4; r <= 24 && !shroudCell.HasValue; r += 4)
						{
							foreach (var c in world.Map.FindTilesInAnnulus(origin, r, r))
							{
								if (world.Map.ContainsPlayableCell(c) && !team.Owner.Shroud.IsExplored(c))
								{
									shroudCell = c;
									break;
								}
							}
						}

						if (shroudCell.HasValue)
							foreach (var m in members)
								OrderActorMoveTo(m, shroudCell.Value, 2);
						else
							AdvanceScriptStep(team);
					}
					else if (currentTick - team.StepStartedTick >= 60 && members.All(m => m.IsIdle))
						AdvanceScriptStep(team);
					break;
				}

				case 23: // PlayerLoses
					ExecuteWinLose(-1, isWin: false);
					AdvanceScriptStep(team);
					break;

				case 26: // PlayMovie
				{
					if (!world.IsLoadingGameSave)
					{
						var mName = ResolveMovieName(step.Argument, null);
						if (!string.IsNullOrEmpty(mName))
							OnPlayIngameMovie?.Invoke(mName);
					}

					AdvanceScriptStep(team);
					break;
				}

				case 27: // PlayMusic
				{
					if (!world.IsLoadingGameSave && data.ThemeByIndex.TryGetValue(step.Argument, out var themeKey))
					{
						var lowerTheme = themeKey.ToLowerInvariant();
						if (world.Map.Rules.Music.TryGetValue(lowerTheme, out var music) && music.Exists)
							Game.Sound?.PlayMusic(music);
					}

					AdvanceScriptStep(team);
					break;
				}

				case 29: // BeginProduction
					productionEnabledHouses.Add(team.Owner);
					AdvanceScriptStep(team);
					break;

				case 30: // FireSale
				{
					foreach (var b in world.Actors.Where(a => !a.IsDead && a.IsInWorld && a.Owner == team.Owner && a.Info.HasTraitInfo<BuildingInfo>()).ToArray())
						b.TraitOrDefault<Sellable>()?.Sell(b);
					OrderHouseAllToHunt(team.Owner);
					AdvanceScriptStep(team);
					break;
				}

				case 31: // SelfDestruct
				{
					foreach (var m in members)
						if (m.Info.HasTraitInfo<IHealthInfo>())
							m.Kill(m);
					DisbandTeam(team);
					break;
				}

				case 35: // ReshroudMap
					HumanPlayer?.Shroud.ResetExploration();
					AdvanceScriptStep(team);
					break;

				case 36: // RevealMap
					HumanPlayer?.Shroud.ExploreAll();
					AdvanceScriptStep(team);
					break;

				case 38: // Clear Global Variable
					SetGlobalVariable(step.Argument, false);
					AdvanceScriptStep(team);
					break;

				case 44: // TruckUnload
				{
					foreach (var m in members)
					{
						var c = m.TraitOrDefault<Cargo>();
						if (c != null && !c.IsEmpty())
							m.QueueActivity(false, new UnloadCargo(m, WDist.FromCells(3)));
					}

					AdvanceScriptStep(team);
					break;
				}

				case 51: // PlayAnim at leader position
					if (!world.IsLoadingGameSave)
						PlayCampaignAnimationAt(step.Argument, members[0].Location);
					AdvanceScriptStep(team);
					break;

				case 52: // TalkBubble above leader
				{
					if (!world.IsLoadingGameSave)
					{
						var pos = members[0].CenterPosition + new WVec(0, 0, 1024);
						world.AddFrameEndTask(w => w.Add(new FloatingText(pos, Color.Yellow, "!", 60)));
					}

					AdvanceScriptStep(team);
					break;
				}

				case 13: // DoNothing / Idle
				case 24: // PlayAnimation (visual)
				case 25: // PlaySound (ambient)
				case 34: // TalkBubble / Visual
				case 49: // Success (mark AI trigger success; non-combat marker, must not trigger Hunt)
				case 53: // Gather at enemy base
				case 54: // Gather at friendly base
					if (step.Action == 54)
					{
						var friendlyBase = world.Actors
							.Where(a => !a.IsDead && a.IsInWorld && a.Owner == team.Owner && a.Info.HasTraitInfo<BuildingInfo>())
							.OrderBy(a => (a.CenterPosition - members[0].CenterPosition).HorizontalLengthSquared)
							.FirstOrDefault();
						if (friendlyBase != null && (members[0].Location - friendlyBase.Location).LengthSquared > 64)
							foreach (var m in members)
								OrderActorMoveTo(m, friendlyBase.Location, 4);
					}
					else if (step.Action == 53)
					{
						var enemyBase = world.Actors
							.Where(a => !a.IsDead && a.IsInWorld && team.Owner.RelationshipWith(a.Owner) == PlayerRelationship.Enemy && a.Info.HasTraitInfo<BuildingInfo>())
							.OrderBy(a => (a.CenterPosition - members[0].CenterPosition).HorizontalLengthSquared)
							.FirstOrDefault();
						if (enemyBase != null && (members[0].Location - enemyBase.Location).LengthSquared > 100)
							foreach (var m in members)
								OrderActorAttackMoveTo(m, enemyBase.Location);
					}

					AdvanceScriptStep(team);
					break;

				case 55: // Iron Curtain Me (grant brief Iron Curtain invulnerability to armored/iron-curtainable team members)
				{
					foreach (var m in members)
					{
						var ext = m.TraitsImplementing<ExternalCondition>()
							.FirstOrDefault(t => t.Info.Condition == "invulnerability" && t.CanGrantCondition(world.WorldActor));
						ext?.GrantCondition(m, world.WorldActor, 450);
					}

					AdvanceScriptStep(team);
					break;
				}

				case 14: // LoadOntoTransport (resolves team transport or nearest friendly transport)
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						if (team.TransportActor == null || team.TransportActor.IsDead || !team.TransportActor.IsInWorld)
						{
							team.TransportActor = members.FirstOrDefault(m => m.Info.HasTraitInfo<CargoInfo>())
								?? world.Actors
									.Where(a => !a.IsDead && a.IsInWorld && a.Owner == team.Owner && a.Info.HasTraitInfo<CargoInfo>() && !a.Info.HasTraitInfo<BuildingInfo>())
									.OrderBy(a => (a.CenterPosition - members[0].CenterPosition).HorizontalLengthSquared)
									.FirstOrDefault();
							if (team.TransportActor != null && !team.TransportActors.Contains(team.TransportActor))
								team.TransportActors.Add(team.TransportActor);
							team.IsTransportTeam = team.TransportActor != null;
						}

						if (team.TransportActor != null && !team.TransportActor.IsDead && team.TransportActor.IsInWorld)
						{
							var cargo = team.TransportActor.TraitOrDefault<Cargo>();
							if (cargo != null)
							{
								foreach (var m in members.ToArray())
								{
									if (m == team.TransportActor || m.IsDead || !m.IsInWorld)
										continue;
									if (m.Info.HasTraitInfo<PassengerInfo>() && cargo.CanLoad(m))
									{
										if ((m.Location - team.TransportActor.Location).LengthSquared <= 16)
										{
											world.AddFrameEndTask(w =>
											{
												if (!m.IsDead && m.IsInWorld && !team.TransportActor.IsDead && cargo.CanLoad(m))
												{
													w.Remove(m);
													cargo.Load(team.TransportActor, m);
													team.PendingPassengers.Add(m);
												}
											});
										}
										else
										{
											OrderActorEnterBuildingOrMove(m, team.TransportActor);
										}
									}
								}
							}
						}
					}
					else if (currentTick - team.StepStartedTick >= 60 ||
						members.All(m => m == team.TransportActor || !m.IsInWorld || !m.Info.HasTraitInfo<PassengerInfo>()))
					{
						AdvanceScriptStep(team);
					}

					break;
				}

				case 16: // PatrolToWaypoint (Attack-Move to waypoint)
				{
					if (!data.Waypoints.TryGetValue(step.Argument, out var wpCell))
					{
						AdvanceScriptStep(team);
						return;
					}

					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						foreach (var m in members)
							OrderActorAttackMoveTo(m, wpCell);
					}
					else
					{
						var arrived = members.Any(m => (m.Location - wpCell).LengthSquared <= 9) ||
							(currentTick - team.StepStartedTick > 45 && members.All(m => m.IsIdle)) ||
							currentTick - team.StepStartedTick > 1200;
						if (arrived)
							AdvanceScriptStep(team);
					}

					break;
				}

				case 21: // Scatter
				{
					foreach (var m in members)
					{
						var dx = world.SharedRandom.Next(-3, 4);
						var dy = world.SharedRandom.Next(-3, 4);
						var dest = m.Location + new CVec(dx, dy);
						if (world.Map.ContainsPlayableCell(dest))
							OrderActorMoveTo(m, dest);
					}

					AdvanceScriptStep(team);
					break;
				}

				case 42: // WaitSeconds / WaitUntilFull
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						team.StepWaitUntilTick = currentTick + Math.Max(1, step.Argument) * ClassicEventTicksPerUnit;
					}
					else if (currentTick >= team.StepWaitUntilTick)
						AdvanceScriptStep(team);
					break;
				}

				case 43: // CaptureNearestEnemyBuilding (engineers)
				case 47: // MoveToSpecificBuildingType (or capture specific building type)
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						Actor target = null;
						if (step.Action == 47 && data.BuildingTypeByIndex.TryGetValue(step.Argument & 0xFFFF, out var bType))
							target = FindTargetBuildingByType(team.Owner, members[0].CenterPosition, bType, step.Argument >> 16);
						target ??= world.Actors
							.Where(a => !a.IsDead && a.IsInWorld && team.Owner.RelationshipWith(a.Owner) == PlayerRelationship.Enemy &&
								a.Info.HasTraitInfo<BuildingInfo>() && a.Info.HasTraitInfo<IHealthInfo>())
							.OrderBy(a => (a.CenterPosition - members[0].CenterPosition).HorizontalLengthSquared)
							.FirstOrDefault();

						if (target != null)
						{
							foreach (var m in members)
							{
								if (m.Info.HasTraitInfo<CapturesInfo>() && target.Info.HasTraitInfo<CapturableInfo>())
									m.QueueActivity(false, new CaptureActor(m, Target.FromActor(target), null));
								else
									OrderActorMoveTo(m, target.Location);
							}
						}
						else
							AdvanceScriptStep(team);
					}
					else if (currentTick - team.StepStartedTick >= 60 && members.All(m => m.IsIdle))
						AdvanceScriptStep(team);
					break;
				}

				case 45: // MoveToFriendlyStructure
				case 58: // MoveToFriendlyBuildingType
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						string wantType = null;
						if (step.Action == 58)
							data.BuildingTypeByIndex.TryGetValue(step.Argument & 0xFFFF, out wantType);

						var target = world.Actors
							.Where(a => !a.IsDead && a.IsInWorld && a.Owner == team.Owner && a.Info.HasTraitInfo<BuildingInfo>() &&
								(wantType == null || a.Info.Name.Equals(wantType, StringComparison.OrdinalIgnoreCase)))
							.OrderBy(a => (a.CenterPosition - members[0].CenterPosition).HorizontalLengthSquared)
							.FirstOrDefault();

						if (target != null)
						{
							foreach (var m in members)
								OrderActorMoveTo(m, target.Location);
						}
						else
							AdvanceScriptStep(team);
					}
					else if (currentTick - team.StepStartedTick >= 45 && members.All(m => m.IsIdle))
						AdvanceScriptStep(team);
					break;
				}

				case 48: // Scout / Move toward enemy
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						foreach (var m in members)
						{
							if (m.Info.HasTraitInfo<AttackBaseInfo>() && m.Info.HasTraitInfo<IMoveInfo>())
								QueueSafeHunt(m);
						}
					}
					else if (currentTick - team.StepStartedTick >= 150 && members.All(m => m.IsIdle))
						AdvanceScriptStep(team);
					break;
				}

				case 19: // Panic (civilian scatter)
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						foreach (var m in members)
						{
							var dx = world.SharedRandom.Next(-4, 5);
							var dy = world.SharedRandom.Next(-4, 5);
							var dest = m.Location + new CVec(dx, dy);
							if (world.Map.Contains(dest))
								OrderActorMoveTo(m, dest);
						}
					}
					else if (currentTick - team.StepStartedTick >= 45)
					{
						AdvanceScriptStep(team);
					}

					break;
				}

				case 20: // ChangeHouse of team members
				{
					var newOwner = ResolvePlayerByIndex(step.Argument);
					if (newOwner != null)
					{
						team.Owner = newOwner;
						foreach (var m in members)
							if (GetEffectiveOwner(m) != newOwner)
								TransferActorOwner(m, newOwner);
					}

					AdvanceScriptStep(team);
					break;
				}

				case 37: // Leave map / RemoveSelf
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;

						// If the preceding step was MoveToWaypoint targeting an off-playable-bounds cell,
						// smoothly drag non-aircraft actors off-screen to that cell before removing them.
						CPos? exitWpCell = null;
						if (team.StepIndex > 0 && team.Script.Steps[team.StepIndex - 1].Action == 3 &&
							data.Waypoints.TryGetValue(team.Script.Steps[team.StepIndex - 1].Argument, out var prevWp) &&
							!world.Map.ContainsPlayableCell(prevWp))
							exitWpCell = prevWp;

						var anyDeferredExit = false;
						CPos? baseEdgeCell = null;
						if (exitWpCell.HasValue && members[0].TraitOrDefault<Mobile>() is { } firstMob)
							baseEdgeCell = FindNearestPlayableCell(exitWpCell.Value, firstMob, 12);

						foreach (var m in members)
						{
							if (IsActorExitingOffMap(m))
							{
								anyDeferredExit = true;
								continue;
							}

							assignedExitEdgeCells.Remove(m.ActorID);
							if (m.Info.HasTraitInfo<AircraftInfo>())
							{
								NotifyActorLeftMap(m);
								m.QueueActivity(false, new FlyOffMap(m));
								m.QueueActivity(true, new RemoveSelf());
								anyDeferredExit = true;
							}
							else if (exitWpCell.HasValue && m.TraitOrDefault<Mobile>() != null)
							{
								StartActorOffMapExit(m, exitWpCell.Value, baseEdgeCell ?? exitWpCell.Value);
								anyDeferredExit = true;
							}
							else
							{
								NotifyActorLeftMap(m);
								world.AddFrameEndTask(w =>
								{
									if (!m.IsDead && m.IsInWorld)
										m.Dispose();
								});
							}
						}

						if (!anyDeferredExit)
							DisbandTeam(team);
					}
					else if (members.All(m => m.IsDead || m.Disposed || !m.IsInWorld) || currentTick - team.StepStartedTick > 600)
					{
						foreach (var m in members)
						{
							if (!m.IsDead && !m.Disposed && m.IsInWorld)
								world.AddFrameEndTask(w => { if (!m.IsDead && !m.Disposed && m.IsInWorld) m.Dispose(); });
						}

						DisbandTeam(team);
					}

					break;
				}

				case 39: // Set Local Variable
					SetLocalVariable(step.Argument, true);
					AdvanceScriptStep(team);
					break;

				case 40: // Clear Local Variable
					SetLocalVariable(step.Argument, false);
					AdvanceScriptStep(team);
					break;

				case 46: // Attack Specific Building Type: (mode << 16) | buildingTypeIdx
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						team.StepTargetActor = null;
						var bIdx = step.Argument & 0xFFFF;
						if (data.BuildingTypeByIndex.TryGetValue(bIdx, out var bType))
						{
							var target = FindTargetBuildingByType(team.Owner, members[0].CenterPosition, bType, step.Argument >> 16);
							if (target != null)
							{
								var isFriendlyBuilding = target.Owner == team.Owner ||
									(!target.Owner.NonCombatant && team.Owner.IsAlliedWith(target.Owner));
								if (isFriendlyBuilding)
								{
									// Friendly/same-house target (e.g. yr-allies-06 Neutral leaders & guards entering Neutral Parliament):
									// only infantry may enter and vanish into the building; vehicles (e.g. Limo transports) stay outside.
									var infantryMembers = members.Where(m => m.Info.HasTraitInfo<WithInfantryBodyInfo>()).ToList();
									if (infantryMembers.Count == 0)
									{
										AdvanceScriptStep(team);
										return;
									}

									team.StepTargetActor = target;
									foreach (var m in infantryMembers)
									{
										var entryCell = FindClosestBuildingApproachCell(m, target);
										OrderActorMoveTo(m, entryCell, nearEnough: 0);
									}
								}
								else
								{
									foreach (var m in members)
										OrderActorAttackOrMove(m, target, forceAttack: true);
								}
							}
							else
							{
								AdvanceScriptStep(team);
								return;
							}
						}
						else
						{
							AdvanceScriptStep(team);
							return;
						}
					}
					else if (team.StepTargetActor != null)
					{
						var target = team.StepTargetActor;
						if (target.IsDead || !target.IsInWorld)
						{
							team.StepTargetActor = null;
							AdvanceScriptStep(team);
							return;
						}

						var enterRadius = WDist.FromCells(1) + new WDist(512);
						var enterRadiusSq = (long)enterRadius.Length * enterRadius.Length;
						var idleEnterRadius = WDist.FromCells(2) + new WDist(256);
						var idleEnterRadiusSq = (long)idleEnterRadius.Length * idleEnterRadius.Length;
						var timedOut = currentTick - team.StepStartedTick >= 450;
						var remaining = 0;
						foreach (var m in members)
						{
							if (m.IsDead || m.Disposed || !m.IsInWorld || !m.Info.HasTraitInfo<WithInfantryBodyInfo>())
								continue;

							var distSq = MinDistanceToBuildingFootprintSq(m.CenterPosition, target);
							if (distSq <= enterRadiusSq || (currentTick - team.StepStartedTick >= 45 && m.IsIdle && distSq <= idleEnterRadiusSq) || timedOut)
							{
								var entering = m;
								world.AddFrameEndTask(w =>
								{
									if (!entering.IsDead && !entering.Disposed && entering.IsInWorld)
										entering.Dispose();
								});
							}
							else
							{
								if (m.IsIdle && (currentTick - team.StepStartedTick) % 20 == 0)
								{
									var entryCell = FindClosestBuildingApproachCell(m, target);
									OrderActorMoveTo(m, entryCell, nearEnough: 0);
								}

								remaining++;
							}
						}

						if (remaining == 0)
						{
							team.StepTargetActor = null;
							AdvanceScriptStep(team);
						}
					}
					else if (currentTick - team.StepStartedTick >= 45 && members.All(m => m.IsIdle))
					{
						AdvanceScriptStep(team);
					}

					break;
				}

				case 50: // Flash team for N frames
				{
					var (count, interval) = ResolveFlashSchedule(step.Argument);
					foreach (var m in members)
						world.AddFrameEndTask(w => w.Add(new FlashTarget(m, new float3(2.2f, 2.2f, 2.2f), count, interval, holdHalfInterval: true)));
					AdvanceScriptStep(team);
					break;
				}

				case 17: // YR ChangeScript (jump to ScriptTypes[arg])
				{
					if (step.Argument >= 0 && step.Argument < data.ScriptList.Count)
					{
						team.Script = data.ScriptList[step.Argument];
						team.StepIndex = 0;
						team.StepIssued = false;
						team.StepStartedTick = currentTick;
					}
					else
					{
						AdvanceScriptStep(team);
					}

					break;
				}

				case 18: // Undeploy / Stand up (used by Boot Camp scripted GI stand-up)
				{
					foreach (var m in members)
					{
						var deploy = m.TraitOrDefault<GrantConditionOnDeploy>();
						if (deploy != null && deploy.DeployState == DeployState.Deployed)
							deploy.Undeploy();
					}

					AdvanceScriptStep(team);
					break;
				}

				case 41: // YR StopPanic / Regroup
				{
					foreach (var m in members)
						m.CancelActivity();
					AdvanceScriptStep(team);
					break;
				}

				case 56: // YR ChronoshiftToBuilding (teleports team adjacent to enemy building + attacks)
				case 57: // YR ChronoshiftToTarget (teleports team to target class / waypoint + attacks)
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						Actor target = null;
						CPos? destCell = null;

						if (step.Action == 56)
						{
							var bIdx = step.Argument & 0xFFFF;
							data.BuildingTypeByIndex.TryGetValue(bIdx, out var targetType);
							target = !string.IsNullOrEmpty(targetType)
								? FindTargetBuildingByType(team.Owner, members[0].CenterPosition, targetType, step.Argument >> 16)
								: FindNearestEnemyByClass(team.Owner, members[0].CenterPosition, 2);
							destCell = target?.Location;
						}
						else
						{
							if (data.Waypoints.TryGetValue(step.Argument, out var wp))
								destCell = wp;
							else
							{
								target = FindNearestEnemyByClass(team.Owner, members[0].CenterPosition, step.Argument);
								destCell = target?.Location;
							}
						}

						if (destCell.HasValue)
						{
							PlayCampaignSound("Chronosphere", destCell.Value);
							var idx = 0;
							foreach (var m in members)
							{
								var mob = m.TraitOrDefault<Mobile>();
								if (mob != null)
								{
									var cell = FindNearbySpawnCell(destCell.Value, m.Info.Name, idx++);
									var actorToWarp = m;
									world.AddFrameEndTask(w =>
									{
										if (actorToWarp.IsDead || !actorToWarp.IsInWorld)
											return;
										actorToWarp.CancelActivity();
										mob.SetPosition(actorToWarp, cell);
										w.Add(new FlashTarget(actorToWarp, new float3(0.75f, 1.5f, 2.2f), 6, 6, holdHalfInterval: true));
									});
								}

								if (target != null)
									OrderActorAttackOrMove(m, target, forceAttack: true);
								else
									QueueSafeHunt(m);
							}
						}
						else
						{
							AdvanceScriptStep(team);
						}
					}
					else if ((currentTick - team.StepStartedTick >= 30 && members.All(m => m.IsIdle)) ||
						currentTick - team.StepStartedTick >= 600)
					{
						AdvanceScriptStep(team);
					}

					break;
				}

				case 59: // YR AttackStructureAtWaypoint (or garrison defensive structure)
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						if (data.Waypoints.TryGetValue(step.Argument, out var wpCell))
						{
							var target = world.Actors
								.Where(a => !a.IsDead && a.IsInWorld && a.Info.HasTraitInfo<BuildingInfo>() && (a.Location - wpCell).LengthSquared <= 36)
								.OrderBy(a => (a.Location - wpCell).LengthSquared)
								.FirstOrDefault();
							foreach (var m in members)
							{
								var attack = m.TraitsImplementing<AttackBase>().FirstOrDefault(ab => !ab.IsTraitDisabled);
								if (attack != null && target != null && team.Owner.RelationshipWith(target.Owner) == PlayerRelationship.Enemy)
									m.QueueActivity(false, attack.GetAttackActivity(m, AttackSource.Default, Target.FromActor(target), true, true));
								else
									OrderActorAttackMoveTo(m, wpCell);
							}
						}
						else
						{
							AdvanceScriptStep(team);
						}
					}
					else if ((currentTick - team.StepStartedTick >= 30 && members.All(m => m.IsIdle)) ||
						currentTick - team.StepStartedTick >= 600)
					{
						AdvanceScriptStep(team);
					}

					break;
				}

				case 60: // YR EnterGrinder (nearest friendly yagrnd)
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						var grinder = world.Actors
							.Where(a => !a.IsDead && a.IsInWorld && a.Owner.IsAlliedWith(team.Owner) && a.Info.Name.Equals("yagrnd", StringComparison.OrdinalIgnoreCase))
							.OrderBy(a => (a.Location - members[0].Location).LengthSquared)
							.FirstOrDefault();
						if (grinder != null)
						{
							foreach (var m in members)
							{
								var grindable = m.TraitOrDefault<Traits.YrGrindable>();
								var grinderTrait = grinder.TraitOrDefault<Traits.YrGrinder>();
								if (grindable != null && grinderTrait != null && grinderTrait.CanAccept(grinder, m))
									grindable.ResolveOrder(m, new Order("EnterGrinder", m, Target.FromActor(grinder), false));
								else
									OrderActorMoveTo(m, grinder.Location, 2);
							}
						}
						else
						{
							AdvanceScriptStep(team);
						}
					}
					else if ((currentTick - team.StepStartedTick >= 30 && members.All(m => m.IsIdle)) ||
						currentTick - team.StepStartedTick >= 600)
					{
						AdvanceScriptStep(team);
					}

					break;
				}

				case 61: // YR OccupyTankBunker (nearest friendly natbnk; fallback nabnkr/cabunk*)
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						var bunker = world.Actors
							.Where(a => !a.IsDead && a.IsInWorld && a.Owner.IsAlliedWith(team.Owner) &&
								a.Info.Name.Equals("natbnk", StringComparison.OrdinalIgnoreCase) &&
								(a.TraitOrDefault<Cargo>() is not { } bc || bc.CanLoad(members[0])))
							.OrderBy(a => (a.Location - members[0].Location).LengthSquared)
							.FirstOrDefault()
							?? world.Actors
							.Where(a => !a.IsDead && a.IsInWorld && a.Owner.IsAlliedWith(team.Owner) &&
								(a.Info.Name.Equals("nabnkr", StringComparison.OrdinalIgnoreCase) || a.Info.Name.StartsWith("cabunk", StringComparison.OrdinalIgnoreCase)) &&
								(a.TraitOrDefault<Cargo>() is not { } bc || bc.CanLoad(members[0])))
							.OrderBy(a => (a.Location - members[0].Location).LengthSquared)
							.FirstOrDefault();
						if (bunker != null)
						{
							foreach (var m in members)
								OrderActorEnterBuildingOrMove(m, bunker);
						}
						else
						{
							AdvanceScriptStep(team);
						}
					}
					else if ((currentTick - team.StepStartedTick >= 30 && members.All(m => m.IsIdle)) ||
						currentTick - team.StepStartedTick >= 600)
					{
						AdvanceScriptStep(team);
					}

					break;
				}

				case 63: // YR OccupyBattleBunker (nearest friendly nabnkr / cabunk*)
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						var bunker = world.Actors
							.Where(a => !a.IsDead && a.IsInWorld && a.Owner.IsAlliedWith(team.Owner) &&
								(a.Info.Name.Equals("nabnkr", StringComparison.OrdinalIgnoreCase) || a.Info.Name.StartsWith("cabunk", StringComparison.OrdinalIgnoreCase)) &&
								(a.TraitOrDefault<Cargo>() is not { } bc || bc.CanLoad(members[0])))
							.OrderBy(a => (a.Location - members[0].Location).LengthSquared)
							.FirstOrDefault();
						if (bunker != null)
						{
							foreach (var m in members)
								OrderActorEnterBuildingOrMove(m, bunker);
						}
						else
						{
							AdvanceScriptStep(team);
						}
					}
					else if ((currentTick - team.StepStartedTick >= 30 && members.All(m => m.IsIdle)) ||
						currentTick - team.StepStartedTick >= 600)
					{
						AdvanceScriptStep(team);
					}

					break;
				}

				case 62: // YR EnterBioReactor (nearest friendly yapowr)
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						var reactor = world.Actors
							.Where(a => !a.IsDead && a.IsInWorld && a.Owner.IsAlliedWith(team.Owner) && a.Info.Name.Equals("yapowr", StringComparison.OrdinalIgnoreCase) &&
								(a.TraitOrDefault<Cargo>() is not { } rc || rc.CanLoad(members[0])))
							.OrderBy(a => (a.Location - members[0].Location).LengthSquared)
							.FirstOrDefault();
						if (reactor != null)
						{
							foreach (var m in members)
								OrderActorEnterBuildingOrMove(m, reactor);
						}
						else
						{
							AdvanceScriptStep(team);
						}
					}
					else if ((currentTick - team.StepStartedTick >= 30 && members.All(m => m.IsIdle)) ||
						currentTick - team.StepStartedTick >= 600)
					{
						AdvanceScriptStep(team);
					}

					break;
				}

				case 64: // YR GarrisonStructure (move infantry into nearest neutral/allied garrisonable building, incl. YR YrBattleFortress)
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						var garBldg = world.Actors
							.Where(a => !a.IsDead && a.IsInWorld &&
								a.Info.HasTraitInfo<BuildingInfo>() &&
								(a.Info.HasTraitInfo<AttackGarrisonedInfo>() ||
								a.Info.HasTraitInfo<Traits.YrBattleFortressInfo>() ||
								(a.Info.TraitInfoOrDefault<CargoInfo>()?.AllowNeutralGarrison == true)) &&
								(a.Owner.NonCombatant || a.Owner.IsAlliedWith(team.Owner)) &&
								(a.TraitOrDefault<Cargo>() is not { } gc || gc.CanLoad(members[0])))
							.OrderBy(a => (a.Location - members[0].Location).LengthSquared)
							.FirstOrDefault();
						if (garBldg != null)
						{
							foreach (var m in members)
								OrderActorEnterBuildingOrMove(m, garBldg);
						}
						else
						{
							AdvanceScriptStep(team);
						}
					}
					else if ((currentTick - team.StepStartedTick >= 30 && members.All(m => m.IsIdle)) ||
						currentTick - team.StepStartedTick >= 600)
					{
						AdvanceScriptStep(team);
					}

					break;
				}

				default:
					if (!TryExecutePhobosScriptStep(team, step, members))
					{
						RecordWarning($"UnhandledScriptStep:{step.Action} in Script {team.Script?.Id} ({team.Script?.Name})");
						AdvanceScriptStep(team);
					}

					break;
			}
		}

		void HandleCompletedAircraftTeam(ActiveTeam team)
		{
			foreach (var member in team.Members)
			{
				if (member == null || member.IsDead || !member.IsInWorld)
					continue;

				var airInfo = member.Info.TraitInfoOrDefault<AircraftInfo>();
				if (airInfo == null || !airInfo.CrashIfNoResupplier)
					continue;

				if (ReturnToBase.ChooseResupplier(member, false) == null)
				{
					// Queue FlyOffMap + RemoveSelf after any still-finishing Fly activity so scripted
					// fighters never become idle without a pad and self-destruct mid-air.
					var hasExitQueued = false;
					for (var act = member.CurrentActivity; act != null; act = act.NextActivity)
					{
						if (act is FlyOffMap || act is RemoveSelf)
						{
							hasExitQueued = true;
							break;
						}
					}

					if (!hasExitQueued)
					{
						member.QueueActivity(true, new FlyOffMap(member));
						member.QueueActivity(true, new RemoveSelf());
					}
				}
			}
		}

		void AdvanceScriptStep(ActiveTeam team)
		{
			team.StepIndex++;
			team.StepIssued = false;
			team.StepStartedTick = currentTick;
		}

		CPos? FindUnloadBeachCell(Actor transport, Cargo cargo)
		{
			var mobile = transport.TraitOrDefault<Mobile>();
			if (mobile == null)
				return null;

			var allowed = cargo.Info.UnloadTerrainTypes;
			for (var r = 1; r <= 8; r++)
			{
				foreach (var c in world.Map.FindTilesInAnnulus(transport.Location, r, r))
				{
					if (!world.Map.ContainsPlayableCell(c))
						continue;
					if (allowed.Count > 0 && !allowed.Contains(world.Map.GetTerrainInfo(c).Type))
						continue;
					if (mobile.CanEnterCell(c, ignoreActor: transport, check: BlockedByActor.Immovable))
						return c;
				}
			}

			return null;
		}

		void ForceUnloadRemainingCargo(Actor transport, Cargo cargo)
		{
			var origin = transport.Location;
			var offsetIdx = 0;
			var toAdd = new List<(Actor Actor, CPos Cell)>();
			while (!cargo.IsEmpty())
			{
				var passenger = cargo.Unload(transport);
				if (passenger == null)
					break;

				var cell = FindNearbySpawnCell(origin, passenger.Info.Name, ++offsetIdx);
				toAdd.Add((passenger, cell));
			}

			if (toAdd.Count == 0)
				return;

			world.AddFrameEndTask(w =>
			{
				foreach (var (p, cell) in toAdd)
				{
					if (p.IsDead || p.IsInWorld)
						continue;

					var pos = p.TraitOrDefault<IPositionable>();
					if (pos != null)
					{
						var sub = pos.GetAvailableSubCell(cell);
						pos.SetPosition(p, cell, sub != SubCell.Invalid ? sub : SubCell.Any);
					}

					w.Add(p);
				}
			});
		}

		void OrderActorEnterBuildingOrMove(Actor actor, Actor building)
		{
			var passenger = actor.TraitOrDefault<Passenger>();
			var cargo = building.TraitOrDefault<Cargo>();
			if (passenger != null && cargo != null && cargo.CanLoad(actor))
			{
				((IResolveOrder)passenger).ResolveOrder(actor, new Order("EnterTransport", actor, Target.FromActor(building), false));
				return;
			}

			OrderActorMoveTo(actor, building.Location, 2);
		}

		void OrderActorMoveTo(Actor actor, CPos cell, int nearEnough = 2, int columnIndex = 0, HashSet<CPos> reservedEntryCells = null)
		{
			if (actor.Info.HasTraitInfo<AircraftInfo>())
			{
				var airInfo = actor.Info.TraitInfo<AircraftInfo>();
				var pos = world.Map.CenterOfCell(cell) + new WVec(0, 0, airInfo.CruiseAltitude.Length);
				actor.QueueActivity(false, new Fly(actor, Target.FromPos(pos)));
				return;
			}

			var mobile = actor.TraitOrDefault<Mobile>();
			if (mobile != null)
			{
				var dest = world.Map.ContainsPlayableCell(cell)
					? cell
					: FindNearestPlayableCell(cell, mobile, 12);

				if (world.Map.ContainsPlayableCell(actor.Location)
					&& RA2ScriptRunner.UsesChronoTeleportMovement(actor.Info)
					&& (actor.Owner.IsBot || actor.Owner.Shroud.IsExplored(dest)))
				{
					foreach (var resolver in actor.TraitsImplementing<IResolveOrder>())
					{
						if (resolver.GetType().Name == "PortableChrono")
						{
							resolver.ResolveOrder(actor, new Order("PortableChronoTeleport", actor, Target.FromCell(world, dest), false));
							return;
						}
					}
				}
				if (!world.Map.ContainsPlayableCell(actor.Location))
				{
					var entry = FindNearestPlayableEntryCell(actor.Location, dest, mobile, reservedEntryCells);
					if (entry.HasValue)
					{
						reservedEntryCells?.Add(entry.Value);
						var endPos = world.Map.CenterOfCell(entry.Value);
						var stagger = columnIndex > 0 ? Math.Min(columnIndex * 2, 16) : 0;
						var queued = false;
						if (stagger > 0)
						{
							actor.QueueActivity(false, new Wait(stagger));
							queued = true;
						}

						// Use uninterruptible CampaignEntryDrag so SetPosition(entry) always executes on arrival
						// even if a later trigger (e.g. AllToHunt) calls QueueActivity(false, ...) mid-entry.
						actor.QueueActivity(queued, new CampaignEntryDrag(mobile, entry.Value, endPos));
						actor.QueueActivity(true, mobile.MoveTo(dest, nearEnough));
						return;
					}
				}

				if (columnIndex > 0 && !mobile.Info.LocomotorInfo.SharesCell)
				{
					actor.QueueActivity(false, new Wait(Math.Min(columnIndex * 4, 24)));
					actor.QueueActivity(true, mobile.MoveTo(dest, nearEnough));
				}
				else
					actor.QueueActivity(false, mobile.MoveTo(dest, nearEnough));
				return;
			}

			var move = actor.TraitOrDefault<IMove>();
			if (move != null)
				actor.QueueActivity(false, move.MoveTo(cell, nearEnough));
		}

		CPos FindNearestPlayableCell(CPos target, Mobile mobile, int maxRadius, HashSet<CPos> reservedCells = null)
		{
			CPos? fallback = null;
			for (var r = 1; r <= maxRadius; r++)
			{
				foreach (var c in world.Map.FindTilesInAnnulus(target, r, r))
				{
					if (!world.Map.ContainsPlayableCell(c) || !mobile.CanEnterCell(c, ignoreActor: null, check: BlockedByActor.None))
						continue;

					if (reservedCells == null || !reservedCells.Contains(c))
						return c;

					fallback ??= c;
				}
			}

			return fallback ?? target;
		}

		CPos FindBestPlayableExitCell(CPos exitWpCell, CPos fromCell, Mobile mobile, int maxRadius, HashSet<CPos> reservedCells)
		{
			var bestClear = (CPos?)null;
			var bestClearScore = int.MaxValue;
			var bestFree = (CPos?)null;
			var bestFreeScore = int.MaxValue;
			CPos? fallback = null;
			var minWpDistSq = int.MaxValue;

			// First pass: find the closest playable distance to the off-map exit waypoint so all candidates stay on the exit edge.
			for (var r = 1; r <= maxRadius && minWpDistSq == int.MaxValue; r++)
			{
				foreach (var c in world.Map.FindTilesInAnnulus(exitWpCell, r, r))
				{
					if (world.Map.ContainsPlayableCell(c) && mobile.CanEnterCell(c, ignoreActor: null, check: BlockedByActor.None))
					{
						var dSq = (c - exitWpCell).LengthSquared;
						if (dSq < minWpDistSq)
							minWpDistSq = dSq;
					}
				}
			}

			if (minWpDistSq == int.MaxValue)
				return exitWpCell;

			// Second pass: pick an edge cell near the exit waypoint that minimizes crossing from fromCell
			// and preserves >= 2-cell lateral spacing between simultaneously exiting ships.
			var maxAllowedWpDistSq = minWpDistSq + 100;
			var searchMaxR = Math.Min(maxRadius, (int)Math.Ceiling(Math.Sqrt(maxAllowedWpDistSq)) + 1);
			for (var r = 1; r <= searchMaxR; r++)
			{
				foreach (var c in world.Map.FindTilesInAnnulus(exitWpCell, r, r))
				{
					var wpDistSq = (c - exitWpCell).LengthSquared;
					if (wpDistSq > maxAllowedWpDistSq)
						continue;
					if (!world.Map.ContainsPlayableCell(c) || !mobile.CanEnterCell(c, ignoreActor: null, check: BlockedByActor.None))
						continue;

					fallback ??= c;

					var isReserved = false;
					var tooClose = false;
					if (reservedCells != null)
					{
						foreach (var rc in reservedCells)
						{
							var sepSq = (c - rc).LengthSquared;
							if (sepSq == 0)
							{
								isReserved = true;
								tooClose = true;
								break;
							}

							if (sepSq < 4)
								tooClose = true;
						}
					}

					if (isReserved)
						continue;

					// Weight travel distance from this ship's lane + proximity to exit waypoint so parallel ships never cross.
					var score = (c - fromCell).LengthSquared + wpDistSq * 2;
					if (!tooClose && score < bestClearScore)
					{
						bestClearScore = score;
						bestClear = c;
					}
					else if (score < bestFreeScore)
					{
						bestFreeScore = score;
						bestFree = c;
					}
				}
			}

			return bestClear ?? bestFree ?? fallback ?? exitWpCell;
		}

		static bool IsActorExitingOffMap(Actor actor)
		{
			if (actor == null)
				return false;

			var act = actor.CurrentActivity;
			while (act != null)
			{
				if (act is CampaignExitDrag || act is FlyOffMap)
					return true;
				act = act.NextActivity;
			}

			return false;
		}

		void StartActorOffMapExit(Actor member, CPos exitWpCell, CPos baseEdgeCell)
		{
			assignedExitEdgeCells.Remove(member.ActorID);
			NotifyActorLeftMap(member);

			var exitMob = member.TraitOrDefault<Mobile>();
			if (exitMob == null)
				return;

			// Compute a parallel lane-preserving off-map exit vector so multiple ships glide straight off-screen
			// in parallel instead of converging sideways onto a single point.
			var outVec = exitWpCell - baseEdgeCell;
			if (outVec == CVec.Zero)
				outVec = exitWpCell - member.Location;

			var endCell = member.Location + outVec;
			for (var step = 0; step < 6 && world.Map.ContainsPlayableCell(endCell); step++)
				endCell += outVec;

			if (world.Map.ContainsPlayableCell(endCell))
				endCell = exitWpCell;

			var endPos = world.Map.CenterOfCell(endCell);
			member.QueueActivity(false, new CampaignExitDrag(exitMob, endPos));
			member.QueueActivity(true, new RemoveSelf());
		}

		static bool IsActorEnteringFromOffMap(Actor actor)
		{
			if (actor == null)
				return false;

			var act = actor.CurrentActivity;
			while (act != null)
			{
				if (act is CampaignEntryDrag)
					return true;
				act = act.NextActivity;
			}

			return false;
		}

		sealed class CampaignEntryDrag : Activity
		{
			readonly Mobile mobile;
			readonly CPos entryCell;
			readonly WPos endPos;
			WPos startPos;
			int ticks;
			int tick;

			public CampaignEntryDrag(Mobile mobile, CPos entryCell, WPos endPos)
			{
				this.mobile = mobile;
				this.entryCell = entryCell;
				this.endPos = endPos;
				IsInterruptible = false;
			}

			protected override void OnFirstRun(Actor self)
			{
				startPos = self.CenterPosition;
				var delta = endPos - startPos;
				// Use base cruising speed (mobile.Info.Speed), NOT MovementSpeedForCell, because AccelerationModifier
				// reports 0% speed at spawn and would otherwise clamp every naval/transport Drag entry to 150 ticks (6s)!
				var speed = Math.Max(1, mobile.Info.Speed);
				ticks = Math.Clamp(delta.HorizontalLength / speed, 1, 90);
				if (delta.HorizontalLengthSquared != 0)
					mobile.Facing = delta.Yaw;
			}

			public override bool Tick(Actor self)
			{
				tick++;
				if (tick >= ticks)
				{
					if (!self.IsDead && self.IsInWorld)
					{
						var sub = mobile.GetAvailableSubCell(entryCell);
						mobile.SetPosition(self, entryCell, sub != SubCell.Invalid ? sub : SubCell.Any);
					}

					return true;
				}

				var pos = WPos.Lerp(startPos, endPos, tick, ticks);
				mobile.SetCenterPosition(self, pos);
				return false;
			}
		}

		sealed class CampaignExitDrag : Activity
		{
			readonly Mobile mobile;
			readonly WPos endPos;
			WPos startPos;
			int ticks;
			int tick;

			public CampaignExitDrag(Mobile mobile, WPos endPos)
			{
				this.mobile = mobile;
				this.endPos = endPos;
				IsInterruptible = false;
			}

			protected override void OnFirstRun(Actor self)
			{
				// Capture startPos and release cell influence ONLY after any uninterruptible MovePart completes,
				// guaranteeing a seamless forward glide off-map with zero backward snap/shift.
				mobile.RemoveInfluence();
				startPos = self.CenterPosition;
				var delta = endPos - startPos;
				var speed = Math.Max(1, mobile.Info.Speed);
				ticks = Math.Max(8, delta.HorizontalLength / speed);
				if (delta.HorizontalLengthSquared != 0)
					mobile.Facing = delta.Yaw;
			}

			public override bool Tick(Actor self)
			{
				tick++;
				var pos = WPos.Lerp(startPos, endPos, Math.Min(tick, ticks), ticks);
				mobile.SetCenterPosition(self, pos);
				return tick >= ticks;
			}
		}

		void NudgeBlockingFriendlyUnits(Actor transport)
		{
			foreach (var adj in world.Map.FindTilesInAnnulus(transport.Location, 1, 1))
			{
				if (!world.Map.ContainsPlayableCell(adj))
					continue;
				foreach (var other in world.ActorMap.GetActorsAt(adj))
				{
					if (other == transport || other.IsDead || !other.IsInWorld || other.Owner != transport.Owner || !other.IsIdle)
						continue;
					if (other.Info.HasTraitInfo<CargoInfo>() || other.TraitOrDefault<Mobile>() is not { } otherMob)
						continue;

					var away = adj + (adj - transport.Location);
					if (world.Map.ContainsPlayableCell(away) && otherMob.CanEnterCell(away, ignoreActor: null, check: BlockedByActor.All))
						other.QueueActivity(false, otherMob.MoveTo(away, 0));
				}
			}
		}

		CPos? FindNearestPlayableEntryCell(CPos start, CPos dest, Mobile mobile, HashSet<CPos> reservedEntryCells = null)
		{
			var bestScore = int.MaxValue;
			CPos? best = null;
			for (var r = 1; r <= 12; r++)
			{
				foreach (var c in world.Map.FindTilesInAnnulus(start, r, r))
				{
					if (!world.Map.ContainsPlayableCell(c))
						continue;
					if (reservedEntryCells != null && reservedEntryCells.Contains(c))
						continue;
					if (!mobile.CanEnterCell(c, ignoreActor: null, check: BlockedByActor.None))
						continue;

					var score = (c - start).LengthSquared * 4 + (c - dest).LengthSquared;
					if (score < bestScore)
					{
						bestScore = score;
						best = c;
					}
				}

				if (best.HasValue)
					return best;
			}

			// Fallback ignoring reservedEntryCells if edge is narrow
			if (reservedEntryCells != null && reservedEntryCells.Count > 0)
				return FindNearestPlayableEntryCell(start, dest, mobile, null);

			return null;
		}

		void OrderActorAttackOrMove(Actor actor, Actor target, bool forceAttack = false)
		{
			var targetObj = Target.FromActor(target);
			var attackBases = actor.TraitsImplementing<AttackBase>().ToArray();
			if (attackBases.Length > 0 && targetObj.IsValidFor(actor))
			{
				foreach (var atk in attackBases)
					atk.AttackTarget(targetObj, AttackSource.Default, false, true, forceAttack);
				return;
			}

			var move = actor.TraitOrDefault<IMove>();
			if (move != null)
				actor.QueueActivity(false, new AttackMoveActivity(actor, () => move.MoveTo(target.Location, 2)));
		}

		Actor FindBestTargetNearCell(Player attackerOwner, CPos cell, int radiusCells)
		{
			var center = world.Map.CenterOfCell(cell);
			return world.FindActorsInCircle(center, WDist.FromCells(radiusCells))
				.Where(a => !a.IsDead && a.IsInWorld && a.Info.HasTraitInfo<IHealthInfo>() &&
					(attackerOwner.RelationshipWith(a.Owner) == PlayerRelationship.Enemy || a.Info.HasTraitInfo<BuildingInfo>()))
				.OrderBy(a => attackerOwner.RelationshipWith(a.Owner) == PlayerRelationship.Enemy ? 0 : 1)
				.ThenBy(a => (a.CenterPosition - center).HorizontalLengthSquared)
				.FirstOrDefault();
		}

		Actor FindTargetBuildingByType(Player attackerOwner, WPos fromPos, string buildingType, int mode)
		{
			var candidates = world.Actors
				.Where(a => !a.IsDead && a.IsInWorld &&
					a.Info.Name.Equals(buildingType, StringComparison.OrdinalIgnoreCase))
				.ToList();

			if (candidates.Count == 0)
				return null;

			// Prefer hostile buildings if present, otherwise any matching building (e.g. Statue of Liberty / Paris Tower)
			var hostile = candidates.Where(a => attackerOwner.RelationshipWith(a.Owner) == PlayerRelationship.Enemy).ToList();
			var pool = hostile.Count > 0 ? hostile : candidates;

			return mode == 3
				? pool.OrderByDescending(a => (a.CenterPosition - fromPos).HorizontalLengthSquared).First()
				: pool.OrderBy(a => (a.CenterPosition - fromPos).HorizontalLengthSquared).First();
		}

		Actor FindNearestEnemyByClass(Player owner, WPos fromPos, int targetClass)
		{
			return world.Actors
				.Where(a => !a.IsDead && a.IsInWorld &&
					owner.RelationshipWith(a.Owner) == PlayerRelationship.Enemy &&
					a.Info.HasTraitInfo<IHealthInfo>() &&
					MatchesTargetClass(a, targetClass))
				.OrderBy(a => (a.CenterPosition - fromPos).HorizontalLengthSquared)
				.FirstOrDefault();
		}

		CPos FindClosestBuildingApproachCell(Actor mover, Actor building)
		{
			var mobile = mover.TraitOrDefault<Mobile>();
			var fromPos = mover.CenterPosition;
			var bestCell = world.Map.CellContaining(building.CenterPosition);
			var bestDistSq = long.MaxValue;

			foreach (var adj in OpenRA.Mods.Common.Util.AdjacentCells(world, Target.FromActor(building)))
			{
				if (!world.Map.Contains(adj))
					continue;
				if (mobile != null && !mobile.CanEnterCell(adj, null, BlockedByActor.Immovable))
					continue;

				var d = (world.Map.CenterOfCell(adj) - fromPos).HorizontalLengthSquared;
				if (d < bestDistSq)
				{
					bestDistSq = d;
					bestCell = adj;
				}
			}

			return bestCell;
		}

		long MinDistanceToBuildingFootprintSq(WPos pos, Actor building)
		{
			var bestSq = (pos - building.CenterPosition).HorizontalLengthSquared;
			if (building.OccupiesSpace == null)
				return bestSq;

			foreach (var (cell, _) in building.OccupiesSpace.OccupiedCells())
			{
				var d = (pos - world.Map.CenterOfCell(cell)).HorizontalLengthSquared;
				if (d < bestSq)
					bestSq = d;
			}

			return bestSq;
		}

		static bool MatchesTargetClass(Actor a, int targetClass)
		{
			return targetClass switch
			{
				2 => a.Info.HasTraitInfo<BuildingInfo>(),
				3 => a.Info.HasTraitInfo<HarvesterInfo>(),
				4 => a.Info.HasTraitInfo<WithInfantryBodyInfo>(),
				5 => a.Info.HasTraitInfo<MobileInfo>() && !a.Info.HasTraitInfo<WithInfantryBodyInfo>(),
				6 => a.Info.HasTraitInfo<BuildingInfo>() && a.Info.HasTraitInfo<ProductionInfo>(),
				7 => a.Info.HasTraitInfo<BuildingInfo>() && a.Info.HasTraitInfo<AttackBaseInfo>(),
				8 => a.Info.HasTraitInfo<AttackBaseInfo>(),
				9 => a.Info.HasTraitInfo<BuildingInfo>() && (a.Info.TraitInfoOrDefault<PowerInfo>()?.Amount ?? 0) > 0,
				_ => a.Info.HasTraitInfo<BuildingInfo>() || a.Info.HasTraitInfo<MobileInfo>() || a.Info.HasTraitInfo<AircraftInfo>()
			};
		}
	}
}
