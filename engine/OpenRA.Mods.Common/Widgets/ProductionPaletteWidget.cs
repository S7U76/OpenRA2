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
using OpenRA.Mods.Common.Lint;
using OpenRA.Mods.Common.Orders;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Traits.Render;
using OpenRA.Network;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.Common.Widgets
{
	public class ProductionIcon
	{
		public ActorInfo Actor;
		public string Name;
		public HotkeyReference Hotkey;
		public Sprite Sprite;
		public PaletteReference Palette;
		public PaletteReference IconClockPalette;
		public PaletteReference IconDarkenPalette;
		public float2 Pos;
		public List<ProductionItem> Queued;
		public ProductionQueue ProductionQueue;
		public SupportPowerInstance SupportPower;
	}

	public class ProductionPaletteWidget : Widget
	{
		public enum ReadyTextStyleOptions { Solid, AlternatingColor, Blinking }
		public readonly ReadyTextStyleOptions ReadyTextStyle = ReadyTextStyleOptions.AlternatingColor;
		public readonly Color TextColor = Color.White;
		public readonly Color ReadyTextAltColor = Color.Gold;
		public readonly Color ReadyTextStripColor = Color.Transparent;
		public readonly int2 ReadyTextStripPadding = int2.Zero;
		public readonly int Columns = 3;
		public readonly int2 IconSize = new(64, 48);
		public readonly int2 IconMargin = int2.Zero;
		public readonly int2 IconSpriteOffset = int2.Zero;

		public readonly bool IncludeSupportPowers = false;
		public readonly string SupportPowerQueueGroup = "Support";

		public readonly float2 QueuedOffset = new(4, 2);
		public readonly TextAlign QueuedTextAlign = TextAlign.Left;

		public readonly string ClickSound = ChromeMetrics.Get<string>("ClickSound");
		public readonly string ClickDisabledSound = ChromeMetrics.Get<string>("ClickDisabledSound");
		public readonly string TooltipContainer;
		public readonly string TooltipTemplate = "PRODUCTION_TOOLTIP";
		public readonly string SupportPowerTooltipTemplate = "SUPPORT_POWER_TOOLTIP";

		// Note: LinterHotkeyNames assumes that these are disabled by default
		public readonly string HotkeyPrefix = null;
		public readonly int HotkeyCount = 0;
		public readonly HotkeyReference SelectProductionBuildingHotkey = new();
		protected virtual bool RequireBuildingPlacementClick => false;

		public readonly string ClockAnimation = "clock";
		public readonly string ClockSequence = "idle";
		public readonly string ClockPalette = "chrome";

		public readonly string NotBuildableAnimation = "clock";
		public readonly string NotBuildableSequence = "idle";
		public readonly string NotBuildablePalette = "chrome";

		public readonly string OverlayFont = "TinyBold";
		public readonly string SymbolsFont = "Symbols";

		public readonly bool DrawTime = true;

		public readonly string ReadyText = "";

		// Vertical nudge for the READY text from icon center; RA2 draws it toward the icon bottom.
		public readonly float2 ReadyTextOffset = float2.Zero;

		public readonly string HoldText = "";

		public readonly string InfiniteSymbol = "\u221E";

		public int DisplayedIconCount { get; private set; }
		public int TotalIconCount { get; private set; }
		public event Action<int, int> OnIconCountChanged = (a, b) => { };

		public ProductionIcon TooltipIcon { get; private set; }
		public Func<ProductionIcon> GetTooltipIcon;
		public readonly World World;
		readonly ModData modData;
		readonly OrderManager orderManager;

		public int MinimumRows = 4;
		public int MaximumRows = int.MaxValue;

		public bool MergeProductionGroup = false;

		public int IconRowOffset = 0;
		public int MaxIconRowOffset = int.MaxValue;

		readonly Lazy<TooltipContainerWidget> tooltipContainer;
		ProductionQueue currentQueue;
		HotkeyReference[] hotkeys;

		public ProductionQueue CurrentQueue
		{
			get => currentQueue;
			set
			{
				currentQueue = value;
				if (currentQueue != null)
					UpdateCachedProductionIconOverlays();

				RefreshIcons();
			}
		}

		public override Rectangle EventBounds => eventBounds;
		Dictionary<Rectangle, ProductionIcon> icons = new();
		Animation cantBuild;
		Animation clock;
		Rectangle eventBounds = Rectangle.Empty;

		readonly WorldRenderer worldRenderer;

		SpriteFont overlayFont, symbolFont;
		float2 iconOffset, holdOffset, readyOffset, timeOffset, infiniteOffset;

		Player cachedQueueOwner;
		IProductionIconOverlay[] pios;

		[CustomLintableHotkeyNames]
		public static IEnumerable<string> LinterHotkeyNames(MiniYamlNode widgetNode, Action<string> emitError)
		{
			var prefix = "";
			var prefixNode = widgetNode.Value.Nodes.FirstOrDefault(n => n.Key == "HotkeyPrefix");
			if (prefixNode != null)
				prefix = prefixNode.Value.Value;

			var count = 0;
			var countNode = widgetNode.Value.Nodes.FirstOrDefault(n => n.Key == "HotkeyCount");
			if (countNode != null)
				count = FieldLoader.GetValue<int>("HotkeyCount", countNode.Value.Value);

			if (count == 0)
				return Array.Empty<string>();

			if (string.IsNullOrEmpty(prefix))
				emitError($"{widgetNode.Location} must define HotkeyPrefix if HotkeyCount > 0.");

			return Exts.MakeArray(count, i => prefix + (i + 1).ToString("D2"));
		}

		readonly SupportPowerManager spm;

		public bool HasActiveSupportPowers => IncludeSupportPowers && spm != null && spm.Powers.Values.Any(p => !p.Disabled);
		public bool HasReadySupportPowers => IncludeSupportPowers && spm != null && spm.Powers.Values.Any(p => !p.Disabled && p.Ready);

		IEnumerable<SupportPowerInstance> ActiveSupportPowers
		{
			get
			{
				if (!IncludeSupportPowers || spm == null || CurrentQueue == null)
					return Enumerable.Empty<SupportPowerInstance>();

				var group = CurrentQueue.Info.Group ?? CurrentQueue.Info.Type;
				if (group != SupportPowerQueueGroup)
					return Enumerable.Empty<SupportPowerInstance>();

				return spm.Powers.Values.Where(p => !p.Disabled)
					.OrderBy(p => p.Info.SupportPowerPaletteOrder);
			}
		}

		[ObjectCreator.UseCtor]
		public ProductionPaletteWidget(ModData modData, OrderManager orderManager, World world, WorldRenderer worldRenderer)
		{
			this.modData = modData;
			this.orderManager = orderManager;
			World = world;
			this.worldRenderer = worldRenderer;
			spm = world.LocalPlayer?.PlayerActor.TraitOrDefault<SupportPowerManager>();
			GetTooltipIcon = () => TooltipIcon;
			tooltipContainer = Exts.Lazy(() =>
				Ui.Root.Get<TooltipContainerWidget>(TooltipContainer));
		}

		public override void Initialize(WidgetArgs args)
		{
			base.Initialize(args);

			clock = new Animation(World, ClockAnimation);
			cantBuild = new Animation(World, NotBuildableAnimation);
			cantBuild.PlayFetchIndex(NotBuildableSequence, () => 0);
			hotkeys = Exts.MakeArray(HotkeyCount,
				i => modData.Hotkeys[HotkeyPrefix + (i + 1).ToString("D2")]);

			overlayFont = Game.Renderer.Fonts[OverlayFont];
			Game.Renderer.Fonts.TryGetValue(SymbolsFont, out symbolFont);

			iconOffset = 0.5f * IconSize.ToFloat2() + IconSpriteOffset;
			holdOffset = iconOffset - overlayFont.Measure(HoldText) / 2;
			readyOffset = iconOffset - overlayFont.Measure(ReadyText) / 2 + ReadyTextOffset;

			if (ChromeMetrics.TryGet("InfiniteOffset", out infiniteOffset))
				infiniteOffset += QueuedOffset;
			else
				infiniteOffset = QueuedOffset;
		}

		public void ScrollDown()
		{
			if (CanScrollDown)
				IconRowOffset++;
		}

		public bool CanScrollDown
		{
			get
			{
				var totalRows = (TotalIconCount + Columns - 1) / Columns;

				return IconRowOffset < totalRows - MaxIconRowOffset;
			}
		}

		public void ScrollUp()
		{
			if (CanScrollUp)
				IconRowOffset--;
		}

		public bool CanScrollUp => IconRowOffset > 0;

		public void ScrollToTop()
		{
			IconRowOffset = 0;
		}

		IEnumerable<ProductionQueue> PaletteQueues()
		{
			if (CurrentQueue == null)
				return Enumerable.Empty<ProductionQueue>();

			if (!MergeProductionGroup)
				return new[] { CurrentQueue };

			var group = CurrentQueue.Info.Group ?? CurrentQueue.Info.Type;
			return CurrentQueue.Actor.TraitsImplementing<ProductionQueue>()
				.Where(q => (q.Info.Group ?? q.Info.Type) == group);
		}

		IEnumerable<(ProductionQueue Queue, ActorInfo Actor)> PaletteItems() =>
			PaletteQueues().SelectMany(q => q.AllItems().Select(a => (Queue: q, Actor: a)))
				.OrderBy(item => BuildPaletteOrderFor(item.Actor));

		public IEnumerable<ActorInfo> AllBuildables => PaletteItems().Select(item => item.Actor);

		protected virtual int BuildPaletteOrderFor(ActorInfo actor) => actor.TraitInfo<BuildableInfo>().BuildPaletteOrder;

		public override void Tick()
		{
			TotalIconCount = ActiveSupportPowers.Count() + AllBuildables.Count();

			if (CurrentQueue != null && !CurrentQueue.Actor.IsInWorld)
				CurrentQueue = null;

			if (CurrentQueue != null)
			{
				if (CurrentQueue.Actor.Owner != cachedQueueOwner)
					UpdateCachedProductionIconOverlays();

				RefreshIcons();
			}
		}

		public override void MouseEntered()
		{
			if (TooltipContainer != null)
				tooltipContainer.Value.SetTooltip(TooltipTemplate,
					new WidgetArgs() { { "player", World.LocalPlayer }, { "getTooltipIcon", GetTooltipIcon }, { "world", World } });
		}

		public override void MouseExited()
		{
			TooltipIcon = null;
			if (TooltipContainer != null)
				tooltipContainer.Value.RemoveTooltip();
		}

		public override bool HandleMouseInput(MouseInput mi)
		{
			var icon = icons.Where(i => i.Key.Contains(mi.Location))
				.Select(i => i.Value).FirstOrDefault();

			if (mi.Event == MouseInputEvent.Move)
			{
				if (icon != TooltipIcon)
				{
					TooltipIcon = icon;
					if (TooltipContainer != null)
					{
						if (icon?.SupportPower != null)
						{
							var spIcon = new SupportPowersWidget.SupportPowerIcon
							{
								Power = icon.SupportPower,
								Hotkey = icon.Hotkey
							};
							tooltipContainer.Value.SetTooltip(SupportPowerTooltipTemplate,
								new WidgetArgs() { { "world", World }, { "player", spm.Self.Owner }, { "getTooltipIcon", (Func<SupportPowersWidget.SupportPowerIcon>)(() => spIcon) } });
						}
						else if (icon != null)
						{
							tooltipContainer.Value.SetTooltip(TooltipTemplate,
								new WidgetArgs() { { "player", World.LocalPlayer }, { "getTooltipIcon", GetTooltipIcon }, { "world", World } });
						}
						else
						{
							tooltipContainer.Value.RemoveTooltip();
						}
					}
				}
			}

			if (mi.Event == MouseInputEvent.Scroll)
			{
				if (mi.Delta.Y < 0 && CanScrollDown)
				{
					ScrollDown();
					Ui.ResetTooltips();
					Game.Sound.PlayNotification(World.Map.Rules, World.LocalPlayer, "Sounds", ClickSound, null);
				}
				else if (mi.Delta.Y > 0 && CanScrollUp)
				{
					ScrollUp();
					Ui.ResetTooltips();
					Game.Sound.PlayNotification(World.Map.Rules, World.LocalPlayer, "Sounds", ClickSound, null);
				}
			}

			if (icon == null)
				return false;

			// Eat mouse-up events
			if (mi.Event != MouseInputEvent.Down)
				return true;

			return HandleEvent(icon, mi.Button, mi.Modifiers, cameoClicked: true);
		}

		protected bool PickUpCompletedBuildingIcon(ProductionIcon icon, ProductionItem item, bool cameoClicked = false)
		{
			if (icon.SupportPower != null || icon.Actor == null)
				return false;

			if (!World.Map.Rules.Actors.TryGetValue(icon.Name, out var actor))
				return false;

			if (item != null && item.Done && actor.HasTraitInfo<BuildingInfo>())
			{
				if (cameoClicked || !RequireBuildingPlacementClick)
					World.OrderGenerator = new PlaceBuildingOrderGenerator(icon.ProductionQueue, icon.Name, worldRenderer);

				return true;
			}

			return false;
		}

		public void PickUpCompletedBuilding()
		{
			if (RequireBuildingPlacementClick)
				return;

			foreach (var icon in icons.Values)
			{
				var item = icon.Queued.FirstOrDefault();
				if (PickUpCompletedBuildingIcon(icon, item))
					break;
			}
		}

		bool HandleLeftClick(ProductionItem item, ProductionIcon icon, int handleCount, Modifiers modifiers, bool cameoClicked)
		{
			if (PickUpCompletedBuildingIcon(icon, item, cameoClicked))
			{
				if (cameoClicked || !RequireBuildingPlacementClick)
					Game.Sound.PlayNotification(World.Map.Rules, World.LocalPlayer, "Sounds", ClickSound, null);

				return true;
			}

			if (item != null && item.Paused)
			{
				// Resume a paused item
				Game.Sound.PlayNotification(World.Map.Rules, World.LocalPlayer, "Sounds", ClickSound, null);
				Game.Sound.PlayNotification(World.Map.Rules, World.LocalPlayer, "Speech", icon.ProductionQueue.Info.QueuedAudio, World.LocalPlayer.Faction.InternalName);
				TextNotificationsManager.AddTransientLine(icon.ProductionQueue.Info.QueuedTextNotification, World.LocalPlayer);

				World.IssueOrder(Order.PauseProduction(icon.ProductionQueue.Actor, icon.Name, false));
				return true;
			}

			// Aircraft HQs at their limit: the icon is disabled.
			var buildable = icon.ProductionQueue.AtProducerCapacity() ? null : icon.ProductionQueue.BuildableItems().FirstOrDefault(a => a.Name == icon.Name);

			if (buildable != null)
			{
				// Queue a new item
				Game.Sound.PlayNotification(World.Map.Rules, World.LocalPlayer, "Sounds", ClickSound, null);
				var canQueue = icon.ProductionQueue.CanQueue(buildable, out var notification, out var textNotification);

				if (!icon.ProductionQueue.AllQueued().Any() || !canQueue)
				{
					Game.Sound.PlayNotification(World.Map.Rules, World.LocalPlayer, "Speech", notification, World.LocalPlayer.Faction.InternalName);
					TextNotificationsManager.AddTransientLine(textNotification, World.LocalPlayer);
				}

				if (canQueue)
				{
					var queued = !modifiers.HasModifier(Modifiers.Ctrl);
					World.IssueOrder(Order.StartProduction(icon.ProductionQueue.Actor, icon.Name, handleCount, queued));
					return true;
				}
			}
			else if (icon.ProductionQueue.Info.QueueLimit > 0 && icon.ProductionQueue.AllQueued().Count() >= icon.ProductionQueue.Info.QueueLimit)
			{
				// Greyed/unbuildable cameo clicked while the queue is full: same failure line as a rejected queue click.
				Game.Sound.PlayNotification(World.Map.Rules, World.LocalPlayer, "Speech", icon.ProductionQueue.Info.LimitedAudio, World.LocalPlayer.Faction.InternalName);
				TextNotificationsManager.AddTransientLine(icon.ProductionQueue.Info.LimitedTextNotification, World.LocalPlayer);
			}

			return false;
		}

		bool HandleRightClick(ProductionItem item, ProductionIcon icon, int handleCount)
		{
			if (item == null)
				return false;

			Game.Sound.PlayNotification(World.Map.Rules, World.LocalPlayer, "Sounds", ClickSound, null);

			if (icon.ProductionQueue.Info.DisallowPaused || item.Paused || item.Done || item.TotalCost == item.RemainingCost)
			{
				// Instantly cancel items that haven't started, have finished, or if the queue doesn't support pausing
				Game.Sound.PlayNotification(World.Map.Rules, World.LocalPlayer, "Speech", icon.ProductionQueue.Info.CancelledAudio, World.LocalPlayer.Faction.InternalName);
				TextNotificationsManager.AddTransientLine(icon.ProductionQueue.Info.CancelledTextNotification, World.LocalPlayer);

				World.IssueOrder(Order.CancelProduction(icon.ProductionQueue.Actor, icon.Name, handleCount));
			}
			else
			{
				// Pause an existing item
				Game.Sound.PlayNotification(World.Map.Rules, World.LocalPlayer, "Speech", icon.ProductionQueue.Info.OnHoldAudio, World.LocalPlayer.Faction.InternalName);
				TextNotificationsManager.AddTransientLine(icon.ProductionQueue.Info.OnHoldTextNotification, World.LocalPlayer);

				World.IssueOrder(Order.PauseProduction(icon.ProductionQueue.Actor, icon.Name, true));
			}

			return true;
		}

		bool HandleMiddleClick(ProductionItem item, ProductionIcon icon, int handleCount)
		{
			if (item == null)
				return false;

			// Directly cancel, skipping "on-hold"
			Game.Sound.PlayNotification(World.Map.Rules, World.LocalPlayer, "Sounds", ClickSound, null);
			Game.Sound.PlayNotification(World.Map.Rules, World.LocalPlayer, "Speech", icon.ProductionQueue.Info.CancelledAudio, World.LocalPlayer.Faction.InternalName);
			TextNotificationsManager.AddTransientLine(icon.ProductionQueue.Info.CancelledTextNotification, World.LocalPlayer);

			World.IssueOrder(Order.CancelProduction(icon.ProductionQueue.Actor, icon.Name, handleCount));

			return true;
		}

		bool HandleEvent(ProductionIcon icon, MouseButton btn, Modifiers modifiers, bool cameoClicked)
		{
			if (icon.SupportPower != null)
			{
				if (btn == MouseButton.Left)
				{
					if (!icon.SupportPower.Active)
					{
						Game.Sound.PlayToPlayer(SoundType.UI, spm.Self.Owner, icon.SupportPower.Info.InsufficientPowerSound);
						Game.Sound.PlayNotification(spm.Self.World.Map.Rules, spm.Self.Owner, "Speech",
							icon.SupportPower.Info.InsufficientPowerSpeechNotification, spm.Self.Owner.Faction.InternalName);
						TextNotificationsManager.AddTransientLine(icon.SupportPower.Info.InsufficientPowerTextNotification, spm.Self.Owner);
					}
					else
					{
						icon.SupportPower.Target();
					}
				}
				else if (btn == MouseButton.Right)
				{
					Game.Sound.PlayNotification(World.Map.Rules, World.LocalPlayer, "Sounds", ClickSound, null);
				}

				return true;
			}

			var startCount = modifiers.HasModifier(Modifiers.Shift) ? 5 : 1;

			// PERF: avoid an unnecessary enumeration by casting back to its known type
			var cancelCount = modifiers.HasModifier(Modifiers.Ctrl) ? ((List<ProductionItem>)icon.ProductionQueue.AllQueued()).Count : startCount;
			var item = icon.Queued.FirstOrDefault();
			var handled = btn == MouseButton.Left ? HandleLeftClick(item, icon, startCount, modifiers, cameoClicked)
				: btn == MouseButton.Right ? HandleRightClick(item, icon, cancelCount)
				: btn == MouseButton.Middle && HandleMiddleClick(item, icon, cancelCount);

			if (!handled)
				Game.Sound.PlayNotification(World.Map.Rules, World.LocalPlayer, "Sounds", ClickDisabledSound, null);

			return true;
		}

		public override bool HandleKeyPress(KeyInput e)
		{
			if (e.Event == KeyInputEvent.Up || CurrentQueue == null)
				return false;

			if (SelectProductionBuildingHotkey.IsActivatedBy(e))
				return SelectProductionBuilding();

			var batchModifiers = e.Modifiers.HasModifier(Modifiers.Shift) ? Modifiers.Shift : Modifiers.None;

			// HACK: enable production if the shift key is pressed
			e.Modifiers &= ~Modifiers.Shift;
			var toBuild = icons.Values.FirstOrDefault(i => i.Hotkey != null && i.Hotkey.IsActivatedBy(e));
			return toBuild != null && HandleEvent(toBuild, MouseButton.Left, batchModifiers, cameoClicked: false);
		}

		bool SelectProductionBuilding()
		{
			var viewport = worldRenderer.Viewport;
			var selection = World.Selection;

			if (CurrentQueue == null)
				return true;

			var facility = CurrentQueue.MostLikelyProducer().Actor;

			if (facility == null || facility.OccupiesSpace == null)
				return true;

			if (selection.Actors.Count() == 1 && selection.Contains(facility))
				viewport.Center(selection.Actors);
			else
				selection.Combine(World, new[] { facility }, false, true);

			Game.Sound.PlayNotification(World.Map.Rules, null, "Sounds", ClickSound, null);
			return true;
		}

		void UpdateCachedProductionIconOverlays()
		{
			cachedQueueOwner = CurrentQueue.Actor.Owner;
			pios = cachedQueueOwner.PlayerActor.TraitsImplementing<IProductionIconOverlay>().ToArray();
		}

		public void RefreshIcons()
		{
			icons = new Dictionary<Rectangle, ProductionIcon>();
			var producers = PaletteQueues().ToDictionary(q => q, q => q.MostLikelyProducer());
			var supportPowers = ActiveSupportPowers.ToList();

			if (CurrentQueue == null || (producers.Values.All(p => p.Trait == null) && supportPowers.Count == 0))
			{
				if (DisplayedIconCount != 0)
				{
					OnIconCountChanged(DisplayedIconCount, 0);
					DisplayedIconCount = 0;
				}

				return;
			}

			var oldIconCount = DisplayedIconCount;
			DisplayedIconCount = 0;

			var rb = RenderBounds;
			var buildables = PaletteItems().ToList();

			var totalItems = supportPowers.Count + buildables.Count;
			var startIndex = IconRowOffset * Columns;
			var countToDisplay = Math.Min(totalItems - startIndex, MaxIconRowOffset * Columns);

			for (var i = 0; i < countToDisplay; i++)
			{
				var itemIndex = startIndex + i;
				var x = DisplayedIconCount % Columns;
				var y = DisplayedIconCount / Columns;
				var rect = new Rectangle(rb.X + x * (IconSize.X + IconMargin.X), rb.Y + y * (IconSize.Y + IconMargin.Y), IconSize.X, IconSize.Y);

				if (itemIndex < supportPowers.Count)
				{
					var sp = supportPowers[itemIndex];
					var spImg = sp.Info.IconImage;
					var spIcon = sp.Info.Icon;
					if (string.IsNullOrEmpty(spImg) || string.IsNullOrEmpty(spIcon)
						|| !World.Map.Sequences.HasSequence(spImg, spIcon))
						continue;

					var anim = new Animation(World, spImg);
					anim.Play(spIcon);

					var pi = new ProductionIcon()
					{
						SupportPower = sp,
						Name = sp.Info.Name,
						Hotkey = DisplayedIconCount < HotkeyCount ? hotkeys[DisplayedIconCount] : null,
						Sprite = anim.Image,
						Palette = worldRenderer.Palette(sp.Info.IconPalette),
						IconClockPalette = worldRenderer.Palette(ClockPalette),
						IconDarkenPalette = worldRenderer.Palette(NotBuildablePalette),
						Pos = new float2(rect.Location),
						Queued = new List<ProductionItem>(),
						ProductionQueue = CurrentQueue
					};

					icons.Add(rect, pi);
					DisplayedIconCount++;
				}
				else
				{
					var buildableIndex = itemIndex - supportPowers.Count;
					var (queue, item) = buildables[buildableIndex];
					var producer = producers[queue];
					var faction = producer.Trait?.Faction ?? World.LocalPlayer.Faction.InternalName;

					var rsi = item.TraitInfo<RenderSpritesInfo>();
					var imgName = rsi.GetImage(item, faction);
					var bi = item.TraitInfo<BuildableInfo>();
					if (string.IsNullOrEmpty(imgName) || string.IsNullOrEmpty(bi.Icon)
						|| !World.Map.Sequences.HasSequence(imgName, bi.Icon))
						continue;

					var icon = new Animation(World, imgName);
					icon.Play(bi.Icon);

					var palette = bi.IconPaletteIsPlayerPalette && producer.Actor != null
						? bi.IconPalette + producer.Actor.Owner.InternalName : bi.IconPalette;

					var pi = new ProductionIcon()
					{
						Actor = item,
						Name = item.Name,
						Hotkey = DisplayedIconCount < HotkeyCount ? hotkeys[DisplayedIconCount] : null,
						Sprite = icon.Image,
						Palette = worldRenderer.Palette(palette),
						IconClockPalette = worldRenderer.Palette(ClockPalette),
						IconDarkenPalette = worldRenderer.Palette(NotBuildablePalette),
						Pos = new float2(rect.Location),
						Queued = queue.AllQueued().Where(a => a.Item == item.Name).ToList(),
						ProductionQueue = queue
					};

					icons.Add(rect, pi);
					DisplayedIconCount++;
				}
			}

			eventBounds = icons.Keys.Union();

			if (oldIconCount != DisplayedIconCount)
				OnIconCountChanged(oldIconCount, DisplayedIconCount);
		}

		// RA2-style READY: translucent strip spans the full icon width, text flashes white/blue.
		protected virtual void DrawReadyOverlay(ProductionIcon icon, float2 textPos, Color textColor)
		{
			var size = overlayFont.Measure(ReadyText);
			if (ReadyTextStripColor.A > 0)
				WidgetUtils.FillRectWithColor(new Rectangle(
					(int)icon.Pos.X,
					(int)textPos.Y - ReadyTextStripPadding.Y,
					IconSize.X,
					(int)size.Y + 2 * ReadyTextStripPadding.Y), ReadyTextStripColor);
			overlayFont.DrawTextWithContrast(ReadyText, textPos, textColor, Color.Black, 1);
		}

		protected virtual void DrawProductionClock(ProductionIcon icon, int remaining, int total)
		{
			clock.PlayFetchIndex(ClockSequence, () => (total - remaining) * (clock.CurrentSequence.Length - 1) / total);
			clock.Tick();
			WidgetUtils.DrawSpriteCentered(clock.Image, icon.IconClockPalette, icon.Pos + iconOffset);
		}

		protected virtual void DrawSupportPowerOverlay(ProductionIcon icon)
		{
			var sp = icon.SupportPower;
			if (!sp.Ready && sp.Active && sp.TotalTicks > 0)
				DrawProductionClock(icon, sp.RemainingTicks, sp.TotalTicks);
			else if (!sp.Active)
				WidgetUtils.DrawSpriteCentered(cantBuild.Image, icon.IconDarkenPalette, icon.Pos + iconOffset);
		}

		public override void Draw()
		{
			timeOffset = iconOffset - overlayFont.Measure(WidgetUtils.FormatTime(0, World.Timestep)) / 2;

			if (CurrentQueue == null)
				return;

			var queueStates = PaletteQueues().ToDictionary(q => q,
				q => (Buildable: q.BuildableItems().ToHashSet(), AtCapacity: q.AtProducerCapacity(),
					Full: q.Info.QueueLimit == 1 && q.AllQueued().Any()));

			// Icons
			Game.Renderer.EnableAntialiasingFilter();
			foreach (var icon in icons.Values)
			{
				DrawProductionIcon(icon);

				if (icon.SupportPower != null)
					DrawSupportPowerOverlay(icon);
				else
				{
					// Draw the ProductionIconOverlay's sprites
					if (icon.Actor != null)
					{
						foreach (var pio in pios.Where(p => p.IsOverlayActive(icon.Actor)))
							WidgetUtils.DrawSpriteCentered(pio.Sprite, worldRenderer.Palette(pio.Palette), icon.Pos + iconOffset + pio.Offset(IconSize));
					}

					var state = queueStates[icon.ProductionQueue];
					if (state.AtCapacity && icon.Queued.Count > 0)
						WidgetUtils.DrawSpriteCentered(cantBuild.Image, icon.IconDarkenPalette, icon.Pos + iconOffset);

					// Build progress
					if (icon.Queued.Count > 0)
					{
						var first = icon.Queued[0];
						DrawProductionClock(icon, first.RemainingTime, first.TotalTime);
					}
					else if (state.AtCapacity || state.Full || !state.Buildable.Contains(icon.Actor))
						WidgetUtils.DrawSpriteCentered(cantBuild.Image, icon.IconDarkenPalette, icon.Pos + iconOffset);
				}
			}

			Game.Renderer.DisableAntialiasingFilter();

			// Overlays
			foreach (var icon in icons.Values)
				DrawProductionText(icon);
		}

		protected virtual void DrawProductionIcon(ProductionIcon icon)
		{
			WidgetUtils.DrawSpriteCentered(icon.Sprite, icon.Palette, icon.Pos + iconOffset);
		}

		protected virtual void DrawProductionText(ProductionIcon icon)
		{
			if (icon.SupportPower != null)
			{
				var sp = icon.SupportPower;
				var customText = sp.IconOverlayTextOverride();
				if (customText != null)
				{
					var customOffset = iconOffset - overlayFont.Measure(customText) / 2;
					overlayFont.DrawTextWithContrast(customText, icon.Pos + customOffset, TextColor, Color.Black, 1);
				}
				else if (sp.Ready)
				{
					var flashOn = ReadyTextStyle == ReadyTextStyleOptions.Solid || orderManager.LocalFrameNumber * worldRenderer.World.Timestep / 360 % 2 == 0;
					DrawReadyOverlay(icon, icon.Pos + readyOffset, flashOn ? TextColor : ReadyTextAltColor);
				}
				else if (!sp.Active)
				{
					overlayFont.DrawTextWithContrast(HoldText, icon.Pos + holdOffset, TextColor, Color.Black, 1);
				}
			}
			else
			{
				var total = icon.Queued.Count;
				if (total > 0)
				{
					var first = icon.Queued[0];
					var waiting = !icon.ProductionQueue.IsProducing(first) && !first.Done;
					if (first.Done)
					{
						var flashOn = ReadyTextStyle == ReadyTextStyleOptions.Solid || orderManager.LocalFrameNumber * worldRenderer.World.Timestep / 360 % 2 == 0;
						DrawReadyOverlay(icon, icon.Pos + readyOffset, flashOn ? TextColor : ReadyTextAltColor);
					}
					else if (first.Paused)
						overlayFont.DrawTextWithContrast(HoldText,
							icon.Pos + holdOffset,
							TextColor, Color.Black, 1);
					else if (!waiting && DrawTime)
						overlayFont.DrawTextWithContrast(WidgetUtils.FormatTime(first.Queue.RemainingTimeActual(first), World.Timestep),
							icon.Pos + timeOffset,
							TextColor, Color.Black, 1);

					if (first.Infinite && symbolFont != null)
						symbolFont.DrawTextWithContrast(InfiniteSymbol,
							icon.Pos + infiniteOffset,
							TextColor, Color.Black, 1);
					else if (total > 1 || waiting)
					{
						var pos = QueuedOffset;
						if (QueuedTextAlign != TextAlign.Left)
						{
							var size = overlayFont.Measure(total.ToString());

							pos = QueuedTextAlign == TextAlign.Center ?
								new float2(QueuedOffset.X - size.X / 2, QueuedOffset.Y) :
								new float2(QueuedOffset.X - size.X, QueuedOffset.Y);
						}

						overlayFont.DrawTextWithContrast(total.ToString(),
							icon.Pos + pos,
							TextColor, Color.Black, 1);
					}
				}
			}
		}

		public override string GetCursor(int2 pos)
		{
			var icon = icons.Where(i => i.Key.Contains(pos))
				.Select(i => i.Value).FirstOrDefault();

			return icon != null ? base.GetCursor(pos) : null;
		}
	}
}
