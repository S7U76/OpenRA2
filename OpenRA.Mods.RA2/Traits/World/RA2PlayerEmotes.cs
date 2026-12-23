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

using System.Linq;
using OpenRA.Mods.Common.Traits.Render;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[TraitLocation(SystemActors.Player)]
	public sealed class RA2PlayerEmotesInfo : TraitInfo<RA2PlayerEmotes> { }

	public sealed class RA2PlayerEmotes : IResolveOrder, ISync
	{
		[Sync]
		int nextCheer;

		[Sync]
		int nextTaunt;

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			var world = self.World;
			var player = self.Owner;
			if (player.NonCombatant || player.WinState != WinState.Undefined)
				return;

			if (order.OrderString == "RA2Cheer" && world.WorldTick >= nextCheer)
			{
				// rules.ini [General] MaximumCheerRate.
				nextCheer = world.WorldTick + 300;
				foreach (var item in world.ActorsWithTrait<WithInfantryBody>())
					if (item.Actor.Owner == player && item.Actor.IsInWorld && !item.Actor.IsDead)
						item.Trait.PlayCheerAnimation(item.Actor);

				Game.Sound.PlayNotification(world.Map.Rules, player, "Sounds", "Cheer", null);
			}
			else if (order.OrderString == "RA2Taunt" && order.ExtraData is >= 1 and <= 8
				&& world.WorldTick >= nextTaunt
				&& (world.Map.Visibility.HasFlag(MapVisibility.Lobby) || world.LobbyInfo.NonBotClients.Count() > 1))
			{
				// classic RA2 rejects another taunt until more than 5000 ms elapse.
				nextTaunt = world.WorldTick + 5000 / world.Timestep + 1;
				if (world.LocalPlayer is not { Spectating: false, NonCombatant: false })
					return;

				var country = player.Faction.InternalName switch
				{
					"america" => "am",
					"korea" => "ko",
					"france" => "fr",
					"germany" => "ge",
					"england" => "br",
					"libya" => "li",
					"iraq" => "ir",
					"cuba" => "cu",
					"russia" => "ru",
					_ => null
				};

				if (country != null)
					Game.Sound.Play(SoundType.UI, $"ra2taunts|tau{country}{order.ExtraData:D2}.wav");
			}
		}
	}
}
