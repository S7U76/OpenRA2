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
using OpenRA.Graphics;
using OpenRA.Widgets;

namespace OpenRA.Mods.Common.Widgets.Logic
{
	public class AddFactionSuffixLogic : ChromeLogic
	{
		static string ResolveSafeSuffix(string baseCollection, string faction, string sideFallback)
		{
			if (string.IsNullOrEmpty(baseCollection) || ChromeProvider.Collections == null || ChromeProvider.Collections.Count == 0)
				return "-" + faction;

			if (ChromeProvider.Collections.ContainsKey(baseCollection + "-" + faction))
				return "-" + faction;

			if (!string.IsNullOrEmpty(sideFallback) && ChromeProvider.Collections.ContainsKey(baseCollection + "-" + sideFallback))
				return "-" + sideFallback;

			if (ChromeProvider.Collections.ContainsKey(baseCollection + "-allies"))
				return "-allies";

			return ChromeProvider.Collections.ContainsKey(baseCollection) ? "" : "-" + faction;
		}

		[ObjectCreator.UseCtor]
		public AddFactionSuffixLogic(Widget widget, World world)
		{
			if (world.LocalPlayer == null || world.LocalPlayer.Spectating)
				return;

			if (!ChromeMetrics.TryGet("FactionSuffix-" + world.LocalPlayer.Faction.InternalName, out string faction))
				faction = world.LocalPlayer.Faction.InternalName;

			var sideFallback = world.LocalPlayer.Faction.Side?.Trim().ToLowerInvariant();

			if (widget is ButtonWidget bw)
				bw.Background += ResolveSafeSuffix(bw.Background, faction, sideFallback);
			else if (widget is ImageWidget iw)
				iw.ImageCollection += ResolveSafeSuffix(iw.ImageCollection, faction, sideFallback);
			else if (widget is BackgroundWidget bgw)
				bgw.Background += ResolveSafeSuffix(bgw.Background, faction, sideFallback);
			else if (widget is TextFieldWidget tfw)
				tfw.Background += ResolveSafeSuffix(tfw.Background, faction, sideFallback);
			else if (widget is ScrollPanelWidget spw)
			{
				spw.Button += ResolveSafeSuffix(spw.Button, faction, sideFallback);
				spw.Background += ResolveSafeSuffix(spw.Background, faction, sideFallback);
				spw.ScrollBarBackground += ResolveSafeSuffix(spw.ScrollBarBackground, faction, sideFallback);
				spw.Decorations += ResolveSafeSuffix(spw.Decorations, faction, sideFallback);
			}
			else if (widget is ProductionTabsWidget ptw)
			{
				ptw.ArrowButton += ResolveSafeSuffix(ptw.ArrowButton, faction, sideFallback);
				ptw.TabButton += ResolveSafeSuffix(ptw.TabButton, faction, sideFallback);

				// TODO: This isn't functional, ProductionTabsWidget's caches aren't updated with the new values.
				ptw.Decorations += ResolveSafeSuffix(ptw.Decorations, faction, sideFallback);
				ptw.Background += ResolveSafeSuffix(ptw.Background, faction, sideFallback);
			}
			else
				throw new InvalidOperationException("AddFactionSuffixLogic only supports ButtonWidget, ImageWidget, BackgroundWidget, TextFieldWidget, ScrollPanelWidget and ProductionTabsWidget");
		}
	}
}
