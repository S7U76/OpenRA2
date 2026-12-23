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
using OpenRA.GameRules;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Mods.RA2.Warheads;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Projectiles
{
	public sealed class RocketeerInvisibleInfo : IProjectileInfo, IRulesetLoaded<WeaponInfo>
	{
		internal int NativeDamage;
		void IRulesetLoaded<WeaponInfo>.RulesetLoaded(Ruleset rules, WeaponInfo weapon)
		{
			var name = ReferenceEquals(weapon, rules.Weapons["20mm"]) ? "20mm" : ReferenceEquals(weapon, rules.Weapons["20mme"]) ? "20mmE" : null;
			if (name == null) throw new YamlException("RocketeerInvisible is restricted to20mm/20mmE.");
			NativeDamage = RocketeerTargetRules.GetInt(RocketeerTargetRules.For(Game.ModData).Section(name), "Damage");
		}
		public IProjectile Create(ProjectileArgs args) { return new RocketeerInvisible(this, args); }
	}
	internal sealed class RocketeerShotArgs : WarheadArgs
	{
		internal readonly int OriginalDamage, SourceHandicap;
		internal readonly JumpjetPosition NativeImpact;
		internal RocketeerShotArgs(ProjectileArgs args, int damage, int handicap, JumpjetPosition impact) : base(args)
		{
			OriginalDamage = damage;SourceHandicap = handicap;NativeImpact = impact;
			ImpactPosition = Rocketeer.ToWorld(impact);
		}
	}
	internal sealed class RocketeerInvisible : IProjectile, ISync
	{
		readonly ProjectileArgs args;
		readonly NativeInvisible3 bullet;
		readonly Actor guidedActor;
		readonly Rocketeer targetMovement;
		bool targetDetached;
		JumpjetPosition? detachedTarget;
		[Sync] readonly int originalDamage, sourceHandicap;
		[Sync] int lastFrame = -1;
		bool finished;
		[Sync] public int StateHash => unchecked(((bullet.Position.X * 397 ^ bullet.Position.Y) * 397 ^ bullet.Position.Z * 31 ^ bullet.Velocity)
			* 397 ^ (targetDetached ? 1 : 0) ^ (detachedTarget.HasValue ? detachedTarget.Value.X * 397 ^ detachedTarget.Value.Y * 31 ^ detachedTarget.Value.Z : 0));
		internal RocketeerInvisible(RocketeerInvisibleInfo info, ProjectileArgs args)
		{
			this.args = args;
			guidedActor = args.GuidedTarget.Type == TargetType.Actor ? args.GuidedTarget.Actor : null;
			targetMovement = guidedActor?.TraitOrDefault<Rocketeer>();
			if (!args.SourceActor.Info.HasTraitInfo<RocketeerInfo>()) throw new InvalidOperationException("Only Rocketeer may use RocketeerInvisible.");
			originalDamage = RocketeerSSAWarhead.CaptureOriginalDamage(info.NativeDamage, args.SourceActor);
			sourceHandicap = RocketeerSSAWarhead.SourceHandicapCompatibility(args.SourceActor);
			bullet = new NativeInvisible3(TargetPosition() ?? Rocketeer.FromWorld(args.PassiveTarget));
		}
		JumpjetPosition? TargetPosition()
		{
			if (targetDetached) return detachedTarget;
			if (guidedActor == null) return null;
			var actor = guidedActor;
			var position = targetMovement?.HostPosition ?? Rocketeer.FromWorld(actor.CenterPosition);
			if (!actor.Disposed && !actor.IsDead && actor.IsInWorld) return position;
			// Bullet detach keeps a low target's cell, but clears an airborne target.
			var floor = Floor(actor.World, position);
			if (position.Z - floor < 208)
			{
				var cell = Rocketeer.HostCell(actor.World, position);
				var center = new JumpjetPosition(cell.X * 256 + 128, cell.Y * 256 + 128, 0);
				detachedTarget = new JumpjetPosition(center.X, center.Y, Floor(actor.World, center));
			}
			targetDetached = true;
			return detachedTarget;
		}
		static int Floor(World world, JumpjetPosition position)
		{
			var cell = Rocketeer.HostCell(world, position);
			cell = world.Map.Clamp(cell);
			return NativeInvisible3.Floor(world.Map.Height[cell], world.Map.Ramp[cell], position);
		}
		public void Tick(World world)
		{
			if (finished || !RocketeerTiming.IsStep(world)) return;
			var frame = RocketeerTiming.Frame(world);
			if (frame == lastFrame) return;
			lastFrame = frame;
			var target = TargetPosition();
			var targetActor = target.HasValue && !targetDetached ? guidedActor : null;
			var targetGroundLayer = targetActor == null || (!targetActor.Info.HasTraitInfo<AircraftInfo>() && !targetActor.Info.HasTraitInfo<RocketeerInfo>());
			var floor = Floor(world, bullet.Position);
			var cell = new CPos(bullet.Position.X / 256, bullet.Position.Y / 256);
			var bridge = (JumpjetBridgeMap.For(world).Flags(cell) & 0x100) != 0;
			if (!bullet.Tick(floor, target, target.HasValue ? Floor(world, target.Value) : 0, targetGroundLayer,
				out var impact, bridge ? floor + 416 : null)) return;
			finished = true;
			var parameters = new RocketeerShotArgs(args, originalDamage, sourceHandicap, impact);
			args.Weapon.Impact(Target.FromPos(parameters.ImpactPosition), parameters);
			world.AddFrameEndTask(w => w.Remove(this));
		}
		public IEnumerable<IRenderable> Render(WorldRenderer renderer) { return Enumerable.Empty<IRenderable>(); }
	}
}
