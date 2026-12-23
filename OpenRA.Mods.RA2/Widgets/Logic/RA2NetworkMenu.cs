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

using System.Linq;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Mods.RA2.Widgets;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets.Logic
{
	static class RA2NetworkMenu
	{
		internal static readonly Color TextColor = Color.FromArgb(255, 255, 0);
		internal static void Place(Widget parent, string id, int x, int y, int width, int height)
		{
			var child = parent.GetOrNull(id);
			if (child != null)
				child.Bounds = new Rectangle(x, y, width, height);
		}

		internal static void Style(Widget widget)
		{
			if (widget is LabelWidget label)
			{
				label.Font = "YRMenu";
				label.TextColor = TextColor;
				label.GetColor = () => label.TextColor;
				label.Contrast = false;
			}
			if (widget is TextFieldWidget field)
			{
				field.Font = "YRMenu";
				field.TextColor = TextColor;
				field.Background = "ra2-network-input";
			}
			if (widget is ButtonWidget button)
			{
				button.Font = "YRMenu";
				button.TextColor = TextColor;
				button.TextColorDisabled = Color.FromArgb(128, 128, 128);
				button.Contrast = false;
				button.Shadow = false;
				button.VisualHeight = 0;
				if (button is DropDownButtonWidget dropdown)
				{
					dropdown.Background = button.Bounds.Width == 168 && button.Bounds.Height == 42 ? "ra2-menu-button" : "ra2-network-input";
					FieldLoader.LoadField(dropdown, "Decorations", button.Bounds.Height == 24 ? "ra2-skirmish" : "ra2-network-arrows");
					FieldLoader.LoadField(dropdown, "Separators", "ra2-skirmish");
				}
				else if (button is CheckboxWidget checkbox)
				{
					checkbox.Background = "ra2-network-input";
					if (checkbox.Id == "STATUS_CHECKBOX" || checkbox.Id == "TOGGLE_SPECTATORS")
					{
						checkbox.Checkmark = "yr";
						checkbox.GetCheckmark = () => checkbox.Checkmark;
					}
				}
				else
					button.Background = button.Bounds.Width == 168 ? "ra2-menu-button" : "ra2-network-input";
			}
			if (widget is ScrollPanelWidget scroll)
			{
				if (scroll.Background == "yr-input")
					scroll.Background = "ra2-network-input";
				if (scroll.Id != null && (scroll.Id.EndsWith("DROPDOWN_TEMPLATE", System.StringComparison.Ordinal) || scroll.Id == "MULTIPLAYER_FILTER_PANEL"))
					scroll.Background = "ra2-network-popup";
				scroll.ScrollBarBackground = "ra2-network-input";
			}
			foreach (var child in widget.Children)
				Style(child);
		}

		internal static void StylePopup(Widget root, ref Widget lastPopup)
		{
			var popup = Ui.Root.Children.LastOrDefault(c => c is ScrollPanelWidget) ??
				root.GetOrNull("FACTION_DROPDOWN_PANEL_ROOT")?.Children.LastOrDefault(c => c is ScrollPanelWidget);
			if (popup != null && popup != lastPopup && popup.Id != "RA2_SKIRMISH_DROPDOWN")
				Style(popup);
			lastPopup = popup;
		}

		internal static void Animate(Widget root, bool mapCard, params string[] buttonIds)
		{
			var tabs = root.GetOrNull("MULTIPLAYER_TABS")?.Children.OfType<ButtonWidget>() ?? Enumerable.Empty<ButtonWidget>();
			var buttons = buttonIds.Select(root.Get<ButtonWidget>).Concat(tabs).ToArray();
			var transition = new RA2MenuTransitionWidget
			{
				MapCard = mapCard, Bounds = new Rectangle(0, 0, 800, 600), IgnoreMouseOver = true,
				NetworkSlotHasButton = slot => buttons.Any(b => b.IsVisible() && b.RenderOrigin.Y - root.RenderOrigin.Y == 199 + slot * 42)
			};
			root.AddChild(transition);
			transition.Initialize(new WidgetArgs());
			foreach (var button in buttons)
			{
				if (button is DropDownButtonWidget)
					continue;

				var action = button.OnClick;
				button.OnClick = () =>
				{
					if (transition.Active)
						return;

					var window = Ui.CurrentWindow();
					Ui.KeyboardFocusWidget?.YieldKeyboardFocus();
					transition.Play(false, false, () =>
					{
						if (button.IsVisible() && !button.IsDisabled())
							action();
						if (Ui.CurrentWindow() == window)
							transition.Play(true, false);
					});
				};
			}

			transition.Play(true, false);
		}

		internal static LabelWidget Frame(Widget root, ModData modData, string title, bool browser)
		{
			root.Bounds = new Rectangle((Game.Renderer.Resolution.Width - 800) / 2,
				(Game.Renderer.Resolution.Height - 600) / 2, 800, 600);
			((BackgroundWidget)root).Background = "";
			var black = new ColorBlockWidget(modData) { Color = Color.Black };
			root.AddChild(black);
			black.Bounds = new Rectangle(-root.Bounds.X, -root.Bounds.Y, Game.Renderer.Resolution.Width, Game.Renderer.Resolution.Height);
			var frame = new ImageWidget { ImageCollection = "yr-skirmish", ImageName = "background" };
			root.AddChild(frame);
			frame.Bounds = new Rectangle(0, 0, 800, 600);
			// Keep the existing, bound controls above the original shell artwork.
			root.Children.Remove(black);
			root.Children.Remove(frame);
			root.Children.Insert(0, black);
			root.Children.Insert(1, frame);
			ChromeProvider.GetImage("yr-skirmish", "background").Sheet.GetTexture().ScaleFilter = TextureScaleFilter.Nearest;
			if (browser)
			{
				var top = new ImageWidget { ImageCollection = "ra2-menu-panel", ImageName = "top" };
				root.AddChild(top);
				top.Bounds = new Rectangle(632, 0, 168, 199);
			}
			var header = new ColorBlockWidget(modData) { Color = Color.Black };
			root.AddChild(header);
			header.Bounds = new Rectangle(650, 4, 130, 19);
			var heading = new LabelWidget { Text = title, Font = "YRMenu", TextColor = TextColor, Align = TextAlign.Center };
			root.AddChild(heading);
			heading.Bounds = header.Bounds;
			return heading;
		}
	}
}
