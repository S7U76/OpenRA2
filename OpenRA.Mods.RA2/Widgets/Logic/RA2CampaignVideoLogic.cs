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
using System.IO;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets.Logic
{
	public sealed class RA2CampaignMovieSet
	{
		public string Intro = "";
		public string Brief = "";
		public string Win = "";
		public string Lose = "";
		public string PostScore = "";

		public string PreMissionMovie => !string.IsNullOrEmpty(Intro) ? Intro : Brief;
	}

	public static class RA2CampaignVideoHelper
	{
		public static string NormalizeMovieFile(string movieName)
		{
			if (string.IsNullOrWhiteSpace(movieName))
				return null;

			var trimmed = movieName.Trim();
			if (trimmed.Equals("none", StringComparison.OrdinalIgnoreCase) ||
				trimmed.Equals("<none>", StringComparison.OrdinalIgnoreCase))
				return null;

			return trimmed.EndsWith(".bik", StringComparison.OrdinalIgnoreCase) ||
				trimmed.EndsWith(".vqa", StringComparison.OrdinalIgnoreCase)
				? trimmed
				: trimmed + ".bik";
		}

		public static bool MovieExists(string movieName, out string fileName)
		{
			fileName = NormalizeMovieFile(movieName);
			if (string.IsNullOrEmpty(fileName) || Game.ModData?.DefaultFileSystem == null)
				return false;

			if (Game.ModData.DefaultFileSystem.Exists(fileName))
				return true;

			var lower = fileName.ToLowerInvariant();
			if (Game.ModData.DefaultFileSystem.Exists(lower))
			{
				fileName = lower;
				return true;
			}

			return false;
		}

		public static void PlayFullscreenMovie(string movieName, Action onComplete)
		{
			onComplete ??= () => { };

			if (!MovieExists(movieName, out var fileName))
			{
				onComplete();
				return;
			}

			Ui.OpenWindow("RA2_CAMPAIGN_VIDEO", new WidgetArgs
			{
				{ "movieFile", fileName },
				{ "onComplete", onComplete }
			});
		}

		public static RA2CampaignMovieSet ReadMapBasicMovies(MapPreview map)
		{
			var set = new RA2CampaignMovieSet();
			if (map?.Package == null)
				return set;

			using var stream = map.Package.GetStream("campaign.ini");
			if (stream == null)
				return set;

			using var reader = new StreamReader(stream);
			var inBasic = false;
			string rawLine;
			while ((rawLine = reader.ReadLine()) != null)
			{
				var line = rawLine.Trim();
				if (line.Length == 0 || line[0] == ';')
					continue;

				if (line[0] == '[' && line[^1] == ']')
				{
					if (inBasic)
						break;

					inBasic = line.Equals("[Basic]", StringComparison.OrdinalIgnoreCase);
					continue;
				}

				if (!inBasic)
					continue;

				var eq = line.IndexOf('=');
				if (eq <= 0)
					continue;

				var key = line.Substring(0, eq).Trim();
				var val = line.Substring(eq + 1).Trim();
				if (val.Equals("<none>", StringComparison.OrdinalIgnoreCase) || val.Equals("none", StringComparison.OrdinalIgnoreCase))
					val = "";

				if (key.Equals("Intro", StringComparison.OrdinalIgnoreCase))
					set.Intro = val;
				else if (key.Equals("Brief", StringComparison.OrdinalIgnoreCase))
					set.Brief = val;
				else if (key.Equals("Win", StringComparison.OrdinalIgnoreCase))
					set.Win = val;
				else if (key.Equals("Lose", StringComparison.OrdinalIgnoreCase))
					set.Lose = val;
				else if (key.Equals("PostScore", StringComparison.OrdinalIgnoreCase))
					set.PostScore = val;
			}

			return set;
		}
	}

	public sealed class RA2CampaignVideoLogic : ChromeLogic
	{
		readonly VideoPlayerWidget player;
		readonly Action onComplete;
		bool finished;
		bool musicWasPlaying;

		[ObjectCreator.UseCtor]
		public RA2CampaignVideoLogic(Widget widget, string movieFile, Action onComplete)
		{
			this.onComplete = onComplete ?? (() => { });
			player = widget.Get<VideoPlayerWidget>("MOVIE_PLAYER");

			musicWasPlaying = Game.Sound.MusicPlaying;
			if (musicWasPlaying)
				Game.Sound.PauseMusic();

			var skipButton = widget.GetOrNull<ButtonWidget>("SKIP_CLICK_OVERLAY");
			if (skipButton != null)
				skipButton.OnClick = Finish;

			player.LoadAndPlayAsync(movieFile, Finish);
		}

		void Finish()
		{
			if (finished)
				return;

			finished = true;
			player.CloseVideo();
			if (musicWasPlaying)
				Game.Sound.PlayMusic();

			Game.RunAfterTick(() =>
			{
				Ui.CloseWindow();
				onComplete();
			});
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing && !finished)
			{
				finished = true;
				player.CloseVideo();
				if (musicWasPlaying)
					Game.Sound.PlayMusic();
			}

			base.Dispose(disposing);
		}
	}
}
