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
using OpenRA.Mods.Common.Widgets;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets.Logic
{
	public enum RA2BattleMode
	{
		Battle,
		TeamGame,
		HumansVsBots,
		FreeForAll,
		UnholyAlliance,
		Megawealth,
		Duel,
		MeatGrinder,
		NavalWar
	}

	public class RA2CustomizeBattleLogic : ChromeLogic
	{
		static readonly Color Yellow = Color.FromArgb(255, 255, 0);
		static readonly Color WarningOrange = Color.FromArgb(255, 112, 64);

		public static string ModeToOptionId(RA2BattleMode mode) => mode switch
		{
			RA2BattleMode.TeamGame => "teamgame",
			RA2BattleMode.FreeForAll => "freeforall",
			RA2BattleMode.UnholyAlliance => "unholy",
			RA2BattleMode.Megawealth => "megawealth",
			RA2BattleMode.Duel => "duel",
			RA2BattleMode.MeatGrinder => "meatgrind",
			RA2BattleMode.NavalWar => "navalwar",
			_ => "battle"
		};

		public static RA2BattleMode OptionIdToMode(string optionId) => optionId?.Trim().ToLowerInvariant() switch
		{
			"teamgame" => RA2BattleMode.TeamGame,
			"freeforall" => RA2BattleMode.FreeForAll,
			"unholy" => RA2BattleMode.UnholyAlliance,
			"megawealth" => RA2BattleMode.Megawealth,
			"duel" => RA2BattleMode.Duel,
			"meatgrind" => RA2BattleMode.MeatGrinder,
			"navalwar" => RA2BattleMode.NavalWar,
			_ => RA2BattleMode.Battle
		};

		public static string ModeDisplayName(RA2BattleMode mode) => mode switch
		{
			RA2BattleMode.TeamGame => "Team Game",
			RA2BattleMode.HumansVsBots => TranslationProvider.GetString("options-slot-admin.humans-vs-bots"),
			RA2BattleMode.FreeForAll => "Free For All",
			RA2BattleMode.UnholyAlliance => "Unholy Alliance",
			RA2BattleMode.Megawealth => "Megawealth",
			RA2BattleMode.Duel => "Duel",
			RA2BattleMode.MeatGrinder => "Meat Grinder",
			RA2BattleMode.NavalWar => "Naval War",
			_ => "Battle"
		};

		public static string RequiredCategory(RA2BattleMode mode) => mode switch
		{
			RA2BattleMode.Megawealth => "Megawealth",
			RA2BattleMode.Duel => "Duel",
			RA2BattleMode.MeatGrinder => "MeatGrinder",
			RA2BattleMode.NavalWar => "NavalWar",
			RA2BattleMode.TeamGame => "TeamGame",
			_ => "Conquest"
		};

		static bool IsMapForCurrentMod(ModData modData, MapPreview map)
		{
			// Keep RA2 and YR map pools strictly separated while still showing user-installed maps.
			if (!string.Equals(modData.Manifest.Id, "yr", StringComparison.OrdinalIgnoreCase))
				return true;

			if (map.Class == MapClassification.User)
				return true;

			var packageName = (map.Package?.Name ?? "").Replace('\\', '/');
			return packageName.EndsWith(".yrm", StringComparison.OrdinalIgnoreCase)
				|| packageName.Contains("/yr/maps", StringComparison.OrdinalIgnoreCase)
				|| packageName.StartsWith("mods/yr/maps", StringComparison.OrdinalIgnoreCase);
		}

		static bool MapMatchesMode(MapPreview map, RA2BattleMode mode)
		{
			var required = RequiredCategory(mode);
			var categories = map.Categories;
			if (categories == null || categories.Length == 0)
				return required == "Conquest";

			return categories.Any(c => string.Equals(c, required, StringComparison.OrdinalIgnoreCase));
		}

		public static bool HasCustomRules(MapPreview map)
		{
			// Official retail and bundled System maps carry standard map-authored overrides
			// (e.g. disabling shipyards on land maps or ambient light posts) and should not
			// display the third-party custom rules warning.
			return map != null && map.Class != MapClassification.System && map.DefinesUnsafeCustomRules();
		}

		[ObjectCreator.UseCtor]
		public RA2CustomizeBattleLogic(Widget widget, ModData modData, string initialMap,
			RA2BattleMode battleMode, Action<string, RA2BattleMode> onSelect, Action onCancel, bool network)
		{
			var modeRules = modData.DefaultRules.Actors[SystemActors.World].TraitInfoOrDefault<RA2GameModeRulesInfo>();
			var supportsTeamGame = modeRules?.Modes.ContainsKey("teamgame") == true;
			if (battleMode == RA2BattleMode.TeamGame && !supportsTeamGame)
				battleMode = RA2BattleMode.Battle;

			var allMaps = modData.MapCache
				.Where(m => m.Status == MapStatus.Available && m.Visibility.HasFlag(MapVisibility.Lobby) && IsMapForCurrentMod(modData, m))
				.OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase)
				.ToArray();
			var customRuleUids = allMaps.Where(HasCustomRules).Select(m => m.Uid).ToHashSet();
			var maps = Array.Empty<MapPreview>();
			MapPreview selected = null;
			var mapList = widget.Get<ScrollPanelWidget>("MAP_LIST");
			var types = widget.Get<ScrollPanelWidget>("GAME_TYPES");
			var template = widget.Get<ScrollItemWidget>("ROW_TEMPLATE");
			widget.RemoveChild(template);
			var status = widget.Get<LabelWidget>("STATUS");
			var preview = widget.Get<MapPreviewWidget>("MAP_PREVIEW");
			preview.Preview = () => selected;

			var customBadge = new LabelWidget
			{
				Bounds = new Rectangle(644, 162, 144, 24),
				Font = "YRMenu",
				Align = TextAlign.Center,
				Contrast = false,
				Shadow = false,
				Text = "Custom Rules",
				GetColor = () => WarningOrange,
				IsVisible = () => selected != null && customRuleUids.Contains(selected.Uid)
			};
			widget.AddChild(customBadge);

			void Approve()
			{
				if (onSelect == null || selected == null || modData.MapCache[selected.Uid].Status != MapStatus.Available)
					return;
				Ui.CloseWindow();
				onSelect(selected.Uid, battleMode);
			}

			void RebuildMapList(string preferredUid)
			{
				maps = allMaps.Where(m => MapMatchesMode(m, battleMode)).ToArray();
				if (maps.Length == 0 && battleMode == RA2BattleMode.Battle)
					maps = allMaps;

				selected = maps.FirstOrDefault(m => m.Uid == preferredUid) ?? maps.FirstOrDefault();
				mapList.RemoveChildren();

				foreach (var map in maps)
				{
					var value = map;
					var hasCustomRules = customRuleUids.Contains(value.Uid);
					var displayTitle = hasCustomRules ? "[!] " + value.Title : value.Title;
					var row = ScrollItemWidget.Setup(map.Uid, template, () => selected == value,
						() => selected = value, Approve);
					var rowLabel = row.Get<LabelWidget>("LABEL");
					rowLabel.GetText = () => displayTitle;
					if (hasCustomRules)
						rowLabel.GetColor = () => WarningOrange;
					mapList.AddChild(row);
				}

				if (selected != null)
					mapList.ScrollToItem(selected.Uid);
			}

			void AddMode(RA2BattleMode mode)
			{
				var title = ModeDisplayName(mode);
				var row = ScrollItemWidget.Setup(template, () => battleMode == mode, () =>
				{
					if (battleMode == mode)
						return;
					battleMode = mode;
					RebuildMapList(selected?.Uid ?? initialMap);
				});
				row.Bounds.Width = types.Bounds.Width - 2;
				row.IsDisabled = () => onSelect == null;
				row.Get<LabelWidget>("LABEL").GetText = () => title;
				types.AddChild(row);
			}

			AddMode(RA2BattleMode.Battle);
			if (supportsTeamGame)
				AddMode(RA2BattleMode.TeamGame);
			if (network)
				AddMode(RA2BattleMode.HumansVsBots);
			AddMode(RA2BattleMode.FreeForAll);
			AddMode(RA2BattleMode.UnholyAlliance);
			AddMode(RA2BattleMode.Megawealth);
			AddMode(RA2BattleMode.Duel);
			AddMode(RA2BattleMode.MeatGrinder);
			AddMode(RA2BattleMode.NavalWar);

			RebuildMapList(initialMap);

			var accept = widget.Get<ButtonWidget>("USE_MAP");
			accept.IsDisabled = () => onSelect == null || selected == null || selected.Status != MapStatus.Available;
			accept.OnClick = Approve;
			var random = widget.Get<ButtonWidget>("RANDOM_MAP");
			random.IsDisabled = () => maps.Length == 0;
			random.OnClick = () =>
			{
				if (maps.Length == 0)
					return;
				selected = maps.Random(Game.CosmeticRandom);
				mapList.ScrollToItem(selected.Uid);
			};
			widget.Get<ButtonWidget>("CANCEL").OnClick = () =>
			{
				Ui.CloseWindow();
				onCancel?.Invoke();
			};
			var customRulesWarning = TranslationProvider.GetString("notification-custom-rules");
			static string GetHoveredHelpText()
			{
				for (var w = Ui.MouseOverWidget; w != null; w = w.Parent)
				{
					var text = w.Id switch
					{
						"USE_MAP" => "Use the currently selected battlefield.",
						"RANDOM_MAP" => "Select a random battlefield.",
						"CANCEL" => "Return to the Battle Creation Menu.",
						"GAME_TYPES" => "Fight in one of these battle types.",
						"MAP_LIST" => "Fight on one of these battlefields.",
						"MAP_PREVIEW" => "Satellite view of current battlefield.",
						_ => null
					};
					if (text != null)
						return text;
				}

				return "";
			}

			status.GetText = () =>
			{
				var hovered = GetHoveredHelpText();
				if (!string.IsNullOrEmpty(hovered))
					return hovered;

				return selected != null && customRuleUids.Contains(selected.Uid)
					? customRulesWarning
					: "Fight on one of these battlefields.";
			};
			status.GetColor = () => string.IsNullOrEmpty(GetHoveredHelpText()) && selected != null && customRuleUids.Contains(selected.Uid)
				? WarningOrange
				: Yellow;

			if (network)
				RA2NetworkMenu.Animate(widget, false, "USE_MAP", "RANDOM_MAP", "CANCEL");

			// Keep the retail screen pixel-sized and cover the underlying lobby.
			widget.Get("BLACKOUT").Bounds = new Rectangle(-widget.Bounds.X, -widget.Bounds.Y,
				Game.Renderer.Resolution.Width, Game.Renderer.Resolution.Height);
			foreach (var collection in new[] { "ra2-customize-battle", "ra2-battle-arrows" })
				ChromeProvider.GetImage(collection, collection == "ra2-customize-battle" ? "background" : "up")
					.Sheet.GetTexture().ScaleFilter = TextureScaleFilter.Nearest;
		}
	}
}
