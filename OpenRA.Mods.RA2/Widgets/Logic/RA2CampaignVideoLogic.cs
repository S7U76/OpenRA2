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

		public static void PlayFullscreenMovie(string movieName, Action onComplete, bool resumeMusicOnFinish = true, bool holdBlackoutUntilGameStart = false)
		{
			PlayFullscreenMovies(new[] { movieName }, onComplete, resumeMusicOnFinish, holdBlackoutUntilGameStart);
		}

		public static void PlayFullscreenMovies(IEnumerable<string> movieNames, Action onComplete, bool resumeMusicOnFinish = true, bool holdBlackoutUntilGameStart = false)
		{
			onComplete ??= () => { };

			var files = new List<string>();
			if (movieNames != null)
			{
				foreach (var name in movieNames)
				{
					if (MovieExists(name, out var fileName) &&
						(files.Count == 0 || !files[^1].Equals(fileName, StringComparison.OrdinalIgnoreCase)))
						files.Add(fileName);
				}
			}

			if (files.Count == 0)
			{
				if (holdBlackoutUntilGameStart)
				{
					Ui.OpenWindow("RA2_CAMPAIGN_VIDEO", new WidgetArgs
					{
						{ "movieFiles", files },
						{ "onComplete", onComplete },
						{ "resumeMusicOnFinish", resumeMusicOnFinish },
						{ "holdBlackoutUntilGameStart", true }
					});
				}
				else
				{
					onComplete();
				}

				return;
			}

			Ui.OpenWindow("RA2_CAMPAIGN_VIDEO", new WidgetArgs
			{
				{ "movieFiles", files },
				{ "onComplete", onComplete },
				{ "resumeMusicOnFinish", resumeMusicOnFinish },
				{ "holdBlackoutUntilGameStart", holdBlackoutUntilGameStart }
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
		readonly Widget windowWidget;
		readonly VideoPlayerWidget player;
		readonly ButtonWidget skipButton;
		readonly LabelWidget skipHint;
		readonly List<string> movieFiles;
		readonly Action onComplete;
		readonly bool resumeMusicOnFinish;
		readonly bool holdBlackoutUntilGameStart;
		int currentMovieIndex;
		bool finished;
		bool holdingBlackout;
		bool musicWasPlaying;

		[ObjectCreator.UseCtor]
		public RA2CampaignVideoLogic(
			Widget widget,
			List<string> movieFiles,
			Action onComplete,
			bool resumeMusicOnFinish = true,
			bool holdBlackoutUntilGameStart = false)
		{
			windowWidget = widget;
			this.movieFiles = movieFiles ?? new List<string>();
			this.onComplete = onComplete ?? (() => { });
			this.resumeMusicOnFinish = resumeMusicOnFinish;
			this.holdBlackoutUntilGameStart = holdBlackoutUntilGameStart;
			player = widget.Get<VideoPlayerWidget>("MOVIE_PLAYER");
			skipButton = widget.GetOrNull<ButtonWidget>("SKIP_CLICK_OVERLAY");
			skipHint = widget.GetOrNull<LabelWidget>("SKIP_HINT");

			musicWasPlaying = Game.Sound.MusicPlaying;
			if (musicWasPlaying)
				Game.Sound.PauseMusic();

			if (skipButton != null)
				skipButton.OnClick = AdvanceOrFinish;

			if (this.movieFiles.Count == 0)
			{
				Finish();
				return;
			}

			PlayCurrentMovie();
		}

		void PlayCurrentMovie()
		{
			var expectedIndex = currentMovieIndex;
			player.LoadAndPlayAsync(movieFiles[expectedIndex], () =>
			{
				if (!finished && currentMovieIndex == expectedIndex)
					AdvanceOrFinish();
			});
		}

		void AdvanceOrFinish()
		{
			if (finished)
				return;

			player.CloseVideo();
			currentMovieIndex++;
			if (currentMovieIndex < movieFiles.Count)
			{
				PlayCurrentMovie();
				return;
			}

			Finish();
		}

		void Finish()
		{
			if (finished)
				return;

			finished = true;
			player.CloseVideo();
			if (musicWasPlaying && resumeMusicOnFinish)
				Game.Sound.PlayMusic();

			if (holdBlackoutUntilGameStart)
			{
				holdingBlackout = true;
				if (skipButton != null)
					skipButton.Visible = false;
				if (skipHint != null)
					skipHint.Visible = false;

				Game.BeforeGameStart += OnBeforeGameStart;
				Game.RunAfterTick(onComplete);
				return;
			}

			Game.RunAfterTick(() =>
			{
				if (Ui.CurrentWindow() == windowWidget)
					Ui.CloseWindow();
				onComplete();
			});
		}

		void OnBeforeGameStart()
		{
			Game.BeforeGameStart -= OnBeforeGameStart;
			holdingBlackout = false;
			if (Ui.CurrentWindow() == windowWidget)
				Ui.CloseWindow();
		}

		protected override void Dispose(bool disposing)
		{
			if (disposing)
			{
				if (holdingBlackout)
				{
					Game.BeforeGameStart -= OnBeforeGameStart;
					holdingBlackout = false;
				}

				if (!finished)
				{
					finished = true;
					player.CloseVideo();
					if (musicWasPlaying && resumeMusicOnFinish)
						Game.Sound.PlayMusic();
				}
			}

			base.Dispose(disposing);
		}
	}
}
