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

using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using OpenRA.Mods.Common.AudioLoaders;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	public class RocketeerMoveSoundInfo : TraitInfo, Requires<RocketeerInfo>
	{
		public override object Create(ActorInitializer init) { return new RocketeerMoveSound(); }
	}
	public class RocketeerMoveSound : IActiveTick, INotifyCreated, INotifyRemovedFromWorld
	{
		sealed class CachedWav
		{
			public readonly byte[] Pcm;
			public readonly int Channels;
			public readonly int SampleBits;
			public readonly int SampleRate;
			public CachedWav(byte[] pcm, int channels, int sampleBits, int sampleRate)
			{
				Pcm = pcm; Channels = channels; SampleBits = sampleBits; SampleRate = sampleRate;
			}
		}

		// The public Sound facade has no frequency control; use its existing mixer without changing the engine.
		static readonly FieldInfo MixerField = typeof(Sound).GetField("soundEngine", BindingFlags.Instance | BindingFlags.NonPublic);
		static readonly ConditionalWeakTable<World, HashSet<RocketeerMoveSound>> ActiveSoundsByWorld = new();
		static readonly Dictionary<string, CachedWav> WavCache = new();
		Rocketeer rocketeer;
		HashSet<RocketeerMoveSound> activeSounds;
		ISound sound;
		ISoundSource source;
		bool running, suppressed, activeRegistered;
		int stopFrames, frequency;
		float volume;

		void INotifyCreated.Created(Actor self)
		{
			rocketeer = self.Trait<Rocketeer>();
			activeSounds = ActiveSoundsByWorld.GetValue(self.World, _ => new HashSet<RocketeerMoveSound>());
		}

		internal void Activate(Actor self)
		{
			if (activeRegistered)
				return;

			activeRegistered = true;
			self.World.AddActiveTick(self, this);
		}

		bool HasThreeOtherActiveSounds()
		{
			if (activeSounds == null || activeSounds.Count < 3) return false;
			var active = 0;
			List<RocketeerMoveSound> finished = null;
			foreach (var item in activeSounds)
			{
				if (item.sound == null || item.sound.Complete)
				{
					(finished ??= new List<RocketeerMoveSound>()).Add(item);
					continue;
				}
				if (item != this && ++active >= 3)
					break;
			}
			if (finished != null)
				foreach (var f in finished)
					activeSounds.Remove(f);
			return active >= 3;
		}

		static CachedWav LoadWav(string filename)
		{
			if (WavCache.TryGetValue(filename, out var cached))
				return cached;
			using var clip = new WavFormat(Game.ModData.DefaultFileSystem.Open(filename));
			using var pcm = clip.GetPCMInputStream();
			cached = new CachedWav(pcm.ReadAllBytes(), clip.Channels, clip.SampleBits, clip.SampleRate);
			WavCache[filename] = cached;
			return cached;
		}

		void IActiveTick.ActiveTick(Actor self)
		{
			if (!RocketeerTiming.IsStep(self.World))
			{
				if (sound != null) sound.SetPosition(self.CenterPosition);
				return;
			}
			// FootClass::AI tests Is_Moving_Now, then holds the event for three frames.
			var state = rocketeer.Motion.State;
			var moving = state != JumpjetState.Grounded && state != JumpjetState.Hovering;
			if (moving) stopFrames = 3;
			if (moving && !running)
			{
				running = true;
				suppressed = self.World.ShroudObscures(self.CenterPosition) || HasThreeOtherActiveSounds();
				if (!suppressed)
				{
					// sound.ini RocketeerMoveLoop: attack/loop/random/decay, Limit=3, FShift=-5..5, VShift=10, Volume=25.
					frequency = 100 + Game.CosmeticRandom.Next(-5, 6);
					volume = (25 + Game.CosmeticRandom.Next(-10, 11)) / 100f;
					Play(self, "iroclo1.wav");
				}
			}
			else if (!moving && running && stopFrames-- == 0)
			{
				if (!suppressed) Play(self, "iroclo3.wav");
				running = false;
			}
			else if (running && !suppressed && (sound == null || sound.Complete))
				Play(self, $"iroclo2{(char)('a' + Game.CosmeticRandom.Next(3))}.wav");
			if (sound != null) sound.SetPosition(self.CenterPosition);
			if (!running && sound != null && sound.Complete) Stop();
			if (!moving && !running && sound == null)
			{
				activeRegistered = false;
				self.World.RemoveActiveTick(this);
			}
		}
		void Play(Actor self, string filename)
		{
			Stop();
			if (Game.Sound.DisableAllSounds || Game.Sound.DisableWorldSounds) return;
			var mixer = (ISoundEngine)MixerField.GetValue(Game.Sound);
			var wav = LoadWav(filename);
			source = mixer.AddSoundSourceFromMemory(wav.Pcm, wav.Channels, wav.SampleBits, wav.SampleRate * frequency / 100);
			sound = mixer.Play2D(source, false, false, self.CenterPosition,
				Game.Sound.SoundVolume * Game.Sound.SoundVolumeModifier * volume, false);
			if (sound == null)
			{
				// A full mixer rejects this movement event. Retrying would decode and upload a clip every tick.
				suppressed = true;
				Stop();
			}
			else
				activeSounds?.Add(this);
		}
		void Stop()
		{
			activeSounds?.Remove(this);
			Game.Sound.StopSound(sound);
			sound = null;
			source?.Dispose(); source = null;
		}
		void INotifyRemovedFromWorld.RemovedFromWorld(Actor self)
		{
			Stop();
			running = false;
			if (activeRegistered)
			{
				activeRegistered = false;
				self.World.RemoveActiveTick(this);
			}
		}
	}
}
