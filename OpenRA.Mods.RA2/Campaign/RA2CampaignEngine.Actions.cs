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
using System.IO;
using System.Linq;
using System.Text;
using OpenRA.Activities;
using OpenRA.Effects;
using OpenRA.FileSystem;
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
		void ExecuteTriggerActions(TriggerRuntime tr, string tagId, Actor sourceActor)
		{
			var triggerHouse = ResolvePlayer(tr.Data.House);

			foreach (var act in tr.Data.Actions)
			{
				switch (act.Type)
				{
					case 0: // NoAction (empty placeholder)
						break;

					case 1: // Win
						ExecuteWinLose(act.Param1Int, isWin: true);
						break;

					case 2: // Lose
					case 68: // YR Lose immediately
						ExecuteWinLose(act.Param1Int, isWin: false);
						break;

					case 70: // YR DestroyTag (destroys/disables tag and its triggers)
						if (!string.IsNullOrEmpty(act.Param1Raw) && triggersByTag.TryGetValue(act.Param1Raw, out var dTagTrigs))
						{
							foreach (var tagTr in dTagTrigs)
							{
								tagTr.Enabled = false;
								tagTr.Destroyed = true;
							}
						}

						break;

					case 81: // YR WakeupSelf (wake actors attached to firing tag)
						if (!string.IsNullOrEmpty(tagId) && actorsByTag.TryGetValue(tagId, out var wakeIds))
						{
							foreach (var a in world.Actors)
							{
								if (!a.IsDead && a.IsInWorld && wakeIds.Contains(a.ActorID))
								{
									WakeActor(a);
									a.CancelActivity();
								}
							}
						}

						break;

					case 3: // BeginProduction
					{
						var p = ResolvePlayerByIndex(act.Param1Int) ?? triggerHouse;
						if (p != null)
						{
							productionEnabledHouses.Add(p);
							if (!aiNextTeamTick.ContainsKey(p))
								aiNextTeamTick[p] = currentTick + 150;
						}

						break;
					}

					case 4: // CreateTeam (recruits existing idle units of house matching TaskForce)
						CreateTeamRecruit(act.Param1Raw);
						break;

					case 5: // DestroyTeam (disbands all active teams of TeamType)
						DestroyTeamsOfType(act.Param1Raw);
						break;

					case 6: // AllToHunt
					{
						var p = ResolvePlayerByIndex(act.Param1Int) ?? triggerHouse;
						if (p != null)
							OrderHouseAllToHunt(p);
						break;
					}

					case 7: // Reinforce (ALWAYS passes waypoint=-1 -> uses TeamType.Waypoint!)
						SpawnReinforcementTeam(act.Param1Raw, actionWaypointIndex: -1, forceAtWaypoint: false);
						break;

					case 8: // DropZoneFlare (reveal + radar flare at waypoint)
					{
						var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param1Int;
						if (data.Waypoints.TryGetValue(wpIdx, out var cell))
						{
							if (HumanPlayer != null)
							{
								var cells = CollectRevealCellsAround(world.Map, cell, radiusCells: 6);
								HumanPlayer.Shroud.ExploreProjectedCells(cells);
							}

							var radarPings = world.WorldActor.TraitOrDefault<RadarPings>();
							radarPings?.Add(() => true, world.Map.CenterOfCell(cell), Color.LimeGreen, 180);
						}

						break;
					}

					case 9: // FireSale (sell buildings + send units to hunt)
					{
						var p = ResolvePlayerByIndex(act.Param1Int) ?? triggerHouse;
						if (p != null)
						{
							foreach (var b in world.Actors.Where(a => !a.IsDead && a.IsInWorld && a.Owner == p && a.Info.HasTraitInfo<BuildingInfo>()).ToArray())
							{
								var sellable = b.TraitOrDefault<Sellable>();
								if (sellable != null)
									sellable.Sell(b);
							}

							OrderHouseAllToHunt(p);
						}

						break;
					}

					case 10: // PlayMovie (fullscreen video; falls back to PIP if no fullscreen handler bound)
					{
						if (!world.IsLoadingGameSave)
						{
							var movieName = ResolveMovieName(act.Param1Int, act.Param1Raw);
							if (!string.IsNullOrEmpty(movieName))
							{
								if (OnPlayFullscreenMovie != null)
									OnPlayFullscreenMovie.Invoke(movieName);
								else
									OnPlayIngameMovie?.Invoke(movieName);
							}
						}

						break;
					}

					case 13: // Autocreate
					{
						var p = ResolvePlayerByIndex(act.Param1Int) ?? triggerHouse;
						if (p != null)
						{
							autoCreateEnabledHouses.Add(p);
							if (!aiNextTeamTick.ContainsKey(p))
								aiNextTeamTick[p] = currentTick + 150;
						}

						break;
					}

					case 15: // AllowWin
						allowWinFlag = true;
						break;

					case 11: // TextTrigger (CSF HUD message)
					{
						if (!world.IsLoadingGameSave)
						{
							var msg = data.ResolveCsf(act.Param1Raw);
							if (!string.IsNullOrEmpty(msg))
								OnTextMessage?.Invoke(act.Param1Raw, msg);
						}

						break;
					}

					case 12: // DestroyTrigger
						if (triggers.TryGetValue(act.Param1Raw, out var dtr))
						{
							dtr.Enabled = false;
							dtr.Destroyed = true;
						}

						break;

					case 14: // ChangeHouse (all actors attached to the firing tag)
					{
						var newOwner = ResolvePlayerByIndex(act.Param1Int);
						if (newOwner != null && !string.IsNullOrEmpty(tagId) && actorsByTag.TryGetValue(tagId, out var ids))
						{
							foreach (var id in ids.ToArray())
							{
								var a = world.Actors.FirstOrDefault(x => x.ActorID == id && !x.IsDead && x.IsInWorld)
									?? stagedOffMapActors.FirstOrDefault(x => x.ActorID == id && !x.IsDead);
								if (a != null && GetEffectiveOwner(a) != newOwner && IsTransferableCampaignActor(a))
									TransferActorOwner(a, newOwner);
							}
						}

						break;
					}

					case 16: // RevealAllMap
						HumanPlayer?.Shroud.ExploreAll();
						break;

					case 17: // RevealAroundWaypoint
					{
						var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param1Int;
						if (HumanPlayer != null && data.Waypoints.TryGetValue(wpIdx, out var cell))
						{
							var cells = CollectRevealCellsAround(world.Map, cell, radiusCells: 10);
							HumanPlayer.Shroud.ExploreProjectedCells(cells);
						}

						break;
					}

					case 18: // RevealZoneOfWaypoint
					{
						var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param1Int;
						if (HumanPlayer != null && data.Waypoints.TryGetValue(wpIdx, out var cell))
						{
							var cells = CollectRevealZoneCells(world.Map, cell);
							HumanPlayer.Shroud.ExploreProjectedCells(cells);
						}

						break;
					}

					case 19: // PlaySoundEffect
						PlayCampaignSound(act.Param1Raw, null);
						break;

					case 20: // PlayMusicTheme (supports numeric theme.ini index or direct theme key)
					{
						if (world.IsLoadingGameSave)
							break;

						var themeKey = (act.Param1Raw ?? "").Trim();
						if (int.TryParse(themeKey, out var tIdx) && data.ThemeByIndex.TryGetValue(tIdx, out var resolvedTheme))
							themeKey = resolvedTheme;
						themeKey = themeKey.ToLowerInvariant();
						if (!string.IsNullOrEmpty(themeKey))
						{
							if (!world.Map.Rules.Music.TryGetValue(themeKey, out var music))
								music = world.Map.Rules.Music.Values.FirstOrDefault(m =>
									Path.GetFileNameWithoutExtension(m.Filename).Equals(themeKey, StringComparison.OrdinalIgnoreCase));

							if (music != null && music.Exists)
							{
								var playlist = world.WorldActor.TraitOrDefault<MusicPlaylist>();
								if (playlist != null)
									playlist.Play(music);
								else
									Game.Sound?.PlayMusic(music);
							}
						}

						break;
					}

					case 21: // PlaySpeech (EVA)
						PlayEvaSpeech(act.Param1Raw);
						break;

					case 22: // ForceTrigger
						if (triggers.TryGetValue(act.Param1Raw, out var ftr) && !ftr.Destroyed)
						{
							var fTagId = FindTagForTrigger(ftr.Data.Id);
							var fRep = !string.IsNullOrEmpty(fTagId) && data.Tags.TryGetValue(fTagId, out var ft) ? ft.RepeatMode : 0;
							ftr.HasFired = true;
							if (fRep == 2)
							{
								ftr.EnabledTick = currentTick;
								Array.Clear(ftr.EventLatched, 0, ftr.EventLatched.Length);
							}
							else
							{
								ftr.Enabled = false;
								ftr.Destroyed = true;
							}

							ExecuteTriggerActions(ftr, fTagId, sourceActor);
							OnTriggerFired?.Invoke(ftr.Data.Id, ftr.Data.Name);
						}

						break;

					case 23: // StartMissionTimer
						missionTimerActive = true;
						missionTimerRunning = true;
						break;

					case 24: // StopMissionTimer
						missionTimerActive = false;
						missionTimerRunning = false;
						break;

					case 25: // AddMissionTimerTime (same 15-tick classic unit as Event 13 ElapsedTime)
						missionTimerActive = true;
						missionTimerTicks = Math.Max(0, missionTimerTicks + act.Param1Int * ClassicEventTicksPerUnit);
						break;

					case 26: // SubMissionTimerTime
						missionTimerActive = true;
						missionTimerTicks = Math.Max(0, missionTimerTicks - act.Param1Int * ClassicEventTicksPerUnit);
						break;

					case 27: // SetMissionTimer (same 15-tick classic unit as Event 13 ElapsedTime)
						missionTimerActive = true;
						missionTimerRunning = true;
						missionTimerTicks = Math.Max(0, act.Param1Int * ClassicEventTicksPerUnit);
						break;

					case 28: // SetGlobal
						SetGlobalVariable(act.Param1Int, true);
						break;

					case 29: // ClearGlobal
						SetGlobalVariable(act.Param1Int, false);
						break;

					case 30: // AutoBaseBuilding
					{
						var p = ResolvePlayerByIndex(act.Param1Int) ?? triggerHouse;
						if (p != null)
							productionEnabledHouses.Add(p);
						break;
					}

					case 31: // GrowShroud
						HumanPlayer?.Shroud.ResetExploration();
						break;

					case 33: // AddOneTimeSuperWeapon
					case 34: // AddRepeatingSuperWeapon
					{
						var p = triggerHouse ?? HumanPlayer;
						var spm = p?.PlayerActor.TraitOrDefault<SupportPowerManager>();
						if (spm != null)
						{
							var targetInst = ResolveSupportPowerInstance(spm, act.Param1Int, act.Param1Raw);
							if (targetInst != null)
								targetInst.Charge(targetInst.TotalTicks);
							else
								foreach (var inst in spm.Powers.Values)
									inst.Charge(inst.TotalTicks);
						}

						break;
					}

					case 32: // DestroyAttachedObjects
					{
						if (!string.IsNullOrEmpty(tagId) && actorsByTag.TryGetValue(tagId, out var ids))
						{
							foreach (var id in ids.ToArray())
							{
								var a = world.Actors.FirstOrDefault(x => x.ActorID == id && !x.IsDead && x.IsInWorld);
								if (a != null && a.Info.HasTraitInfo<IHealthInfo>())
									a.Kill(world.WorldActor);

								var staged = stagedOffMapActors.FirstOrDefault(x => x.ActorID == id && !x.IsDead);
								if (staged != null)
								{
									stagedOffMapActors.Remove(staged);
									if (staged.Info.HasTraitInfo<IHealthInfo>())
										staged.Kill(world.WorldActor);
								}
							}
						}

						break;
					}

					case 35: // PreferredTarget (waypoint index if valid waypoint, otherwise target class)
						if (triggerHouse != null)
						{
							if (data.Waypoints.ContainsKey(act.Param1Int))
								superweaponTargetWaypoints[triggerHouse] = act.Param1Int;
							else
								superweaponTargetClasses[triggerHouse] = act.Param1Int;
						}

						break;

					case 36: // AllChangeHouse (all Techno actors of trigger's house -> new house)
					{
						var newOwner = ResolvePlayerByIndex(act.Param1Int);
						if (triggerHouse != null && newOwner != null && triggerHouse != newOwner)
						{
							foreach (var a in world.Actors.Where(x => GetEffectiveOwner(x) == triggerHouse && !x.IsDead && x.IsInWorld && IsTransferableCampaignActor(x)).ToArray())
								TransferActorOwner(a, newOwner);
							foreach (var a in pendingAddedActors.Where(x => x != null && GetEffectiveOwner(x) == triggerHouse && !x.IsDead && IsTransferableCampaignActor(x)).ToArray())
								TransferActorOwner(a, newOwner);
							foreach (var a in stagedOffMapActors.Where(x => GetEffectiveOwner(x) == triggerHouse && !x.IsDead && IsTransferableCampaignActor(x)).ToArray())
								TransferActorOwner(a, newOwner);
						}

						break;
					}

					case 37: // MakeAlly
					{
						var other = ResolvePlayerByIndex(act.Param1Int);
						if (triggerHouse != null && other != null && triggerHouse != other)
						{
							triggerHouse.AlliedPlayersMask = triggerHouse.AlliedPlayersMask.Union(other.PlayerMask);
							triggerHouse.EnemyPlayersMask = triggerHouse.EnemyPlayersMask.Except(other.PlayerMask);
							other.AlliedPlayersMask = other.AlliedPlayersMask.Union(triggerHouse.PlayerMask);
							other.EnemyPlayersMask = other.EnemyPlayersMask.Except(triggerHouse.PlayerMask);
						}

						break;
					}

					case 38: // MakeEnemy
					{
						var other = ResolvePlayerByIndex(act.Param1Int);
						if (triggerHouse != null && other != null && triggerHouse != other)
						{
							triggerHouse.EnemyPlayersMask = triggerHouse.EnemyPlayersMask.Union(other.PlayerMask);
							triggerHouse.AlliedPlayersMask = triggerHouse.AlliedPlayersMask.Except(other.PlayerMask);
							other.EnemyPlayersMask = other.EnemyPlayersMask.Union(triggerHouse.PlayerMask);
							other.AlliedPlayersMask = other.AlliedPlayersMask.Except(triggerHouse.PlayerMask);
						}

						break;
					}

					case 40: // ResizePlayerView (RA2 LocalSize: Param2=X, Param3=Y, Param4=W, Param5=H)
					{
						ApplyCampaignLocalSizeBounds(act.Param2, act.Param3, act.Param4, act.Param5);
						break;
					}

					case 41: // PlayAnimAt
					{
						var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param1Int;
						if (data.Waypoints.TryGetValue(wpIdx, out var cell))
							PlayCampaignAnimationAt(act.Param1Int, cell);

						break;
					}

					case 42: // CreateExplosionAtWaypoint (resolves weapon from WeaponsTable when available)
					{
						var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param1Int;
						if (data.Waypoints.TryGetValue(wpIdx, out var cell))
						{
							var expWeapon = ResolveCampaignWeapon(act.Param1Int, "LargeBarrelExplode");
							if (expWeapon != null)
							{
								var pos = world.Map.CenterOfCell(cell);
								expWeapon.Impact(Target.FromPos(pos), world.WorldActor);
							}
						}

						break;
					}

					case 44: // LightningStorm / WeatherStrike
					{
						PlayCampaignSound("NukeSiren", null);
						CPos? stormCell = null;
						if (triggerHouse != null && superweaponTargetWaypoints.TryGetValue(triggerHouse, out var swWp) &&
							data.Waypoints.TryGetValue(swWp, out var preferredCell))
							stormCell = preferredCell;
						else if (HumanPlayer != null)
						{
							var targetBldg = world.Actors.FirstOrDefault(a =>
								!a.IsDead && a.IsInWorld && a.Owner == HumanPlayer && a.Info.HasTraitInfo<BuildingInfo>());
							if (targetBldg != null)
								stormCell = targetBldg.Location;
						}

						if (stormCell.HasValue)
							TriggerLightningStormCluster(stormCell.Value);
						break;
					}

					case 46: // LockInput
						InputLocked = true;
						world.Selection.Clear();
						break;

					case 47: // UnlockInput
						InputLocked = false;
						FlushPendingLocalSizeBounds();
						break;

					case 48: // MoveCameraToWaypoint (smooth pan at speed act.Param1Int; snap during GameSave replay)
					{
						FlushPendingLocalSizeBounds();
						var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param1Int;
						if (worldRenderer != null && data.Waypoints.TryGetValue(wpIdx, out var cell))
						{
							if (world.IsLoadingGameSave)
							{
								CancelCameraPan();
								worldRenderer.Viewport.Center(world.Map.CenterOfCell(cell));
							}
							else
							{
								StartCameraPan(world.Map.CenterOfCell(cell), act.Param1Int);
							}
						}

						break;
					}

					case 51: // ReshroudMap (RA2/YR Action 51: reset map exploration / re-shroud entire map)
						HumanPlayer?.Shroud.ResetExploration();
						break;

					case 53: // EnableTrigger (MUST check target trigger's Easy/Med/Hard flags; classic RA2/YR is a no-op if already enabled)
						if (triggers.TryGetValue(act.Param1Raw, out var etr) && !etr.Destroyed && !etr.Enabled &&
							IsDifficultyAllowed(etr.Data.EnabledEasy, etr.Data.EnabledNormal, etr.Data.EnabledHard))
						{
							etr.Enabled = true;
							etr.EnabledTick = currentTick;
							Array.Clear(etr.EventLatched, 0, etr.EventLatched.Length);
							Array.Clear(etr.EventDelayTicks, 0, etr.EventDelayTicks.Length);
							if (ShouldEvaluateImmediatelyOnEnable(etr.Data))
								pendingImmediateTriggers.Enqueue(etr);
						}

						break;

					case 54: // DisableTrigger
						if (triggers.TryGetValue(act.Param1Raw, out var xtr))
							xtr.Enabled = false;
						break;

					case 55: // CreateRadarEvent
					{
						var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param1Int;
						if (data.Waypoints.TryGetValue(wpIdx, out var cell))
						{
							var radarPings = world.WorldActor.TraitOrDefault<RadarPings>();
							var color = act.Param1Int switch
							{
								5 => Color.Red, // Enemy / Combat warning
								3 => Color.Magenta,
								_ => Color.Yellow
							};
							radarPings?.Add(() => true, world.Map.CenterOfCell(cell), color, 150);
						}

						break;
					}

					case 56: // SetLocal
						SetLocalVariable(act.Param1Int, true);
						break;

					case 57: // ClearLocal
						SetLocalVariable(act.Param1Int, false);
						break;

					case 60: // SellAttachedBuilding
					{
						if (!string.IsNullOrEmpty(tagId) && actorsByTag.TryGetValue(tagId, out var ids))
						{
							foreach (var id in ids.ToArray())
							{
								var a = world.Actors.FirstOrDefault(x => x.ActorID == id && !x.IsDead && x.IsInWorld);
								var sellable = a?.TraitOrDefault<Sellable>();
								if (sellable != null)
									sellable.Sell(a);
							}
						}

						break;
					}

					case 61: // TurnOffBuilding (deterministic direct toggle, safe for AI & save replay)
					{
						if (!string.IsNullOrEmpty(tagId) && actorsByTag.TryGetValue(tagId, out var ids))
						{
							foreach (var id in ids.ToArray())
							{
								var a = world.Actors.FirstOrDefault(x => x.ActorID == id && !x.IsDead && x.IsInWorld);
								var toggle = a?.TraitOrDefault<ToggleConditionOnOrder>();
								if (toggle != null && !toggle.IsTraitDisabled)
									toggle.SetEnabled(a, true);
							}
						}

						break;
					}

					case 62: // TurnOnBuilding
					{
						if (!string.IsNullOrEmpty(tagId) && actorsByTag.TryGetValue(tagId, out var ids))
						{
							foreach (var id in ids.ToArray())
							{
								var a = world.Actors.FirstOrDefault(x => x.ActorID == id && !x.IsDead && x.IsInWorld);
								var toggle = a?.TraitOrDefault<ToggleConditionOnOrder>();
								if (toggle != null && !toggle.IsTraitDisabled)
									toggle.SetEnabled(a, false);
							}
						}

						break;
					}

					case 63: // Damage/Break bridge or apply 100 damage at waypoint
					{
						var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param1Int;
						if (data.Waypoints.TryGetValue(wpIdx, out var cell))
							DamageBridgeAtWaypoint(cell);
						break;
					}

					case 67: // AnnounceWin
						ExecuteWinLose(act.Param1Int, isWin: true);
						break;

					case 69: // ForceEnd
						if (!missionEnded)
							ExecuteWinLose(act.Param1Int, isWin: allowWinFlag);
						break;

					case 71: // ChangeAmbientStep
						campaignAmbientLight = Math.Clamp(act.Param1Int > 0 ? act.Param1Int : campaignAmbientLight, 0, 200);
						break;

					case 72: // ChangeAmbientRate
					case 73: // ChangeAmbientTarget
					{
						campaignAmbientLight = Math.Clamp(act.Param1Int, 0, 200);
						var lighting = world.WorldActor.TraitOrDefault<GlobalLightingPaletteEffect>();
						if (lighting != null && act.Type == 73 && act.Param1Int > 0)
							lighting.Ambient = Math.Clamp(act.Param1Int / 100f, 0.25f, 2.0f);
						break;
					}

					case 74: // EnableAutoCreate
					{
						var p = ResolvePlayerByIndex(act.Param1Int) ?? triggerHouse;
						if (p != null)
						{
							autoCreateEnabledHouses.Add(p);
							if (!aiNextTeamTick.ContainsKey(p))
								aiNextTeamTick[p] = currentTick + 150;
						}

						break;
					}

					case 75: // DisableAutoCreate / StopBaseBuilding
					{
						var p = ResolvePlayerByIndex(act.Param1Int) ?? triggerHouse;
						if (p != null)
						{
							autoCreateEnabledHouses.Remove(p);
							productionEnabledHouses.Remove(p);
						}

						break;
					}

					case 77: // SetHouseAttackThreshold
						if (triggerHouse != null)
							houseAttackThresholds[triggerHouse] = act.Param1Int;
						break;

					case 78: // SetHousePowerThreshold
						if (triggerHouse != null)
							housePowerThresholds[triggerHouse] = act.Param1Int;
						break;

					case 80: // ReinforceAtWaypoint (spawns directly at specified waypoint)
						SpawnReinforcementTeam(act.Param1Raw, act.WaypointIndex, forceAtWaypoint: true);
						break;

					case 82: // WakeupAllSleepers
					case 83: // WakeupAllHarmless
					{
						foreach (var id in sleepingActors.Keys.ToArray())
						{
							var a = world.Actors.FirstOrDefault(x => x.ActorID == id && !x.IsDead && x.IsInWorld);
							if (a != null)
								WakeActor(a);
						}

						break;
					}

					case 84: // WakeupGroup
					{
						foreach (var id in sleepingActors.Keys.ToArray())
						{
							var a = world.Actors.FirstOrDefault(x => x.ActorID == id && !x.IsDead && x.IsInWorld);
							if (a != null && (triggerHouse == null || a.Owner == triggerHouse))
								WakeActor(a);
						}

						break;
					}

					case 88: // PlayAnimAtWaypoint (sparks / water explosions / visual effects)
					{
						var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param1Int;
						if (!world.IsLoadingGameSave && data.Waypoints.TryGetValue(wpIdx, out var animCell))
							PlayCampaignAnimationAt(act.Param1Int, animCell);
						break;
					}

					case 89: // RemoveParticleSystem / ClearSmoke (handled automatically on actor death)
						break;

					case 90: // LightningStrikeAtWaypoint (or weapon detonation at waypoint)
					{
						var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param1Int;
						if (data.Waypoints.TryGetValue(wpIdx, out var cell))
						{
							PlayCampaignSound("LightningStrike", cell);
							var boltWep = ResolveCampaignWeapon(act.Param1Int, "LightningStorm")
								?? ResolveCampaignWeapon(-1, "LargeBarrelExplode");
							boltWep?.Impact(Target.FromPos(world.Map.CenterOfCell(cell)), world.WorldActor);
						}

						break;
					}

					case 91: // GoBerzerk (attached actors attack nearest unit)
					{
						if (!string.IsNullOrEmpty(tagId) && actorsByTag.TryGetValue(tagId, out var ids))
						{
							foreach (var id in ids.ToArray())
							{
								var a = world.Actors.FirstOrDefault(x => x.ActorID == id && !x.IsDead && x.IsInWorld);
								if (a != null)
									OrderActorGoBerzerk(a);
							}
						}

						break;
					}

					case 95: // NukeStrikeAtWaypoint
					{
						var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param1Int;
						if (data.Waypoints.TryGetValue(wpIdx, out var cell))
						{
							PlayCampaignSound("NukeSiren", null);
							var nukeWep = ResolveCampaignWeapon(-1, "NukePayload")
								?? ResolveCampaignWeapon(-1, "LargeBarrelExplode");
							nukeWep?.Impact(Target.FromPos(world.Map.CenterOfCell(cell)), world.WorldActor);
						}

						break;
					}

					case 98: // PlaySoundEffectRandom
						if (data.Waypoints.TryGetValue(act.WaypointIndex, out var rsCell))
							PlayCampaignSound(act.Param1Raw, rsCell);
						else
							PlayCampaignSound(act.Param1Raw, null);
						break;

					case 99: // PlaySoundAtWaypoint (ambient sound)
						if (data.Waypoints.TryGetValue(act.WaypointIndex, out var sCell))
							PlayCampaignSound(act.Param1Raw, sCell, act.WaypointIndex);
						break;

					case 100: // PlayIngameMovie (sidebar radar 140x110 PIP; 0-based index into art.ini [Movies])
					case 117: // PlayIngameMovie (variant)
					{
						if (!world.IsLoadingGameSave)
						{
							var movieName = ResolveMovieName(act.Param1Int, act.Param1Raw);
							if (!string.IsNullOrEmpty(movieName))
								OnPlayIngameMovie?.Invoke(movieName);
						}

						break;
					}

					case 101: // ReshroudAroundWaypoint
					{
						var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param1Int;
						if (HumanPlayer != null && data.Waypoints.TryGetValue(wpIdx, out var cell))
						{
							var cells = Shroud.ProjectedCellsInRange(world.Map, cell, WDist.FromCells(10));
							HumanPlayer.Shroud.UnexploreProjectedCells(cells);
						}

						break;
					}

					case 102: // StartLightningStormAtWaypoint
					{
						var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param1Int;
						if (data.Waypoints.TryGetValue(wpIdx, out var cell))
						{
							PlayCampaignSound("NukeSiren", null);
							TriggerLightningStormCluster(cell);
						}

						break;
					}

					case 103: // SetMissionTimerText
					{
						var lbl = data.ResolveCsf(act.Param1Raw);
						missionTimerText = !string.IsNullOrEmpty(lbl) ? lbl : "Time Remaining";
						break;
					}

					case 104: // FlashTeam
						FlashTeamActors(act.Param1Raw, int.TryParse(act.WaypointRaw, out var frames) ? frames : 60);
						break;

					case 107: // ChronoReinforceAtWaypoint
					{
						var teamCountBefore = activeTeams.Count;
						SpawnReinforcementTeam(act.Param1Raw, act.WaypointIndex, forceAtWaypoint: true);
						if (data.Waypoints.TryGetValue(act.WaypointIndex, out var chronoCell))
							PlayCampaignSound("Chronosphere", chronoCell);
						else
							PlayCampaignSound("Chronosphere", null);

						if (activeTeams.Count > teamCountBefore)
						{
							var spawnedTeam = activeTeams[^1];
							foreach (var member in spawnedTeam.Members)
								world.AddFrameEndTask(w =>
								{
									if (!member.IsDead && member.IsInWorld)
										w.Add(new FlashTarget(member, Color.FromArgb(140, 220, 255), 0.75f, 6, 3));
								});
						}

						break;
					}

					case 108: // CreateCrate at Waypoint with exact 1.006 Powerup index
						if (data.Waypoints.TryGetValue(act.WaypointIndex, out var crateCell))
							SpawnCrateAt(crateCell, act.Param1Int);
						break;

					case 111: // EmptyBuilding (eject garrisoned infantry from tagged buildings)
					{
						if (!string.IsNullOrEmpty(tagId) && actorsByTag.TryGetValue(tagId, out var ids))
						{
							foreach (var id in ids.ToArray())
							{
								var a = world.Actors.FirstOrDefault(x => x.ActorID == id && !x.IsDead && x.IsInWorld);
								var cargo = a?.TraitOrDefault<Cargo>();
								if (cargo != null && !cargo.IsEmpty())
									a.QueueActivity(false, new UnloadCargo(a, WDist.FromCells(3)));
							}
						}

						break;
					}

					case 112: // CenterCameraAtWaypoint (:Set_Tactical_Position)
					{
						FlushPendingLocalSizeBounds();
						var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param1Int;
						if (worldRenderer != null && data.Waypoints.TryGetValue(wpIdx, out var cell))
						{
							CancelCameraPan();
							worldRenderer.Viewport.Center(world.Map.CenterOfCell(cell));
						}

						break;
					}

					case 113: // Cheer
						PlayCampaignSound("Bonus", null);
						break;

					case 114: // FlashTab (UI hint)
					case 115: // FlashCameo (UI hint)
						break;

					case 105: // TalkBubble (visual prompt indicator over tagged actor, used in Boot Camp)
					{
						if (!world.IsLoadingGameSave && !string.IsNullOrEmpty(tagId) && actorsByTag.TryGetValue(tagId, out var tbIds))
						{
							var label = act.Param1Int switch
							{
								1 => "*",
								2 => "?",
								3 => "!",
								_ => "..."
							};
							foreach (var id in tbIds)
							{
								var a = world.Actors.FirstOrDefault(x => x.ActorID == id && !x.IsDead && x.IsInWorld);
								if (a != null)
								{
									var pos = a.CenterPosition + new WVec(0, 0, 1024);
									world.AddFrameEndTask(w => w.Add(new FloatingText(pos, Color.Yellow, label, 60)));
								}
							}
						}

						break;
					}

					case 106: // YR SetObjectTechLevel (unlocks/overrides mission-specific buildables such as BEAG/TTNK/NAIRON/TERROR/DTRUCK)
					{
						if (HumanPlayer != null && !string.IsNullOrWhiteSpace(act.Param1Raw))
						{
							var techLevel = act.Param2 != 0
								? act.Param2
								: (int.TryParse(act.WaypointRaw, out var wpTech) ? wpTech : act.Param2);
							HumanPlayer.PlayerActor.TraitOrDefault<RA2CampaignTechOverrides>()
								?.ApplyTechLevelOverride(HumanPlayer.PlayerActor, act.Param1Raw, techLevel);
						}

						break;
					}

					case 116: // StopSoundAtWaypoint
						if (ambientSoundsByWaypoint.TryGetValue(act.WaypointIndex, out var snd))
						{
							Game.Sound?.StopSound(snd);
							ambientSoundsByWaypoint.Remove(act.WaypointIndex);
						}

						break;

					case 118: // YR ClearSmudges (safe visual no-op)
					case 137: // YR SetBaseCenterCell (AI hint)
						break;

					case 139: // YR BlackoutRadar (blacks out player radar for Param1Int classic seconds)
						radarBlackoutRemainingTicks = Math.Max(radarBlackoutRemainingTicks, Math.Max(1, act.Param1Int) * ClassicEventTicksPerUnit);
						break;

					case 119: // YR DestroyAllOfHouse
					{
						var p = ResolvePlayerByIndex(act.Param1Int) ?? triggerHouse;
						if (p != null)
						{
							foreach (var a in world.Actors.ToList())
								if (!a.IsDead && a.IsInWorld && a.Owner == p && a.Info.HasTraitInfo<IHealthInfo>())
									a.Kill(a);
							foreach (var a in stagedOffMapActors.Where(x => !x.IsDead && x.Owner == p && x.Info.HasTraitInfo<IHealthInfo>()).ToArray())
							{
								stagedOffMapActors.Remove(a);
								a.Kill(a);
							}
						}

						break;
					}

					case 120: // YR DestroyAllBuildingsOfHouse
					{
						var p = ResolvePlayerByIndex(act.Param1Int) ?? triggerHouse;
						if (p != null)
						{
							foreach (var a in world.Actors.ToList())
								if (!a.IsDead && a.IsInWorld && a.Owner == p && a.Info.HasTraitInfo<BuildingInfo>())
									a.Kill(a);
						}

						break;
					}

					case 121: // YR DestroyAllLandUnitsOfHouse
					{
						var p = ResolvePlayerByIndex(act.Param1Int) ?? triggerHouse;
						if (p != null)
						{
							foreach (var a in world.Actors.ToList())
								if (!a.IsDead && a.IsInWorld && a.Owner == p && a.Info.HasTraitInfo<MobileInfo>() && !IsNavalActor(a))
									a.Kill(a);
							foreach (var a in stagedOffMapActors.Where(x => !x.IsDead && x.Owner == p && x.Info.HasTraitInfo<MobileInfo>() && !IsNavalActor(x)).ToArray())
							{
								stagedOffMapActors.Remove(a);
								a.Kill(a);
							}
						}

						break;
					}

					case 122: // YR DestroyAllNavalUnitsOfHouse
					{
						var p = ResolvePlayerByIndex(act.Param1Int) ?? triggerHouse;
						if (p != null)
						{
							foreach (var a in world.Actors.ToList())
								if (!a.IsDead && a.IsInWorld && a.Owner == p && IsNavalActor(a))
									a.Kill(a);
							foreach (var a in stagedOffMapActors.Where(x => !x.IsDead && x.Owner == p && IsNavalActor(x)).ToArray())
							{
								stagedOffMapActors.Remove(a);
								a.Kill(a);
							}
						}

						break;
					}

					case 125: // YR CreateBuildingAtWaypoint
					{
						var bType = RA2CampaignData.NormalizeActorType(act.Param1Raw);
						var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param2;
						if (triggerHouse != null && !string.IsNullOrEmpty(bType) && data.Waypoints.TryGetValue(wpIdx, out var bCell))
						{
							var cell = FindNearbySpawnCell(bCell, bType, 0);
							CreateCampaignActor(triggerHouse, bType, cell, addToWorld: true);
						}

						break;
					}

					case 127: // YR ChronoScreenEffect (full-screen time-warp live pixel distortion + sound)
					{
						PlayCampaignSound("Chronosphere", null);
						var durationTicks = Math.Clamp(act.Param1Int > 0 ? act.Param1Int * 3 : 90, 45, 300);
						chronoScreenEffectTotalTicks = durationTicks;
						chronoScreenEffectRemainingTicks = durationTicks;
						if (!world.IsLoadingGameSave)
						{
							OnChronoScreenEffect?.Invoke(durationTicks);
							world.AddFrameEndTask(w => w.Add(new Ra2ChronoScreenWarpEffect(w, durationTicks)));
							if (HumanPlayer != null)
							{
								foreach (var a in world.Actors.Where(x => !x.IsDead && x.IsInWorld && x.Owner == HumanPlayer).Take(12))
									world.AddFrameEndTask(w => w.Add(new FlashTarget(a, new float3(0.75f, 1.5f, 2.2f), 4, 6, holdHalfInterval: true)));
							}
						}

						break;
					}

					case 128: // YR TeleportAllToWaypoint
					{
						var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param1Int;
						if (triggerHouse != null && data.Waypoints.TryGetValue(wpIdx, out var tCell))
						{
							var candidates = new List<Actor>();
							foreach (var a in world.Actors)
							{
								if (a.IsDead || !a.IsInWorld || a.Owner != triggerHouse || !a.Info.HasTraitInfo<MobileInfo>())
									continue;
								candidates.Add(a);
							}

							if (candidates.Count > 0)
							{
								var reservedVehicles = new HashSet<CPos>();
								var reservedInfantry = new Dictionary<CPos, int>();
								var toTeleport = new List<(Actor Actor, CPos Dest, SubCell Sub)>();
								var idx = 0;

								foreach (var a in candidates)
								{
									var dest = FindNearbySpawnCell(tCell, a.Info.Name, idx++, reservedVehicles, reservedInfantry, out var sub);
									toTeleport.Add((a, dest, sub));
								}

								foreach (var (a, dest, sub) in toTeleport)
								{
									if (a.IsDead || !a.IsInWorld)
										continue;
									a.CancelActivity();
									var mob = a.TraitOrDefault<Mobile>();
									if (mob != null)
									{
										if (mob.Info.LocomotorInfo.SharesCell)
											mob.SetPosition(a, dest, sub != SubCell.Invalid ? sub : SubCell.Any);
										else
											mob.SetPosition(a, dest);
									}
								}
							}
						}

						break;
					}

					case 129: // YR SetSuperweaponCharge (immediately charge specific or all house support powers)
					{
						var spm = triggerHouse?.PlayerActor.TraitOrDefault<SupportPowerManager>();
						if (spm != null)
						{
							var specific = ResolveSupportPowerInstance(spm, act.Param1Int, act.Param1Raw);
							if (specific != null)
								specific.Charge(specific.TotalTicks);
							else
								foreach (var inst in spm.Powers.Values)
									inst.Charge(inst.TotalTicks);
						}

						break;
					}

					case 132: // YR SetSuperweaponRechargeTime (set remaining charge time in seconds)
					{
						var spm = triggerHouse?.PlayerActor.TraitOrDefault<SupportPowerManager>();
						if (spm != null && act.Param1Int >= 0)
						{
							var targetRemaining = act.Param1Int * TicksPerCampaignSecond;
							var specific = ResolveSupportPowerInstance(spm, act.Param2, act.Param1Raw);
							var targets = specific != null ? new[] { specific } : spm.Powers.Values.ToArray();
							foreach (var inst in targets)
							{
								inst.ResetTimer();
								if (targetRemaining < inst.TotalTicks)
									inst.Charge(inst.TotalTicks - targetRemaining);
							}
						}

						break;
					}

					case 130: // YR RestoreStartingBuildings (heal living structures and rebuild destroyed starting structures)
					{
						var p = ResolvePlayerByIndex(act.Param1Int) ?? triggerHouse;
						if (p != null)
						{
							foreach (var a in world.Actors)
							{
								if (a.IsDead || !a.IsInWorld || a.Owner != p || !a.Info.HasTraitInfo<BuildingInfo>())
									continue;
								var hp = a.TraitOrDefault<IHealth>();
								if (hp != null && hp.HP < hp.MaxHP)
									hp.InflictDamage(a, a, new Damage(-(hp.MaxHP - hp.HP)), true);
							}

							foreach (var (sOwner, sType, sLoc) in initialStartingBuildings)
							{
								if (sOwner != p || !world.Map.Rules.Actors.TryGetValue(sType, out var bAi))
									continue;
								var exists = world.Actors.Any(a => !a.IsDead && a.IsInWorld && a.Owner == p
									&& a.Info.Name.Equals(sType, StringComparison.OrdinalIgnoreCase)
									&& (a.Location - sLoc).LengthSquared <= 4);
								if (exists)
									continue;
								var bi = bAi.TraitInfoOrDefault<BuildingInfo>();
								if (bi != null && bi.Tiles(sLoc).All(c => world.Map.Contains(c)
									&& !world.ActorMap.GetActorsAt(c).Any(x => !x.IsDead && x.IsInWorld
										&& x.Info.HasTraitInfo<BuildingInfo>()
										&& !x.Info.Name.EndsWith(".rubble", StringComparison.OrdinalIgnoreCase))))
								{
									var rubbleActors = bi.Tiles(sLoc)
										.SelectMany(c => world.ActorMap.GetActorsAt(c))
										.Where(x => !x.IsDead && x.IsInWorld && x.Info.Name.EndsWith(".rubble", StringComparison.OrdinalIgnoreCase))
										.Distinct()
										.ToList();
									foreach (var rubble in rubbleActors)
										rubble.Dispose();
									CreateCampaignActor(p, sType, sLoc, addToWorld: true);
								}
							}
						}

						break;
					}

					case 131: // YR FlashBuildingsOfType
					{
						var bType = RA2CampaignData.NormalizeActorType(act.Param1Raw);
						if (!string.IsNullOrEmpty(bType))
						{
							var requestedFrames = act.WaypointIndex > 0 ? act.WaypointIndex : 75;
							var (flashes, interval) = ResolveFlashSchedule(requestedFrames);
							foreach (var a in world.Actors)
							{
								if (!a.IsDead && a.IsInWorld && a.Info.Name.Equals(bType, StringComparison.OrdinalIgnoreCase))
									world.AddFrameEndTask(w => w.Add(new FlashTarget(a, new float3(2.2f, 2.2f, 2.2f), flashes, interval, holdHalfInterval: true)));
							}
						}

						break;
					}

					case 135: // YR SetPreferredTargetCell
					{
						var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param1Int;
						if (triggerHouse != null && wpIdx >= 0)
							superweaponTargetWaypoints[triggerHouse] = wpIdx;
						break;
					}

					case 136: // YR ClearPreferredTargetCell
						if (triggerHouse != null)
							superweaponTargetWaypoints.Remove(triggerHouse);
						break;

					case 146: // Ares/Phobos FireSuperweaponAtWaypoint (triggers AresSuperweaponPower at Waypoint)
					{
						var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param1Int;
						if (triggerHouse != null && wpIdx >= 0 && data.Waypoints.TryGetValue(wpIdx, out var wpCell))
						{
							var targetWPos = world.Map.CenterOfCell(wpCell);
							var sw = world.ActorsWithTrait<AresSuperweaponPower>()
								.FirstOrDefault(pair => pair.Actor.Owner == triggerHouse && !pair.Actor.IsDead && pair.Actor.IsInWorld);
							if (sw.Actor != null)
								sw.Trait.ExecutePayload(sw.Actor, targetWPos);
						}

						break;
					}

					case 147: // Ares/Phobos ChargeSuperweapons (instantly charges house support powers)
					{
						var spm = triggerHouse?.PlayerActor.TraitOrDefault<SupportPowerManager>();
						if (spm != null)
						{
							foreach (var inst in spm.Powers.Values)
								inst.Charge(inst.TotalTicks);
						}

						break;
					}

					case 148: // Ares/Phobos GiveMoneyToHouse (Param1Int = credits delta)
					{
						var res = triggerHouse?.PlayerActor.TraitOrDefault<PlayerResources>();
						if (res != null && act.Param1Int != 0)
						{
							if (act.Param1Int > 0)
								res.GiveCash(act.Param1Int);
							else
								res.TakeCash(-act.Param1Int, false);
						}

						break;
					}

					case 149: // Ares ApplyEmpAtWaypoint (Param1Int = duration ticks, Waypoint = center)
					{
						var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param2;
						if (wpIdx >= 0 && data.Waypoints.TryGetValue(wpIdx, out var wpCell))
						{
							var center = world.Map.CenterOfCell(wpCell);
							var duration = act.Param1Int > 0 ? act.Param1Int : 150;
							foreach (var a in world.FindActorsOnCircle(center, WDist.FromCells(4)))
								a.TraitOrDefault<AresEmpDisable>()?.ApplyEmp(duration, 0, null);
						}

						break;
					}

					case 150: // Phobos/Ares AttachEffectAtWaypoint (Param1Int = duration, Param2 = speed%, Param3 = armor%)
					{
						var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param4;
						if (wpIdx >= 0 && data.Waypoints.TryGetValue(wpIdx, out var wpCell))
						{
							var center = world.Map.CenterOfCell(wpCell);
							var spec = new RA2AttachEffectSpec
							{
								Id = $"trigger_{tr.Data.Id}",
								Duration = act.Param1Int > 0 ? act.Param1Int : 200,
								SpeedMultiplier = act.Param2 > 0 ? act.Param2 : 125,
								ArmorMultiplier = act.Param3 > 0 ? act.Param3 : 125
							};
							foreach (var a in world.FindActorsOnCircle(center, WDist.FromCells(4)))
								a.TraitOrDefault<RA2AttachEffectManager>()?.Attach(spec, null);
						}

						break;
					}

					case 151: // Ares/Phobos RevealAreaAtWaypoint (reveals 8-cell radius around waypoint for HumanPlayer)
					{
						var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param1Int;
						if (HumanPlayer != null && wpIdx >= 0 && data.Waypoints.TryGetValue(wpIdx, out var wpCell))
						{
							var center = world.Map.CenterOfCell(wpCell);
							var cells = Shroud.ProjectedCellsInRange(world.Map, center, WDist.Zero, WDist.FromCells(8)).ToArray();
							HumanPlayer.Shroud.AddSource(new object(), Shroud.SourceType.Visibility, cells);
						}

						break;
					}

					case 152: // Ares/Phobos ChangeUnitOwnerAtWaypoint (transfers actors near waypoint to triggerHouse)
					{
						var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param1Int;
						if (triggerHouse != null && wpIdx >= 0 && data.Waypoints.TryGetValue(wpIdx, out var wpCell))
						{
							var center = world.Map.CenterOfCell(wpCell);
							foreach (var a in world.FindActorsOnCircle(center, WDist.FromCells(3)))
							{
								if (!a.IsDead && a.IsInWorld && GetEffectiveOwner(a) != triggerHouse && IsTransferableCampaignActor(a))
									TransferActorOwner(a, triggerHouse);
							}
						}

						break;
					}

					case 153: // Ares/Phobos DamageAreaAtWaypoint (Param1Int = damage, Waypoint = center)
					{
						var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param2;
						if (wpIdx >= 0 && data.Waypoints.TryGetValue(wpIdx, out var wpCell))
						{
							var center = world.Map.CenterOfCell(wpCell);
							var dmg = act.Param1Int > 0 ? act.Param1Int : 250;
							foreach (var a in world.FindActorsOnCircle(center, WDist.FromCells(3)))
							{
								if (!a.IsDead && a.IsInWorld)
									a.InflictDamage(world.WorldActor, new Damage(dmg));
							}
						}

						break;
					}

					case 154: // Ares/Phobos DisplayCustomMessage (Param1Raw = CSF key or literal message)
					{
						var raw = act.Param1Raw?.Trim();
						if (!string.IsNullOrEmpty(raw))
						{
							var msg = data.ResolveCsf(raw);
							TextNotificationsManager.AddMissionLine("EVA", msg, Color.Yellow);
						}

						break;
					}

					default:
						if (!TryExecutePhobosTriggerAction(tr, act, tagId, triggerHouse, sourceActor))
							RecordWarning($"UnhandledAction:{act.Type} in Trigger {tr.Data.Id} ({tr.Data.Name})");
						break;
				}
			}
		}

		void ExecuteWinLose(int houseIdx, bool isWin)
		{
			if (missionEnded || HumanPlayer == null)
				return;

			var targetPlayer = ResolvePlayerByIndex(houseIdx);
			if (targetPlayer != null && targetPlayer != HumanPlayer)
				return;

			missionEnded = true;
			InputLocked = false;
			CancelCameraPan();
			OnMissionEnded?.Invoke(isWin);

			var mo = HumanPlayer.PlayerActor.TraitOrDefault<MissionObjectives>();
			if (mo != null)
			{
				if (mo.Objectives.Count == 0)
					mo.Add(HumanPlayer, isWin ? "Mission Accomplished" : "Mission Failed", "Primary", true, true);

				for (var i = 0; i < mo.Objectives.Count; i++)
				{
					if (!mo.Objectives[i].Required || mo.Objectives[i].State != ObjectiveState.Incomplete)
						continue;

					if (isWin)
						mo.MarkCompleted(HumanPlayer, i);
					else
					{
						mo.MarkFailed(HumanPlayer, i);
						break;
					}
				}
			}
			else
			{
				world.EndGame();
			}
		}

		public static (int Count, int Interval) ResolveFlashSchedule(int requestedFrames)
		{
			const int Interval = 8;
			var frames = Math.Max(24, requestedFrames);
			var count = Math.Clamp((frames + Interval - 1) / Interval, 4, 30);
			return (count, Interval);
		}

		public static HashSet<PPos> CollectRevealCellsAround(Map map, CPos center, int radiusCells)
		{
			var result = new HashSet<PPos>();
			if (map == null || radiusCells <= 0)
				return result;

			foreach (var puv in Shroud.ProjectedCellsInRange(map, center, WDist.FromCells(radiusCells)))
				result.Add(puv);

			var rSq = radiusCells * radiusCells;
			for (var dy = -radiusCells; dy <= radiusCells; dy++)
			{
				for (var dx = -radiusCells; dx <= radiusCells; dx++)
				{
					if (dx * dx + dy * dy > rSq)
						continue;

					var c = new CPos(center.X + dx, center.Y + dy);
					var mpos = c.ToMPos(map);
					if (!map.Contains(mpos))
						continue;

					foreach (var puv in map.ProjectedCellsCovering(mpos))
						result.Add(puv);
				}
			}

			return result;
		}

		public static HashSet<PPos> CollectRevealZoneCells(Map map, CPos origin)
		{
			var result = CollectRevealCellsAround(map, origin, radiusCells: 20);
			if (map == null || !map.Contains(origin))
				return result;

			static bool IsWaterTerrain(Map m, CPos c) =>
				m.GetTerrainInfo(c).Type.Equals("Water", StringComparison.OrdinalIgnoreCase);

			// For landmass/island waypoints (e.g. Alcatraz), flood-fill the connected non-water zone
			// within a safe bound so high plateaus and cliffs are fully uncovered without leaking across the ocean.
			if (IsWaterTerrain(map, origin))
				return result;

			const int MaxZoneRadiusSq = 28 * 28;
			const int MaxZoneCells = 900;
			var visited = new HashSet<CPos> { origin };
			var queue = new Queue<CPos>();
			queue.Enqueue(origin);
			var dirs = new[] { new CVec(1, 0), new CVec(-1, 0), new CVec(0, 1), new CVec(0, -1) };

			while (queue.Count > 0 && visited.Count < MaxZoneCells)
			{
				var cur = queue.Dequeue();
				var mpos = cur.ToMPos(map);
				if (map.Contains(mpos))
				{
					foreach (var puv in map.ProjectedCellsCovering(mpos))
						result.Add(puv);
				}

				foreach (var d in dirs)
				{
					var next = cur + d;
					if (!visited.Add(next) || !map.Contains(next))
						continue;
					if ((next - origin).LengthSquared > MaxZoneRadiusSq)
						continue;
					if (IsWaterTerrain(map, next))
					{
						var shoreMpos = next.ToMPos(map);
						if (map.Contains(shoreMpos))
							foreach (var puv in map.ProjectedCellsCovering(shoreMpos))
								result.Add(puv);
						continue;
					}

					queue.Enqueue(next);
				}
			}

			return result;
		}

		static readonly Dictionary<string, string> CampaignExplosionAliases = new(StringComparer.OrdinalIgnoreCase)
		{
			{ "h2o_exp1", "huge_watersplash" },
			{ "h2o_exp2", "large_watersplash" },
			{ "h2o_exp3", "small_watersplash" },
			{ "wake1", "small_watersplash" },
			{ "gunfire", "piffpiff" },
			{ "death_e", "small_explosion" },
			{ "namisl_hd", "nuke_explosion" },
			{ "money", "ionring" },
			{ "xgrysml1", "tiny_grey_explosion" },
			{ "xgrysml2", "small_grey_explosion" },
			{ "xgrymed1", "medium_grey_explosion" },
			{ "xgrymed2", "large_grey_explosion" },
			{ "twlt026", "tiny_twlt" },
			{ "twlt036", "small_twlt" },
			{ "twlt050", "medium_twlt" },
			{ "twlt070", "large_twlt" },
			{ "twlt100", "verylarge_twlt" },
			{ "s_bang16", "tiny_bang" },
			{ "s_bang24", "small_bang" },
			{ "s_bang34", "medium_bang" },
			{ "s_bang48", "large_bang" }
		};

		public static string ResolveCampaignExplosionSequence(string rawAnimName)
		{
			if (string.IsNullOrWhiteSpace(rawAnimName))
				return null;

			var lower = rawAnimName.Trim().ToLowerInvariant();
			return CampaignExplosionAliases.TryGetValue(lower, out var mapped) ? mapped : lower;
		}

		static readonly HashSet<string> ObjectiveArrowAnims = new(StringComparer.OrdinalIgnoreCase)
		{
			"arrwn", "arrws", "arrwe", "arrww", "arrwnw", "arrwne", "arrwsw", "arrwse"
		};

		void PlayCampaignAnimationAt(int animIndex, CPos cell)
		{
			var pos = world.Map.CenterOfCell(cell);
			if (data.AnimationByIndex.TryGetValue(animIndex, out var animName) && !string.IsNullOrWhiteSpace(animName))
			{
				var lower = animName.Trim().ToLowerInvariant();
				if (ObjectiveArrowAnims.Contains(lower) && world.Map.Sequences.HasSequence("campaign-arrows", lower))
				{
					world.AddFrameEndTask(w => w.Add(new RA2CampaignAnimEffect(w, pos, "campaign-arrows", lower, "effect", loopCount: 2)));
					return;
				}

				var expSeq = ResolveCampaignExplosionSequence(lower);
				if (!string.IsNullOrEmpty(expSeq) && world.Map.Sequences.HasSequence("explosion", expSeq))
				{
					world.AddFrameEndTask(w => w.Add(new SpriteEffect(pos, w, "explosion", expSeq, "effect")));
					return;
				}
			}

			var radarPings = world.WorldActor.TraitOrDefault<RadarPings>();
			radarPings?.Add(() => true, pos, Color.Yellow, 90);
		}

		bool HasHumanExitingTeam()
		{
			if (!InputLocked || HumanPlayer == null)
				return false;

			for (var i = 0; i < activeTeams.Count; i++)
			{
				var team = activeTeams[i];
				if (team.Disbanded || team.Owner != HumanPlayer || team.Script == null || team.IsTransportTeam)
					continue;
				if (currentTick - team.CreatedTick > 600)
					continue;

				var hasLeaveStep = false;
				for (var s = team.StepIndex; s < team.Script.Steps.Count; s++)
				{
					if (team.Script.Steps[s].Action == 37)
					{
						hasLeaveStep = true;
						break;
					}
				}

				if (!hasLeaveStep)
					continue;

				for (var m = 0; m < team.Members.Count; m++)
				{
					var member = team.Members[m];
					if (member != null && !member.IsDead && !member.Disposed && member.IsInWorld
						&& !member.Info.HasTraitInfo<CargoInfo>())
						return true;
				}
			}

			return false;
		}

		void RunImmediateLeadingVariableSteps(ActiveTeam team)
		{
			if (team.Script == null)
				return;

			while (team.StepIndex < team.Script.Steps.Count)
			{
				var step = team.Script.Steps[team.StepIndex];
				if (step.Action == 39)
				{
					SetLocalVariable(step.Argument, true);
					team.StepIndex++;
					team.StepIssued = false;
					team.StepStartedTick = currentTick;
				}
				else if (step.Action == 40)
				{
					SetLocalVariable(step.Argument, false);
					team.StepIndex++;
					team.StepIssued = false;
					team.StepStartedTick = currentTick;
				}
				else
				{
					break;
				}
			}
		}

		void DamageBridgeAtWaypoint(CPos cell)
		{
			// 1. Check GroundLevelBridge / BridgePlaceholder / elevated bridge segment actors within 3 cells
			var center = world.Map.CenterOfCell(cell);
			var bridgeActors = world.FindActorsInCircle(center, WDist.FromCells(3))
				.Where(a => !a.IsDead && a.IsInWorld &&
					(a.Info.Name.StartsWith("lobrd", StringComparison.OrdinalIgnoreCase) ||
					a.Info.Name.StartsWith("bridge", StringComparison.OrdinalIgnoreCase) ||
					a.Info.Name.StartsWith("elev", StringComparison.OrdinalIgnoreCase)))
				.ToArray();

			if (bridgeActors.Length > 0)
			{
				foreach (var b in bridgeActors)
				{
					var health = b.TraitOrDefault<IHealth>();
					if (health != null && !health.IsDead)
						b.InflictDamage(world.WorldActor, new Damage(Math.Max(150, health.MaxHP / 3)));
				}

				return;
			}

			// 2. Check elevated BridgeHut (cabhut) within 6 cells -> trigger authentic bridge demolition
			var hutActors = world.FindActorsInCircle(center, WDist.FromCells(6))
				.Where(a => !a.IsDead && a.IsInWorld && a.Info.HasTraitInfo<BridgeHutInfo>())
				.OrderBy(a => (a.CenterPosition - center).HorizontalLengthSquared)
				.Take(1)
				.ToArray();

			if (hutActors.Length > 0)
			{
				var hut = hutActors[0];
				var demolishable = hut.TraitOrDefault<IDemolishable>();
				if (demolishable != null)
				{
					demolishable.Demolish(hut, world.WorldActor, 0, default);
					foreach (var kv in data.CellTags)
					{
						if ((kv.Key - cell).LengthSquared <= 36)
							SpringTagEvent(kv.Value, 31, hut);
					}

					return;
				}
			}

			// 3. Fallback for structure-based bridges (e.g. YR San Francisco Golden Gate Bridge casanf04/casanf09..14)
			// or Action 63 ("Apply 100 damage at waypoint") targeting actors/structures at the cell.
			var structTargets = world.ActorMap.GetActorsAt(cell)
				.Where(a => !a.IsDead && a.IsInWorld && a.Info.HasTraitInfo<BuildingInfo>())
				.Distinct()
				.ToArray();

			if (structTargets.Length == 0)
			{
				structTargets = world.FindActorsInCircle(center, WDist.FromCells(2))
					.Where(a => !a.IsDead && a.IsInWorld && a.Info.HasTraitInfo<BuildingInfo>())
					.OrderBy(a => (a.CenterPosition - center).HorizontalLengthSquared)
					.Take(1)
					.ToArray();
			}

			if (structTargets.Length > 0)
			{
				foreach (var s in structTargets)
				{
					var health = s.TraitOrDefault<IHealth>();
					if (health != null && !health.IsDead)
						s.InflictDamage(world.WorldActor, new Damage(Math.Max(350, (health.MaxHP + 2) / 3)));
				}

				return;
			}

			foreach (var a in world.FindActorsInCircle(center, WDist.FromCells(2)))
			{
				if (!a.IsDead && a.IsInWorld && a.Info.HasTraitInfo<IHealthInfo>())
					a.InflictDamage(world.WorldActor, new Damage(100));
			}
		}

		void SpawnCrateAt(CPos cell, int powerupIndex)
		{
			var crateActor = world.Map.Rules.Actors.ContainsKey("crate.campaign") ? "crate.campaign" : "crate";
			if (!world.Map.Rules.Actors.ContainsKey(crateActor))
				return;

			if (world.ActorMap.GetActorsAt(cell).Any(a => a.Info.Name.StartsWith("crate", StringComparison.OrdinalIgnoreCase)))
				return;

			world.AddFrameEndTask(w =>
			{
				w.CreateActor(crateActor, new TypeDictionary
				{
					new OwnerInit(w.Players.First(p => p.InternalName == "Neutral")),
					new LocationInit(cell),
					new RA2CratePowerupInit(powerupIndex)
				});
			});
		}

		void FlashTeamActors(string teamTypeId, int frames)
		{
			if (world.IsLoadingGameSave)
				return;

			var (count, interval) = ResolveFlashSchedule(frames);
			var flashed = false;

			foreach (var team in activeTeams)
			{
				if (team.Disbanded || !team.TeamType.Id.Equals(teamTypeId, StringComparison.OrdinalIgnoreCase))
					continue;

				foreach (var m in team.Members)
				{
					if (m != null && !m.IsDead && m.IsInWorld)
					{
						world.AddFrameEndTask(w => w.Add(new FlashTarget(m, new float3(2.2f, 2.2f, 2.2f), count, interval, holdHalfInterval: true)));
						flashed = true;
					}
				}
			}

			// Fallback: if TeamType was not yet active, flash matching house+taskforce units on map
			if (!flashed && data.TeamTypes.TryGetValue(teamTypeId, out var tt) &&
				data.TaskForces.TryGetValue(tt.TaskForceId, out var tf))
			{
				var owner = ResolvePlayer(tt.House);
				var types = new HashSet<string>(tf.Entries.Select(e => e.ActorType), StringComparer.OrdinalIgnoreCase);
				foreach (var a in world.Actors)
				{
					if (!a.IsDead && a.IsInWorld && (owner == null || a.Owner == owner) && types.Contains(a.Info.Name))
						world.AddFrameEndTask(w => w.Add(new FlashTarget(a, new float3(2.2f, 2.2f, 2.2f), count, interval, holdHalfInterval: true)));
				}
			}
		}

		public static string ResolveCampaignAudioFile(string rawFileName, IReadOnlyFileSystem fs, IReadOnlyPackage mapPackage = null)
		{
			if (string.IsNullOrWhiteSpace(rawFileName))
				return null;

			var candidate = rawFileName.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)
				? rawFileName
				: rawFileName + ".wav";

			if ((mapPackage != null && mapPackage.Contains(candidate)) || (fs != null && fs.Exists(candidate)))
				return candidate;

			var lower = candidate.ToLowerInvariant();
			if (!string.Equals(lower, candidate, StringComparison.Ordinal) &&
				((mapPackage != null && mapPackage.Contains(lower)) || (fs != null && fs.Exists(lower))))
				return lower;

			return null;
		}

		void PlayEvaSpeech(string evaKey)
		{
			if (world.IsLoadingGameSave || string.IsNullOrEmpty(evaKey))
				return;

			var side = HumanPlayer?.Faction.Side ?? "";
			string wav = null;
			if (side.Equals("Yuri", StringComparison.OrdinalIgnoreCase))
				data.EvaYuriWav.TryGetValue(evaKey, out wav);
			if (string.IsNullOrEmpty(wav) && side.Equals("Soviets", StringComparison.OrdinalIgnoreCase))
				data.EvaSovietWav.TryGetValue(evaKey, out wav);
			if (string.IsNullOrEmpty(wav))
				data.EvaAlliedWav.TryGetValue(evaKey, out wav);
			if (string.IsNullOrEmpty(wav))
				data.EvaSovietWav.TryGetValue(evaKey, out wav);

			if (string.IsNullOrEmpty(wav) || Game.Sound == null)
				return;

			var file = ResolveCampaignAudioFile(wav, Game.ModData?.DefaultFileSystem, world.Map?.Package);
			if (string.IsNullOrEmpty(file))
				return;

			// Sidebar PIP movies play on their own channel and must not delay EVA speech cues.
			if (activeEvaSpeech != null && !activeEvaSpeech.Complete)
			{
				if (evaSpeechQueue.Count < 8)
					evaSpeechQueue.Enqueue(file);
				return;
			}

			activeEvaSpeech = Game.Sound.Play(SoundType.UI, file);
		}

		void TickEvaSpeechQueue()
		{
			if (evaSpeechQueue.Count == 0 || Game.Sound == null)
				return;

			if (activeEvaSpeech != null && !activeEvaSpeech.Complete)
				return;

			var nextFile = ResolveCampaignAudioFile(evaSpeechQueue.Dequeue(), Game.ModData?.DefaultFileSystem, world.Map?.Package);
			if (!string.IsNullOrEmpty(nextFile))
				activeEvaSpeech = Game.Sound.Play(SoundType.UI, nextFile);
		}

		void PlayCampaignSound(string keyOrIndex, CPos? cell, int waypointIndex = -1)
		{
			if (world.IsLoadingGameSave || string.IsNullOrEmpty(keyOrIndex))
				return;

			var key = keyOrIndex;
			if (int.TryParse(keyOrIndex, out var idx) && data.SoundKeyByIndex.TryGetValue(idx, out var resolved))
				key = resolved;

			if (!data.Sounds.TryGetValue(key, out var entry) || entry.Files.Length == 0)
				return;

			// Skip looping ambient background loops if already playing at waypoint
			if (entry.IsAmbient && waypointIndex >= 0 && ambientSoundsByWaypoint.ContainsKey(waypointIndex))
				return;

			// Use CosmeticRandom (never world.SharedRandom) so audio playback never causes save/replay desyncs.
			var pick = entry.Files[Game.CosmeticRandom.Next(entry.Files.Length)];
			var file = ResolveCampaignAudioFile(pick, Game.ModData?.DefaultFileSystem, world.Map?.Package);
			if (string.IsNullOrEmpty(file))
				return;

			if (cell.HasValue)
			{
				var snd = Game.Sound?.Play(SoundType.World, file, world.Map.CenterOfCell(cell.Value));
				if (snd != null && waypointIndex >= 0 && (entry.IsLoop || entry.IsAmbient))
					ambientSoundsByWaypoint[waypointIndex] = snd;
			}
			else
			{
				Game.Sound?.Play(SoundType.UI, file);
			}
		}

		void TryPlayWav(string file, CPos? cell)
		{
			if (world.IsLoadingGameSave || Game.Sound == null)
				return;

			var resolved = ResolveCampaignAudioFile(file, Game.ModData?.DefaultFileSystem, world.Map?.Package);
			if (string.IsNullOrEmpty(resolved))
				return;

			if (cell.HasValue)
				Game.Sound.Play(SoundType.World, resolved, world.Map.CenterOfCell(cell.Value));
			else
				Game.Sound.Play(SoundType.UI, resolved);
		}

		void TriggerLightningStormCluster(CPos centerCell)
		{
			// Immediate central strike + staggered multi-wave lightning storm over ~4 seconds
			FireSingleCampaignLightningBolt(centerCell);
			activeCampaignStorms.Add(new ActiveCampaignStorm
			{
				Center = centerCell,
				RemainingStrikes = 8,
				NextStrikeTick = currentTick + 10
			});
		}

		void TickActiveCampaignStorms()
		{
			for (var i = activeCampaignStorms.Count - 1; i >= 0; i--)
			{
				var storm = activeCampaignStorms[i];
				if (currentTick < storm.NextStrikeTick)
					continue;

				var dx = world.SharedRandom.Next(-4, 5);
				var dy = world.SharedRandom.Next(-4, 5);
				var strikeCell = storm.Center + new CVec(dx, dy);
				if (world.Map.Contains(strikeCell))
					FireSingleCampaignLightningBolt(strikeCell);

				storm.RemainingStrikes--;
				if (storm.RemainingStrikes <= 0)
					activeCampaignStorms.RemoveAt(i);
				else
					storm.NextStrikeTick = currentTick + 12;
			}
		}

		void FireSingleCampaignLightningBolt(CPos cell)
		{
			var weapon = ResolveCampaignWeapon(-1, "LightningStorm")
				?? ResolveCampaignWeapon(-1, "LargeBarrelExplode");
			if (weapon == null)
				return;

			PlayCampaignSound("LightningStrike", cell);
			weapon.Impact(Target.FromPos(world.Map.CenterOfCell(cell)), world.WorldActor);
		}

		GameRules.WeaponInfo ResolveCampaignWeapon(int weaponIndex, string fallbackName)
		{
			if (weaponIndex >= 0 && data.WeaponByIndex.TryGetValue(weaponIndex, out var wName) && !string.IsNullOrWhiteSpace(wName))
			{
				if (world.Map.Rules.Weapons.TryGetValue(wName, out var exact))
					return exact;
				var ci = world.Map.Rules.Weapons.FirstOrDefault(kv => kv.Key.Equals(wName, StringComparison.OrdinalIgnoreCase)).Value;
				if (ci != null)
					return ci;
			}

			if (!string.IsNullOrEmpty(fallbackName) && world.Map.Rules.Weapons.TryGetValue(fallbackName, out var fallback))
				return fallback;

			return null;
		}

		SupportPowerInstance ResolveSupportPowerInstance(SupportPowerManager spm, int swIndex, string rawName)
		{
			if (spm == null)
				return null;

			string swName = null;
			if (swIndex >= 0 && data.SuperWeaponByIndex.TryGetValue(swIndex, out var indexed))
				swName = indexed;
			else if (!string.IsNullOrWhiteSpace(rawName) && !int.TryParse(rawName.Trim(), out _))
				swName = rawName.Trim();

			if (string.IsNullOrEmpty(swName))
				return null;

			if (spm.Powers.TryGetValue(swName, out var exact))
				return exact;

			return spm.Powers.Values.FirstOrDefault(inst =>
				inst.Key.Contains(swName, StringComparison.OrdinalIgnoreCase)
				|| (inst.Info?.OrderName?.Contains(swName, StringComparison.OrdinalIgnoreCase) ?? false));
		}

		void OrderActorGoBerzerk(Actor actor)
		{
			if (actor == null || actor.IsDead || !actor.IsInWorld)
				return;

			var target = world.FindActorsInCircle(actor.CenterPosition, WDist.FromCells(12))
				.Where(a => a != actor && !a.IsDead && a.IsInWorld && a.Info.HasTraitInfo<IHealthInfo>() &&
					(a.Info.HasTraitInfo<MobileInfo>() || a.Info.HasTraitInfo<BuildingInfo>()))
				.OrderBy(a => (a.CenterPosition - actor.CenterPosition).HorizontalLengthSquared)
				.FirstOrDefault();

			if (target != null)
				OrderActorAttackOrMove(actor, target, forceAttack: true);
			else
				QueueSafeHunt(actor);
		}

		public static bool IsTransferableCampaignActor(Actor actor)
		{
			if (actor == null || actor.IsDead)
				return false;

			if (actor == actor.World?.WorldActor || actor == actor.Owner?.PlayerActor)
				return false;

			return IsTransferableCampaignActorInfo(actor.Info);
		}

		public static bool IsTransferableCampaignActorInfo(ActorInfo info)
		{
			if (info == null)
				return false;

			var name = info.Name;
			if (name.Equals(SystemActors.World.ToString(), StringComparison.OrdinalIgnoreCase)
				|| name.Equals(SystemActors.EditorWorld.ToString(), StringComparison.OrdinalIgnoreCase)
				|| name.Equals(SystemActors.Player.ToString(), StringComparison.OrdinalIgnoreCase)
				|| name.Equals(SystemActors.EditorPlayer.ToString(), StringComparison.OrdinalIgnoreCase))
				return false;

			// Match RA2/YR TechnoClass::Array: only real structures, units, infantry, and aircraft may change house.
			// Never transfer PlayerActor, WorldActor, cameras, or invisible prerequisite proxy actors.
			return info.HasTraitInfo<BuildingInfo>()
				|| info.HasTraitInfo<MobileInfo>()
				|| info.HasTraitInfo<AircraftInfo>();
		}

		void DestroyTeamsOfType(string teamTypeId)
		{
			foreach (var t in activeTeams)
			{
				if (!t.Disbanded && t.TeamType.Id.Equals(teamTypeId, StringComparison.OrdinalIgnoreCase))
					DisbandTeam(t);
			}
		}
	}
}
