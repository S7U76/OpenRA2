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
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets
{
	public class RA2ProductionTooltipWidget : Widget
	{
		public readonly Dictionary<string, string> NativeNames;
		readonly Dictionary<string, string> nativePowerNames;
		readonly Color tooltipColor;
		string[] lines = Array.Empty<string>();
		string lastText;

		[ObjectCreator.UseCtor]
		public RA2ProductionTooltipWidget(ModData modData, World world, TooltipContainerWidget tooltipContainer, Func<ProductionIcon> getTooltipIcon)
		{
			tooltipColor = RA2Tooltip.ForWorld(world);
			using var stream = modData.DefaultFileSystem.Open("ra2|chrome/production-tooltip-names.yaml");
			NativeNames = MiniYaml.FromStream(stream).ToDictionary(n => n.Key, n => n.Value.Value);
			using var powerStream = modData.DefaultFileSystem.Open("ra2|chrome/support-power-tooltip-names.yaml");
			nativePowerNames = MiniYaml.FromStream(powerStream).ToDictionary(n => n.Key, n => n.Value.Value);
			IsVisible = () => getTooltipIcon() is { } icon && (icon.Actor != null || icon.SupportPower?.Info != null);
			tooltipContainer.BeforeRender = () =>
			{
				var icon = getTooltipIcon();
				var actor = icon?.Actor;
				var powerInfo = icon?.SupportPower?.Info;
				if (actor == null && powerInfo == null)
					return;

				string text;
				if (powerInfo != null)
				{
					// RA2 1.006 Sidebar.cpp returns the superweapon UIName unchanged.
					text = nativePowerNames.TryGetValue(powerInfo.Icon, out var name) ? name : powerInfo.Name;
				}
				else
				{
					var cost = icon.ProductionQueue?.GetProductionCost(actor) ?? actor.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? 0;
					if (!NativeNames.TryGetValue(actor.Name, out var name))
						name = actor.TraitInfos<TooltipInfo>().FirstOrDefault(t => t.EnabledByDefault)?.Name ?? actor.Name;

					// Ordinary cameos use TXT_MONEY_FORMAT_2, then replace every space with a newline.
					text = ($"{name} ${cost}").Replace(' ', '\n');
				}

				if (text == lastText)
					return;
				lines = text.Split('\n');
				var font = Game.Renderer.Fonts["YRMenu"];
				Bounds.Width = lines.Max(line => font.Measure(line).X) + 8;
				Bounds.Height = lines.Length * 17 + 4;
				lastText = text;
			};
		}

		public override int2 RenderOrigin
		{
			get
			{
				var position = Viewport.LastMousePos + new int2(26, 20);
				// CCToolTip positions using text height + 3; the drawn frame adds another 5 pixels.
				var measuredHeight = Bounds.Height - 5;
				if (position.Y + measuredHeight > Game.Renderer.Resolution.Height)
					position = position.WithY(position.Y - measuredHeight);
				return position.WithX(Math.Min(position.X, Game.Renderer.Resolution.Width - Bounds.Width));
			}
		}

		public override void Draw()
		{
			var bounds = RenderBounds;
			WidgetUtils.FillRectWithColor(bounds, tooltipColor);
			WidgetUtils.FillRectWithColor(new Rectangle(bounds.X + 1, bounds.Y + 1, bounds.Width - 2, bounds.Height - 2), Color.Black);
			var font = Game.Renderer.Fonts["YRMenu"];
			for (var i = 0; i < lines.Length; i++)
				font.DrawText(lines[i], RenderOrigin + new int2(4, 2 + i * 17), tooltipColor);
		}

		public override bool EventBoundsContains(int2 location) => false;
	}

	public class RA2SupportPowerTooltipWidget : RA2ProductionTooltipWidget
	{
		[ObjectCreator.UseCtor]
		public RA2SupportPowerTooltipWidget(ModData modData, World world, TooltipContainerWidget tooltipContainer, Func<SupportPowersWidget.SupportPowerIcon> getTooltipIcon)
			: base(modData, world, tooltipContainer, () => getTooltipIcon()?.Power is { } power ? new ProductionIcon { SupportPower = power } : null) { }
	}
}
