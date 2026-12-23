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
using OpenRA.Traits;
using Color = OpenRA.Primitives.Color;
using Util = OpenRA.Graphics.Util;

namespace OpenRA.Mods.RA2.Traits
{
	// RA2 1.006. Animation frames come from the original cloud animation.
	public sealed class Ra2WeatherStorm
	{
		public sealed class Cloud
		{
			public readonly int X, Y, Variant, Born;
			public int FrameCount => Variant == 0 ? 59 : 60;
			public Cloud(int x, int y, int variant, int born) { X = x; Y = y; Variant = variant; Born = born; }
		}

		readonly Ra2SuperweaponRandom random;
		readonly Func<int, int, bool> validCell;
		readonly Func<Cloud, int> animationFrame;
		readonly Action<Cloud> spawn, strike;
		readonly Action started, finished;
		readonly Action warn;
		readonly List<Cloud> clouds = new(), pending = new();
		int x, y, deferment, startFrame;
		public bool Active { get; private set; }
		public bool Ending { get; private set; }

		public Ra2WeatherStorm(Ra2SuperweaponRandom random, Func<int, int, bool> validCell,
			Func<Cloud, int> animationFrame, Action<Cloud> spawn, Action<Cloud> strike, Action started, Action finished, Action warn = null)
		{
			this.random = random;
			this.validCell = validCell;
			this.animationFrame = animationFrame;
			this.spawn = spawn;
			this.strike = strike;
			this.started = started;
			this.finished = finished;
			this.warn = warn;
		}

		public void Launch(int targetX, int targetY)
		{
			x = targetX;
			y = targetY;
			if (!Active && (deferment == 0 || deferment >= 250)) deferment = 250;
		}

		void Spawn(int cellX, int cellY, int frame)
		{
			var cloud = new Cloud(cellX, cellY, (int)(random.Next() % 3), frame);
			clouds.Add(cloud);
			pending.Add(cloud);
			spawn(cloud);
		}

		public void Tick(int frame)
		{
			for (var i = pending.Count - 1; i >= 0; i--)
			{
				var cloud = pending[i];
				if (animationFrame(cloud) <= cloud.FrameCount / 2) continue;
				strike(cloud);
				pending.RemoveAt(i);
			}

			if (clouds.Count > 0)
			{
				for (var i = clouds.Count - 1; i >= 0; i--)
					if (animationFrame(clouds[i]) >= clouds[i].FrameCount - 1) clouds.RemoveAt(i);
			}
			else if (Ending)
			{
				Active = Ending = false;
				finished();
			}

			if (Active)
			{
				if (Ending) return;
				if (frame > startFrame + 180) { Ending = true; return; }
				if (frame % 10 == 0) Spawn(x, y, frame);
				if (frame % 5 != 0) return;
				for (var attempt = 0; attempt < 3; attempt++)
				{
					var candidateX = (short)(x + random.Next(-5, 5));
					var candidateY = (short)(y + random.Next(-5, 5));
					var separated = true;
					foreach (var cloud in clouds)
						if (Math.Abs(cloud.X - candidateX) + Math.Abs(cloud.Y - candidateY) < 3) { separated = false; break; }
					if (!validCell(candidateX, candidateY) || !separated) continue;
					Spawn(candidateX, candidateY, frame);
					break;
				}
			}
			else if (deferment > 0)
			{
				if (--deferment == 0)
				{
					Active = true;
					startFrame = frame;
					started();
				}
				// RA2 Ion.cpp: print the warning at a nonzero multiple of 225 frames remaining.
				else if (deferment % 225 == 0)
					warn?.Invoke();
			}
		}
	}

	[Desc("Global palette effect with a fixed color.")]
	public class WeatherPaletteEffectInfo : TraitInfo
	{
		public readonly string[] ExcludePalette = { "cursor", "chrome", "colorpicker", "fog", "shroud", "effect" };

		[Desc("Used to pre-multiply colors.")]
		public readonly float Ratio = 0.6f;

		[Desc("Measured in ticks.")]
		public readonly int Length = 40;

		public readonly Color Color = Color.LightGray;

		[Desc("Set this when using multiple independent flash effects.")]
		public readonly string Type = null;

		public override object Create(ActorInitializer init) { return new WeatherPaletteEffect(this); }
	}

	public class WeatherPaletteEffect : IPaletteModifier, ITick
	{
		public readonly WeatherPaletteEffectInfo Info;

		int remainingFrames;

		public WeatherPaletteEffect(WeatherPaletteEffectInfo info)
		{
			Info = info;
		}

		public void Enable(int ticks)
		{
			if (ticks == -1)
				remainingFrames = Info.Length;
			else
				remainingFrames = ticks;
		}

		void ITick.Tick(Actor self)
		{
			if (remainingFrames > 0)
				remainingFrames--;
		}

		void IPaletteModifier.AdjustPalette(IReadOnlyDictionary<string, MutablePalette> palettes)
		{
			if (remainingFrames == 0)
				return;

			foreach (var palette in palettes)
			{
				if (Info.ExcludePalette.Contains(palette.Key))
					continue;

				for (var x = 0; x < Palette.Size; x++)
				{
					var orig = palette.Value.GetColor(x);
					var c = Info.Color;
					var color = Color.FromArgb(orig.A, ((int)c.R).Clamp(0, 255), ((int)c.G).Clamp(0, 255), ((int)c.B).Clamp(0, 255));
					var final = Util.PremultipliedColorLerp(Info.Ratio, orig, Util.PremultiplyAlpha(Color.FromArgb(orig.A, color)));
					palette.Value.SetColor(x, final);
				}
			}
		}
	}
}
