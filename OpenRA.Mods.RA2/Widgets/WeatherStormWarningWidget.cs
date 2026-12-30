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
using System.Globalization;
using System.Linq;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets
{
	public sealed class WeatherStormWarningWidget : Widget
	{
		public const string LowPowerMessage = "Low Power - Production Slowed";
		public const string LightningStormApproachingMessage = "Warning: Catastrophic lightning storm approaching.";
		public const string LightningStormManifestingMessage = "Warning: Catastrophic lightning storm manifesting!";
		public const string JustYouAndMeMessage = "From Computer: It's just you and me now!";

		const int MaxLines = 4;
		const long CharIntervalMs = 16;
		const long StormWarningDurationMs = 2400;
		const long DefaultMessageHoldMs = 5000;
		const long LowPowerHoldMs = 6000;

		sealed class StatusLine
		{
			public string Text;
			public Color Color;
			public long StartedAt;
			public long LastAdvance;
			public int VisibleCharacters;
			public long CompletedAt = -1;
			public long HoldDurationMs;
			public long? FixedTotalDurationMs;
		}

		readonly World world;
		readonly Ra2WeatherController weather;
		readonly List<StatusLine> lines = new();
		readonly Dictionary<Player, WinState> knownWinStates = new();
		readonly Dictionary<(Player A, Player B), PlayerRelationship> knownRelationships = new();

		bool initializedSnapshots;
		bool wasLowPower;
		bool announcedJustYouAndMe;
		long shownStormWarning = -1;
		long shownStormManifest = -1;
		ISound bleep;

		public int VisibleLineCount { get; private set; }

		[ObjectCreator.UseCtor]
		public WeatherStormWarningWidget(World world)
		{
			this.world = world;
			weather = world.WorldActor.TraitOrDefault<Ra2WeatherController>();
			IgnoreMouseOver = true;
		}

		public static string FormatPlayerDefeated(string playerName) => $"{playerName} has been defeated!";

		public static string FormatHasAllied(string playerA, string playerB) => $"{playerA} has allied with {playerB}";

		public static string FormatAtWar(string playerA, string playerB) => $"{playerA} declares war on {playerB}";

		public static string FormatPowerOffline(int remainingTicks, int timestepMs)
		{
			var totalSeconds = Math.Max(0, (int)Math.Ceiling(remainingTicks * Math.Max(1, timestepMs) / 1000.0));
			var minutes = totalSeconds / 60;
			var seconds = totalSeconds % 60;
			return string.Create(CultureInfo.InvariantCulture, $"Power Off-Line: {minutes:D2}:{seconds:D2}");
		}

		static Color ResolveReadableColor(Color baseColor)
		{
			var luminance = (0.299f * baseColor.R + 0.587f * baseColor.G + 0.114f * baseColor.B) / 255f;
			return luminance < 0.45f
				? Color.FromArgb(255, Math.Min(255, baseColor.R + 96), Math.Min(255, baseColor.G + 96), Math.Min(255, baseColor.B + 96))
				: baseColor;
		}

		Color LocalTextColor() => ResolveReadableColor(world.LocalPlayer?.Color ?? Color.Yellow);

		void EnqueueMessage(string text, Color color, long now, long holdDurationMs = DefaultMessageHoldMs, long? fixedTotalDurationMs = null)
		{
			if (string.IsNullOrWhiteSpace(text))
				return;

			// Avoid duplicating an identical line that is already visible on screen.
			for (var i = 0; i < lines.Count; i++)
			{
				if (lines[i].Text == text)
				{
					lines[i].Color = color;
					lines[i].CompletedAt = lines[i].VisibleCharacters >= text.Length ? now : -1;
					lines[i].HoldDurationMs = holdDurationMs;
					lines[i].FixedTotalDurationMs = fixedTotalDurationMs;
					return;
				}
			}

			lines.Add(new StatusLine
			{
				Text = text,
				Color = color,
				StartedAt = now,
				LastAdvance = now,
				VisibleCharacters = 1,
				CompletedAt = text.Length <= 1 ? now : -1,
				HoldDurationMs = holdDurationMs,
				FixedTotalDurationMs = fixedTotalDurationMs
			});

			while (lines.Count > MaxLines)
				lines.RemoveAt(0);

			Game.Sound.StopSound(bleep);
			bleep = Game.Sound.Play(SoundType.UI, "utext.wav", 0.6f);
		}

		void PollWorldEvents(long now)
		{
			if (world.Type != WorldType.Regular)
				return;

			// 1. Lightning Storm approaching & manifesting warnings.
			var warningAt = weather?.WarningStartedAt ?? -1;
			if (warningAt >= 0 && warningAt != shownStormWarning)
			{
				shownStormWarning = warningAt;
				EnqueueMessage(LightningStormApproachingMessage, LocalTextColor(), now, StormWarningDurationMs, StormWarningDurationMs);
			}

			var stormAt = weather?.StormStartedAt ?? -1;
			if (stormAt >= 0 && stormAt != shownStormManifest)
			{
				shownStormManifest = stormAt;
				EnqueueMessage(LightningStormManifestingMessage, LocalTextColor(), now, StormWarningDurationMs, StormWarningDurationMs);
			}

			// Wait a few ticks before observing power/win/diplomacy transitions so initial setup settles.
			if (world.WorldTick <= 5)
				return;

			var localPlayer = world.LocalPlayer;
			var playablePlayers = world.Players.Where(p => !p.NonCombatant && p.Playable).ToArray();

			if (!initializedSnapshots)
			{
				initializedSnapshots = true;
				var pmInit = localPlayer != null && !localPlayer.Spectating
					? localPlayer.PlayerActor?.TraitOrDefault<PowerManager>()
					: null;
				wasLowPower = pmInit != null && pmInit.PowerState is PowerState.Low or PowerState.Critical;

				foreach (var p in playablePlayers)
					knownWinStates[p] = p.WinState;

				for (var i = 0; i < playablePlayers.Length; i++)
					for (var j = i + 1; j < playablePlayers.Length; j++)
						knownRelationships[(playablePlayers[i], playablePlayers[j])] = playablePlayers[i].RelationshipWith(playablePlayers[j]);

				return;
			}

			// 2. Low Power banner for the local player.
			if (localPlayer != null && !localPlayer.Spectating)
			{
				var pm = localPlayer.PlayerActor?.TraitOrDefault<PowerManager>();
				var isLow = pm != null && pm.PowerState is PowerState.Low or PowerState.Critical;
				if (isLow && !wasLowPower)
					EnqueueMessage(LowPowerMessage, LocalTextColor(), now, LowPowerHoldMs);
				wasLowPower = isLow;
			}

			// 3. Player defeated notifications & last-AI taunt.
			var defeatedThisPoll = false;
			foreach (var p in playablePlayers)
			{
				knownWinStates.TryGetValue(p, out var prevState);
				if (prevState != WinState.Lost && p.WinState == WinState.Lost)
				{
					defeatedThisPoll = true;
					EnqueueMessage(FormatPlayerDefeated(p.PlayerName), ResolveReadableColor(p.Color), now);
				}

				knownWinStates[p] = p.WinState;
			}

			if (defeatedThisPoll && !announcedJustYouAndMe && localPlayer != null && !localPlayer.Spectating && localPlayer.WinState == WinState.Undefined)
			{
				var aliveOpponents = playablePlayers.Where(p => p != localPlayer && p.WinState == WinState.Undefined && !p.IsAlliedWith(localPlayer)).ToArray();
				var aliveAllies = playablePlayers.Count(p => p != localPlayer && p.WinState == WinState.Undefined && p.IsAlliedWith(localPlayer));
				if (aliveAllies == 0 && aliveOpponents.Length == 1 && aliveOpponents[0].IsBot)
				{
					announcedJustYouAndMe = true;
					EnqueueMessage(JustYouAndMeMessage, ResolveReadableColor(aliveOpponents[0].Color), now);
				}
			}

			// 4. Diplomacy changes (allied / declared war).
			for (var i = 0; i < playablePlayers.Length; i++)
			{
				for (var j = i + 1; j < playablePlayers.Length; j++)
				{
					var a = playablePlayers[i];
					var b = playablePlayers[j];
					var key = (a, b);
					var currentRel = a.RelationshipWith(b);
					if (knownRelationships.TryGetValue(key, out var prevRel) && prevRel != currentRel)
					{
						if (currentRel == PlayerRelationship.Ally)
							EnqueueMessage(FormatHasAllied(a.PlayerName, b.PlayerName), ResolveReadableColor(a.Color), now);
						else if (currentRel == PlayerRelationship.Enemy)
							EnqueueMessage(FormatAtWar(a.PlayerName, b.PlayerName), ResolveReadableColor(a.Color), now);
					}

					knownRelationships[key] = currentRel;
				}
			}
		}

		public override void Draw()
		{
			var now = Game.RunTime;
			PollWorldEvents(now);

			var playedBleepThisFrame = false;
			for (var i = lines.Count - 1; i >= 0; i--)
			{
				var line = lines[i];
				if (line.FixedTotalDurationMs.HasValue && now - line.StartedAt >= line.FixedTotalDurationMs.Value)
				{
					lines.RemoveAt(i);
					continue;
				}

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
				else if (!line.FixedTotalDurationMs.HasValue && line.CompletedAt >= 0 && now - line.CompletedAt >= line.HoldDurationMs)
				{
					lines.RemoveAt(i);
				}
			}

			var localPlayer = world.LocalPlayer;
			var pm = localPlayer != null && !localPlayer.Spectating
				? localPlayer.PlayerActor?.TraitOrDefault<PowerManager>()
				: null;
			var blackoutTicks = pm?.PowerOutageRemainingTicks ?? 0;

			var totalVisible = lines.Count + (blackoutTicks > 0 ? 1 : 0);
			VisibleLineCount = totalVisible;
			if (totalVisible == 0)
				return;

			var font = Game.Renderer.Fonts["YRMenu"];
			var lineHeight = Math.Max(font.Measure("Ag").Y + 4, 16);
			var yOffset = 0;

			if (blackoutTicks > 0)
			{
				var blackoutText = FormatPowerOffline(blackoutTicks, world.Timestep);
				DrawBannerLine(font, RenderOrigin + new int2(0, yOffset), blackoutText, blackoutText, LocalTextColor());
				yOffset += lineHeight;
			}

			foreach (var line in lines)
			{
				var visible = line.Text[..Math.Min(line.VisibleCharacters, line.Text.Length)];
				DrawBannerLine(font, RenderOrigin + new int2(0, yOffset), line.Text, visible, line.Color);
				yOffset += lineHeight;
			}
		}

		static void DrawBannerLine(SpriteFont font, int2 origin, string fullText, string visibleText, Color color)
		{
			var size = font.Measure(fullText);
			if (size.X <= 0 || size.Y <= 0)
				return;

			var position = origin - new int2(0, font.TopOffset);
			Game.Renderer.RgbaColorRenderer.FillRect(origin - new int2(3, 0),
				origin + size + new int2(3, 1), Color.Black);
			font.DrawTextWithShadow(visibleText, position, color, Color.Black, 1);
		}

		public override string GetCursor(int2 pos) => null;
	}
}
