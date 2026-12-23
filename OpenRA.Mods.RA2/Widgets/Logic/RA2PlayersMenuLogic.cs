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
using System.Linq;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Primitives;
using OpenRA.Traits;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets.Logic
{
	public class RA2PlayersMenuLogic : ChromeLogic
	{
		[ObjectCreator.UseCtor]
		public RA2PlayersMenuLogic(Widget widget, World world, Action onExit)
		{
			var list = widget.Get<ScrollPanelWidget>("PLAYER_LIST");
			var template = list.Get("PLAYER_TEMPLATE");
			list.RemoveChild(template);
			foreach (var player in world.Players.Where(p => p.Playable && !p.NonCombatant))
			{
				var row = template.Clone();
				row.IsVisible = () => true;
				row.Bounds.Y = list.Children.Count * 32;
				row.Get<LabelWidget>("NAME").GetText = () => player.PlayerName;
				row.Get<LabelWidget>("NAME").GetColor = () => player == world.LocalPlayer ? Color.LimeGreen : Color.Yellow;
				row.Get<ImageWidget>("FLAG").GetImageName = () => player == world.LocalPlayer ||
					world.LocalPlayer?.RelationshipWith(player) == PlayerRelationship.Ally ? player.Faction.InternalName : player.DisplayFaction.InternalName;
				var ally = row.Get<CheckboxWidget>("ALLY");
				ally.IsVisible = () => player != world.LocalPlayer;
				ally.IsChecked = () => world.LocalPlayer != null && world.LocalPlayer.RelationshipWith(player) == PlayerRelationship.Ally;
				// Teams are fixed by the lobby; this screen must not change game rules.
				ally.IsDisabled = () => true;
				var statistics = player.PlayerActor.TraitOrDefault<PlayerStatistics>();
				row.Get<LabelWidget>("KILLS").GetText = () => ((statistics?.UnitsKilled ?? 0) + (statistics?.BuildingsKilled ?? 0)).ToString();
				row.Get<LabelWidget>("KILLS").GetColor = () => player == world.LocalPlayer ? Color.LimeGreen : Color.Yellow;
				list.AddChild(row);
			}

			widget.Get<ButtonWidget>("BACK_BUTTON").OnClick = onExit;
			widget.Get<ButtonWidget>("GAME_INFO").OnClick = () => Ui.OpenWindow("RA2_INFO_MENU", new WidgetArgs
			{
				{ "world", world }, { "onExit", (Action)(() => { }) }
			});
			RA2IngameMenuStyle.Apply(widget, world);
			list.Background = "";
			list.ScrollBar = ScrollBar.Hidden;
		}
	}

	public class RA2TopButtonLogic : ChromeLogic
	{
		[ObjectCreator.UseCtor]
		public RA2TopButtonLogic(Widget widget, World world)
		{
			var button = (ButtonWidget)widget;
			var sprite = ChromeProvider.GetPanelImages(button.Background)[4];
			widget.Bounds.Width = (int)sprite.Size.X;
			widget.Bounds.Height = (int)sprite.Size.Y;
			var isSoviet = widget.Bounds.Height == 22;
			var isOptions = button.Background.Contains("options");
			widget.Bounds.X = (isOptions ? 83 : 11) + (isSoviet ? 3 : 0);
			widget.Bounds.Y = isSoviet ? 21 : 20;
			sprite.Sheet.GetTexture().ScaleFilter = TextureScaleFilter.Nearest;
		}
	}
}
