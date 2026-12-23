#region Copyright & License Information
/*
 * Copyright (c) 2026 Sami Saad (S7U76) - OpenRA2 Launcher
 * Source code is licensed under the GNU General Public License v3.0 (see LICENSE).
 * Launcher icon/branding assets (Assets/openra2-icon.*) are All Rights Reserved (see BRANDING.md).
 */
#endregion

namespace OpenRA.RA2Launcher;

sealed class LauncherAudio : IDisposable
{
	readonly LauncherMusicPlayer mixer;
	readonly short[] hoverPcm;
	readonly short[] clickPcm;
	readonly short[] launchPcm;

	public bool Enabled { get; set; } = true;

	public LauncherAudio(string rootDir, LauncherMusicPlayer mixer, bool enabled)
	{
		this.mixer = mixer;
		Enabled = enabled;

		// Prefer authentic RA2 UI click sound when available, with subtle synthesized fallback.
		var utextPath = Program.ResolveCaseInsensitiveFile(Path.Combine(rootDir, "mods", "ra2", "audio"), "utext.wav");
		short[]? loadedClick = null;
		if (utextPath != null)
		{
			try
			{
				loadedClick = LauncherMusicPlayer.DecodeWavToStereo22k(File.ReadAllBytes(utextPath));
			}
			catch
			{
				// Fall back to synthesized tone.
			}
		}

		clickPcm = loadedClick ?? BuildToneStereo(740, 520, 42, 0.16);
		hoverPcm = BuildToneStereo(960, 1180, 26, 0.08);
		launchPcm = BuildChordStereo([330, 495, 660], 170, 0.18);
	}

	public void PlayHover() => PlayPcm(hoverPcm);
	public void PlayClick() => PlayPcm(clickPcm);
	public void PlayLaunch() => PlayPcm(launchPcm);

	void PlayPcm(short[] pcm)
	{
		if (!Enabled || pcm.Length == 0)
			return;

		mixer.PlayOneShot(pcm);
	}

	static short[] BuildToneStereo(double startHz, double endHz, int durationMs, double volume)
	{
		const int sampleRate = 22050;
		var frames = sampleRate * durationMs / 1000;
		var pcm = new short[frames * 2];
		var phase = 0.0;

		for (var i = 0; i < frames; i++)
		{
			var t = (double)i / frames;
			var freq = startHz + (endHz - startHz) * t;
			phase += 2.0 * Math.PI * freq / sampleRate;
			var attack = Math.Min(1.0, i / (sampleRate * 0.004));
			var decay = Math.Pow(1.0 - t, 1.8);
			var s = (short)Math.Clamp(Math.Sin(phase) * volume * attack * decay * short.MaxValue, short.MinValue, short.MaxValue);
			pcm[i * 2] = s;
			pcm[i * 2 + 1] = s;
		}

		return pcm;
	}

	static short[] BuildChordStereo(double[] frequencies, int durationMs, double volume)
	{
		const int sampleRate = 22050;
		var frames = sampleRate * durationMs / 1000;
		var pcm = new short[frames * 2];

		for (var i = 0; i < frames; i++)
		{
			var t = (double)i / frames;
			var sec = (double)i / sampleRate;
			var attack = Math.Min(1.0, i / (sampleRate * 0.008));
			var decay = Math.Pow(1.0 - t, 1.45);
			var sum = 0.0;
			foreach (var f in frequencies)
				sum += Math.Sin(2.0 * Math.PI * f * sec);
			var s = (short)Math.Clamp((sum / frequencies.Length) * volume * attack * decay * short.MaxValue, short.MinValue, short.MaxValue);
			pcm[i * 2] = s;
			pcm[i * 2 + 1] = s;
		}

		return pcm;
	}

	public void Dispose()
	{
		// Output device lifetime is owned by LauncherMusicPlayer.
	}
}
