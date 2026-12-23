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
using OpenRA.Mods.RA2.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Projectiles
{
	[Desc("Original RA2 V3 rocket tilt, acceleration, lazy curve and native baked voxel poses.")]
	public sealed class V3RocketInfo : IProjectileInfo
	{
		public IProjectile Create(ProjectileArgs args) { return new V3Rocket(args); }
	}

	public sealed class V3Rocket : IProjectile, ISync
	{
		readonly ProjectileArgs args;
		readonly V3RocketMotion motion;
		readonly Animation animation;
		int age, pose;
		bool removed;
		[Sync] int motionHash;

		public V3Rocket(ProjectileArgs args)
		{
			this.args = args;
			var facing = Ra2MathTables.ToRa2Facing16(args.Facing);
			var origin = Rocketeer.FromWorld(args.SourceActor.CenterPosition);
			var angle = ((short)facing - 16383) * -9.587672516830327E-05;
			// Stock art.ini PrimaryFireFLH=-160,0,75, in the original coordinate system.
			var source = new JumpjetPosition(JumpjetMath.Position(origin.X, -160 * JumpjetMath.Cos(angle)),
				JumpjetMath.Position(origin.Y, 160 * JumpjetMath.Sin(angle)), origin.Z + 75);
			motion = new V3RocketMotion(source, Rocketeer.FromWorld(args.PassiveTarget), facing);
			animation = new Animation(args.SourceActor.World, "v3rocket", () =>
			{
				var yaw = ((motion.CurrentFacing >> 10) + 1) >> 1;
				return new WAngle((896 - yaw * 32) & 1023);
			});
			animation.PlayFetchIndex("idle", () => pose);
			motionHash = motion.Hash;
		}

		public void Tick(World world)
		{
			if (removed) return;
			if (motion.State < 3 && (args.SourceActor.IsDead || !args.SourceActor.IsInWorld))
			{
				Remove(world);
				return;
			}
			var state = motion.State;
			var previousPosition = Rocketeer.ToWorld(motion.Position);
			motion.Tick();
			motionHash = motion.Hash;
			var position = Rocketeer.ToWorld(motion.Position);
			if (state == 2 && motion.State == 3)
			{
				world.AddFrameEndTask(w => w.Add(new V3Puff(w, position, "takeoff", "effect50alpha", 4)));
				Game.Sound.Play(SoundType.World, world.SharedRandom.Next(2) == 0 ? "vv3latta.wav" : "vv3lattb.wav", position);
			}
			// emit V3TRAIL at the rocket origin every three original frames.
			if (motion.State >= 3 && (age - 60) % 3 == 0 && !motion.Exploded)
				world.AddFrameEndTask(w => w.Add(new V3Puff(w, previousPosition, "trail", "effect", 2)));
			pose = age <= 60 ? age : 61 + Math.Clamp((int)Math.Round(motion.Pitch * 512 / Math.PI) + 256, 0, 512);
			animation.Tick();
			age++;
			if (!motion.Exploded) return;
			Remove(world);
			position = Rocketeer.ToWorld(motion.NosePosition);
			args.Weapon.Impact(Target.FromPos(position), new WarheadArgs(args)
			{
				ImpactPosition = position,
				ImpactOrientation = new WRot(WAngle.Zero, new WAngle((int)(motion.Pitch * 512 / Math.PI)),
					Ra2MathTables.FromRa2Facing16(motion.CurrentFacing))
			});
		}

		void Remove(World world)
		{
			removed = true;
			world.AddFrameEndTask(w => w.Remove(this));
		}

		public IEnumerable<IRenderable> Render(WorldRenderer wr)
		{
			var position = Rocketeer.ToWorld(motion.Position);
			if (removed || wr.World.FogObscures(position)) yield break;
			foreach (var renderable in animation.Render(position, wr.Palette("player" + args.SourceActor.Owner.InternalName)))
				yield return renderable;
		}

		// Art rates 450/225 advance a frame every 2/4 simulation frames, at every game speed.
		sealed class V3Puff : IEffect
		{
			readonly Animation animation;
			readonly WPos position;
			readonly string palette;
			readonly int interval;
			int ticks;
			public V3Puff(World world, WPos position, string sequence, string palette, int interval)
			{
				this.position = position;
				this.palette = palette;
				this.interval = interval;
				animation = new Animation(world, "v3rocket");
				animation.PlayFetchIndex(sequence, () => ticks / interval);
			}
			public void Tick(World world)
			{
				if (++ticks >= animation.CurrentSequence.Length * interval)
					world.AddFrameEndTask(w => w.Remove(this));
				else animation.Tick();
			}
			public IEnumerable<IRenderable> Render(WorldRenderer wr)
			{
				return wr.World.FogObscures(position) ? SpriteRenderable.None : animation.Render(position, wr.Palette(palette));
			}
		}
	}
}
