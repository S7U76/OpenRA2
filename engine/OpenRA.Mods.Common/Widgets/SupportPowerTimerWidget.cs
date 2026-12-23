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
using OpenRA.Primitives;
using OpenRA.Traits;
using OpenRA.Widgets;

namespace OpenRA.Mods.Common.Widgets
{
	public class SupportPowerTimerWidget : Widget
	{
		public readonly string Font = "Bold";
		public readonly string TimeFont = null;
		public readonly string Format = "{0}'s {1}: {2}";
		public readonly TextAlign Align = TextAlign.Left;
		public readonly TimerOrder Order = TimerOrder.Descending;
		public readonly int[] PowerOrder = Array.Empty<int>();
		public readonly int TicksPerMinute = 0;
		public readonly bool ShowPlayerName = true;
		public readonly bool UsePlayerColor = false;
		public readonly bool RightAlignTime = false;
		public readonly bool DrawBackground = false;
		public readonly Color BackgroundColor = Color.Black;
		public readonly Color TextColor = Color.FromArgb(57, 211, 41);

		readonly World world;
		SpriteFont font;
		SpriteFont timeFont;
		readonly Color bgDark, bgLight;
		(string Name, string Time, Color Color)[] texts;

		[ObjectCreator.UseCtor]
		public SupportPowerTimerWidget(World world)
		{
			this.world = world;
			bgDark = ChromeMetrics.Get<Color>("TextContrastColorDark");
			bgLight = ChromeMetrics.Get<Color>("TextContrastColorLight");
		}

		public override void Initialize(WidgetArgs args)
		{
			base.Initialize(args);
			font = Game.Renderer.Fonts[Font];
			timeFont = !string.IsNullOrEmpty(TimeFont) && Game.Renderer.Fonts.ContainsKey(TimeFont)
				? Game.Renderer.Fonts[TimeFont]
				: font;
		}

		public override void Tick()
		{
			var viewer = world.RenderPlayer ?? world.LocalPlayer;

			var displayedPowers = world.ActorsWithTrait<SupportPowerManager>()
				.Where(p => !p.Actor.IsDead && !p.Actor.Owner.NonCombatant)
				.SelectMany(s => s.Trait.Powers.Values)
				.Where(p => p.Instances.Count > 0 && !p.Disabled && p.Info.DisplayTimerRelationships != PlayerRelationship.None)
				.Where(p =>
				{
					var owner = p.Instances[0].Self.Owner;
					return viewer == null || p.Info.DisplayTimerRelationships.HasRelationship(owner.RelationshipWith(viewer));
				})
				.OrderBy(p => p.Instances[0].Self.Owner == viewer ? 0 : 1)
				.ThenBy(p => p.Instances[0].Self.Owner.ClientIndex)
				.ThenBy(p =>
				{
					var index = Array.IndexOf(PowerOrder, p.Info.SupportPowerPaletteOrder);
					return index < 0 ? PowerOrder.Length : index;
				})
				.ThenBy(p => p.Info.SupportPowerPaletteOrder);

			texts = displayedPowers.Select(p =>
			{
				var self = p.Instances[0].Self;
				var time = TicksPerMinute > 0
					? WidgetUtils.FormatTimeSeconds(p.RemainingTicks * 60 / TicksPerMinute)
					: WidgetUtils.FormatTime(p.RemainingTicks, true, self.World.Timestep);
				var name = ShowPlayerName ? string.Format(Format, self.Owner.PlayerName, p.Info.Name, time) : p.Info.Name;
				var playerColor = UsePlayerColor
					? self.Owner.Color
					: (ShowPlayerName
						? (Game.Settings.Game.UsePlayerStanceColors ? self.Owner.PlayerRelationshipColor(self) : self.Owner.Color)
						: TextColor);

				var color = RightAlignTime || !p.Ready || Game.LocalTick % 50 < 25 ? playerColor : Color.White;

				return (name, time, color);
			}).ToArray();
		}

		public override void Draw()
		{
			if (!IsVisible() || texts == null || texts.Length == 0)
				return;

			if (RightAlignTime)
			{
				var lineHeight = Math.Max(font.Measure("M").Y, timeFont.Measure("0").Y) + 3;
				var boxY = Bounds.Bottom - texts.Length * lineHeight;
				var maxTimeWidth = texts.Max(t => timeFont.Measure(t.Time).X);
				var timeX = Bounds.Right - 1 - maxTimeWidth;

				for (var i = 0; i < texts.Length; i++)
				{
					var t = texts[i];
					var lineY = boxY + 1 + i * lineHeight;
					var nameX = timeX - 10 - font.Measure(t.Name).X;
					if (DrawBackground)
						WidgetUtils.FillRectWithColor(new Rectangle(nameX - 1, lineY - 1, Bounds.Right - nameX + 1, lineHeight), BackgroundColor);

					font.DrawText(t.Name, new float2(nameX, lineY), t.Color);
					var timeSize = timeFont.Measure(t.Time);
					var timePos = new float2(Bounds.Right - 1 - timeSize.X, lineY);
					timeFont.DrawText(t.Time, timePos, t.Color);
				}
			}
			else
			{
				var y = 0;
				foreach (var t in texts)
				{
					var line = string.IsNullOrEmpty(t.Time) ? t.Name : $"{t.Name}: {t.Time}";
					var textSize = font.Measure(line);
					var location = new float2(Bounds.Location) + new float2(0, y);

					if (Align == TextAlign.Center)
						location += new int2((Bounds.Width - textSize.X) / 2, 0);

					if (Align == TextAlign.Right)
						location += new int2(Bounds.Width - textSize.X, 0);

					font.DrawTextWithShadow(line, location, t.Color, bgDark, bgLight, 1);
					y += (font.Measure(line).Y + 5) * (int)Order;
				}
			}
		}

		public enum TimerOrder { Ascending = -1, Descending = 1 }
	}
}
