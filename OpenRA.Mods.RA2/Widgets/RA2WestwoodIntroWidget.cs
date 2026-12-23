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
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenRA.Graphics;
using OpenRA.FileFormats;
using OpenRA.Mods.Common.AudioLoaders;
using OpenRA.Mods.Common.LoadScreens;
using OpenRA.Mods.Common.SpriteLoaders;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Mods.RA2.Campaign;
using OpenRA.Mods.RA2.Mods;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Network;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets
{
	public partial class RA2LoadScreen
	{
		sealed class WestwoodIntro : Widget
		{
			const int YuriSplashHoldMs = 3500;
			readonly RA2LoadScreen screen;
			readonly RA2Animation movie;
			readonly Action completed;
			readonly bool isYuri;
			long movieStartedAt = -1;
			long splashStartedAt = -1;
			bool finishing;

			public WestwoodIntro(RA2LoadScreen screen, RA2Animation movie, Action completed)
			{
				this.screen = screen;
				this.movie = movie;
				this.completed = completed;
				isYuri = screen.IsYuriMod;
			}

			long Frame => (Game.RunTime - movieStartedAt) * movie.Framerate / 1000;

			public override void Tick()
			{
				if (isYuri)
				{
					if (movieStartedAt < 0)
					{
						movie.GetFrame(0).Sheet.GetTexture().ScaleFilter = TextureScaleFilter.Linear;
						if (screen.TryOpen("ra2-westwood.wav", out var stream))
						{
							using var sound = new WavFormat(stream);
							using var pcm = sound.GetPCMInputStream();
							Game.Sound.PlayVideo(pcm.ReadAllBytes(), sound.Channels, sound.SampleBits, sound.SampleRate);
							Game.Sound.VideoVolume = Game.Settings.Sound.VideoVolume;
						}

						movieStartedAt = Game.RunTime;
					}
					else if (splashStartedAt < 0 && Frame >= movie.FrameCount)
					{
						Game.Sound.StopVideo();
						splashStartedAt = Game.RunTime;
					}
					else if (splashStartedAt >= 0 && Game.RunTime - splashStartedAt >= YuriSplashHoldMs)
						Finish();

					return;
				}

				if (movieStartedAt < 0)
				{
					// Retail holds the title page for at least five seconds before WESTLOGO.
					if (Game.RunTime - screen.startupShownAt < 5000)
						return;

					movie.GetFrame(0).Sheet.GetTexture().ScaleFilter = TextureScaleFilter.Linear;
					if (screen.TryOpen("ra2-westwood.wav", out var stream))
					{
						using var sound = new WavFormat(stream);
						using var pcm = sound.GetPCMInputStream();
						Game.Sound.PlayVideo(pcm.ReadAllBytes(), sound.Channels, sound.SampleBits, sound.SampleRate);
						Game.Sound.VideoVolume = Game.Settings.Sound.VideoVolume;
					}

					movieStartedAt = Game.RunTime;
				}
				else if (Frame >= movie.FrameCount)
					Finish();
			}

			public override void Draw()
			{
				var renderer = Game.Renderer;
				if (isYuri)
				{
					if (splashStartedAt >= 0)
					{
						screen.DrawStartup(renderer);
						return;
					}

					if (movieStartedAt < 0)
						return;

					var yrFrame = movie.GetFrame(Math.Min(Frame, movie.FrameCount - 1));
					var (yrOrigin, yrScale) = Placement(renderer, yrFrame, 2.5f);
					renderer.RgbaSpriteRenderer.DrawSprite(yrFrame, yrOrigin, yrScale);
					return;
				}

				if (movieStartedAt < 0)
				{
					screen.DrawStartup(renderer);
					return;
				}

				var frame = movie.GetFrame(Math.Min(Frame, movie.FrameCount - 1));
				var (origin, scale) = Placement(renderer, frame, 1.25f);
				renderer.RgbaSpriteRenderer.DrawSprite(frame, origin, scale);
			}

			public override bool HandleKeyPress(KeyInput input)
			{
				if (input.Event != KeyInputEvent.Down || input.Key != Keycode.ESCAPE)
					return false;

				if (isYuri && splashStartedAt < 0)
				{
					Game.Sound.StopVideo();
					splashStartedAt = Game.RunTime;
					return true;
				}

				Finish();
				return true;
			}

			void Finish()
			{
				if (finishing)
					return;

				finishing = true;
				Game.RunAfterTick(completed);
			}

			public override void Removed()
			{
				screen.intro = null;
				Game.Sound.StopVideo();
				movie.Dispose();
				base.Removed();
			}
		}
	}
}
