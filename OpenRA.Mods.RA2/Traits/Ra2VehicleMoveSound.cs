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
using OpenRA.Graphics;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	public sealed class Ra2VehicleMoveSoundInfo : ConditionalTraitInfo, Requires<MobileInfo>
	{
		[FieldLoader.Require]
		public readonly string Event = null;

		[FieldLoader.Require]
		public readonly string[] SoundFiles = null;

		public readonly int Volume = 80;
		public readonly int VolumeShift = 0;
		public readonly int2 PitchShift = int2.Zero;
		public readonly int Delay = 0;
		public readonly int Limit = 3;

		public override object Create(ActorInitializer init) => new Ra2VehicleMoveSound(init.Self, this);
	}

	public sealed class Ra2VehicleMoveSound : ConditionalTrait<Ra2VehicleMoveSoundInfo>, INotifyRemovedFromWorld
	{
		public const int StopGraceMs = 250;
		public const int MinStopGraceTicks = 3;
		public const long ActorRetriggerCooldownMs = 1000;

		public struct MovementTracker
		{
			int? lastMovingTick;
			long lastTriggeredMs;
			bool hasTriggered;
			bool observed;

			public bool IsMoving { get; private set; }

			public bool Update(
				bool hasHorizontal,
				bool hasTurn,
				bool hasMoveActivity,
				int tick,
				int stopGraceTicks,
				long nowMs)
			{
				// Mobile's first UpdateMovement diffs against uninitialized oldPos and
				// reports one bogus Horizontal tick on a newly created unit (MCV at game start).
				if (!observed)
				{
					observed = true;
					IsMoving = false;
					lastMovingTick = null;
					return false;
				}

				if (!IsMoving)
				{
					// Only enter moving state on actual horizontal displacement so rotating in place
					// to aim or face a target does not fire vehicle move-start audio.
					if (!hasHorizontal)
						return false;

					IsMoving = true;
					lastMovingTick = tick;

					if (hasTriggered && nowMs - lastTriggeredMs < ActorRetriggerCooldownMs)
						return false;

					hasTriggered = true;
					lastTriggeredMs = nowMs;
					return true;
				}

				// Once moving, turning corners or briefly waiting on traffic inside an active Move
				// activity keeps the movement session continuous instead of re-triggering move-start audio.
				if (hasHorizontal || hasTurn || hasMoveActivity)
				{
					lastMovingTick = tick;
					return false;
				}

				if (lastMovingTick is int last && tick - last > stopGraceTicks)
				{
					IsMoving = false;
					lastMovingTick = null;
				}

				return false;
			}

			public void Reset()
			{
				IsMoving = false;
				lastMovingTick = null;
				observed = false;
			}

			public void ClearMoving()
			{
				IsMoving = false;
			}
		}

		readonly Mobile mobile;
		MovementTracker tracker;

		public Ra2VehicleMoveSound(Actor self, Ra2VehicleMoveSoundInfo info)
			: base(info)
		{
			mobile = self.Trait<Mobile>();
		}

		public static int ComputeStopGraceTicks(int timestepMs) =>
			Math.Max(MinStopGraceTicks, StopGraceMs / Math.Max(1, timestepMs));

		internal bool StartedMoving(Actor self, int tick, long nowMs)
		{
			if (IsTraitDisabled || !self.IsInWorld || self.IsDead)
			{
				tracker.ClearMoving();
				return false;
			}

			var movement = mobile.CurrentMovementTypes;
			var hasHorizontal = (movement & MovementType.Horizontal) != 0;
			var hasTurn = (movement & MovementType.Turn) != 0;
			var hasMoveActivity = self.CurrentActivity != null && self.CurrentActivity.FirstActivityImplementing<Move>() != null;

			return tracker.Update(
				hasHorizontal,
				hasTurn,
				hasMoveActivity,
				tick,
				ComputeStopGraceTicks(self.World.Timestep),
				nowMs);
		}

		internal bool IsAttached(Actor self) =>
			self.IsInWorld && !self.IsDead && !IsTraitDisabled && tracker.IsMoving;

		protected override void TraitDisabled(Actor self) => tracker.Reset();
		void INotifyRemovedFromWorld.RemovedFromWorld(Actor self) => tracker.Reset();
	}

	public sealed class Ra2VehicleMoveSoundsInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) => new Ra2VehicleMoveSounds();
	}

	public sealed class Ra2VehicleMoveSounds : ITickRender, INotifyActorDisposing
	{
		public const int DefaultEventLimit = 3;
		public const int MaxGlobalConcurrent = 6;
		public const int MinEventSpacingMs = 120;
		public const int MinGlobalSpacingMs = 45;
		public const int SpacingJitterMs = 65;
		public const int FirstInstanceMaxPredelayMs = 150;
		public const int MaxQueuedPredelayMs = 550;
		public const float InterruptAttenuationThreshold = 0.25f;

		const int RangePixels = 10 * 60;
		const int MinimumPredelay = 33;

		static readonly float[] ConcurrentDuckingScales = { 1f, 0.72f, 0.52f, 0.4f };

		public sealed class SampleShuffleBag
		{
			readonly List<int> remaining = [];
			int lastIndex = -1;

			public string Next(string[] files, MersenneTwister random)
			{
				if (files == null || files.Length == 0)
					return null;

				if (files.Length == 1)
				{
					lastIndex = 0;
					return files[0];
				}

				if (remaining.Count == 0)
				{
					for (var i = 0; i < files.Length; i++)
						remaining.Add(i);
				}

				var pickSlot = random.Next(remaining.Count);
				if (remaining.Count > 1 && remaining[pickSlot] == lastIndex)
					pickSlot = (pickSlot + 1 + random.Next(remaining.Count - 1)) % remaining.Count;

				var chosen = remaining[pickSlot];
				remaining.RemoveAt(pickSlot);
				lastIndex = chosen;
				return files[chosen];
			}
		}

		sealed class Playback
		{
			public Actor Actor;
			public Ra2VehicleMoveSound Trait;
			public long StartTime;
			public float Attenuation;
			public WPos Pan;
			public ISound Sound;
			public float Volume;
		}

		readonly List<Playback> playbacks = [];
		readonly Dictionary<string, SampleShuffleBag> shuffleBags = new(StringComparer.OrdinalIgnoreCase);
		readonly Dictionary<string, long> lastEventScheduleMs = new(StringComparer.OrdinalIgnoreCase);
		long lastGlobalScheduleMs = long.MinValue;
		int lastWorldTick = -1;

		void ITickRender.TickRender(WorldRenderer wr, Actor self)
		{
			var world = self.World;
			var tick = world.WorldTick;
			var now = Game.RunTime;
			var audible = !world.Paused && !world.PredictedPaused && !world.IsGameOver &&
				!Game.Sound.DisableAllSounds && !Game.Sound.DisableWorldSounds;
			if (!audible)
				StopAll();

			if (tick != lastWorldTick)
			{
				lastWorldTick = tick;
				foreach (var entry in world.ActorsWithTrait<Ra2VehicleMoveSound>())
					if (entry.Trait.StartedMoving(entry.Actor, tick, now) && audible)
						Queue(wr, entry.Actor, entry.Trait, now);
			}

			for (var i = playbacks.Count - 1; i >= 0; i--)
			{
				var playback = playbacks[i];
				if (playback.Actor != null)
				{
					if (playback.Trait.IsAttached(playback.Actor))
						UpdatePosition(wr, playback);
					else
						playback.Actor = null;
				}

				if (playback.Sound is { Complete: true } || playback.Attenuation == 0f)
				{
					Remove(i);
					continue;
				}

				if (playback.Sound == null && now >= playback.StartTime)
				{
					var info = playback.Trait.Info;
					var random = Game.CosmeticRandom;
					var concurrent = CountPlayingForEvent(info.Event);
					var ducking = GetConcurrentDuckingScale(concurrent);
					var pitch = ComputePitch(info.PitchShift, concurrent, random);
					playback.Volume = info.Volume / 100f * (100 - random.Next(info.VolumeShift + 1)) / 100f * ducking;

					var clip = PickNextSample(info.Event, info.SoundFiles, random);
					playback.Sound = Game.Sound.PlayScreenSound(clip, playback.Pan,
						playback.Volume * playback.Attenuation, pitch);
					if (playback.Sound == null)
						Remove(i);
				}
				else if (playback.Sound != null)
				{
					playback.Sound.SetPosition(playback.Pan);
					playback.Sound.Volume = Game.Sound.SoundVolume * Game.Sound.SoundVolumeModifier *
						playback.Volume * playback.Attenuation;
				}
			}
		}

		public static float GetConcurrentDuckingScale(int activeCount)
		{
			if (activeCount <= 0)
				return ConcurrentDuckingScales[0];

			return activeCount < ConcurrentDuckingScales.Length
				? ConcurrentDuckingScales[activeCount]
				: ConcurrentDuckingScales[^1];
		}

		public static float ComputePitch(int2 pitchShift, int concurrentCount, MersenneTwister random)
		{
			if (pitchShift.X != 0 || pitchShift.Y != 0)
			{
				var min = Math.Min(pitchShift.X, pitchShift.Y);
				var max = Math.Max(pitchShift.X, pitchShift.Y);
				return (100 + random.Next(min, max + 1)) / 100f;
			}

			// Apply subtle detune when layering zero-PitchShift events to prevent comb-filtering.
			if (concurrentCount > 0)
				return (100 + random.Next(-4, 5)) / 100f;

			return 1f;
		}

		public static bool TryComputeScheduledStartTime(
			long now,
			int configuredDelay,
			int activeSameEventCount,
			long lastEventSchedule,
			long lastGlobalSchedule,
			MersenneTwister random,
			out long scheduledStart)
		{
			var maxDelay = Math.Max(0, configuredDelay);
			long baseDelay;
			if (activeSameEventCount == 0 && maxDelay > 0)
			{
				var firstCap = Math.Min(maxDelay, FirstInstanceMaxPredelayMs);
				var raw = random.Next(firstCap + 1);
				baseDelay = raw < MinimumPredelay ? 0 : raw;
			}
			else if (maxDelay > 0)
			{
				var raw = random.Next(maxDelay + 1);
				baseDelay = raw < MinimumPredelay ? 0 : raw;
			}
			else
			{
				baseDelay = 0;
			}

			var startTime = now + baseDelay;

			if (lastEventSchedule != long.MinValue)
			{
				var minAllowed = lastEventSchedule + MinEventSpacingMs;
				if (startTime < minAllowed)
					startTime = minAllowed + random.Next(SpacingJitterMs + 1);
			}

			if (lastGlobalSchedule != long.MinValue)
			{
				var minGlobal = lastGlobalSchedule + MinGlobalSpacingMs;
				if (startTime < minGlobal)
					startTime = minGlobal + random.Next(SpacingJitterMs / 2 + 1);
			}

			if (startTime - now > MaxQueuedPredelayMs)
			{
				scheduledStart = 0;
				return false;
			}

			scheduledStart = startTime;
			return true;
		}

		string PickNextSample(string eventName, string[] files, MersenneTwister random)
		{
			if (!shuffleBags.TryGetValue(eventName, out var bag))
			{
				bag = new SampleShuffleBag();
				shuffleBags[eventName] = bag;
			}

			return bag.Next(files, random);
		}

		int CountPlayingForEvent(string eventName)
		{
			var count = 0;
			for (var i = 0; i < playbacks.Count; i++)
			{
				var other = playbacks[i];
				if (other.Sound != null && !other.Sound.Complete &&
					string.Equals(other.Trait.Info.Event, eventName, StringComparison.OrdinalIgnoreCase))
					count++;
			}

			return count;
		}

		void Queue(WorldRenderer wr, Actor actor, Ra2VehicleMoveSound trait, long now)
		{
			// Never stack a second move-start sound for the same actor while its previous one is active/queued.
			for (var i = 0; i < playbacks.Count; i++)
			{
				var existing = playbacks[i];
				if (existing.Actor == actor && existing.Sound is not { Complete: true })
					return;
			}

			var playback = new Playback { Actor = actor, Trait = trait };
			UpdatePosition(wr, playback);
			if (playback.Attenuation == 0f)
				return;

			var eventName = trait.Info.Event;
			var eventLimit = trait.Info.Limit > 0 ? Math.Min(trait.Info.Limit, DefaultEventLimit) : DefaultEventLimit;

			var eventCount = 0;
			var quietestEvent = -1;
			var globalCount = 0;
			var quietestGlobal = -1;
			for (var i = 0; i < playbacks.Count; i++)
			{
				var other = playbacks[i];
				if (other.Sound is { Complete: true })
					continue;

				globalCount++;
				if (quietestGlobal < 0 || other.Attenuation < playbacks[quietestGlobal].Attenuation)
					quietestGlobal = i;

				if (!string.Equals(other.Trait.Info.Event, eventName, StringComparison.OrdinalIgnoreCase))
					continue;

				eventCount++;
				if (quietestEvent < 0 || other.Attenuation < playbacks[quietestEvent].Attenuation)
					quietestEvent = i;
			}

			// Non-interrupting limit enforcement: only replace an existing instance if the new
			// one is noticeably closer/louder, avoiding hard clicks from cutting playing sounds.
			if (eventCount >= eventLimit)
			{
				if (quietestEvent < 0 ||
					playback.Attenuation <= playbacks[quietestEvent].Attenuation + InterruptAttenuationThreshold)
					return;

				Remove(quietestEvent);
				globalCount--;
				quietestGlobal = FindQuietestGlobal();
			}

			if (globalCount >= MaxGlobalConcurrent)
			{
				if (quietestGlobal < 0 ||
					playback.Attenuation <= playbacks[quietestGlobal].Attenuation + InterruptAttenuationThreshold)
					return;

				Remove(quietestGlobal);
			}

			var lastEventSchedule = lastEventScheduleMs.TryGetValue(eventName, out var lastEv)
				? lastEv
				: long.MinValue;

			if (!TryComputeScheduledStartTime(
				now,
				trait.Info.Delay,
				eventCount,
				lastEventSchedule,
				lastGlobalScheduleMs,
				Game.CosmeticRandom,
				out var startTime))
				return;

			playback.StartTime = startTime;
			lastEventScheduleMs[eventName] = startTime;
			lastGlobalScheduleMs = startTime;
			playbacks.Add(playback);
		}

		int FindQuietestGlobal()
		{
			var quietest = -1;
			for (var i = 0; i < playbacks.Count; i++)
			{
				var other = playbacks[i];
				if (other.Sound is { Complete: true })
					continue;

				if (quietest < 0 || other.Attenuation < playbacks[quietest].Attenuation)
					quietest = i;
			}

			return quietest;
		}

		static void UpdatePosition(WorldRenderer wr, Playback playback)
		{
			var viewport = wr.Viewport.VisibleWorldRectangle;
			var position = wr.ScreenPxPosition(playback.Actor.CenterPosition);
			playback.Attenuation = Attenuation(viewport, position);
			var halfWidth = Math.Max(1f, viewport.Width * 0.5f);
			var pan = Math.Clamp((position.X - viewport.Left - halfWidth) / halfWidth, -1f, 1f);
			playback.Pan = new WPos((int)(1024 * pan), 0, -(int)(1024 * MathF.Sqrt(1f - pan * pan)));
		}

		public static float Attenuation(Rectangle viewport, int2 position)
		{
			// Measure distance outside the tactical viewport and weight Y twice for isometric aspect.
			var x = Math.Max(0, Math.Max(viewport.Left - position.X, position.X - viewport.Right));
			var y = Math.Max(0, Math.Max(viewport.Top - position.Y, position.Y - viewport.Bottom));
			var distance = Math.Max(x, 2 * y);
			var gain = (RangePixels - distance) / (float)RangePixels;
			return gain >= 0.05f ? gain : 0f;
		}

		void Remove(int index)
		{
			Game.Sound.StopSound(playbacks[index].Sound);
			playbacks.RemoveAt(index);
		}

		void StopAll()
		{
			foreach (var playback in playbacks)
				Game.Sound.StopSound(playback.Sound);

			playbacks.Clear();
			lastEventScheduleMs.Clear();
			lastGlobalScheduleMs = long.MinValue;
		}

		void INotifyActorDisposing.Disposing(Actor self) => StopAll();
	}
}
