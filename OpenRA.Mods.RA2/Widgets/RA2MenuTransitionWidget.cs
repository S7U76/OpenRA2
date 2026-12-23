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
using System.Diagnostics;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets
{
	public class RA2MenuTransitionWidget : Widget
	{
		// Classic RA2: nine slots, staggered by one 30 ms step, six SHP frames per door.
		public const int StepMilliseconds = 30;
		public const int DurationMilliseconds = 18 * StepMilliseconds;
		readonly Stopwatch animation = new();
		readonly Stopwatch warningClock = new();
		Sheet transitionSheet, warningSheet;
		Sprite[] buttons, warning, top, warningTemplate;
		Sprite[] mapCard;
		Sprite shellBackdrop, doorTrack;
		Action completed;
		bool entering, singleplayer, completionQueued, reopenOnTick;
		int generation;
		long lastWarningFrame;
		int warningFrame;

		public bool Active => animation.IsRunning;
		public bool Transitioning => Active || reopenOnTick;
		public bool MapCard { get; init; }
		public Func<int, bool> NetworkSlotHasButton { get; init; }
		public Func<int, bool> SlotHasButton { get; set; }
		bool HasShellBackdrop => MapCard || NetworkSlotHasButton != null;

		public void Cancel()
		{
			generation++;
			animation.Stop();
			completed = null;
			completionQueued = false;
		}

		public override void Initialize(WidgetArgs args)
		{
			base.Initialize(args);
			using (var stream = Game.ModData.DefaultFileSystem.Open("ra2-menu-transitions.png"))
				transitionSheet = new Sheet(SheetType.BGRA, stream);
			transitionSheet.GetTexture().ScaleFilter = TextureScaleFilter.Nearest;
			buttons = new Sprite[17];
			for (var i = 0; i < buttons.Length; i++)
				buttons[i] = new Sprite(transitionSheet, new Rectangle(i % 6 * 156, i / 6 * 42, 156, 42), TextureChannel.RGBA);
			top = new Sprite[2];
			for (var i = 0; i < top.Length; i++)
				top[i] = new Sprite(transitionSheet, new Rectangle(i * 168, 303, 168, 199), TextureChannel.RGBA);
			warningTemplate = new Sprite[6];
			for (var i = 0; i < warningTemplate.Length; i++)
				warningTemplate[i] = new Sprite(transitionSheet, new Rectangle(i * 168, 126, 168, 177), TextureChannel.RGBA);
			if (HasShellBackdrop)
			{
				shellBackdrop = ChromeProvider.GetImage("ra2-skirmish", "left");
				doorTrack = new Sprite(transitionSheet, new Rectangle(504, 303, 168, 42), TextureChannel.RGBA);
				if (MapCard)
				{
					mapCard = new Sprite[7];
					for (var i = 0; i < mapCard.Length; i++)
						mapCard[i] = ChromeProvider.GetImage("ra2-skirmish", $"card-{i}");
				}

				return;
			}

			using (var stream = Game.ModData.DefaultFileSystem.Open("ra2-menu-warning.png"))
				warningSheet = new Sheet(SheetType.BGRA, stream);
			warningSheet.GetTexture().ScaleFilter = TextureScaleFilter.Nearest;
			warning = new Sprite[91];
			for (var i = 0; i < warning.Length; i++)
				warning[i] = new Sprite(warningSheet, new Rectangle(i % 10 * 92, i / 10 * 53, 92, 53), TextureChannel.RGBA);
			warningClock.Start();
		}

		public void Play(bool open, bool singlePlayer, Action onComplete = null)
		{
			if (Active)
				return;
			entering = open;
			singleplayer = singlePlayer;
			completed = onComplete;
			animation.Restart();
			Game.Sound.PlayNotification(Game.ModData.DefaultRules, null, "Sounds", open ? "MenuSlideIn" : "MenuSlideOut", null);
		}

		public static int DoorFrame(int step, int slot, bool open, bool hasButton)
		{
			var age = step - slot - 1;
			if (age < 0)
				return open ? 10 : hasButton ? 1 : 0;
			if (age >= 6)
				return open ? hasButton ? 1 : 0 : 10;
			return open ? (hasButton ? 10 : 16) - age : (hasButton ? 5 : 11) + age;
		}

		public override void Tick()
		{
			if (reopenOnTick)
			{
				reopenOnTick = false;
				Play(true, false);
			}

			if (!Active || completionQueued || animation.ElapsedMilliseconds < DurationMilliseconds)
				return;
			completionQueued = true;
			var currentGeneration = generation;
			// Keep input blocked until the deferred action actually runs outside UI traversal.
			Game.RunAfterTick(() =>
			{
				if (currentGeneration != generation)
					return;
				animation.Stop();
				completionQueued = false;
				var action = completed;
				completed = null;
				action?.Invoke();
			});
		}

		public override bool HandleMouseInput(MouseInput mi) => Active || reopenOnTick;
		public override bool HandleKeyPress(KeyInput e) => Active || reopenOnTick;

		public override void Draw()
		{
			if (Active)
			{
				var step = (int)(animation.ElapsedMilliseconds / StepMilliseconds);
				if (HasShellBackdrop)
				{
					WidgetUtils.DrawSprite(shellBackdrop, RenderOrigin);
					for (var slot = 0; slot < 9; slot++)
						WidgetUtils.DrawSprite(doorTrack, RenderOrigin + new int2(632, 199 + slot * 42));
				}

				// The header follows the nine doors at step 12, using the retail six-frame template.
				var headerAge = step - 12;
				var topFrame = headerAge < 0 ? entering ? 0 : 1 : headerAge < 6 ? 1 : entering ? 1 : 0;
				WidgetUtils.DrawSprite(top[topFrame], RenderOrigin + new int2(632, 0));
				if (headerAge >= 0 && headerAge < 6)
					WidgetUtils.DrawSprite(warningTemplate[entering ? 5 - headerAge : headerAge], RenderOrigin + new int2(632, 0));
				if (MapCard)
				{
					var cardFrame = Math.Min(step, mapCard.Length - 1);
					WidgetUtils.DrawSprite(mapCard[entering ? mapCard.Length - 1 - cardFrame : cardFrame], RenderOrigin + new int2(644, 157));
				}

				// Slot zero is the lower half of the map card.
				for (var slot = MapCard ? 1 : 0; slot < 9; slot++)
				{
					var hasButton = (SlotHasButton ?? NetworkSlotHasButton)?.Invoke(slot) ?? (slot < (MapCard || singleplayer ? 3 : 5) || slot == 8);
					var frame = DoorFrame(MapCard && entering ? step + 1 : step, slot, entering, hasButton);
					WidgetUtils.DrawSprite(buttons[frame], RenderOrigin + new int2(644, 199 + slot * 42));
				}
				return;
			}

			if (HasShellBackdrop)
				return;

			WidgetUtils.DrawSprite(warning[warningFrame], RenderOrigin + new int2(670, 48));
			// Main-menu activation sets a 100 ms timer, then advances one of 91 frames.
			var now = warningClock.ElapsedMilliseconds;
			if (now - lastWarningFrame >= 100)
			{
				warningFrame = (warningFrame + 1) % warning.Length;
				lastWarningFrame = now;
			}
		}

		public override void Hidden()
		{
			Cancel();
			reopenOnTick = NetworkSlotHasButton != null || SlotHasButton != null;
			base.Hidden();
		}

		public override void Removed()
		{
			Cancel();
			transitionSheet?.Dispose();
			warningSheet?.Dispose();
			base.Removed();
		}
	}
}
