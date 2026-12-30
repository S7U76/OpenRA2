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
using OpenRA.Mods.Common.Widgets;
using OpenRA.Mods.RA2.Campaign;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets
{
	public sealed class RA2CampaignMessageWidget : Widget
	{
		const int MaxLines = 4;
		const long CharIntervalMs = 16;
		const long HoldAfterTypedMs = 7500;

		sealed class MessageLine
		{
			public string Text;
			public long StartedAt;
			public long LastAdvance;
			public int VisibleCharacters;
			public long CompletedAt = -1;
		}

		readonly World world;
		readonly RA2CampaignEngine campaign;
		readonly Ra2WeatherController weather;
		readonly List<MessageLine> lines = new();
		ISound bleep;
		bool disposed;

		[ObjectCreator.UseCtor]
		public RA2CampaignMessageWidget(World world)
		{
			this.world = world;
			campaign = world.WorldActor.TraitOrDefault<RA2CampaignEngine>();
			weather = world.WorldActor.TraitOrDefault<Ra2WeatherController>();
			IgnoreMouseOver = true;

			if (campaign != null)
				campaign.OnTextMessage += OnCampaignTextMessage;
		}

		void OnCampaignTextMessage(string key, string message)
		{
			if (disposed || string.IsNullOrWhiteSpace(message))
				return;

			var now = Game.RunTime;
			var font = Game.Renderer?.Fonts != null && Game.Renderer.Fonts.TryGetValue("YRMenu", out var f) ? f : null;
			var maxWidth = Math.Max(260, (Game.Renderer?.Resolution.Width ?? 1024) - 220);
			var split = message.Replace("\r\n", "\n").Split('\n');
			foreach (var raw in split)
			{
				var trimmed = raw.Trim();
				if (string.IsNullOrEmpty(trimmed))
					continue;

				var wrapped = font != null ? WidgetUtils.WrapText(trimmed, maxWidth, font) : trimmed;
				foreach (var wrappedLine in wrapped.Split('\n'))
				{
					var text = wrappedLine.Trim();
					if (string.IsNullOrEmpty(text))
						continue;

					lines.Add(new MessageLine
					{
						Text = text,
						StartedAt = now,
						LastAdvance = now,
						VisibleCharacters = 1,
						CompletedAt = text.Length <= 1 ? now : -1
					});

					while (lines.Count > MaxLines)
						lines.RemoveAt(0);
				}
			}

			Game.Sound.StopSound(bleep);
			bleep = Game.Sound.Play(SoundType.UI, "utext.wav", 0.6f);
		}

		public override void Draw()
		{
			if (lines.Count == 0)
				return;

			var now = Game.RunTime;
			var playedBleepThisFrame = false;

			for (var i = lines.Count - 1; i >= 0; i--)
			{
				var line = lines[i];
				if (line.VisibleCharacters < line.Text.Length)
				{
					if (now - line.LastAdvance >= CharIntervalMs)
					{
						var advance = (int)((now - line.LastAdvance) / CharIntervalMs);
						var prev = line.VisibleCharacters;
						line.VisibleCharacters = Math.Min(line.Text.Length, line.VisibleCharacters + advance);
						line.LastAdvance = now;

						if (line.VisibleCharacters > prev && !playedBleepThisFrame)
						{
							Game.Sound.StopSound(bleep);
							bleep = Game.Sound.Play(SoundType.UI, "utext.wav", 0.6f);
							playedBleepThisFrame = true;
						}

						if (line.VisibleCharacters >= line.Text.Length)
							line.CompletedAt = now;
					}
				}
				else if (line.CompletedAt >= 0 && now - line.CompletedAt >= HoldAfterTypedMs)
				{
					lines.RemoveAt(i);
				}
			}

			if (lines.Count == 0)
				return;

			var font = Game.Renderer.Fonts["YRMenu"];
			var lineHeight = Math.Max(font.Measure("Ag").Y + 6, 18);
			var yOffset = 0;

			// Shift down if any top-left status banners (e.g. Low Power, Weather Storm) are visible.
			var statusWidget = Parent?.GetOrNull<WeatherStormWarningWidget>("WEATHER_STORM_WARNING");
			var statusLines = statusWidget?.VisibleLineCount ?? 0;
			if (statusLines > 0)
				yOffset += statusLines * lineHeight;
			else
			{
				var weatherWarning = weather?.WarningStartedAt ?? -1;
				if (weatherWarning >= 0 && (now >> 4) - (weatherWarning >> 4) < 150)
					yOffset += lineHeight;
			}

			var baseColor = world.LocalPlayer?.Color ?? Color.Yellow;
			var luminance = (0.299f * baseColor.R + 0.587f * baseColor.G + 0.114f * baseColor.B) / 255f;
			var textColor = luminance < 0.45f
				? Color.FromArgb(255, Math.Min(255, baseColor.R + 96), Math.Min(255, baseColor.G + 96), Math.Min(255, baseColor.B + 96))
				: baseColor;
			foreach (var line in lines)
			{
				var origin = RenderOrigin + new int2(0, yOffset);
				var visible = line.Text[..Math.Min(line.VisibleCharacters, line.Text.Length)];
				var size = font.Measure(visible);
				if (size.X > 0 && size.Y > 0)
				{
					var topPad = Math.Max(2, font.TopOffset);
					var drawPos = new int2(origin.X, Math.Max(2, origin.Y));
					Game.Renderer.RgbaColorRenderer.FillRect(
						new int2(drawPos.X - 4, drawPos.Y - 2),
						new int2(drawPos.X + size.X + 4, drawPos.Y + size.Y + 2),
						Color.Black);
					font.DrawTextWithShadow(
						visible,
						new int2(drawPos.X, drawPos.Y - topPad + 2),
						textColor,
						Color.Black,
						1);
				}

				yOffset += lineHeight;
			}
		}

		public override void Removed()
		{
			disposed = true;
			if (campaign != null)
				campaign.OnTextMessage -= OnCampaignTextMessage;
			base.Removed();
		}

		public override string GetCursor(int2 pos) => null;
	}
}
