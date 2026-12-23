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
using OpenRA.Mods.Common.Widgets.Logic;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets.Logic
{
	public class RA2NetworkBrowserLogic : ChromeLogic
	{
		[TranslationReference]
		const string LanGames = "label-multiplayer-lan-games";

		[TranslationReference]
		const string InternetGames = "label-multiplayer-internet-games";

		readonly Widget root;
		readonly RA2LobbyDiscovery discovery;
		readonly ScrollPanelWidget players;
		readonly ScrollPanelWidget chat;
		readonly Ruleset rules;
		readonly Dictionary<string, int> received = new();
		string roster;
		bool details;
		Widget firstGameRow;
		Widget lastPopup;
		Widget firstClientRow;

		[ObjectCreator.UseCtor]
		public RA2NetworkBrowserLogic(Widget widget, ModData modData, ServerListSource serverListSource)
		{
			root = widget;
			rules = modData.DefaultRules;
			var lan = serverListSource == ServerListSource.Lan;
			RA2NetworkMenu.Frame(root, modData, "Lobby", true);
			root.Get("TITLE").IsVisible = () => false;
			RA2NetworkMenu.Place(root, "CREATE_BUTTON", 632, 199, 168, 42);
			root.Get<ButtonWidget>("CREATE_BUTTON").Text = "New";
			var create = root.Get<ButtonWidget>("CREATE_BUTTON");
			var openCreate = create.OnClick;
			create.OnClick = () => { openCreate(); StyleCreation(Ui.CurrentWindow(), modData); };
			var join = root.Get<ButtonWidget>("JOIN_BUTTON");
			join.Parent.Children.Remove(join);
			root.AddChild(join);
			join.Bounds = new Rectangle(632, 241, 168, 42);
			var selectedServer = join.IsVisible;
			var cannotJoin = join.IsDisabled;
			join.IsVisible = () => true;
			join.IsDisabled = () => !selectedServer() || cannotJoin();
			RA2NetworkMenu.Place(root, "DIRECTCONNECT_BUTTON", 632, lan ? 451 : 367, 168, 42);
			var direct = root.Get<ButtonWidget>("DIRECTCONNECT_BUTTON");
			var openDirect = direct.OnClick;
			direct.OnClick = () => { openDirect(); RA2NetworkMenu.Style(Ui.CurrentWindow()); };
			if (lan)
				root.RemoveChild(root.Get("FILTERS_DROPDOWNBUTTON"));
			else
				RA2NetworkMenu.Place(root, "FILTERS_DROPDOWNBUTTON", 632, 325, 168, 42);

			RA2NetworkMenu.Place(root, "RELOAD_BUTTON", 632, lan ? 493 : 451, 168, 42);
			root.Get<ButtonWidget>("RELOAD_BUTTON").Text = "Refresh";
			root.Get("IMAGE_RELOAD").IsVisible = () => false;
			RA2NetworkMenu.Place(root, "BACK_BUTTON", 632, 535, 168, 42);
			root.Get<ButtonWidget>("BACK_BUTTON").Text = "Main Menu";
			root.Get("LABEL_CONTAINER").IsVisible = () => false;
			RA2NetworkMenu.Place(root, "NOTICE_CONTAINER", 95, 517, 445, 22);
			RA2NetworkMenu.Place(root, "PLAYER_COUNT", 95, 548, 445, 24);
			RA2NetworkMenu.Place(root, "PROGRESS_LABEL", 315, 200, 224, 50);
			var serverList = root.Get<ScrollPanelWidget>("SERVER_LIST");
			serverList.Bounds = new Rectangle(315, 134, 224, 181);
			serverList.Background = "yr-input";
			serverList.ScrollbarWidth = 12;
			foreach (var row in serverList.Children)
				LayoutGameRow(row);
			var selected = root.Get("SELECTED_SERVER");
			selected.Bounds = new Rectangle(80, 88, 475, 432);
			selected.IsVisible = () => details;
			// The extended map, address, version, status and roster remain in Details.
			RA2NetworkMenu.Place(selected, "MAP_BG", 12, 12, 174, 174);
			RA2NetworkMenu.Place(selected, "SELECTED_MAP", 12, 190, 174, 36);
			RA2NetworkMenu.Place(selected, "SELECTED_IP", 12, 228, 174, 24);
			RA2NetworkMenu.Place(selected, "SELECTED_STATUS", 12, 254, 174, 44);
			RA2NetworkMenu.Place(selected, "SELECTED_MOD_VERSION", 12, 302, 174, 44);
			RA2NetworkMenu.Place(selected, "SELECTED_PLAYERS", 12, 350, 174, 48);
			RA2NetworkMenu.Place(selected, "CLIENT_LIST_CONTAINER", 205, 12, 250, 390);
			var detailBackground = new BackgroundWidget { Background = "ra2-network-popup" };
			selected.AddChild(detailBackground);
			detailBackground.Bounds = new Rectangle(0, 0, 475, 432);
			selected.Children.Remove(detailBackground);
			selected.Children.Insert(0, detailBackground);
			if (!lan)
			{
				var button = new ButtonWidget(modData) { Id = "DETAILS_BUTTON", Text = "Details", OnClick = () => details = !details };
				root.AddChild(button);
				button.Bounds = new Rectangle(632, 409, 168, 42);
			}
			players = Add(new ScrollPanelWidget(modData) { Id = "NETWORK_PLAYERS", Background = "yr-input", ScrollbarWidth = 12 }, 95, 134, 215, 181);
			chat = Add(new ScrollPanelWidget(modData) { Id = "NETWORK_CHAT", Background = "yr-input", ScrollbarWidth = 12, Align = ScrollPanelAlign.Bottom }, 95, 320, 445, 155);
			Add(new LabelWidget { Text = "Players" }, 95, 106, 215, 24);
			var gamesHeading = serverListSource switch
			{
				ServerListSource.Lan => TranslationProvider.GetString(LanGames),
				ServerListSource.Internet => TranslationProvider.GetString(InternetGames),
				_ => "Games"
			};
			Add(new LabelWidget { Text = gamesHeading }, 315, 106, 224, 24);
			Add(new LabelWidget { Text = "Your Name" }, 148, 73, 100, 24);
			var name = Add(new TextFieldWidget { Id = "NETWORK_NAME", Text = Game.Settings.Player.Name, MaxLength = 32 }, 255, 76, 200, 24);
			discovery = new RA2LobbyDiscovery(modData);
			name.OnLoseFocus = () =>
			{
				name.Text = Settings.SanitizedPlayerName(name.Text);
				Game.Settings.Player.Name = name.Text;
				Game.Settings.Save();
				discovery.Rename(name.Text);
			};
			name.OnEnterKey = _ => { name.YieldKeyboardFocus(); return true; };
			var input = Add(new TextFieldWidget { Id = "NETWORK_CHAT_INPUT", MaxLength = 160 }, 95, 475, 445, 24);
			input.IsDisabled = () => discovery.Error != null;
			input.OnEnterKey = _ => { discovery.Send(input.Text); input.Text = ""; return true; };
			var help = Add(new LabelWidget { IgnoreMouseOver = true, GetText = GetBrowserHelpText }, 9, 575, 613, 22);
			RA2NetworkMenu.Style(root);
			help.Font = "YRMenu";
			if (discovery.Error != null)
				ChatLine(discovery.Error);
			// Add the details overlay after the main controls so that it covers them.
			root.Children.Remove(selected);
			root.Children.Add(selected);
			if (lan)
				RA2NetworkMenu.Animate(root, false, "CREATE_BUTTON", "JOIN_BUTTON", "DIRECTCONNECT_BUTTON", "RELOAD_BUTTON", "BACK_BUTTON");
			else
				RA2NetworkMenu.Animate(root, false, "CREATE_BUTTON", "JOIN_BUTTON", "FILTERS_DROPDOWNBUTTON",
					"DIRECTCONNECT_BUTTON", "DETAILS_BUTTON", "RELOAD_BUTTON", "BACK_BUTTON");
		}

		static void StyleCreation(Widget panel, ModData modData)
		{
			RA2NetworkMenu.Frame(panel, modData, "New Game", false);
			panel.Get("TITLE").IsVisible = () => false;
			foreach (var field in new[] { ("SERVER_NAME", 100), ("PASSWORD", 150), ("LISTEN_PORT", 200) })
			{
				RA2NetworkMenu.Place(panel, field.Item1 + "_LABEL", 80, field.Item2, 160, 25);
				RA2NetworkMenu.Place(panel, field.Item1, 255, field.Item2, field.Item1 == "LISTEN_PORT" ? 80 : 255, 25);
			}
			RA2NetworkMenu.Place(panel, "AFTER_PASSWORD_LABEL", 515, 150, 100, 25);
			RA2NetworkMenu.Place(panel, "ADVERTISE_CHECKBOX", 355, 202, 240, 22);
			RA2NetworkMenu.Place(panel, "MAP_BG", 644, 36, 144, 120);
			panel.Get("MAP_PREVIEW").IsVisible = () => false;
			panel.Get("MAP_BG").AddChild(new ColorBlockWidget(modData)
			{
				Color = Color.Black,
				Bounds = new Rectangle(0, 0, 144, 120),
				IgnoreMouseOver = true,
			});
			panel.Get("MAP_TITLE").IsVisible = () => false;
			panel.Get("MAP_TYPE").IsVisible = () => false;
			panel.AddChild(new ImageWidget
			{
				ImageCollection = "ra2-skirmish",
				ImageName = "blank-map-card",
				Bounds = new Rectangle(632, 157, 168, 84),
				IgnoreMouseOver = true,
			});
			RA2NetworkMenu.Place(panel, "MAP_AUTHOR", 12, 576, 610, 18);
			RA2NetworkMenu.Place(panel, "CREATE_BUTTON", 632, 241, 168, 42);
			panel.RemoveChild(panel.Get("MAP_BUTTON"));
			RA2NetworkMenu.Place(panel, "BACK_BUTTON", 632, 535, 168, 42);
			foreach (var id in new[] { "NOTICES_HEADER_A", "NOTICES_HEADER_B", "NOTICES_HEADER_C" })
				RA2NetworkMenu.Place(panel, id, 95, 280, 510, 25);
			foreach (var id in new[] { "NOTICES_LAN", "NOTICES_NO_UPNP", "NOTICES_UPNP" })
			{
				var notices = panel.Get(id);
				notices.Bounds = new Rectangle(95, 320, 510, 180);
				foreach (var child in notices.Children)
				{
					var r = child.Bounds;
					child.Bounds = new Rectangle(r.X, r.Y * 2, 510 - r.X, 25);
				}
			}
			RA2NetworkMenu.Style(panel);
			var creationHelp = new LabelWidget
			{
				Bounds = new Rectangle(9, 575, 613, 22),
				Font = "YRMenu",
				TextColor = RA2NetworkMenu.TextColor,
				Contrast = false,
				Shadow = false,
				IgnoreMouseOver = true,
				GetText = GetCreationHelpText
			};
			panel.AddChild(creationHelp);
			if (panel.GetOrNull("MAP_AUTHOR") is { } mapAuthor)
			{
				var authorVisible = mapAuthor.IsVisible;
				mapAuthor.IsVisible = () => authorVisible() && string.IsNullOrEmpty(GetCreationHelpText());
			}
			RA2NetworkMenu.Animate(panel, true, "CREATE_BUTTON", "BACK_BUTTON");
		}

		static string GetBrowserHelpText()
		{
			for (var w = Ui.MouseOverWidget; w != null; w = w.Parent)
			{
				var text = w.Id switch
				{
					"CREATE_BUTTON" => "Creates a new multiplayer game.",
					"JOIN_BUTTON" => "Join an existing multiplayer game.",
					"FILTERS_DROPDOWNBUTTON" => "Filter the list of available games.",
					"DIRECTCONNECT_BUTTON" => "Connect directly to a server by IP address.",
					"DETAILS_BUTTON" => "Show map, version, and player details for the selected game.",
					"RELOAD_BUTTON" => "Refresh the list of open games.",
					"BACK_BUTTON" => "Return to the Main Menu.",
					"SERVER_LIST" => "The games you can join.",
					"NETWORK_PLAYERS" => "Available players.",
					"NETWORK_NAME" => "Enter your name here.",
					"NETWORK_CHAT" => "Messages from other players are listed here.",
					"NETWORK_CHAT_INPUT" => "Type your message here and hit enter.",
					_ => null
				};
				if (text != null)
					return text;
			}

			return "";
		}

		static string GetCreationHelpText()
		{
			for (var w = Ui.MouseOverWidget; w != null; w = w.Parent)
			{
				var text = w.Id switch
				{
					"SERVER_NAME" => "Enter a name for your multiplayer game.",
					"PASSWORD" => "Enter a password if you want a private game.",
					"LISTEN_PORT" => "Edit your local port number (advanced users only).",
					"ADVERTISE_CHECKBOX" => "Advertise this game on the online server list.",
					"CREATE_BUTTON" => "Creates a new multiplayer game.",
					"BACK_BUTTON" => "Return to the Network Lobby Menu.",
					_ => null
				};
				if (text != null)
					return text;
			}

			return "";
		}

		T Add<T>(T widget, int x, int y, int width, int height) where T : Widget
		{
			root.AddChild(widget);
			widget.Bounds = new Rectangle(x, y, width, height);
			return widget;
		}

		static void LayoutGameRow(Widget row)
		{
			row.Bounds = new Rectangle(2, row.Bounds.Y, 208, 25);
			RA2NetworkMenu.Place(row, "TITLE", 3, 0, 148, 25);
			RA2NetworkMenu.Place(row, "PLAYERS", 168, 0, 40, 25);
			RA2NetworkMenu.Place(row, "LABEL", 0, 0, 208, 25);
			RA2NetworkMenu.Place(row, "PASSWORD_PROTECTED", 151, 6, 12, 13);
			RA2NetworkMenu.Place(row, "REQUIRES_AUTHENTICATION", 151, 6, 12, 13);
			foreach (var id in new[] { "LOCATION", "STATUS" })
				if (row.GetOrNull(id) is Widget child)
					child.IsVisible = () => false;
			RA2NetworkMenu.Style(row);
			if (row.GetOrNull<LabelWithTooltipWidget>("TITLE") is { } title)
				WidgetUtils.TruncateLabelToTooltip(title, title.GetTooltipText?.Invoke() ?? title.GetText());
		}

		void ChatLine(string text, bool notify = false)
		{
			var font = Game.Renderer.Fonts["YRMenu"];
			text = WidgetUtils.WrapText(text, 424, font);
			var label = new LabelWidget { Text = text, Font = "YRMenu", TextColor = RA2NetworkMenu.TextColor };
			label.Bounds = new Rectangle(5, 0, 424, font.Measure(text).Y + 4);
			chat.AddChild(label);
			while (chat.Children.Count > 100)
				chat.RemoveChild(chat.Children[0]);
			chat.ScrollToBottom();
			if (notify)
				Game.Sound.PlayNotification(rules, null, "Sounds", "ChatLine", null);
		}

		public override void Tick()
		{
			RA2NetworkMenu.StylePopup(root, ref lastPopup);
			if (details)
			{
				var clients = root.Get<ScrollPanelWidget>("MULTIPLAYER_CLIENT_LIST");
				var first = clients.Children.FirstOrDefault();
				if (first != firstClientRow)
				{
					firstClientRow = first;
					clients.Bounds = new Rectangle(0, 0, 250, 390);
					foreach (var row in clients.Children)
					{
						var header = row.Bounds.Height < 20;
						row.Bounds = new Rectangle(2, row.Bounds.Y, 234, 25);
						RA2NetworkMenu.Place(row, "LABEL", header ? 0 : 40, 0, header ? 234 : 190, 25);
						RA2NetworkMenu.Place(row, "NOFLAG_LABEL", 5, 0, 229, 25);
					}
					RA2NetworkMenu.Style(clients);
					clients.Layout.AdjustChildren();
				}
			}
			root.Get("JOIN_BUTTON").Bounds = new Rectangle(632, 241, 168, 42);
			var servers = root.Get<ScrollPanelWidget>("SERVER_LIST");
			servers.Bounds = new Rectangle(315, 134, 224, 181);
			var firstGame = servers.Children.FirstOrDefault();
			if (firstGame != firstGameRow)
			{
				firstGameRow = firstGame;
				foreach (var row in servers.Children)
					LayoutGameRow(row);
			}
			var peers = discovery.Peers.OrderBy(p => p.Name).ToArray();
			players.ScrollBar = players.ContentHeight > players.Bounds.Height ? ScrollBar.Right : ScrollBar.Hidden;
			servers.ScrollBar = servers.ContentHeight > servers.Bounds.Height ? ScrollBar.Right : ScrollBar.Hidden;
			chat.ScrollBar = chat.ContentHeight > chat.Bounds.Height ? ScrollBar.Right : ScrollBar.Hidden;
			var names = string.Join("\n", peers.Select(p => p.Id + p.Name));
			if (roster != names)
			{
				roster = names;
				players.RemoveChildren();
				foreach (var peer in peers)
				{
					var label = new LabelWidget { Text = peer.Name, Font = "YRMenu", TextColor = RA2NetworkMenu.TextColor };
					label.Bounds = new Rectangle(5, 0, 195, 24);
					players.AddChild(label);
				}
			}
			foreach (var peer in peers)
			{
				var sequence = received.GetValueOrDefault(peer.Id);
				foreach (var message in peer.Messages.OrderBy(m => m.Sequence))
				{
					if (message.Sequence <= sequence)
						continue;
					sequence = message.Sequence;
					ChatLine(peer.Name + ": " + message.Text, true);
				}
				received[peer.Id] = sequence;
			}
			if (received.Count > 256)
				foreach (var id in received.Keys.Except(peers.Select(p => p.Id)).ToArray())
					received.Remove(id);
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing)
				discovery.Dispose();
			base.Dispose(disposing);
		}
	}
}
