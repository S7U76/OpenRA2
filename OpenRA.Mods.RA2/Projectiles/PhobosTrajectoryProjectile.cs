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
using System.Linq;
using OpenRA.Effects;
using OpenRA.GameRules;
using OpenRA.Graphics;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Projectiles
{
	public enum PhobosTrajectoryType
	{
		Straight,
		Bombard,
		Meteor,
		Parabola
	}

	[Desc("Phobos Custom Trajectories projectile supporting Straight, Bombard, Meteor, and Parabola flight profiles.")]
	public class PhobosTrajectoryProjectileInfo : IProjectileInfo
	{
		[Desc("Phobos trajectory flight mode (Trajectory=Straight / Bombard / Meteor / Parabola).")]
		public readonly PhobosTrajectoryType Trajectory = PhobosTrajectoryType.Straight;

		[Desc("Projectile travel speed in WDist per tick.")]
		public readonly WDist Speed = new(384);

		[Desc("Peak altitude for Bombard / Meteor trajectories (Trajectory.Bombard.Height / Trajectory.Meteor.Height).")]
		public readonly WDist Height = new(4096);

		[Desc("Launch angle (0..255) for Parabola trajectory.")]
		public readonly WAngle LaunchAngle = new(96);

		[Desc("Horizontal spawn offset for Meteor entry.")]
		public readonly WDist MeteorRange = new(2048);

		[Desc("If true, Bombard accelerates downward like free fall (Trajectory.Bombard.FreeFallOnTarget).")]
		public readonly bool FreeFallOnTarget = false;

		[Desc("If true, Straight trajectory passes through actors and detonates near target (Trajectory.Straight.PassThrough).")]
		public readonly bool PassThrough = false;

		[Desc("Number of bounces for Parabola trajectory (0 = detonate on first impact).")]
		public readonly int BounceCount = 0;

		[Desc("Optional projectile sprite image.")]
		public readonly string Image = null;

		[SequenceReference(nameof(Image), allowNullImage: true)]
		public readonly string Sequence = "idle";

		[PaletteReference(nameof(IsPlayerPalette))]
		public readonly string Palette = "effect";

		public readonly bool IsPlayerPalette = false;

		[Desc("Render ground shadow beneath projectile.")]
		public readonly bool Shadow = true;

		[Desc("Optional trail animation image spawned behind projectile.")]
		public readonly string TrailImage = null;

		[SequenceReference(nameof(TrailImage), allowNullImage: true)]
		public readonly string TrailSequence = "idle";

		public readonly int TrailInterval = 2;

		[Desc("Optional contrail length in ticks (0 disables contrail).")]
		public readonly int ContrailLength = 0;

		public readonly Color ContrailColor = Color.FromArgb(180, 220, 255, 255);
		public readonly WDist ContrailWidth = new(48);

		[Desc("Fallback glow color if Image is omitted or missing.")]
		public readonly Color FallbackColor = Color.FromArgb(255, 220, 110);

		public IProjectile Create(ProjectileArgs args) => new PhobosTrajectoryProjectile(this, args);
	}

	public sealed class PhobosTrajectoryProjectile : IProjectile, ISync
	{
		readonly PhobosTrajectoryProjectileInfo info;
		readonly ProjectileArgs args;
		readonly Animation anim;
		readonly ContrailRenderable contrail;
		readonly WPos startPos;
		readonly WPos targetPos;
		readonly WPos apexPos;
		readonly int totalTicks;
		readonly int ascendTicks;
		readonly int descendTicks;

		[Sync]
		WPos pos;

		[Sync]
		WAngle facing;

		[Sync]
		int ticks;

		[Sync]
		int bouncesRemaining;

		WPos currentStart;
		WPos currentTarget;
		int currentSegmentTicks;
		int segmentDuration;

		public PhobosTrajectoryProjectile(PhobosTrajectoryProjectileInfo info, ProjectileArgs args)
		{
			this.info = info;
			this.args = args;
			targetPos = args.PassiveTarget;
			bouncesRemaining = Math.Max(0, info.BounceCount);

			var world = args.SourceActor.World;
			var speed = Math.Max(64, info.Speed.Length);

			if (info.Trajectory == PhobosTrajectoryType.Meteor)
			{
				var dir = targetPos - args.Source;
				var entryYaw = dir.HorizontalLengthSquared > 0 ? dir.Yaw : args.Facing;
				var offset = new WVec(0, info.MeteorRange.Length, 0).Rotate(WRot.FromYaw(entryYaw));
				startPos = targetPos - offset + new WVec(0, 0, Math.Max(1024, info.Height.Length));
				pos = startPos;
				var dist = (targetPos - startPos).Length;
				totalTicks = Math.Max(2, dist / speed);
				facing = (targetPos - startPos).Yaw;
			}
			else if (info.Trajectory == PhobosTrajectoryType.Bombard)
			{
				startPos = args.Source;
				pos = startPos;
				var apexZ = Math.Max(startPos.Z, targetPos.Z) + Math.Max(1024, info.Height.Length);
				apexPos = info.FreeFallOnTarget
					? new WPos(targetPos.X, targetPos.Y, apexZ)
					: new WPos((startPos.X + targetPos.X) / 2, (startPos.Y + targetPos.Y) / 2, apexZ);
				ascendTicks = Math.Max(2, (apexPos - startPos).Length / speed);
				descendTicks = Math.Max(2, (targetPos - apexPos).Length / Math.Max(64, info.FreeFallOnTarget ? speed * 3 / 2 : speed));
				totalTicks = ascendTicks + descendTicks;
				facing = (targetPos - startPos).HorizontalLengthSquared > 0 ? (targetPos - startPos).Yaw : args.Facing;
			}
			else
			{
				startPos = args.Source;
				pos = startPos;
				var dist = (targetPos - startPos).Length;
				totalTicks = Math.Max(1, dist / speed);
				facing = (targetPos - startPos).HorizontalLengthSquared > 0 ? (targetPos - startPos).Yaw : args.Facing;
			}

			currentStart = startPos;
			currentTarget = targetPos;
			segmentDuration = Math.Max(1, totalTicks);
			currentSegmentTicks = 0;

			if (!string.IsNullOrEmpty(info.Image)
				&& world.Map.Sequences.Images.Contains(info.Image)
				&& world.Map.Sequences.HasSequence(info.Image, info.Sequence))
			{
				anim = new Animation(world, info.Image, () => facing);
				anim.PlayRepeating(info.Sequence);
			}

			if (info.ContrailLength > 0)
			{
				var endColor = Color.FromArgb(0, info.ContrailColor);
				contrail = new ContrailRenderable(world, info.ContrailColor, endColor, info.ContrailWidth, WDist.Zero, info.ContrailLength, 0, 0);
				contrail.Update(pos);
			}
		}

		public void Tick(World world)
		{
			ticks++;
			currentSegmentTicks++;
			anim?.Tick();

			var lastPos = pos;
			switch (info.Trajectory)
			{
				case PhobosTrajectoryType.Straight:
				case PhobosTrajectoryType.Meteor:
				{
					pos = WPos.Lerp(startPos, targetPos, ticks, totalTicks);
					break;
				}

				case PhobosTrajectoryType.Bombard:
				{
					if (ticks <= ascendTicks)
					{
						pos = WPos.Lerp(startPos, apexPos, ticks, ascendTicks);
					}
					else
					{
						var dTick = ticks - ascendTicks;
						if (info.FreeFallOnTarget)
						{
							// Accelerating quadratic dive onto target
							var tSq = dTick * dTick;
							var dSq = Math.Max(1, descendTicks * descendTicks);
							pos = WPos.Lerp(apexPos, targetPos, Math.Min(tSq, dSq), dSq);
						}
						else
						{
							pos = WPos.Lerp(apexPos, targetPos, dTick, descendTicks);
						}
					}

					break;
				}

				case PhobosTrajectoryType.Parabola:
				default:
				{
					var horiz = (currentTarget - currentStart).HorizontalLength;
					var angleRad = Math.Clamp(info.LaunchAngle.Angle, 16, 240) * Math.PI / 512.0;
					var arcHeight = Math.Max(256, (int)(horiz * Math.Tan(angleRad) * 0.25));
					var linear = WPos.Lerp(currentStart, currentTarget, currentSegmentTicks, segmentDuration);
					var frac = Math.Clamp((double)currentSegmentTicks / segmentDuration, 0.0, 1.0);
					var zBoost = (int)Math.Round(4.0 * arcHeight * frac * (1.0 - frac));
					pos = new WPos(linear.X, linear.Y, linear.Z + zBoost);
					break;
				}
			}

			var delta = pos - lastPos;
			if (delta.HorizontalLengthSquared > 0)
				facing = delta.Yaw;

			contrail?.Update(pos);

			if (!string.IsNullOrEmpty(info.TrailImage) && info.TrailInterval > 0 && ticks % info.TrailInterval == 0
				&& world.Map.Sequences.Images.Contains(info.TrailImage)
				&& world.Map.Sequences.HasSequence(info.TrailImage, info.TrailSequence))
			{
				var trailPos = pos;
				world.AddFrameEndTask(w => w.Add(new SpriteEffect(trailPos, w, info.TrailImage, info.TrailSequence, info.Palette)));
			}

			var reachedEnd = info.Trajectory == PhobosTrajectoryType.Parabola
				? currentSegmentTicks >= segmentDuration
				: ticks >= totalTicks;

			if (!reachedEnd && info.Trajectory == PhobosTrajectoryType.Straight && !info.PassThrough)
			{
				// Check direct hit along straight line against enemy actors
				foreach (var a in world.FindActorsOnCircle(pos, new WDist(256)))
				{
					if (a == args.SourceActor || a.IsDead || !a.IsInWorld)
						continue;
					if (args.SourceActor.Owner.RelationshipWith(a.Owner) == PlayerRelationship.Enemy)
					{
						Explode(world);
						return;
					}
				}
			}

			if (reachedEnd)
			{
				if (info.Trajectory == PhobosTrajectoryType.Parabola && bouncesRemaining > 0)
				{
					bouncesRemaining--;
					var bounceStep = (currentTarget - currentStart) / 2;
					currentStart = pos;
					currentTarget = pos + new WVec(bounceStep.X, bounceStep.Y, 0);
					segmentDuration = Math.Max(2, segmentDuration / 2);
					currentSegmentTicks = 0;

					var warheadArgs = new WarheadArgs(args)
					{
						ImpactOrientation = new WRot(WAngle.Zero, WAngle.Zero, facing),
						ImpactPosition = pos
					};
					args.Weapon.Impact(Target.FromPos(pos), warheadArgs);
					return;
				}

				Explode(world);
			}
		}

		void Explode(World world)
		{
			world.AddFrameEndTask(w => w.Remove(this));
			var warheadArgs = new WarheadArgs(args)
			{
				ImpactOrientation = new WRot(WAngle.Zero, WAngle.Zero, facing),
				ImpactPosition = pos
			};
			args.Weapon.Impact(Target.FromPos(pos), warheadArgs);
		}

		public IEnumerable<IRenderable> Render(WorldRenderer wr)
		{
			if (contrail != null)
				yield return contrail;

			var world = args.SourceActor.World;
			if (world.FogObscures(pos))
				yield break;

			if (anim != null)
			{
				var palName = info.IsPlayerPalette ? info.Palette + args.SourceActor.Owner.InternalName : info.Palette;
				var pal = wr.Palette(palName);
				if (info.Shadow)
				{
					var dat = world.Map.DistanceAboveTerrain(pos);
					var shadowPos = pos - new WVec(0, 0, dat.Length);
					foreach (var r in anim.Render(shadowPos, WVec.Zero, -5, wr.Palette("shadow")))
						yield return r;
				}

				foreach (var r in anim.Render(pos, WVec.Zero, 512, pal))
					yield return r;
				yield break;
			}

			yield return new FallbackProjectileRenderable(pos, facing, info.FallbackColor);
		}

		sealed class FallbackProjectileRenderable : IRenderable, IFinalizedRenderable
		{
			readonly WPos pos;
			readonly WAngle facing;
			readonly Color color;

			public FallbackProjectileRenderable(WPos pos, WAngle facing, Color color)
			{
				this.pos = pos;
				this.facing = facing;
				this.color = color;
			}

			public WPos Pos => pos;
			public int ZOffset => 512;
			public bool IsDecoration => true;
			public IRenderable WithZOffset(int offset) => this;
			public IRenderable OffsetBy(in WVec offset) => this;
			public IRenderable AsDecoration() => this;
			public IFinalizedRenderable PrepareRender(WorldRenderer wr) => this;
			public Rectangle ScreenBounds(WorldRenderer wr) => Rectangle.Empty;
			public void RenderDebugGeometry(WorldRenderer wr) { }

			public void Render(WorldRenderer wr)
			{
				var head = wr.Viewport.WorldToViewPx(wr.ScreenPxPosition(pos));
				var tailPos = pos - new WVec(0, -320, 0).Rotate(WRot.FromYaw(facing));
				var tail = wr.Viewport.WorldToViewPx(wr.ScreenPxPosition(tailPos));
				var cr = Game.Renderer.RgbaColorRenderer;
				cr.DrawLine(tail, head, 2.5f, color);
				cr.FillRect(head - new float2(2, 2), head + new float2(2, 2), Color.White);
			}
		}
	}
}
