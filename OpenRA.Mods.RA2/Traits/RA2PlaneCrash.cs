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
using System.Runtime.CompilerServices;
using OpenRA.Activities;
using OpenRA.GameRules;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	// Pure deterministic math for RA2 1.006 crashing planes:
	// FootClass::Crash: RollSpeed in +/-[0.10..0.25], PitchSpeed in [0.00..0.10] rad/tick
	// TechnoClass::AI: AngleX += RollSpeed, AngleY += PitchSpeed
	// FlyLocomotionClass::Movement_AI: 20 leptons/tick crash descent (clamped >= 1) + 1 lepton/tick^2 gravity
	// FlyLocomotionClass::Draw_Matrix mapped to Ra2VoxelRendererWorld (Rz(yaw) * Ry(pitch) * Rx(roll))
	public sealed class RA2PlaneCrashMotion
	{
		public const int BaseCrashDescentLeptons = 20;
		public const int GravityAccelLeptonsPerTick2 = 1;
		public const double MinRollSpeedRad = 0.10;
		public const double RollSpeedRangeRad = 0.15;
		public const double MaxPitchSpeedRad = 0.10;
		public const double LeptonsPerWDistZ = 104.0 / 724.0;
		public const double WDistZPerLepton = 724.0 / 104.0;

		public double AngleXRad { get; private set; }
		public double AngleYRad { get; private set; }
		public double RollSpeedRad { get; private set; }
		public double PitchSpeedRad { get; private set; }
		public int FallVelocityLeptons { get; private set; }

		public WAngle OpenRaRoll => RadToWAngle(AngleXRad);
		public WAngle OpenRaPitch => RadToWAngle(-AngleYRad);

		public static WAngle RadToWAngle(double radians)
		{
			return new WAngle((int)Math.Round(radians * 1024.0 / (2.0 * Math.PI)));
		}

		public static int ToHeightLeptons(int heightWDist)
		{
			return (int)Math.Round(heightWDist * LeptonsPerWDistZ);
		}

		public static int ToHeightWDist(int heightLeptons)
		{
			return (int)Math.Round(heightLeptons * WDistZPerLepton);
		}

		public void InitTumble(MersenneTwister rng)
		{
			var rollFrac = rng.Next(0, int.MaxValue) / (double)int.MaxValue;
			var pitchFrac = rng.Next(0, int.MaxValue) / (double)int.MaxValue;
			var rollSign = rng.Next(2) == 0 ? -1.0 : 1.0;

			RollSpeedRad = rollSign * (MinRollSpeedRad + rollFrac * RollSpeedRangeRad);
			PitchSpeedRad = pitchFrac * MaxPitchSpeedRad;
		}

		public void SetTumbleSpeeds(double rollSpeedRad, double pitchSpeedRad)
		{
			RollSpeedRad = rollSpeedRad;
			PitchSpeedRad = pitchSpeedRad;
		}

		// Advances one simulation tick and returns the new height in RA2 leptons (<= 0 means ground impact).
		public int Step(int currentHeightLeptons)
		{
			// FlyLocomotion crash descent step (20 leptons/tick, clamped >= 1 before gravity).
			var afterGlide = Math.Max(1, currentHeightLeptons - BaseCrashDescentLeptons);

			// FallVelocity += 1 lepton/tick^2; Z -= FallVelocity.
			FallVelocityLeptons += GravityAccelLeptonsPerTick2;
			var nextHeight = afterGlide - FallVelocityLeptons;

			// accumulate 3D tumble angles.
			AngleXRad += RollSpeedRad;
			AngleYRad += PitchSpeedRad;

			return nextHeight;
		}
	}

	[Desc("RA2 1.006 crashing plane husk physics, 3D tumble, smoke trail, and authentic sound.ini crash/impact audio.")]
	public class RA2PlaneCrashInfo : TraitInfo, IRulesetLoaded, Requires<AircraftInfo>
	{
		[WeaponReference]
		[Desc("Explosion weapon triggered when the crashing plane impacts the ground or water.")]
		public readonly string Explosion = "PlaneCrashExplode";

		[Desc("Crashing sound(s) played while falling (sound.ini CrashingSound). Stopped immediately on impact.")]
		public readonly string[] CrashingSounds = Array.Empty<string>();

		[Desc("Volume multiplier for CrashingSounds matching RA2 sound.ini Volume/100.")]
		public readonly float CrashingSoundVolume = 0.50f;

		[Desc("Sound(s) played on land impact (sound.ini ImpactLandSound = GenAircraftCrash).")]
		public readonly string[] ImpactLandSounds = { "vaircraa.wav", "vaircrab.wav", "vaircrac.wav" };

		[Desc("Volume multiplier for ImpactLandSounds matching RA2 sound.ini Volume/100.")]
		public readonly float ImpactLandSoundVolume = 0.50f;

		[Desc("Sound(s) played on water impact (sound.ini ImpactWaterSound = ExplosionWaterLarge).")]
		public readonly string[] ImpactWaterSounds = { "gexpwala.wav", "gexpwalb.wav", "gexpwalc.wav" };

		[Desc("Volume multiplier for ImpactWaterSounds matching RA2 sound.ini Volume/100.")]
		public readonly float ImpactWaterSoundVolume = 0.55f;

		[Desc("Smoke image spawned behind the crashing plane (RA2 SGRYSMK1).")]
		public readonly string SmokeImage = "smallsmoke";

		[SequenceReference(nameof(SmokeImage), allowNullImage: true)]
		[Desc("Smoke sequence to play.")]
		public readonly string SmokeSequence = "idle";

		[PaletteReference]
		[Desc("Palette used for crash smoke.")]
		public readonly string SmokePalette = "effect";

		[Desc("Percentage chance (0-100) per tick to spawn crash smoke (RA2 = 80%).")]
		public readonly int SmokeChance = 80;

		public WeaponInfo ExplosionWeapon { get; private set; }

		public override object Create(ActorInitializer init) { return new RA2PlaneCrash(init, this); }

		public void RulesetLoaded(Ruleset rules, ActorInfo ai)
		{
			if (string.IsNullOrEmpty(Explosion))
				return;

			var weaponName = Explosion.ToLowerInvariant();
			if (!rules.Weapons.TryGetValue(weaponName, out var weapon))
				throw new YamlException($"Weapons Ruleset does not contain an entry '{weaponName}'");

			ExplosionWeapon = weapon;
		}
	}

	public class RA2PlaneCrash : IEffectiveOwner, INotifyCreated, INotifyRemovedFromWorld, INotifyActorDisposing
	{
		readonly RA2PlaneCrashInfo info;
		readonly Player effectiveOwner;
		readonly int? initialHorizontalSpeed;
		ISound crashingSound;

		public RA2PlaneCrash(ActorInitializer init, RA2PlaneCrashInfo info)
		{
			this.info = info;
			effectiveOwner = init.GetValue<EffectiveOwnerInit, Player>(info, init.Self.Owner);
			initialHorizontalSpeed = init.GetOrDefault<RA2PlaneCrashSpeedInit>()?.Value;
		}

		bool IEffectiveOwner.Disguised => true;
		Player IEffectiveOwner.Owner => effectiveOwner;

		void INotifyCreated.Created(Actor self)
		{
			var aircraft = self.Trait<Aircraft>();
			var heightAboveTerrain = self.World.Map.DistanceAboveTerrain(self.CenterPosition).Length;

			// RA2 1.006 FootClass::Crash: if Height <= 0 (killed while landed/parked),
			// Crash() returns false immediately — no tumbling husk, no crashing sound, no second blast.
			if (heightAboveTerrain <= aircraft.LandAltitude.Length)
			{
				self.World.AddFrameEndTask(w =>
				{
					if (!self.Disposed)
						self.Dispose();
				});
				return;
			}

			if (info.CrashingSounds.Length > 0)
				crashingSound = Game.Sound.Play(SoundType.World, info.CrashingSounds, self.World, self.CenterPosition, null, info.CrashingSoundVolume);

			self.QueueActivity(false, new RA2PlaneCrashActivity(self, info, this, initialHorizontalSpeed));
		}

		public void StopCrashingSound()
		{
			if (crashingSound != null)
			{
				Game.Sound.StopSound(crashingSound);
				crashingSound = null;
			}
		}

		void INotifyRemovedFromWorld.RemovedFromWorld(Actor self)
		{
			StopCrashingSound();
		}

		void INotifyActorDisposing.Disposing(Actor self)
		{
			StopCrashingSound();
		}
	}

	sealed class RA2PlaneCrashActivity : Activity
	{
		readonly Aircraft aircraft;
		readonly RA2PlaneCrashInfo info;
		readonly RA2PlaneCrash ownerTrait;
		readonly int? initialHorizontalSpeed;
		readonly RA2PlaneCrashMotion motion = new();
		int currentHeightLeptons;
		bool initialized;

		public RA2PlaneCrashActivity(Actor self, RA2PlaneCrashInfo info, RA2PlaneCrash ownerTrait, int? initialHorizontalSpeed)
		{
			this.info = info;
			this.ownerTrait = ownerTrait;
			this.initialHorizontalSpeed = initialHorizontalSpeed;
			IsInterruptible = false;
			aircraft = self.Trait<Aircraft>();
			motion.InitTumble(self.World.SharedRandom);
		}

		public override bool Tick(Actor self)
		{
			if (self.IsDead || self.Disposed)
			{
				ownerTrait.StopCrashingSound();
				return true;
			}

			var map = self.World.Map;
			var pos = aircraft.CenterPosition;
			var dat = map.DistanceAboveTerrain(pos);

			if (!initialized)
			{
				currentHeightLeptons = Math.Max(1, RA2PlaneCrashMotion.ToHeightLeptons(dat.Length));
				initialized = true;
			}

			var nextHeightLeptons = motion.Step(currentHeightLeptons);
			var dropLeptons = Math.Max(1, currentHeightLeptons - nextHeightLeptons);
			var speed = initialHorizontalSpeed ?? aircraft.MovementSpeed;
			var move = speed > 0 ? aircraft.FlyStep(speed, aircraft.Facing) : WVec.Zero;
			var candidatePos = new WPos(pos.X + move.X, pos.Y + move.Y, pos.Z - RA2PlaneCrashMotion.ToHeightWDist(dropLeptons));
			var candidateDat = map.DistanceAboveTerrain(candidatePos);

			if (nextHeightLeptons <= 0 || candidateDat.Length <= 0)
			{
				var impactPos = new WPos(candidatePos.X, candidatePos.Y, candidatePos.Z - candidateDat.Length);
				aircraft.SetPosition(self, impactPos);
				ownerTrait.StopCrashingSound();

				var cell = map.CellContaining(impactPos);
				var isWater = map.Contains(cell) && map.GetTerrainInfo(cell).Type == "Water";
				if (isWater && info.ImpactWaterSounds.Length > 0)
					Game.Sound.Play(SoundType.World, info.ImpactWaterSounds, self.World, impactPos, null, info.ImpactWaterSoundVolume);
				else if (!isWater && info.ImpactLandSounds.Length > 0)
					Game.Sound.Play(SoundType.World, info.ImpactLandSounds, self.World, impactPos, null, info.ImpactLandSoundVolume);

				info.ExplosionWeapon?.Impact(Target.FromPos(impactPos), self);

				self.Kill(self);
				Cancel(self);
				return true;
			}

			currentHeightLeptons = nextHeightLeptons;
			aircraft.SetPosition(self, candidatePos);
			aircraft.Roll = motion.OpenRaRoll;
			aircraft.Pitch = motion.OpenRaPitch;

			if (!string.IsNullOrEmpty(info.SmokeImage) && info.SmokeChance > 0 && self.World.SharedRandom.Next(100) < info.SmokeChance)
			{
				self.World.AddFrameEndTask(w => w.Add(new SpriteEffect(
					candidatePos, w, info.SmokeImage, info.SmokeSequence, info.SmokePalette)));
			}

			return false;
		}
	}

	[Desc("RA2 1.006 AircraftClass::AI: airborne planes below ConditionYellow (50% HP) emit SGRYSMK1 at 10%/tick.")]
	public class RA2PlaneDamageSmokeInfo : TraitInfo, Requires<AircraftInfo>, Requires<IHealthInfo>
	{
		public readonly string SmokeImage = "smallsmoke";

		[SequenceReference(nameof(SmokeImage), allowNullImage: true)]
		public readonly string SmokeSequence = "idle";

		[PaletteReference]
		public readonly string SmokePalette = "effect";

		public readonly int SmokeChance = 10;

		public override object Create(ActorInitializer init) { return new RA2PlaneDamageSmoke(this); }
	}

	public class RA2PlaneDamageSmoke : INotifyCreated, ITick
	{
		readonly RA2PlaneDamageSmokeInfo info;
		Aircraft aircraft;
		IHealth health;

		public RA2PlaneDamageSmoke(RA2PlaneDamageSmokeInfo info)
		{
			this.info = info;
		}

		void INotifyCreated.Created(Actor self)
		{
			aircraft = self.Trait<Aircraft>();
			health = self.Trait<IHealth>();
		}

		void ITick.Tick(Actor self)
		{
			if (self.IsDead || !self.IsInWorld || string.IsNullOrEmpty(info.SmokeImage))
				return;

			// OpenRA DamageState.Heavy is < 50% HP (exact match for RA2 ConditionYellow = 0.5).
			if (health.DamageState < DamageState.Heavy)
				return;

			if (self.World.Map.DistanceAboveTerrain(aircraft.CenterPosition).Length <= aircraft.LandAltitude.Length)
				return;

			if (self.World.SharedRandom.Next(100) < info.SmokeChance)
			{
				var pos = aircraft.CenterPosition;
				self.World.AddFrameEndTask(w => w.Add(new SpriteEffect(
					pos, w, info.SmokeImage, info.SmokeSequence, info.SmokePalette)));
			}
		}
	}

	[Desc("Plays RA2 sound.ini CrashingSound (stopped on impact) and ImpactLandSound/ImpactWaterSound for non-plane aircraft husks (Nighthawk, Kirov).")]
	public class RA2HuskAudioInfo : TraitInfo, Requires<AircraftInfo>
	{
		public readonly string[] CrashingSounds = Array.Empty<string>();
		public readonly float CrashingSoundVolume = 0.55f;

		public readonly string[] ImpactLandSounds = { "vaircraa.wav", "vaircrab.wav", "vaircrac.wav" };
		public readonly float ImpactLandSoundVolume = 0.50f;

		public readonly string[] ImpactWaterSounds = { "gexpwala.wav", "gexpwalb.wav", "gexpwalc.wav" };
		public readonly float ImpactWaterSoundVolume = 0.55f;

		public override object Create(ActorInitializer init) { return new RA2HuskAudio(this); }
	}

	public class RA2HuskAudio : INotifyCreated, INotifyKilled, INotifyRemovedFromWorld, INotifyActorDisposing
	{
		readonly RA2HuskAudioInfo info;
		ISound crashingSound;
		bool wasAirborne;

		public RA2HuskAudio(RA2HuskAudioInfo info)
		{
			this.info = info;
		}

		void INotifyCreated.Created(Actor self)
		{
			var aircraft = self.Trait<Aircraft>();
			var heightAboveTerrain = self.World.Map.DistanceAboveTerrain(self.CenterPosition).Length;
			if (heightAboveTerrain <= aircraft.LandAltitude.Length)
			{
				// FootClass::Crash: killed while landed -> no crashing husk or impact sound.
				self.CancelActivity();
				self.World.AddFrameEndTask(w =>
				{
					if (!self.Disposed)
						self.Dispose();
				});
				return;
			}

			wasAirborne = true;
			if (info.CrashingSounds.Length > 0)
				crashingSound = Game.Sound.Play(SoundType.World, info.CrashingSounds, self.World, self.CenterPosition, null, info.CrashingSoundVolume);
		}

		void StopCrashingSound()
		{
			if (crashingSound != null)
			{
				Game.Sound.StopSound(crashingSound);
				crashingSound = null;
			}
		}

		void INotifyKilled.Killed(Actor self, AttackInfo e)
		{
			StopCrashingSound();
			if (!wasAirborne)
				return;

			var pos = self.CenterPosition;
			var map = self.World.Map;
			var cell = map.CellContaining(pos);
			var isWater = map.Contains(cell) && map.GetTerrainInfo(cell).Type == "Water";
			if (isWater && info.ImpactWaterSounds.Length > 0)
				Game.Sound.Play(SoundType.World, info.ImpactWaterSounds, self.World, pos, null, info.ImpactWaterSoundVolume);
			else if (!isWater && info.ImpactLandSounds.Length > 0)
				Game.Sound.Play(SoundType.World, info.ImpactLandSounds, self.World, pos, null, info.ImpactLandSoundVolume);
		}

		void INotifyRemovedFromWorld.RemovedFromWorld(Actor self)
		{
			StopCrashingSound();
		}

		void INotifyActorDisposing.Disposing(Actor self)
		{
			StopCrashingSound();
		}
	}

	[Desc("Plays RA2 AuxSound1/AuxSound2 takeoff and landing sounds at authentic sound.ini Volume/100.")]
	public class RA2AircraftPadSoundInfo : TraitInfo, Requires<AircraftInfo>
	{
		public readonly string[] TakeoffSounds = Array.Empty<string>();
		public readonly float TakeoffVolume = 0.30f;

		public readonly string[] LandingSounds = Array.Empty<string>();
		public readonly float LandingVolume = 0.30f;

		public override object Create(ActorInitializer init) { return new RA2AircraftPadSound(this); }
	}

	public class RA2AircraftPadSound : INotifyTakeOff, INotifyLanding
	{
		readonly RA2AircraftPadSoundInfo info;

		public RA2AircraftPadSound(RA2AircraftPadSoundInfo info)
		{
			this.info = info;
		}

		void INotifyTakeOff.TakeOff(Actor self)
		{
			if (info.TakeoffSounds.Length > 0)
				Game.Sound.Play(SoundType.World, info.TakeoffSounds, self.World, self.CenterPosition, null, info.TakeoffVolume);
		}

		void INotifyLanding.Landing(Actor self)
		{
			if (info.LandingSounds.Length > 0)
				Game.Sound.Play(SoundType.World, info.LandingSounds, self.World, self.CenterPosition, null, info.LandingVolume);
		}
	}

	[Desc("Plays RA2 sound.ini/soundmd.ini looping aircraft engine MoveSound while airborne at authentic volume with per-world concurrency limit.")]
	public class RA2AircraftMoveSoundInfo : TraitInfo, Requires<AircraftInfo>
	{
		[FieldLoader.Require]
		[Desc("Looping engine audio clip(s) from sound.ini/soundmd.ini (e.g. vintlo2a..c.wav).")]
		public readonly string[] LoopSounds = Array.Empty<string>();

		[Desc("Group key used for per-world concurrency Limit (defaults to first sound name).")]
		public readonly string SoundGroup = null;

		[Desc("Volume multiplier matching RA2 sound.ini Volume/100.")]
		public readonly float Volume = 0.20f;

		[Desc("Maximum concurrent loops of this SoundGroup playing in the world at once.")]
		public readonly int Limit = 2;

		[Desc("Keep engine loop active while hovering stationary in the air (true for helicopters/Kirov/Disc, false for fixed-wing planes).")]
		public readonly bool PlayWhileHovering = false;

		public override object Create(ActorInitializer init) { return new RA2AircraftMoveSound(this); }
	}

	public class RA2AircraftMoveSound : INotifyCreated, ITick, INotifyKilled, INotifyRemovedFromWorld, INotifyActorDisposing
	{
		static readonly ConditionalWeakTable<World, Dictionary<string, HashSet<RA2AircraftMoveSound>>> ActiveByWorld = new();

		readonly RA2AircraftMoveSoundInfo info;
		Aircraft aircraft;
		HashSet<RA2AircraftMoveSound> activeGroup;
		ISound loopSound;
		WPos lastPosition;
		bool initializedPosition;

		public RA2AircraftMoveSound(RA2AircraftMoveSoundInfo info)
		{
			this.info = info;
		}

		void INotifyCreated.Created(Actor self)
		{
			aircraft = self.Trait<Aircraft>();
			lastPosition = aircraft.CenterPosition;
			initializedPosition = true;

			var groupKey = !string.IsNullOrEmpty(info.SoundGroup)
				? info.SoundGroup
				: (info.LoopSounds.Length > 0 ? info.LoopSounds[0] : self.Info.Name);

			var map = ActiveByWorld.GetValue(self.World, _ => new Dictionary<string, HashSet<RA2AircraftMoveSound>>());
			if (!map.TryGetValue(groupKey, out activeGroup))
			{
				activeGroup = new HashSet<RA2AircraftMoveSound>();
				map[groupKey] = activeGroup;
			}
		}

		void PruneGroup()
		{
			if (activeGroup == null || activeGroup.Count == 0)
				return;

			List<RA2AircraftMoveSound> stale = null;
			foreach (var item in activeGroup)
			{
				if (item.loopSound == null || item.loopSound.Complete)
					(stale ??= new List<RA2AircraftMoveSound>()).Add(item);
			}

			if (stale != null)
				foreach (var item in stale)
					activeGroup.Remove(item);
		}

		void StopLoop()
		{
			if (loopSound != null)
			{
				Game.Sound.StopSound(loopSound);
				loopSound = null;
			}

			activeGroup?.Remove(this);
		}

		void ITick.Tick(Actor self)
		{
			if (self.IsDead || !self.IsInWorld || info.LoopSounds.Length == 0)
			{
				StopLoop();
				return;
			}

			var pos = aircraft.CenterPosition;
			var moved = initializedPosition && (pos - lastPosition).HorizontalLengthSquared > 0;
			lastPosition = pos;
			initializedPosition = true;

			var airborne = self.World.Map.DistanceAboveTerrain(pos).Length > aircraft.LandAltitude.Length;
			var visible = self.World.RenderPlayer == null || !self.World.FogObscures(pos);
			var shouldPlay = airborne && visible && (info.PlayWhileHovering || moved);

			if (!shouldPlay)
			{
				StopLoop();
				return;
			}

			if (loopSound != null && !loopSound.Complete)
			{
				Game.Sound.SetPosition(loopSound, pos);
				return;
			}

			// Start loop if under the per-world concurrency Limit.
			PruneGroup();
			if (activeGroup != null && activeGroup.Count >= info.Limit)
				return;

			var clip = info.LoopSounds[self.World.LocalRandom.Next(info.LoopSounds.Length)];
			loopSound = Game.Sound.Play(SoundType.World, clip, pos, info.Volume);
			if (loopSound != null)
			{
				Game.Sound.SetLooped(loopSound, true);
				activeGroup?.Add(this);
			}
		}

		void INotifyKilled.Killed(Actor self, AttackInfo e)
		{
			StopLoop();
		}

		void INotifyRemovedFromWorld.RemovedFromWorld(Actor self)
		{
			StopLoop();
		}

		void INotifyActorDisposing.Disposing(Actor self)
		{
			StopLoop();
		}
	}
}
