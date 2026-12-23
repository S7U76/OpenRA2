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
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Mods.RA2.Campaign;
using OpenRA.Mods.RA2.Mods;
using OpenRA.Network;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets.Logic
{
	public sealed class RA2CampaignBrowserLogic : ChromeLogic
	{
		enum CampaignTrack
		{
			Allies,
			Soviets,
			BootCamp
		}

		readonly ModData modData;
		readonly Action onStart;
		readonly Action onExit;
		readonly RA2CampaignProgress progress;
		readonly bool isYrMod;

		readonly List<MapPreview> alliedMissions = new();
		readonly List<MapPreview> sovietMissions = new();
		readonly List<MapPreview> bootCampMissions = new();

		readonly Widget selectRoot;
		readonly Widget briefingRoot;
		readonly RA2ShpImageWidget fsEmblem;
		readonly RA2ShpImageWidget previewShp;
		readonly MapPreviewWidget previewMap;
		readonly RA2ShpImageWidget briefLs800;
		readonly LabelWidget sidebarTitleLabel;
		readonly LabelWidget selectedCampaignLabel;
		readonly LabelWidget headerDifficultyLabel;
		readonly LabelWidget selectedMissionLabel;
		readonly LabelWidget missionStatusLabel;
		readonly LabelWidget missionSummaryLabel;
		readonly LabelWidget missionCountLabel;
		readonly LabelWidget helpLabel;
		readonly ScrollPanelWidget missionList;
		readonly Widget missionRowTemplate;
		readonly RA2ScoreBoxWidget unlockAllBg;
		readonly ButtonWidget unlockAllBtn;
		readonly ButtonWidget bootCampBtn;
		readonly RA2ScoreBoxWidget[] diffBgs;
		readonly ButtonWidget[] diffBtns;
		readonly LabelWidget briefTitleLabel;
		readonly LabelWidget briefDifficultyLabel;
		readonly LabelWidget briefText;
		readonly ScrollPanelWidget briefScroll;
		readonly ButtonWidget briefStartButton;
		readonly ButtonWidget briefBackButton;

		public const string DefaultCampaignGameSpeed = "fast";

		static readonly (string Id, string Display)[] Difficulties =
		{
			("easy", "Easy"),
			("normal", "Normal"),
			("hard", "Harder")
		};

		static readonly Color RowSelectedFill = Color.FromArgb(255, 122, 18, 18);
		static readonly Color RowSelectedBorder = Color.FromArgb(255, 255, 215, 70);
		static readonly Color RowUnlockedFill = Color.FromArgb(235, 34, 6, 6);
		static readonly Color RowUnlockedBorder = Color.FromArgb(255, 95, 24, 24);
		static readonly Color RowLockedFill = Color.FromArgb(215, 20, 5, 5);
		static readonly Color RowLockedBorder = Color.FromArgb(255, 62, 18, 18);

		static readonly Color TextSelected = Color.FromArgb(255, 255, 255, 180);
		static readonly Color TextUnlocked = Color.FromArgb(255, 230, 215, 200);
		static readonly Color TextLocked = Color.FromArgb(255, 130, 110, 105);
		static readonly Color BadgeCompleted = Color.FromArgb(255, 110, 235, 110);
		static readonly Color BadgeLocked = Color.FromArgb(255, 170, 95, 90);

		static readonly Color PillActiveFill = Color.FromArgb(255, 128, 18, 18);
		static readonly Color PillActiveBorder = Color.FromArgb(255, 255, 215, 70);
		static readonly Color PillIdleFill = Color.FromArgb(255, 56, 8, 8);
		static readonly Color PillIdleBorder = Color.FromArgb(255, 175, 45, 45);
		static readonly Color PillActiveText = Color.FromArgb(255, 255, 255, 160);
		static readonly Color PillIdleText = Color.FromArgb(255, 255, 230, 60);

		CampaignTrack selectedTrack = CampaignTrack.Allies;
		int alliedIndex;
		int sovietIndex;
		int bootCampIndex;
		int difficultyIndex = 1; // Normal default (original RA2 1.006)
		bool showingBriefing;
		bool disposed;

		List<MapPreview> CurrentList => selectedTrack switch
		{
			CampaignTrack.Soviets => sovietMissions,
			CampaignTrack.BootCamp => bootCampMissions,
			_ => alliedMissions
		};

		int CurrentIndex
		{
			get => selectedTrack switch
			{
				CampaignTrack.Soviets => sovietIndex,
				CampaignTrack.BootCamp => bootCampIndex,
				_ => alliedIndex
			};
			set
			{
				switch (selectedTrack)
				{
					case CampaignTrack.Soviets:
						sovietIndex = value;
						break;
					case CampaignTrack.BootCamp:
						bootCampIndex = value;
						break;
					default:
						alliedIndex = value;
						break;
				}
			}
		}

		MapPreview SelectedMap => CurrentList.Count > 0 ? CurrentList[Math.Clamp(CurrentIndex, 0, CurrentList.Count - 1)] : null;

		bool IsSelectedMissionUnlocked =>
			CurrentList.Count > 0 && IsMissionUnlocked(CurrentList, Math.Clamp(CurrentIndex, 0, CurrentList.Count - 1));

		[ObjectCreator.UseCtor]
		public RA2CampaignBrowserLogic(Widget widget, ModData modData, World world, Action onStart, Action onExit, string initialMap)
		{
			this.modData = modData;
			this.onStart = onStart;
			this.onExit = onExit;
			isYrMod = modData.Manifest.Id.Equals("yr", StringComparison.OrdinalIgnoreCase);
			progress = RA2CampaignProgress.LoadDefault();
			Game.BeforeGameStart += OnGameStart;

			LoadMissions();

			alliedIndex = progress.GetDefaultSelectedIndex(modData.Manifest.Id, GetMissionIds(alliedMissions));
			sovietIndex = progress.GetDefaultSelectedIndex(modData.Manifest.Id, GetMissionIds(sovietMissions));
			bootCampIndex = progress.GetDefaultSelectedIndex(modData.Manifest.Id, GetMissionIds(bootCampMissions));

			selectRoot = widget.Get("CAMPAIGN_SELECT_ROOT");
			briefingRoot = widget.Get("BRIEFING_ROOT");
			selectRoot.IsVisible = () => !showingBriefing;
			briefingRoot.IsVisible = () => showingBriefing;

			sidebarTitleLabel = selectRoot.Get<LabelWidget>("SIDEBAR_TITLE");
			sidebarTitleLabel.Text = isYrMod ? "YR Campaign" : "RA2 Campaign";

			fsEmblem = selectRoot.Get<RA2ShpImageWidget>("FS_EMBLEM");
			fsEmblem.IsHoveredOrActive = () => true;

			previewShp = selectRoot.Get<RA2ShpImageWidget>("MISSION_PREVIEW_SHP");
			previewMap = selectRoot.Get<MapPreviewWidget>("MISSION_PREVIEW_MAP");
			previewMap.Preview = () => SelectedMap;
			previewShp.IsVisible = () => previewShp.HasSprite;
			previewMap.IsVisible = () => !previewShp.HasSprite;

			selectedCampaignLabel = selectRoot.Get<LabelWidget>("SELECTED_CAMPAIGN_LABEL");
			headerDifficultyLabel = selectRoot.Get<LabelWidget>("HEADER_DIFFICULTY_LABEL");
			selectedMissionLabel = selectRoot.Get<LabelWidget>("SELECTED_MISSION_LABEL");
			missionStatusLabel = selectRoot.Get<LabelWidget>("MISSION_STATUS_LABEL");
			missionSummaryLabel = selectRoot.Get<LabelWidget>("MISSION_SUMMARY_LABEL");
			missionCountLabel = selectRoot.Get<LabelWidget>("MISSION_COUNT_LABEL");
			helpLabel = selectRoot.Get<LabelWidget>("HELP_LABEL");

			missionList = selectRoot.Get<ScrollPanelWidget>("MISSION_LIST");
			missionRowTemplate = missionList.Get("MISSION_ROW_TEMPLATE");
			missionList.RemoveChild(missionRowTemplate);

			unlockAllBg = selectRoot.Get<RA2ScoreBoxWidget>("UNLOCK_ALL_BG");
			unlockAllBtn = selectRoot.Get<ButtonWidget>("UNLOCK_ALL_TEST_BUTTON");
			unlockAllBtn.OnClick = () =>
			{
				progress.UnlockAllForTest = !progress.UnlockAllForTest;
				progress.Save();
				RefreshSelection();
			};

			diffBgs = new[]
			{
				selectRoot.Get<RA2ScoreBoxWidget>("DIFF_EASY_BG"),
				selectRoot.Get<RA2ScoreBoxWidget>("DIFF_NORMAL_BG"),
				selectRoot.Get<RA2ScoreBoxWidget>("DIFF_HARD_BG")
			};
			diffBtns = new[]
			{
				selectRoot.Get<ButtonWidget>("DIFF_EASY_BTN"),
				selectRoot.Get<ButtonWidget>("DIFF_NORMAL_BTN"),
				selectRoot.Get<ButtonWidget>("DIFF_HARD_BTN")
			};

			for (var i = 0; i < diffBtns.Length; i++)
			{
				var captured = i;
				diffBtns[i].OnClick = () =>
				{
					difficultyIndex = captured;
					RefreshSelection();
				};
			}

			var alliesBtn = selectRoot.Get<ButtonWidget>("ALLIES_SIDE_BUTTON");
			alliesBtn.OnClick = () =>
			{
				selectedTrack = CampaignTrack.Allies;
				RefreshSelection();
			};

			var sovietsBtn = selectRoot.Get<ButtonWidget>("SOVIETS_SIDE_BUTTON");
			sovietsBtn.OnClick = () =>
			{
				selectedTrack = CampaignTrack.Soviets;
				RefreshSelection();
			};

			bootCampBtn = selectRoot.Get<ButtonWidget>("BOOTCAMP_SIDE_BUTTON");
			bootCampBtn.IsVisible = () => !isYrMod && bootCampMissions.Count > 0;
			bootCampBtn.OnClick = () =>
			{
				selectedTrack = CampaignTrack.BootCamp;
				RefreshSelection();
			};

			var diffBtn = selectRoot.Get<ButtonWidget>("DIFFICULTY_BUTTON");
			diffBtn.GetText = () => Difficulties[difficultyIndex].Display;
			diffBtn.OnClick = () =>
			{
				difficultyIndex = (difficultyIndex + 1) % Difficulties.Length;
				RefreshSelection();
			};

			var startBtn = selectRoot.Get<ButtonWidget>("START_MISSION_BUTTON");
			startBtn.IsDisabled = () => SelectedMap == null || !IsSelectedMissionUnlocked;
			startBtn.OnClick = LaunchSelectedMission;

			var briefingBtn = selectRoot.Get<ButtonWidget>("BRIEFING_BUTTON");
			briefingBtn.IsDisabled = () => SelectedMap == null || !IsSelectedMissionUnlocked;
			briefingBtn.OnClick = OpenBriefing;

			var backBtn = selectRoot.Get<ButtonWidget>("BACK_BUTTON");
			backBtn.OnClick = () =>
			{
				Game.Disconnect();
				Ui.CloseWindow();
				onExit();
			};

			briefLs800 = briefingRoot.Get<RA2ShpImageWidget>("BRIEF_LS800");
			briefTitleLabel = briefingRoot.Get<LabelWidget>("BRIEF_TITLE_LABEL");
			briefDifficultyLabel = briefingRoot.Get<LabelWidget>("BRIEF_DIFFICULTY_LABEL");
			briefScroll = briefingRoot.Get<ScrollPanelWidget>("BRIEF_SCROLL");
			briefText = briefScroll.Get<LabelWidget>("BRIEF_TEXT");
			briefBackButton = briefingRoot.Get<ButtonWidget>("BRIEF_BACK_BUTTON");
			briefStartButton = briefingRoot.Get<ButtonWidget>("BRIEF_START_BUTTON");

			briefBackButton.OnClick = () => showingBriefing = false;
			briefStartButton.OnClick = LaunchSelectedMission;

			// Select initial map if provided
			if (!string.IsNullOrEmpty(initialMap))
			{
				var uid = modData.MapCache.GetUpdatedMap(initialMap);
				var aIdx = alliedMissions.FindIndex(m => m.Uid == uid);
				if (aIdx >= 0)
				{
					selectedTrack = CampaignTrack.Allies;
					alliedIndex = aIdx;
				}
				else
				{
					var sIdx = sovietMissions.FindIndex(m => m.Uid == uid);
					if (sIdx >= 0)
					{
						selectedTrack = CampaignTrack.Soviets;
						sovietIndex = sIdx;
					}
					else if (!isYrMod)
					{
						var bIdx = bootCampMissions.FindIndex(m => m.Uid == uid);
						if (bIdx >= 0)
						{
							selectedTrack = CampaignTrack.BootCamp;
							bootCampIndex = bIdx;
						}
					}
				}
			}

			RefreshSelection();
		}

		void LoadMissions()
		{
			var ordered = new List<(string Group, MapPreview Map)>();
			if (modData.Manifest.Missions.Length > 0)
			{
				var yaml = MiniYaml.Merge(modData.Manifest.Missions.Select(
					m => MiniYaml.FromStream(modData.DefaultFileSystem.Open(m), m)));
				foreach (var kv in yaml)
				{
					var paths = kv.Value.Nodes.Select(n => n.Key).ToList();
					var matches = modData.MapCache
						.Where(p => p.Class == MapClassification.System && p.Status == MapStatus.Available)
						.Select(p => new { Preview = p, Index = paths.IndexOf(Path.GetFileName(p.Package.Name)) })
						.Where(x => x.Index != -1)
						.OrderBy(x => x.Index)
						.Select(x => x.Preview);

					foreach (var m in matches)
						ordered.Add((kv.Key, m));
				}
			}

			foreach (var (group, map) in ordered)
			{
				if (group.Contains("Boot", StringComparison.OrdinalIgnoreCase))
				{
					if (!isYrMod)
						bootCampMissions.Add(map);
				}
				else if (group.Contains("Soviet", StringComparison.OrdinalIgnoreCase))
					sovietMissions.Add(map);
				else
					alliedMissions.Add(map);
			}
		}

		static List<string> GetMissionIds(List<MapPreview> maps) =>
			maps.Select(m => Path.GetFileName(m.Package.Name)).ToList();

		bool IsMissionUnlocked(List<MapPreview> maps, int index) =>
			progress.IsMissionUnlocked(modData.Manifest.Id, GetMissionIds(maps), index);

		void RefreshSelection()
		{
			var gamePrefix = isYrMod ? "YURI'S REVENGE" : "RED ALERT 2";
			var sideName = selectedTrack switch
			{
				CampaignTrack.Soviets => "SOVIET CAMPAIGN",
				CampaignTrack.BootCamp => "BOOT CAMP",
				_ => "ALLIED CAMPAIGN"
			};
			var activeMod = RA2ExternalModManager.ActiveMod;
			var modSuffix = activeMod != null ? $" [{activeMod.Title}]" : "";
			selectedCampaignLabel.Text = $"{gamePrefix} - {sideName}{modSuffix}";
			headerDifficultyLabel.Text = $"DIFFICULTY: {Difficulties[difficultyIndex].Display.ToUpperInvariant()}";

			var list = CurrentList;
			missionCountLabel.Text = selectedTrack == CampaignTrack.BootCamp
				? $"BOOT CAMP ({list.Count})"
				: $"MISSIONS ({list.Count})";

			UpdateEmblemAsset();
			UpdateDifficultyPills();
			UpdateUnlockAllButton();
			RebuildMissionRows();
			UpdateSelectedMissionDetails();
		}

		void UpdateEmblemAsset()
		{
			switch (selectedTrack)
			{
				case CampaignTrack.Soviets:
					fsEmblem.Bounds = new Rectangle(393, 64, 126, 84);
					fsEmblem.SetAsset("fsslg.shp", "fsscrn.pal", transparentIndex0: true);
					break;
				case CampaignTrack.BootCamp:
					fsEmblem.Bounds = new Rectangle(346, 78, 220, 54);
					fsEmblem.SetAsset("fsbclg.shp", "fsscrn.pal", transparentIndex0: true);
					break;
				default:
					fsEmblem.Bounds = new Rectangle(346, 76, 220, 56);
					fsEmblem.SetAsset("fsalg.shp", "fsscrn.pal", transparentIndex0: true);
					break;
			}
		}

		void UpdateDifficultyPills()
		{
			for (var i = 0; i < diffBgs.Length; i++)
			{
				var active = i == difficultyIndex;
				diffBgs[i].FillColor = active ? PillActiveFill : PillIdleFill;
				diffBgs[i].BorderColor = active ? PillActiveBorder : PillIdleBorder;
				diffBtns[i].TextColor = active ? PillActiveText : PillIdleText;
			}
		}

		void UpdateUnlockAllButton()
		{
			var unlockedAll = progress.UnlockAllForTest;
			unlockAllBg.FillColor = unlockedAll ? PillActiveFill : PillIdleFill;
			unlockAllBg.BorderColor = unlockedAll ? PillActiveBorder : PillIdleBorder;
			unlockAllBtn.TextColor = unlockedAll ? PillActiveText : PillIdleText;
			unlockAllBtn.Text = unlockedAll ? "Unlock All for Test: ON" : "Unlock All for Test";
		}

		void RebuildMissionRows()
		{
			missionList.RemoveChildren();
			var list = CurrentList;
			var ids = GetMissionIds(list);
			var currentIdx = list.Count > 0 ? Math.Clamp(CurrentIndex, 0, list.Count - 1) : -1;

			for (var i = 0; i < list.Count; i++)
			{
				var rowIndex = i;
				var map = list[i];
				var missionId = ids[i];
				var unlocked = progress.IsMissionUnlocked(modData.Manifest.Id, ids, i);
				var completedDiff = progress.GetCompletedDifficulty(modData.Manifest.Id, missionId);
				var selected = i == currentIdx;

				var row = missionRowTemplate.Clone();
				var bg = row.Get<RA2ScoreBoxWidget>("ROW_BG");
				var titleLabel = row.Get<LabelWidget>("ROW_TITLE");
				var statusLabel = row.Get<LabelWidget>("ROW_STATUS");
				var btn = row.Get<ButtonWidget>("ROW_BUTTON");

				bg.FillColor = selected ? RowSelectedFill : (unlocked ? RowUnlockedFill : RowLockedFill);
				bg.BorderColor = selected ? RowSelectedBorder : (unlocked ? RowUnlockedBorder : RowLockedBorder);

				var shortTitle = FormatRowMissionTitle(i + 1, map.Title);
				var titleColor = selected ? TextSelected : (unlocked ? TextUnlocked : TextLocked);
				titleLabel.Text = shortTitle;
				titleLabel.TextColor = titleColor;
				titleLabel.GetText = () => shortTitle;
				titleLabel.GetColor = () => titleColor;

				var badgeText = completedDiff != null ? "OK" : (unlocked ? "" : "LOCK");
				var badgeColor = completedDiff != null ? BadgeCompleted : BadgeLocked;
				statusLabel.Text = badgeText;
				statusLabel.TextColor = badgeColor;
				statusLabel.GetText = () => badgeText;
				statusLabel.GetColor = () => badgeColor;

				btn.OnClick = () =>
				{
					CurrentIndex = rowIndex;
					RefreshSelection();
				};

				missionList.AddChild(row);
			}

			missionList.Layout.AdjustChildren();
		}

		void UpdateSelectedMissionDetails()
		{
			var map = SelectedMap;
			if (map == null)
			{
				selectedMissionLabel.Text = selectedTrack == CampaignTrack.BootCamp
					? "Boot Camp missions not imported yet"
					: "No missions installed";
				missionStatusLabel.Text = "Run AssetGenerator / Installer to import campaign maps.";
				missionSummaryLabel.Text = "";
				previewShp.SetAsset("", "");
				return;
			}

			var list = CurrentList;
			var idx = Math.Clamp(CurrentIndex, 0, list.Count - 1);
			var missionId = Path.GetFileName(map.Package.Name);
			var unlocked = IsMissionUnlocked(list, idx);
			var completedDiff = progress.GetCompletedDifficulty(modData.Manifest.Id, missionId);

			var campInfo = map.WorldActorInfo?.TraitInfoOrDefault<RA2CampaignEngineInfo>();
			var missionData = map.WorldActorInfo?.TraitInfoOrDefault<MissionDataInfo>();
			var isSoviet = selectedTrack == CampaignTrack.Soviets ||
				(campInfo != null && campInfo.CampaignSide.Equals("Soviets", StringComparison.OrdinalIgnoreCase));

			var shp = !string.IsNullOrEmpty(campInfo?.LoadScreenImage)
				? campInfo.LoadScreenImage
				: (isSoviet ? "ls800s01.shp" : "ls800a01.shp");
			var pal = !string.IsNullOrEmpty(campInfo?.LoadScreenPalette)
				? campInfo.LoadScreenPalette
				: (isSoviet ? "ldscrns.pal" : "ldscrna.pal");
			previewShp.SetAsset(shp, pal);

			selectedMissionLabel.Text = map.Title;

			if (!unlocked)
			{
				missionStatusLabel.Text = $"LOCKED  |  Complete Mission {idx:D2} to unlock";
				missionStatusLabel.TextColor = BadgeLocked;
			}
			else if (completedDiff != null)
			{
				var niceDiff = completedDiff switch
				{
					"easy" => "Easy",
					"hard" => "Harder",
					_ => "Normal"
				};
				missionStatusLabel.Text = $"Completed ({niceDiff})  |  Mission {idx + 1} of {list.Count}";
				missionStatusLabel.TextColor = BadgeCompleted;
			}
			else
			{
				missionStatusLabel.Text = $"Ready to Deploy  |  Mission {idx + 1} of {list.Count}";
				missionStatusLabel.TextColor = Color.FromArgb(255, 255, 210, 120);
			}

			var rawSummary = !string.IsNullOrWhiteSpace(campInfo?.LoadBriefing)
				? campInfo.LoadBriefing
				: (missionData?.Briefing ?? "");
			rawSummary = rawSummary.Replace("\\n", "\n").Trim();

			if (!string.IsNullOrWhiteSpace(campInfo?.LoadMessage))
				rawSummary = string.IsNullOrEmpty(rawSummary) ? campInfo.LoadMessage : $"{campInfo.LoadMessage}\n{rawSummary}";

			var font = Game.Renderer.Fonts[missionSummaryLabel.Font];
			var wrapped = WidgetUtils.WrapText(rawSummary, missionSummaryLabel.Bounds.Width, font);
			var lines = wrapped.Split('\n');
			if (lines.Length > 6)
				wrapped = string.Join("\n", lines.Take(6));

			missionSummaryLabel.Text = wrapped;
		}

		static string FormatRowMissionTitle(int number, string fullTitle)
		{
			var cleaned = fullTitle ?? "";
			var colonIdx = cleaned.IndexOf(':');
			if (colonIdx > 0 && colonIdx < 16)
				cleaned = cleaned[(colonIdx + 1)..].Trim();

			if (cleaned.StartsWith("Operation:", StringComparison.OrdinalIgnoreCase))
				cleaned = cleaned["Operation:".Length..].Trim();

			var label = $"{number:D2}. {cleaned}";
			return label.Length > 26 ? label[..24] + ".." : label;
		}

		void OpenBriefing()
		{
			var map = SelectedMap;
			if (map == null || !IsSelectedMissionUnlocked)
				return;

			var campInfo = map.WorldActorInfo?.TraitInfoOrDefault<RA2CampaignEngineInfo>();
			var missionData = map.WorldActorInfo?.TraitInfoOrDefault<MissionDataInfo>();
			var isSoviet = selectedTrack == CampaignTrack.Soviets ||
				(campInfo != null && campInfo.CampaignSide.Equals("Soviets", StringComparison.OrdinalIgnoreCase));

			var shp = !string.IsNullOrEmpty(campInfo?.LoadScreenImage)
				? campInfo.LoadScreenImage
				: (isSoviet ? "ls800s01.shp" : "ls800a01.shp");
			var pal = !string.IsNullOrEmpty(campInfo?.LoadScreenPalette)
				? campInfo.LoadScreenPalette
				: (isSoviet ? "ldscrns.pal" : "ldscrna.pal");
			briefLs800.SetAsset(shp, pal);

			briefTitleLabel.Text = !string.IsNullOrEmpty(campInfo?.LoadMessage) ? campInfo.LoadMessage : map.Title;
			briefDifficultyLabel.Text = $"Difficulty: {Difficulties[difficultyIndex].Display}";

			var rawBrief = (missionData?.Briefing ?? campInfo?.LoadBriefing ?? "").Replace("\\n", "\n");
			var font = Game.Renderer.Fonts[briefText.Font];
			var wrapped = WidgetUtils.WrapText(rawBrief, briefText.Bounds.Width, font);
			briefText.Text = wrapped;
			briefText.Bounds.Height = Math.Max(260, font.Measure(wrapped).Y + 12);
			briefScroll.Layout.AdjustChildren();
			briefScroll.ScrollToTop();

			var btnBg = isSoviet ? "ra2-ingame-native-button-soviets" : "ra2-ingame-native-button-allies";
			briefBackButton.Background = btnBg;
			briefStartButton.Background = btnBg;

			var movies = RA2CampaignVideoHelper.ReadMapBasicMovies(map);
			if (!string.IsNullOrEmpty(movies.Intro) && !string.IsNullOrEmpty(movies.Brief) &&
				!movies.Intro.Equals(movies.Brief, StringComparison.OrdinalIgnoreCase))
			{
				RA2CampaignVideoHelper.PlayFullscreenMovie(movies.Intro, () =>
					RA2CampaignVideoHelper.PlayFullscreenMovie(movies.Brief, () => showingBriefing = true));
			}
			else
				RA2CampaignVideoHelper.PlayFullscreenMovie(movies.PreMissionMovie, () => showingBriefing = true);
		}

		void LaunchSelectedMission()
		{
			var map = SelectedMap;
			if (map == null || !IsSelectedMissionUnlocked)
				return;

			var uid = modData.MapCache.GetUpdatedMap(map.Uid);
			if (uid == null)
			{
				Game.Disconnect();
				Ui.CloseWindow();
				onExit();
				return;
			}

			var orders = new List<Order>
			{
				Order.Command($"option difficulty {Difficulties[difficultyIndex].Id}"),
				Order.Command($"option gamespeed {DefaultCampaignGameSpeed}"),
				Order.Command($"state {Session.ClientState.Ready}")
			};

			Game.CreateAndStartLocalServer(uid, orders);
		}

		void OnGameStart()
		{
			Ui.CloseWindow();
			onStart();
		}

		public override void Tick()
		{
			if (showingBriefing)
				return;

			var hovered = Ui.MouseOverWidget?.Id;
			helpLabel.Text = hovered switch
			{
				"ALLIES_SIDE_BUTTON" => "Select the Allied Campaign.",
				"SOVIETS_SIDE_BUTTON" => "Select the Soviet Campaign.",
				"BOOTCAMP_SIDE_BUTTON" => "Play Red Alert 2 Boot Camp training missions.",
				"DIFFICULTY_BUTTON" or "DIFF_EASY_BTN" or "DIFF_NORMAL_BTN" or "DIFF_HARD_BTN" =>
					$"Campaign difficulty: {Difficulties[difficultyIndex].Display}.",
				"START_MISSION_BUTTON" => IsSelectedMissionUnlocked
					? "Launch the selected mission immediately."
					: "Mission is locked. Complete the previous mission or click Unlock All for Test.",
				"BRIEFING_BUTTON" => IsSelectedMissionUnlocked
					? "Watch pre-mission video and view full briefing."
					: "Mission is locked. Complete the previous mission or click Unlock All for Test.",
				"UNLOCK_ALL_TEST_BUTTON" => progress.UnlockAllForTest
					? "Test unlock active: click to restore normal campaign progression lock."
					: "Temporarily unlock all campaign missions for testing.",
				"BACK_BUTTON" => "Return to Single Player menu.",
				_ => SelectedMap != null
					? $"Selected: {SelectedMap.Title}  |  Difficulty: {Difficulties[difficultyIndex].Display}"
					: "Select a campaign mission."
			};
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing && !disposed)
			{
				disposed = true;
				Game.BeforeGameStart -= OnGameStart;
			}

			base.Dispose(disposing);
		}
	}
}
