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
using OpenRA.Mods.RA2.Traits;
using OpenRA.Network;
using OpenRA.Primitives;
using OpenRA.Traits;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets.Logic
{
	public class RA2SkirmishLobbyLogic : ChromeLogic
	{
		const string Font = "RA2Skirmish";
		const string FieldBackground = "ra2-skirmish-input";
		const string DropdownTemplate = "RA2_SKIRMISH_DROPDOWN";
		static readonly Color Yellow = Color.FromArgb(255, 255, 0);
		static readonly Color WarningOrange = Color.FromArgb(255, 112, 64);
		static readonly Color DisabledRed = Color.FromArgb(156, 0, 0);
		static readonly Dictionary<string, string> HelpText = new()
		{
			{ "START_GAME_BUTTON", "Starts the game with the options you have selected." },
			{ "CHANGEMAP_BUTTON", "Use this to select a battlefield." },
			{ "DISCONNECT_BUTTON", "Return to previous menu." },
			{ "MAP_PREVIEW", "Displays a satellite image of the chosen battlefield." },
			{ "MAP_TITLE", "The name of the battlefield you have selected." },
			{ "MAP_CUSTOM_RULES", "This map contains custom rules. Game experience may change." },
			{ "SKIRMISH_MODE", "The name of the game type you have selected." },
			{ "SKIRMISH_NAME", "Enter your name here." },
			{ "SKIRMISH_PLAYER", "Add an opponent." },
			{ "SKIRMISH_FLAG", "Player's national flag." },
			{ "SKIRMISH_SIDE", "Select a nationality." },
			{ "SKIRMISH_COLOR", "Select a color." },
			{ "SKIRMISH_shortgame", "Players win when all enemy buildings are destroyed." },
			{ "SKIRMISH_factundeploy", "Players have the ability to move their ConYard after it's deployed." },
			{ "SKIRMISH_crates", "Random Power-Up Crates will appear." },
			{ "SKIRMISH_superweapons", "Super Weapons can be built." },
			{ "SKIRMISH_allybuild", "Check to allow players to build near their allies ConYards." },
			{ "SKIRMISH_gamespeed", "Controls unit speed and build times." },
			{ "SKIRMISH_startingcash", "Controls the cash available at the start of the game." },
			{ "SKIRMISH_startingunits", "Controls the number of starting units." },
		};
		readonly ModData modData;
		readonly OrderManager orders;
		readonly Widget root;
		readonly MapPreviewWidget preview;
		readonly ColorBlockWidget surround;
		readonly RA2MenuTransitionWidget transition;
		readonly Dictionary<string, FactionInfo> factions;
		readonly List<(TextFieldWidget Name, int Row)> names = new();
		readonly bool enabled;
		Dictionary<string, LobbyOption> options = new();
		string mapUid;
		string startingRoster;
		RA2BattleMode battleMode = RA2BattleMode.Battle;
		bool mapHasCustomRules;

		MapPreview Map => preview.Preview();
		bool HasCustomRules => Map.Status == MapStatus.Available
			? mapHasCustomRules
			: (orders.LobbyInfo.GlobalSettings.MapStatus & Session.MapStatus.UnsafeCustomRules) != 0;
		bool CanConfigure => Game.IsHost && orders.LocalClient != null && !orders.LocalClient.IsReady && Map.Status == MapStatus.Available;

		[ObjectCreator.UseCtor]
		public RA2SkirmishLobbyLogic(Widget widget, ModData modData, OrderManager orderManager, bool skirmishMode)
		{
			if (!skirmishMode)
				return;
			enabled = true;
			this.modData = modData;
			orders = orderManager;
			root = widget;
			var oldPreview = widget.Get("MAP_PREVIEW_ROOT").Get("MAP_AVAILABLE");
			preview = oldPreview.Get<MapPreviewWidget>("MAP_PREVIEW");
			var mapTitle = oldPreview.Get<LabelWidget>("MAP_TITLE");
			var start = widget.Get<ButtonWidget>("START_GAME_BUTTON");
			var back = widget.Get<ButtonWidget>("DISCONNECT_BUTTON");
			var choose = widget.Get<ButtonWidget>("CHANGEMAP_BUTTON");
			factions = modData.DefaultRules.Actors[SystemActors.World].TraitInfos<FactionInfo>().ToDictionary(f => f.InternalName);

			foreach (var child in root.Children)
				child.IsVisible = () => false;
			((BackgroundWidget)root).Background = "";
			surround = Add(new ColorBlockWidget(modData) { Color = Color.Black }, 0, 0, 0, 0);
			CenterScreen();
			Add(new ImageWidget { ImageCollection = "ra2-skirmish", ImageName = "background" }, 0, 0, 800, 600);
			ChromeProvider.GetImage("ra2-skirmish", "background").Sheet.GetTexture().ScaleFilter = TextureScaleFilter.Nearest;

			Move(preview, 644, 50, 144, 86);
			preview.NumericSpawnLabels = true;
			preview.SpawnMarkerSize = 16;
			var gameMode = Label("Battle", 646, 164, 142, 22, TextAlign.Center);
			gameMode.Id = "SKIRMISH_MODE";
			gameMode.GetText = () => RA2CustomizeBattleLogic.ModeDisplayName(battleMode);
			Move(mapTitle, 646, 186, 142, 24);
			mapTitle.Font = Font;
			mapTitle.TextColor = Yellow;
			mapTitle.Contrast = false;
			var customRulesBadge = Label("Custom Rules", 644, 211, 146, 22, TextAlign.Center);
			customRulesBadge.Id = "MAP_CUSTOM_RULES";
			customRulesBadge.GetColor = () => WarningOrange;
			customRulesBadge.IsVisible = () => HasCustomRules;
			Move(start, 632, 241, 168, 42);
			Move(choose, 632, 283, 168, 42);
			Move(back, 632, 535, 168, 42);
			foreach (var (button, face) in new[] { (start, "start"), (choose, "customize"), (back, "back") })
			{
				// The original button faces include their English captions.
				button.GetText = () => "";
				button.Contrast = false;
				button.Shadow = false;
				button.VisualHeight = 0;
				button.Background = "ra2-skirmish-" + face;
			}
			start.Text = "Start Game";
			choose.Text = "Customize Battle";
			choose.OnClick = () =>
			{
				modData.MapCache.UpdateMaps();
				Ui.OpenWindow("RA2_CUSTOMIZE_BATTLE", new WidgetArgs
				{
					{ "initialMap", Map.Uid },
					{ "battleMode", battleMode },
					{ "onCancel", null },
					{ "network", false },
					{ "onSelect", (Action<string, RA2BattleMode>)((uid, mode) =>
						{
							if (!CanConfigure || modData.MapCache[uid].Status != MapStatus.Available)
								return;
							battleMode = mode;
							if (uid != Map.Uid)
							{
								Command("map " + uid);
								Game.Settings.Server.Map = uid;
								Game.Settings.Save();
							}
							Command($"option {RA2GameModeRulesInfo.LobbyOptionId} {RA2CustomizeBattleLogic.ModeToOptionId(mode)}");
							if (mode == RA2BattleMode.FreeForAll)
								foreach (var client in orders.LobbyInfo.Clients.Where(c => c.Slot != null && c.Team != 0))
									Command($"team {client.Index} 0");
							else if (mode == RA2BattleMode.TeamGame)
							{
								var team = 1;
								foreach (var client in orders.LobbyInfo.Clients.Where(c => c.Slot != null))
								{
									if (client.Team == 0)
										Command($"team {client.Index} {team}");
									team = team == 1 ? 2 : 1;
								}
							}
						}) },
				});
			};

			Label("Players", 58, 31, 154, 24);
			Label("Side", 285, 31, 122, 24);
			Label("Color", 423, 31, 46, 24);
			Label("Start", 486, 31, 44, 24);
			Label("Team", 545, 31, 42, 24);
			for (var i = 0; i < 8; i++)
				CreateRow(i);

			Checkbox("shortgame", "Short Game", 132, 296, 154);
			Checkbox("factundeploy", "MCV Repacks", 132, 323, 154);
			Checkbox("crates", "Crates Appear", 132, 351, 154);
			Checkbox("superweapons", "Superweapons", 132, 380, 154);
			Checkbox("allybuild", "Build Off Ally ConYards", 299, 379, 224);
			Slider("gamespeed", "Game Speed", 295);
			Slider("startingcash", "Credits", 322);
			Slider("startingunits", "Unit Count", 349);
			var help = Label("", 9, 575, 613, 22);
			help.Id = "SKIRMISH_HELP";
			help.GetText = GetHelpText;
			help.GetColor = () => HasCustomRules && string.IsNullOrEmpty(GetHoveredHelpText()) ? WarningOrange : Yellow;
			transition = Add(new RA2MenuTransitionWidget { MapCard = true }, 0, 0, 800, 600);
			transition.IsVisible = () => transition.Active;
			foreach (var button in new[] { start, choose, back })
			{
				var action = button.OnClick;
				button.OnClick = () =>
				{
					if (transition.Active)
						return;

					Ui.KeyboardFocusWidget?.YieldKeyboardFocus();
					transition.Play(false, false, () =>
					{
						if (!button.IsDisabled())
							action();
					});
				};
			}

			Refresh();
			Game.LobbyInfoChanged += Refresh;
			BecameVisible();
		}

		public override void BecameVisible()
		{
			if (enabled)
				transition.Play(true, false);
		}

		string GetHoveredHelpText()
		{
			var hovered = Ui.MouseOverWidget;
			if (hovered?.Parent is DropDownButtonWidget)
				hovered = hovered.Parent;

			var id = hovered?.Id ?? "";
			var separator = id.LastIndexOf('_');
			if (separator >= 0 && int.TryParse(id.AsSpan(separator + 1), out _))
				id = id[..separator];

			if (id == "SKIRMISH_startingunits" && startingRoster != null)
				return startingRoster;

			return HelpText.TryGetValue(id, out var text) ? text : "";
		}

		string GetHelpText()
		{
			var hoveredText = GetHoveredHelpText();
			if (!string.IsNullOrEmpty(hoveredText))
				return hoveredText;

			if (HasCustomRules)
				return TranslationProvider.GetString("notification-custom-rules");

			return "";
		}

		void CenterScreen()
		{
			var resolution = Game.Renderer.Resolution;
			var bounds = new Rectangle((resolution.Width - 800) / 2, (resolution.Height - 600) / 2, 800, 600);
			if (root.Bounds == bounds && surround.Bounds.Size == resolution)
				return;

			foreach (var dropdown in root.Children.OfType<DropDownButtonWidget>())
				dropdown.RemovePanel();

			root.Bounds = bounds;
			surround.Bounds = new Rectangle(-root.Bounds.X, -root.Bounds.Y, resolution.Width, resolution.Height);
		}

		T Add<T>(T child, int x, int y, int width, int height, Widget parent = null) where T : Widget
		{
			(parent ?? root).AddChild(child);
			child.Initialize(new WidgetArgs());
			child.Bounds = new Rectangle(x, y, width, height);
			return child;
		}

		void Move(Widget child, int x, int y, int width, int height)
		{
			// Reparent live controls without disposing their existing lobby bindings.
			child.Parent.Children.Remove(child);
			root.AddChild(child);
			child.Bounds = new Rectangle(x, y, width, height);
			child.IsVisible = () => true;
		}

		LabelWidget Label(string text, int x, int y, int width, int height, TextAlign align = TextAlign.Left)
		{
			return Add(new LabelWidget { Text = text, Font = Font, TextColor = Yellow, Contrast = false, Align = align }, x, y, width, height);
		}

		DropDownButtonWidget Dropdown(int x, int y, int width)
		{
			var button = new DropDownButtonWidget(modData)
			{
				Font = Font, Background = FieldBackground, TextColor = Yellow, TextColorDisabled = DisabledRed,
				Contrast = false, Shadow = false, VisualHeight = 0, Align = TextAlign.Left, LeftMargin = 3
			};
			FieldLoader.LoadField(button, "Decorations", "ra2-skirmish");
			FieldLoader.LoadField(button, "Separators", "ra2-skirmish");
			return Add(button, x, y, width, 24);
		}

		void Choices(DropDownButtonWidget button, IEnumerable<(string Text, Action Choose)> values, int maxHeight = 240)
		{
			ScrollItemWidget Setup((string Text, Action Choose) choice, ScrollItemWidget template)
			{
				var item = ScrollItemWidget.Setup(template, () => false, choice.Choose);
				item.Get<LabelWidget>("LABEL").GetText = () => choice.Text;
				return item;
			}
			button.ShowDropDown(DropdownTemplate, maxHeight, values, Setup);
		}

		Session.Slot Slot(int row) => orders.LobbyInfo.Slots.Values.ElementAtOrDefault(row);
		Session.Client Client(int row) => Slot(row) is Session.Slot s ? orders.LobbyInfo.ClientInSlot(s.PlayerReference) : null;
		void Command(string command) => orders.IssueOrder(Order.Command(command));

		static string FactionName(FactionInfo faction) => faction.InternalName switch
		{
			"Random" => "Random (???)",
			"england" => "Great Britain",
			_ => faction.Name
		};

		void CreateRow(int row)
		{
			var y = 58 + row * 26;
			var name = Add(new TextFieldWidget { Font = Font, Background = FieldBackground, TextColor = Yellow, LeftMargin = 3, MaxLength = 32 }, 58, y, 154, 24);
			name.Id = "SKIRMISH_NAME_" + row;
			name.IsVisible = () => Client(row) != null && Client(row).Bot == null;
			name.IsDisabled = () => !CanConfigure || Client(row)?.Index != orders.LocalClient?.Index;
			name.OnLoseFocus = () =>
			{
				var client = Client(row);
				if (client == null || name.IsDisabled())
					return;
				var value = Settings.SanitizedPlayerName(name.Text.Trim());
				if (string.IsNullOrWhiteSpace(value))
					value = client.Name;
				name.Text = value;
				if (value != client.Name)
				{
					Command("name " + value);
					Game.Settings.Player.Name = value;
					Game.Settings.Save();
				}
			};
			name.OnEnterKey = _ => { name.YieldKeyboardFocus(); return true; };
			name.OnEscKey = _ => { name.Text = Client(row)?.Name ?? ""; name.YieldKeyboardFocus(); return true; };
			names.Add((name, row));
			var slot = Dropdown(58, y, 154);
			slot.Id = "SKIRMISH_PLAYER_" + row;
			slot.IsVisible = () => Client(row) == null || Client(row).Bot != null;
			slot.GetText = () => Client(row) is Session.Client c ? c.Name : "None";
			slot.IsDisabled = () => !CanConfigure || Slot(row) == null || !Slot(row).AllowBots;
			slot.OnMouseDown = _ =>
			{
				var s = Slot(row);
				var choices = new List<(string, Action)> { ("None", () => Command("slot_open " + s.PlayerReference)) };
				foreach (var bot in Map.PlayerActorInfo.TraitInfos<IBotInfo>())
				{
					var b = bot;
					choices.Add((b.Name, () => Command($"slot_bot {s.PlayerReference} {orders.LocalClient.Index} {b.Type}")));
				}
				Choices(slot, choices);
			};

			var flag = Add(new ImageWidget
			{
				ImageCollection = "ra2-skirmish-flags",
				GetImageName = () =>
				{
					var c = Client(row);
					var fId = c?.Faction ?? "Random";
					var side = c != null && factions.TryGetValue(fId, out var fi) ? fi.Side : null;
					return RA2IngameFrameWidget.ResolveFlagImageName(fId, side);
				}
			}, 227, y, 47, 23);
			flag.Id = "SKIRMISH_FLAG_" + row;
			var faction = Dropdown(285, y, 122);
			faction.Id = "SKIRMISH_SIDE_" + row;
			faction.GetText = () => Client(row) is Session.Client c && factions.TryGetValue(c.Faction, out var f) ? FactionName(f) : "Random (???)";
			faction.IsDisabled = () => !CanConfigure || Client(row) == null || Slot(row).LockFaction;
			faction.OnMouseDown = _ => Choices(faction, factions.Values.Where(f => f.Selectable).Select(f =>
				(FactionName(f), (Action)(() => Command($"faction {Client(row).Index} {f.InternalName}")))), 163);

			var color = Dropdown(423, y, 46);
			color.Id = "SKIRMISH_COLOR_" + row;
			color.GetText = () => Client(row) == null ? "???" : "";
			color.IsDisabled = () => !CanConfigure || Client(row) == null || Slot(row).LockColor;
			var block = Add(new ColorBlockWidget(modData) { GetColor = () => Client(row)?.Color ?? Color.Transparent }, 3, 3, 22, 18, color);
			block.IsVisible = () => Client(row) != null;
			color.OnMouseDown = _ =>
			{
				var colors = new[] { ("Yellow", "FFFF00"), ("Red", "FF0000"), ("Blue", "0080FF"), ("Green", "00CC00"),
					("Orange", "FF8000"), ("Light Blue", "00FFFF"), ("Purple", "8000FF"), ("Pink", "FF80C0") };
				ScrollItemWidget ColorItem((string Name, string Hex) entry, ScrollItemWidget template)
				{
					var item = ScrollItemWidget.Setup(template, () => false, () =>
					{
						var client = Client(row);
						Command($"color {client.Index} {entry.Hex}");
						if (client.Index == orders.LocalClient.Index && Color.TryParse(entry.Hex, out var selected))
						{
							Game.Settings.Player.Color = selected;
							Game.Settings.Save();
						}
					});
					item.Get<LabelWidget>("LABEL").GetText = () => "";
					Color.TryParse(entry.Hex, out var swatch);
					Add(new ColorBlockWidget(modData) { Color = swatch }, 2, 2, item.Bounds.Width - 4, 19, item);
					return item;
				}
				color.ShowDropDown(DropdownTemplate, 240, colors, ColorItem);
			};

			var spawn = Dropdown(486, y, 44);
			spawn.Id = "SKIRMISH_START_" + row;
			spawn.GetText = () => Client(row) is Session.Client c && c.SpawnPoint != 0 ? c.SpawnPoint.ToString() : "???";
			spawn.IsDisabled = () => !CanConfigure || Client(row) == null || Slot(row).LockSpawn;
			spawn.OnMouseDown = _ =>
			{
				var client = Client(row);
				var occupied = orders.LobbyInfo.Clients.Where(c => c.Index != client.Index && c.SpawnPoint != 0).Select(c => c.SpawnPoint).ToHashSet();
				var points = Enumerable.Range(0, Map.SpawnPoints.Length + 1).Where(p => p == 0 || (!occupied.Contains(p) && !orders.LobbyInfo.DisabledSpawnPoints.Contains(p)));
				Choices(spawn, points.Select(p => (p == 0 ? "???" : p.ToString(), (Action)(() => Command($"spawn {client.Index} {p}")))));
			};

			var team = Dropdown(545, y, 42);
			team.Id = "SKIRMISH_TEAM_" + row;
			team.GetText = () => Client(row) is Session.Client c && c.Team > 0 ? ((char)('A' + c.Team - 1)).ToString() : "---";
			team.IsDisabled = () => !CanConfigure || Client(row) == null || Slot(row).LockTeam;
			team.OnMouseDown = _ => Choices(team, Enumerable.Range(0, 5).Select(t =>
				(t == 0 ? "---" : ((char)('A' + t - 1)).ToString(), (Action)(() => Command($"team {Client(row).Index} {t}")))));
		}

		bool Locked(string id) => !CanConfigure || !orders.LobbyInfo.GlobalSettings.LobbyOptions.TryGetValue(id, out var state) || state.IsLocked;
		string Value(string id) => orders.LobbyInfo.GlobalSettings.LobbyOptions.TryGetValue(id, out var state) ? state.Value : null;

		void Checkbox(string id, string title, int x, int y, int width)
		{
			var checkbox = Add(new CheckboxWidget(modData)
			{
				Text = title, Font = Font, TextColor = Yellow, TextColorDisabled = DisabledRed,
				Contrast = false, Shadow = false, VisualHeight = 0, Background = "", Checkmark = "ra2-skirmish"
			}, x, y, width, 18);
			checkbox.Id = "SKIRMISH_" + id;
			checkbox.IsChecked = () => Value(id) == "True" || Value(id) == "true";
			checkbox.IsDisabled = () => Locked(id);
			checkbox.OnClick = () => Command($"option {id} {!checkbox.IsChecked()}");
		}

		void Slider(string id, string title, int y)
		{
			Label(title, 301, y, 100, 24);
			var frame = Add(new BackgroundWidget { Background = "ra2-skirmish-yr-track" }, 402, y, 82, 26);
			var slider = Add(new YRSliderWidget
			{
				Track = "", Thumb = "ra2-skirmish-slider-thumb", ThumbWidth = 12,
				MinimumValue = 0, MaximumValue = 1
			}, 403, y + 1, 80, 24);
			slider.Id = "SKIRMISH_" + id;
			frame.Id = slider.Id;
			string[] Keys() => options.TryGetValue(id, out var option) ? option.Values.Keys.ToArray() : Array.Empty<string>();
			slider.GetValue = () =>
			{
				var keys = Keys();
				slider.MaximumValue = Math.Max(1, keys.Length - 1);
				return Math.Max(0, Array.IndexOf(keys, Value(id)));
			};
			slider.IsDisabled = () => Locked(id) || Keys().Length < 2;
			slider.OnChange += v =>
			{
				var keys = Keys();
				if (Locked(id) || keys.Length == 0)
					return;
				var selected = keys[((int)Math.Round(v)).Clamp(0, keys.Length - 1)];
				if (selected != Value(id))
					Command($"option {id} {selected}");
			};
			Add(new BackgroundWidget { Background = "ra2-skirmish-yr-value", Id = slider.Id }, 483, y, 52, 26);
			var label = Label("", 483, y, 52, 26, TextAlign.Center);
			label.GetText = () =>
			{
				if (Map.Status != MapStatus.Available)
					return "-";
				if (id == "gamespeed")
					return (Array.IndexOf(Keys(), Value(id)) + 1).ToString();
				if (id == "startingunits")
				{
					if (int.TryParse(Value(id), out _))
						return Value(id);

					var preset = Map.WorldActorInfo.TraitInfos<StartingUnitsInfo>().FirstOrDefault(u => u.Class == Value(id));
					return preset == null ? "-" : (preset.SupportActors.Length + (preset.BaseActor == null ? 0 : 1)).ToString();
				}
				return Value(id) ?? "-";
			};
		}

		void Refresh()
		{
			startingRoster = null;
			if (!enabled || Map.Status != MapStatus.Available)
				return;
			if (mapUid != Map.Uid)
			{
				mapUid = Map.Uid;
				mapHasCustomRules = RA2CustomizeBattleLogic.HasCustomRules(Map);
				options = Map.PlayerActorInfo.TraitInfos<ILobbyOptions>().Concat(Map.WorldActorInfo.TraitInfos<ILobbyOptions>())
					.SelectMany(t => t.LobbyOptions(Map)).ToDictionary(o => o.Id);
			}

			var modeOption = Value(RA2GameModeRulesInfo.LobbyOptionId);
			if (!string.IsNullOrEmpty(modeOption))
				battleMode = RA2CustomizeBattleLogic.OptionIdToMode(modeOption);

			if (orders.LocalClient is { Slot: not null } local && int.TryParse(Value("startingunits"), out var count)
				&& Map.WorldActorInfo.HasTraitInfo<RA2SpawnStartingUnitsInfo>())
			{
				var players = Map.ResolveLobbyPlayers(orders.LobbyInfo);
				var player = players.FirstOrDefault(p => p?.ClientIndex == local.Index);
				if (player != null && factions.TryGetValue(player.FactionId, out var faction))
				{
					var sides = players.Where(p => p != null && factions.ContainsKey(p.FactionId)).Select(p => factions[p.FactionId].Side);
					var modeId = RA2CustomizeBattleLogic.ModeToOptionId(battleMode);
					var hasYuriMcv = modData.DefaultRules.Actors.ContainsKey("pcv");
					var bases = !string.Equals(Value(RA2SpawnStartingUnitsInfo.BasesLobbyOptionId), "false", StringComparison.OrdinalIgnoreCase);
					var techLevel = Value(RA2SpawnStartingUnitsInfo.TechLevelLobbyOptionId);
					var gameModeRulesInfo = Map.WorldActorInfo.TraitInfoOrDefault<RA2GameModeRulesInfo>();
					Func<string, bool> isActorBlocked = null;
					if (gameModeRulesInfo != null)
					{
						var blocked = modeId switch
						{
							"megawealth" => gameModeRulesInfo.MegawealthBlockedActors,
							"meatgrind" => gameModeRulesInfo.MeatGrinderBlockedActors,
							"navalwar" => gameModeRulesInfo.NavalWarBlockedActors,
							_ => null
						};
						if (blocked != null)
							isActorBlocked = a => blocked.Contains(a);
					}

					var units = RA2SpawnStartingUnitsInfo.StartingRosterForMode(
						count, faction.Side, sides, modeId, hasYuriMcv,
						isActorBlocked, techLevel, modData.DefaultRules, includeBases: bases)
						.GroupBy(u => u).Select(g =>
						{
							var label = modData.DefaultRules.Actors.TryGetValue(g.Key, out var actorInfo)
								? actorInfo.TraitInfoOrDefault<TooltipInfo>()?.Name ?? g.Key
								: g.Key;
							return $"{g.Count()} × {label}";
						});
					startingRoster = string.Join(", ", bases ? units.Prepend("1 × MCV") : units);
				}
			}

			foreach (var (name, row) in names)
			{
				var client = Client(row);
				if (client == null || client.Bot != null || name.HasKeyboardFocus)
					continue;
				name.Text = client.Name;
			}
		}

		public override void Tick()
		{
			if (!enabled)
				return;

			CenterScreen();
			if (Map.Uid != mapUid)
				Refresh();
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing && enabled)
				Game.LobbyInfoChanged -= Refresh;
			base.Dispose(disposing);
		}
	}
}
