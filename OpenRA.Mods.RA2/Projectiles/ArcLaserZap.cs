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
using OpenRA.GameRules;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Projectiles
{
	[Desc("Not a sprite, but an engine effect.")]
	public class ArcLaserZapInfo : IProjectileInfo
	{
		[Desc("The width of the zap (legacy fallback).")]
		public readonly WDist Width = new(86);

		[Desc("Prism-style additive glow thickness in pixels.")]
		public readonly int Thickness = 2;

		[Desc("Boost core brightness like a supported Prism beam.")]
		public readonly bool Supported = true;

		[Desc("When positive, draws a dual animated Magnetron sinusoidal wave with this WDist amplitude instead of a quadratic arc.")]
		public readonly int WaveAmplitude = 0;

		[Desc("Equivalent to sequence ZOffset. Controls Z sorting.")]
		public readonly int ZOffset = 0;

		public readonly int Duration = 10;

		[Desc("The angle of the arc of the beam.")]
		public readonly WAngle Angle = WAngle.FromDegrees(30);

		[Desc("Controls how fine-grained the resulting arc should be.")]
		public readonly int QuantizedSegments = 32;

		public readonly bool UsePlayerColor = false;

		[Desc("Color of the beam.")]
		public readonly Color Color = Color.Red;

		[Desc("Beam follows the target.")]
		public readonly bool TrackTarget = true;

		[Desc("Maximum offset at the maximum range.")]
		public readonly WDist Inaccuracy = WDist.Zero;

		[Desc("Beam can be blocked.")]
		public readonly bool Blockable = false;

		[Desc("Impact animation.")]
		public readonly string HitAnim = null;

		[Desc("Sequence of impact animation to use.")]
		[SequenceReference("HitAnim", allowNullImage: true)]
		public readonly string HitAnimSequence = "idle";

		[PaletteReference]
		public readonly string HitAnimPalette = "effect";

		public IProjectile Create(ProjectileArgs args)
		{
			var c = UsePlayerColor ? args.SourceActor.Owner.Color : Color;
			return new ArcLaserZap(this, args, c);
		}
	}

	public class ArcLaserZap : IProjectile, ISync
	{
		readonly ProjectileArgs args;
		readonly ArcLaserZapInfo info;
		readonly Animation hitanim;
		readonly Color color;

		[Sync]
		readonly WPos source;

		int ticks = 0;
		bool doneDamage;
		bool animationComplete;

		[Sync]
		WPos target;

		public ArcLaserZap(ArcLaserZapInfo info, ProjectileArgs args, Color color)
		{
			this.args = args;
			this.info = info;
			this.color = color;
			target = args.PassiveTarget;
			source = args.Source;

			if (info.Inaccuracy.Length > 0)
			{
				var inaccuracy = Common.Util.ApplyPercentageModifiers(info.Inaccuracy.Length, args.InaccuracyModifiers);
				var maxOffset = inaccuracy * (target - source).Length / args.Weapon.Range.Length;
				target += WVec.FromPDF(args.SourceActor.World.SharedRandom, 2) * maxOffset / 1024;
			}

			if (!string.IsNullOrEmpty(info.HitAnim))
				hitanim = new Animation(args.SourceActor.World, info.HitAnim);
		}

		public void Tick(World world)
		{
			// Beam tracks target
			if (info.TrackTarget && args.GuidedTarget.IsValidFor(args.SourceActor))
				target = args.Weapon.TargetActorCenter ? args.GuidedTarget.CenterPosition : args.GuidedTarget.Positions.PositionClosestTo(source);

			// Check for blocking actors
			if (info.Blockable && BlocksProjectiles.AnyBlockingActorsBetween(world, args.SourceActor.Owner, source, target,
				info.Width, out var blockedPos))
				target = blockedPos;

			if (!doneDamage)
			{
				if (hitanim != null)
					hitanim.PlayThen(info.HitAnimSequence, () => animationComplete = true);
				else
					animationComplete = true;

				args.Weapon.Impact(Target.FromPos(target), new WarheadArgs(args));
				doneDamage = true;
			}

			hitanim?.Tick();

			if (++ticks >= info.Duration && animationComplete)
				world.AddFrameEndTask(w => w.Remove(this));
		}

		public IEnumerable<IRenderable> Render(WorldRenderer wr)
		{
			if (wr.World.FogObscures(target) &&
				wr.World.FogObscures(args.Source))
				yield break;

			if (ticks < info.Duration)
			{
				if (info.WaveAmplitude > 0)
				{
					var outerColor = Color.FromArgb(255, Math.Max(0, color.R - 40), Math.Max(0, color.G - 60), color.B);
					yield return Ra2GlowingBeamRenderable.CreateMagnetronWave(
						source, target, wr.World.WorldTick, info.WaveAmplitude, info.QuantizedSegments, 0.0,
						outerColor, info.Thickness, false, ticks, info.Duration, info.ZOffset, WDist.Zero);
					yield return Ra2GlowingBeamRenderable.CreateMagnetronWave(
						source, target, wr.World.WorldTick, (int)(info.WaveAmplitude * 0.65), info.QuantizedSegments, Math.PI,
						color, Math.Max(1, info.Thickness - 1), info.Supported, ticks, info.Duration, info.ZOffset + 1, WDist.Zero);
				}
				else
				{
					var intensity = (float)(info.Duration - ticks) / info.Duration;
					var outerHalf = Math.Max(1.4f, info.Thickness * 1.15f);
					var coreHalf = Math.Max(0.65f, info.Thickness * 0.45f);
					yield return new Ra2SmoothArcRenderable(
						source, target, info.Angle, info.QuantizedSegments,
						color, outerHalf, coreHalf, intensity, info.ZOffset, WDist.Zero);
				}
			}

			if (hitanim != null)
				foreach (var r in hitanim.Render(target, wr.Palette(info.HitAnimPalette)))
					yield return r;
		}
	}
}
