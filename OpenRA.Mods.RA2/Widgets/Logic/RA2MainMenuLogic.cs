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
using OpenRA.Mods.Common.Widgets;
using OpenRA.Mods.Common.Widgets.Logic;
using OpenRA.Mods.RA2.Widgets;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets.Logic
{
	public class RA2MainMenuLogic : MainMenuLogic
	{
		const string ExitPrompt = "RA2_EXIT_GAME_PROMPT";
		const string ShellTransitionId = "RA2_SHELL_TRANSITION";
		static readonly Color SettingsDisabledColor = Color.FromArgb(165, 160, 140);

		// Original Red Alert 2 1.006 (ra2.csf STT:*) status-bar help strings + OpenRA2 extensions.
		static readonly Dictionary<string, string> MenuHelpText = new()
		{
			// Main Menu (ra2.csf STT:MainButton*)
			{ "MAIN_MENU:SINGLEPLAYER_BUTTON", "Play a Story Campaign or Skirmish Game." },
			{ "MAIN_MENU:MULTIPLAYER_BUTTON", "Play a game on the Internet." },
			{ "MAIN_MENU:NETWORK_BUTTON", "Play a Local Area Network game with your friends." },
			{ "MAIN_MENU:EXTRAS_BUTTON", "View movies and credits." },
			{ "MAIN_MENU:SETTINGS_BUTTON", "Adjust game difficulty, audio / visual settings, and controls." },
			{ "MAIN_MENU:QUIT_BUTTON", "Quit Red Alert 2." },

			// Single Player Menu (ra2.csf STT:SingleButton*)
			{ "SINGLEPLAYER_MENU:MISSIONS_BUTTON", "Begin a single player Story Campaign." },
			{ "SINGLEPLAYER_MENU:LOAD_BUTTON", "Load a previously saved game." },
			{ "SINGLEPLAYER_MENU:SKIRMISH_BUTTON", "Play against the computer head-to-head." },
			{ "SINGLEPLAYER_MENU:BACK_BUTTON", "Return to the Main Menu." },

			// Movies & Credits Menu (ra2.csf STT:OptionsButton* + OpenRA2)
			{ "EXTRAS_MENU:REPLAYS_BUTTON", "Watch recorded game replays." },
			{ "EXTRAS_MENU:MUSIC_BUTTON", "Listen to the Red Alert 2 soundtrack." },
			{ "EXTRAS_MENU:CREDITS_BUTTON", "Meet your friends at Westwood Studios!" },
			{ "EXTRAS_MENU:MAP_EDITOR_BUTTON", "Create or edit custom battlefields." },
			{ "EXTRAS_MENU:ASSETBROWSER_BUTTON", "Browse game sprites, models, sounds, and videos." },
			{ "EXTRAS_MENU:BACK_BUTTON", "Return to the Main Menu." },

			// Map Editor Menu (OpenRA2)
			{ "MAP_EDITOR_MENU:NEW_MAP_BUTTON", "Create a new custom battlefield." },
			{ "MAP_EDITOR_MENU:LOAD_MAP_BUTTON", "Load an existing battlefield into the Map Editor." },
			{ "MAP_EDITOR_MENU:BACK_BUTTON", "Returns to the previous menu." },

			// Options Menu (ra2.csf STT:MainOpt* / STT:Keyboard* + OpenRA2)
			{ "RA2_MAIN_SETTINGS_PANEL:DISPLAY_PANEL", "Changes your screen resolution and display preferences." },
			{ "RA2_MAIN_SETTINGS_PANEL:AUDIO_PANEL", "Enables you to modify your sound options." },
			{ "RA2_MAIN_SETTINGS_PANEL:INPUT_PANEL", "Enables you to modify the game settings." },
			{ "RA2_MAIN_SETTINGS_PANEL:HOTKEYS_PANEL", "Customize your keyboard game commands." },
			{ "RA2_MAIN_SETTINGS_PANEL:ADVANCED_PANEL", "Configure network, update, and advanced options." },
			{ "RA2_MAIN_SETTINGS_PANEL:RESET_BUTTON", "Resets the current options panel to default settings." },
			{ "RA2_MAIN_SETTINGS_PANEL:BACK_BUTTON", "Return to the Main Menu." },
			{ "RA2_MAIN_SETTINGS_PANEL:PLAYERNAME", "Enter your name here." },
			{ "RA2_MAIN_SETTINGS_PANEL:PLAYERCOLOR", "Select which color you prefer to be in the game." },
			{ "RA2_MAIN_SETTINGS_PANEL:BATTLEFIELD_CAMERA_DROPDOWN", "Controls the battlefield camera zoom level." },
			{ "RA2_MAIN_SETTINGS_PANEL:TARGET_LINES_DROPDOWN", "Show targeting lines for unit movement and attack." },
			{ "RA2_MAIN_SETTINGS_PANEL:UI_SCALE_DROPDOWN", "Adjust the scale of the user interface." },
			{ "RA2_MAIN_SETTINGS_PANEL:STATUS_BAR_DROPDOWN", "Controls when unit and structure health bars are displayed." },
			{ "RA2_MAIN_SETTINGS_PANEL:CURSORDOUBLE_CHECKBOX", "Doubles the size of the in-game mouse cursor." },
			{ "RA2_MAIN_SETTINGS_PANEL:PLAYER_STANCE_COLORS_CHECKBOX", "Color minimap and health bars by ally, enemy, or neutral stance." },
			{ "RA2_MAIN_SETTINGS_PANEL:UI_FEEDBACK_CHECKBOX", "Show help descriptions and notifications for UI events." },
			{ "RA2_MAIN_SETTINGS_PANEL:TRANSIENTS_CHECKBOX", "Show notifications for in-game battlefield events." },
			{ "RA2_MAIN_SETTINGS_PANEL:PAUSE_SHELLMAP_CHECKBOX", "Pause the animated background map on the menu." },
			{ "RA2_MAIN_SETTINGS_PANEL:HIDE_REPLAY_CHAT_CHECKBOX", "Hide player chat messages when watching replays." },
			{ "RA2_MAIN_SETTINGS_PANEL:MODE_DROPDOWN", "Choose between fullscreen and windowed display modes." },
			{ "RA2_MAIN_SETTINGS_PANEL:WINDOW_WIDTH", "Pick a screen resolution for your game." },
			{ "RA2_MAIN_SETTINGS_PANEL:WINDOW_HEIGHT", "Pick a screen resolution for your game." },
			{ "RA2_MAIN_SETTINGS_PANEL:DISPLAY_SELECTION_DROPDOWN", "Select which display monitor runs the game." },
			{ "RA2_MAIN_SETTINGS_PANEL:FRAME_LIMIT_CHECKBOX", "Limit the maximum rendered frames per second." },
			{ "RA2_MAIN_SETTINGS_PANEL:FRAME_LIMIT_SLIDER", "Controls the maximum frame rate limit." },
			{ "RA2_MAIN_SETTINGS_PANEL:VSYNC_CHECKBOX", "Synchronize rendering with your monitor refresh rate." },
			{ "RA2_MAIN_SETTINGS_PANEL:FRAME_LIMIT_GAMESPEED_CHECKBOX", "Lock the frame rate to the game simulation tick rate." },
			{ "RA2_MAIN_SETTINGS_PANEL:GL_PROFILE_DROPDOWN", "Select the OpenGL rendering profile." },
			{ "RA2_MAIN_SETTINGS_PANEL:HD_VOXELS_DROPDOWN", "Render voxel units at 2x resolution for sharper details (Off by default)." },
			{ "RA2_MAIN_SETTINGS_PANEL:CASH_TICKS", "Play sound effects when credits increase or decrease." },
			{ "RA2_MAIN_SETTINGS_PANEL:MUTE_SOUND", "Mute or unmute all game audio." },
			{ "RA2_MAIN_SETTINGS_PANEL:MUTE_BACKGROUND_MUSIC", "Mute menu background music when no track is playing." },
			{ "RA2_MAIN_SETTINGS_PANEL:SOUND_VOLUME", "Controls the sound effects volume level." },
			{ "RA2_MAIN_SETTINGS_PANEL:MUSIC_VOLUME", "Controls the music volume level." },
			{ "RA2_MAIN_SETTINGS_PANEL:VIDEO_VOLUME", "Controls the briefing and cutscene video volume level." },
			{ "RA2_MAIN_SETTINGS_PANEL:AUDIO_DEVICE", "Select the audio output device." },
			{ "RA2_MAIN_SETTINGS_PANEL:MOUSE_CONTROL_DROPDOWN", "Choose between Classic Red Alert 2 and Modern mouse controls." },
			{ "RA2_MAIN_SETTINGS_PANEL:ZOOM_MODIFIER", "Select the key held with the scroll wheel to zoom." },
			{ "RA2_MAIN_SETTINGS_PANEL:EDGESCROLL_CHECKBOX", "Pan the battlefield by moving the cursor to the screen edge." },
			{ "RA2_MAIN_SETTINGS_PANEL:ALTERNATE_SCROLL_CHECKBOX", "Swap the mouse button used to pan the battlefield." },
			{ "RA2_MAIN_SETTINGS_PANEL:LOCKMOUSE_CHECKBOX", "Keep the mouse cursor confined inside the game window." },
			{ "RA2_MAIN_SETTINGS_PANEL:MOUSE_SCROLL_TYPE_DROPDOWN", "Select how mouse drag panning behaves on the battlefield." },
			{ "RA2_MAIN_SETTINGS_PANEL:SCROLLSPEED_SLIDER", "Controls the scroll speed of the mouse." },
			{ "RA2_MAIN_SETTINGS_PANEL:ZOOMSPEED_SLIDER", "Controls how quickly the battlefield camera zooms." },
			{ "RA2_MAIN_SETTINGS_PANEL:UI_SCROLLSPEED_SLIDER", "Controls the scroll speed of menus and lists." },
			{ "RA2_MAIN_SETTINGS_PANEL:FILTER_INPUT", "Filter keyboard commands by name." },
			{ "RA2_MAIN_SETTINGS_PANEL:CONTEXT_DROPDOWN", "Pick a category of keyboard command." },
			{ "RA2_MAIN_SETTINGS_PANEL:HOTKEY_LIST", "Available commands for the current category." },
			{ "RA2_MAIN_SETTINGS_PANEL:HOTKEY", "Displays the current Hotkey for this command." },
			{ "RA2_MAIN_SETTINGS_PANEL:HOTKEY_ENTRY", "Enter your new command Hotkey here." },
			{ "RA2_MAIN_SETTINGS_PANEL:OVERRIDE_HOTKEY_BUTTON", "Assigns your chosen Hotkey command." },
			{ "RA2_MAIN_SETTINGS_PANEL:CLEAR_HOTKEY_BUTTON", "Unbind the selected keyboard command." },
			{ "RA2_MAIN_SETTINGS_PANEL:RESET_HOTKEY_BUTTON", "Reset the selected Hotkey to its default key." },
			{ "RA2_MAIN_SETTINGS_PANEL:NAT_DISCOVERY", "Automatically configure UPnP/NAT-PMP port forwarding." },
			{ "RA2_MAIN_SETTINGS_PANEL:FETCH_NEWS_CHECKBOX", "Check for OpenRA community news announcements." },
			{ "RA2_MAIN_SETTINGS_PANEL:PERFGRAPH_CHECKBOX", "Display the real-time frame performance graph." },
			{ "RA2_MAIN_SETTINGS_PANEL:CHECK_VERSION_CHECKBOX", "Automatically check for newer game versions." },
			{ "RA2_MAIN_SETTINGS_PANEL:PERFTEXT_CHECKBOX", "Display frame rate and timing statistics on screen." },
			{ "RA2_MAIN_SETTINGS_PANEL:SENDSYSINFO_CHECKBOX", "Send anonymous system info to help future development." },
			{ "RA2_MAIN_SETTINGS_PANEL:BOTDEBUG_CHECKBOX", "Display AI bot debug messages during gameplay." },
			{ "RA2_MAIN_SETTINGS_PANEL:CHECKBOTSYNC_CHECKBOX", "Verify multiplayer synchronization around AI bot logic." },
			{ "RA2_MAIN_SETTINGS_PANEL:LUADEBUG_CHECKBOX", "Display map script debug messages." },
			{ "RA2_MAIN_SETTINGS_PANEL:CHECKUNSYNCED_CHECKBOX", "Verify synchronization around unsynced game code." },
			{ "RA2_MAIN_SETTINGS_PANEL:REPLAY_COMMANDS_CHECKBOX", "Allow debug commands during replay playback." },
			{ "RA2_MAIN_SETTINGS_PANEL:PERFLOGGING_CHECKBOX", "Log per-tick simulation performance data." },

			// Replays (OpenRA2 + ra2.csf)
			{ "REPLAYBROWSER_PANEL:WATCH_BUTTON", "Watch the selected game replay." },
			{ "REPLAYBROWSER_PANEL:MNG_RENSEL_BUTTON", "Rename the selected replay file." },
			{ "REPLAYBROWSER_PANEL:MNG_DELSEL_BUTTON", "Delete the selected replay file." },
			{ "REPLAYBROWSER_PANEL:MNG_DELALL_BUTTON", "Delete all currently listed replays." },
			{ "REPLAYBROWSER_PANEL:CANCEL_BUTTON", "Returns to the previous menu." },
			{ "REPLAYBROWSER_PANEL:REPLAY_LIST", "Click on the replay you'd like to watch." },
			{ "REPLAYBROWSER_PANEL:PLAYER_LIST", "Players participating in the selected replay." },
			{ "REPLAYBROWSER_PANEL:MAP_PREVIEW_ROOT", "Satellite view of the selected replay's battlefield." },
			{ "REPLAYBROWSER_PANEL:FLT_GAMETYPE_DROPDOWNBUTTON", "Filter replays by single player or multiplayer." },
			{ "REPLAYBROWSER_PANEL:FLT_DATE_DROPDOWNBUTTON", "Filter replays by when the match was played." },
			{ "REPLAYBROWSER_PANEL:FLT_DURATION_DROPDOWNBUTTON", "Filter replays by match duration." },
			{ "REPLAYBROWSER_PANEL:FLT_MAPNAME_DROPDOWNBUTTON", "Filter replays by battlefield name." },
			{ "REPLAYBROWSER_PANEL:FLT_PLAYER_DROPDOWNBUTTON", "Filter replays by participating player." },
			{ "REPLAYBROWSER_PANEL:FLT_OUTCOME_DROPDOWNBUTTON", "Filter replays by victory or defeat outcome." },
			{ "REPLAYBROWSER_PANEL:FLT_FACTION_DROPDOWNBUTTON", "Filter replays by player nationality." },
			{ "REPLAYBROWSER_PANEL:FLT_RESET_BUTTON", "Reset all replay filters to default." },

			// Music (ra2.csf STT:SoundOpt*)
			{ "MUSIC_PANEL:MUSIC_LIST", "Lists the available music tracks." },
			{ "MUSIC_PANEL:BUTTON_PREV", "Play the previous music track." },
			{ "MUSIC_PANEL:BUTTON_PLAY", "Play a music track." },
			{ "MUSIC_PANEL:BUTTON_PAUSE", "Pause the current music track." },
			{ "MUSIC_PANEL:BUTTON_STOP", "Stop a music track." },
			{ "MUSIC_PANEL:BUTTON_NEXT", "Play the next music track." },
			{ "MUSIC_PANEL:MUSIC_SLIDER", "Controls the music volume level." },
			{ "MUSIC_PANEL:SHUFFLE", "Shuffle the order of the music tracks that play." },
			{ "MUSIC_PANEL:REPEAT", "Repeat a single music track." },
			{ "MUSIC_PANEL:BACK_BUTTON", "Return to the previous screen." },

			// Credits (ra2.csf + OpenRA2)
			{ "CREDITS_PANEL:MOD_TAB", "View Red Alert 2 mod credits." },
			{ "CREDITS_PANEL:ENGINE_TAB", "View OpenRA engine credits." },
			{ "CREDITS_PANEL:CREDITS_DISPLAY", "Meet your friends at Westwood Studios and the OpenRA team!" },
			{ "CREDITS_PANEL:BACK_BUTTON", "Return to the previous screen." },

			// Asset Browser (OpenRA2)
			{ "ASSETBROWSER_PANEL:SOURCE_SELECTOR", "Select which archive or folder to inspect." },
			{ "ASSETBROWSER_PANEL:ASSET_TYPES_DROPDOWN", "Filter which asset file types are listed." },
			{ "ASSETBROWSER_PANEL:FILENAME_INPUT", "Filter assets by filename." },
			{ "ASSETBROWSER_PANEL:ASSET_LIST", "Click an asset to preview or play it." },
			{ "ASSETBROWSER_PANEL:SPRITE_SCALE_SLIDER", "Adjust the sprite preview zoom scale." },
			{ "ASSETBROWSER_PANEL:MODEL_SCALE_SLIDER", "Adjust the voxel model preview zoom scale." },
			{ "ASSETBROWSER_PANEL:PALETTE_SELECTOR", "Select the color palette used to render the asset." },
			{ "ASSETBROWSER_PANEL:COLOR", "Select the player remap color for the preview." },
			{ "ASSETBROWSER_PANEL:BUTTON_PREV", "Step to the previous animation frame." },
			{ "ASSETBROWSER_PANEL:BUTTON_PLAY", "Play the selected animation, sound, or video." },
			{ "ASSETBROWSER_PANEL:BUTTON_PAUSE", "Pause playback." },
			{ "ASSETBROWSER_PANEL:BUTTON_STOP", "Stop playback and reset to the beginning." },
			{ "ASSETBROWSER_PANEL:BUTTON_NEXT", "Step to the next animation frame." },
			{ "ASSETBROWSER_PANEL:FRAME_SLIDER", "Scrub through animation frames." },
			{ "ASSETBROWSER_PANEL:ROLL_SLIDER", "Rotate the 3D voxel model roll angle." },
			{ "ASSETBROWSER_PANEL:PITCH_SLIDER", "Rotate the 3D voxel model pitch angle." },
			{ "ASSETBROWSER_PANEL:YAW_SLIDER", "Rotate the 3D voxel model yaw angle." },
			{ "ASSETBROWSER_PANEL:CLOSE_BUTTON", "Return to the previous screen." },

			// New Map / Save Map / Load Map (ra2.csf STT:Generate* / STT:MsnSave* + OpenRA2)
			{ "NEW_MAP_BG:TILESET", "Select the theater and terrain tileset for this battlefield." },
			{ "NEW_MAP_BG:WIDTH", "Choose the width of the battlefield." },
			{ "NEW_MAP_BG:HEIGHT", "Choose the height of the battlefield." },
			{ "NEW_MAP_BG:CREATE_BUTTON", "Create a new battlefield with these dimensions." },
			{ "NEW_MAP_BG:CANCEL_BUTTON", "Returns to the previous menu." },
			{ "SAVE_MAP_PANEL:TITLE", "Name your saved battlefield." },
			{ "SAVE_MAP_PANEL:AUTHOR", "Enter the creator name for this battlefield." },
			{ "SAVE_MAP_PANEL:VISIBILITY_DROPDOWN", "Select where this battlefield can be played." },
			{ "SAVE_MAP_PANEL:DIRECTORY_DROPDOWN", "Select the folder where the battlefield will be saved." },
			{ "SAVE_MAP_PANEL:FILENAME", "Enter the filename for this battlefield." },
			{ "SAVE_MAP_PANEL:TYPE_DROPDOWN", "Select the map file format." },
			{ "SAVE_MAP_PANEL:SAVE_BUTTON", "Saves this battlefield." },
			{ "SAVE_MAP_PANEL:BACK_BUTTON", "Returns to the previous Menu." },
			{ "MAPCHOOSER_PANEL:SYSTEM_MAPS_TAB_BUTTON", "Browse official battlefields included with the game." },
			{ "MAPCHOOSER_PANEL:USER_MAPS_TAB_BUTTON", "Browse custom battlefields you have created or downloaded." },
			{ "MAPCHOOSER_PANEL:RANDOMMAP_BUTTON", "Select a random battlefield." },
			{ "MAPCHOOSER_PANEL:DELETE_MAP_BUTTON", "Deletes a saved battlefield." },
			{ "MAPCHOOSER_PANEL:DELETE_ALL_MAPS_BUTTON", "Delete all custom battlefields in this list." },
			{ "MAPCHOOSER_PANEL:BUTTON_OK", "Loads a previously generated battlefield." },
			{ "MAPCHOOSER_PANEL:BUTTON_CANCEL", "Returns to the previous menu." },
			{ "MAPCHOOSER_PANEL:MAPFILTER_INPUT", "Filter battlefields by name." },
			{ "MAPCHOOSER_PANEL:GAMEMODE_FILTER", "Filter battlefields by game type." },
			{ "MAPCHOOSER_PANEL:ORDERBY", "Change how battlefields are sorted." },
			{ "MAPCHOOSER_PANEL:MAP_TAB_PANES", "Fight on one of these battlefields." },

			// New Campaign (ra2.csf STT:Campaign*)
			{ "MISSIONBROWSER_PANEL:MISSION_LIST", "Click on the mission you'd like to play." },
			{ "MISSIONBROWSER_PANEL:DIFFICULTY_DROPDOWNBUTTON", "Selects the difficulty level of the campaign." },
			{ "MISSIONBROWSER_PANEL:GAMESPEED_DROPDOWNBUTTON", "Controls unit speed and build times." },
			{ "MISSIONBROWSER_PANEL:STARTGAME_BUTTON", "Loads the selected mission." },
			{ "MISSIONBROWSER_PANEL:START_BRIEFING_VIDEO_BUTTON", "Replay Story Campaign movies." },
			{ "MISSIONBROWSER_PANEL:STOP_BRIEFING_VIDEO_BUTTON", "Stop the mission briefing video." },
			{ "MISSIONBROWSER_PANEL:START_INFO_VIDEO_BUTTON", "Watch the mission information video." },
			{ "MISSIONBROWSER_PANEL:STOP_INFO_VIDEO_BUTTON", "Stop the mission information video." },
			{ "MISSIONBROWSER_PANEL:BACK_BUTTON", "Return to the Single Player Menu." },

			// Load Saved Game (ra2.csf STT:Load* / STT:IGSingleOpt*)
			{ "GAMESAVE_BROWSER_PANEL:GAME_LIST", "Lists the games available for loading." },
			{ "GAMESAVE_BROWSER_PANEL:LOAD_BUTTON", "Loads the selected saved game." },
			{ "GAMESAVE_BROWSER_PANEL:SAVE_BUTTON", "Saves this mission." },
			{ "GAMESAVE_BROWSER_PANEL:RENAME_BUTTON", "Rename the selected saved game." },
			{ "GAMESAVE_BROWSER_PANEL:DELETE_BUTTON", "Use this to delete saved missions." },
			{ "GAMESAVE_BROWSER_PANEL:DELETE_ALL_BUTTON", "Delete all saved games." },
			{ "GAMESAVE_BROWSER_PANEL:CANCEL_BUTTON", "Returns to the previous menu." },

			// Confirmation & Exit Dialogs
			{ "RA2_EXIT_GAME_PROMPT:CONFIRM_BUTTON", "Quit Red Alert 2." },
			{ "RA2_EXIT_GAME_PROMPT:CANCEL_BUTTON", "Return to the Main Menu." },
			{ "TWOBUTTON_PROMPT:CONFIRM_BUTTON", "Accept and continue." },
			{ "TWOBUTTON_PROMPT:CANCEL_BUTTON", "Cancel and return to the previous screen." },
			{ "THREEBUTTON_PROMPT:CONFIRM_BUTTON", "Accept and continue." },
			{ "THREEBUTTON_PROMPT:OTHER_BUTTON", "Choose alternate option." },
			{ "THREEBUTTON_PROMPT:CANCEL_BUTTON", "Cancel and return to the previous screen." },
			{ "TEXT_INPUT_PROMPT:INPUT_TEXT", "Enter a new name here." },
			{ "TEXT_INPUT_PROMPT:ACCEPT_BUTTON", "Accept the entered name." },
			{ "TEXT_INPUT_PROMPT:CANCEL_BUTTON", "Cancel and return to the previous screen." }
		};

		[TranslationReference]
		const string ExitPromptText = "dialog-ra2-exit-game.prompt";

		[TranslationReference]
		const string ExitConfirmText = "dialog-ra2-exit-game.confirm";

		[TranslationReference]
		const string ExitCancelText = "button-cancel";

		readonly ModData modData;
		readonly RA2MenuTransitionWidget transition;
		MenuType shownMenu = MenuType.None;
		Widget lastPopup;
		readonly Dictionary<ScrollPanelWidget, (Widget First, int Count)> styledLists = new();
		bool disposed;

		protected override string SettingsWindow => "RA2_MAIN_SETTINGS_PANEL";

		MenuType VisibleMenu => Ui.CurrentWindow() == null &&
			(menuType == MenuType.Main || menuType == MenuType.Singleplayer || menuType == MenuType.Extras || menuType == MenuType.MapEditor)
			? menuType : MenuType.None;

		[ObjectCreator.UseCtor]
		public RA2MainMenuLogic(Widget widget, World world, ModData modData)
			: base(widget, world, modData)
		{
			this.modData = modData;
			transition = widget.Get<RA2MenuTransitionWidget>("ORIGINAL_TRANSITION");
			transition.IsVisible = () => VisibleMenu != MenuType.None;
			transition.SlotHasButton = slot => VisibleMenu switch
			{
				MenuType.MapEditor => slot < 2 || slot == 8,
				MenuType.Singleplayer => slot < 3 || slot == 8,
				MenuType.Extras => slot < 5 || slot == 8,
				_ => slot < 5 || slot == 8
			};
			var mainMenu = widget.Get("MAIN_MENU");
			var mainMenuVisible = mainMenu.IsVisible;
			mainMenu.IsVisible = () => mainMenuVisible() && Ui.CurrentWindow()?.Id != ExitPrompt;
			mainMenu.Get<ButtonWidget>("QUIT_BUTTON").OnClick = OpenExitPrompt;

			foreach (var id in new[] { "MAIN_MENU", "SINGLEPLAYER_MENU", "EXTRAS_MENU", "MAP_EDITOR_MENU" })
			{
				var singleplayer = id == "SINGLEPLAYER_MENU";
				foreach (var child in widget.Get(id).Children)
				{
					if (child is not ButtonWidget button)
						continue;
					var action = button.OnClick;
					button.OnClick = () =>
					{
						if (disposed || transition.Active)
							return;
						transition.Play(false, singleplayer, () =>
						{
							if (disposed)
								return;
							action();
							EnsureCurrentWindowStyled();
							UpdateScreen();
						});
					};
				}
			}
			// Chrome defaults to smoothing; preserve the original menu's one-pixel lettering.
			ChromeProvider.GetImage("ra2-mainmenu", "shell").Sheet.GetTexture().ScaleFilter = TextureScaleFilter.Nearest;
			ChromeProvider.GetPanelImages("ra2-mainmenu-singleplayer")[4].Sheet.GetTexture().ScaleFilter = TextureScaleFilter.Nearest;
			ChromeProvider.GetImage("ra2-menu-panel", "top").Sheet.GetTexture().ScaleFilter = TextureScaleFilter.Nearest;
			ChromeProvider.GetImage("ra2-skirmish", "left").Sheet.GetTexture().ScaleFilter = TextureScaleFilter.Nearest;
			ChromeProvider.GetPanelImages("ra2-exit-dialog")[4].Sheet.GetTexture().ScaleFilter = TextureScaleFilter.Nearest;
			ChromeProvider.GetImage("ra2-exit-shell", "top").Sheet.GetTexture().ScaleFilter = TextureScaleFilter.Nearest;

			var menuHelp = widget.Get<LabelWidget>("MENU_HELP");
			menuHelp.IsVisible = () => VisibleMenu != MenuType.None && !transition.Active;
			menuHelp.GetText = () => GetHoverHelpText(VisibleMenu switch
			{
				MenuType.Main => "MAIN_MENU",
				MenuType.Singleplayer => "SINGLEPLAYER_MENU",
				MenuType.Extras => "EXTRAS_MENU",
				MenuType.MapEditor => "MAP_EDITOR_MENU",
				_ => ""
			});

			// The original main, single-player, extras and editor screens have no profile or graphs.
			foreach (var id in new[] { "PLAYER_PROFILE_CONTAINER", "PERFORMANCE_INFO" })
				widget.Get(id).IsVisible = () => menuType != MenuType.Main && menuType != MenuType.Singleplayer
					&& menuType != MenuType.Extras && menuType != MenuType.MapEditor;
			UpdateScreen();
		}

		void OpenExitPrompt()
		{
			var prompt = Ui.OpenWindow(ExitPrompt);
			prompt.Get<LabelWidget>("PROMPT_TEXT").Text = modData.Manifest.Id == "yr"
				? "Are you sure you want to exit Yuri's Revenge?"
				: TranslationProvider.GetString(ExitPromptText);
			var confirm = prompt.Get<ButtonWidget>("CONFIRM_BUTTON");
			confirm.Text = TranslationProvider.GetString(ExitConfirmText);
			confirm.OnClick = () =>
			{
				Ui.CloseWindow();
				Game.Exit();
			};
			var cancel = prompt.Get<ButtonWidget>("CANCEL_BUTTON");
			cancel.Text = TranslationProvider.GetString(ExitCancelText);
			cancel.OnClick = () =>
			{
				Ui.CloseWindow();
				UpdateScreen();
			};
			var exitShell = prompt.Get("EXIT_SHELL_ROOT");
			exitShell.AddChild(new LabelWidget
			{
				Bounds = new Rectangle(9, 575, 613, 22),
				Font = "YRMenu",
				TextColor = RA2NetworkMenu.TextColor,
				Contrast = false,
				Shadow = false,
				IgnoreMouseOver = true,
				GetText = () => GetHoverHelpText(ExitPrompt)
			});
			prompt.TakeKeyboardFocus();
		}

		static string GetHoverHelpText(string screenId)
		{
			if (string.IsNullOrEmpty(screenId))
				return "";

			for (var hovered = Ui.MouseOverWidget; hovered != null; hovered = hovered.Parent)
			{
				if (screenId == "RA2_MAIN_SETTINGS_PANEL" && hovered is ContainerWidget)
					continue;
				if (!string.IsNullOrEmpty(hovered.Id) && MenuHelpText.TryGetValue(screenId + ":" + hovered.Id, out var text))
					return text;
			}

			return "";
		}

		void EnsureCurrentWindowStyled()
		{
			var window = Ui.CurrentWindow();
			if (window == null)
				return;

			if (window.Id == SettingsWindow)
			{
				if (window.GetOrNull(ShellTransitionId) == null)
					SetupSettings(window);
				return;
			}

			if (window.GetOrNull(ShellTransitionId) != null)
				return;

			switch (window.Id)
			{
				case "REPLAYBROWSER_PANEL":
					SetupReplays(window);
					break;
				case "MUSIC_PANEL":
					SetupMusic(window);
					break;
				case "CREDITS_PANEL":
					SetupCredits(window);
					break;
				case "ASSETBROWSER_PANEL":
					SetupAssetBrowser(window);
					break;
				case "NEW_MAP_BG":
					SetupNewMap(window);
					break;
				case "SAVE_MAP_PANEL":
					SetupSaveMap(window);
					break;
				case "MAPCHOOSER_PANEL":
					SetupMapChooser(window);
					break;
				case "MISSIONBROWSER_PANEL":
					SetupMissions(window);
					break;
				case "GAMESAVE_BROWSER_PANEL":
					SetupGameSaves(window);
					break;
				case "TWOBUTTON_PROMPT":
				case "THREEBUTTON_PROMPT":
				case "TEXT_INPUT_PROMPT":
					SetupPromptDialog(window);
					break;
			}
		}

		static void ReleaseKeyboardFocus()
		{
			if (Ui.KeyboardFocusWidget is HotkeyEntryWidget hotkeyEntry)
				hotkeyEntry.ForceYieldKeyboardFocus();
			else
				Ui.KeyboardFocusWidget?.YieldKeyboardFocus();
		}

		static void StyleSidebarButton(ButtonWidget button, string text = null)
		{
			if (text != null)
			{
				button.Text = text;
				button.GetText = () => text;
			}

			button.Font = "YRMenu";
			button.TextColor = RA2NetworkMenu.TextColor;
			button.TextColorDisabled = SettingsDisabledColor;
			button.Contrast = false;
			button.Shadow = false;
			button.VisualHeight = 0;
			button.LeftMargin = 14;
			button.RightMargin = 2;
			button.Background = "ra2-retail-menu-button";
		}

		static void Reparent(Widget child, Widget newParent, Rectangle bounds)
		{
			if (child.Parent != newParent)
			{
				child.Parent?.Children.Remove(child);
				newParent.AddChild(child);
			}

			child.Bounds = bounds;
		}

		RA2MenuTransitionWidget AttachRA2Shell(
			Widget window,
			string title,
			IReadOnlyList<Widget> contentWidgets,
			IReadOnlyList<(ButtonWidget Button, int Slot, string Text, bool IsTab)> sidebarButtons)
		{
			var resolution = Game.Renderer.Resolution;
			window.Bounds = new Rectangle((resolution.Width - 800) / 2, (resolution.Height - 600) / 2, 800, 600);
			if (window is BackgroundWidget bg)
				bg.Background = "";

			var shellWidgets = new Widget[]
			{
				new ColorBlockWidget(modData)
				{
					Color = Color.Black,
					Bounds = new Rectangle(-window.Bounds.X, -window.Bounds.Y, resolution.Width, resolution.Height)
				},
				new ImageWidget
				{
					ImageCollection = "ra2-skirmish",
					ImageName = "left",
					Bounds = new Rectangle(0, 0, 632, 568),
					IgnoreMouseOver = true
				},
				new ImageWidget
				{
					ImageCollection = "ra2-mainmenu",
					ImageName = "bottom-trim",
					Bounds = new Rectangle(0, 568, 632, 32),
					IgnoreMouseOver = true
				},
				new ImageWidget
				{
					ImageCollection = "ra2-mainmenu",
					ImageName = "extras-sidebar",
					Bounds = new Rectangle(632, 0, 168, 600),
					IgnoreMouseOver = true
				},
				new ImageWidget
				{
					ImageCollection = "ra2-menu-panel",
					ImageName = "top",
					Bounds = new Rectangle(632, 0, 168, 199),
					IgnoreMouseOver = true
				},
				new LabelWidget
				{
					Text = title,
					Font = "YRMenu",
					TextColor = RA2NetworkMenu.TextColor,
					Align = TextAlign.Center,
					Contrast = false,
					Shadow = false,
					Bounds = new Rectangle(644, 0, 144, 36)
				}
			};

			for (var i = 0; i < shellWidgets.Length; i++)
			{
				window.AddChild(shellWidgets[i]);
				window.Children.Remove(shellWidgets[i]);
				window.Children.Insert(i, shellWidgets[i]);
			}

			var buttons = new List<ButtonWidget>(sidebarButtons.Count);
			foreach (var (button, slot, text, _) in sidebarButtons)
			{
				if (button == null)
					continue;
				Reparent(button, window, new Rectangle(632, 199 + slot * 42, 168, 42));
				StyleSidebarButton(button, text);
				buttons.Add(button);
			}

			var shellTransition = new RA2MenuTransitionWidget
			{
				Id = ShellTransitionId,
				Bounds = new Rectangle(0, 0, 800, 600),
				IgnoreMouseOver = true,
				SlotHasButton = slot => buttons.Any(b => b.IsVisible() && b.RenderOrigin.Y - window.RenderOrigin.Y == 199 + slot * 42)
			};

			var helpLabel = new LabelWidget
			{
				Bounds = new Rectangle(9, 575, 613, 22),
				Font = "YRMenu",
				TextColor = RA2NetworkMenu.TextColor,
				Contrast = false,
				Shadow = false,
				IgnoreMouseOver = true,
				GetText = () => GetHoverHelpText(window.Id)
			};
			window.AddChild(helpLabel);

			// Place the transition above all content and reparented sidebar buttons, keeping tooltips on top.
			window.AddChild(shellTransition);
			foreach (var tooltip in window.Children.OfType<TooltipContainerWidget>().ToArray())
			{
				window.Children.Remove(tooltip);
				window.Children.Add(tooltip);
			}

			shellTransition.Initialize(new WidgetArgs());
			helpLabel.IsVisible = () => !shellTransition.Transitioning;

			foreach (var content in contentWidgets)
			{
				if (content == null)
					continue;
				var baseVisible = content.IsVisible;
				content.IsVisible = () => baseVisible() && !shellTransition.Transitioning;
			}

			foreach (var (button, _, _, isTab) in sidebarButtons)
			{
				if (button == null)
					continue;
				var action = button.OnClick;
				button.OnClick = () =>
				{
					if (shellTransition.Active || (isTab && button.IsHighlighted()))
						return;

					ReleaseKeyboardFocus();
					shellTransition.Play(false, false, () =>
					{
						if (Ui.CurrentWindow() != window || button.IsDisabled())
							return;

						action();
						EnsureCurrentWindowStyled();
						if (Ui.CurrentWindow() == window)
							shellTransition.Play(true, false);
					});
				};
			}

			shellTransition.Play(true, false);
			return shellTransition;
		}

		void SetupReplays(Widget window)
		{
			window.Get("TITLE").IsVisible = () => false;

			var watchButton = window.Get<ButtonWidget>("WATCH_BUTTON");
			var renameButton = window.Get<ButtonWidget>("MNG_RENSEL_BUTTON");
			var deleteButton = window.Get<ButtonWidget>("MNG_DELSEL_BUTTON");
			var deleteAllButton = window.Get<ButtonWidget>("MNG_DELALL_BUTTON");
			var cancelButton = window.Get<ButtonWidget>("CANCEL_BUTTON");

			var filterManage = window.Get("FILTER_AND_MANAGE_CONTAINER");
			filterManage.Bounds = new Rectangle(16, 20, 200, 260);
			var filters = filterManage.Get("FILTERS");
			filters.Bounds = new Rectangle(0, 0, 200, 256);
			RA2NetworkMenu.Place(filters, "FILTERS_TITLE", 64, 0, 136, 22);
			var filterRows = new[]
			{
				("FLT_GAMETYPE_DESC", "FLT_GAMETYPE_DROPDOWNBUTTON"),
				("FLT_DATE_DESC", "FLT_DATE_DROPDOWNBUTTON"),
				("FLT_DURATION_DESC", "FLT_DURATION_DROPDOWNBUTTON"),
				("FLT_MAPNAME_DESC", "FLT_MAPNAME_DROPDOWNBUTTON"),
				("FLT_PLAYER_DESC", "FLT_PLAYER_DROPDOWNBUTTON"),
				("FLT_OUTCOME_DESC", "FLT_OUTCOME_DROPDOWNBUTTON"),
				("FLT_FACTION_DESC", "FLT_FACTION_DROPDOWNBUTTON")
			};
			for (var i = 0; i < filterRows.Length; i++)
			{
				var y = 26 + i * 28;
				RA2NetworkMenu.Place(filters, filterRows[i].Item1, 0, y, 60, 24);
				RA2NetworkMenu.Place(filters, filterRows[i].Item2, 64, y, 136, 24);
			}

			RA2NetworkMenu.Place(filters, "FLT_RESET_BUTTON", 64, 226, 136, 24);
			filterManage.Get("MANAGEMENT").IsVisible = () => false;

			var mapPreviewRoot = window.Get("MAP_PREVIEW_ROOT");
			mapPreviewRoot.Bounds = new Rectangle(24, 282, 184, 152);
			var mapPreview = mapPreviewRoot.Get("MAP_PREVIEW");
			mapPreview.Bounds = new Rectangle(0, 0, 184, 152);
			foreach (var state in mapPreview.Children)
			{
				state.Bounds = new Rectangle(0, 0, 184, 152);
				if (state.GetOrNull<BackgroundWidget>("MAP_BG") is { } mapBg)
				{
					mapBg.Bounds = new Rectangle(0, 0, 184, 108);
					mapBg.Background = "ra2-network-popup";
					RA2NetworkMenu.Place(mapBg, "MAP_PREVIEW", 1, 1, 182, 106);
				}

				RA2NetworkMenu.Place(state, "MAP_TITLE", 0, 110, 184, 20);
				foreach (var id in new[] { "MAP_TYPE", "MAP_STATUS_A", "MAP_STATUS_VALIDATING", "MAP_STATUS_SEARCHING", "MAP_STATUS_ERROR", "MAP_STATUS_DOWNLOADING" })
					RA2NetworkMenu.Place(state, id, 0, 128, 184, 20);
				if (state.GetOrNull("MAP_AUTHOR") is { } author)
					author.IsVisible = () => false;
				if (state.GetOrNull("MAP_STATUS_B") is { } statusB)
					statusB.IsVisible = () => false;
				if (state.GetOrNull("MAP_STATUS_UNAVAILABLE") is { } unavail)
				{
					unavail.Bounds = new Rectangle(0, 128, 184, 24);
					RA2NetworkMenu.Place(unavail, "a", 0, 0, 184, 14);
					if (unavail.GetOrNull("b") is { } b)
						b.IsVisible = () => false;
				}

				foreach (var id in new[] { "MAP_INSTALL", "MAP_RETRY", "MAP_PROGRESSBAR" })
					RA2NetworkMenu.Place(state, id, 0, 128, 184, 22);
			}

			var replayInfo = window.Get("REPLAY_INFO");
			replayInfo.Bounds = new Rectangle(24, 436, 184, 118);
			RA2NetworkMenu.Place(replayInfo, "DURATION", 0, 0, 184, 18);
			var playerList = replayInfo.Get<ScrollPanelWidget>("PLAYER_LIST");
			playerList.Bounds = new Rectangle(0, 20, 184, 96);

			var replayListContainer = window.Get("REPLAY_LIST_CONTAINER");
			replayListContainer.Bounds = new Rectangle(226, 20, 388, 534);
			RA2NetworkMenu.Place(replayListContainer, "REPLAYBROWSER_LABEL_TITLE", 0, 0, 388, 24);
			var replayList = replayListContainer.Get<ScrollPanelWidget>("REPLAY_LIST");
			replayList.Bounds = new Rectangle(0, 26, 388, 508);

			StyleSettings(filterManage);
			StyleSettings(mapPreviewRoot);
			StyleSettings(replayInfo);
			StyleSettings(replayListContainer);

			AttachRA2Shell(
				window,
				"Replays",
				new Widget[] { filterManage, mapPreviewRoot, replayInfo, replayListContainer },
				new[]
				{
					(watchButton, 0, "Watch", false),
					(renameButton, 1, "Rename", false),
					(deleteButton, 2, "Delete", false),
					(deleteAllButton, 3, "Delete All", false),
					(cancelButton, 8, "Back", false)
				});
		}

		void SetupMusic(Widget window)
		{
			var labels = window.Get("LABEL_CONTAINER");
			labels.Bounds = new Rectangle(28, 28, 576, 24);
			RA2NetworkMenu.Place(labels, "TITLE", 4, 0, 120, 24);
			labels.Get<LabelWidget>("TITLE").Align = TextAlign.Left;
			RA2NetworkMenu.Place(labels, "TYPE", 476, 0, 80, 24);
			labels.Get<LabelWidget>("TYPE").Align = TextAlign.Right;

			var musicList = window.Get<ScrollPanelWidget>("MUSIC_LIST");
			musicList.Bounds = new Rectangle(28, 56, 576, 368);
			foreach (var row in musicList.Children)
			{
				row.Bounds = new Rectangle(2, row.Bounds.Y, 548, 25);
				RA2NetworkMenu.Place(row, "TITLE", 8, 0, 466, 25);
				RA2NetworkMenu.Place(row, "LENGTH", 482, 0, 56, 25);
			}

			musicList.Layout.AdjustChildren();

			var noMusic = window.Get("NO_MUSIC_LABEL");
			noMusic.Bounds = new Rectangle(28, 200, 576, 75);
			foreach (var id in new[] { "TITLE", "DESCA", "DESCB" })
				if (noMusic.GetOrNull(id) is { } l)
					l.Bounds = new Rectangle(0, l.Bounds.Y, 576, 25);

			var shuffle = window.Get("SHUFFLE");
			shuffle.Bounds = new Rectangle(28, 438, 120, 20);
			var timeLabel = window.Get("TIME_LABEL");
			timeLabel.Bounds = new Rectangle(216, 436, 200, 24);
			var repeat = window.Get("REPEAT");
			repeat.Bounds = new Rectangle(514, 438, 90, 20);

			var buttons = window.Get("BUTTONS");
			buttons.Bounds = new Rectangle(28, 474, 576, 28);
			RA2NetworkMenu.Place(buttons, "BUTTON_PREV", 0, 0, 26, 26);
			RA2NetworkMenu.Place(buttons, "BUTTON_PLAY", 36, 0, 26, 26);
			RA2NetworkMenu.Place(buttons, "BUTTON_PAUSE", 36, 0, 26, 26);
			RA2NetworkMenu.Place(buttons, "BUTTON_STOP", 72, 0, 26, 26);
			RA2NetworkMenu.Place(buttons, "BUTTON_NEXT", 108, 0, 26, 26);
			RA2NetworkMenu.Place(buttons, "MUSIC_SLIDER", 150, 4, 426, 20);

			var muteLabel = window.Get("MUTE_LABEL");
			muteLabel.Bounds = new Rectangle(28, 514, 576, 24);

			var backButton = window.Get<ButtonWidget>("BACK_BUTTON");
			var content = new Widget[] { labels, musicList, noMusic, shuffle, timeLabel, repeat, buttons, muteLabel };
			foreach (var item in content)
				StyleSettings(item);

			AttachRA2Shell(
				window,
				"Music",
				content,
				new[] { (backButton, 8, "Back", false) });
		}

		void SetupCredits(Widget window)
		{
			window.Get("CREDITS_TITLE").IsVisible = () => false;

			var tabContainer = window.Get("TAB_CONTAINER");
			var modTab = tabContainer.Get<ButtonWidget>("MOD_TAB");
			var engineTab = tabContainer.Get<ButtonWidget>("ENGINE_TAB");
			var backButton = window.Get<ButtonWidget>("BACK_BUTTON");

			var showTabs = tabContainer.IsVisible();
			tabContainer.IsVisible = () => false;
			if (!showTabs)
			{
				modTab.IsVisible = () => false;
				engineTab.IsVisible = () => false;
			}

			var display = window.Get<ScrollPanelWidget>("CREDITS_DISPLAY");
			display.Bounds = new Rectangle(28, 32, 576, 504);
			StyleCreditsLines(display);
			StyleSettings(display);

			var sidebar = new List<(ButtonWidget Button, int Slot, string Text, bool IsTab)>();
			if (showTabs)
			{
				sidebar.Add((modTab, 0, null, true));
				sidebar.Add((engineTab, 1, null, true));
			}

			sidebar.Add((backButton, 8, "Back", false));
			AttachRA2Shell(window, "Credits", new Widget[] { display }, sidebar);
		}

		void SetupAssetBrowser(Widget window)
		{
			window.Get("ASSETBROWSER_TITLE").IsVisible = () => false;

			var closeButton = window.Get<ButtonWidget>("CLOSE_BUTTON");
			var content = window.Children.Where(c =>
				c != closeButton &&
				c is not TooltipContainerWidget &&
				c is not LogicTickerWidget &&
				c.Id != "ASSETBROWSER_TITLE").ToArray();

			RA2NetworkMenu.Place(window, "SOURCE_SELECTOR_DESC", 18, 20, 196, 20);
			RA2NetworkMenu.Place(window, "SOURCE_SELECTOR", 18, 42, 196, 24);
			RA2NetworkMenu.Place(window, "ASSET_TYPES_DROPDOWN", 18, 72, 196, 24);
			RA2NetworkMenu.Place(window, "FILENAME_DESC", 18, 100, 196, 20);
			RA2NetworkMenu.Place(window, "FILENAME_INPUT", 18, 122, 196, 24);
			var assetList = window.Get<ScrollPanelWidget>("ASSET_LIST");
			assetList.Bounds = new Rectangle(18, 152, 196, 392);

			RA2NetworkMenu.Place(window, "SPRITE_SCALE", 224, 24, 48, 24);
			RA2NetworkMenu.Place(window, "SPRITE_SCALE_SLIDER", 274, 26, 110, 20);
			RA2NetworkMenu.Place(window, "MODEL_SCALE", 224, 24, 48, 24);
			RA2NetworkMenu.Place(window, "MODEL_SCALE_SLIDER", 274, 26, 110, 20);
			RA2NetworkMenu.Place(window, "COLOR", 534, 24, 80, 24);
			RA2NetworkMenu.Place(window, "PALETTE_DESC", 224, 54, 62, 24);
			if (window.GetOrNull<LabelWidget>("PALETTE_DESC") is { } palDesc)
				palDesc.Align = TextAlign.Left;
			RA2NetworkMenu.Place(window, "PALETTE_SELECTOR", 290, 54, 324, 24);

			var spriteBg = window.Get<BackgroundWidget>("SPRITE_BG");
			spriteBg.Bounds = new Rectangle(224, 84, 390, 424);
			spriteBg.Background = "ra2-network-popup";
			foreach (var child in spriteBg.Children)
				child.Bounds = new Rectangle(0, 0, 390, 424);

			if (window.GetOrNull("FRAME_SELECTOR") is { } frameSelector)
			{
				frameSelector.Bounds = new Rectangle(224, 516, 390, 28);
				RA2NetworkMenu.Place(frameSelector, "BUTTON_PREV", 0, 0, 26, 26);
				RA2NetworkMenu.Place(frameSelector, "BUTTON_PLAY", 32, 0, 26, 26);
				RA2NetworkMenu.Place(frameSelector, "BUTTON_PAUSE", 32, 0, 26, 26);
				RA2NetworkMenu.Place(frameSelector, "BUTTON_STOP", 64, 0, 26, 26);
				RA2NetworkMenu.Place(frameSelector, "BUTTON_NEXT", 96, 0, 26, 26);
				RA2NetworkMenu.Place(frameSelector, "FRAME_SLIDER", 128, 4, 178, 20);
				RA2NetworkMenu.Place(frameSelector, "FRAME_COUNT", 310, 2, 80, 24);
			}

			if (window.GetOrNull("VOXEL_SELECTOR") is { } voxelSelector)
			{
				voxelSelector.Bounds = new Rectangle(224, 516, 390, 28);
				RA2NetworkMenu.Place(voxelSelector, "ROLL", 0, 2, 34, 24);
				RA2NetworkMenu.Place(voxelSelector, "ROLL_SLIDER", 34, 4, 90, 20);
				RA2NetworkMenu.Place(voxelSelector, "PITCH", 130, 2, 38, 24);
				RA2NetworkMenu.Place(voxelSelector, "PITCH_SLIDER", 168, 4, 90, 20);
				RA2NetworkMenu.Place(voxelSelector, "YAW", 264, 2, 34, 24);
				RA2NetworkMenu.Place(voxelSelector, "YAW_SLIDER", 298, 4, 90, 20);
			}

			foreach (var item in content)
				StyleSettings(item);
			StyleAssetRows(assetList);

			AttachRA2Shell(
				window,
				"Asset Browser",
				content,
				new[] { (closeButton, 8, "Back", false) });
		}

		void SetupNewMap(Widget window)
		{
			window.Get("LABEL_TITLE").IsVisible = () => false;

			var createButton = window.Get<ButtonWidget>("CREATE_BUTTON");
			var cancelButton = window.Get<ButtonWidget>("CANCEL_BUTTON");
			var content = window.Children.Where(c => c != createButton && c != cancelButton && c.Id != "LABEL_TITLE").ToArray();

			RA2NetworkMenu.Place(window, "TILESET_LABEL", 110, 180, 110, 25);
			RA2NetworkMenu.Place(window, "TILESET", 230, 180, 230, 25);
			RA2NetworkMenu.Place(window, "WIDTH_LABEL", 110, 225, 110, 25);
			RA2NetworkMenu.Place(window, "WIDTH", 230, 225, 70, 25);
			RA2NetworkMenu.Place(window, "HEIGHT_LABEL", 310, 225, 75, 25);
			RA2NetworkMenu.Place(window, "HEIGHT", 390, 225, 70, 25);

			foreach (var item in content)
				StyleSettings(item);

			AttachRA2Shell(
				window,
				"New Map",
				content,
				new[]
				{
					(createButton, 0, "Create", false),
					(cancelButton, 8, "Back", false)
				});
		}

		void SetupSaveMap(Widget window)
		{
			window.Get("LABEL_TITLE").IsVisible = () => false;

			var saveButton = window.Get<ButtonWidget>("SAVE_BUTTON");
			var backButton = window.Get<ButtonWidget>("BACK_BUTTON");
			var content = window.Children.Where(c => c != saveButton && c != backButton && c.Id != "LABEL_TITLE").ToArray();

			RA2NetworkMenu.Place(window, "TITLE_LABEL", 90, 130, 110, 25);
			RA2NetworkMenu.Place(window, "TITLE", 210, 130, 280, 25);
			RA2NetworkMenu.Place(window, "AUTHOR_LABEL", 90, 170, 110, 25);
			RA2NetworkMenu.Place(window, "AUTHOR", 210, 170, 280, 25);
			RA2NetworkMenu.Place(window, "VISIBILITY_LABEL", 90, 210, 110, 25);
			RA2NetworkMenu.Place(window, "VISIBILITY_DROPDOWN", 210, 210, 280, 25);
			RA2NetworkMenu.Place(window, "DIRECTORY_LABEL", 90, 250, 110, 25);
			RA2NetworkMenu.Place(window, "DIRECTORY_DROPDOWN", 210, 250, 280, 25);
			RA2NetworkMenu.Place(window, "FILENAME_LABEL", 90, 290, 110, 25);
			RA2NetworkMenu.Place(window, "FILENAME", 210, 290, 150, 25);
			RA2NetworkMenu.Place(window, "TYPE_DROPDOWN", 370, 290, 120, 25);

			foreach (var item in content)
				StyleSettings(item);

			AttachRA2Shell(
				window,
				"Save Map",
				content,
				new[]
				{
					(saveButton, 0, "Save", false),
					(backButton, 8, "Cancel", false)
				});
		}

		void SetupMapChooser(Widget window)
		{
			window.Get("MAPCHOOSER_TITLE").IsVisible = () => false;

			var systemTab = window.Get<ButtonWidget>("SYSTEM_MAPS_TAB_BUTTON");
			var userTab = window.Get<ButtonWidget>("USER_MAPS_TAB_BUTTON");
			var randomButton = window.GetOrNull<ButtonWidget>("RANDOMMAP_BUTTON");
			var deleteButton = window.Get<ButtonWidget>("DELETE_MAP_BUTTON");
			var deleteAllButton = window.Get<ButtonWidget>("DELETE_ALL_MAPS_BUTTON");
			var okButton = window.Get<ButtonWidget>("BUTTON_OK");
			var cancelButton = window.Get<ButtonWidget>("BUTTON_CANCEL");

			var tabPanes = window.Get("MAP_TAB_PANES");
			tabPanes.Bounds = new Rectangle(18, 24, 596, 476);
			foreach (var pane in tabPanes.Children)
			{
				pane.Bounds = new Rectangle(0, 0, 596, 476);
				if (pane.GetOrNull<ScrollPanelWidget>("MAP_LIST") is { } list)
				{
					list.Bounds = new Rectangle(0, 0, 596, 476);
					list.Layout.AdjustChildren();
				}
			}

			var controls = window.Get("FILTER_ORDER_CONTROLS");
			controls.Bounds = new Rectangle(18, 512, 596, 30);
			RA2NetworkMenu.Place(controls, "FILTER_DESC", 0, 0, 42, 24);
			RA2NetworkMenu.Place(controls, "MAPFILTER_INPUT", 44, 0, 128, 24);
			RA2NetworkMenu.Place(controls, "FILTER_DESC_JOINER", 174, 0, 22, 24);
			RA2NetworkMenu.Place(controls, "GAMEMODE_FILTER", 198, 0, 160, 24);
			RA2NetworkMenu.Place(controls, "ORDERBY_LABEL", 362, 0, 74, 24);
			RA2NetworkMenu.Place(controls, "ORDERBY", 440, 0, 156, 24);

			StyleSettings(tabPanes);
			StyleSettings(controls);

			AttachRA2Shell(
				window,
				"Load Map",
				new Widget[] { tabPanes, controls },
				new[]
				{
					(systemTab, 0, "Official Maps", true),
					(userTab, 1, "Custom Maps", true),
					(randomButton, 2, "Random Map", false),
					(deleteButton, 3, "Delete Map", false),
					(deleteAllButton, 4, "Delete All", false),
					(okButton, 7, "Load", false),
					(cancelButton, 8, "Back", false)
				});

			if (controls.GetOrNull<TextFieldWidget>("MAPFILTER_INPUT") is { } filterInput)
			{
				var escAction = filterInput.OnEscKey;
				filterInput.OnEscKey = e =>
				{
					if (string.IsNullOrEmpty(filterInput.Text))
					{
						cancelButton.OnClick();
						return true;
					}

					return escAction(e);
				};
			}
		}

		void SetupMissions(Widget window)
		{
			if (window.GetOrNull("CAMPAIGN_SELECT_ROOT") != null)
				return;

			window.Get("MISSIONBROWSER_TITLE").IsVisible = () => false;

			var startButton = window.Get<ButtonWidget>("STARTGAME_BUTTON");
			var startBriefing = window.Get<ButtonWidget>("START_BRIEFING_VIDEO_BUTTON");
			var stopBriefing = window.Get<ButtonWidget>("STOP_BRIEFING_VIDEO_BUTTON");
			var startInfo = window.Get<ButtonWidget>("START_INFO_VIDEO_BUTTON");
			var stopInfo = window.Get<ButtonWidget>("STOP_INFO_VIDEO_BUTTON");
			var backButton = window.Get<ButtonWidget>("BACK_BUTTON");

			var missionList = window.Get<ScrollPanelWidget>("MISSION_LIST");
			missionList.Bounds = new Rectangle(18, 24, 236, 524);

			var missionInfo = window.Get("MISSION_INFO");
			missionInfo.Bounds = new Rectangle(264, 24, 350, 524);
			if (missionInfo.GetOrNull<BackgroundWidget>("MISSION_BG") is { } missionBg)
			{
				missionBg.Bounds = new Rectangle(0, 0, 350, 210);
				missionBg.Background = "ra2-network-popup";
				RA2NetworkMenu.Place(missionBg, "MISSION_PREVIEW", 1, 1, 348, 208);
			}

			if (missionInfo.GetOrNull<ScrollPanelWidget>("MISSION_DESCRIPTION_PANEL") is { } descPanel)
			{
				descPanel.Bounds = new Rectangle(0, 220, 350, 268);
				if (descPanel.GetOrNull<LabelWidget>("MISSION_DESCRIPTION") is { } desc)
					desc.Bounds = new Rectangle(6, 4, 316, desc.Bounds.Height);
			}

			RA2NetworkMenu.Place(missionInfo, "DIFFICULTY_DESC", 0, 498, 60, 24);
			RA2NetworkMenu.Place(missionInfo, "DIFFICULTY_DROPDOWNBUTTON", 64, 498, 120, 24);
			RA2NetworkMenu.Place(missionInfo, "GAMESPEED_DESC", 188, 498, 52, 24);
			RA2NetworkMenu.Place(missionInfo, "GAMESPEED_DROPDOWNBUTTON", 244, 498, 106, 24);

			var missionBin = window.Get<BackgroundWidget>("MISSION_BIN");
			missionBin.Bounds = new Rectangle(18, 24, 596, 524);
			missionBin.Background = "ra2-network-popup";
			RA2NetworkMenu.Place(missionBin, "MISSION_VIDEO", 1, 1, 594, 522);

			StyleSettings(missionList);
			StyleMissionRows(missionList);
			StyleSettings(missionInfo);

			AttachRA2Shell(
				window,
				"New Campaign",
				new Widget[] { missionList, missionInfo, missionBin },
				new[]
				{
					(startButton, 0, "Play", false),
					(startBriefing, 1, "Watch Briefing", false),
					(stopBriefing, 1, "Stop Briefing", false),
					(startInfo, 2, "Watch Info", false),
					(stopInfo, 2, "Stop Info", false),
					(backButton, 8, "Back", false)
				});
		}

		void SetupGameSaves(Widget window)
		{
			if (window.GetOrNull("LOAD_TITLE") is { } loadTitle)
				loadTitle.IsVisible = () => false;
			if (window.GetOrNull("SAVE_TITLE") is { } saveTitle)
				saveTitle.IsVisible = () => false;

			var loadButton = window.Get<ButtonWidget>("LOAD_BUTTON");
			var saveButton = window.Get<ButtonWidget>("SAVE_BUTTON");
			var renameButton = window.Get<ButtonWidget>("RENAME_BUTTON");
			var deleteButton = window.Get<ButtonWidget>("DELETE_BUTTON");
			var deleteAllButton = window.Get<ButtonWidget>("DELETE_ALL_BUTTON");
			var cancelButton = window.Get<ButtonWidget>("CANCEL_BUTTON");

			var gameList = window.Get<ScrollPanelWidget>("GAME_LIST");
			var saveWidgets = window.Get("SAVE_WIDGETS");
			var isSave = saveButton.IsVisible();
			gameList.Bounds = new Rectangle(24, 28, 584, isSave ? 472 : 516);
			saveWidgets.Bounds = new Rectangle(24, 512, 584, 30);
			RA2NetworkMenu.Place(saveWidgets, "SAVE_TEXTFIELD", 0, 0, 584, 25);

			StyleSettings(gameList);
			StyleGameSaveRows(gameList);
			StyleSettings(saveWidgets);

			AttachRA2Shell(
				window,
				isSave ? "Save Game" : "Load Game",
				new Widget[] { gameList, saveWidgets },
				new[]
				{
					(isSave ? saveButton : loadButton, 0, isSave ? "Save" : "Load", false),
					(renameButton, 1, "Rename", false),
					(deleteButton, 2, "Delete", false),
					(deleteAllButton, 3, "Delete All", false),
					(cancelButton, 8, "Back", false)
				});
		}

		void SetupSettings(Widget settings)
		{
			var panelContainer = settings.Get("PANEL_CONTAINER");
			StyleSettings(panelContainer);

			var settingsTransition = settings.Get<RA2MenuTransitionWidget>("OPTIONS_WARNING");
			settingsTransition.Id = ShellTransitionId;
			var tabButtons = settings.Get("SETTINGS_TAB_CONTAINER").Children.OfType<ButtonWidget>().ToArray();
			var resetButton = settings.Get<ButtonWidget>("RESET_BUTTON");
			var backButton = settings.Get<ButtonWidget>("BACK_BUTTON");
			var sidebarButtons = tabButtons.Append(resetButton).Append(backButton).ToArray();

			settingsTransition.SlotHasButton = slot =>
				sidebarButtons.Any(b => b.IsVisible() && b.RenderOrigin.Y - settings.RenderOrigin.Y == 199 + slot * 42);

			var panelVisible = panelContainer.IsVisible;
			panelContainer.IsVisible = () => panelVisible() && !settingsTransition.Transitioning;

			if (settings.GetOrNull<LabelWidget>("OPTIONS_HELP") is { } optionsHelp)
			{
				optionsHelp.IsVisible = () => !settingsTransition.Transitioning;
				optionsHelp.GetText = () => GetHoverHelpText(SettingsWindow);
			}

			foreach (var tab in tabButtons)
			{
				var tabAction = tab.OnClick;
				tab.OnClick = () =>
				{
					if (settingsTransition.Active || tab.IsHighlighted())
						return;

					ReleaseKeyboardFocus();
					settingsTransition.Play(false, false, () =>
					{
						if (Ui.CurrentWindow() != settings)
							return;

						tabAction();
						settingsTransition.Play(true, false);
					});
				};
			}

			foreach (var sidebarButton in new[] { resetButton, backButton })
			{
				var buttonAction = sidebarButton.OnClick;
				sidebarButton.OnClick = () =>
				{
					if (settingsTransition.Active)
						return;

					ReleaseKeyboardFocus();
					settingsTransition.Play(false, false, () =>
					{
						if (Ui.CurrentWindow() != settings)
							return;

						buttonAction();
						EnsureCurrentWindowStyled();
						if (Ui.CurrentWindow() == settings)
							settingsTransition.Play(true, false);
					});
				};
			}

			settingsTransition.Play(true, false);
		}

		void SetupPromptDialog(Widget window)
		{
			var resolution = Game.Renderer.Resolution;
			window.Bounds = new Rectangle((resolution.Width - 800) / 2, (resolution.Height - 600) / 2, 800, 600);
			if (window is BackgroundWidget bg)
				bg.Background = "";

			var shellWidgets = new List<Widget>
			{
				new ColorBlockWidget(modData)
				{
					Id = ShellTransitionId,
					Color = Color.Black,
					Bounds = new Rectangle(-window.Bounds.X, -window.Bounds.Y, resolution.Width, resolution.Height)
				},
				new ImageWidget
				{
					ImageCollection = "ra2-skirmish",
					ImageName = "left",
					Bounds = new Rectangle(0, 0, 632, 568),
					IgnoreMouseOver = true
				},
				new ImageWidget
				{
					ImageCollection = "ra2-mainmenu",
					ImageName = "bottom-trim",
					Bounds = new Rectangle(0, 568, 632, 32),
					IgnoreMouseOver = true
				},
				new ImageWidget
				{
					ImageCollection = "ra2-exit-shell",
					ImageName = "top",
					Bounds = new Rectangle(632, 0, 168, 199),
					IgnoreMouseOver = true
				}
			};

			for (var slot = 0; slot < 9; slot++)
			{
				shellWidgets.Add(new ImageWidget
				{
					ImageCollection = "ra2-exit-shell",
					ImageName = "slot-track",
					Bounds = new Rectangle(632, 199 + slot * 42, 168, 42),
					IgnoreMouseOver = true
				});
				shellWidgets.Add(new ImageWidget
				{
					ImageCollection = "ra2-exit-shell",
					ImageName = "slot-closed",
					Bounds = new Rectangle(644, 199 + slot * 42, 156, 42),
					IgnoreMouseOver = true
				});
			}

			shellWidgets.Add(new ImageWidget
			{
				ImageCollection = "ra2-menu-panel",
				ImageName = "bottom",
				Bounds = new Rectangle(632, 577, 168, 23),
				IgnoreMouseOver = true
			});
			var dialogBg = new BackgroundWidget
			{
				Background = "ra2-exit-dialog",
				Bounds = new Rectangle(174, 137, 451, 326)
			};
			FieldLoader.LoadField(dialogBg, "ClickThrough", "true");
			shellWidgets.Add(dialogBg);

			for (var i = 0; i < shellWidgets.Count; i++)
			{
				window.AddChild(shellWidgets[i]);
				window.Children.Remove(shellWidgets[i]);
				window.Children.Insert(i, shellWidgets[i]);
			}

			const int DialogX = 174;
			const int DialogY = 137;

			if (window.GetOrNull<LabelWidget>("PROMPT_TITLE") is { } title)
			{
				title.Bounds = new Rectangle(DialogX + 54, DialogY + 42, 342, 24);
				title.Font = "YRMenu";
				title.TextColor = RA2NetworkMenu.TextColor;
				title.Align = TextAlign.Center;
				title.Contrast = false;
				title.Shadow = false;
			}

			var textY = DialogY + 76;
			var promptFont = Game.Renderer.Fonts["YRMenu"];
			foreach (var label in window.Children.OfType<LabelWidget>().Where(l => l.Id == "PROMPT_TEXT"))
			{
				var text = label.GetText?.Invoke() ?? label.Text;
				if (string.IsNullOrEmpty(text))
				{
					label.IsVisible = () => false;
					continue;
				}

				var wrapped = WidgetUtils.WrapText(text, 342, promptFont);
				var lineHeight = Math.Max(22, promptFont.Measure(wrapped).Y + 4);
				label.Bounds = new Rectangle(DialogX + 54, textY, 342, lineHeight);
				label.Font = "YRMenu";
				label.TextColor = RA2NetworkMenu.TextColor;
				label.Align = TextAlign.Center;
				label.VAlign = TextVAlign.Top;
				label.WordWrap = true;
				label.Contrast = false;
				label.Shadow = false;
				textY += lineHeight + 2;
			}

			if (window.GetOrNull<TextFieldWidget>("INPUT_TEXT") is { } input)
			{
				input.Bounds = new Rectangle(DialogX + 54, Math.Max(textY + 14, DialogY + 122), 342, 26);
				input.Font = "YRMenu";
				input.TextColor = RA2NetworkMenu.TextColor;
				input.TextColorDisabled = SettingsDisabledColor;
				input.Background = "ra2-network-input";
			}

			static void StyleDialogButton(ButtonWidget button, Rectangle bounds)
			{
				if (button == null)
					return;
				button.Bounds = bounds;
				button.Background = "ra2-exit-button";
				button.Font = "YRMenu";
				button.TextColor = RA2NetworkMenu.TextColor;
				button.TextColorDisabled = SettingsDisabledColor;
				button.Contrast = false;
				button.Shadow = false;
				button.VisualHeight = 0;
			}

			StyleDialogButton(window.GetOrNull<ButtonWidget>("CONFIRM_BUTTON") ?? window.GetOrNull<ButtonWidget>("ACCEPT_BUTTON"),
				new Rectangle(DialogX + 311, DialogY + 252, 126, 25));
			StyleDialogButton(window.GetOrNull<ButtonWidget>("CANCEL_BUTTON"),
				new Rectangle(DialogX + 311, DialogY + 284, 126, 25));
			StyleDialogButton(window.GetOrNull<ButtonWidget>("OTHER_BUTTON"),
				new Rectangle(DialogX + 175, DialogY + 284, 126, 25));

			window.AddChild(new LabelWidget
			{
				Bounds = new Rectangle(9, 575, 613, 22),
				Font = "YRMenu",
				TextColor = RA2NetworkMenu.TextColor,
				Contrast = false,
				Shadow = false,
				IgnoreMouseOver = true,
				GetText = () => GetHoverHelpText(window.Id)
			});
		}

		static void StyleCreditsLines(ScrollPanelWidget display)
		{
			foreach (var child in display.Children)
			{
				if (child is LabelWidget line)
					line.Bounds = new Rectangle(8, line.Bounds.Y, 540, line.Bounds.Height);
			}

			display.Layout.AdjustChildren();
		}

		static void StyleAssetRows(ScrollPanelWidget assetList)
		{
			foreach (var row in assetList.Children)
			{
				row.Bounds = new Rectangle(2, row.Bounds.Y, 170, 25);
				RA2NetworkMenu.Place(row, "TITLE", 8, 0, 154, 25);
			}

			assetList.Layout.AdjustChildren();
		}

		static void StyleReplayRows(ScrollPanelWidget replayList)
		{
			foreach (var row in replayList.Children)
			{
				row.Bounds = new Rectangle(2, row.Bounds.Y, 360, 25);
				RA2NetworkMenu.Place(row, "TITLE", 8, 0, 344, 25);
			}

			replayList.Layout.AdjustChildren();
		}

		static void StylePlayerRows(ScrollPanelWidget playerList)
		{
			foreach (var row in playerList.Children)
			{
				var header = row.Bounds.Height < 20;
				row.Bounds = new Rectangle(2, row.Bounds.Y, 158, header ? 16 : 25);
				if (header)
					RA2NetworkMenu.Place(row, "LABEL", 0, 0, 158, 16);
				else
				{
					RA2NetworkMenu.Place(row, "LABEL", 40, 0, 114, 25);
					RA2NetworkMenu.Place(row, "NOFLAG_LABEL", 5, 0, 148, 25);
				}
			}

			playerList.Layout.AdjustChildren();
		}

		static void StyleMissionRows(ScrollPanelWidget missionList)
		{
			foreach (var row in missionList.Children)
			{
				var header = row.Bounds.Height < 20;
				row.Bounds = new Rectangle(2, row.Bounds.Y, 210, header ? 16 : 25);
				if (header)
					RA2NetworkMenu.Place(row, "LABEL", 0, 0, 210, 16);
				else
					RA2NetworkMenu.Place(row, "TITLE", 8, 0, 194, 25);
			}

			missionList.Layout.AdjustChildren();
		}

		static void StyleGameSaveRows(ScrollPanelWidget gameList)
		{
			foreach (var row in gameList.Children)
			{
				row.Bounds = new Rectangle(2, row.Bounds.Y, 556, 25);
				if (row.GetOrNull("DATE") != null)
				{
					RA2NetworkMenu.Place(row, "TITLE", 8, 0, 340, 25);
					RA2NetworkMenu.Place(row, "DATE", 356, 0, 190, 25);
				}
				else
					RA2NetworkMenu.Place(row, "TITLE", 0, 0, 556, 25);
			}

			gameList.Layout.AdjustChildren();
		}

		static void StyleSettings(Widget widget, bool preserveLabelColor = false)
		{
			if (widget is LabelWidget label)
			{
				label.Font = "YRMenu";
				if (!preserveLabelColor && label.Id != "DUPLICATE_NOTICE")
					label.TextColor = RA2NetworkMenu.TextColor;
				label.Contrast = false;
				label.Shadow = false;
				if (label is LabelWithHighlightWidget highlight)
					highlight.HighlightColor = Color.White;
			}
			else if (widget is ScrollItemWidget)
			{
				// Keep ScrollItemWidget's cached panel background intact while styling child labels.
			}
			else if (widget is ButtonWidget button)
			{
				button.Font = "YRMenu";
				button.TextColor = RA2NetworkMenu.TextColor;
				button.TextColorDisabled = SettingsDisabledColor;
				button.Contrast = false;
				button.Shadow = false;
				button.VisualHeight = 0;

				if (button is CheckboxWidget checkbox)
				{
					checkbox.Background = "";
					checkbox.Checkmark = "ra2-skirmish";
					checkbox.GetCheckmark = () => "ra2-skirmish";
				}
				else if (button is DropDownButtonWidget dropdown)
				{
					dropdown.Background = "ra2-network-input";
					FieldLoader.LoadField(dropdown, "Decorations", "ra2-skirmish");
					FieldLoader.LoadField(dropdown, "Separators", "ra2-skirmish");
				}
				else
					button.Background = "ra2-network-input";
			}
			else if (widget is TextFieldWidget field)
			{
				field.Font = "YRMenu";
				field.TextColor = RA2NetworkMenu.TextColor;
				field.TextColorDisabled = SettingsDisabledColor;
				field.Background = "ra2-network-input";
			}
			else if (widget is HotkeyEntryWidget hotkeyEntry)
			{
				hotkeyEntry.Font = "YRMenu";
				hotkeyEntry.TextColor = RA2NetworkMenu.TextColor;
				hotkeyEntry.TextColorDisabled = SettingsDisabledColor;
			}
			else if (widget is SliderWidget slider)
			{
				slider.Track = "ra2-network-input";
				slider.Thumb = "ra2-ingame-thumb";
				slider.TrackHeight = 8;
			}
			else if (widget is ScrollPanelWidget scroll)
			{
				if (scroll.Id == "SETTINGS_SCROLLPANEL")
					scroll.Background = "";
				else if (scroll.Background != "ra2-network-popup")
					scroll.Background = "ra2-network-input";
				scroll.ScrollBarBackground = "ra2-network-input";
			}
			else if (widget is BackgroundWidget background)
			{
				if (background.Id == "SECTION_HEADER")
					background.Background = "";
				else if (background.Id == "HOTKEY_REMAP_BGND")
					background.Background = "ra2-network-input";
			}

			foreach (var child in widget.Children)
				StyleSettings(child, preserveLabelColor);
		}

		void SyncDynamicScrollList(ScrollPanelWidget list, Action<ScrollPanelWidget> afterStyle = null, bool preserveLabelColor = false)
		{
			if (list == null)
				return;

			var first = list.Children.FirstOrDefault();
			var count = list.Children.Count;
			if (styledLists.TryGetValue(list, out var prev) && prev.First == first && prev.Count == count)
				return;

			styledLists[list] = (first, count);
			if (count == 0)
				return;

			StyleSettings(list, preserveLabelColor);
			afterStyle?.Invoke(list);
		}

		void StyleActivePopup()
		{
			var popup = Ui.Root.Children.LastOrDefault(c => c is ScrollPanelWidget) as ScrollPanelWidget;
			if (popup != null && popup != lastPopup)
			{
				popup.Background = "ra2-network-popup";
				popup.ScrollBarBackground = "ra2-network-input";
				popup.ScrollBar = popup.ContentHeight > popup.Bounds.Height ? ScrollBar.Right : ScrollBar.Hidden;
				StyleSettings(popup);
			}

			lastPopup = popup;
		}

		void UpdateScreen()
		{
			var current = VisibleMenu;
			if (shownMenu == current)
				return;
			shownMenu = current;
			if (current == MenuType.None)
				transition.Cancel();
			else
				transition.Play(true, current == MenuType.Singleplayer);
		}

		public override void Tick()
		{
			base.Tick();
			EnsureCurrentWindowStyled();
			UpdateScreen();

			var window = Ui.CurrentWindow();
			if (window != null && window.GetOrNull(ShellTransitionId) != null)
			{
				StyleActivePopup();

				switch (window.Id)
				{
					case "RA2_MAIN_SETTINGS_PANEL":
						SyncDynamicScrollList(window.GetOrNull<ScrollPanelWidget>("HOTKEY_LIST"));
						break;
					case "REPLAYBROWSER_PANEL":
						SyncDynamicScrollList(window.GetOrNull<ScrollPanelWidget>("REPLAY_LIST"), StyleReplayRows);
						SyncDynamicScrollList(window.GetOrNull<ScrollPanelWidget>("PLAYER_LIST"), StylePlayerRows, preserveLabelColor: true);
						break;
					case "CREDITS_PANEL":
						SyncDynamicScrollList(window.GetOrNull<ScrollPanelWidget>("CREDITS_DISPLAY"), StyleCreditsLines);
						break;
					case "ASSETBROWSER_PANEL":
						SyncDynamicScrollList(window.GetOrNull<ScrollPanelWidget>("ASSET_LIST"), StyleAssetRows);
						break;
					case "MAPCHOOSER_PANEL":
						if (window.GetOrNull("MAP_TAB_PANES") is { } panes)
							foreach (var pane in panes.Children)
								SyncDynamicScrollList(pane.GetOrNull<ScrollPanelWidget>("MAP_LIST"));
						break;
					case "MISSIONBROWSER_PANEL":
						SyncDynamicScrollList(window.GetOrNull<ScrollPanelWidget>("MISSION_LIST"), StyleMissionRows);
						break;
					case "GAMESAVE_BROWSER_PANEL":
						SyncDynamicScrollList(window.GetOrNull<ScrollPanelWidget>("GAME_LIST"), StyleGameSaveRows);
						break;
				}
			}
			else
			{
				lastPopup = null;
				if (styledLists.Count > 0)
					styledLists.Clear();
			}
		}

		protected override void Dispose(bool disposing)
		{
			disposed = true;
			base.Dispose(disposing);
		}
	}
}
