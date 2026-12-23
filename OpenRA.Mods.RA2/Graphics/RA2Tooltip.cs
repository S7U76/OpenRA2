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

namespace OpenRA.Mods.RA2.Graphics
{
	static class RA2Tooltip
	{
		public static readonly Color AlliedColor = Color.FromArgb(160, 208, 248);
		public static readonly Color SovietColor = Color.FromArgb(255, 255, 0);
		public static readonly Color YuriColor = Color.FromArgb(224, 176, 255);
		const int LineHeight = 17;
		static Color defaultColor = AlliedColor;

		public static Color ForPlayer(Player player) =>
			RA2SideRegistry.GetTooltipColor(player?.Faction.Side);

		public static Color ForWorld(World world) =>
			ForPlayer(world?.LocalPlayer);

		public static void SetDefaultColor(World world) =>
			defaultColor = ForWorld(world);

		public static int2 Measure(string text)
		{
			var font = Game.Renderer.Fonts["YRMenu"];
			if (string.IsNullOrEmpty(text))
				return new int2(8, 5);

			var normalized = text.Replace("\\n", "\n");
			if (!normalized.Contains('\n'))
				return font.Measure(normalized) + new int2(8, 5);

			var lines = normalized.Split('\n');
			var maxWidth = 0;
			foreach (var line in lines)
				maxWidth = Math.Max(maxWidth, font.Measure(line).X);

			return new int2(maxWidth + 8, lines.Length * LineHeight + 4);
		}

		public static void Draw(string text, int2 position)
		{
			Draw(text, position, defaultColor);
		}

		public static void Draw(string text, int2 position, Color color)
		{
			if (string.IsNullOrEmpty(text))
				return;

			var normalized = text.Replace("\\n", "\n");
			var size = Measure(normalized);
			WidgetUtils.FillRectWithColor(new Rectangle(position.X, position.Y, size.X, size.Y), color);
			WidgetUtils.FillRectWithColor(new Rectangle(position.X + 1, position.Y + 1, size.X - 2, size.Y - 2), Color.Black);

			var font = Game.Renderer.Fonts["YRMenu"];
			if (!normalized.Contains('\n'))
			{
				font.DrawText(normalized, position + new int2(4, 2), color);
				return;
			}

			var lines = normalized.Split('\n');
			for (var i = 0; i < lines.Length; i++)
				font.DrawText(lines[i], position + new int2(4, 2 + i * LineHeight), color);
		}

		public static int2 Position(int2 mouse, int2 size, Rectangle viewport)
		{
			var y = mouse.Y + 16;
			if (y + size.Y - 5 > viewport.Bottom)
				y -= size.Y - 5;
			return new int2(Math.Max(viewport.Left, Math.Min(mouse.X, viewport.Right - size.X)), y);
		}
	}
}
