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
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Primitives;
using OpenRA.Traits;
using Util = OpenRA.Mods.Common.Util;

namespace OpenRA.Mods.RA2.Projectiles
{
	[Desc("RA2 1.006 Dolphin WaveClass (WaveType = 0, Sonic) traveling refraction wave projectile.")]
	public class Ra2SonicWaveInfo : IProjectileInfo
	{
		[Desc("Width of the damage corridor swept by the wave.")]
		public readonly WDist Width = new(512);

		[Desc("How far beyond the target the wave extends.")]
		public readonly WDist BeyondTargetRange = new(256);

		[Desc("Number of ticks between damage impacts along the active wave corridor.")]
		public readonly int DamageInterval = 1;

		[Desc("Maximum number of warhead ticks applied to any single actor by one wave (0 = unlimited).")]
		public readonly int MaxHitsPerActor = 5;

		[Desc("Can this projectile be blocked by actors with IBlocksProjectiles.")]
		public readonly bool Blockable = true;

		[Desc("Wave head/tail step per tick in thousandths of total distance (RA2 1.006 = 0.05 -> 50).")]
		public readonly int StepPermille = 50;

		[Desc("Gap threshold in thousandths before tail begins retracting (RA2 1.006 = 0.10 -> 100).")]
		public readonly int RetractGapPermille = 100;

		[Desc("Equivalent to sequence ZOffset. Controls Z sorting.")]
		public readonly int ZOffset = 2047;

		[Desc("Depth offset lifting the refraction wave above water and hulls.")]
		public readonly WDist RenderDepthOffset = new(1024);

		public IProjectile Create(ProjectileArgs args) => new Ra2SonicWave(this, args);
	}

	public sealed class Ra2SonicWave : IProjectile, ISync
	{
		const int ClampPermille = 980;
		const int InitialWavePhase = 100;

		readonly Ra2SonicWaveInfo info;
		readonly ProjectileArgs args;
		readonly Dictionary<uint, int> actorHitCounts = new();

		[Sync]
		readonly WPos source;

		[Sync]
		WPos target;

		[Sync]
		int headPermille;

		[Sync]
		int tailPermille;

		[Sync]
		int wavePhase;

		[Sync]
		int ticks;

		[Sync]
		bool retracting;

		[Sync]
		bool done;

		public Ra2SonicWave(Ra2SonicWaveInfo info, ProjectileArgs args)
		{
			this.info = info;
			this.args = args;
			source = args.Source;
			target = args.PassiveTarget;

			if (info.BeyondTargetRange.Length > 0 && target != source)
			{
				var yaw = (target - source).Yaw;
				var dir = new WVec(0, -1024, 0).Rotate(WRot.FromYaw(yaw));
				target += dir * info.BeyondTargetRange.Length / 1024;
			}

			// Exact RA2 1.006 WaveClass::WaveClass:
			// initial phase = 0x64 (100), initial Update_Wave advances headT by +0.05 (50 permille).
			wavePhase = InitialWavePhase;
			headPermille = Math.Min(1000, Math.Max(1, info.StepPermille));
			tailPermille = 0;
		}

		static WPos LerpPermille(WPos a, WPos b, int permille)
		{
			return new WPos(
				a.X + (int)((long)(b.X - a.X) * permille / 1000),
				a.Y + (int)((long)(b.Y - a.Y) * permille / 1000),
				a.Z + (int)((long)(b.Z - a.Z) * permille / 1000));
		}

		public void Tick(World world)
		{
			if (done)
				return;

			var headPos = LerpPermille(source, target, headPermille);
			var tailPos = LerpPermille(source, target, tailPermille);

			if (info.Blockable && BlocksProjectiles.AnyBlockingActorsBetween(world, args.SourceActor.Owner, tailPos, headPos, info.Width, out var blockedPos))
			{
				target = blockedPos;
				headPos = blockedPos;
				headPermille = 1000;
				retracting = true;
			}

			if (info.DamageInterval <= 1 || ticks % info.DamageInterval == 0)
			{
				var actors = world.FindActorsOnLine(tailPos, headPos, info.Width);
				var verticalAngle = Util.GetVerticalAngle(source, target);
				var muzzleFacing = args.SourceActor.Disposed ? args.Facing : args.CurrentMuzzleFacing();

				foreach (var a in actors)
				{
					if (info.MaxHitsPerActor > 0)
					{
						actorHitCounts.TryGetValue(a.ActorID, out var count);
						if (count >= info.MaxHitsPerActor)
							continue;

						actorHitCounts[a.ActorID] = count + 1;
					}

					var warheadArgs = new WarheadArgs(args)
					{
						ImpactOrientation = new WRot(WAngle.Zero, verticalAngle, muzzleFacing),
						ImpactPosition = a.CenterPosition,
					};

					args.Weapon.Impact(Target.FromActor(a), warheadArgs);
				}
			}

			ticks++;

			// Exact RA2 1.006 WaveClass::Update_Wave & WaveClass::AI.
			if (!retracting && headPermille - tailPermille > info.RetractGapPermille)
				retracting = true;

			if (headPermille < 1000)
			{
				headPermille += info.StepPermille;
				if (headPermille > ClampPermille)
					headPermille = 1000;
			}

			if (retracting)
			{
				tailPermille += info.StepPermille;
				if (tailPermille >= headPermille)
				{
					done = true;
					world.AddFrameEndTask(w => w.Remove(this));
					return;
				}
			}

			if (--wavePhase < 0)
			{
				done = true;
				world.AddFrameEndTask(w => w.Remove(this));
			}
		}

		public IEnumerable<IRenderable> Render(WorldRenderer wr)
		{
			if (done || headPermille <= tailPermille)
				yield break;

			var headPos = LerpPermille(source, target, headPermille);
			var tailPos = LerpPermille(source, target, tailPermille);
			if (wr.World.FogObscures(tailPos) && wr.World.FogObscures(headPos))
				yield break;

			yield return new Ra2SonicWaveRenderable(
				source, target,
				headPermille / 1000f,
				tailPermille / 1000f,
				wavePhase,
				info.ZOffset,
				info.RenderDepthOffset);
		}
	}
}
