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
using OpenRA.Mods.RA2.Traits;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets
{
	public sealed class WeatherStormWarningWidget : Widget
	{
		// TXT_LIGHTNING_STORM_APPROACHING in the original RA2 and YR string tables.
		const string Message = "Warning: Catastrophic lightning storm approaching.";
		readonly World world;
		readonly Ra2WeatherController weather;
		long shownWarning = -1;
		long lastAdvance;
		int visibleCharacters;
		ISound bleep;

		[ObjectCreator.UseCtor]
		public WeatherStormWarningWidget(World world)
		{
			this.world = world;
			weather = world.WorldActor.TraitOrDefault<Ra2WeatherController>();
			IgnoreMouseOver = true;
		}

		public override void Draw()
		{
			if (!UpdateWarning(weather?.WarningStartedAt ?? -1, Game.RunTime))
				return;

			var font = Game.Renderer.Fonts["YRMenu"];
			var position = RenderOrigin - new int2(0, font.TopOffset);
			var size = font.Measure(Message);
			Game.Renderer.RgbaColorRenderer.FillRect(RenderOrigin - new int2(3, 0),
				RenderOrigin + size + new int2(3, 1), Color.Black);
			font.DrawTextWithShadow(Message[..Math.Min(visibleCharacters, Message.Length)],
				position, world.LocalPlayer?.Color ?? Color.White, Color.Black, 1);
		}

		bool UpdateWarning(long warning, long now)
		{
			if (warning < 0 || (now >> 4) - (warning >> 4) >= 150)
				return false;

			var previousCharacters = visibleCharacters;
			// TextLabelClass: first character immediately, then one per 16 ms.
			if (shownWarning != warning)
			{
				shownWarning = warning;
				previousCharacters = 0;
				visibleCharacters = 1;
				lastAdvance = now;
			}
			else if (now - lastAdvance >= 16)
			{
				visibleCharacters += (int)((now - lastAdvance) >> 4);
				lastAdvance = now;
			}

			if (Math.Min(visibleCharacters, Message.Length) > previousCharacters)
			{
				// MessageCharTyped=TextBleep, with one interruptible utext voice at volume 60.
				Game.Sound.StopSound(bleep);
				bleep = Game.Sound.Play(SoundType.UI, "utext.wav", 0.6f);
			}

			return true;
		}

		public override string GetCursor(int2 pos) => null;
	}
}
