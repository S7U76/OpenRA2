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
using OpenRA.Mods.RA2.Campaign;
using OpenRA.Network;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets.Logic
{
	public class RA2IngameMenuLogic : IngameMenuLogic
	{
		static readonly Func<Color> GetYellowColor = () => Color.Yellow;
		static WeakReference<World> lastScoreShownWorld;
		readonly Widget menuWidget;
		readonly World world;
		readonly LabelWidget statusLabel;
		readonly bool isSinglePlayer;
		readonly Color disabledColor;
		readonly Func<Color> getDisabledColor;
		string lastStatusText;

		[ObjectCreator.UseCtor]
		public RA2IngameMenuLogic(Widget widget, ModData modData, World world, Action onExit,
			WorldRenderer worldRenderer, IngameInfoPanel initialPanel, Dictionary<string, MiniYaml> logicArgs)
			: base(widget, modData, world, onExit, worldRenderer, initialPanel, logicArgs)
		{
			menuWidget = widget;
			this.world = world;
			isSinglePlayer = !world.LobbyInfo.GlobalSettings.Dedicated && world.LobbyInfo.NonBotClients.Count() == 1;
			disabledColor = RA2IngameMenuStyle.DisabledColor(world);
			getDisabledColor = () => disabledColor;
			var content = widget.Get("INGAME_MENU");
			statusLabel = content.GetOrNull<LabelWidget>("STATUS_LABEL");
			var buttons = widget.Get("MENU_BUTTONS");
			buttons.Bounds = new Rectangle(Game.Renderer.Resolution.Width - 147, 227, 125, 300);
			var y = 0;
			foreach (var button in buttons.Children.OfType<ButtonWidget>())
			{
				button.Bounds.Y = button.Id == "RESUME" ? Game.Renderer.Resolution.Height - 304 : y;
				if (button.Id != "RESUME")
					y += 25;
			}

			void Open(string id)
			{
				content.IsVisible = () => false;
				Ui.OpenWindow(id, new WidgetArgs
				{
					{ "world", world }, { "worldRenderer", worldRenderer },
					{ "onExit", () => content.IsVisible = () => true }
				});
			}

			var settings = widget.Get<ButtonWidget>("SETTINGS");
			settings.GetText = () => "Game Controls";
			settings.OnClick = () => Open("RA2_GAME_CONTROLS");
			var music = widget.GetOrNull<ButtonWidget>("MUSIC");
			if (music != null)
				music.OnClick = () => Open("RA2_MUSIC_PANEL");
			var resume = widget.Get<ButtonWidget>("RESUME");
			resume.GetText = () => world.IsGameOver ? "Return to Map" : "Resume Mission";

			var abortMenu = content.GetOrNull("ABORT_MENU");
			if (abortMenu != null)
			{
				var showAbortMenu = false;
				var baseButtonsVisible = buttons.IsVisible;
				buttons.IsVisible = () => !showAbortMenu && baseButtonsVisible();
				abortMenu.IsVisible = () => showAbortMenu;

				var quitButton = abortMenu.Get<ButtonWidget>("QUIT_BUTTON");
				var secondButton = abortMenu.Get<ButtonWidget>("SECOND_BUTTON");
				var resumeAbortButton = abortMenu.Get<ButtonWidget>("RESUME_BUTTON");
				var restart = buttons.GetOrNull<ButtonWidget>("RESTART");
				var surrender = buttons.GetOrNull<ButtonWidget>("SURRENDER");
				var abort = buttons.GetOrNull<ButtonWidget>("ABORT_MISSION");

				var leaving = false;
				quitButton.GetText = () => "Quit";
				quitButton.IsDisabled = () => leaving;
				quitButton.OnClick = () =>
				{
					leaving = true;
					OnQuit(world);
				};

				void OnRestart()
				{
					var iop = world.WorldActor.TraitsImplementing<IObjectivesPanel>().FirstOrDefault();
					var exitDelay = iop?.ExitDelay ?? 0;
					var mpe = world.WorldActor.TraitOrDefault<MenuPaletteEffect>();
					Ui.CloseWindow();
					if (mpe != null)
					{
						if (Game.IsCurrentWorld(world))
							mpe.Fade(MenuPaletteEffect.EffectType.Black);
						exitDelay += 40 * mpe.Info.FadeLength;
					}

					Game.RunAfterDelay(exitDelay, Game.RestartGame);
				}

				void OnSurrender()
				{
					if (world.LocalPlayer != null)
						world.IssueOrder(new Order("Surrender", world.LocalPlayer.PlayerActor, false));
					resume.OnClick();
				}

				if (restart != null)
				{
					secondButton.IsVisible = () => true;
					secondButton.GetText = () => "Restart";
					secondButton.IsDisabled = () => leaving;
					secondButton.OnClick = OnRestart;
					restart.OnClick = () => showAbortMenu = true;
				}
				else if (surrender != null)
				{
					secondButton.IsVisible = () => !surrender.IsDisabled();
					secondButton.GetText = () => "Observe";
					secondButton.IsDisabled = () => leaving || surrender.IsDisabled();
					secondButton.OnClick = OnSurrender;
					surrender.OnClick = () => showAbortMenu = true;
				}
				else
					secondButton.IsVisible = () => false;

				resumeAbortButton.GetText = () => "Resume Mission";
				resumeAbortButton.IsDisabled = () => leaving;
				resumeAbortButton.OnClick = () => resume.OnClick();

				if (abort != null)
				{
					var campaign = world.WorldActor.TraitOrDefault<RA2CampaignEngine>();
					MapPreview nextCampaignMap = null;
					if (campaign != null && !string.IsNullOrEmpty(campaign.NextMission))
					{
						nextCampaignMap = modData.MapCache.FirstOrDefault(p =>
							p.Status == MapStatus.Available &&
							System.IO.Path.GetFileName(p.Package.Name).Equals(campaign.NextMission, StringComparison.OrdinalIgnoreCase));
					}

					var baseAbortText = abort.GetText;
					abort.GetText = () =>
					{
						if (campaign != null && world.IsGameOver && world.LocalPlayer?.WinState == WinState.Won)
							return nextCampaignMap != null ? "Next Mission" : "Continue";
						return baseAbortText != null ? baseAbortText() : abort.Text;
					};

					abort.OnClick = () =>
					{
						if (world.IsGameOver)
						{
							leaving = true;
							if (campaign != null && world.LocalPlayer?.WinState == WinState.Won && nextCampaignMap != null)
							{
								var diff = world.LobbyInfo.GlobalSettings.OptionOrDefault("difficulty", "normal");
								var speed = world.LobbyInfo.GlobalSettings.OptionOrDefault("gamespeed", RA2CampaignBrowserLogic.DefaultCampaignGameSpeed);
								var postScoreMovie = campaign.Data?.PostScoreMovie;
								var nextMovies = RA2CampaignVideoHelper.ReadMapBasicMovies(nextCampaignMap);
								Ui.CloseWindow();
								Action launchNext = () =>
								{
									var orders = new List<Order>
									{
										Order.Command($"option difficulty {diff}"),
										Order.Command($"option gamespeed {speed}"),
										Order.Command($"state {Session.ClientState.Ready}")
									};
									Game.RunAfterTick(() => Game.CreateAndStartLocalServer(nextCampaignMap.Uid, orders));
								};

								RA2CampaignVideoHelper.PlayFullscreenMovie(postScoreMovie, () =>
								{
									if (!string.IsNullOrEmpty(nextMovies.Intro) && !string.IsNullOrEmpty(nextMovies.Brief) &&
										!nextMovies.Intro.Equals(nextMovies.Brief, StringComparison.OrdinalIgnoreCase))
									{
										RA2CampaignVideoHelper.PlayFullscreenMovie(nextMovies.Intro, () =>
											RA2CampaignVideoHelper.PlayFullscreenMovie(nextMovies.Brief, launchNext));
									}
									else
									{
										RA2CampaignVideoHelper.PlayFullscreenMovie(nextMovies.PreMissionMovie, launchNext);
									}
								});
								return;
							}

							OnQuit(world);
						}
						else
							showAbortMenu = true;
					};
				}
			}

			RA2IngameMenuStyle.Apply(widget, world);
			Tick();

			// Show the RA2 Campaign Score screen for campaign missions, and the RA2/YR
			// Skirmish/Multiplayer Match Score screen for non-campaign games once on game over.
			// After choosing "Return to Map", pressing ESC opens the regular in-game menu cleanly without re-looping movies/score.
			var alreadyShownForThisWorld = lastScoreShownWorld != null
				&& lastScoreShownWorld.TryGetTarget(out var shownWorld)
				&& ReferenceEquals(shownWorld, world);
			var campaignEngine = world.WorldActor.TraitOrDefault<RA2CampaignEngine>();
			if (world.IsGameOver && !alreadyShownForThisWorld && campaignEngine != null)
			{
				lastScoreShownWorld = new WeakReference<World>(world);
				content.IsVisible = () => false;
				Game.RunAfterTick(() =>
				{
					if (!Game.IsCurrentWorld(world))
						return;

					var player = campaignEngine.HumanPlayer ?? world.LocalPlayer;
					var won = player != null && player.WinState == WinState.Won;
					var endMovie = won ? campaignEngine.Data?.WinMovie : campaignEngine.Data?.LoseMovie;

					RA2CampaignVideoHelper.PlayFullscreenMovie(endMovie, () =>
					{
						if (!Game.IsCurrentWorld(world))
							return;

						Ui.OpenWindow("RA2_CAMPAIGN_SCORE", new WidgetArgs
						{
							{ "world", world },
							{ "onReturnToMap", (Action)(() =>
								{
									Ui.CloseWindow();
									onExit();
								})
							},
							{ "onQuit", (Action)(() => OnQuit(world)) }
						});
					});
				});
			}
			else if (world.IsGameOver && !alreadyShownForThisWorld)
			{
				lastScoreShownWorld = new WeakReference<World>(world);
				content.IsVisible = () => false;
				Game.RunAfterTick(() =>
				{
					if (!Game.IsCurrentWorld(world))
						return;

					Ui.OpenWindow("RA2_MATCH_SCORE", new WidgetArgs
					{
						{ "world", world },
						{ "onReturnToMap", (Action)(() =>
							{
								Ui.CloseWindow();
								onExit();
							})
						},
						{ "onQuit", (Action)(() => OnQuit(world)) }
					});
				});
			}
		}

		public override void Tick()
		{
			UpdateStatusText();
			SetMenuTextColors(menuWidget, disabledColor, getDisabledColor);
			foreach (var child in Ui.Root.Children)
				if (child.Id != "INGAME_ROOT" && child.Id != "RA2_CAMPAIGN_SCORE" && child.Id != "RA2_CAMPAIGN_VIDEO" && child.Id != "RA2_MATCH_SCORE")
					SetMenuTextColors(child, disabledColor, getDisabledColor);
		}

		void UpdateStatusText()
		{
			if (statusLabel == null)
				return;

			var hovered = Ui.MouseOverWidget;
			var id = hovered?.Id;
			var text = id switch
			{
				"SETTINGS" => "Customize your controls.",
				"LOAD_GAME" => "Load a saved mission and quit this one.",
				"SAVE_GAME" => "Save this mission.",
				"MUSIC" => "Customize your sound options.",
				"RESTART" => "Restart the campaign mission.",
				"SURRENDER" => "Surrender and observe the battle.",
				"ABORT_MISSION" => world.IsGameOver
					? "Leave this game and return to the Main Menu."
					: (isSinglePlayer ? "Abort this mission." : "Abort this game."),
				"RESUME" => world.IsGameOver
					? "Return to the battlefield."
					: (isSinglePlayer ? "Resume this mission." : "Return to the game."),
				"QUIT_BUTTON" => "Abort and leave the game.",
				"SECOND_BUTTON" => isSinglePlayer ? "Restart the campaign mission." : "Surrender and observe the battle.",
				"RESUME_BUTTON" => "Resume mission.",
				_ => ""
			};

			if (text == lastStatusText)
				return;

			lastStatusText = text;
			statusLabel.Text = text;
		}

		static void SetMenuTextColors(Widget widget, Color disabledColor, Func<Color> getDisabledColor)
		{
			if (widget is LabelWidget label)
			{
				label.TextColor = Color.Yellow;
				label.GetColor = GetYellowColor;
			}

			if (widget is LabelWithHighlightWidget highlight)
				highlight.HighlightColor = Color.White;

			if (widget is ButtonWidget button)
			{
				button.TextColor = Color.Yellow;
				button.TextColorDisabled = disabledColor;
				button.GetColor = GetYellowColor;
				button.GetColorDisabled = getDisabledColor;
			}

			if (widget is TextFieldWidget field)
			{
				field.TextColor = Color.Yellow;
				field.TextColorDisabled = disabledColor;
				field.TextColorInvalid = Color.Red;
				field.TextColorHighlight = Color.White;
			}

			foreach (var child in widget.Children)
				SetMenuTextColors(child, disabledColor, getDisabledColor);
		}
	}

	public class RA2GameControlsLogic : SettingsLogic
	{
		[ObjectCreator.UseCtor]
		public RA2GameControlsLogic(Widget widget, Action onExit, WorldRenderer worldRenderer,
			Dictionary<string, MiniYaml> logicArgs, ModData modData)
			: base(widget, onExit, worldRenderer, logicArgs, modData)
		{
			RA2IngameMenuStyle.Apply(widget, worldRenderer.World);
			void Open(string id)
			{
				widget.IsVisible = () => false;
				Ui.OpenWindow(id, new WidgetArgs
				{
					{ "world", worldRenderer.World },
					{ "worldRenderer", worldRenderer },
					{ "onExit", (Action)(() => widget.IsVisible = () => true) }
				});
			}

			var music = widget.GetOrNull<ButtonWidget>("MUSIC");
			if (music != null)
				music.OnClick = () => Open("RA2_MUSIC_PANEL");

			var info = widget.Get<ButtonWidget>("GAME_INFO");
			info.OnClick = () => Open("RA2_INFO_MENU");

			var debug = widget.GetOrNull<ButtonWidget>("DEBUG");
			if (debug != null)
			{
				var world = worldRenderer.World;
				var def = world.Map.Rules.Actors[SystemActors.Player].TraitInfo<DeveloperModeInfo>().CheckboxEnabled;
				var devEnabled = world.LocalPlayer != null && world.LobbyInfo.GlobalSettings.OptionOrDefault("cheats", def);
				debug.IsVisible = () => devEnabled;
				debug.IsDisabled = () => world.IsGameOver;
				debug.OnClick = () => Open("RA2_DEBUG_MENU");
			}
		}
	}

	public class RA2InfoMenuLogic : ChromeLogic
	{
		[ObjectCreator.UseCtor]
		public RA2InfoMenuLogic(Widget widget, World world, Action onExit)
		{
			var info = Game.LoadWidget(world, "GAME_INFO_PANEL", widget.Get("INFO_ROOT"), new WidgetArgs
			{
				{ "initialPanel", IngameInfoPanel.AutoSelect },
				{ "hideMenu", (Action<bool>)(hide => widget.Get("INFO_ROOT").IsVisible = () => !hide) },
				{ "closeMenu", (Action)(() => { Ui.CloseWindow(); onExit(); }) }
			});
			info.IsVisible = () => true;
			widget.Get<ButtonWidget>("BACK_BUTTON").OnClick = () => { Ui.CloseWindow(); onExit(); };
			RA2IngameMenuStyle.Apply(widget, world);
		}
	}

	public class RA2DebugMenuLogic : ChromeLogic
	{
		[ObjectCreator.UseCtor]
		public RA2DebugMenuLogic(Widget widget, World world, Action onExit)
		{
			var debug = Game.LoadWidget(world, "DEBUG_PANEL", widget.Get("DEBUG_ROOT"), new WidgetArgs());
			debug.IsVisible = () => true;
			widget.Get<ButtonWidget>("BACK_BUTTON").OnClick = () => { Ui.CloseWindow(); onExit(); };
			RA2IngameMenuStyle.Apply(widget, world);
		}
	}

	public class RA2MusicMenuLogic : MusicPlayerLogic
	{
		[ObjectCreator.UseCtor]
		public RA2MusicMenuLogic(Widget widget, World world, ModData modData, Action onExit)
			: base(widget, world, modData, onExit)
		{
			RA2IngameMenuStyle.Apply(widget, world);
		}
	}

	static class RA2IngameMenuStyle
	{
		public static Color DisabledColor(World world)
		{
			return RA2IngameFrameWidget.Faction(world) == "soviets"
				? Color.FromArgb(0x48, 0x00, 0x00)
				: Color.FromArgb(0x00, 0x52, 0x75);
		}

		public static void Apply(Widget widget, World world)
		{
			var faction = RA2IngameFrameWidget.Faction(world);
			var disabledColor = DisabledColor(world);

			if (widget is LabelWidget label)
			{
				label.Font = "YRMenu";
				label.TextColor = Color.Yellow;
				label.Shadow = false;
			}

			if (widget is ButtonWidget button)
			{
				button.Font = "YRMenu";
				button.TextColor = Color.Yellow;
				button.TextColorDisabled = disabledColor;
				button.GetColor = () => Color.Yellow;
				button.GetColorDisabled = () => disabledColor;
				button.ClickSound = "ClickSound";
				button.VisualHeight = 0;
				if (button is CheckboxWidget checkbox)
				{
					checkbox.Background = "";
					checkbox.Checkmark = "yr";
					checkbox.GetCheckmark = () => "yr";
					checkbox.TextColor = Color.Yellow;
				}
				else if (button is DropDownButtonWidget)
					button.Background = "yr-input";
				else
					button.Background = (button.Bounds.Width == 125 && button.Bounds.Height == 25
						? "ra2-ingame-native-button-" : "ra2-ingame-button-") + faction;
			}

			if (widget is BackgroundWidget background)
				background.Background = "";
			if (widget is ScrollPanelWidget scroll)
			{
				scroll.Background = "yr-input";
				scroll.ScrollBarBackground = "yr-input";
				scroll.Button = "yr-input";
			}

			if (widget is TextFieldWidget field)
				field.Background = "yr-input";
			if (widget is SliderWidget slider)
			{
				slider.Track = "yr-input";
				slider.Thumb = "ra2-ingame-thumb";
				slider.TrackHeight = 22;
			}

			foreach (var child in widget.Children)
				Apply(child, world);
		}
	}

	public class RA2ObserverUILogic : ChromeLogic
	{
		readonly Widget controlBg;
		readonly Widget bottomCap;

		[ObjectCreator.UseCtor]
		public RA2ObserverUILogic(Widget widget, World world)
		{
			var faction = RA2IngameFrameWidget.Faction(world);
			var isSoviet = faction == "soviets";
			var disabledColor = RA2IngameMenuStyle.DisabledColor(world);

			var radarBg = widget.GetOrNull<ImageWidget>("RADAR_BG");
			if (radarBg != null)
			{
				radarBg.ImageCollection = "sidebar2-" + faction;
				var topSprite = ChromeProvider.GetImage(radarBg.ImageCollection, radarBg.ImageName);
				topSprite.Sheet.GetTexture().ScaleFilter = TextureScaleFilter.Nearest;

				var status = radarBg.GetOrNull<LabelWidget>("SIDEBAR_STATUS");
				if (status != null)
				{
					status.Font = "YRMenu";
					status.GetText = () =>
					{
						if (world.IsReplay)
							return "Replay";
						if (world.LocalPlayer?.WinState == WinState.Won)
							return "Victory";
						if (world.LocalPlayer?.WinState == WinState.Lost)
							return "Defeat";
						return "Observer";
					};
					status.GetColor = () =>
					{
						if (world.LocalPlayer?.WinState == WinState.Won)
							return Color.FromArgb(0x80, 0xFF, 0x80);
						if (world.LocalPlayer?.WinState == WinState.Lost)
							return Color.FromArgb(0xFF, 0x60, 0x60);
						return isSoviet ? Color.Yellow : Color.FromArgb(0xA5, 0xD3, 0xFF);
					};
				}

				var topButtons = radarBg.GetOrNull("TOP_BUTTONS");
				if (topButtons != null)
				{
					SetupSidebarButton(topButtons.GetOrNull<ButtonWidget>("OPTIONS_BUTTON"), "ra2-ingame-options-" + faction, true, isSoviet);
					var playersContainer = topButtons.GetOrNull("PLAYERS_BUTTONS");
					SetupSidebarButton(playersContainer?.GetOrNull<ButtonWidget>("OPTIONS_BUTTON"), "ra2-ingame-players-" + faction, false, isSoviet);
				}

				var radar = radarBg.GetOrNull<RadarWidget>("INGAME_RADAR");
				if (radar != null)
				{
					radar.Bounds.X = isSoviet ? 14 : 13;
					var radarColor = isSoviet ? Color.Yellow : Color.FromArgb(0xA4, 0xD2, 0xFF);
					radar.ViewportRectangleColor = radarColor;
					radar.MapBorderColor = radarColor;
				}
			}

			controlBg = widget.GetOrNull<BackgroundWidget>("OBSERVER_CONTROL_BG");
			if (controlBg is BackgroundWidget bg)
				bg.Background = "ra2-ingame-body-" + faction;

			bottomCap = widget.GetOrNull<ImageWidget>("OBSERVER_BOTTOM_CAP");
			if (bottomCap is ImageWidget cap)
			{
				cap.ImageCollection = "ra2-ingame-" + faction;
				var capSprite = ChromeProvider.GetImage(cap.ImageCollection, cap.ImageName);
				capSprite.Sheet.GetTexture().ScaleFilter = TextureScaleFilter.Nearest;
			}

			var shroudSelector = controlBg?.GetOrNull<DropDownButtonWidget>("SHROUD_SELECTOR");
			if (shroudSelector != null)
			{
				shroudSelector.Background = "ra2-ingame-native-button-" + faction;
				shroudSelector.TextColor = Color.Yellow;
				shroudSelector.TextColorDisabled = disabledColor;
				shroudSelector.GetColor = () => Color.Yellow;
				shroudSelector.GetColorDisabled = () => disabledColor;
				shroudSelector.VisualHeight = 0;

				var noFlagLabel = shroudSelector.GetOrNull<LabelWidget>("NOFLAG_LABEL");
				if (noFlagLabel != null)
				{
					noFlagLabel.TextColor = Color.Yellow;
					noFlagLabel.GetColor = () => Color.Yellow;
				}

				var baseMouseDown = shroudSelector.OnMouseDown;
				shroudSelector.OnMouseDown = mi =>
				{
					var beforeCount = Ui.Root.Children.Count;
					baseMouseDown(mi);
					for (var i = beforeCount; i < Ui.Root.Children.Count; i++)
						StylePopup(Ui.Root.Children[i], true);
				};
			}

			var replayPlayer = controlBg?.GetOrNull("REPLAY_PLAYER");
			if (replayPlayer != null)
			{
				foreach (var btn in replayPlayer.Children.OfType<ButtonWidget>())
				{
					btn.Background = "ra2-ingame-button-" + faction;
					btn.TextColor = Color.Yellow;
					btn.TextColorDisabled = disabledColor;
					btn.GetColor = () => Color.Yellow;
					btn.GetColorDisabled = () => disabledColor;
					btn.VisualHeight = 0;
				}
			}

			var statsBg = widget.GetOrNull("INGAME_OBSERVERSTATS_BG");
			if (statsBg != null)
			{
				var statsDropDown = statsBg.GetOrNull<DropDownButtonWidget>("STATS_DROPDOWN");
				if (statsDropDown != null)
				{
					statsDropDown.Background = "ra2-ingame-button-" + faction;
					statsDropDown.TextColor = Color.Yellow;
					statsDropDown.TextColorDisabled = disabledColor;
					statsDropDown.GetColor = () => Color.Yellow;
					statsDropDown.GetColorDisabled = () => disabledColor;
					statsDropDown.VisualHeight = 0;

					var baseStatsMouseDown = statsDropDown.OnMouseDown;
					statsDropDown.OnMouseDown = mi =>
					{
						var beforeCount = Ui.Root.Children.Count;
						baseStatsMouseDown(mi);
						for (var i = beforeCount; i < Ui.Root.Children.Count; i++)
							StylePopup(Ui.Root.Children[i], false);
					};
				}

				var graphBg = statsBg.GetOrNull("GRAPH_BG");
				if (graphBg != null)
				{
					var headerColor = Color.FromArgb(0xB8, 0x00, 0x00, 0x00);
					foreach (var container in graphBg.Children.OfType<ContainerWidget>())
					{
						if (container.GetOrNull<ColorBlockWidget>("HEADER_COLOR") is { } cb)
							cb.Color = headerColor;
						if (container.GetOrNull<GradientColorBlockWidget>("HEADER_GRADIENT") is { } grad)
						{
							grad.TopLeftColor = headerColor;
							grad.BottomLeftColor = headerColor;
						}

						foreach (var lbl in container.Children.OfType<LabelWidget>())
						{
							lbl.Font = "YRMenu";
							lbl.TextColor = Color.Yellow;
							lbl.GetColor = () => Color.Yellow;
						}
					}
				}
			}

			SyncBottomCap();
		}

		public override void Tick()
		{
			SyncBottomCap();
		}

		void SyncBottomCap()
		{
			if (controlBg != null && bottomCap != null)
				bottomCap.Bounds.Y = controlBg.Bounds.Bottom;
		}

		static void SetupSidebarButton(ButtonWidget button, string background, bool isOptions, bool isSoviet)
		{
			if (button == null)
				return;

			button.Background = background;
			var sprite = ChromeProvider.GetPanelImages(background)[4];
			sprite.Sheet.GetTexture().ScaleFilter = TextureScaleFilter.Nearest;
			button.Bounds.Width = (int)sprite.Size.X;
			button.Bounds.Height = (int)sprite.Size.Y;
			button.Bounds.X = (isOptions ? 83 : 11) + (isSoviet ? 3 : 0);
			button.Bounds.Y = isSoviet ? 21 : 20;
		}

		static void StylePopup(Widget widget, bool alignRightToSidebar)
		{
			if (widget is not ScrollPanelWidget sp)
				return;

			sp.Background = "yr-popup";
			sp.ScrollBarBackground = "yr-popup";
			sp.Button = "yr-popup";

			if (alignRightToSidebar)
			{
				sp.Bounds.Width = Math.Max(sp.Bounds.Width, 168);
				sp.Bounds.X = Game.Renderer.Resolution.Width - sp.Bounds.Width;
			}

			var hasScrollBar = sp.ContentHeight > sp.Bounds.Height && sp.ScrollBar != ScrollBar.Hidden;
			var itemWidth = sp.Bounds.Width - (hasScrollBar ? sp.ScrollbarWidth + 4 : 4);

			foreach (var item in sp.Children.OfType<ScrollItemWidget>())
			{
				item.Bounds.Width = itemWidth;
				var noFlag = item.GetOrNull<LabelWidget>("NOFLAG_LABEL");
				var flag = item.GetOrNull<ImageWidget>("FLAG");
				var label = item.GetOrNull<LabelWidget>("LABEL");

				if (item.Bounds.Height <= 15 && flag == null && noFlag == null)
				{
					FieldLoader.LoadField(item, "Background", "yr-popup");
					if (label != null)
					{
						label.Font = "TinyBold";
						label.TextColor = Color.Yellow;
						label.GetColor = () => Color.Yellow;
						label.Bounds.Width = itemWidth;
					}
				}
				else
				{
					FieldLoader.LoadField(item, "Background", "yr-popup-item");
					if (flag != null)
					{
						flag.Bounds.X = 4;
						flag.Bounds.Y = 2;
					}

					if (label != null)
					{
						label.Font = flag != null ? "RA2Skirmish" : "YRMenu";
						if (flag != null)
						{
							label.Bounds.X = 52;
							label.Bounds.Width = Math.Max(40, itemWidth - 56);
						}
						else
						{
							label.TextColor = Color.Yellow;
							label.GetColor = () => Color.Yellow;
							label.Bounds.Width = Math.Max(40, itemWidth - 20);
						}
					}

					if (noFlag != null)
					{
						noFlag.Font = "RA2Skirmish";
						noFlag.TextColor = Color.Yellow;
						noFlag.GetColor = () => Color.Yellow;
						noFlag.Bounds.Width = Math.Max(40, itemWidth - 10);
					}
				}
			}
		}
	}
}
