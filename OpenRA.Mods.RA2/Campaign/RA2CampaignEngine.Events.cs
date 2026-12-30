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
		void SpringTagEvent(string tagId, int eventType, Actor sourceActor, int actorHouseIndex = -1)
		{
			if (!triggersByTag.TryGetValue(tagId, out var list))
				return;

			foreach (var tr in list)
			{
				if (!tr.Enabled || tr.Destroyed)
					continue;

				var matched = false;
				for (var i = 0; i < tr.Data.Events.Count; i++)
				{
					var ev = tr.Data.Events[i];
					if (ev.Type != eventType)
						continue;

					// Event 41 is FirstDamagedAnySource (Param2Int=0 is NOT a house filter); only house-scoped events check Param2Int.
					if ((eventType == 1 || eventType == 2 || eventType == 25 || eventType == 26 || eventType == 44 || eventType == 59) &&
						ev.Param2Int != -1 && actorHouseIndex != -1 && ev.Param2Int != actorHouseIndex &&
						ResolvePlayerByIndex(ev.Param2Int) != ResolvePlayerByIndex(actorHouseIndex))
						continue;

					tr.EventLatched[i] = true;
					matched = true;
				}

				if (matched)
					TryFireTrigger(tr, tagId, sourceActor);
			}
		}

		void ITick.Tick(Actor self)
		{
			if (!initialized || data == null)
				return;

			currentTick++;
			tickSpawnReservedVehicles.Clear();
			tickSpawnReservedInfantry.Clear();
			if (pendingOwnerChanges.Count > 0)
				pendingOwnerChanges.Clear();
			if (pendingAddedActors.Count > 0)
				pendingAddedActors.RemoveAll(a => a == null || a.IsDead || a.Disposed || a.IsInWorld);

			if (missionTimerActive && missionTimerRunning && missionTimerTicks > 0)
				missionTimerTicks--;

			if (radarBlackoutRemainingTicks > 0)
				radarBlackoutRemainingTicks--;

			if (chronoScreenEffectRemainingTicks > 0)
				chronoScreenEffectRemainingTicks--;

			TickActiveCampaignStorms();

			UpdateMissionTimerHud();

			TickEvaSpeechQueue();

			EvaluateCellTags();

			// Advance active Teams and Scripts before polling triggers so synchronous LocalVar clears take effect
			TickActiveTeams();

			EvaluateTriggers();

			TickCameraPan();

			TickAITriggers();

			TickBaseNodeProduction();

			TickSuperweaponTargets();

			RecomputeSyncHash();
		}

		void TickSuperweaponTargets()
		{
			if (superweaponTargetWaypoints.Count == 0 || currentTick % 25 != 0)
				return;

			foreach (var kv in superweaponTargetWaypoints)
			{
				var house = kv.Key;
				if (house == null || house == HumanPlayer || house.NonCombatant)
					continue;
				if (!data.Waypoints.TryGetValue(kv.Value, out var cell))
					continue;

				var spm = house.PlayerActor.TraitOrDefault<SupportPowerManager>();
				if (spm == null)
					continue;

				foreach (var inst in spm.Powers.Values)
				{
					if (!inst.Ready || inst.Disabled)
						continue;

					inst.Activate(new Order(inst.Key, house.PlayerActor, Target.FromCell(world, cell), false));
					break;
				}
			}
		}

		void UpdateMissionTimerHud()
		{
			if (worldRenderer == null || Ui.Root == null)
				return;

			if (!missionTimerActive)
			{
				if (missionTimerWidget != null)
					missionTimerWidget.Visible = false;
				return;
			}

			if (missionTimerWidget == null)
			{
				var root = Ui.Root.GetOrNull("INGAME_ROOT");
				if (root == null)
					return;

				missionTimerWidget = new LabelWidget
				{
					Id = "RA2_MISSION_TIMER",
					Font = "YRMenu",
					TextColor = Color.Yellow,
					Shadow = true,
					Align = TextAlign.Right,
					Bounds = new Rectangle(Math.Max(16, Game.Renderer.Resolution.Width - 460), 14, 280, 24)
				};
				root.AddChild(missionTimerWidget);
			}

			missionTimerWidget.Visible = true;
			var secs = Math.Max(0, (missionTimerTicks + ClassicEventTicksPerUnit - 1) / ClassicEventTicksPerUnit);
			var mins = secs / 60;
			var rem = secs % 60;
			missionTimerWidget.Text = $"{missionTimerText}: {mins:D2}:{rem:D2}";
		}

		void EvaluateCellTags()
		{
			if (data.CellTags.Count == 0)
				return;

			var checkAirEvent59 = false;
			foreach (var kv in data.CellTags)
			{
				var cell = kv.Key;
				var tagId = kv.Value;

				if (!triggersByTag.TryGetValue(tagId, out var trList))
					continue;

				// Fast skip if no trigger attached to this celltag is currently enabled
				var anyEnabled = false;
				for (var i = 0; i < trList.Count; i++)
				{
					var tr = trList[i];
					if (tr.Enabled && !tr.Destroyed)
					{
						anyEnabled = true;
						if (!checkAirEvent59)
						{
							for (var e = 0; e < tr.Data.Events.Count; e++)
							{
								if (tr.Data.Events[e].Type == 59)
								{
									checkAirEvent59 = true;
									break;
								}
							}
						}
					}
				}

				if (!anyEnabled)
					continue;

				foreach (var actor in world.ActorMap.GetActorsAt(cell))
				{
					if (actor.IsDead || !actor.IsInWorld)
						continue;

					if (lastActorCellForCellTags.TryGetValue(actor.ActorID, out var prevCell) && prevCell == cell)
						continue;

					lastActorCellForCellTags[actor.ActorID] = cell;

					if (!houseDataByPlayer.TryGetValue(actor.Owner, out var hd))
						continue;

					SpringTagEvent(tagId, 1, actor, hd.Index);
					SpringTagEvent(tagId, 24, actor, hd.Index);
					SpringTagEvent(tagId, 59, actor, hd.Index);
					SpringPhobosCellEntryEvent(tagId, actor, hd.Index);
				}
			}

			// YR Event 59 (EnteredOrOverflownBy): iterate only Aircraft trait list instead of all static map actors
			if (checkAirEvent59)
			{
				foreach (var pair in world.ActorsWithTrait<Aircraft>())
				{
					var air = pair.Actor;
					if (air.IsDead || !air.IsInWorld)
						continue;
					if (!data.CellTags.TryGetValue(air.Location, out var airTagId))
						continue;
					if (lastActorCellForCellTags.TryGetValue(air.ActorID, out var prevAirCell) && prevAirCell == air.Location)
						continue;
					lastActorCellForCellTags[air.ActorID] = air.Location;
					if (!houseDataByPlayer.TryGetValue(air.Owner, out var ahd))
						continue;
					SpringTagEvent(airTagId, 59, air, ahd.Index);
				}
			}

			// Event 25 (CrossedHorizontalLine: same iso Y) and Event 26 (CrossedVerticalLine: same iso X)
			// Verified RA2 1.006 FootClass::Per_Cell_Process.
			if (hLineCellTags.Count > 0 || vLineCellTags.Count > 0)
			{
				var activeH = hLineCellTags.Count > 0 && hLineCellTags.Any(x => IsAnyTagTriggerEnabled(x.TagId));
				var activeV = vLineCellTags.Count > 0 && vLineCellTags.Any(x => IsAnyTagTriggerEnabled(x.TagId));
				if (activeH || activeV)
				{
					void CheckActorLineCross(Actor actor)
					{
						if (actor.IsDead || !actor.IsInWorld)
							return;
						if (lastActorCellForCellTags.TryGetValue(actor.ActorID, out var prevLineCell) && prevLineCell == actor.Location)
							return;
						lastActorCellForCellTags[actor.ActorID] = actor.Location;
						if (!houseDataByPlayer.TryGetValue(actor.Owner, out var hd))
							return;

						if (activeH)
						{
							var ay = actor.Location.Y;
							for (var i = 0; i < hLineCellTags.Count; i++)
								if (hLineCellTags[i].Y == ay)
									SpringTagEvent(hLineCellTags[i].TagId, 25, actor, hd.Index);
						}

						if (activeV)
						{
							var ax = actor.Location.X;
							for (var i = 0; i < vLineCellTags.Count; i++)
								if (vLineCellTags[i].X == ax)
									SpringTagEvent(vLineCellTags[i].TagId, 26, actor, hd.Index);
						}
					}

					foreach (var pair in world.ActorsWithTrait<Mobile>())
						CheckActorLineCross(pair.Actor);
					foreach (var pair in world.ActorsWithTrait<Aircraft>())
						CheckActorLineCross(pair.Actor);
				}
			}
		}

		bool IsAnyTagTriggerEnabled(string tagId)
		{
			if (!triggersByTag.TryGetValue(tagId, out var trList))
				return false;
			for (var i = 0; i < trList.Count; i++)
				if (trList[i].Enabled && !trList[i].Destroyed)
					return true;
			return false;
		}

		void EvaluateTriggers()
		{
			for (var i = 0; i < triggerOrder.Count; i++)
			{
				var tr = triggerOrder[i];
				if (!tr.Enabled || tr.Destroyed)
					continue;

				// Resolve tag ID referencing this trigger (including non-head triggers in LinkedTriggerId chains)
				primaryTagByTriggerId.TryGetValue(tr.Data.Id, out var tagId);

				TryFireTrigger(tr, tagId, null);
			}

			// Evaluate newly enabled immediate triggers (e.g. EV=13,0 or EV=8) on the same tick
			// without allowing any trigger to fire twice in the same tick.
			const int MaxImmediateCascadePerTick = 32;
			var cascadeCount = 0;
			while (pendingImmediateTriggers.Count > 0 && cascadeCount < MaxImmediateCascadePerTick)
			{
				var tr = pendingImmediateTriggers.Dequeue();
				if (!tr.Enabled || tr.Destroyed || tr.LastFiredTick == currentTick)
					continue;

				primaryTagByTriggerId.TryGetValue(tr.Data.Id, out var tagId);
				TryFireTrigger(tr, tagId, null);
				cascadeCount++;
			}

			if (pendingImmediateTriggers.Count > 0)
				pendingImmediateTriggers.Clear();
		}

		bool EvaluateEventCondition(TriggerRuntime tr, int index)
		{
			var ev = tr.Data.Events[index];
			switch (ev.Type)
			{
				case 0: // NoEvent
					return false;

				case 1: // EnteredBy
				case 2: // SpiedBy
				case 3: // ThievedBy
				case 4: // DiscoveredByPlayer
				case 6: // AttackedByAnybody
				case 7: // DestroyedByPlayer
				case 19: // BuildBuildingType
				case 20: // BuildUnitType
				case 21: // BuildInfantryType
				case 22: // BuildAircraftType
				case 23: // LeavesMap
				case 24: // ZoneEntryBy
				case 25: // CrossedHorizontalLine
				case 26: // CrossedVerticalLine
				case 29: // DestroyedByAnybody
				case 31: // BridgeDestroyed
				case 33: // SelectedByPlayer
				case 38: // FirstDamagedCombatOnly
				case 39: // YellowHealth (<= 50%)
				case 40: // RedHealth (<= 25%)
				case 41: // FirstDamagedAnySource
				case 42: // HalfHealthAnySource
				case 43: // YR QuarterHealth (<= 25%)
				case 44: // AttackedByHouse / Captured
				case 48: // DestroyedByAnything
				case 49: // PickupCrate
				case 53: // SpyAsHouse
				case 54: // SpyAsInfantry
				case 59: // YR EnteredOrOverflownBy
				case 604: // Phobos TechnoTypeEnteredCell
					return tr.EventLatched[index];

				case 12: // CreditsExceed >= Param
				{
					var house = ResolvePlayer(tr.Data.House);
					var res = house?.PlayerActor.TraitOrDefault<PlayerResources>();
					return res != null && (res.Cash + res.Resources) >= ev.Param2Int;
				}

				case 18: // CiviliansEvacuated
					return civiliansEvacuatedCount > 0;

				case 34: // ComesNearWaypoint
				{
					if (!data.Waypoints.TryGetValue(ev.Param2Int, out var wpCell))
						return false;
					var house = ResolvePlayer(tr.Data.House);
					var center = world.Map.CenterOfCell(wpCell);
					return world.FindActorsInCircle(center, WDist.FromCells(3))
						.Any(a => !a.IsDead && a.IsInWorld && (house == null || a.Owner == house));
				}

				case 35: // EnemyInSpotlight
				{
					var house = ResolvePlayer(tr.Data.House);
					foreach (var pair in world.ActorsWithTrait<AresSpotlight>())
					{
						if (pair.Actor.IsDead || !pair.Actor.IsInWorld || !pair.Trait.IsActive)
							continue;
						if (house != null && pair.Actor.Owner != house)
							continue;
						if (world.FindActorsInCircle(pair.Actor.CenterPosition, pair.Trait.Info.Distance + pair.Trait.Info.Radius)
							.Any(e => !e.IsDead && e.IsInWorld && pair.Actor.Owner.RelationshipWith(e.Owner) == PlayerRelationship.Enemy))
							return true;
					}

					return false;
				}

				case 45: // AmbientLightBelow
					return campaignAmbientLight <= ev.Param2Int;

				case 46: // AmbientLightAbove
					return campaignAmbientLight >= ev.Param2Int;

				case 50: // PickupCrateAny
					return anyCratePickedUp || tr.EventLatched[index];

				case 5: // HouseDiscovered
				{
					var p = ResolvePlayerByIndex(ev.Param2Int);
					return p != null && discoveredHouses.Contains(p);
				}

				case 8: // AnyEvent (always true once trigger is enabled)
					return true;

				case 9: // DestroyedUnitsAll (units + aircraft)
				{
					var p = ResolvePlayerByIndex(ev.Param2Int);
					return p != null && CountHouseMobileAndAir(p) == 0;
				}

				case 10: // DestroyedBuildingsAll
				{
					var p = ResolvePlayerByIndex(ev.Param2Int);
					return p != null && CountHouseBuildings(p) == 0;
				}

				case 11: // DestroyedAll (buildings + units + aircraft)
				{
					var p = ResolvePlayerByIndex(ev.Param2Int);
					return p != null && CountHouseBuildings(p) == 0 && CountHouseMobileAndAir(p) == 0;
				}

				case 13: // ElapsedTime (classic RA2/YR: 15 simulation ticks per event time unit)
				{
					if (ev.Param2Int > 0 && HasHumanExitingTeam())
					{
						tr.EnabledTick++;
						return false;
					}

					return currentTick - tr.EnabledTick >= ev.Param2Int * ClassicEventTicksPerUnit;
				}

				case 14: // MissionTimerExpired
					return missionTimerActive && missionTimerTicks <= 0;

				case 15: // DestroyedBuildingsCount >= N
				{
					var house = ResolvePlayer(tr.Data.House);
					return house != null && houseBuildingsDestroyed.GetValueOrDefault(house) >= ev.Param2Int;
				}

				case 16: // DestroyedUnitsCount >= N
				{
					var house = ResolvePlayer(tr.Data.House);
					return house != null && houseUnitsDestroyed.GetValueOrDefault(house) >= ev.Param2Int;
				}

				case 17: // NoFactoriesLeft
				{
					var house = ResolvePlayer(tr.Data.House);
					return house != null && CountHouseFactories(house) == 0;
				}

				case 27: // GlobalIsSet
					return globalVars.TryGetValue(ev.Param2Int, out var gv) && gv;

				case 28: // GlobalIsClear (YR)
					return !(globalVars.TryGetValue(ev.Param2Int, out var gvc) && gvc);

				case 30: // LowPower (Power_Fraction < 1.0)
				{
					var p = ResolvePlayerByIndex(ev.Param2Int);
					var pm = p?.PlayerActor.TraitOrDefault<PowerManager>();
					return pm != null && pm.PowerState != PowerState.Normal;
				}

				case 32: // BuildingExists
				{
					if (!data.BuildingTypeByIndex.TryGetValue(ev.Param2Int, out var bType))
						return false;

					var house = ResolvePlayer(tr.Data.House);
					return HasLivingActorOfType(house, bType);
				}

				case 36: // LocalIsSet
					return localVars.TryGetValue(ev.Param2Int, out var v) && v;

				case 37: // LocalIsClear
					return !(localVars.TryGetValue(ev.Param2Int, out var vc) && vc);

				case 47: // ElapsedScenarioTime >= Param time units (15 simulation ticks per unit)
					return currentTick / ClassicEventTicksPerUnit >= ev.Param2Int;

				case 51: // RandomDelay (50%..150% of Param2Int time units)
				{
					if (tr.EventDelayTicks[index] <= 0)
					{
						var baseTicks = Math.Max(1, ev.Param2Int * ClassicEventTicksPerUnit);
						tr.EventDelayTicks[index] = world.SharedRandom.Next(baseTicks / 2, baseTicks + baseTicks / 2 + 1);
					}

					return currentTick - tr.EnabledTick >= tr.EventDelayTicks[index];
				}

				case 52: // CreditsBelow <= Param
				{
					var house = ResolvePlayer(tr.Data.House);
					var res = house?.PlayerActor.TraitOrDefault<PlayerResources>();
					return res != null && (res.Cash + res.Resources) <= ev.Param2Int;
				}

				case 55: // DestroyedNavalUnitsAll
				{
					var p = ResolvePlayerByIndex(ev.Param2Int);
					return p != null && CountHouseNavalUnits(p) == 0;
				}

				case 56: // DestroyedLandUnitsAll
				{
					var p = ResolvePlayerByIndex(ev.Param2Int);
					return p != null && CountHouseLandUnits(p) == 0;
				}

				case 57: // BuildingDoesNotExist
				{
					if (!data.BuildingTypeByIndex.TryGetValue(ev.Param2Int, out var bType))
						return false;

					var house = ResolvePlayer(tr.Data.House);
					return !HasLivingActorOfType(house, bType);
				}

				case 58: // YR HouseHasFullPower (PowerProvided >= PowerDrained)
				{
					var p = ResolvePlayerByIndex(ev.Param2Int) ?? ResolvePlayer(tr.Data.House);
					var pm = p?.PlayerActor.TraitOrDefault<PowerManager>();
					return pm != null && pm.PowerState == PowerState.Normal;
				}

				case 60: // YR TechTypeExists (global actor type count >= Param2Int via Param3Raw)
				{
					var aType = RA2CampaignData.NormalizeActorType(ev.Param3Raw);
					return !string.IsNullOrEmpty(aType) && CountLivingActorOfType(null, aType) >= Math.Max(1, ev.Param2Int);
				}

				case 61: // YR TechTypeDoesNotExist (global actor type check via Param3Raw)
				{
					var aType = RA2CampaignData.NormalizeActorType(ev.Param3Raw);
					return !string.IsNullOrEmpty(aType) && !HasLivingActorOfType(null, aType);
				}

				case 62: // Ares/Phobos HouseHasMoney >= Param2Int
				{
					var p = ResolvePlayerByIndex(ev.Param1) ?? ResolvePlayer(tr.Data.House);
					var res = p?.PlayerActor.TraitOrDefault<PlayerResources>();
					return res != null && (res.Cash + res.Resources) >= ev.Param2Int;
				}

				case 63: // Phobos TechnoTypeCount >= Param2Int (Param3Raw = ActorType)
				{
					var aType = RA2CampaignData.NormalizeActorType(ev.Param3Raw);
					if (string.IsNullOrEmpty(aType))
						return false;
					var p = ResolvePlayer(tr.Data.House);
					var living = world.Actors.Count(a => !a.IsDead && a.IsInWorld
						&& (p == null || a.Owner == p)
						&& a.Info.Name.Equals(aType, StringComparison.OrdinalIgnoreCase))
						+ stagedOffMapActors.Count(a => !a.IsDead
						&& (p == null || a.Owner == p)
						&& a.Info.Name.Equals(aType, StringComparison.OrdinalIgnoreCase));
					return living >= Math.Max(1, ev.Param2Int);
				}

				case 64: // Ares/YR SuperweaponReady (house has at least one ready support power)
				{
					var p = ResolvePlayerByIndex(ev.Param2Int) ?? ResolvePlayer(tr.Data.House);
					var spm = p?.PlayerActor.TraitOrDefault<SupportPowerManager>();
					return spm != null && spm.Powers.Values.Any(inst => inst.Ready);
				}

				case 65: // Ares/YR HouseHasLowPower (PowerState != Normal)
				{
					var p = ResolvePlayerByIndex(ev.Param2Int) ?? ResolvePlayer(tr.Data.House);
					var pm = p?.PlayerActor.TraitOrDefault<PowerManager>();
					return pm != null && pm.PowerState != PowerState.Normal;
				}

				case 66: // Phobos ElapsedTicks >= Param2Int
					return currentTick - tr.EnabledTick >= Math.Max(0, ev.Param2Int);

				case 70: // Phobos ShieldBroken (house has a shielded actor whose shield broke)
				{
					var p = ResolvePlayer(tr.Data.House);
					return world.Actors.Any(a => !a.IsDead && a.IsInWorld
						&& (p == null || a.Owner == p)
						&& a.TraitOrDefault<PhobosShield>() is { IsBroken: true });
				}

				case 71: // Ares EmpDisabled (house has an actor currently disabled by EMP)
				{
					var p = ResolvePlayer(tr.Data.House);
					return world.Actors.Any(a => !a.IsDead && a.IsInWorld
						&& (p == null || a.Owner == p)
						&& a.TraitOrDefault<AresEmpDisable>() is { IsEmpDisabled: true });
				}

				default:
					if (TryEvaluatePhobosEventCondition(tr, ev, out var phobosResult))
						return phobosResult;

					RecordWarning($"UnhandledEvent:{ev.Type} in Trigger {tr.Data.Id} ({tr.Data.Name})");
					return false;
			}
		}

		void TryFireTrigger(TriggerRuntime tr, string tagId, Actor sourceActor)
		{
			if (!tr.Enabled || tr.Destroyed || tr.Data.Events.Count == 0)
				return;

			for (var i = 0; i < tr.Data.Events.Count; i++)
			{
				if (!EvaluateEventCondition(tr, i))
					return;
			}

			// Determine repeat mode from attached Tag (default 0 = one-shot)
			var repeatMode = 0;
			if (!string.IsNullOrEmpty(tagId) && data.Tags.TryGetValue(tagId, out var tag))
				repeatMode = tag.RepeatMode;

			tr.HasFired = true;
			tr.LastFiredTick = currentTick;
			if (repeatMode == 2)
			{
				// Repeating trigger: reset elapsed timer, latched event flags, and random delay rolls
				tr.EnabledTick = currentTick;
				Array.Clear(tr.EventLatched, 0, tr.EventLatched.Length);
				Array.Clear(tr.EventDelayTicks, 0, tr.EventDelayTicks.Length);
			}
			else
			{
				tr.Enabled = false;
				tr.Destroyed = true;
			}

			ExecuteTriggerActions(tr, tagId, sourceActor);
			RecordTriggerFire(tr.Data.Id, tr.Data.Name);
			OnTriggerFired?.Invoke(tr.Data.Id, tr.Data.Name);
		}
	}
}
