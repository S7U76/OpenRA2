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
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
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

		public override object Create(ActorInitializer init) => new Ra2VehicleMoveSound(init.Self, this);
	}

	public sealed class Ra2VehicleMoveSound : ConditionalTrait<Ra2VehicleMoveSoundInfo>, INotifyRemovedFromWorld
	{
		const int StopGraceFrames = 3;

		readonly Mobile mobile;
		int? lastMovingTick;
		bool observed;

		public Ra2VehicleMoveSound(Actor self, Ra2VehicleMoveSoundInfo info)
			: base(info)
		{
			mobile = self.Trait<Mobile>();
		}

		internal bool StartedMoving(Actor self, int tick)
		{
			if (IsTraitDisabled || !self.IsInWorld || self.IsDead)
				return false;

			// Mobile's first UpdateMovement diffs against uninitialized oldPos and
			// reports one bogus Horizontal tick on a newly created unit (MCV at game start).
			if (!observed)
			{
				observed = true;
				lastMovingTick = tick - StopGraceFrames - 2;
				return false;
			}

			// RA2 FootClass::AI drives MoveSound from the locomotion's moving state,
			// not from facing changes; counting Turn here re-fires vgristaa on every rotate.
			if ((mobile.CurrentMovementTypes & MovementType.Horizontal) == 0)
				return false;

			var start = lastMovingTick is not int last || tick - last > StopGraceFrames + 1;
			lastMovingTick = tick;
			return start;
		}

		internal bool IsAttached(Actor self, int tick) =>
			self.IsInWorld && !self.IsDead && !IsTraitDisabled && lastMovingTick is int last && tick - last <= StopGraceFrames;

		protected override void TraitDisabled(Actor self) { lastMovingTick = null; observed = false; }
		void INotifyRemovedFromWorld.RemovedFromWorld(Actor self) { lastMovingTick = null; observed = false; }
	}

	public sealed class Ra2VehicleMoveSoundsInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) => new Ra2VehicleMoveSounds();
	}

	public sealed class Ra2VehicleMoveSounds : ITickRender, INotifyActorDisposing
	{
		const int EventLimit = 5;
		const int RangePixels = 10 * 60;
		const int MinimumPredelay = 33;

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

		readonly List<Playback> playbacks = new();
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
					if (entry.Trait.StartedMoving(entry.Actor, tick) && audible)
						Queue(wr, entry.Actor, entry.Trait, now);
			}

			for (var i = playbacks.Count - 1; i >= 0; i--)
			{
				var playback = playbacks[i];
				if (playback.Actor != null)
				{
					if (playback.Trait.IsAttached(playback.Actor, tick))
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
					var pitch = (100 + random.Next(info.PitchShift.X, info.PitchShift.Y + 1)) / 100f;
					playback.Volume = info.Volume / 100f * (100 - random.Next(info.VolumeShift + 1)) / 100f;
					playback.Sound = Game.Sound.PlayScreenSound(info.SoundFiles.Random(random), playback.Pan,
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

		void Queue(WorldRenderer wr, Actor actor, Ra2VehicleMoveSound trait, long now)
		{
			var playback = new Playback { Actor = actor, Trait = trait };
			UpdatePosition(wr, playback);
			if (playback.Attenuation == 0f)
				return;

			var count = 0;
			var quietest = -1;
			for (var i = 0; i < playbacks.Count; i++)
			{
				var other = playbacks[i];
				if (other.Trait.Info.Event != trait.Info.Event || other.Sound is { Complete: true })
					continue;

				count++;
				if (quietest < 0 || other.Attenuation < playbacks[quietest].Attenuation)
					quietest = i;
			}

			if (count >= EventLimit)
			{
				if (playbacks[quietest].Attenuation >= playback.Attenuation)
					return;

				Remove(quietest);
			}

			var delay = Game.CosmeticRandom.Next(trait.Info.Delay + 1);
			playback.StartTime = now + (delay < MinimumPredelay ? 0 : delay);
			playbacks.Add(playback);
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

		internal static float Attenuation(Rectangle viewport, int2 position)
		{
			// RA2 1.006 measures outside the tactical viewport and weights Y twice.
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
		}

		void INotifyActorDisposing.Disposing(Actor self) => StopAll();
	}
}
