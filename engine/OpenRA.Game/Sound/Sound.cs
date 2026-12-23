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
using OpenRA.FileSystem;
using OpenRA.GameRules;
using OpenRA.Primitives;

namespace OpenRA
{
	public interface ISoundLoader
	{
		bool TryParseSound(Stream stream, out ISoundFormat sound);
	}

	public interface ISoundFormat : IDisposable
	{
		int Channels { get; }
		int SampleBits { get; }
		int SampleRate { get; }
		float LengthInSeconds { get; }
		Stream GetPCMInputStream();
	}

	public enum SoundType { World, UI }

	public sealed class Sound : IDisposable
	{
		readonly ISoundEngine soundEngine;
		ISoundLoader[] loaders;
		IReadOnlyFileSystem fileSystem;
		Cache<string, ISoundSource> sounds;
		ISoundSource videoSource;
		ISound music;
		ISound video;
		bool loadingMusic;
		long? loadingMusicFadeStart;
		Action musicAfterLoading;
		readonly Dictionary<uint, ISound> currentSounds = new();
		readonly Dictionary<string, ISound> currentNotifications = new();
		readonly Dictionary<string, long> lastSpeechTimeMs = new(StringComparer.OrdinalIgnoreCase);
		ISound currentSpeech;
		public bool DummyEngine { get; }

		// RA2 1.006 RadarEvent & VoxClass repeat suppression windows (milliseconds).
		static readonly Dictionary<string, long> SpeechCooldownsMs = new(StringComparer.OrdinalIgnoreCase)
		{
			{ "UnitReady", 16000 },
			{ "BaseAttack", 16000 },
			{ "OreMinerUnderAttack", 16000 },
			{ "OurAllyIsUnderAttack", 16000 },
			{ "InsufficientFunds", 10000 },
			{ "LowPower", 10000 },
			{ "NoBuild", 10000 },
			{ "BuildingCannotPlaceAudio", 10000 },
			{ "UnitLost", 8000 },
			{ "UnitPromoted", 8000 },
			{ "UnitFirepowerUpgraded", 8000 },
			{ "UnitArmorUpgraded", 8000 },
			{ "UnitSpeedUpgraded", 8000 },
			{ "Training", 2500 },
			{ "Building", 2500 },
			{ "Cancelled", 2500 },
			{ "OnHold", 2500 },
			{ "PrimaryBuildingSelected", 2500 },
			{ "NewRallyPointEstablished", 2500 },
			{ "Repairing", 2500 },
			{ "StructureSold", 2500 },
		};

		static readonly HashSet<string> CriticalSpeechNotifications = new(StringComparer.OrdinalIgnoreCase)
		{
			"Win", "Lose", "MissionAccomplished", "MissionFailed",
			"AtomBombDetected", "AtomBombLaunchDetected", "NuclearSiloDetected", "NuclearMissileLaunched",
			"ChronosphereDetected", "ChronosphereActivated", "IronCurtainDetected", "IronCurtainActivated",
			"WeathercontrolDeviceDetected", "LightningStormCreated",
			"PsychicDominatorDetected", "GeneticMutatorDetected", "GeneticMutatorActivated",
			"CriticalUnitLost", "CriticalStructureLost"
		};

		public Sound(IPlatform platform, SoundSettings soundSettings)
		{
			soundEngine = platform.CreateSound(soundSettings.Device);
			DummyEngine = soundEngine.Dummy;

			if (soundSettings.Mute)
				MuteAudio();
		}

		T LoadSound<T>(string filename, Func<ISoundFormat, T> loadFormat)
		{
			if (!fileSystem.Exists(filename))
			{
				Log.Write("sound", $"LoadSound, file does not exist: {filename}");
				return default;
			}

			using (var stream = fileSystem.Open(filename))
			{
				foreach (var loader in loaders)
				{
					stream.Position = 0;
					if (loader.TryParseSound(stream, out var soundFormat))
					{
						var source = loadFormat(soundFormat);
						soundFormat.Dispose();
						return source;
					}
				}
			}

			throw new InvalidDataException(filename + " is not a valid sound file!");
		}

		public void Initialize(ISoundLoader[] loaders, IReadOnlyFileSystem fileSystem)
		{
			// Map initialization resets world sounds while the loading theme is still playing.
			if (!loadingMusic || loadingMusicFadeStart.HasValue)
				StopMusic();
			soundEngine.StopAllSounds(loadingMusic ? music : null);

			if (sounds != null)
				foreach (var soundSource in sounds.Values)
					soundSource?.Dispose();

			this.loaders = loaders;
			this.fileSystem = fileSystem;
			ISoundSource LoadIntoMemory(ISoundFormat soundFormat) => soundEngine.AddSoundSourceFromMemory(
				soundFormat.GetPCMInputStream().ReadAllBytes(), soundFormat.Channels, soundFormat.SampleBits, soundFormat.SampleRate);
			sounds = new Cache<string, ISoundSource>(filename => LoadSound(filename, LoadIntoMemory));
			currentSounds.Clear();
			currentNotifications.Clear();
			lastSpeechTimeMs.Clear();
			currentSpeech = null;
			video = null;
		}

		public SoundDevice[] AvailableDevices()
		{
			return soundEngine.AvailableDevices();
		}

		public void SetListenerPosition(WPos position)
		{
			soundEngine.SetListenerPosition(position);
		}

		ISound Play(SoundType type, Player player, string name, bool headRelative, WPos pos, float volumeModifier = 1f, bool loop = false)
		{
			if (string.IsNullOrEmpty(name) || DisableAllSounds || (DisableWorldSounds && type == SoundType.World))
				return null;

			if (player != null && player != player.World.LocalPlayer)
				return null;

			var source = sounds[name];
			if (source == null)
				return null;

			return soundEngine.Play2D(source,
				loop, headRelative, pos,
				InternalSoundVolume * volumeModifier, true);
		}

		// A screen-space sound whose caller supplies the attenuation and panning.
		public ISound PlayScreenSound(string name, WPos position, float volume, float pitch)
		{
			if (string.IsNullOrEmpty(name) || DisableAllSounds || DisableWorldSounds)
				return null;

			var source = sounds[name];
			if (source == null)
				return null;

			return soundEngine.Play2D(source, false, true, position, InternalSoundVolume * volume, false, pitch);
		}

		public void StopAudio()
		{
			if (loadingMusic)
				StopMusic();
			soundEngine.StopAllSounds();
		}

		public void SetLooped(ISound sound, bool looped)
		{
			soundEngine.SetSoundLooping(looped, sound);
		}

		public void SetPosition(ISound sound, WPos position)
		{
			soundEngine.SetSoundPosition(sound, position);
		}

		public void MuteAudio()
		{
			soundEngine.Volume = 0f;
		}

		public void UnmuteAudio()
		{
			soundEngine.Volume = 1f;
		}

		public void SetMusicLooped(bool loop)
		{
			Game.Settings.Sound.Repeat = loop;
			soundEngine.SetSoundLooping(loop, music);
		}

		public bool DisableAllSounds { get; set; }
		public bool DisableWorldSounds { get; set; }
		public void Preload(string name)
		{
			if (string.IsNullOrEmpty(name) || DisableAllSounds || fileSystem == null || sounds == null)
				return;

			if (!fileSystem.Exists(name))
				return;

			_ = sounds[name];
		}

		public ISound Play(SoundType type, string name) { return Play(type, null, name, true, WPos.Zero, 1f); }
		public ISound Play(SoundType type, string name, WPos pos) { return Play(type, null, name, false, pos, 1f); }
		public ISound Play(SoundType type, string name, float volumeModifier) { return Play(type, null, name, true, WPos.Zero, volumeModifier); }
		public ISound Play(SoundType type, string name, WPos pos, float volumeModifier) { return Play(type, null, name, false, pos, volumeModifier); }
		public ISound PlayToPlayer(SoundType type, Player player, string name) { return Play(type, player, name, true, WPos.Zero, 1f); }
		public ISound PlayToPlayer(SoundType type, Player player, string name, WPos pos) { return Play(type, player, name, false, pos, 1f); }
		public ISound PlayLooped(SoundType type, string name) { return Play(type, null, name, true, WPos.Zero, 1f, true); }
		public ISound PlayLooped(SoundType type, string name, WPos pos) { return Play(type, null, name, false, pos, 1f, true); }

		public ISound Play(SoundType type, string[] names, World world, Player player = null, float volumeModifier = 1f)
		{
			return Play(type, player, names.Random(world.LocalRandom), true, WPos.Zero, volumeModifier);
		}

		public ISound Play(SoundType type, string[] names, World world, WPos pos, Player player = null, float volumeModifier = 1f)
		{
			return Play(type, player, names.Random(world.LocalRandom), false, pos, volumeModifier);
		}

		public ISound Play(ISoundFormat soundFormat) => Play(soundFormat, MusicVolume);

		public ISound Play(ISoundFormat soundFormat, float volume)
		{
			return soundEngine.Play2DStream(soundFormat.GetPCMInputStream(), soundFormat.Channels, soundFormat.SampleBits, soundFormat.SampleRate,
				false, true, WPos.Zero, volume);
		}

		public void PlayVideo(byte[] raw, int channels, int sampleBits, int sampleRate)
		{
			StopVideo();
			videoSource = soundEngine.AddSoundSourceFromMemory(raw, channels, sampleBits, sampleRate);
			video = soundEngine.Play2D(videoSource, false, true, WPos.Zero, InternalSoundVolume, false);
		}

		public void PlayVideo()
		{
			if (video != null)
				soundEngine.PauseSound(video, false);
		}

		public void PauseVideo()
		{
			if (video != null)
				soundEngine.PauseSound(video, true);
		}

		public void StopVideo()
		{
			if (video != null)
			{
				soundEngine.StopSound(video);
				videoSource.Dispose();
				videoSource = null;
				video = null;
			}
		}

		public void Tick()
		{
			if (loadingMusic)
			{
				if (loadingMusicFadeStart is long started)
				{
					const float FadeDuration = 1000; // Retail's audio level uses a one-second full-range ramp.
					var remaining = 1 - (Game.RunTime - started) / FadeDuration;
					if (remaining <= 0 || music.Complete)
					{
						var next = musicAfterLoading;
						StopMusic();
						next?.Invoke();
					}
					else
						music.Volume = MusicVolume * CurrentMusic.VolumeModifier * remaining;
				}

				return;
			}

			// Song finished
			if (MusicPlaying && music.Complete)
			{
				StopMusic();
				onMusicComplete();
			}
		}

		Action onMusicComplete;
		public bool MusicPlaying { get; private set; }
		public MusicInfo CurrentMusic { get; private set; }

		public void PlayLoadingMusic(MusicInfo theme)
		{
			if (!theme.Exists)
				return;

			PlayMusic(theme, looped: true);
			loadingMusic = MusicPlaying;
		}

		public void FinishLoadingMusic(bool fade)
		{
			if (!loadingMusic)
				return;

			if (fade)
				loadingMusicFadeStart = Game.RunTime;
			else
				StopMusic();
		}

		public void PlayMusicThen(MusicInfo m, Action then)
		{
			if (m == null || !m.Exists)
				return;

			if (loadingMusic)
			{
				musicAfterLoading = () => PlayMusicThen(m, then);
				return;
			}

			onMusicComplete = then;

			if (m == CurrentMusic && music != null)
			{
				soundEngine.PauseSound(music, false);
				MusicPlaying = true;
				return;
			}

			PlayMusic(m, Game.Settings.Sound.Repeat);
		}

		public void PlayMusic(MusicInfo m, bool looped = false)
		{
			if (m == null || !m.Exists)
				return;

			StopMusic();

			ISound Stream(ISoundFormat soundFormat) => soundEngine.Play2DStream(
				soundFormat.GetPCMInputStream(), soundFormat.Channels, soundFormat.SampleBits, soundFormat.SampleRate,
				looped, true, WPos.Zero, MusicVolume * m.VolumeModifier);

			music = LoadSound(m.Filename, Stream);
			if (music == null)
			{
				onMusicComplete = null;
				return;
			}

			CurrentMusic = m;
			MusicPlaying = true;
		}

		public void PlayMusic()
		{
			if (music == null)
				return;

			MusicPlaying = true;
			soundEngine.PauseSound(music, false);
		}

		public void StopSound(ISound sound)
		{
			if (sound != null)
				soundEngine.StopSound(sound);
		}

		public void StopMusic()
		{
			if (music != null)
			{
				soundEngine.StopSound(music);
				music = null;
			}

			CurrentMusic = null;
			MusicPlaying = false;
			loadingMusic = false;
			loadingMusicFadeStart = null;
			musicAfterLoading = null;
		}

		public void PauseMusic()
		{
			if (music == null)
				return;

			MusicPlaying = false;
			soundEngine.PauseSound(music, true);
		}

		float soundVolumeModifier = 1.0f;
		public float SoundVolumeModifier
		{
			get => soundVolumeModifier;

			set
			{
				soundVolumeModifier = value;
				soundEngine.SetSoundVolume(InternalSoundVolume, music, video);
			}
		}

		float InternalSoundVolume => SoundVolume * soundVolumeModifier;

		public float SoundVolume
		{
			get => Game.Settings.Sound.SoundVolume;

			set
			{
				Game.Settings.Sound.SoundVolume = value;
				soundEngine.SetSoundVolume(InternalSoundVolume, music, video);
			}
		}

		public float MusicVolume
		{
			get => Game.Settings.Sound.MusicVolume;

			set
			{
				Game.Settings.Sound.MusicVolume = value;
				if (music != null)
					music.Volume = value;
			}
		}

		public float VideoVolume
		{
			get => Game.Settings.Sound.VideoVolume;

			set
			{
				Game.Settings.Sound.VideoVolume = value;
				if (video != null)
					video.Volume = value;
			}
		}

		public float MusicSeekPosition => music?.SeekPosition ?? 0;

		public float VideoSeekPosition => video?.SeekPosition ?? 0;

		public bool PlayPredefined(SoundType soundType, Ruleset ruleset, Player player, Actor voicedActor, string type, string definition, string variant,
			bool relative, WPos pos, float volumeModifier, bool attenuateVolume)
		{
			return PlayPredefined(soundType, ruleset, player, voicedActor, type, definition, variant, relative, pos, volumeModifier, attenuateVolume, false);
		}

		// Order batches also treat a mixer or channel-policy rejection as handled.
		public bool PlayPredefined(SoundType soundType, Ruleset ruleset, Player player, Actor voicedActor, string type, string definition, string variant,
			bool relative, WPos pos, float volumeModifier, bool attenuateVolume, bool stopOnRejection)
		{
			if (ruleset == null)
				throw new ArgumentNullException(nameof(ruleset));

			if (definition == null || DisableAllSounds || (DisableWorldSounds && soundType == SoundType.World))
				return false;

			if (ruleset.Voices == null || ruleset.Notifications == null)
				return false;

			var rules = voicedActor != null ? ruleset.Voices[type] : ruleset.Notifications[type];
			if (rules == null)
				return false;

			var id = voicedActor?.ActorID ?? 0;

			SoundPool pool;
			var suffix = rules.DefaultVariant;
			var prefix = rules.DefaultPrefix;

			if (voicedActor != null)
			{
				if (!rules.VoicePools.Value.ContainsKey(definition))
				{
					if (!string.IsNullOrEmpty(Game.ModData?.Manifest?.ExternalModId))
						return false;

					throw new InvalidOperationException($"Can't find {definition} in voice pool.");
				}

				pool = rules.VoicePools.Value[definition];
			}
			else
			{
				if (!rules.NotificationsPools.Value.ContainsKey(definition))
					throw new InvalidOperationException($"Can't find {definition} in notification pool.");

				pool = rules.NotificationsPools.Value[definition];
			}

			var clip = pool.GetNext();
			if (string.IsNullOrEmpty(clip))
				return false;

			if (variant != null)
			{
				if (rules.Variants.TryGetValue(variant, out var v) && !rules.DisableVariants.Contains(definition))
					suffix = v[id % v.Length];
				if (rules.Prefixes.TryGetValue(variant, out var p) && !rules.DisablePrefixes.Contains(definition))
					prefix = p[id % p.Length];
			}

			var name = prefix + clip + suffix;
			// Death cries need separate actor channels, even when several selected units die together.
			var deathCry = voicedActor != null && !relative && voicedActor.IsDead;
			var actorId = voicedActor != null && !deathCry && voicedActor.World.Selection.Contains(voicedActor) ? 0 : id;

			if (!string.IsNullOrEmpty(name) && (player == null || player == player.World.LocalPlayer))
			{
				var attemptedPlayback = false;
				ISound PlaySound()
				{
					var source = sounds[name];
					if (source == null)
						return null;

					attemptedPlayback = true;
					var volume = InternalSoundVolume * volumeModifier * pool.VolumeModifier;
					return soundEngine.Play2D(source, false, relative, pos, volume, attenuateVolume);
				}

				if (pool.Type == SoundPool.InterruptType.Overlap)
				{
					if (PlaySound() == null)
						return stopOnRejection && attemptedPlayback;
				}
				else if (voicedActor == null)
				{
					var isSpeech = string.Equals(type, "speech", StringComparison.OrdinalIgnoreCase);
					if (isSpeech)
					{
						var nowMs = Environment.TickCount64;
						if (SpeechCooldownsMs.TryGetValue(definition, out var cooldownMs)
							&& lastSpeechTimeMs.TryGetValue(definition, out var lastMs)
							&& nowMs - lastMs < cooldownMs)
							return false;

						if (currentSpeech != null && !currentSpeech.Complete)
						{
							if (CriticalSpeechNotifications.Contains(definition) || pool.Type == SoundPool.InterruptType.Interrupt)
								soundEngine.StopSound(currentSpeech);
							else
								return false;
						}

						var speechSound = PlaySound();
						if (speechSound == null)
							return false;

						currentSpeech = speechSound;
						lastSpeechTimeMs[definition] = nowMs;
						currentNotifications[name] = speechSound;
						return true;
					}

					if (currentNotifications.TryGetValue(name, out var currentNotification) && !currentNotification.Complete)
					{
						if (pool.Type == SoundPool.InterruptType.Interrupt)
							soundEngine.StopSound(currentNotification);
						else if (pool.Type == SoundPool.InterruptType.DoNotPlay)
							return false;
					}

					var sound = PlaySound();
					if (sound == null)
						return false;
					else
						currentNotifications[name] = sound;
				}
				else
				{
					if (currentSounds.TryGetValue(actorId, out var currentSound) && !currentSound.Complete)
					{
						if (deathCry || pool.Type == SoundPool.InterruptType.Interrupt)
							soundEngine.StopSound(currentSound);
						else if (pool.Type == SoundPool.InterruptType.DoNotPlay)
							return stopOnRejection;
					}

					var sound = PlaySound();
					if (sound == null)
						return stopOnRejection && attemptedPlayback;
					else
						currentSounds[actorId] = sound;
				}
			}

			return true;
		}

		public bool PlayNotification(Ruleset rules, Player player, string type, string notification, string variant)
		{
			if (rules == null)
				throw new ArgumentNullException(nameof(rules));

			if (type == null || notification == null)
				return false;

			return PlayPredefined(SoundType.UI, rules, player, null, type.ToLowerInvariant(), notification, variant, true, WPos.Zero, 1f, false);
		}

		public void Dispose()
		{
			StopAudio();
			if (sounds != null)
				foreach (var soundSource in sounds.Values)
					soundSource?.Dispose();

			soundEngine.Dispose();
		}
	}
}
