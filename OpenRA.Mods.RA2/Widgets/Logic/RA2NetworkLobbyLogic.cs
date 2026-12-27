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
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Mods.Common.Widgets.Logic;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Mods.RA2.Widgets;
using OpenRA.Network;
using OpenRA.Primitives;
using OpenRA.Traits;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets.Logic
{
	public class RA2NetworkLobbyLogic : ChromeLogic
	{
		readonly Widget root;
		readonly ModData modData;
		readonly IColorPickerManagerInfo colorManager;
		readonly Dictionary<string, FactionInfo> factions;
		readonly OrderManager orders;
		readonly ScrollPanelWidget players;
		readonly MapPreviewWidget preview;
		readonly bool enabled;
		static readonly Color WarningOrange = Color.FromArgb(255, 112, 64);
		int chatLines;
		RA2BattleMode battleMode;
		string mapUid;
		bool mapHasCustomRules;
		Dictionary<string, LobbyOption> options = new();
		Widget lastPopup;

		[ObjectCreator.UseCtor]
		public RA2NetworkLobbyLogic(Widget widget, ModData modData, OrderManager orderManager, bool skirmishMode)
		{
			if (skirmishMode)
				return;
			enabled = true;
			this.modData = modData;
			colorManager = modData.DefaultRules.Actors[SystemActors.World].TraitInfo<IColorPickerManagerInfo>();
			factions = modData.DefaultRules.Actors[SystemActors.World].TraitInfos<FactionInfo>().ToDictionary(f => f.InternalName);
			root = widget;
			orders = orderManager;
			var heading = RA2NetworkMenu.Frame(root, modData, "Host Screen", false);
			ChromeProvider.GetImage("ra2-skirmish", "marker").Sheet.GetTexture().ScaleFilter = TextureScaleFilter.Nearest;
			heading.GetText = () => Game.IsHost ? "Host Screen" : "Join Screen";
			RA2NetworkMenu.Place(root, "SERVER_NAME", 58, 8, 550, 22);
			var mapCardCover = new ColorBlockWidget(modData) { Color = Color.Black, Bounds = new Rectangle(644, 160, 144, 74) };
			root.AddChild(mapCardCover);
			var mapPreviewRoot = root.Get("MAP_PREVIEW_ROOT");
			var mapPreviewIndex = root.Children.IndexOf(mapPreviewRoot);
			if (mapPreviewIndex >= 0)
			{
				root.Children.Remove(mapCardCover);
				root.Children.Insert(mapPreviewIndex, mapCardCover);
			}
			RA2NetworkMenu.Place(root, "MAP_PREVIEW_ROOT", 644, 36, 144, 120);
			preview = root.Get("MAP_AVAILABLE").Get<MapPreviewWidget>("MAP_PREVIEW");
			preview.Bounds = new Rectangle(1, 1, 142, 118);
			preview.NumericSpawnLabels = true;
			foreach (var state in root.Get("MAP_PREVIEW_ROOT").Get("MAP_PREVIEW").Children)
			{
				state.Bounds = new Rectangle(0, 0, 144, 205);
				RA2NetworkMenu.Place(state, "MAP_BG", 0, 0, 144, 120);
				RA2NetworkMenu.Place(state, "MAP_PREVIEW", 1, 1, 142, 118);
				if (state.Id == "MAP_DOWNLOADABLE")
				{
					RA2NetworkMenu.Place(state, "MAP_TITLE", 0, 124, 144, 20);
					if (state.GetOrNull("MAP_TYPE") is { } dlType)
						dlType.Visible = false;
					RA2NetworkMenu.Place(state, "MAP_INSTALL", 0, 148, 144, 24);
				}
				else if (state.Id == "MAP_PROGRESS")
				{
					RA2NetworkMenu.Place(state, "MAP_TITLE", 0, 122, 144, 20);
					RA2NetworkMenu.Place(state, "MAP_STATUS_SEARCHING", 0, 142, 144, 18);
					RA2NetworkMenu.Place(state, "MAP_STATUS_ERROR", 0, 142, 144, 18);
					RA2NetworkMenu.Place(state, "MAP_STATUS_DOWNLOADING", 0, 142, 144, 18);
					if (state.GetOrNull("MAP_STATUS_UNAVAILABLE") is { } unavail)
					{
						unavail.Bounds = new Rectangle(0, 142, 144, 32);
						RA2NetworkMenu.Place(unavail, "a", 0, 0, 144, 16);
						RA2NetworkMenu.Place(unavail, "b", 0, 16, 144, 16);
					}

					RA2NetworkMenu.Place(state, "MAP_PROGRESSBAR", 0, 162, 144, 14);
					RA2NetworkMenu.Place(state, "MAP_CANCEL", 0, 179, 144, 22);
					RA2NetworkMenu.Place(state, "MAP_RETRY", 0, 179, 144, 22);
				}
				else
				{
					RA2NetworkMenu.Place(state, "MAP_TYPE", 0, 128, 144, 22);
					RA2NetworkMenu.Place(state, "MAP_TITLE", 0, 150, 144, 24);
					if (state.GetOrNull<LabelWidget>("MAP_TYPE") is { } mapType)
						mapType.GetText = () => RA2CustomizeBattleLogic.ModeDisplayName(battleMode);
				}

				RA2NetworkMenu.Place(state, "MAP_AUTHOR", -632, 540, 610, 18);
			}
			RA2NetworkMenu.Place(root, "START_GAME_BUTTON", 632, 241, 168, 42);
			root.AddChild(new LabelWidget
			{
				Id = "MAP_CUSTOM_RULES",
				Bounds = new Rectangle(644, 211, 144, 22),
				Font = "YRMenu",
				Align = TextAlign.Center,
				Contrast = false,
				Shadow = false,
				Text = "Custom Rules",
				GetColor = () => WarningOrange,
				IsVisible = () =>
				{
					var currentMap = preview.Preview();
					if (currentMap.Status == MapStatus.Downloading || currentMap.Status == MapStatus.DownloadError || currentMap.Status == MapStatus.Unavailable)
						return false;

					return currentMap.Status == MapStatus.Available
						? mapHasCustomRules
						: (orders.LobbyInfo.GlobalSettings.MapStatus & Session.MapStatus.UnsafeCustomRules) != 0;
				}
			});
			RA2NetworkMenu.Place(root, "CHANGEMAP_BUTTON", 632, 283, 168, 42);
			RA2NetworkMenu.Place(root, "DISCONNECT_BUTTON", 632, 535, 168, 42);
			var back = root.Get<ButtonWidget>("DISCONNECT_BUTTON");
			back.GetText = () => "Back";
			root.Get<ButtonWidget>("CHANGEMAP_BUTTON").Text = "Customize Battle";
			var choose = root.Get<ButtonWidget>("CHANGEMAP_BUTTON");
			LobbyLogic Lobby() => root.LogicObjects.OfType<LobbyLogic>().Single();
			choose.OnClick = () =>
			{
				var lobby = Lobby();
				modData.MapCache.UpdateMaps();
				Ui.OpenWindow("RA2_CUSTOMIZE_BATTLE", new WidgetArgs
				{
					{ "initialMap", modData.MapCache.PickLastModifiedMap(MapVisibility.Lobby) ?? preview.Preview().Uid },
					{ "battleMode", battleMode },
					{ "onSelect", Game.IsHost ? (Action<string, RA2BattleMode>)((uid, mode) =>
						{
							if (!Game.IsHost || choose.IsDisabled())
								return;

							lobby.SelectMap(uid);
							battleMode = mode;
							orders.IssueOrder(Order.Command($"option {RA2GameModeRulesInfo.LobbyOptionId} {RA2CustomizeBattleLogic.ModeToOptionId(mode)}"));
							if (mode == RA2BattleMode.HumansVsBots)
								orders.IssueOrder(Order.Command("assignteams 1"));
							else if (mode == RA2BattleMode.FreeForAll)
								orders.IssueOrder(Order.Command("assignteams 0"));
							else if (mode == RA2BattleMode.TeamGame)
								orders.IssueOrder(Order.Command("assignteams 2"));
						}) : null },
					{ "onCancel", (Action)lobby.CancelMapSelection },
					{ "network", true },
				});
			};

			var tabs = root.Get("MULTIPLAYER_TABS");
			var playersTab = tabs.Get<ButtonWidget>("PLAYERS_TAB");
			var optionsTab = tabs.Get<ButtonWidget>("OPTIONS_TAB");
			var leaveLobby = back.OnClick;
			back.OnClick = () =>
			{
				if (optionsTab.IsHighlighted())
					playersTab.OnClick();
				else
					leaveLobby();
			};
			var showOptions = optionsTab.OnClick;
			optionsTab.OnClick = () =>
			{
				if (optionsTab.IsHighlighted())
					playersTab.OnClick();
				else
					showOptions();
			};
			foreach (var id in new[] { "PLAYERS_TAB", "MUSIC_TAB", "SERVERS_TAB" })
				tabs.RemoveChild(tabs.Get(id));
			tabs.Bounds = new Rectangle(632, 493, 168, 42);
			RA2NetworkMenu.Place(tabs, "OPTIONS_TAB", 0, 0, 168, 42);
			root.AddChild(new ButtonWidget(modData)
			{
				Id = "ADD_BOTS_BUTTON",
				Text = TranslationProvider.GetString("options-slot-admin.add-bots"),
				Bounds = new Rectangle(632, 451, 168, 42),
				IsVisible = () => Game.IsHost,
				IsDisabled = () => !Lobby().CanAddBots,
				OnClick = () => Lobby().AddBots(),
			});
			var top = root.Get("TOP_PANELS_ROOT");
			top.Bounds = new Rectangle(43, 58, 574, 330);
			// Fit the existing lobby panels into the retail frame.
			foreach (var panel in top.Children)
				Fit(panel, 574f / 675);
			var playerBin = root.Get("LOBBY_PLAYER_BIN");
			playerBin.Bounds = new Rectangle(0, 0, 574, 218);
			players = playerBin.Get<ScrollPanelWidget>("LOBBY_PLAYERS");
			players.Bounds = new Rectangle(0, 0, 574, 218);
			players.ItemSpacing = 1;
			players.TopBottomSpacing = 0;
			players.BorderWidth = 0;
			players.ScrollbarWidth = 12;
			players.Background = "";
			var labels = playerBin.Get("LABEL_CONTAINER");
			labels.Bounds = new Rectangle(0, labels.Bounds.Y, labels.Bounds.Width, labels.Bounds.Height);
			labels.Get("LABEL_LOBBY_HANDICAP").IsVisible = () => false;
			foreach (var col in new[] { ("NAME", 15, 136, "Players"), ("FACTION", 209, 122, "Side"),
				("COLOR", 341, 54, "Color"), ("SPAWN", 405, 62, "Start"), ("TEAM", 477, 60, "Team"),
				("STATUS", 536, 34, "Ready") })
			{
				RA2NetworkMenu.Place(labels, "LABEL_LOBBY_" + col.Item1, col.Item2, 0, col.Item3, 24);
				var header = labels.Get<LabelWidget>("LABEL_LOBBY_" + col.Item1);
				header.Text = col.Item4;
				header.Align = TextAlign.Center;
			}
			var chat = root.Get("LOBBYCHAT");
			// RA2 1.006 host/join dialogs: output at (100,408), input directly below at y=474.
			chat.Bounds = new Rectangle(58, 408, 474, 90);
			RA2NetworkMenu.Place(chat, "CHAT_DISPLAY", 42, 0, 432, 66);
			RA2NetworkMenu.Place(chat, "CHAT_MODE", 0, 66, 40, 24);
			RA2NetworkMenu.Place(chat, "CHAT_TEXTFIELD", 42, 66, 432, 24);
			var chatFrame = new BackgroundWidget { Background = "ra2-network-input", Bounds = new Rectangle(42, 0, 432, 66) };
			FieldLoader.LoadField(chatFrame, "ClickThrough", "true");
			chat.AddChild(chatFrame);
			chat.Children.Remove(chatFrame);
			chat.Children.Insert(0, chatFrame);
			var messages = chat.Get<RA2BattleScrollPanelWidget>("CHAT_DISPLAY");
			messages.MatchLobbyMarkers = true;
			messages.Background = "";
			messages.ScrollbarWidth = 20;
			messages.TopBottomSpacing = 2;
			messages.ItemSpacing = 0;
			AddBasicOptions(modData, playerBin);
			RA2NetworkMenu.Style(root);
			var lobbyHelp = new LabelWidget
			{
				Bounds = new Rectangle(9, 575, 613, 22),
				Font = "YRMenu",
				TextColor = RA2NetworkMenu.TextColor,
				Contrast = false,
				Shadow = false,
				IgnoreMouseOver = true,
				GetText = GetLobbyHelpText
			};
			root.AddChild(lobbyHelp);
			foreach (var state in root.Get("MAP_PREVIEW_ROOT").Get("MAP_PREVIEW").Children)
			{
				if (state.GetOrNull("MAP_AUTHOR") is { } mapAuthor)
				{
					var authorVisible = mapAuthor.IsVisible;
					mapAuthor.IsVisible = () => authorVisible() && string.IsNullOrEmpty(GetLobbyHelpText());
				}
			}
			RA2NetworkMenu.Animate(root, true, "START_GAME_BUTTON", "CHANGEMAP_BUTTON", "ADD_BOTS_BUTTON", "DISCONNECT_BUTTON");
			Refresh();
			Game.LobbyInfoChanged += Refresh;
		}

		static string GetLobbyHelpText()
		{
			for (var w = Ui.MouseOverWidget; w != null; w = w.Parent)
			{
				var text = w.Id switch
				{
					"START_GAME_BUTTON" => "Starts the game. Everyone must check in first.",
					"CHANGEMAP_BUTTON" => "Select a battlefield.",
					"ADD_BOTS_BUTTON" => "Add computer-controlled opponents to empty slots.",
					"OPTIONS_TAB" => "Switch between player roster and advanced game options.",
					"DISCONNECT_BUTTON" => "Return to the Network Lobby Menu.",
					"MAP_PREVIEW" => "Satellite view of the battlefield you have selected.",
					"MAP_TITLE" => "The name of the battlefield you have chosen.",
					"MAP_CUSTOM_RULES" => "This map contains custom rules. Game experience may change.",
					"CHAT_DISPLAY" => "Messages from other players are listed here.",
					"CHAT_TEXTFIELD" => "Type your message here and hit return.",
					"CHAT_MODE" => "Switch between All chat and Team chat.",
					"NAME" or "SLOT_OPTIONS" or "PLAYER_ACTION" => "'Open' allows a player to join. 'Closed' locks players out.",
					"FACTION" => "Player's nationality.",
					"FACTIONFLAG" => "Player's national flag.",
					"COLOR" => "Player's color.",
					"SPAWN" or "SPAWN_DROPDOWN" => "Choose a starting location on the battlefield.",
					"TEAM" or "TEAM_DROPDOWN" => "Assign players to allied teams.",
					"STATUS_CHECKBOX" or "STATUS_IMAGE" => "The game can only begin when all players are checked-in.",
					"NET_shortgame" => "Players win when all enemy buildings are destroyed.",
					"NET_factundeploy" => "Players have the ability to move their ConYard.",
					"NET_crates" => "Random Power-Up Crates will appear.",
					"NET_superweapons" => "Check to allow super weapons to be built.",
					"NET_allybuild" => "Check to allow players to build near their allies' buildings.",
					"NET_gamespeed" => "Controls unit speed and build times.",
					"NET_startingcash" => "Controls the cash available at the start of the game.",
					"NET_startingunits" => "Controls the number of starting units.",
					_ => null
				};
				if (text != null)
					return text;
			}

			return "";
		}

		void AddBasicOptions(ModData modData, Widget playerBin)
		{
			var container = new ContainerWidget { IsVisible = playerBin.IsVisible };
			root.AddChild(container);
			container.Bounds = new Rectangle(0, 0, 632, 400);
			bool Locked(string id) => !Game.IsHost || orders.LocalClient == null || orders.LocalClient.IsReady ||
				!orders.LobbyInfo.GlobalSettings.LobbyOptions.TryGetValue(id, out var state) || state.IsLocked;
			string Value(string id) => orders.LobbyInfo.GlobalSettings.LobbyOptions.TryGetValue(id, out var state) ? state.Value : null;
			foreach (var option in new[] { ("shortgame", "Short Game", 71, 285), ("factundeploy", "MCV Repacks", 71, 313),
				("crates", "Crates Appear", 71, 341), ("superweapons", "Superweapons", 71, 371),
				("allybuild", "Build Off Ally ConYards", 302, 371) })
			{
				var checkbox = new CheckboxWidget(modData) { Id = "NET_" + option.Item1, Text = option.Item2, Background = "", Checkmark = "yr" };
				container.AddChild(checkbox);
				checkbox.Bounds = new Rectangle(option.Item3, option.Item4, option.Item3 == 71 ? 170 : 260, 18);
				checkbox.IsDisabled = () => Locked(option.Item1);
				checkbox.IsChecked = () => string.Equals(Value(option.Item1), "true", StringComparison.OrdinalIgnoreCase);
				checkbox.OnClick = () => orders.IssueOrder(Order.Command($"option {option.Item1} {!checkbox.IsChecked()}"));
			}
			foreach (var option in new[] { ("gamespeed", "Game Speed", 285), ("startingcash", "Credits", 313), ("startingunits", "Unit Count", 341) })
			{
				var title = new LabelWidget { Text = option.Item2 };
				container.AddChild(title);
				title.Bounds = new Rectangle(302, option.Item3, 100, 24);
				string[] Keys()
				{
					return options.TryGetValue(option.Item1, out var value) ? value.Values.Keys.ToArray() : Array.Empty<string>();
				}
				var frame = new BackgroundWidget { Background = "ra2-skirmish-yr-track" };
				container.AddChild(frame);
				frame.Bounds = new Rectangle(402, option.Item3, 82, 26);
				var slider = new YRSliderWidget
				{
					Id = "NET_" + option.Item1,
					Track = "", Thumb = "ra2-skirmish-slider-thumb", ThumbWidth = 12,
					MinimumValue = 0, MaximumValue = 1
				};
				container.AddChild(slider);
				slider.Bounds = new Rectangle(403, option.Item3 + 1, 80, 24);
				frame.Id = slider.Id;
				slider.IsDisabled = () => Locked(option.Item1) || Keys().Length < 2;
				slider.GetValue = () => { var keys = Keys(); slider.MaximumValue = Math.Max(1, keys.Length - 1); return Math.Max(0, Array.IndexOf(keys, Value(option.Item1))); };
				slider.OnChange += value =>
				{
					var keys = Keys();
					if (Locked(option.Item1) || keys.Length == 0)
						return;
					var selected = keys[((int)Math.Round(value)).Clamp(0, keys.Length - 1)];
					if (selected != Value(option.Item1))
						orders.IssueOrder(Order.Command($"option {option.Item1} {selected}"));
				};
				var valueBounds = new Rectangle(483, option.Item3, 52, 26);
				var valueBackground = new BackgroundWidget { Background = "ra2-skirmish-yr-value", Bounds = valueBounds };
				container.AddChild(valueBackground);
				var valueLabel = new LabelWidget { Align = TextAlign.Center };
				if (option.Item1 == "startingcash")
					valueLabel.Font = "RA2Skirmish";
				container.AddChild(valueLabel);
				valueLabel.Bounds = valueBounds;
				valueLabel.GetText = () =>
				{
					if (option.Item1 == "gamespeed")
						return (Array.IndexOf(Keys(), Value(option.Item1)) + 1).ToString();
					if (option.Item1 == "startingunits" && preview.Preview().Status == MapStatus.Available)
					{
						if (int.TryParse(Value(option.Item1), out _))
							return Value(option.Item1);

						var preset = preview.Preview().WorldActorInfo.TraitInfos<StartingUnitsInfo>().FirstOrDefault(u => u.Class == Value(option.Item1));
						return preset == null ? "-" : (preset.SupportActors.Length + (preset.BaseActor == null ? 0 : 1)).ToString();
					}
					return Value(option.Item1) ?? "-";
				};
			}
		}

		static void Fit(Widget widget, float scale)
		{
			var r = widget.Bounds;
			widget.Bounds = new Rectangle((int)(r.X * scale), r.Y, (int)(r.Width * scale), r.Height);
			foreach (var child in widget.Children)
				Fit(child, scale);
		}

		internal static void LayoutRow(Widget row)
		{
			row.Bounds = new Rectangle(0, row.Bounds.Y, 560, 25);
			foreach (var id in new[] { "NAME", "SLOT_OPTIONS", "PLAYER_ACTION" })
				RA2NetworkMenu.Place(row, id, 15, 0, 136, 24);
			var name = row.GetOrNull("NAME");
			if (name is LabelWidget)
				name.Bounds = new Rectangle(39, 0, 112, 24);
			RA2NetworkMenu.Place(row, "FACTION", 209, 0, 122, 24);
			RA2NetworkMenu.Place(row, "FACTIONFLAG", -52, 1, 47, 23);
			RA2NetworkMenu.Place(row, "FACTIONNAME", 3, 0, 94, 24);
			RA2NetworkMenu.Place(row, "COLOR", 341, 0, 54, 24);
			var color = row.GetOrNull("COLOR");
			RA2NetworkMenu.Place(color ?? row, "COLORBLOCK", color == null ? 343 : 2, 2, 32, 20);
			foreach (var id in new[] { "SPAWN", "SPAWN_DROPDOWN" })
				RA2NetworkMenu.Place(row, id, 405, 0, 62, 24);
			foreach (var id in new[] { "TEAM", "TEAM_DROPDOWN" })
				RA2NetworkMenu.Place(row, id, 477, 0, 60, 24);
			foreach (var id in new[] { "HANDICAP", "HANDICAP_DROPDOWN" })
				if (row.GetOrNull(id) is Widget handicap)
					handicap.IsVisible = () => false;
			RA2NetworkMenu.Place(row, "STATUS_CHECKBOX", 544, 2, 18, 20);
			RA2NetworkMenu.Place(row, "STATUS_IMAGE", 544, 2, 18, 20);
			foreach (var id in new[] { "JOIN", "SPECTATE" })
				RA2NetworkMenu.Place(row, id, 209, 0, 328, 24);
			RA2NetworkMenu.Place(row, "SPECTATOR", 209, 0, 328, 24);
			RA2NetworkMenu.Style(row);
		}

		void Refresh()
		{
			if (orders.LobbyInfo.GlobalSettings.LobbyOptions.TryGetValue(RA2GameModeRulesInfo.LobbyOptionId, out var modeState)
				&& !string.IsNullOrEmpty(modeState.Value))
			{
				var synced = RA2CustomizeBattleLogic.OptionIdToMode(modeState.Value);
				if (!(synced == RA2BattleMode.Battle && battleMode == RA2BattleMode.HumansVsBots))
					battleMode = synced;
			}

			var currentMap = preview.Preview();
			if (currentMap.Status == MapStatus.Available && mapUid != currentMap.Uid)
			{
				mapUid = currentMap.Uid;
				mapHasCustomRules = RA2CustomizeBattleLogic.HasCustomRules(currentMap);
				options = currentMap.PlayerActorInfo.TraitInfos<ILobbyOptions>().Concat(currentMap.WorldActorInfo.TraitInfos<ILobbyOptions>())
					.SelectMany(t => t.LobbyOptions(currentMap)).ToDictionary(o => o.Id);
			}
			foreach (var row in players.Children)
				LayoutRow(row);
			players.Layout.AdjustChildren();
			players.ScrollBar = players.ContentHeight > players.Bounds.Height ? ScrollBar.Right : ScrollBar.Hidden;
			var slots = orders.LobbyInfo.Slots.Values.ToArray();
			for (var i = 0; i < Math.Min(slots.Length, players.Children.Count); i++)
			{
				var row = players.Children[i];
				var slot = slots[i];
				var client = orders.LobbyInfo.ClientInSlot(slot.PlayerReference);

				if (row.GetOrNull<DropDownButtonWidget>("SLOT_OPTIONS") is { } slotButton)
					slotButton.OnMouseDown = _ => ShowSlotOptions(slotButton, slot);

				if (client == null)
					continue;

				if (row.GetOrNull<DropDownButtonWidget>("PLAYER_ACTION") is { } playerAction)
					playerAction.OnMouseDown = _ => ShowPlayerActions(playerAction, client);

				if (row.GetOrNull<ImageWidget>("FACTIONFLAG") is { } flag)
				{
					flag.ImageCollection = "ra2-skirmish-flags";
					flag.GetImageCollection = () => "ra2-skirmish-flags";
					flag.GetImageName = () =>
					{
						var fId = client.Faction ?? "Random";
						var side = factions.TryGetValue(fId, out var fi) ? fi.Side : null;
						return RA2IngameFrameWidget.ResolveFlagImageName(fId, side);
					};
				}

				if (row.GetOrNull<LabelWidget>("FACTIONNAME") is { } factionLabel)
					factionLabel.GetText = () => factions.TryGetValue(client.Faction, out var f) ? FactionName(f) : "Random (???)";

				if (row.GetOrNull<DropDownButtonWidget>("FACTION") is { } factionButton)
					factionButton.OnMouseDown = _ => ShowFactions(factionButton, client);

				if (row.GetOrNull("COLOR") is DropDownButtonWidget colorButton)
					colorButton.OnMouseDown = _ => ShowColors(colorButton, client);
				string TeamText(int team) => team == 0 ? "---" : ((char)('A' + team - 1)).ToString();
				if (row.GetOrNull<LabelWidget>("TEAM") is LabelWidget teamLabel)
					teamLabel.GetText = () => TeamText(client.Team);
				if (row.GetOrNull<DropDownButtonWidget>("TEAM_DROPDOWN") is DropDownButtonWidget teamButton)
				{
					teamButton.GetText = () => TeamText(client.Team);
					teamButton.OnMouseDown = _ => ShowSkirmishDropdown(teamButton,
						Enumerable.Range(0, preview.Preview().PlayerCount + 1)
							.Select(team => (TeamText(team), (Action)(() => orders.IssueOrder(Order.Command($"team {client.Index} {team}"))))),
						200);
				}
				foreach (var id in new[] { "SPAWN", "SPAWN_DROPDOWN" })
				{
					var control = row.GetOrNull(id);
					if (control is LabelWidget label)
						label.GetText = () => client.SpawnPoint == 0 ? "???" : client.SpawnPoint.ToString();
					else if (control is DropDownButtonWidget dropdown)
					{
						dropdown.GetText = () => client.SpawnPoint == 0 ? "???" : client.SpawnPoint.ToString();
						dropdown.OnMouseDown = _ =>
						{
							var map = preview.Preview();
							var occupied = orders.LobbyInfo.Clients.Where(c => c != client && c.SpawnPoint != 0).Select(c => c.SpawnPoint);
							var points = Enumerable.Range(0, map.SpawnPoints.Length + 1).Except(occupied).Except(orders.LobbyInfo.DisabledSpawnPoints);
							ShowSkirmishDropdown(dropdown,
								points.Select(point => (point == 0 ? "???" : point.ToString(), (Action)(() => orders.IssueOrder(Order.Command($"spawn {client.Index} {point}"))))),
								150);
						};
					}
				}
			}
		}

		static string FactionName(FactionInfo faction) => faction.InternalName switch
		{
			"Random" => "Random (???)",
			"england" => "Great Britain",
			_ => faction.Name
		};

		static void ShowSkirmishDropdown(DropDownButtonWidget button, IEnumerable<(string Text, Action Choose)> values, int maxHeight = 220)
		{
			ScrollItemWidget Setup((string Text, Action Choose) choice, ScrollItemWidget template)
			{
				var item = ScrollItemWidget.Setup(template, () => false, choice.Choose);
				item.Get<LabelWidget>("LABEL").GetText = () => choice.Text;
				return item;
			}

			button.ShowDropDown("RA2_SKIRMISH_DROPDOWN", maxHeight, values, Setup);
		}

		void ShowSlotOptions(DropDownButtonWidget button, Session.Slot slot)
		{
			var choices = new List<(string, Action)>
			{
				("Open", () => orders.IssueOrder(Order.Command("slot_open " + slot.PlayerReference))),
				("Closed", () => orders.IssueOrder(Order.Command("slot_close " + slot.PlayerReference))),
			};

			var map = preview.Preview();
			if (slot.AllowBots && map.Status == MapStatus.Available)
			{
				foreach (var bot in map.PlayerActorInfo.TraitInfos<IBotInfo>())
				{
					var b = bot;
					choices.Add((b.Name, () => orders.IssueOrder(Order.Command($"slot_bot {slot.PlayerReference} {orders.LocalClient.Index} {b.Type}"))));
				}
			}

			ShowSkirmishDropdown(button, choices, 240);
		}

		void ShowPlayerActions(DropDownButtonWidget button, Session.Client client)
		{
			var choices = new List<(string, Action)>
			{
				("Kick", () => orders.IssueOrder(Order.Command($"kick {client.Index} false"))),
			};

			if (orders.LobbyInfo.GlobalSettings.AllowSpectators)
				choices.Add(("Make Spectator", () => orders.IssueOrder(Order.Command($"make_spectator {client.Index}"))));

			choices.Add(("Transfer Host", () => orders.IssueOrder(Order.Command($"make_admin {client.Index}"))));

			ShowSkirmishDropdown(button, choices, 160);
		}

		void ShowFactions(DropDownButtonWidget button, Session.Client client)
		{
			var choices = factions.Values.Where(f => f.Selectable)
				.Select(f => (FactionName(f), (Action)(() => orders.IssueOrder(Order.Command($"faction {client.Index} {f.InternalName}")))));
			ShowSkirmishDropdown(button, choices, 163);
		}

		void ShowColors(DropDownButtonWidget button, Session.Client client)
		{
			var choices = new Color?[] { null }.Concat(colorManager.PresetColors.Select(c => (Color?)c));
			button.ShowDropDown("RA2_COLOR_DROPDOWN_TEMPLATE", 230, choices, (choice, template) =>
			{
				var item = ScrollItemWidget.Setup(template, () => choice == client.Color, () =>
				{
					var others = orders.LobbyInfo.Clients.Where(c => c != client).Select(c => c.Color);
					var terrain = modData.DefaultTerrainInfo[preview.Preview().TileSet].RestrictedPlayerColors;
					var selected = choice ?? colorManager.RandomPresetColor(Game.CosmeticRandom, terrain, others);
					orders.IssueOrder(Order.Command($"color {client.Index} {selected}"));
					if (client == orders.LocalClient)
					{
						Game.Settings.Player.Color = selected;
						Game.Settings.Save();
					}
				});
				item.Get<LabelWidget>("LABEL").GetText = () => choice.HasValue ? "" : "???";
				if (choice.HasValue)
				{
					var swatch = new ColorBlockWidget(modData) { Color = choice.Value };
					item.AddChild(swatch);
					swatch.Bounds = new Rectangle(0, 2, 52, 19);
				}
				return item;
			});
		}

		public override void Tick()
		{
			if (!enabled)
				return;
			RA2NetworkMenu.StylePopup(root, ref lastPopup);
			foreach (var row in players.Children)
				if (row.GetOrNull("NAME") is TextFieldWidget field && field.Background != "ra2-network-input")
					RA2NetworkMenu.Style(field);
			if (preview.Preview().Status == MapStatus.Available && preview.Preview().Uid != mapUid)
				Refresh();
			var chat = root.Get<ScrollPanelWidget>("CHAT_DISPLAY");
			chat.ScrollBar = chat.ContentHeight > chat.Bounds.Height ? ScrollBar.Right : ScrollBar.Hidden;
			if (chat.Children.Count != chatLines)
			{
				chatLines = chat.Children.Count;
				RA2NetworkMenu.Style(chat);
			}
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing && enabled)
				Game.LobbyInfoChanged -= Refresh;
			base.Dispose(disposing);
		}
	}
}
