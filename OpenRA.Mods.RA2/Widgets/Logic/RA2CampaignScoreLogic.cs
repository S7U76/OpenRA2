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
using System.IO;
using System.Linq;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Mods.RA2.Campaign;
using OpenRA.Network;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets.Logic
{
	public sealed class RA2CampaignScoreLogic : ChromeLogic
	{
		readonly World world;
		readonly LabelWidget statusLabel;
		readonly bool won;
		readonly MapPreview nextMap;

		[ObjectCreator.UseCtor]
		public RA2CampaignScoreLogic(Widget widget, ModData modData, World world, Action onReturnToMap, Action onQuit)
		{
			this.world = world;
			var campaign = world.WorldActor.TraitOrDefault<RA2CampaignEngine>();
			var player = campaign?.HumanPlayer ?? world.LocalPlayer;
			won = player != null && player.WinState == WinState.Won;

			if (won && world.Map?.Package != null)
			{
				var missionId = Path.GetFileName(world.Map.Package.Name);
				var diffId = world.LobbyInfo.GlobalSettings.OptionOrDefault("difficulty", "normal");
				RA2CampaignProgress.RecordMissionVictoryGlobal(modData.Manifest.Id, missionId, campaign?.NextMission, diffId);
			}

			var isSoviet = campaign?.Info?.CampaignSide?.Equals("Soviets", StringComparison.OrdinalIgnoreCase) ?? false;
			var bg = widget.Get<RA2ShpImageWidget>("SCORE_BG");
			var table = widget.Get<RA2ShpImageWidget>("SCORE_TABLE");
			var pal = isSoviet ? "sscore.pal" : "ascore.pal";
			var bgMd = isSoviet ? "sscrbkmd.shp" : "ascrbkmd.shp";
			var bgRa2 = isSoviet ? "sscrbk.shp" : "ascrbk.shp";
			var tblMd = isSoviet ? "sscrtmd.shp" : "ascrtmd.shp";
			var tblRa2 = isSoviet ? "sscrt.shp" : "ascrt.shp";
			var isYrMod = modData.Manifest.Id.Equals("yr", StringComparison.OrdinalIgnoreCase);
			var fs = modData.DefaultFileSystem;
			var bgAsset = isYrMod
				? (fs.Exists(bgMd) ? bgMd : bgRa2)
				: (fs.Exists(bgRa2) ? bgRa2 : bgMd);
			var tblAsset = isYrMod
				? (fs.Exists(tblMd) ? tblMd : tblRa2)
				: (fs.Exists(tblRa2) ? tblRa2 : tblMd);
			bg.SetAsset(bgAsset, pal);
			table.SetAsset(tblAsset, pal);

			var header = widget.Get<LabelWidget>("RESULT_HEADER");
			header.Text = won ? "MISSION ACCOMPLISHED" : "MISSION FAILED";
			header.TextColor = won ? Color.FromArgb(128, 255, 128) : Color.FromArgb(255, 72, 72);

			widget.Get<LabelWidget>("MISSION_NAME_LABEL").Text = world.Map.Title;

			var tps = Math.Max(1, campaign?.TicksPerCampaignSecond ?? RA2CampaignEngine.TicksPerSecondForTimestep(world.Timestep));
			var elapsedSec = (campaign?.CurrentTick ?? world.WorldTick) / tps;
			var ts = TimeSpan.FromSeconds(elapsedSec);
			widget.Get<LabelWidget>("ELAPSED_TIME_LABEL").Text = $"Elapsed Time: {(int)ts.TotalMinutes:D2}:{ts.Seconds:D2}";

			var diffLabel = campaign?.Difficulty switch
			{
				CampaignDifficulty.Easy => "Easy",
				CampaignDifficulty.Hard => "Harder",
				_ => "Normal"
			};
			widget.Get<LabelWidget>("DIFFICULTY_LABEL").Text = $"Difficulty: {diffLabel}";

			var rankLabel = widget.Get<LabelWidget>("RANK_LABEL");
			if (won)
			{
				rankLabel.Text = !string.IsNullOrEmpty(campaign?.Info?.RankTitle)
					? campaign.Info.RankTitle
					: "Your rank is: Sergeant";
				rankLabel.TextColor = Color.FromArgb(255, 255, 0);
			}
			else
			{
				rankLabel.Text = "Battle Control Terminated";
				rankLabel.TextColor = Color.FromArgb(255, 96, 96);
			}

			var stats = player?.PlayerActor.TraitOrDefault<PlayerStatistics>();
			var unitsLost = stats?.UnitsDead ?? 0;
			var bldgsLost = stats?.BuildingsDead ?? 0;
			var enemyUnitsKilled = stats?.UnitsKilled ?? 0;
			var enemyBldgsKilled = stats?.BuildingsKilled ?? 0;

			widget.Get<LabelWidget>("PLAYER_STATS_BODY").Text = $"Units: {unitsLost}\nBuildings: {bldgsLost}";
			widget.Get<LabelWidget>("ENEMY_STATS_BODY").Text = $"Units: {enemyUnitsKilled}\nBuildings: {enemyBldgsKilled}";

			statusLabel = widget.Get<LabelWidget>("SCORE_STATUS_LABEL");

			if (campaign != null && !string.IsNullOrEmpty(campaign.NextMission))
			{
				nextMap = modData.MapCache.FirstOrDefault(p =>
					p.Status == MapStatus.Available &&
					Path.GetFileName(p.Package.Name).Equals(campaign.NextMission, StringComparison.OrdinalIgnoreCase));
			}

			var continueBtn = widget.Get<ButtonWidget>("CONTINUE_BUTTON");
			continueBtn.Text = won ? (nextMap != null ? "Next Mission" : "Continue") : "Replay";
			continueBtn.OnClick = () =>
			{
				if (won && nextMap != null)
				{
					var diff = world.LobbyInfo.GlobalSettings.OptionOrDefault("difficulty", "normal");
					var speed = world.LobbyInfo.GlobalSettings.OptionOrDefault("gamespeed", RA2CampaignBrowserLogic.DefaultCampaignGameSpeed);
					var postScoreMovie = campaign?.Data?.PostScoreMovie;
					var nextMovies = RA2CampaignVideoHelper.ReadMapBasicMovies(nextMap);
					Ui.CloseWindow();

					Action launchNext = () =>
					{
						var orders = new List<Order>
						{
							Order.Command($"option difficulty {diff}"),
							Order.Command($"option gamespeed {speed}"),
							Order.Command($"state {Session.ClientState.Ready}")
						};
						Game.RunAfterTick(() => Game.CreateAndStartLocalServer(nextMap.Uid, orders));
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
				}
				else if (!won)
				{
					Ui.CloseWindow();
					Game.RunAfterTick(Game.RestartGame);
				}
				else
				{
					var postScoreMovie = campaign?.Data?.PostScoreMovie;
					Ui.CloseWindow();
					RA2CampaignVideoHelper.PlayFullscreenMovie(postScoreMovie, onQuit);
				}
			};

			var replayBtn = widget.Get<ButtonWidget>("REPLAY_BUTTON");
			replayBtn.OnClick = () =>
			{
				Ui.CloseWindow();
				Game.RunAfterTick(Game.RestartGame);
			};

			var returnBtn = widget.Get<ButtonWidget>("RETURN_MAP_BUTTON");
			returnBtn.OnClick = () =>
			{
				Ui.CloseWindow();
				onReturnToMap();
			};

			var quitBtn = widget.Get<ButtonWidget>("QUIT_BUTTON");
			quitBtn.OnClick = () =>
			{
				Ui.CloseWindow();
				onQuit();
			};
		}

		public override void Tick()
		{
			var id = Ui.MouseOverWidget?.Id;
			statusLabel.Text = id switch
			{
				"CONTINUE_BUTTON" => won
					? (nextMap != null ? "Proceed to the next mission." : "Return to the Campaign menu.")
					: "Restart this mission.",
				"REPLAY_BUTTON" => "Replay this mission from the beginning.",
				"RETURN_MAP_BUTTON" => "Inspect the battlefield.",
				"QUIT_BUTTON" => "Return to the Campaign menu.",
				_ => won ? "Mission Accomplished." : "Mission Failed."
			};
		}
	}
}
