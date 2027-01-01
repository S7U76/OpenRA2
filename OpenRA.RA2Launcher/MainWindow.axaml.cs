#region Copyright & License Information
/*
 * Copyright (c) 2026 Sami Saad (S7U76) - OpenRA2 Launcher
 * Source code is licensed under the GNU General Public License v3.0 (see LICENSE).
 * Launcher icon/branding assets (Assets/openra2-icon.*) are All Rights Reserved (see BRANDING.md).
 */
#endregion

using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace OpenRA.RA2Launcher;

public sealed partial class MainWindow : Window
{
	public enum LauncherTab
	{
		Games,
		Mods,
		Maps,
		Settings
	}

	readonly record struct MapDirectoryEntry(
		string Title,
		string RelativePath,
		string Description,
		string AccentHex,
		Func<string> ResolvePath);

	readonly string rootDir;
	readonly LauncherSettings settings;
	readonly LauncherMusicPlayer music;
	readonly LauncherAudio audio;
	readonly MapDirectoryEntry[] mapEntries;

	List<DetectedMod> discoveredMods = new();
	LauncherTab activeTab = LauncherTab.Games;
	int selectedModIndex;
	bool suppressSettingEvents;
	bool isImporting;
	bool isCheckingUpdates;
	bool isDownloadingUpdate;
	UpdateInfo? availableUpdate;
	CancellationTokenSource? savedToastCts;
	CancellationTokenSource? updateCts;

	Bitmap? ra2BgBitmap;
	Bitmap? yrBgBitmap;
	Bitmap? brandIconBitmap;
	Bitmap? launcherBgBitmap;
	Bitmap? radarEmblemBitmap;

	public MainWindow()
		: this(Program.RootDir)
	{
	}

	public MainWindow(string rootDir)
	{
		this.rootDir = string.IsNullOrEmpty(rootDir) ? Environment.CurrentDirectory : rootDir;
		InitializeComponent();

		settings = LauncherSettings.Load(this.rootDir);
		music = new LauncherMusicPlayer(this.rootDir, settings.AudioEnabled);
		audio = new LauncherAudio(this.rootDir, music, settings.AudioEnabled);

		var standalone = Program.IsStandaloneRelease(this.rootDir);
		mapEntries =
		[
			new("Red Alert 2 — System Maps", "mods/ra2/maps", "Built-in campaign and skirmish maps for Red Alert 2", "#CC222A", () => Path.Combine(this.rootDir, "mods", "ra2", "maps")),
			new("Yuri's Revenge — System Maps", "mods/yr/maps", "Expansion maps and Yuri's Revenge skirmish arenas", "#5C62F6", () => Path.Combine(this.rootDir, "mods", "yr", "maps")),
			new("User Maps Folder", standalone ? Program.GetDisplayPath("LocalAppData\\OpenRA2\\maps", "~/.config/openra2/maps") : Program.GetDisplayPath("AppData\\OpenRA\\maps", "~/.config/openra/maps"), "Custom downloaded and editor-created multiplayer maps", "#10B981", GetUserMapsFolder),
			new("External Mods Folder", standalone ? Program.GetDisplayPath("LocalAppData\\OpenRA2\\Content\\mods", "~/.config/openra2/Content/mods") : Program.GetDisplayPath("AppData\\OpenRA\\Content\\mods", "~/.config/openra/Content/mods"), "HD packs, Mental Omega, and third-party mod overlays", "#F59E0B", () => ModCatalog.GetPrimaryModsFolder(this.rootDir)),
			new("Launcher Assets Folder", standalone ? "Assets" : "OpenRA.RA2Launcher/Assets", "Custom card backgrounds and launcher icon assets", "#38BDF8", GetAssetsFolder)
		];

		LoadWindowIconAndArt();
		BuildMapsCards();
		ReloadMods();
		SyncSettingsControls();
		UpdateEngineAndImportStatus();
		UpdateAudioButtonVisual();
		UpdateGameCardBadges();
		UpdateStatusText.Text = $"Installed version: {UpdateChecker.GetCurrentVersionLabel(this.rootDir)}";

		KeyDown += OnWindowKeyDown;
		PropertyChanged += (_, e) =>
		{
			if (e.Property == WindowStateProperty)
			{
				MaxRestorePath.Data = Geometry.Parse(WindowState == WindowState.Maximized
					? "M2.5,0.5 L9.5,0.5 L9.5,7.5 M0.5,2.5 L7.5,2.5 L7.5,9.5 L0.5,9.5 Z"
					: "M0.5,0.5 L9.5,0.5 L9.5,9.5 L0.5,9.5 Z");
			}
		};
		Opened += (_, _) =>
		{
			if (settings.CheckForUpdates && Program.IsStandaloneRelease(this.rootDir))
				_ = CheckForUpdatesAsync(userInitiated: false);
		};
		Closed += OnWindowClosed;
	}

	void OnWindowClosed(object? sender, EventArgs e)
	{
		savedToastCts?.Cancel();
		savedToastCts?.Dispose();
		updateCts?.Cancel();
		updateCts?.Dispose();
		music.Dispose();
		audio.Dispose();
		ra2BgBitmap?.Dispose();
		yrBgBitmap?.Dispose();
		brandIconBitmap?.Dispose();
		launcherBgBitmap?.Dispose();
		radarEmblemBitmap?.Dispose();
	}

	void LoadWindowIconAndArt()
	{
		launcherBgBitmap = TryLoadBitmapFromCandidates(
		[
			Path.Combine(rootDir, "OpenRA.RA2Launcher", "Assets", "openra2-launcher-bg.jpg"),
			Path.Combine(AppContext.BaseDirectory, "Assets", "openra2-launcher-bg.jpg")
		]) ?? TryLoadEmbeddedAssetBitmap("avares://RA2Launcher/Assets/openra2-launcher-bg.jpg");

		if (launcherBgBitmap != null)
			LauncherBgImage.Source = launcherBgBitmap;

		radarEmblemBitmap = TryLoadBitmapFromCandidates(
		[
			Path.Combine(rootDir, "OpenRA.RA2Launcher", "Assets", "openra2-radar-emblem.png"),
			Path.Combine(AppContext.BaseDirectory, "Assets", "openra2-radar-emblem.png")
		]) ?? TryLoadEmbeddedAssetBitmap("avares://RA2Launcher/Assets/openra2-radar-emblem.png");

		LiveRadarOverlay.EmblemBitmap = radarEmblemBitmap;

		brandIconBitmap = TryLoadBitmapFromCandidates(
		[
			Path.Combine(rootDir, "OpenRA.RA2Launcher", "Assets", "openra2-icon.png"),
			Path.Combine(AppContext.BaseDirectory, "Assets", "openra2-icon.png"),
			Path.Combine(rootDir, "mods", "ra2", "icon.png")
		]) ?? TryLoadEmbeddedAssetBitmap("avares://RA2Launcher/Assets/openra2-icon.png");

		if (brandIconBitmap != null)
		{
			BrandIconImage.Source = brandIconBitmap;
			Icon = new WindowIcon(brandIconBitmap);
		}
		else
		{
			var icoPath = new[]
			{
				Path.Combine(rootDir, "OpenRA.RA2Launcher", "Assets", "openra2-icon.ico"),
				Path.Combine(AppContext.BaseDirectory, "Assets", "openra2-icon.ico")
			}.FirstOrDefault(File.Exists);

			if (icoPath != null)
			{
				try
				{
					Icon = new WindowIcon(icoPath);
				}
				catch
				{
					// Ignore icon load errors on platforms that prefer PNG.
				}
			}
		}

		ReloadCardArtwork();
	}

	void ReloadCardArtwork()
	{
		ra2BgBitmap?.Dispose();
		yrBgBitmap?.Dispose();

		ra2BgBitmap = LoadReleaseArtBitmap(Path.Combine("uibits", "launcher-ra2-bg.png"), "launcher-ra2-bg.png");
		yrBgBitmap = LoadReleaseArtBitmap(Path.Combine("yr", "uibits", "launcher-yr-bg.png"), "launcher-yr-bg.png");

		Ra2ArtImage.Source = WrapBorderlessImage(ra2BgBitmap);
		YrArtImage.Source = WrapBorderlessImage(yrBgBitmap);
	}

	static IImage? WrapBorderlessImage(Bitmap? bmp)
	{
		if (bmp == null)
			return null;

		// Trim the 10px silver metallic dialog bevel if loading an uncropped 632x568 retail menu backdrop.
		var px = bmp.PixelSize;
		if (px.Width == 632 && px.Height == 568)
			return new CroppedBitmap(bmp, new PixelRect(10, 10, px.Width - 20, px.Height - 20));

		return bmp;
	}

	Bitmap? LoadReleaseArtBitmap(string releaseArtRelativePath, string fallbackAssetName)
	{
		var supportDir = Program.GetSupportDir(rootDir);
		var standaloneSupport = Program.GetDefaultStandaloneSupportDir();

		string[] candidates =
		[
			Path.Combine(supportDir, "Content", "ReleaseArt", "current", releaseArtRelativePath),
			Path.Combine(standaloneSupport, "Content", "ReleaseArt", "current", releaseArtRelativePath),
			Path.Combine(rootDir, "OpenRA.RA2Launcher", "Assets", fallbackAssetName),
			Path.Combine(AppContext.BaseDirectory, "Assets", fallbackAssetName)
		];

		return TryLoadBitmapFromCandidates(candidates);
	}

	static Bitmap? TryLoadBitmapFromCandidates(string[] candidates)
	{
		foreach (var path in candidates)
		{
			if (!File.Exists(path))
				continue;

			try
			{
				var bytes = File.ReadAllBytes(path);
				using var ms = new MemoryStream(bytes, writable: false);
				return new Bitmap(ms);
			}
			catch
			{
				// Try next candidate.
			}
		}

		return null;
	}

	static Bitmap? TryLoadEmbeddedAssetBitmap(string avaresUri)
	{
		try
		{
			var uri = new Uri(avaresUri);
			if (!AssetLoader.Exists(uri))
				return null;

			using var stream = AssetLoader.Open(uri);
			return new Bitmap(stream);
		}
		catch
		{
			return null;
		}
	}

	void UpdateEngineAndImportStatus()
	{
		var engineReady = Program.IsEngineReady(rootDir);
		EngineStatusDot.Fill = Brush.Parse(engineReady ? "#22C55E" : "#F59E0B");
		EngineStatusText.Text = engineReady ? "Engine Ready" : "Engine Not Built";

		var hasAssets = Program.HasImportedAssets(rootDir);
		MissingAssetsBanner.IsVisible = !hasAssets;
		if (!isImporting)
		{
			ImportStatusText.Text = hasAssets
				? $"Retail assets imported in {Program.GetSupportDir(rootDir)}. You can re-import anytime."
				: "Retail assets not found yet. Select your official Red Alert 2 / Yuri's Revenge installation folder.";
		}
	}

	void SwitchTab(LauncherTab tab)
	{
		if (activeTab == tab)
			return;

		activeTab = tab;
		if (tab != LauncherTab.Games)
		{
			music.SetHoverTheme(LauncherMusicPlayer.ActiveTheme.None);
			LiveRadarOverlay.SetHoverTheme(RadarHoverTheme.None);
		}
		if (tab == LauncherTab.Mods)
			ReloadMods();

		GamesPanel.IsVisible = tab == LauncherTab.Games;
		ModsPanel.IsVisible = tab == LauncherTab.Mods;
		MapsPanel.IsVisible = tab == LauncherTab.Maps;
		SettingsPanel.IsVisible = tab == LauncherTab.Settings;
		LauncherBgTabDim.IsVisible = tab != LauncherTab.Games;

		SetTabActiveClass(TabGamesBtn, tab == LauncherTab.Games);
		SetTabActiveClass(TabModsBtn, tab == LauncherTab.Mods);
		SetTabActiveClass(TabMapsBtn, tab == LauncherTab.Maps);
		SetTabActiveClass(TabSettingsBtn, tab == LauncherTab.Settings);
	}

	static void SetTabActiveClass(Button btn, bool active)
	{
		if (active)
		{
			if (!btn.Classes.Contains("active"))
				btn.Classes.Add("active");
		}
		else
		{
			btn.Classes.Remove("active");
		}
	}

	void ReloadMods()
	{
		discoveredMods = ModCatalog.DiscoverMods(rootDir);
		var activeId = settings.ActiveExternalMod?.Trim() ?? "";
		selectedModIndex = discoveredMods.FindIndex(m => m.Id.Equals(activeId, StringComparison.OrdinalIgnoreCase));
		if (selectedModIndex < 0)
			selectedModIndex = 0;

		RebuildModListUi();
		UpdateGameCardBadges();
	}

	void RebuildModListUi()
	{
		ModListContainer.Children.Clear();
		var activeId = settings.ActiveExternalMod?.Trim() ?? "";

		for (var i = 0; i < discoveredMods.Count; i++)
		{
			var mod = discoveredMods[i];
			var idx = i;
			var isActive = mod.Id.Equals(activeId, StringComparison.OrdinalIgnoreCase);
			var isSelected = idx == selectedModIndex;

			var rowBorder = new Border();
			rowBorder.Classes.Add("mod-row");
			if (isSelected)
				rowBorder.Classes.Add("selected");

			var rowGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };

			var radioOuter = new Border
			{
				Width = 16,
				Height = 16,
				CornerRadius = new CornerRadius(8),
				BorderThickness = new Thickness(1.6),
				BorderBrush = Brush.Parse(isActive ? "#22C55E" : "#3E4862"),
				VerticalAlignment = VerticalAlignment.Center,
				Margin = new Thickness(0, 0, 12, 0),
				Child = isActive
					? new Border
					{
						Width = 8,
						Height = 8,
						CornerRadius = new CornerRadius(4),
						Background = Brush.Parse("#22C55E"),
						HorizontalAlignment = HorizontalAlignment.Center,
						VerticalAlignment = VerticalAlignment.Center
					}
					: null
			};
			Grid.SetColumn(radioOuter, 0);

			var titlePanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
			titlePanel.Children.Add(new TextBlock
			{
				Text = mod.Title,
				FontSize = 13.5,
				FontWeight = FontWeight.SemiBold,
				Foreground = Brush.Parse("#F3F5FA")
			});
			titlePanel.Children.Add(new TextBlock
			{
				Text = mod.Description,
				FontSize = 11.5,
				Foreground = Brush.Parse("#94A0B8"),
				TextTrimming = TextTrimming.CharacterEllipsis
			});
			Grid.SetColumn(titlePanel, 1);

			var tagPill = new Border
			{
				Background = Brush.Parse("#191E2B"),
				BorderBrush = Brush.Parse("#2E3548"),
				BorderThickness = new Thickness(1),
				CornerRadius = new CornerRadius(11),
				Padding = new Thickness(10, 3),
				Margin = new Thickness(10, 0),
				VerticalAlignment = VerticalAlignment.Center,
				Child = new TextBlock
				{
					Text = mod.Tags,
					FontSize = 10.5,
					Foreground = Brush.Parse("#94A0B8")
				}
			};
			Grid.SetColumn(tagPill, 2);

			var activateBtn = new Button
			{
				Content = isActive ? "Active" : "Activate",
				MinWidth = 84,
				HorizontalContentAlignment = HorizontalAlignment.Center,
				VerticalAlignment = VerticalAlignment.Center,
				IsEnabled = !isActive
			};
			activateBtn.Classes.Add("surface-btn");
			activateBtn.Click += (_, _) =>
			{
				audio.PlayClick();
				ActivateMod(mod.Id);
			};
			Grid.SetColumn(activateBtn, 3);

			rowGrid.Children.Add(radioOuter);
			rowGrid.Children.Add(titlePanel);
			rowGrid.Children.Add(tagPill);
			rowGrid.Children.Add(activateBtn);

			rowBorder.Child = rowGrid;
			rowBorder.PointerPressed += (_, _) =>
			{
				audio.PlayClick();
				selectedModIndex = idx;
				RebuildModListUi();
			};

			ModListContainer.Children.Add(rowBorder);
		}

		UpdateSelectedModDetails();
	}

	void UpdateSelectedModDetails()
	{
		if (selectedModIndex < 0 || selectedModIndex >= discoveredMods.Count)
			return;

		var mod = discoveredMods[selectedModIndex];
		SelectedModTitle.Text = mod.Title;
		SelectedModDesc.Text = mod.Description;
		SelectedModCompat.Text = ModCatalog.GetBaseCompatibilityNote(mod);
	}

	void ActivateMod(string modId)
	{
		settings.ActiveExternalMod = modId;
		settings.Save(rootDir);
		var idx = discoveredMods.FindIndex(m => m.Id.Equals(modId, StringComparison.OrdinalIgnoreCase));
		if (idx >= 0)
			selectedModIndex = idx;

		RebuildModListUi();
		UpdateGameCardBadges();
	}

	void UpdateGameCardBadges()
	{
		var active = ModCatalog.FindActive(discoveredMods, settings.ActiveExternalMod);
		var hasActiveMod = active != null && !string.IsNullOrEmpty(active.Id);
		ModsActiveDot.IsVisible = hasActiveMod;

		var modName = !hasActiveMod ? "Vanilla" : active!.Title;
		if (modName.Length > 16)
			modName = modName[..15] + "…";
		TopModPillText.Text = $"Mod: {modName}";

		var appliesRa2 = ModCatalog.AppliesToGame(active, "ra2");
		Ra2ModBadge.IsVisible = appliesRa2;
		Ra2ModBadgeText.Text = appliesRa2 ? active!.Title.ToUpperInvariant() : "";

		var appliesYr = ModCatalog.AppliesToGame(active, "yr");
		YrModBadge.IsVisible = appliesYr;
		YrModBadgeText.Text = appliesYr ? active!.Title.ToUpperInvariant() : "";
	}

	void BuildMapsCards()
	{
		MapsCardsContainer.Children.Clear();
		foreach (var entry in mapEntries)
		{
			var captured = entry;
			var card = new Border
			{
				Width = 490,
				Margin = new Thickness(0, 0, 16, 16),
				Padding = new Thickness(18, 16)
			};
			card.Classes.Add("map-card");

			var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("4,*,Auto") };

			var accentBar = new Border
			{
				Width = 4,
				CornerRadius = new CornerRadius(2),
				Background = Brush.Parse(captured.AccentHex),
				Margin = new Thickness(0, 2, 14, 2)
			};
			Grid.SetColumn(accentBar, 0);

			var textStack = new StackPanel { Spacing = 4, Margin = new Thickness(14, 0, 12, 0) };
			textStack.Children.Add(new TextBlock
			{
				Text = captured.Title,
				FontSize = 14,
				FontWeight = FontWeight.SemiBold,
				Foreground = Brush.Parse("#F3F5FA")
			});
			textStack.Children.Add(new TextBlock
			{
				Text = captured.Description,
				FontSize = 12,
				Foreground = Brush.Parse("#94A0B8"),
				TextWrapping = TextWrapping.Wrap
			});
			textStack.Children.Add(new TextBlock
			{
				Text = captured.RelativePath,
				FontSize = 11.5,
				FontFamily = new FontFamily("Cascadia Code, Consolas, JetBrains Mono, Menlo, monospace"),
				Foreground = Brush.Parse("#687288"),
				Margin = new Thickness(0, 2, 0, 0)
			});
			Grid.SetColumn(textStack, 1);

			var openCue = new TextBlock
			{
				Text = "Open →",
				FontSize = 12,
				Foreground = Brush.Parse("#94A0B8"),
				VerticalAlignment = VerticalAlignment.Center
			};
			Grid.SetColumn(openCue, 2);

			grid.Children.Add(accentBar);
			grid.Children.Add(textStack);
			grid.Children.Add(openCue);
			card.Child = grid;

			card.PointerPressed += (_, _) =>
			{
				audio.PlayClick();
				ModCatalog.OpenFolder(captured.ResolvePath());
			};

			MapsCardsContainer.Children.Add(card);
		}
	}

	void SyncSettingsControls()
	{
		suppressSettingEvents = true;
		CloseOnLaunchToggle.IsChecked = settings.CloseOnLaunch;
		AudioEnabledToggle.IsChecked = settings.AudioEnabled;
		CheckForUpdatesToggle.IsChecked = settings.CheckForUpdates;
		ExtraArgsTextBox.Text = settings.ExtraLaunchArgs;
		UpdateWindowModeButtons();
		suppressSettingEvents = false;
	}

	void UpdateWindowModeButtons()
	{
		SetTabActiveClass(ModeDefaultBtn, settings.WindowMode == "Default");
		SetTabActiveClass(ModeFullscreenBtn, settings.WindowMode == "Fullscreen");
		SetTabActiveClass(ModeWindowedBtn, settings.WindowMode == "Windowed");
	}

	void UpdateAudioButtonVisual()
	{
		TopAudioPath.Data = Geometry.Parse(settings.AudioEnabled
			? "M3,9 L3,15 L7,15 L12,20 L12,4 L7,9 Z M16.5,12 C16.5,10.23 15.48,8.71 14,7.97 L14,16.02 C15.48,15.29 16.5,13.77 16.5,12 Z M14,3.23 L14,5.29 C16.89,6.15 19,8.83 19,12 C19,15.17 16.89,17.85 14,18.71 L14,20.77 C18.01,19.86 21,16.28 21,12 C21,7.72 18.01,4.14 14,3.23 Z"
			: "M3,9 L3,15 L7,15 L12,20 L12,4 L7,9 Z M16.5,8.5 L21.5,15.5 M21.5,8.5 L16.5,15.5");
		TopAudioPath.Fill = Brush.Parse(settings.AudioEnabled ? "#F3F5FA" : "#687288");
		TopAudioPath.Stroke = settings.AudioEnabled ? null : Brush.Parse("#687288");
		TopAudioPath.StrokeThickness = settings.AudioEnabled ? 0 : 1.6;
	}

	void ShowSavedToast()
	{
		savedToastCts?.Cancel();
		savedToastCts?.Dispose();
		savedToastCts = new CancellationTokenSource();
		var token = savedToastCts.Token;

		SavedToastBadge.IsVisible = true;
		_ = Task.Delay(2200, token).ContinueWith(t =>
		{
			if (!t.IsCanceled)
				Dispatcher.UIThread.Post(() => SavedToastBadge.IsVisible = false);
		}, TaskScheduler.Default);
	}

	void SetFooterNotice(string message, bool isError = false)
	{
		FooterNoticeText.Text = message;
		FooterNoticeText.Foreground = Brush.Parse(isError ? "#F87171" : "#4ADE80");
	}

	void LaunchSelectedMod(string modId, params string[] overrides)
	{
		music.SetHoverTheme(LauncherMusicPlayer.ActiveTheme.None);
		audio.PlayLaunch();

		var args = settings.BuildEngineArgs().ToList();
		foreach (var ov in overrides)
		{
			var eq = ov.IndexOf('=');
			if (eq > 0)
			{
				var prefix = ov[..(eq + 1)];
				args.RemoveAll(a => a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
			}

			args.Add(ov);
		}

		if (Program.LaunchMod(rootDir, modId, args.ToArray(), out var error))
		{
			if (settings.CloseOnLaunch)
				Close();
		}
		else if (!string.IsNullOrEmpty(error))
		{
			SetFooterNotice(error.Replace('\n', ' '), isError: true);
		}
	}

	string GetUserMapsFolder() => Path.Combine(Program.GetSupportDir(rootDir), "maps");

	string GetAssetsFolder()
	{
		var devAssets = Path.Combine(rootDir, "OpenRA.RA2Launcher", "Assets");
		return Directory.Exists(devAssets) ? devAssets : Path.Combine(AppContext.BaseDirectory, "Assets");
	}

	// Event handlers
	void OnTopBarPointerPressed(object? sender, PointerPressedEventArgs e)
	{
		if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.Source is Border or Grid or StackPanel or TextBlock)
			BeginMoveDrag(e);
	}

	void OnTopBarDoubleTapped(object? sender, TappedEventArgs e)
	{
		if (e.Source is Border or Grid)
			ToggleMaximize();
	}

	void ToggleMaximize()
	{
		WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
	}

	void OnMinimizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
	void OnMaximizeClick(object? sender, RoutedEventArgs e) => ToggleMaximize();
	void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

	void OnTabGamesClick(object? sender, RoutedEventArgs e) { audio.PlayClick(); SwitchTab(LauncherTab.Games); }
	void OnTabModsClick(object? sender, RoutedEventArgs e) { audio.PlayClick(); SwitchTab(LauncherTab.Mods); }
	void OnTabMapsClick(object? sender, RoutedEventArgs e) { audio.PlayClick(); SwitchTab(LauncherTab.Maps); }
	void OnTabSettingsClick(object? sender, RoutedEventArgs e) { audio.PlayClick(); SwitchTab(LauncherTab.Settings); }

	void OnRa2CardPointerEntered(object? sender, PointerEventArgs e)
	{
		audio.PlayHover();
		music.SetHoverTheme(LauncherMusicPlayer.ActiveTheme.RedAlert2);
		LiveRadarOverlay.SetHoverTheme(RadarHoverTheme.RedAlert2);
	}

	void OnYrCardPointerEntered(object? sender, PointerEventArgs e)
	{
		audio.PlayHover();
		music.SetHoverTheme(LauncherMusicPlayer.ActiveTheme.YurisRevenge);
		LiveRadarOverlay.SetHoverTheme(RadarHoverTheme.YurisRevenge);
	}

	void OnCardPointerExited(object? sender, PointerEventArgs e)
	{
		if (!Ra2Card.IsPointerOver && !YrCard.IsPointerOver)
		{
			music.SetHoverTheme(LauncherMusicPlayer.ActiveTheme.None);
			LiveRadarOverlay.SetHoverTheme(RadarHoverTheme.None);
		}
	}

	void OnLaunchRa2Click(object? sender, RoutedEventArgs e) => LaunchSelectedMod("ra2");
	void OnLaunchYrClick(object? sender, RoutedEventArgs e) => LaunchSelectedMod("yr");

	void OnRa2MoreClick(object? sender, RoutedEventArgs e) => ShowGameMoreMenu(Ra2MoreBtn, "ra2");
	void OnYrMoreClick(object? sender, RoutedEventArgs e) => ShowGameMoreMenu(YrMoreBtn, "yr");

	void ShowGameMoreMenu(Control anchor, string modId)
	{
		audio.PlayClick();
		var menu = new ContextMenu();
		var items = new List<object>
		{
			CreateMenuItem("Launch Windowed", () => LaunchSelectedMod(modId, "Graphics.Mode=Windowed")),
			CreateMenuItem("Launch Fullscreen", () => LaunchSelectedMod(modId, "Graphics.Mode=PseudoFullscreen")),
			CreateMenuItem("Launch Vanilla (Skip External Mod)", () => LaunchSelectedMod(modId, "Game.ExternalMod=")),
			new Separator(),
			CreateMenuItem("Open System Maps Folder", () => ModCatalog.OpenFolder(Path.Combine(rootDir, "mods", modId, "maps")))
		};
		menu.ItemsSource = items;
		menu.Open(anchor);
	}

	void OnTopModDropdownClick(object? sender, RoutedEventArgs e)
	{
		audio.PlayClick();
		var activeId = settings.ActiveExternalMod?.Trim() ?? "";
		var items = new List<object>();

		foreach (var mod in discoveredMods)
		{
			var captured = mod;
			var isActive = captured.Id.Equals(activeId, StringComparison.OrdinalIgnoreCase);
			var label = string.IsNullOrEmpty(captured.Id)
				? (isActive ? "✓  Vanilla (Base Game)" : "    Vanilla (Base Game)")
				: (isActive ? $"✓  {captured.Title}  ({captured.BaseMod.ToUpperInvariant()})" : $"    {captured.Title}  ({captured.BaseMod.ToUpperInvariant()})");

			items.Add(CreateMenuItem(label, () =>
			{
				audio.PlayClick();
				ActivateMod(captured.Id);
			}));
		}

		items.Add(new Separator());
		items.Add(CreateMenuItem("Open Mod Manager...", () =>
		{
			audio.PlayClick();
			SwitchTab(LauncherTab.Mods);
		}));
		items.Add(CreateMenuItem("Open Mods Folder", () =>
		{
			audio.PlayClick();
			ModCatalog.OpenFolder(ModCatalog.GetPrimaryModsFolder(rootDir));
		}));

		var menu = new ContextMenu { ItemsSource = items };
		menu.Open(TopModDropdownBtn);
	}

	void OnFooterMapsClick(object? sender, RoutedEventArgs e)
	{
		audio.PlayClick();
		var items = new List<object>();
		foreach (var entry in mapEntries)
		{
			var captured = entry;
			items.Add(CreateMenuItem(captured.Title, () =>
			{
				audio.PlayClick();
				ModCatalog.OpenFolder(captured.ResolvePath());
			}));
		}

		var menu = new ContextMenu { ItemsSource = items };
		menu.Open((Control)sender!);
	}

	static MenuItem CreateMenuItem(string header, Action action)
	{
		var item = new MenuItem { Header = header };
		item.Click += (_, _) => action();
		return item;
	}

	void OnToggleAudioClick(object? sender, RoutedEventArgs e)
	{
		settings.AudioEnabled = !settings.AudioEnabled;
		audio.Enabled = settings.AudioEnabled;
		music.Enabled = settings.AudioEnabled;
		settings.Save(rootDir);
		UpdateAudioButtonVisual();
		SyncSettingsControls();
		if (settings.AudioEnabled)
			audio.PlayClick();
		if (activeTab == LauncherTab.Settings)
			ShowSavedToast();
	}

	void OnModRefreshClick(object? sender, RoutedEventArgs e)
	{
		audio.PlayClick();
		ReloadMods();
	}

	void OnOpenModsFolderClick(object? sender, RoutedEventArgs e)
	{
		audio.PlayClick();
		ModCatalog.OpenFolder(ModCatalog.GetPrimaryModsFolder(rootDir));
	}

	void OnOpenSelectedModFolderClick(object? sender, RoutedEventArgs e)
	{
		audio.PlayClick();
		if (selectedModIndex >= 0 && selectedModIndex < discoveredMods.Count)
			ModCatalog.OpenFolder(discoveredMods[selectedModIndex].DirectoryPath);
	}

	void OnOpenAssetsFolderClick(object? sender, RoutedEventArgs e)
	{
		audio.PlayClick();
		ModCatalog.OpenFolder(GetAssetsFolder());
	}

	void OnCloseOnLaunchChanged(object? sender, RoutedEventArgs e)
	{
		if (suppressSettingEvents)
			return;

		audio.PlayClick();
		settings.CloseOnLaunch = CloseOnLaunchToggle.IsChecked ?? true;
		settings.Save(rootDir);
		ShowSavedToast();
	}

	void OnAudioToggleChanged(object? sender, RoutedEventArgs e)
	{
		if (suppressSettingEvents)
			return;

		settings.AudioEnabled = AudioEnabledToggle.IsChecked ?? true;
		audio.Enabled = settings.AudioEnabled;
		music.Enabled = settings.AudioEnabled;
		settings.Save(rootDir);
		UpdateAudioButtonVisual();
		if (settings.AudioEnabled)
			audio.PlayClick();
		ShowSavedToast();
	}

	void OnModeDefaultClick(object? sender, RoutedEventArgs e) => SetWindowMode("Default");
	void OnModeFullscreenClick(object? sender, RoutedEventArgs e) => SetWindowMode("Fullscreen");
	void OnModeWindowedClick(object? sender, RoutedEventArgs e) => SetWindowMode("Windowed");

	void SetWindowMode(string mode)
	{
		if (settings.WindowMode == mode)
			return;

		audio.PlayClick();
		settings.WindowMode = mode;
		settings.Save(rootDir);
		UpdateWindowModeButtons();
		ShowSavedToast();
	}

	void OnExtraArgsTextChanged(object? sender, TextChangedEventArgs e)
	{
		if (suppressSettingEvents)
			return;

		settings.ExtraLaunchArgs = (ExtraArgsTextBox.Text ?? "").Trim();
		settings.Save(rootDir);
		ShowSavedToast();
	}

	void OnResetDefaultsClick(object? sender, RoutedEventArgs e)
	{
		audio.PlayClick();
		settings.CloseOnLaunch = true;
		settings.AudioEnabled = true;
		settings.CheckForUpdates = true;
		settings.SkippedUpdateVersion = "";
		settings.WindowMode = "Fullscreen";
		settings.ExtraLaunchArgs = "";
		audio.Enabled = true;
		music.Enabled = true;
		settings.Save(rootDir);
		UpdateAudioButtonVisual();
		SyncSettingsControls();
		ShowSavedToast();
	}

	void OnCheckForUpdatesChanged(object? sender, RoutedEventArgs e)
	{
		if (suppressSettingEvents)
			return;

		audio.PlayClick();
		settings.CheckForUpdates = CheckForUpdatesToggle.IsChecked ?? true;
		settings.Save(rootDir);
		ShowSavedToast();
	}

	async void OnCheckUpdatesClick(object? sender, RoutedEventArgs e)
	{
		audio.PlayClick();
		await CheckForUpdatesAsync(userInitiated: true);
	}

	async Task CheckForUpdatesAsync(bool userInitiated)
	{
		if (isCheckingUpdates || isDownloadingUpdate)
			return;

		isCheckingUpdates = true;
		CheckUpdatesBtn.IsEnabled = false;
		if (userInitiated)
			UpdateStatusText.Text = "Checking GitHub for updates...";

		if (updateCts != null)
		{
			await updateCts.CancelAsync();
			updateCts.Dispose();
		}

		updateCts = new CancellationTokenSource();
		var ct = updateCts.Token;

		try
		{
			var info = await UpdateChecker.CheckForUpdateAsync(rootDir, ct);
			var installedLabel = UpdateChecker.GetCurrentVersionLabel(rootDir);

			if (info != null && info.IsUpdateAvailable)
			{
				var latestStr = UpdateChecker.FormatVersion(info.LatestVersion);
				availableUpdate = info;
				UpdateStatusText.Text = $"Update available: v{latestStr} (installed: {installedLabel})";

				var isSkipped = !userInitiated
					&& settings.SkippedUpdateVersion.Equals(latestStr, StringComparison.OrdinalIgnoreCase);
				if (!isSkipped)
				{
					UpdateBannerTitle.Text = $"OpenRA2 v{latestStr} is available";
					UpdateBannerSubtitle.Text = info.CanRunInstallerDirectly
						? $"You are running {installedLabel}. Click Update Now to download and run the new installer."
						: $"You are running {installedLabel}. Download the latest package from GitHub Releases.";
					UpdateNowBtn.Content = info.CanRunInstallerDirectly ? "Update Now" : "Download";
					UpdateBanner.IsVisible = true;
				}

				if (userInitiated)
					SetFooterNotice($"Update available: v{latestStr}", isError: false);
			}
			else
			{
				availableUpdate = null;
				UpdateBanner.IsVisible = false;
				UpdateStatusText.Text = $"You are up to date ({installedLabel}).";
				if (userInitiated)
					SetFooterNotice($"OpenRA2 is up to date ({installedLabel}).", isError: false);
			}
		}
		catch (OperationCanceledException)
		{
			// Launcher closed or restarted check.
		}
		catch (Exception ex)
		{
			if (userInitiated)
			{
				UpdateStatusText.Text = $"Update check failed: {ex.Message}";
				SetFooterNotice("Could not reach GitHub to check for updates.", isError: true);
			}
		}
		finally
		{
			isCheckingUpdates = false;
			CheckUpdatesBtn.IsEnabled = true;
		}
	}

	async void OnUpdateNowClick(object? sender, RoutedEventArgs e)
	{
		if (availableUpdate == null || isDownloadingUpdate)
			return;

		audio.PlayClick();

		if (!availableUpdate.CanRunInstallerDirectly)
		{
			UpdateChecker.OpenUrl(availableUpdate.AssetDownloadUrl ?? availableUpdate.ReleaseUrl);
			return;
		}

		isDownloadingUpdate = true;
		UpdateNowBtn.IsEnabled = false;
		CheckUpdatesBtn.IsEnabled = false;

		if (updateCts != null)
		{
			await updateCts.CancelAsync();
			updateCts.Dispose();
		}

		updateCts = new CancellationTokenSource();
		var ct = updateCts.Token;

		try
		{
			var targetUpdate = availableUpdate;
			var progress = new Progress<double>(p =>
			{
				var pct = (int)Math.Round(p * 100);
				Dispatcher.UIThread.Post(() =>
				{
					UpdateBannerSubtitle.Text = $"Downloading {targetUpdate.AssetName}... {pct}%";
					UpdateNowBtn.Content = $"{pct}%";
				});
			});

			UpdateBannerSubtitle.Text = $"Downloading {targetUpdate.AssetName}...";
			var installerPath = await UpdateChecker.DownloadInstallerAsync(targetUpdate, progress, ct);

			Process.Start(new ProcessStartInfo(installerPath) { UseShellExecute = true });
			Close();
		}
		catch (OperationCanceledException)
		{
			// Canceled on window close.
		}
		catch (Exception ex)
		{
			UpdateBannerSubtitle.Text = $"Download failed: {ex.Message}";
			UpdateNowBtn.Content = "Retry";
			SetFooterNotice("Failed to download update installer.", isError: true);
		}
		finally
		{
			isDownloadingUpdate = false;
			UpdateNowBtn.IsEnabled = true;
			CheckUpdatesBtn.IsEnabled = true;
		}
	}

	const string DiscordInviteUrl = "https://discord.gg/NNzSWsTbzq";

	void OnDiscordClick(object? sender, RoutedEventArgs e)
	{
		audio.PlayClick();
		UpdateChecker.OpenUrl(DiscordInviteUrl);
	}

	void OnReleaseNotesClick(object? sender, RoutedEventArgs e)
	{
		if (availableUpdate == null)
			return;

		audio.PlayClick();
		UpdateChecker.OpenUrl(availableUpdate.ReleaseUrl);
	}

	void OnDismissUpdateClick(object? sender, RoutedEventArgs e)
	{
		audio.PlayClick();
		if (availableUpdate != null)
		{
			settings.SkippedUpdateVersion = UpdateChecker.FormatVersion(availableUpdate.LatestVersion);
			settings.Save(rootDir);
		}

		UpdateBanner.IsVisible = false;
	}

	async void OnImportGameClick(object? sender, RoutedEventArgs e)
	{
		if (isImporting)
			return;

		audio.PlayClick();
		var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
		{
			Title = "Select Red Alert 2 / Yuri's Revenge Installation Folder",
			AllowMultiple = false
		});

		if (folders.Count == 0)
			return;

		var selectedPath = folders[0].TryGetLocalPath();
		if (string.IsNullOrWhiteSpace(selectedPath))
			return;

		isImporting = true;
		SettingsImportBtn.IsEnabled = false;
		ImportStatusText.Text = "Importing retail game files and generating assets... Please wait.";
		SetFooterNotice("Importing game files...", isError: false);

		var (success, message) = await Program.RunAssetImportAsync(rootDir, selectedPath);

		isImporting = false;
		SettingsImportBtn.IsEnabled = true;

		if (success)
		{
			settings.ContentDirectory = selectedPath;
			settings.Save(rootDir);
			ReloadCardArtwork();
			music.ReloadTracks(rootDir);
			UpdateEngineAndImportStatus();
			SetFooterNotice("Game files imported successfully.", isError: false);
		}
		else
		{
			ImportStatusText.Text = message;
			SetFooterNotice(message.Replace('\n', ' '), isError: true);
		}
	}

	void OnWindowKeyDown(object? sender, KeyEventArgs e)
	{
		if (ExtraArgsTextBox.IsFocused)
		{
			if (e.Key == Key.Escape)
				FocusManager?.ClearFocus();
			return;
		}

		switch (e.Key)
		{
			case Key.Escape:
				if (activeTab != LauncherTab.Games)
					SwitchTab(LauncherTab.Games);
				else if (WindowState == WindowState.Maximized)
					ToggleMaximize();
				else
					Close();
				break;
			case Key.F11:
				ToggleMaximize();
				break;
			case Key.M:
				OnToggleAudioClick(this, new RoutedEventArgs());
				break;
			case Key.D1:
				SwitchTab(LauncherTab.Games);
				break;
			case Key.D2:
				SwitchTab(LauncherTab.Mods);
				break;
			case Key.D3:
				SwitchTab(LauncherTab.Maps);
				break;
			case Key.D4:
				SwitchTab(LauncherTab.Settings);
				break;
		}
	}
}
