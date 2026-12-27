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
using OpenRA.Mods.Common.Widgets;
using OpenRA.Mods.RA2.Mods;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets
{
	public class RA2IngameFrameWidget : Widget
	{
		readonly string faction;

		public static bool HasCollection(string collectionName)
		{
			return !string.IsNullOrEmpty(collectionName)
				&& ChromeProvider.Collections != null
				&& ChromeProvider.Collections.ContainsKey(collectionName);
		}

		public static string ResolveFactionSuffix(string factionInternalName, string sideId, string collectionPrefix = "ra2-ingame-")
		{
			var candidates = new[]
			{
				!string.IsNullOrEmpty(factionInternalName) && ChromeMetrics.TryGet("FactionSuffix-" + factionInternalName, out string metricSuffix) ? metricSuffix : null,
				RA2SideRegistry.GetSidebarSuffix(factionInternalName, sideId),
				RA2SideRegistry.GetSidebarFallbackSuffix(factionInternalName, sideId),
				"allies"
			};

			var prefix = collectionPrefix ?? "";
			foreach (var candidate in candidates)
			{
				if (string.IsNullOrWhiteSpace(candidate))
					continue;

				if (string.IsNullOrEmpty(prefix) || ChromeProvider.Collections == null || ChromeProvider.Collections.Count == 0)
					return candidate;

				if (HasCollection(prefix + candidate))
					return candidate;
			}

			return "allies";
		}

		public static string ResolveFactionSuffix(World world, string collectionPrefix = "ra2-ingame-")
		{
			var localFaction = world?.LocalPlayer?.Faction;
			return ResolveFactionSuffix(localFaction?.InternalName, localFaction?.Side, collectionPrefix);
		}

		public static bool HasCollectionImage(string collectionName, string imageName)
		{
			return !string.IsNullOrEmpty(collectionName)
				&& !string.IsNullOrEmpty(imageName)
				&& ChromeProvider.Collections != null
				&& ChromeProvider.Collections.TryGetValue(collectionName, out var col)
				&& col.Regions.ContainsKey(imageName);
		}

		public static string ResolveFlagImageName(string factionInternalName, string sideId = null)
		{
			if (ChromeProvider.Collections == null || ChromeProvider.Collections.Count == 0)
				return string.IsNullOrWhiteSpace(factionInternalName) ? "Random" : factionInternalName;

			static bool HasFlag(string name) => HasCollectionImage("ra2-skirmish-flags", name);

			if (!string.IsNullOrWhiteSpace(factionInternalName))
			{
				if (RA2SideRegistry.TryGetCountry(factionInternalName, out var country))
				{
					if (HasFlag(country.FlagImage))
						return country.FlagImage;
					sideId ??= country.SideId;
				}

				if (HasFlag(factionInternalName))
					return factionInternalName;
			}

			if (!string.IsNullOrWhiteSpace(sideId))
			{
				var sideLower = sideId.Trim().ToLowerInvariant();
				if (HasFlag(sideLower))
					return sideLower;
				if (HasFlag("random-" + sideLower))
					return "random-" + sideLower;
			}

			var fallbackSuffix = RA2SideRegistry.GetSidebarFallbackSuffix(factionInternalName, sideId);
			if (HasFlag(fallbackSuffix))
				return fallbackSuffix;
			if (HasFlag("random-" + fallbackSuffix))
				return "random-" + fallbackSuffix;
			if (fallbackSuffix.Equals("allies", StringComparison.OrdinalIgnoreCase) && HasFlag("america"))
				return "america";
			if (fallbackSuffix.Equals("soviets", StringComparison.OrdinalIgnoreCase) && HasFlag("russia"))
				return "russia";

			return "Random";
		}

		public static string Faction(World world)
		{
			return ResolveFactionSuffix(world, "ra2-ingame-");
		}

		string SuffixFor(string prefix)
		{
			if (HasCollection(prefix + faction))
				return faction;

			var fallback = RA2SideRegistry.GetSidebarFallbackSuffix(null, faction);
			return HasCollection(prefix + fallback) ? fallback : "allies";
		}

		[ObjectCreator.UseCtor]
		public RA2IngameFrameWidget(World world)
		{
			faction = Faction(world);
		}

		public override void Draw()
		{
			var origin = RenderOrigin;
			WidgetUtils.FillRectWithColor(RenderBounds, Color.Black);
			var frameSuffix = SuffixFor("ra2-ingame-");
			var sidebarSuffix = SuffixFor("sidebar2-");
			var radarSuffix = SuffixFor("radar-");
			var bodySuffix = SuffixFor("ra2-ingame-body-");
			var barSuffix = SuffixFor("ra2bar-");
			var barBodySuffix = SuffixFor("ra2bar-body-");

			var collection = "ra2-ingame-" + frameSuffix;
			var plate = Bounds.Width >= 1024 ? "large" : Bounds.Width >= 800 ? "medium" : "small";
			var bgSprite = ChromeProvider.GetImage(collection, plate);
			bgSprite.Sheet.GetTexture().ScaleFilter = TextureScaleFilter.Nearest;
			WidgetUtils.DrawSprite(bgSprite, origin);
			var x = origin.X + Bounds.Width - 168;
			var topSprite = ChromeProvider.GetImage("sidebar2-" + sidebarSuffix, "background-top");
			topSprite.Sheet.GetTexture().ScaleFilter = TextureScaleFilter.Nearest;
			WidgetUtils.DrawSprite(topSprite, new int2(x, origin.Y));
			WidgetUtils.DrawSprite(ChromeProvider.GetImage("radar-" + radarSuffix, "insignia"), new int2(x, origin.Y + 48));
			WidgetUtils.DrawPanel("ra2-ingame-body-" + bodySuffix, new Rectangle(x, origin.Y + 227, 168, Bounds.Height - 253));
			WidgetUtils.DrawSprite(ChromeProvider.GetImage(collection, "bottom"), new int2(x, origin.Y + Bounds.Height - 26));
			WidgetUtils.DrawSprite(ChromeProvider.GetImage("ra2bar-" + barSuffix, "strip"), origin + new int2(0, Bounds.Height - 32));
			WidgetUtils.DrawPanel("ra2bar-body-" + barBodySuffix, new Rectangle(origin.X + 32, origin.Y + Bounds.Height - 32, Bounds.Width - 228, 32));
			WidgetUtils.DrawSprite(ChromeProvider.GetImage("ra2bar-" + barSuffix, "rcap"), new int2(x - 28, origin.Y + Bounds.Height - 32));
		}
	}
}
