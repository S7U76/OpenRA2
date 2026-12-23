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
using OpenRA.Network;
using OpenRA.Traits;

namespace OpenRA.Mods.Common.Traits
{
	[TraitLocation(SystemActors.World)]
	[Desc("Used to detect exploits. Attach this to the world actor.")]
	public class ValidateOrderInfo : TraitInfo<ValidateOrder> { }

	public class ValidateOrder : IValidateOrder
	{
		public bool OrderValidation(OrderManager orderManager, World world, int clientId, Order order)
		{
			if (order.Subject == null || order.Subject.Owner == null)
				return true;

			var subjectClientId = order.Subject.Owner.ClientIndex;
			var subjectClient = orderManager?.LobbyInfo?.ClientWithIndex(subjectClientId);

			if (subjectClient == null && orderManager?.LobbyInfo != null)
			{
				Log.Write("debug", $"Tick {world?.WorldTick ?? 0}: Order sent to {order.Subject.Owner.PlayerName}: resolved ClientIndex `{subjectClientId}` doesn't exist");
				return false;
			}

			var isBotOrder = subjectClient?.Bot != null && clientId == subjectClient.BotControllerClientIndex;

			// Drop orders from players who shouldn't be able to control this actor
			// This may be because the owner changed within the last net tick,
			// or, less likely, the client may be trying to do something malicious.
			if (orderManager?.LobbyInfo != null && subjectClientId != clientId && !isBotOrder)
				return false;

			// Validate ownership of any ExtraActors
			if (order.ExtraActors != null && orderManager?.LobbyInfo != null)
			{
				foreach (var extra in order.ExtraActors)
				{
					if (extra == null || extra.IsDead || extra.Owner == null)
						continue;

					var extraClientId = extra.Owner.ClientIndex;
					var extraClient = orderManager.LobbyInfo.ClientWithIndex(extraClientId);
					var isExtraBotOrder = extraClient?.Bot != null && clientId == extraClient.BotControllerClientIndex;
					if (extraClientId != clientId && !isExtraBotOrder)
						return false;
				}
			}

			// Fog of War and Hidden-Target Order Validation
			// Human player orders targeting enemy actors or remembered representations must obey visibility rules.
			// Replays and bot-issued orders bypass human visibility checks.
			var isReplay = world != null && world.IsReplay;
			var isBot = order.Subject.Owner.IsBot || isBotOrder;
			if (!isReplay && !isBot)
			{
				if (!ValidateTargetVisibility(world, order.Subject, order.Target, order.OrderString))
					return false;
			}

			return order.Subject.AcceptsOrder(order.OrderString);
		}

		public static bool ValidateTargetVisibility(World world, Actor subject, in Target target, string orderString)
		{
			var subjectOwner = subject?.Owner;
			if (subjectOwner == null)
				return true;

			switch (target.Type)
			{
				case TargetType.Actor:
				{
					var targetActor = target.Actor;
					if (targetActor == null || targetActor.IsDead || !targetActor.IsInWorld)
						return true;

					var targetOwner = targetActor.Owner;

					// Friendly, allied, and self-targeted orders are always permitted (healing, repair, transport entry, rally, etc.)
					if (targetOwner == null || targetOwner == subjectOwner || targetOwner.IsAlliedWith(subjectOwner))
						return true;

					return ValidateEnemyActorTarget(world, subject, subjectOwner, targetActor, orderString);
				}

				case TargetType.FrozenActor:
				{
					var frozen = target.FrozenActor;
					if (frozen == null)
						return false;

					// FrozenActor must belong to the issuing player's own vision layer
					if (frozen.Viewer != subjectOwner)
					{
						Log.Write("debug", $"[Security] Rejecting order '{orderString}': FrozenActor belongs to '{(frozen.Viewer != null ? frozen.Viewer.PlayerName : "null")}' instead of issuing player '{subjectOwner.PlayerName}'");
						return false;
					}

					// FrozenActor must be valid, actively visible, and not hidden
					if (!frozen.IsValid || !frozen.Visible || frozen.Hidden)
					{
						Log.Write("debug", $"[Security] Rejecting order '{orderString}': FrozenActor is invalid or hidden for player '{subjectOwner.PlayerName}'");
						return false;
					}

					return true;
				}

				case TargetType.Terrain:
				case TargetType.Invalid:
				default:
					return true;
			}
		}

		public static bool ValidateEnemyActorTarget(World world, Player player, Actor targetActor, string orderString)
		{
			return ValidateEnemyActorTarget(world, null, player, targetActor, orderString);
		}

		public static bool ValidateEnemyActorTarget(World world, Actor subject, Player player, Actor targetActor, string orderString)
		{
			// If currently visible to the player in line of sight and not stealthed, it is completely valid
			if (targetActor.CanBeViewedByPlayer(player))
				return true;

			// 1. Stealth / visibility modifier check: If hidden by cloak, submersion, or subterranean state,
			// direct actor targeting without detection is an exploit even at close range.
			if (targetActor.IsConcealedFromPlayer(player))
			{
				Log.Write("debug", $"[Security] Rejecting order '{orderString}': non-allied actor '{targetActor}' is concealed by visibility modifier from player '{player.PlayerName}'");
				return false;
			}

			// 2. Static structures under fog: Buildings with FrozenUnderFog must be targeted via TargetType.FrozenActor.
			// Direct TargetType.Actor orders bypass remembered actor state.
			if (targetActor.Info != null && targetActor.Info.HasTraitInfo<FrozenUnderFogInfo>())
			{
				Log.Write("debug", $"[Security] Rejecting order '{orderString}': building '{targetActor}' under fog must be targeted via FrozenActor by player '{player.PlayerName}'");
				return false;
			}

			var shroud = player.Shroud;

			// 3. Unexplored shroud check: If the target's footprint / position has never been explored,
			// targeting an enemy actor under pitch-black unexplored shroud is ALWAYS an exploit,
			// even if within close proximity (e.g. across cliffs or sight blockers).
			if (shroud != null)
			{
				var isExplored = targetActor.OccupiesSpace != null
					? (shroud.AnyExplored(targetActor.OccupiesSpace.OccupiedCells()) || shroud.AnyVisible(targetActor.OccupiesSpace.OccupiedCells()))
					: (shroud.IsExplored(targetActor.CenterPosition) || shroud.IsVisible(targetActor.CenterPosition));

				if (!isExplored)
				{
					Log.Write("debug", $"[Security] Rejecting order '{orderString}': non-allied actor '{targetActor}' is under unexplored shroud for player '{player.PlayerName}'");
					return false;
				}
			}

			// 4. Close-range combat and natural target engagement in explored territory:
			// In original Red Alert 2 gameplay, tanks and other combat units detect and engage nearby enemies within ~2-3 cells.
			// If the issuing actor is a combat unit and the enemy is within 2-3 cells (3072 WDist) in explored territory,
			// allow the order so players are not prevented from legitimate close-range combat against nearby enemies.
			var isCombatUnit = subject != null && subject.Info != null &&
				(subject.Info.HasTraitInfo<AttackBaseInfo>() || subject.Info.HasTraitInfo<AutoTargetInfo>());

			if (isCombatUnit && subject.OccupiesSpace != null && targetActor.OccupiesSpace != null)
			{
				var dx = Math.Abs(subject.Location.X - targetActor.Location.X);
				var dy = Math.Abs(subject.Location.Y - targetActor.Location.Y);
				var cellDist = Math.Max(dx, dy);
				var worldDist = (subject.CenterPosition - targetActor.CenterPosition).Length;

				if (cellDist <= 3 || worldDist <= 3072)
					return true;
			}

			// 5. Mobile units in explored fog (transit latency tolerance):
			// If a unit was visible when clicked and crossed the fog boundary during network transit latency (~10-15 ticks / ~2-3 cells),
			// allow it if the player has visible terrain within transit proximity (3 cells).
			if (shroud != null)
			{
				var targetCell = targetActor.Location;
				for (var x = -3; x <= 3; x++)
				{
					for (var y = -3; y <= 3; y++)
					{
						if (shroud.IsVisible(new CPos(targetCell.X + x, targetCell.Y + y)))
							return true;
					}
				}
			}

			// In all other cases, targeting an unviewable enemy actor is an exploit.
			Log.Write("debug", $"[Security] Rejecting order '{orderString}': mobile actor '{targetActor}' in fog is not viewable by player '{player.PlayerName}'");
			return false;
		}
	}
}
