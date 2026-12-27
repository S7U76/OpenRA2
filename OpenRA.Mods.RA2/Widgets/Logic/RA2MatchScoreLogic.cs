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
using System.Globalization;
using System.Linq;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets.Logic
{
	public sealed class RA2MatchScoreLogic : ChromeLogic
	{
		enum ScoreTab
		{
			Overview,
			Breakdown,
			Combat,
			Economy,
			Graphs
		}

		enum BreakdownMode
		{
			Built,
			Kills,
			Losses
		}

		readonly struct ColumnSpec
		{
			public readonly string Header;
			public readonly int X;
			public readonly int Width;

			public ColumnSpec(string header, int x, int width)
			{
				Header = header;
				X = x;
				Width = width;
			}
		}

		sealed class PlayerEntry
		{
			public Player Player;
			public PlayerStatistics Stats;
			public RA2MatchScorePlayerRow Row;
		}

		static readonly Color ActiveTextColor = Color.FromArgb(255, 255, 255, 0);
		static readonly Color InactiveTextColor = Color.FromArgb(255, 212, 196, 136);
		static readonly Color VictoryColor = Color.FromArgb(255, 255, 255, 0);
		static readonly Color DefeatColor = Color.FromArgb(255, 255, 76, 76);
		static readonly Color NeutralHeaderColor = Color.FromArgb(255, 240, 232, 200);
		static readonly Color EvenRowColor = Color.FromArgb(140, 12, 4, 6);
		static readonly Color OddRowColor = Color.FromArgb(175, 22, 6, 9);
		static readonly Color LocalRowBorderColor = Color.FromArgb(255, 218, 178, 56);
		static readonly Color NormalRowBorderColor = Color.FromArgb(90, 110, 24, 30);

		readonly World world;
		readonly ModData modData;
		readonly LabelWidget statusLabel;
		readonly Widget tableArea;
		readonly Widget graphsArea;
		readonly Widget breakdownSubbar;
		readonly Widget columnHeaders;
		readonly LabelWidget playerColHeader;
		readonly LabelWidget[] colHeaders = new LabelWidget[5];
		readonly ScrollPanelWidget scoreList;
		readonly Widget teamHeaderTemplate;
		readonly Widget playerRowTemplate;

		readonly ButtonWidget tabOverview;
		readonly ButtonWidget tabBreakdown;
		readonly ButtonWidget tabCombat;
		readonly ButtonWidget tabEconomy;
		readonly ButtonWidget tabGraphs;

		readonly ButtonWidget subBuilt;
		readonly ButtonWidget subKills;
		readonly ButtonWidget subLosses;

		readonly List<PlayerEntry> entries = new();
		readonly List<RA2MatchScoreTeamGroup> groupedRows;
		readonly Dictionary<RA2MatchScorePlayerRow, PlayerEntry> entryByRow = new();
		readonly List<RA2ScoreGraphSeries> incomeSeries = new();
		readonly List<RA2ScoreGraphSeries> armySeries = new();

		ScoreTab activeTab = ScoreTab.Overview;
		BreakdownMode activeBreakdown = BreakdownMode.Built;

		[ObjectCreator.UseCtor]
		public RA2MatchScoreLogic(Widget widget, ModData modData, World world, Action onReturnToMap, Action onQuit)
		{
			this.world = world;
			this.modData = modData;

			statusLabel = widget.Get<LabelWidget>("SCORE_STATUS_LABEL");
			tableArea = widget.Get("TABLE_AREA");
			graphsArea = widget.Get("GRAPHS_AREA");
			breakdownSubbar = widget.Get("BREAKDOWN_SUBBAR");
			columnHeaders = widget.Get("COLUMN_HEADERS");
			playerColHeader = columnHeaders.Get<LabelWidget>("COL_PLAYER");
			for (var i = 0; i < colHeaders.Length; i++)
				colHeaders[i] = columnHeaders.Get<LabelWidget>($"COL_HEADER_{i}");

			scoreList = widget.Get<ScrollPanelWidget>("SCORE_LIST");
			teamHeaderTemplate = scoreList.Get("TEAM_HEADER_TEMPLATE");
			playerRowTemplate = scoreList.Get("PLAYER_ROW_TEMPLATE");
			scoreList.RemoveChildren();

			ConfigureBackground(widget);
			ConfigureHeader(widget);
			BuildPlayerData();
			groupedRows = RA2MatchScoreCalculator.GroupAndSortPlayers(entries.Select(e => e.Row));

			var incomeGraph = graphsArea.Get<RA2ScoreGraphWidget>("INCOME_GRAPH");
			incomeGraph.GetSeries = () => incomeSeries;

			var armyGraph = graphsArea.Get<RA2ScoreGraphWidget>("ARMY_GRAPH");
			armyGraph.GetSeries = () => armySeries;

			PopulateGraphLegend(graphsArea.Get("GRAPH_LEGEND"));

			tabOverview = widget.Get<ButtonWidget>("TAB_OVERVIEW");
			tabBreakdown = widget.Get<ButtonWidget>("TAB_BREAKDOWN");
			tabCombat = widget.Get<ButtonWidget>("TAB_COMBAT");
			tabEconomy = widget.Get<ButtonWidget>("TAB_ECONOMY");
			tabGraphs = widget.Get<ButtonWidget>("TAB_GRAPHS");

			tabOverview.OnClick = () => SelectTab(ScoreTab.Overview);
			tabBreakdown.OnClick = () => SelectTab(ScoreTab.Breakdown);
			tabCombat.OnClick = () => SelectTab(ScoreTab.Combat);
			tabEconomy.OnClick = () => SelectTab(ScoreTab.Economy);
			tabGraphs.OnClick = () => SelectTab(ScoreTab.Graphs);

			subBuilt = breakdownSubbar.Get<ButtonWidget>("SUB_BUILT");
			subKills = breakdownSubbar.Get<ButtonWidget>("SUB_KILLS");
			subLosses = breakdownSubbar.Get<ButtonWidget>("SUB_LOSSES");

			subBuilt.OnClick = () => SelectBreakdown(BreakdownMode.Built);
			subKills.OnClick = () => SelectBreakdown(BreakdownMode.Kills);
			subLosses.OnClick = () => SelectBreakdown(BreakdownMode.Losses);

			var returnBtn = widget.Get<ButtonWidget>("RETURN_MAP_BUTTON");
			returnBtn.OnClick = () =>
			{
				Ui.CloseWindow();
				onReturnToMap();
			};

			var isLocalSkirmish = !world.IsReplay
				&& !world.LobbyInfo.GlobalSettings.Dedicated
				&& world.LobbyInfo.NonBotClients.Count() == 1;

			var rematchBtn = widget.Get<ButtonWidget>("REMATCH_BUTTON");
			rematchBtn.IsVisible = () => isLocalSkirmish;
			rematchBtn.IsDisabled = () => !isLocalSkirmish;
			rematchBtn.OnClick = () =>
			{
				Ui.CloseWindow();
				Game.RunAfterTick(Game.RestartGame);
			};

			var continueBtn = widget.Get<ButtonWidget>("CONTINUE_BUTTON");
			continueBtn.OnClick = () =>
			{
				Ui.CloseWindow();
				onQuit();
			};

			SelectTab(ScoreTab.Overview);
		}

		void ConfigureBackground(Widget widget)
		{
			var bg = widget.Get<RA2ShpImageWidget>("SCORE_BG");
			var localFaction = world.LocalPlayer?.Faction.InternalName;
			if (string.IsNullOrEmpty(localFaction))
				localFaction = world.LocalPlayer?.Faction.Side;
			var side = RA2MatchScoreCalculator.ResolveBackgroundSide(localFaction, modData.Manifest.Id);
			var asset = RA2MatchScoreCalculator.GetBackgroundAsset(side);

			if (!modData.DefaultFileSystem.Exists(asset.ShpName) || !modData.DefaultFileSystem.Exists(asset.PalName))
				asset = RA2MatchScoreCalculator.GetBackgroundAsset(RA2MatchScoreBackgroundSide.Allies);

			bg.SetAsset(asset.ShpName, asset.PalName);
		}

		void ConfigureHeader(Widget widget)
		{
			var header = widget.Get<LabelWidget>("RESULT_HEADER");
			var localPlayer = world.LocalPlayer;
			if (localPlayer != null && !localPlayer.NonCombatant && localPlayer.Playable)
			{
				if (localPlayer.WinState == WinState.Won)
				{
					header.Text = "YOU ARE VICTORIOUS!";
					header.TextColor = VictoryColor;
				}
				else if (localPlayer.WinState == WinState.Lost)
				{
					header.Text = "YOU HAVE BEEN DEFEATED";
					header.TextColor = DefeatColor;
				}
				else
				{
					header.Text = "MATCH COMPLETE";
					header.TextColor = NeutralHeaderColor;
				}
			}
			else
			{
				header.Text = "MATCH COMPLETE";
				header.TextColor = NeutralHeaderColor;
			}

			var totalSeconds = (int)((long)world.WorldTick * world.Timestep / 1000L);
			widget.Get<LabelWidget>("ELAPSED_TIME_LABEL").Text = $"Time: {RA2MatchScoreCalculator.FormatElapsedTime(totalSeconds)}";
			widget.Get<LabelWidget>("MAP_NAME_LABEL").Text = $"Map: {world.Map.Title}";

			var isReplay = world.IsReplay;
			var isMultiplayer = !isReplay && (world.LobbyInfo.GlobalSettings.Dedicated || world.LobbyInfo.NonBotClients.Count() > 1);
			var modeText = isReplay ? "Replay" : isMultiplayer ? "Multiplayer" : "Skirmish";
			var sidebarTitle = widget.Get<LabelWidget>("SCORE_SIDEBAR_TITLE");
			sidebarTitle.Text = isReplay ? "Replay Score" : isMultiplayer ? "Match Score" : "Skirmish Score";

			widget.Get<LabelWidget>("MATCH_META_LABEL").Text = modeText;
		}

		void BuildPlayerData()
		{
			var combatPlayers = world.Players.Where(p => !p.NonCombatant && p.Playable).ToList();
			var elapsedMinutes = Math.Max(1f / 60f, (world.WorldTick * world.Timestep) / 60000f);

			var harvestersByPlayer = new Dictionary<Player, int>();
			foreach (var pair in world.ActorsWithTrait<Harvester>())
			{
				if (pair.Actor.IsDead || pair.Actor.Disposed)
					continue;

				harvestersByPlayer.TryGetValue(pair.Actor.Owner, out var count);
				harvestersByPlayer[pair.Actor.Owner] = count + 1;
			}

			foreach (var player in combatPlayers)
			{
				var stats = player.PlayerActor.TraitOrDefault<PlayerStatistics>();
				var resources = player.PlayerActor.TraitOrDefault<PlayerResources>();
				var client = world.LobbyInfo.ClientWithIndex(player.ClientIndex);
				var team = client?.Team ?? 0;

				var basePoints = RA2MatchScoreCalculator.ComputeBaseScore(stats);
				var seed = RA2MatchScoreCalculator.CreatePlayerScoreSeed(world.WorldTick, player.ClientIndex, basePoints);
				var finalScore = RA2MatchScoreCalculator.ComputeFinalScore(basePoints, player.WinState == WinState.Won, seed);

				var apm = stats != null ? (int)Math.Round(stats.OrderCount / elapsedMinutes) : 0;
				var projectedCells = Math.Max(1, world.Map.ProjectedCells.Length);
				var visionPct = player.Shroud.Disabled
					? 100
					: Math.Clamp((int)Math.Ceiling(player.Shroud.RevealedCells / (float)projectedCells * 100f), 0, 100);
				harvestersByPlayer.TryGetValue(player, out var harvesters);

				var row = new RA2MatchScorePlayerRow
				{
					Name = player.PlayerName,
					FactionInternalName = player.Faction.InternalName,
					Team = team,
					WinState = player.WinState,
					IsLocalPlayer = player == world.LocalPlayer,
					Kills = stats?.TotalKills ?? 0,
					Losses = stats?.TotalLosses ?? 0,
					Built = stats?.TotalBuilt ?? 0,
					Score = finalScore,
					InfantryBuilt = stats?.InfantryBuilt ?? 0,
					VehiclesBuilt = stats?.VehiclesBuilt ?? 0,
					AircraftBuilt = stats?.AircraftBuilt ?? 0,
					BuildingsBuilt = stats?.BuildingsBuilt ?? 0,
					InfantryKilled = stats?.InfantryKilled ?? 0,
					VehiclesKilled = stats?.VehiclesKilled ?? 0,
					AircraftKilled = stats?.AircraftKilled ?? 0,
					BuildingsKilled = stats?.BuildingsKilled ?? 0,
					InfantryDead = stats?.InfantryDead ?? 0,
					VehiclesDead = stats?.VehiclesDead ?? 0,
					AircraftDead = stats?.AircraftDead ?? 0,
					BuildingsDead = stats?.BuildingsDead ?? 0,
					KillsCost = stats?.KillsCost ?? 0,
					DeathsCost = stats?.DeathsCost ?? 0,
					Apm = apm,
					VisionPercent = visionPct,
					Earned = resources?.Earned ?? 0,
					Spent = resources?.Spent ?? 0,
					AssetsValue = stats?.AssetsValue ?? 0,
					CashAndResources = (resources?.Cash ?? 0) + (resources?.Resources ?? 0),
					Harvesters = harvesters
				};

				var entry = new PlayerEntry
				{
					Player = player,
					Stats = stats,
					Row = row
				};

				entries.Add(entry);
				entryByRow[row] = entry;

				if (stats != null)
				{
					var incomeCopy = stats.IncomeSamples.ToList();
					if (incomeCopy.Count == 0 || incomeCopy[^1] != stats.Income)
						incomeCopy.Add(stats.Income);

					var armyCopy = stats.ArmySamples.ToList();
					if (armyCopy.Count == 0 || armyCopy[^1] != stats.ArmyValue)
						armyCopy.Add(stats.ArmyValue);

					incomeSeries.Add(new RA2ScoreGraphSeries(row.Name, player.Color, incomeCopy));
					armySeries.Add(new RA2ScoreGraphSeries(row.Name, player.Color, armyCopy));
				}
			}
		}

		void PopulateGraphLegend(Widget legendContainer)
		{
			legendContainer.RemoveChildren();
			if (entries.Count == 0)
				return;

			const int Columns = 4;
			const int CellWidth = 142;
			const int RowHeight = 18;

			for (var i = 0; i < entries.Count; i++)
			{
				var entry = entries[i];
				var col = i % Columns;
				var row = i / Columns;
				var x = col * CellWidth;
				var y = (row * RowHeight) + 2;

				var swatch = new ColorBlockWidget(modData)
				{
					Bounds = new Rectangle(x + 2, y + 4, 10, 10),
					Color = entry.Player.Color
				};
				legendContainer.AddChild(swatch);

				var nameLabel = new LabelWidget
				{
					Bounds = new Rectangle(x + 16, y, CellWidth - 18, 16),
					Font = "Tiny",
					TextColor = Color.FromArgb(255, 240, 232, 210),
					Contrast = true,
					Text = TruncateName(entry.Row.Name, 16)
				};
				legendContainer.AddChild(nameLabel);
			}
		}

		void SelectTab(ScoreTab tab)
		{
			activeTab = tab;
			UpdateTabButtonColors();

			var isGraphs = tab == ScoreTab.Graphs;
			tableArea.Visible = !isGraphs;
			graphsArea.Visible = isGraphs;

			if (!isGraphs)
				RebuildTable();
		}

		void SelectBreakdown(BreakdownMode mode)
		{
			activeBreakdown = mode;
			UpdateBreakdownSubbarColors();
			if (activeTab == ScoreTab.Breakdown)
				RebuildTable();
		}

		void UpdateTabButtonColors()
		{
			tabOverview.TextColor = activeTab == ScoreTab.Overview ? ActiveTextColor : InactiveTextColor;
			tabBreakdown.TextColor = activeTab == ScoreTab.Breakdown ? ActiveTextColor : InactiveTextColor;
			tabCombat.TextColor = activeTab == ScoreTab.Combat ? ActiveTextColor : InactiveTextColor;
			tabEconomy.TextColor = activeTab == ScoreTab.Economy ? ActiveTextColor : InactiveTextColor;
			tabGraphs.TextColor = activeTab == ScoreTab.Graphs ? ActiveTextColor : InactiveTextColor;
			UpdateBreakdownSubbarColors();
		}

		void UpdateBreakdownSubbarColors()
		{
			subBuilt.TextColor = activeBreakdown == BreakdownMode.Built ? ActiveTextColor : InactiveTextColor;
			subKills.TextColor = activeBreakdown == BreakdownMode.Kills ? ActiveTextColor : InactiveTextColor;
			subLosses.TextColor = activeBreakdown == BreakdownMode.Losses ? ActiveTextColor : InactiveTextColor;
		}

		ColumnSpec[] GetActiveColumns(out int playerNameWidth)
		{
			switch (activeTab)
			{
				case ScoreTab.Breakdown:
					playerNameWidth = 144;
					return new[]
					{
						new ColumnSpec("Infantry", 202, 68),
						new ColumnSpec("Vehicles", 272, 68),
						new ColumnSpec("Air", 342, 54),
						new ColumnSpec("Buildings", 398, 78),
						new ColumnSpec("Total", 478, 66)
					};
				case ScoreTab.Combat:
					playerNameWidth = 136;
					return new[]
					{
						new ColumnSpec("Destroyed", 194, 86),
						new ColumnSpec("Lost", 282, 86),
						new ColumnSpec("Ratio", 370, 58),
						new ColumnSpec("APM", 430, 52),
						new ColumnSpec("Vision", 484, 60)
					};
				case ScoreTab.Economy:
					playerNameWidth = 132;
					return new[]
					{
						new ColumnSpec("Earned", 190, 84),
						new ColumnSpec("Spent", 276, 84),
						new ColumnSpec("Assets", 362, 74),
						new ColumnSpec("Cash", 438, 64),
						new ColumnSpec("Harv.", 504, 40)
					};
				default:
					playerNameWidth = 172;
					return new[]
					{
						new ColumnSpec("Kills", 230, 72),
						new ColumnSpec("Losses", 304, 72),
						new ColumnSpec("Built", 378, 72),
						new ColumnSpec("Score", 452, 92)
					};
			}
		}

		void RebuildTable()
		{
			var showSubbar = activeTab == ScoreTab.Breakdown;
			breakdownSubbar.Visible = showSubbar;
			columnHeaders.Bounds.Y = showSubbar ? 36 : 6;
			scoreList.Bounds.Y = showSubbar ? 62 : 32;
			scoreList.Bounds.Height = showSubbar ? 374 : 404;

			var columns = GetActiveColumns(out var playerNameWidth);
			playerColHeader.Bounds.Width = 50 + playerNameWidth;

			for (var i = 0; i < colHeaders.Length; i++)
			{
				if (i < columns.Length)
				{
					colHeaders[i].Visible = true;
					colHeaders[i].Text = columns[i].Header;
					colHeaders[i].Bounds.X = columns[i].X;
					colHeaders[i].Bounds.Width = columns[i].Width;
				}
				else
					colHeaders[i].Visible = false;
			}

			scoreList.RemoveChildren();
			var rowIndex = 0;

			foreach (var group in groupedRows)
			{
				if (group.ShowHeader)
				{
					var headerRow = teamHeaderTemplate.Clone();
					var teamName = headerRow.Get<LabelWidget>("TEAM_NAME");
					var teamLabelText = group.TeamNumber > 0 ? $"Team {group.TeamNumber}" : "No Team";
					teamName.Text = teamLabelText;
					teamName.GetText = () => teamLabelText;
					teamName.GetColor = () => teamName.TextColor;
					teamName.Bounds.Width = 50 + playerNameWidth;

					var teamValues = FormatTeamValues(group.Players);
					for (var i = 0; i < 5; i++)
					{
						var cell = headerRow.Get<LabelWidget>($"TEAM_VAL_{i}");
						if (i < columns.Length)
						{
							var valText = teamValues[i];
							cell.Visible = true;
							cell.Bounds.X = columns[i].X;
							cell.Bounds.Width = columns[i].Width;
							cell.Text = valText;
							cell.GetText = () => valText;
							cell.GetColor = () => cell.TextColor;
						}
						else
							cell.Visible = false;
					}

					scoreList.AddChild(headerRow);
				}

				foreach (var row in group.Players)
				{
					var entry = entryByRow[row];
					var rowWidget = playerRowTemplate.Clone();
					var box = rowWidget.Get<RA2ScoreBoxWidget>("ROW_BG");
					box.FillColor = (rowIndex++ % 2 == 0) ? EvenRowColor : OddRowColor;
					box.BorderColor = row.IsLocalPlayer ? LocalRowBorderColor : NormalRowBorderColor;

					var flag = rowWidget.Get<ImageWidget>("FLAG");
					flag.GetImageCollection = () => "flags";
					flag.GetImageName = () => ResolveFlagName(row.FactionInternalName);

					var nameLabel = rowWidget.Get<LabelWidget>("PLAYER_NAME");
					var displayName = TruncateName(row.Name, playerNameWidth / 8);
					var playerColor = entry.Player.Color;
					nameLabel.Bounds.Width = playerNameWidth;
					nameLabel.Text = displayName;
					nameLabel.GetText = () => displayName;
					nameLabel.TextColor = playerColor;
					nameLabel.GetColor = () => playerColor;

					var values = FormatPlayerValues(row);
					for (var i = 0; i < 5; i++)
					{
						var cell = rowWidget.Get<LabelWidget>($"VAL_{i}");
						if (i < columns.Length)
						{
							var valText = values[i];
							var cellColor = i == columns.Length - 1 ? ActiveTextColor : Color.White;
							cell.Visible = true;
							cell.Bounds.X = columns[i].X;
							cell.Bounds.Width = columns[i].Width;
							cell.Text = valText;
							cell.GetText = () => valText;
							cell.TextColor = cellColor;
							cell.GetColor = () => cellColor;
						}
						else
							cell.Visible = false;
					}

					scoreList.AddChild(rowWidget);
				}
			}

			scoreList.ScrollBar = scoreList.ContentHeight > scoreList.Bounds.Height
				? ScrollBar.Right
				: ScrollBar.Hidden;
			scoreList.ScrollToTop();
		}

		string[] FormatPlayerValues(RA2MatchScorePlayerRow row)
		{
			switch (activeTab)
			{
				case ScoreTab.Breakdown:
					return activeBreakdown switch
					{
						BreakdownMode.Kills => new[]
						{
							FormatInt(row.InfantryKilled),
							FormatInt(row.VehiclesKilled),
							FormatInt(row.AircraftKilled),
							FormatInt(row.BuildingsKilled),
							FormatInt(row.Kills)
						},
						BreakdownMode.Losses => new[]
						{
							FormatInt(row.InfantryDead),
							FormatInt(row.VehiclesDead),
							FormatInt(row.AircraftDead),
							FormatInt(row.BuildingsDead),
							FormatInt(row.Losses)
						},
						_ => new[]
						{
							FormatInt(row.InfantryBuilt),
							FormatInt(row.VehiclesBuilt),
							FormatInt(row.AircraftBuilt),
							FormatInt(row.BuildingsBuilt),
							FormatInt(row.Built)
						}
					};
				case ScoreTab.Combat:
					return new[]
					{
						RA2MatchScoreCalculator.FormatCurrency(row.KillsCost),
						RA2MatchScoreCalculator.FormatCurrency(row.DeathsCost),
						RA2MatchScoreCalculator.FormatRatio(row.KillsCost, row.DeathsCost),
						FormatInt(row.Apm),
						$"{row.VisionPercent}%"
					};
				case ScoreTab.Economy:
					return new[]
					{
						RA2MatchScoreCalculator.FormatCurrency(row.Earned),
						RA2MatchScoreCalculator.FormatCurrency(row.Spent),
						RA2MatchScoreCalculator.FormatCurrency(row.AssetsValue),
						RA2MatchScoreCalculator.FormatCurrency(row.CashAndResources),
						FormatInt(row.Harvesters)
					};
				default:
					return new[]
					{
						FormatInt(row.Kills),
						FormatInt(row.Losses),
						FormatInt(row.Built),
						FormatInt(row.Score)
					};
			}
		}

		string[] FormatTeamValues(List<RA2MatchScorePlayerRow> players)
		{
			switch (activeTab)
			{
				case ScoreTab.Breakdown:
					return activeBreakdown switch
					{
						BreakdownMode.Kills => new[]
						{
							FormatInt(players.Sum(p => p.InfantryKilled)),
							FormatInt(players.Sum(p => p.VehiclesKilled)),
							FormatInt(players.Sum(p => p.AircraftKilled)),
							FormatInt(players.Sum(p => p.BuildingsKilled)),
							FormatInt(players.Sum(p => p.Kills))
						},
						BreakdownMode.Losses => new[]
						{
							FormatInt(players.Sum(p => p.InfantryDead)),
							FormatInt(players.Sum(p => p.VehiclesDead)),
							FormatInt(players.Sum(p => p.AircraftDead)),
							FormatInt(players.Sum(p => p.BuildingsDead)),
							FormatInt(players.Sum(p => p.Losses))
						},
						_ => new[]
						{
							FormatInt(players.Sum(p => p.InfantryBuilt)),
							FormatInt(players.Sum(p => p.VehiclesBuilt)),
							FormatInt(players.Sum(p => p.AircraftBuilt)),
							FormatInt(players.Sum(p => p.BuildingsBuilt)),
							FormatInt(players.Sum(p => p.Built))
						}
					};
				case ScoreTab.Combat:
					var totalKillsCost = players.Sum(p => p.KillsCost);
					var totalDeathsCost = players.Sum(p => p.DeathsCost);
					return new[]
					{
						RA2MatchScoreCalculator.FormatCurrency(totalKillsCost),
						RA2MatchScoreCalculator.FormatCurrency(totalDeathsCost),
						RA2MatchScoreCalculator.FormatRatio(totalKillsCost, totalDeathsCost),
						FormatInt(players.Sum(p => p.Apm)),
						"-"
					};
				case ScoreTab.Economy:
					return new[]
					{
						RA2MatchScoreCalculator.FormatCurrency(players.Sum(p => p.Earned)),
						RA2MatchScoreCalculator.FormatCurrency(players.Sum(p => p.Spent)),
						RA2MatchScoreCalculator.FormatCurrency(players.Sum(p => p.AssetsValue)),
						RA2MatchScoreCalculator.FormatCurrency(players.Sum(p => p.CashAndResources)),
						FormatInt(players.Sum(p => p.Harvesters))
					};
				default:
					return new[]
					{
						FormatInt(players.Sum(p => p.Kills)),
						FormatInt(players.Sum(p => p.Losses)),
						FormatInt(players.Sum(p => p.Built)),
						FormatInt(players.Sum(p => p.Score))
					};
			}
		}

		static string FormatInt(int value)
		{
			return value.ToString("N0", CultureInfo.InvariantCulture);
		}

		static string TruncateName(string name, int maxChars)
		{
			if (string.IsNullOrEmpty(name) || maxChars <= 3 || name.Length <= maxChars)
				return name ?? string.Empty;

			return name[..(maxChars - 2)] + "..";
		}

		static string ResolveFlagName(string factionInternalName)
		{
			if (!string.IsNullOrEmpty(factionInternalName))
			{
				if (ChromeProvider.TryGetImage("flags", factionInternalName) != null)
					return factionInternalName;

				var mapped = RA2IngameFrameWidget.ResolveFlagImageName(factionInternalName);
				if (!string.IsNullOrEmpty(mapped) && ChromeProvider.TryGetImage("flags", mapped) != null)
					return mapped;
			}

			return "Random";
		}

		public override void Tick()
		{
			if (statusLabel == null)
				return;

			var hovered = Ui.MouseOverWidget?.Id;
			statusLabel.Text = hovered switch
			{
				"TAB_OVERVIEW" => "View match kills, losses, built, and score.",
				"TAB_BREAKDOWN" => "View infantry, vehicles, air, and buildings breakdown.",
				"TAB_COMBAT" => "View combat value, ratio, APM, and map vision.",
				"TAB_ECONOMY" => "View credits earned, spent, assets, and harvesters.",
				"TAB_GRAPHS" => "View income and army value over time.",
				"SUB_BUILT" => "Show units and buildings constructed by category.",
				"SUB_KILLS" => "Show enemy units and buildings destroyed by category.",
				"SUB_LOSSES" => "Show own units and buildings lost by category.",
				"RETURN_MAP_BUTTON" => "Return to the battlefield.",
				"REMATCH_BUTTON" => "Restart this skirmish match.",
				"CONTINUE_BUTTON" => "Leave this match and return to the menu.",
				_ => string.Empty
			};
		}
	}
}
