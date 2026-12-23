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
using OpenRA.GameRules;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Projectiles
{
	[Desc("The Apocalypse Tank's original AAHeatSeeker projectile.")]
	public sealed class ApocalypseMissileInfo : IProjectileInfo
	{
		public IProjectile Create(ProjectileArgs args) => new ApocalypseMissile(args);
	}

	sealed class ApocalypseMissile : IProjectile, ISync
	{
		// LineTrailClass::Update starts each sample at 255 and decays it immediately.
		const int TrailDecrement = 16;
		readonly ProjectileArgs args;
		readonly World world;
		readonly ApocalypseMissileMotion motion;
		readonly Animation sprite;
		readonly bool aircraft;
		readonly List<(WPos Position, int Strength)> trail = new(16);

		[Sync] WPos position;
		[Sync] int age;
		[Sync] bool detonated;

		public ApocalypseMissile(ProjectileArgs args)
		{
			this.args = args;
			world = args.SourceActor.World;
			var launch = Rocketeer.FromWorld(args.Source);
			var target = Rocketeer.FromWorld(args.PassiveTarget);
			var spawn = new JumpjetPosition(launch.X, launch.Y, System.Math.Max(launch.Z, FloorHeight(launch) + 1));
			position = Rocketeer.ToWorld(spawn);
			aircraft = args.GuidedTarget.Type == TargetType.Actor && args.GuidedTarget.Actor.Info.HasTraitInfo<AircraftInfo>();
			var (x, y, z) = ApocalypseMissileMotion.LaunchVector(launch, target, Ra2MathTables.ToRa2Facing16(args.Facing));
			motion = new ApocalypseMissileMotion(spawn, x, y, z, fuseTarget: target, arm: aircraft ? 0 : 2);
			sprite = new Animation(world, "dragon", () => new WAngle(SpriteFrame * 32));
			sprite.Play("idle");
		}

		WAngle Facing => Ra2MathTables.FromRa2Facing16(motion.Facing);
		// BulletClass::ShapeNumber and its 32-entry frame table.
		int SpriteFrame => (28 - ((motion.Facing + 1024) >> 11)) & 31;

		int FloorHeight(JumpjetPosition p)
		{
			var worldPosition = Rocketeer.ToWorld(p);
			return (worldPosition.Z - world.Map.DistanceAboveTerrain(worldPosition).Length) * 104 / 724;
		}

		public void Tick(World world)
		{
			if (!detonated && (trail.Count == 0 || trail[0].Position != position))
				trail.Insert(0, (position, 255));

			for (var i = trail.Count - 1; i >= 0; i--)
			{
				var (point, strength) = trail[i];
				strength -= TrailDecrement;
				if (strength <= 0)
					trail.RemoveAt(i);
				else
					trail[i] = (point, strength);
			}

			if (detonated)
			{
				if (trail.Count == 0)
					world.AddFrameEndTask(w => w.Remove(this));
				return;
			}

			JumpjetPosition? target = args.GuidedTarget.IsValidFor(args.SourceActor)
				? Rocketeer.FromWorld(args.GuidedTarget.CenterPosition) : null;
			motion.Tick(world.WorldTick, (int)(args.SourceActor.ActorID % 15), target, aircraft, FloorHeight);
			age++;
			position = Rocketeer.ToWorld(motion.Position);
			detonated = motion.Detonated;
			if (detonated)
			{
				var impact = new WarheadArgs(args)
				{
					ImpactPosition = position,
					ImpactOrientation = WRot.FromYaw(Facing)
				};
				args.Weapon.Impact(Target.FromPos(position), impact);
			}
		}

		public IEnumerable<IRenderable> Render(WorldRenderer wr)
		{
			for (var i = 0; i < trail.Count - 1; i++)
			{
				var (start, strength) = trail[i];
				var end = trail[i + 1].Position;
				if (!world.FogObscures(start) || !world.FogObscures(end))
					yield return new MissileTrailRenderable(start, end, strength);
			}

			if (!detonated && !world.FogObscures(position))
				foreach (var renderable in sprite.Render(position, wr.Palette("ra")))
					yield return renderable;
		}
	}
}
