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
using System.Globalization;
using System.Linq;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.FileFormats.Mpr;
using OpenRA.Mods.RA2.Traits.AresPhobos;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Campaign
{
	public sealed partial class RA2CampaignEngine
	{
		void SpringPhobosCellEntryEvent(string tagId, Actor actor, int actorHouseIndex)
		{
			if (string.IsNullOrEmpty(tagId) || actor == null || !triggersByTag.TryGetValue(tagId, out var list))
				return;

			var actorName = actor.Info.Name;
			foreach (var tr in list)
			{
				if (!tr.Enabled || tr.Destroyed)
					continue;

				var matched = false;
				for (var i = 0; i < tr.Data.Events.Count; i++)
				{
					var ev = tr.Data.Events[i];
					if (ev.Type != 604)
						continue;

					var expectedType = RA2CampaignData.NormalizeActorType(ev.Param3Raw);
					if (!string.IsNullOrEmpty(expectedType) && !actorName.Equals(expectedType, StringComparison.OrdinalIgnoreCase))
						continue;

					if (ev.Param2Int >= 0 && actorHouseIndex >= 0 && ev.Param2Int != actorHouseIndex
						&& ResolvePlayerByIndex(ev.Param2Int) != ResolvePlayerByIndex(actorHouseIndex))
						continue;

					tr.EventLatched[i] = true;
					matched = true;
				}

				if (matched)
					TryFireTrigger(tr, tagId, actor);
			}
		}

		/// <summary>
		/// Evaluates Phobos extended Trigger Event conditions (500-535 variable comparisons &amp; 600-606 extended queries).
		/// </summary>
		public static bool EvaluatePhobosComparison(int lhs, int rhs, int opIndex)
		{
			return opIndex switch
			{
				0 => lhs == rhs,
				1 => lhs < rhs,
				2 => lhs > rhs,
				3 => lhs <= rhs,
				4 => lhs >= rhs,
				5 => lhs != rhs,
				_ => false
			};
		}

		/// <summary>
		/// Evaluates Phobos Action 501/504 binary/unary integer variable operations.
		/// Op codes match Phobos: 0=Set, 1=Add, 2=Sub, 3=Mul, 4=Div, 5=Mod, 6=LeftShift, 7=RightShift, 8=Invert, 9=BitAnd, 10=BitOr, 11=BitXor.
		/// </summary>
		public static int ApplyPhobosVariableOperation(int lhs, int rhs, int op)
		{
			return op switch
			{
				0 => rhs,
				1 => unchecked(lhs + rhs),
				2 => unchecked(lhs - rhs),
				3 => unchecked(lhs * rhs),
				4 => rhs != 0 ? lhs / rhs : lhs,
				5 => rhs != 0 ? lhs % rhs : lhs,
				6 => lhs << Math.Clamp(rhs, 0, 31),
				7 => lhs >> Math.Clamp(rhs, 0, 31),
				8 => ~lhs,
				9 => lhs & rhs,
				10 => lhs | rhs,
				11 => lhs ^ rhs,
				_ => rhs
			};
		}

		bool TryEvaluatePhobosEventCondition(TriggerRuntime tr, CampaignEventData ev, out bool result)
		{
			result = false;
			var type = ev.Type;

			// Phobos Local / Global Variable comparison events (500..535):
			// 500..505: LocalVar[p1] op Literal(p2)
			// 506..511: GlobalVar[p1] op Literal(p2)
			// 512..517: LocalVar[p1] op LocalVar[p2]
			// 518..523: GlobalVar[p1] op GlobalVar[p2]
			// 524..529: LocalVar[p1] op GlobalVar[p2]
			// 530..535: GlobalVar[p1] op LocalVar[p2]
			if (type >= 500 && type <= 535)
			{
				var group = (type - 500) / 6;
				var op = (type - 500) % 6;

				// Support both RA2 event parameter encodings: (Param1=varIdx, Param2Int=rhs) OR (Param1=2, Param2Int=varIdx, Param3Raw=rhs).
				int varA;
				int rawB;
				if (ev.Param1 == 2 && !string.IsNullOrWhiteSpace(ev.Param3Raw)
					&& int.TryParse(ev.Param3Raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedB))
				{
					varA = ev.Param2Int;
					rawB = parsedB;
				}
				else
				{
					varA = ev.Param1;
					rawB = ev.Param2Int;
				}

				var lhs = group is 0 or 2 or 4 ? GetLocalIntVariable(varA) : GetGlobalIntVariable(varA);
				var rhs = group switch
				{
					0 or 1 => rawB,
					2 or 5 => GetLocalIntVariable(rawB),
					_ => GetGlobalIntVariable(rawB)
				};

				result = EvaluatePhobosComparison(lhs, rhs, op);
				return true;
			}

			switch (type)
			{
				case 600: // Phobos ShieldBroken (house has an actor with broken PhobosShield)
				{
					var p = ResolvePlayer(tr.Data.House);
					result = world.Actors.Any(a => !a.IsDead && a.IsInWorld
						&& (p == null || a.Owner == p)
						&& a.TraitOrDefault<PhobosShield>() is { IsBroken: true });
					return true;
				}

				case 601: // Phobos HouseOwnsTechnoType (Param3Raw = type, Param2Int = minCount)
				{
					var aType = RA2CampaignData.NormalizeActorType(ev.Param3Raw);
					var p = ResolvePlayer(tr.Data.House);
					result = !string.IsNullOrEmpty(aType) && CountLivingActorOfType(p, aType) >= Math.Max(1, ev.Param2Int);
					return true;
				}

				case 602: // Phobos HouseDoesNotOwnTechnoType (Param3Raw = type, Param2Int = threshold)
				{
					var aType = RA2CampaignData.NormalizeActorType(ev.Param3Raw);
					var p = ResolvePlayer(tr.Data.House);
					result = !string.IsNullOrEmpty(aType) && CountLivingActorOfType(p, aType) < Math.Max(1, ev.Param2Int);
					return true;
				}

				case 603: // Phobos ShieldActive (house has an actor with intact active PhobosShield)
				{
					var p = ResolvePlayer(tr.Data.House);
					result = world.Actors.Any(a => !a.IsDead && a.IsInWorld
						&& (p == null || a.Owner == p)
						&& a.TraitOrDefault<PhobosShield>() is { IsBroken: false, CurrentStrength: > 0 });
					return true;
				}

				case 605: // Phobos HouseHasAttachEffect (Param3Raw = effect ID or empty for any active effect)
				{
					var p = ResolvePlayer(tr.Data.House);
					var effectId = ev.Param3Raw?.Trim();
					result = world.Actors.Any(a => !a.IsDead && a.IsInWorld
						&& (p == null || a.Owner == p)
						&& a.TraitOrDefault<RA2AttachEffectManager>() is { ActiveEffectCount: > 0 } mgr
						&& (string.IsNullOrEmpty(effectId) || mgr.HasActiveEffect(effectId)));
					return true;
				}

				case 606: // Phobos HouseCreditsAtLeast
				{
					var p = ResolvePlayerByIndex(ev.Param1) ?? ResolvePlayer(tr.Data.House);
					var res = p?.PlayerActor.TraitOrDefault<PlayerResources>();
					result = res != null && (res.Cash + res.Resources) >= ev.Param2Int;
					return true;
				}

				default:
					return false;
			}
		}

		bool TryExecutePhobosTriggerAction(TriggerRuntime tr, CampaignActionData act, string tagId, Player triggerHouse, Actor sourceActor)
		{
			switch (act.Type)
			{
				case 500: // Phobos SaveGame / Checkpoint notification
				{
					if (!world.IsLoadingGameSave)
					{
						var label = !string.IsNullOrWhiteSpace(act.Param1Raw) ? data.ResolveCsf(act.Param1Raw) : "Checkpoint reached.";
						OnTextMessage?.Invoke("PHOBOS_SAVE", label);
					}

					return true;
				}

				case 501: // Phobos EditVariable (Param1Int=varIdx, Param2=op, Param3=operand, Param4=isGlobal)
				{
					var isGlobal = act.Param4 != 0;
					var cur = isGlobal ? GetGlobalIntVariable(act.Param1Int) : GetLocalIntVariable(act.Param1Int);
					var next = ApplyPhobosVariableOperation(cur, act.Param3, act.Param2);
					if (isGlobal)
						SetGlobalIntVariable(act.Param1Int, next);
					else
						SetLocalIntVariable(act.Param1Int, next);
					return true;
				}

				case 502: // Phobos GenerateRandomNumber (Param1Int=varIdx, Param2=min, Param3=max, Param4=isGlobal)
				{
					var min = Math.Min(act.Param2, act.Param3);
					var max = Math.Max(act.Param2, act.Param3);
					var rolled = max > min ? world.SharedRandom.Next(min, max + 1) : min;
					if (act.Param4 != 0)
						SetGlobalIntVariable(act.Param1Int, rolled);
					else
						SetLocalIntVariable(act.Param1Int, rolled);
					return true;
				}

				case 503: // Phobos PrintVariableValue (Param1Int=varIdx, Param2=isGlobal)
				{
					if (!world.IsLoadingGameSave)
					{
						var isGlobal = act.Param2 != 0;
						var val = isGlobal ? GetGlobalIntVariable(act.Param1Int) : GetLocalIntVariable(act.Param1Int);
						var prefix = isGlobal ? $"Global[{act.Param1Int}]" : $"Local[{act.Param1Int}]";
						OnTextMessage?.Invoke(prefix, $"{prefix} = {val}");
					}

					return true;
				}

				case 504: // Phobos BinaryOperation (Param1Int=dstIdx, Param2=op, Param3=srcIdx, Param4=dstIsGlobal, Param5=srcIsGlobal)
				{
					var dstGlobal = act.Param4 != 0;
					var srcGlobal = act.Param5 != 0;
					var lhs = dstGlobal ? GetGlobalIntVariable(act.Param1Int) : GetLocalIntVariable(act.Param1Int);
					var rhs = srcGlobal ? GetGlobalIntVariable(act.Param3) : GetLocalIntVariable(act.Param3);
					var next = ApplyPhobosVariableOperation(lhs, rhs, act.Param2);
					if (dstGlobal)
						SetGlobalIntVariable(act.Param1Int, next);
					else
						SetLocalIntVariable(act.Param1Int, next);
					return true;
				}

				case 505: // Phobos FireSuperWeaponAtLocation (Param1Int=swIdx, Param2=houseIdx, Param3=X, Param4=Y)
				case 506: // Phobos FireSuperWeaponAtWaypoint (Param1Int=swIdx, Param2=houseIdx, Waypoint=target)
				{
					var house = ResolvePlayerByIndex(act.Param2) ?? triggerHouse ?? HumanPlayer;
					CPos? targetCell = null;
					if (act.Type == 506)
					{
						var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param3;
						if (data.Waypoints.TryGetValue(wpIdx, out var wpCell))
							targetCell = wpCell;
					}
					else if (MprMapMapper.TryConvertRa2Cell(act.Param3, act.Param4, data.Ra2Width, world.Map.MapSize.X, world.Map.MapSize.Y, out var cell, out _))
					{
						targetCell = cell;
					}

					if (house != null && targetCell.HasValue)
						FirePhobosSuperweaponForHouse(house, act.Param1Int, act.Param1Raw, targetCell.Value);

					return true;
				}

				case 510: // Phobos ToggleMCVRedeploy
				{
					var target = triggerHouse ?? HumanPlayer;
					if (target != null)
					{
						var overrides = target.PlayerActor.TraitOrDefault<RA2CampaignTechOverrides>();
						overrides?.ApplyTechLevelOverride(target.PlayerActor, "amcv", act.Param1Int != 0 ? 1 : 11);
					}

					return true;
				}

				case 511: // Phobos UndeployBuildingToWaypoint
				{
					var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param2;
					data.Waypoints.TryGetValue(wpIdx, out var destCell);
					var hasDest = data.Waypoints.ContainsKey(wpIdx);
					if (!string.IsNullOrEmpty(tagId) && actorsByTag.TryGetValue(tagId, out var ids))
					{
						foreach (var id in ids.ToArray())
						{
							var a = world.Actors.FirstOrDefault(x => x.ActorID == id && !x.IsDead && x.IsInWorld);
							var trf = a?.TraitOrDefault<Transforms>();
							if (trf != null)
							{
								trf.DeployTransform(false);
							}
							else if (a != null && hasDest)
							{
								OrderActorMoveTo(a, destCell, 2);
							}
						}
					}

					return true;
				}

				case 600: // Phobos AttachEffectAtWaypoint (full spec: Param1Int=duration, Param2=speed%, Param3=armor%, Param4=firepower%, Param5=rof%)
				{
					var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param1Int;
					if (data.Waypoints.TryGetValue(wpIdx, out var wpCell))
					{
						var center = world.Map.CenterOfCell(wpCell);
						var spec = new RA2AttachEffectSpec
						{
							Id = $"phobos_{tr.Data.Id}",
							Duration = act.Param1Int > 0 ? act.Param1Int : 200,
							SpeedMultiplier = act.Param2 > 0 ? act.Param2 : 100,
							ArmorMultiplier = act.Param3 > 0 ? act.Param3 : 100,
							FirepowerMultiplier = act.Param4 > 0 ? act.Param4 : 100,
							ROFMultiplier = act.Param5 > 0 ? act.Param5 : 100
						};
						foreach (var a in world.FindActorsInCircle(center, WDist.FromCells(4)))
							a.TraitOrDefault<RA2AttachEffectManager>()?.Attach(spec, sourceActor);
					}

					return true;
				}

				case 601: // Phobos BreakOrRestoreShield (Param1Int >= 0: set shield delta; < 0: break)
				{
					var wpIdx = act.WaypointIndex;
					IEnumerable<Actor> targets = wpIdx >= 0 && data.Waypoints.TryGetValue(wpIdx, out var wpCell)
						? world.FindActorsInCircle(world.Map.CenterOfCell(wpCell), WDist.FromCells(4))
						: (!string.IsNullOrEmpty(tagId) && actorsByTag.TryGetValue(tagId, out var ids)
							? world.Actors.Where(a => !a.IsDead && a.IsInWorld && ids.Contains(a.ActorID))
							: Array.Empty<Actor>());

					foreach (var a in targets)
					{
						var shield = a.TraitOrDefault<PhobosShield>();
						if (shield == null)
							continue;
						if (act.Param1Int < 0)
							shield.AbsorbIncomingDamage(world.WorldActor, new Damage(shield.CurrentStrength + 10000));
						else
							shield.ModifyStrength(act.Param1Int > 0 ? act.Param1Int : shield.MaxStrength, null);
					}

					return true;
				}

				case 602: // Phobos ConvertActorsAtWaypoint (invokes AresConvertsTo.TryConvertScript)
				{
					var wpIdx = act.WaypointIndex;
					IEnumerable<Actor> targets = wpIdx >= 0 && data.Waypoints.TryGetValue(wpIdx, out var wpCell)
						? world.FindActorsInCircle(world.Map.CenterOfCell(wpCell), WDist.FromCells(4))
						: (!string.IsNullOrEmpty(tagId) && actorsByTag.TryGetValue(tagId, out var ids)
							? world.Actors.Where(a => !a.IsDead && a.IsInWorld && ids.Contains(a.ActorID))
							: Array.Empty<Actor>());

					foreach (var a in targets.ToArray())
						a.TraitOrDefault<AresConvertsTo>()?.TriggerScriptConvert();

					return true;
				}

				case 603: // Phobos GiveExperienceAtWaypoint (Param1Int=levels or XP)
				{
					var wpIdx = act.WaypointIndex;
					if (wpIdx >= 0 && data.Waypoints.TryGetValue(wpIdx, out var wpCell))
					{
						var levels = act.Param1Int is >= 1 and <= 5 ? act.Param1Int : 1;
						foreach (var a in world.FindActorsInCircle(world.Map.CenterOfCell(wpCell), WDist.FromCells(4)))
							a.TraitOrDefault<GainsExperience>()?.GiveLevels(levels, silent: false);
					}

					return true;
				}

				case 604: // Phobos TransactMoney (Param1Int = delta, Param2 = houseIdx)
				{
					var target = ResolvePlayerByIndex(act.Param2) ?? triggerHouse ?? HumanPlayer;
					var res = target?.PlayerActor.TraitOrDefault<PlayerResources>();
					if (res != null && act.Param1Int != 0)
						res.ChangeCash(act.Param1Int);
					return true;
				}

				case 605: // Phobos LaunchSW by index/name at Waypoint
				{
					var house = triggerHouse ?? HumanPlayer;
					var wpIdx = act.WaypointIndex >= 0 ? act.WaypointIndex : act.Param2;
					if (house != null && data.Waypoints.TryGetValue(wpIdx, out var wpCell))
						FirePhobosSuperweaponForHouse(house, act.Param1Int, act.Param1Raw, wpCell);
					return true;
				}

				default:
					return false;
			}
		}

		void FirePhobosSuperweaponForHouse(Player house, int swIndex, string rawName, CPos targetCell)
		{
			var targetWPos = world.Map.CenterOfCell(targetCell);
			var swName = swIndex >= 0 && data.SuperWeaponByIndex.TryGetValue(swIndex, out var indexed)
				? indexed
				: rawName;

			// 1. Try AresSuperweaponPower first (supports detached fire without needing charge)
			var aresSw = world.ActorsWithTrait<AresSuperweaponPower>()
				.FirstOrDefault(p => p.Actor.Owner == house && !p.Actor.IsDead && p.Actor.IsInWorld
					&& (string.IsNullOrEmpty(swName)
						|| p.Trait.Info.OrderName.Contains(swName, StringComparison.OrdinalIgnoreCase)));
			if (aresSw.Actor != null)
			{
				aresSw.Trait.ExecutePayload(aresSw.Actor, targetWPos);
				return;
			}

			// 2. Fallback to SupportPowerManager on house
			var spm = house.PlayerActor.TraitOrDefault<SupportPowerManager>();
			var inst = ResolveSupportPowerInstance(spm, swIndex, swName)
				?? spm?.Powers.Values.FirstOrDefault(p => !p.Disabled);
			if (inst != null)
			{
				inst.Charge(inst.TotalTicks);
				inst.Activate(new Order(inst.Key, house.PlayerActor, Target.FromCell(world, targetCell), false));
			}
		}

		bool TryExecutePhobosScriptStep(ActiveTeam team, CampaignScriptStep step, List<Actor> members)
		{
			var action = step.Action;

			// Phobos ScriptActions 71-76 (extended standard range)
			switch (action)
			{
				case 71: // Phobos TimedAreaGuard (guard area for step.Argument seconds)
				case 10100:
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						team.StepWaitUntilTick = currentTick + Math.Max(1, step.Argument) * ClassicEventTicksPerUnit;
						foreach (var m in members)
							WakeActor(m);
					}
					else
					{
						if (currentTick % 25 == 0)
						{
							var enemy = FindBestTargetNearCell(team.Owner, members[0].Location, 8);
							if (enemy != null && team.Owner.RelationshipWith(enemy.Owner) == PlayerRelationship.Enemy)
							{
								foreach (var m in members)
									if (m.IsIdle)
										OrderActorAttackOrMove(m, enemy);
							}
						}

						if (currentTick >= team.StepWaitUntilTick)
							AdvanceScriptStep(team);
					}

					return true;
				}

				case 72: // Phobos LoadIntoTransports
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						var transport = team.TransportActor
							?? members.FirstOrDefault(m => m.Info.HasTraitInfo<CargoInfo>())
							?? world.Actors
								.Where(a => !a.IsDead && a.IsInWorld && a.Owner == team.Owner && a.Info.HasTraitInfo<CargoInfo>() && !a.Info.HasTraitInfo<BuildingInfo>())
								.OrderBy(a => (a.CenterPosition - members[0].CenterPosition).HorizontalLengthSquared)
								.FirstOrDefault();
						if (transport != null)
						{
							team.TransportActor = transport;
							if (!team.TransportActors.Contains(transport))
								team.TransportActors.Add(transport);
							team.IsTransportTeam = true;
							foreach (var m in members)
								if (m != transport && m.Info.HasTraitInfo<PassengerInfo>())
									OrderActorEnterBuildingOrMove(m, transport);
						}
						else
							AdvanceScriptStep(team);
					}
					else if (currentTick - team.StepStartedTick >= 90 || members.All(m => m == team.TransportActor || !m.IsInWorld))
					{
						AdvanceScriptStep(team);
					}

					return true;
				}

				case 73: // Phobos WaitUntilFullAmmo
				case 10101:
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
					}

					var allFull = members.All(m =>
					{
						var ap = m.TraitOrDefault<AmmoPool>();
						return ap == null || ap.HasFullAmmo;
					});

					if (allFull || currentTick - team.StepStartedTick >= 900)
						AdvanceScriptStep(team);

					return true;
				}

				case 74: // Phobos RepeatAttackCloser
				case 75: // Phobos RepeatAttackFurther
				{
					if (!team.StepIssued)
					{
						team.StepIssued = true;
						team.StepStartedTick = currentTick;
						var enemies = world.Actors
							.Where(a => !a.IsDead && a.IsInWorld && team.Owner.RelationshipWith(a.Owner) == PlayerRelationship.Enemy
								&& a.Info.HasTraitInfo<IHealthInfo>() && MatchesTargetClass(a, step.Argument))
							.ToList();
						var target = action == 75
							? enemies.OrderByDescending(a => (a.CenterPosition - members[0].CenterPosition).HorizontalLengthSquared).FirstOrDefault()
							: enemies.OrderBy(a => (a.CenterPosition - members[0].CenterPosition).HorizontalLengthSquared).FirstOrDefault();
						if (target != null)
							foreach (var m in members)
								OrderActorAttackOrMove(m, target);
						else
							AdvanceScriptStep(team);
					}
					else if ((currentTick - team.StepStartedTick >= 45 && members.All(m => m.IsIdle)) || currentTick - team.StepStartedTick >= 600)
					{
						AdvanceScriptStep(team);
					}

					return true;
				}

				case 76: // Phobos RepeatAttackThreat / ConvertScript
				{
					var anyConverted = false;
					foreach (var m in members.ToArray())
					{
						if (m.TraitOrDefault<AresConvertsTo>() is { } conv && conv.TriggerScriptConvert())
							anyConverted = true;
					}

					if (!anyConverted)
					{
						var threat = FindNearestEnemyByClass(team.Owner, members[0].CenterPosition, 8);
						if (threat != null)
							foreach (var m in members)
								OrderActorAttackOrMove(m, threat);
					}

					AdvanceScriptStep(team);
					return true;
				}
			}

			// Phobos 10000..10049: Attack specific TechnoType (10000=Building, 10001=Vehicle, 10002=Infantry, 10003=Aircraft, 10004+=Any)
			if (action >= 10000 && action <= 10049)
			{
				if (!team.StepIssued)
				{
					team.StepIssued = true;
					team.StepStartedTick = currentTick;
					var targetType = ResolvePhobosTechnoTypeByAction(action - 10000, step.Argument);
					var target = FindTargetActorByType(team.Owner, members[0].CenterPosition, targetType, hostileOnly: true, furthest: (action % 2) == 1 && action >= 10010);
					if (target != null)
					{
						foreach (var m in members)
							OrderActorAttackOrMove(m, target, forceAttack: true);
					}
					else
					{
						AdvanceScriptStep(team);
					}
				}
				else if ((currentTick - team.StepStartedTick >= 45 && members.All(m => m.IsIdle)) || currentTick - team.StepStartedTick >= 600)
				{
					AdvanceScriptStep(team);
				}

				return true;
			}

			// Phobos 10050..10099: Move to specific TechnoType (10050=Building, 10051=Vehicle, 10052=Infantry, 10053=Aircraft, 10054+=Any)
			if (action >= 10050 && action <= 10099)
			{
				if (!team.StepIssued)
				{
					team.StepIssued = true;
					team.StepStartedTick = currentTick;
					var targetType = ResolvePhobosTechnoTypeByAction(action - 10050, step.Argument);
					var target = FindTargetActorByType(team.Owner, members[0].CenterPosition, targetType, hostileOnly: false, furthest: false);
					if (target != null)
					{
						foreach (var m in members)
							OrderActorMoveTo(m, target.Location, 2);
					}
					else
					{
						AdvanceScriptStep(team);
					}
				}
				else if ((currentTick - team.StepStartedTick >= 45 && members.All(m => m.IsIdle)) || currentTick - team.StepStartedTick >= 600)
				{
					AdvanceScriptStep(team);
				}

				return true;
			}

			// Phobos 12000..12010: Team stance / behavior modification
			if (action >= 12000 && action <= 12010)
			{
				var stance = action switch
				{
					12000 => UnitStance.HoldFire,
					12001 => UnitStance.ReturnFire,
					12002 => UnitStance.Defend,
					_ => UnitStance.AttackAnything
				};
				foreach (var m in members)
					m.TraitOrDefault<AutoTarget>()?.SetStance(m, stance);
				AdvanceScriptStep(team);
				return true;
			}

			// Phobos 14000..14005: Modify AI Trigger Weight
			if (action >= 14000 && action <= 14005)
			{
				var delta = action == 14001 ? -Math.Max(1, step.Argument) : Math.Max(1, step.Argument);
				foreach (var ait in data.AITriggers)
				{
					if (ait.Team1Id.Equals(team.TeamType.Id, StringComparison.OrdinalIgnoreCase))
						ait.Weight = Math.Clamp(ait.Weight + delta, ait.MinWeight, Math.Max(ait.MinWeight, ait.MaxWeight));
				}

				AdvanceScriptStep(team);
				return true;
			}

			// Phobos 16000..16005: Convert.Script / Deploy / Transform
			if (action >= 16000 && action <= 16005)
			{
				foreach (var m in members.ToArray())
				{
					if (m.TraitOrDefault<AresConvertsTo>() is { } conv && conv.TriggerScriptConvert())
						continue;
					if (m.TraitOrDefault<GrantConditionOnDeploy>() is { } dep)
					{
						if (dep.DeployState == DeployState.Undeployed)
							dep.Deploy();
						else if (dep.DeployState == DeployState.Deployed)
							dep.Undeploy();
					}
					else if (m.TraitOrDefault<Transforms>() is { } trf)
					{
						trf.DeployTransform(false);
					}
				}

				AdvanceScriptStep(team);
				return true;
			}

			// Phobos 18000..18015: Local & Global Variable ScriptActions
			if (action >= 18000 && action <= 18015)
			{
				switch (action)
				{
					case 18000: // Set Local = 1
						SetLocalIntVariable(step.Argument, 1);
						break;
					case 18001: // Clear Local = 0
						SetLocalIntVariable(step.Argument, 0);
						break;
					case 18002: // Set Global = 1
						SetGlobalIntVariable(step.Argument, 1);
						break;
					case 18003: // Clear Global = 0
						SetGlobalIntVariable(step.Argument, 0);
						break;
					case 18004: // Increment Local
						SetLocalIntVariable(step.Argument, GetLocalIntVariable(step.Argument) + 1);
						break;
					case 18005: // Increment Global
						SetGlobalIntVariable(step.Argument, GetGlobalIntVariable(step.Argument) + 1);
						break;
					case 18006: // Decrement Local
						SetLocalIntVariable(step.Argument, GetLocalIntVariable(step.Argument) - 1);
						break;
					case 18007: // Decrement Global
						SetGlobalIntVariable(step.Argument, GetGlobalIntVariable(step.Argument) - 1);
						break;
					default:
						SetLocalIntVariable(step.Argument, GetLocalIntVariable(step.Argument) + 1);
						break;
				}

				AdvanceScriptStep(team);
				return true;
			}

			return false;
		}

		string ResolvePhobosTechnoTypeByAction(int subIndex, int typeIndex)
		{
			var idx = typeIndex & 0xFFFF;
			return subIndex switch
			{
				0 => data.BuildingTypeByIndex.TryGetValue(idx, out var b) ? b : null,
				1 => data.VehicleTypeByIndex.TryGetValue(idx, out var v) ? v : null,
				2 => data.InfantryTypeByIndex.TryGetValue(idx, out var inf) ? inf : null,
				3 => data.AircraftTypeByIndex.TryGetValue(idx, out var air) ? air : null,
				_ => data.BuildingTypeByIndex.TryGetValue(idx, out var b2) ? b2
					: (data.VehicleTypeByIndex.TryGetValue(idx, out var v2) ? v2
					: (data.InfantryTypeByIndex.TryGetValue(idx, out var i2) ? i2
					: (data.AircraftTypeByIndex.TryGetValue(idx, out var a2) ? a2 : null)))
			};
		}

		Actor FindTargetActorByType(Player owner, WPos fromPos, string actorType, bool hostileOnly, bool furthest)
		{
			var query = world.Actors.Where(a => !a.IsDead && a.IsInWorld && a.Info.HasTraitInfo<IHealthInfo>()
				&& (string.IsNullOrEmpty(actorType) || a.Info.Name.Equals(actorType, StringComparison.OrdinalIgnoreCase)));

			if (hostileOnly)
				query = query.Where(a => owner.RelationshipWith(a.Owner) == PlayerRelationship.Enemy);

			return furthest
				? query.OrderByDescending(a => (a.CenterPosition - fromPos).HorizontalLengthSquared).FirstOrDefault()
				: query.OrderBy(a => (a.CenterPosition - fromPos).HorizontalLengthSquared).FirstOrDefault();
		}
	}
}
