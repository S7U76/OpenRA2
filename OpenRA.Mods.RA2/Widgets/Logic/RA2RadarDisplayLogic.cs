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
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Traits.Radar;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Mods.RA2.Campaign;
using OpenRA.Mods.RA2.Traits.AresPhobos;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets.Logic
{
	public sealed class RA2RadarDisplayLogic : ChromeLogic
	{
		// classic RA2 advances one radar.shp frame per four 16 ms timer counts.
		const int FrameDuration = 64;
		const long IncomingTransmissionLeadMs = 1250;

		readonly World world;
		readonly Player localPlayer;
		readonly RA2CampaignEngine campaign;
		readonly VideoPlayerWidget videoPlayer;
		readonly Queue<string> movieQueue = new();
		string pendingMovieFile;
		long pendingMovieReadyAt;
		bool playingMovie;
		bool disposed;

		[ObjectCreator.UseCtor]
		public RA2RadarDisplayLogic(Widget widget, World world)
		{
			this.world = world;
			var player = world.LocalPlayer;
			localPlayer = player;
			var devMode = player.PlayerActor.Trait<DeveloperMode>();
			var radar = widget.Get<RadarWidget>("RADAR_MINIMAP");
			var staticSprite = widget.Get<SpriteWidget>("RADAR_STATIC");
			videoPlayer = widget.GetOrNull<VideoPlayerWidget>("PLAYER");
			campaign = world.WorldActor.TraitOrDefault<RA2CampaignEngine>();

			var side = player.Faction.Side switch
			{
				"Soviets" => "soviet",
				"Yuri" => "yuri",
				_ => "allied"
			};
			var sequence = world.Map.Sequences.GetSequence("ra2-radar", side);
			var lastFrame = sequence.Length - 1;
			var frame = 0;
			var available = false;
			var nextFrameAt = 0L;

			staticSprite.GetPalette = () => "radar-" + side;
			staticSprite.GetSprite = () => sequence.GetSprite(frame);
			staticSprite.IsVisible = () => !playingMovie && (!available || frame != lastFrame);
			radar.IsEnabled = () => !playingMovie && available && frame == lastFrame;
			if (videoPlayer != null)
				videoPlayer.IsVisible = () => playingMovie;

			if (campaign != null)
			{
				if (videoPlayer != null)
					campaign.OnPlayIngameMovie += EnqueueIngameMovie;
				campaign.OnPlayFullscreenMovie += PlayFullscreenCampaignMovie;
			}

			// Center 140x108 minimap inside the sidebar radar opening (Allies 12..153 -> X=13, Soviets/Yuri 13..154 -> X=14)
			// and frame mapRect (+1px) in classic RA2's sidebar radar color.
			var nonAllied = side != "allied";
			radar.Bounds.X = nonAllied ? 14 : 13;
			if (nonAllied)
			{
				radar.ViewportRectangleColor = Color.Yellow;
				radar.MapBorderColor = Color.Yellow;
				if (widget.Parent?.GetOrNull<LabelWidget>("CASH") is { } cash)
					cash.TextColor = Color.Yellow;
			}
			else
			{
				radar.MapBorderColor = radar.ViewportRectangleColor;
			}

			widget.Get<LogicTickerWidget>("RADAR_TICKER").OnTick = () =>
			{
				var now = Game.RunTime;
				if (!disposed && pendingMovieFile != null && now >= pendingMovieReadyAt)
				{
					var fileToPlay = pendingMovieFile;
					pendingMovieFile = null;
					StartQueuedMoviePlayback(fileToPlay);
				}

				var enabled = !(campaign?.IsRadarBlackedOut ?? false)
					&& (devMode.DisableShroud
						|| campaign?.HasFreeRadar == true
						|| world.ActorsHavingTrait<ProvidesRadar>(r => !r.IsTraitDisabled)
							.Any(a => a.Owner == player
								&& !(a.TraitOrDefault<AresEmpDisable>()?.IsEmpDisabled ?? false)
								&& !AresRadarJammer.IsRadarJammedAt(world, player, a.CenterPosition)));
				if (enabled != available)
				{
					available = enabled;
					nextFrameAt = now + FrameDuration;
					Game.Sound.PlayNotification(world.Map.Rules, player, "Sounds", enabled ? radar.SoundUp : radar.SoundDown, null);
				}

				var targetFrame = available ? lastFrame : 0;
				if (frame == targetFrame || now < nextFrameAt)
					return;

				var frames = 1 + (now - nextFrameAt) / FrameDuration;
				frame += Math.Sign(targetFrame - frame) * (int)Math.Min(Math.Abs(targetFrame - frame), frames);
				nextFrameAt += frames * FrameDuration;
			};
		}

		void PlayFullscreenCampaignMovie(string movieName)
		{
			if (disposed || string.IsNullOrWhiteSpace(movieName))
				return;

			RA2CampaignVideoHelper.PlayFullscreenMovie(movieName, null);
		}

		void EnqueueIngameMovie(string movieName)
		{
			if (disposed || videoPlayer == null)
				return;

			if (!RA2CampaignVideoHelper.MovieExists(movieName, out var fileName))
				return;

			movieQueue.Enqueue(fileName);
			if (!playingMovie && pendingMovieFile == null)
				PlayNextQueuedMovie();
		}

		void PlayNextQueuedMovie()
		{
			if (disposed || videoPlayer == null)
				return;

			if (movieQueue.Count == 0)
			{
				playingMovie = false;
				if (campaign != null)
					campaign.IsPlayingIngameMovie = false;
				return;
			}

			var fileName = movieQueue.Dequeue();
			if (campaign != null)
				campaign.IsPlayingIngameMovie = true;
			if (localPlayer != null)
			{
				Game.Sound.PlayNotification(world.Map.Rules, localPlayer, "Speech", "IncomingTransmission", localPlayer.Faction.InternalName);
				pendingMovieFile = fileName;
				pendingMovieReadyAt = Game.RunTime + IncomingTransmissionLeadMs;
				return;
			}

			StartQueuedMoviePlayback(fileName);
		}

		void StartQueuedMoviePlayback(string fileName)
		{
			if (disposed || videoPlayer == null)
				return;

			playingMovie = true;
			videoPlayer.LoadAndPlayAsync(fileName, () =>
			{
				if (disposed)
					return;

				playingMovie = false;
				if (movieQueue.Count > 0)
					PlayNextQueuedMovie();
				else if (campaign != null)
					campaign.IsPlayingIngameMovie = false;
			});
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing && !disposed)
			{
				disposed = true;
				pendingMovieFile = null;
				if (campaign != null)
				{
					campaign.IsPlayingIngameMovie = false;
					campaign.OnPlayIngameMovie -= EnqueueIngameMovie;
					campaign.OnPlayFullscreenMovie -= PlayFullscreenCampaignMovie;
				}
				if (playingMovie)
					videoPlayer?.CloseVideo();
				playingMovie = false;
				movieQueue.Clear();
			}

			base.Dispose(disposing);
		}
	}
}
