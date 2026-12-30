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
using OpenRA.Effects;
using OpenRA.GameRules;
using OpenRA.Graphics;
using OpenRA.Mods.Common;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Projectiles
{
	[Desc("Original RA2 1.006 RocketLocomotionClass projectile for Dreadnought DMISL.")]
	public sealed class DreadnoughtMissileInfo : IProjectileInfo
	{
		[Desc("Voxel base name rendered via Ra2VoxelRendererWorld.")]
		public readonly string Image = "dmisl";

		[Desc("Original rules.ini DMislPauseFrames (20).")]
		public readonly int PauseFrames = 20;

		[Desc("Original rules.ini DMislTiltFrames (60).")]
		public readonly int TiltFrames = 60;

		[Desc("Original rules.ini DMislPitchInitial (0.0).")]
		public readonly float PitchInitial = 0f;

		[Desc("Original rules.ini DMislPitchFinal (0.5).")]
		public readonly float PitchFinal = 0.5f;

		[Desc("Original rules.ini DMislTurnRate (0.08).")]
		public readonly float TurnRate = 0.08f;

		[Desc("Original rules.ini DMislAcceleration (0.8).")]
		public readonly float Acceleration = 0.8f;

		[Desc("Max speed in original leptons/frame (DMISL Speed=20 -> 51).")]
		public readonly int MaxSpeed = 51;

		[Desc("Original rules.ini DMislAltitude (768, overridden to 1550 in some missions).")]
		public readonly int Altitude = 768;

		[Desc("Original rules.ini DMislBodyLength (128).")]
		public readonly int BodyLength = 128;

		[Desc("Original rules.ini DMislLazyCurve (false).")]
		public readonly bool LazyCurve = false;

		[Desc("Original DMISL ROT (4).")]
		public readonly int TurnSpeed = 4;

		[Desc("Launch sounds from sound.ini DreadnoughtAttack.")]
		public readonly string[] LaunchSounds = { "vdreatta.wav", "vdreattb.wav" };

		[ActorReference]
		[Desc("Optional airborne interceptable missile actor (RA2 1.006 DMISL: HP=50, Armor=Rocket) spawned on liftoff so AA can shoot it down.")]
		public readonly string InterceptableActor = "dmisl";

		public IProjectile Create(ProjectileArgs args) { return new DreadnoughtMissile(this, args); }
	}

	public sealed class DreadnoughtMissile : IProjectile, ISync
	{
		readonly DreadnoughtMissileInfo info;
		readonly ProjectileArgs args;
		readonly Ra2VoxelRendererWorld voxelWorld;
		readonly JumpjetPosition destination;
		readonly JumpjetFacing facing;
		JumpjetPosition position;
		float pitch;
		double speed;
		int state;
		int frame;
		int curveDistance;
		bool exploded;
		bool removed;
		Actor interceptActor;
		Ra2InterceptableMissile interceptTrait;
		bool interceptSpawnQueued;

		[Sync]
		int motionHash;

		public DreadnoughtMissile(DreadnoughtMissileInfo info, ProjectileArgs args)
		{
			this.info = info;
			this.args = args;
			voxelWorld = args.SourceActor.World.WorldActor.TraitOrDefault<Ra2VoxelRendererWorld>();

			var ra2Facing = Ra2MathTables.ToRa2Facing16(args.Facing);
			var origin = Rocketeer.FromWorld(args.Source);
			position = origin;
			destination = Rocketeer.FromWorld(args.PassiveTarget);
			facing = new JumpjetFacing(ra2Facing, info.TurnSpeed);
			pitch = Ra2MathTables.TruncateToSingle(info.PitchInitial * (Math.PI / 2));
			state = info.PauseFrames > 0 ? 1 : 2;
			motionHash = ComputeHash();
		}

		int Distance()
		{
			var x = position.X - destination.X;
			var y = position.Y - destination.Y;
			return (int)JumpjetMath.Sqrt(x * x + y * y);
		}

		double TargetPitch()
		{
			var x = destination.X - position.X;
			var y = destination.Y - position.Y;
			var horizontal = JumpjetMath.Sqrt(x * x + y * y);
			return horizontal > 0 ? JumpjetMath.Atan((destination.Z - position.Z) / horizontal) : -Math.PI / 2;
		}

		int CurrentFacing => facing.Current(frame == 0 ? 0 : frame - 1);

		JumpjetPosition NosePosition
		{
			get
			{
				var horizontal = (int)(JumpjetMath.Cos(pitch) * info.BodyLength);
				var angle = ((short)CurrentFacing - 16383) * -9.587672516830327E-05;
				return new JumpjetPosition(
					JumpjetMath.Position(position.X, JumpjetMath.Cos(angle) * horizontal),
					JumpjetMath.Position(position.Y, -JumpjetMath.Sin(angle) * horizontal),
					JumpjetMath.Position(position.Z, JumpjetMath.Sin(pitch) * info.BodyLength));
			}
		}

		int ComputeHash()
		{
			return position.X ^ position.Y ^ position.Z ^ BitConverter.SingleToInt32Bits(pitch) ^ facing.Hash ^ frame ^ curveDistance ^ state;
		}

		public void Tick(World world)
		{
			if (removed)
				return;

			// If AA shot down our airborne DMISL actor, abort mid-air without detonating the Dreadnought warhead.
			if (interceptActor != null && (interceptActor.IsDead || !interceptActor.IsInWorld))
			{
				interceptActor = null;
				interceptTrait = null;
				Remove(world);
				return;
			}

			if (state < 3 && (args.SourceActor.IsDead || !args.SourceActor.IsInWorld))
			{
				Remove(world);
				return;
			}

			var prevState = state;
			var prevPos = Rocketeer.ToWorld(position);

			if (!exploded)
			{
				switch (state)
				{
					case 1:
						speed = 0;
						if (frame >= info.PauseFrames)
							state = 2;
						break;
					case 2:
						speed = 0;
						var tiltElapsed = Math.Min(frame - info.PauseFrames, info.TiltFrames);
						var tiltFrac = info.TiltFrames > 0 ? (double)tiltElapsed / info.TiltFrames : 1.0;
						var p0 = info.PitchInitial * (Math.PI / 2);
						var p1 = info.PitchFinal * (Math.PI / 2);
						pitch = Ra2MathTables.TruncateToSingle(p0 + (p1 - p0) * tiltFrac);
						if (tiltElapsed >= info.TiltFrames)
							state = 3;
						break;
					case 3:
						speed = Math.Min(info.MaxSpeed, speed + info.Acceleration);
						if (position.Z >= info.Altitude)
						{
							state = info.LazyCurve ? 4 : 5;
							curveDistance = Distance();
						}

						break;
					case 4:
					case 5:
						speed = Math.Min(info.MaxSpeed, speed + info.Acceleration);
						if (JumpjetMath.Position(position.Z, JumpjetMath.Sin(pitch) * info.BodyLength) <= destination.Z)
						{
							exploded = true;
							frame++;
							break;
						}

						if (state == 4 && curveDistance != 0)
						{
							var ratio = (double)Distance() / curveDistance;
							pitch = Ra2MathTables.TruncateToSingle(info.PitchFinal * (Math.PI / 2) * ratio + TargetPitch() * (1 - ratio));
						}
						else
						{
							var diff = TargetPitch() - pitch;
							pitch = Ra2MathTables.TruncateToSingle(pitch + Math.Clamp(diff, -info.TurnRate, info.TurnRate));
						}

						facing.Set(JumpjetLocomotion.Direction(position, destination), frame);
						break;
				}

				if (!exploded && speed > 0)
				{
					var spd = (int)speed;
					var horizontal = (int)(JumpjetMath.Cos(pitch) * spd);
					var angle = ((short)facing.Current(frame) - 16383) * -9.587672516830327E-05;
					position = new JumpjetPosition(
						JumpjetMath.Position(position.X, JumpjetMath.Cos(angle) * horizontal),
						JumpjetMath.Position(position.Y, -JumpjetMath.Sin(angle) * horizontal),
						JumpjetMath.Position(position.Z, JumpjetMath.Sin(pitch) * spd));
				}

				if (!exploded)
					frame++;
			}

			motionHash = ComputeHash();
			var worldPos = Rocketeer.ToWorld(position);

			if (prevState == 2 && state == 3)
			{
				world.AddFrameEndTask(w => w.Add(new DmislPuff(w, worldPos, "takeoff", "effect50alpha", 4)));
				if (info.LaunchSounds.Length > 0)
				{
					var snd = info.LaunchSounds[world.SharedRandom.Next(info.LaunchSounds.Length)];
					Game.Sound.Play(SoundType.World, snd, worldPos);
				}

				if (!interceptSpawnQueued && !string.IsNullOrEmpty(info.InterceptableActor) && world.Map.Rules.Actors.ContainsKey(info.InterceptableActor))
				{
					interceptSpawnQueued = true;
					var spawnYaw = Ra2MathTables.FromRa2Facing16(CurrentFacing);
					var spawnPos = worldPos;
					var owner = args.SourceActor.Owner;
					world.AddFrameEndTask(w =>
					{
						if (removed || exploded)
							return;

						var a = w.CreateActor(true, info.InterceptableActor, new TypeDictionary
						{
							new OwnerInit(owner),
							new CenterPositionInit(spawnPos),
							new FacingInit(spawnYaw)
						});
						interceptActor = a;
						interceptTrait = a.TraitOrDefault<Ra2InterceptableMissile>();
					});
				}
			}

			if (interceptActor != null && !interceptActor.IsDead && interceptActor.IsInWorld && interceptTrait != null)
			{
				var yaw = Ra2MathTables.FromRa2Facing16(CurrentFacing);
				var pitchAngle = new WAngle((int)(pitch * 512 / Math.PI));
				interceptTrait.UpdateFlightState(worldPos, yaw, pitchAngle);
			}

			var launchFrame = info.PauseFrames + info.TiltFrames;
			if (state >= 3 && (frame - launchFrame) % 3 == 0 && !exploded)
				world.AddFrameEndTask(w => w.Add(new DmislPuff(w, prevPos, "trail", "effect", 2)));

			if (!exploded)
				return;

			Remove(world);
			var impactPos = Rocketeer.ToWorld(NosePosition);
			args.Weapon.Impact(Target.FromPos(impactPos), new WarheadArgs(args)
			{
				ImpactPosition = impactPos,
				ImpactOrientation = new WRot(
					WAngle.Zero,
					new WAngle((int)(pitch * 512 / Math.PI)),
					Ra2MathTables.FromRa2Facing16(CurrentFacing))
			});
		}

		void Remove(World world)
		{
			removed = true;
			var actorToDispose = interceptActor;
			interceptActor = null;
			interceptTrait = null;
			world.AddFrameEndTask(w =>
			{
				w.Remove(this);
				if (actorToDispose != null && !actorToDispose.IsDead)
				{
					if (actorToDispose.IsInWorld)
						w.Remove(actorToDispose);
					actorToDispose.Dispose();
				}
			});
		}

		public IEnumerable<IRenderable> Render(WorldRenderer wr)
		{
			if (removed || voxelWorld == null)
				yield break;

			var worldPos = Rocketeer.ToWorld(position);
			if (wr.World.FogObscures(worldPos))
				yield break;

			var yaw = new WAngle((896 - CurrentFacing / 64) & 1023);
			var pitchAngle = new WAngle((int)(pitch * 512 / Math.PI));
			var sprite = voxelWorld.GetSprite(info.Image, 0, yaw, 64, 0, false, pitchAngle, WAngle.Zero);
			if (sprite == null || sprite.Bounds.IsEmpty)
				yield break;

			// Clear Dreadnought hull GPU DepthOffset (~33-45px in WithRa2VoxelUnit) so launching missiles never draw under the ship.
			var liftedSprite = new Sprite(sprite.Sheet, sprite.Bounds, sprite.ZRamp,
				sprite.Offset + new float3(0f, 0f, 64f), sprite.Channel, sprite.BlendMode, sprite.Scale);
			var palette = wr.Palette("player" + args.SourceActor.Owner.InternalName);
			yield return new SpriteRenderable(liftedSprite, worldPos, WVec.Zero, 1024, palette, 1f, 1f, float3.Ones, TintModifiers.None, false);
		}

		sealed class DmislPuff : IEffect
		{
			readonly Animation animation;
			readonly WPos pos;
			readonly string palette;
			readonly int interval;
			int ticks;

			public DmislPuff(World world, WPos pos, string sequence, string palette, int interval)
			{
				this.pos = pos;
				this.palette = palette;
				this.interval = interval;
				animation = new Animation(world, "v3rocket");
				animation.PlayFetchIndex(sequence, () => ticks / interval);
			}

			public void Tick(World world)
			{
				if (++ticks >= animation.CurrentSequence.Length * interval)
					world.AddFrameEndTask(w => w.Remove(this));
				else
					animation.Tick();
			}

			public IEnumerable<IRenderable> Render(WorldRenderer wr)
			{
				if (wr.World.FogObscures(pos))
					yield break;

				var sprite = animation.Image;
				if (sprite == null || sprite.Bounds.IsEmpty)
					yield break;

				var lifted = new Sprite(sprite.Sheet, sprite.Bounds, sprite.ZRamp,
					sprite.Offset + new float3(0f, 0f, 64f), sprite.Channel, sprite.BlendMode);
				yield return new SpriteRenderable(lifted, pos, WVec.Zero, 1024, wr.Palette(palette), 1f, 1f, float3.Ones, TintModifiers.None, false);
			}
		}
	}
}
