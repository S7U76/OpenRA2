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
using OpenRA.Mods.Common.Graphics;
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Projectiles
{
	[Desc("Floating Disc ring laser (rulesmd DiskLaser=yes). Classic YR behavior: 16-point ring of radius 240 leptons; two adjacent segments are added every other tick growing symmetrically from a random start angle, then a beam from the opposite point to the target. Each line is a native laser-draw line with LaserDuration.")]
	public class Ra2DiskLaserInfo : IProjectileInfo
	{
		public readonly Color Inner = Color.FromArgb(216, 0, 184);
		public readonly int LaserDuration = 15;
		public readonly int Thickness = 2;
		public readonly WDist RingRadius = new(960); // 240 RA2 leptons * 1024/256 (1 cell = 256 leptons = 1024 WDist)
		public readonly int ZOffset = 2047;

		public IProjectile Create(ProjectileArgs args) => new Ra2DiskLaser(this, args);
	}

	public sealed class Ra2DiskLaser : IProjectile, ISync
	{
		struct Segment
		{
			public WPos A, B;
			public int Born;
		}

		readonly Ra2DiskLaserInfo info;
		readonly ProjectileArgs args;
		[Sync]
		readonly WPos source;
		[Sync]
		readonly int startIndex;
		[Sync]
		WPos target;
		readonly List<Segment> segments = new();
		int ticks;
		int step;
		bool finalDrawn;

		public Ra2DiskLaser(Ra2DiskLaserInfo info, ProjectileArgs args)
		{
			this.info = info;
			this.args = args;
			// Ring is centered on the saucer body (args.Source is the muzzle, 128 below center).
			source = args.SourceActor.CenterPosition;
			target = args.PassiveTarget;
			startIndex = args.SourceActor.World.SharedRandom.Next(16);
		}

		WPos RingPoint(int index)
		{
			var a = 2 * Math.PI * index / 16;
			return source + new WVec((int)(info.RingRadius.Length * Math.Cos(a)), (int)(info.RingRadius.Length * Math.Sin(a)), 0);
		}

		void Add(int i0, int i1, int born)
		{
			segments.Add(new Segment { A = RingPoint(i0), B = RingPoint(i1), Born = born });
		}

		public void Tick(World world)
		{
			if (ticks == 0)
			{
				var victim = args.GuidedTarget.Type == TargetType.Actor && args.GuidedTarget.IsValidFor(args.SourceActor)
					? args.GuidedTarget.Actor
					: null;
				if (victim != null)
					target = victim.CenterPosition;
				var impact = new WarheadArgs(args) { ImpactPosition = target };
				args.Weapon.Impact(victim == null ? Target.FromPos(target) : Target.FromActor(victim), impact);
			}

			if (!finalDrawn && (ticks & 1) == 0)
			{
				if (step < 8)
				{
					Add((startIndex + step) & 15, (startIndex + step + 1) & 15, ticks);
					Add((startIndex - step - 1) & 15, (startIndex - step + 16) & 15, ticks);
					step++;
				}
				else
				{
					segments.Add(new Segment { A = RingPoint((startIndex + 8) & 15), B = target, Born = ticks });
					finalDrawn = true;
				}
			}

			ticks++;
			if (finalDrawn && ticks > info.LaserDuration + 16)
				world.AddFrameEndTask(w => w.Remove(this));
		}

		public IEnumerable<IRenderable> Render(WorldRenderer wr)
		{
			if (wr.World.FogObscures(source) && wr.World.FogObscures(target))
				yield break;

			foreach (var s in segments)
			{
				var b = s.B;
				var age = ticks - s.Born;
				if (age < 0 || age >= info.LaserDuration)
					continue;

				var from = Rocketeer.FromWorld(s.A);
				var to = Rocketeer.FromWorld(b);
				var octant = Ra2PrismMath.Octant(to.X - from.X, to.Y - from.Y);
				yield return new PrismLaserRenderable(s.A, b - s.A, info.Inner, info.Thickness, false, octant, age, info.LaserDuration, info.ZOffset, WDist.Zero);
			}
		}
	}
}
