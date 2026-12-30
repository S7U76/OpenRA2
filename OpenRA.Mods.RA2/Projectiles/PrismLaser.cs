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
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;
using Util = OpenRA.Mods.Common.Util;

namespace OpenRA.Mods.RA2.Projectiles
{
	[Desc("RA2's house-color prism laser, using the original flank, intensity and lifetime calculations.")]
	public class PrismLaserInfo : IProjectileInfo, IRulesetLoaded<WeaponInfo>
	{
		[Desc("LaserDuration from stock rules.ini, in simulation ticks.")]
		public readonly int Duration = 15;

		[Desc("Native LaserDrawClass thickness: tank 2, tower 3, supported tower 5.")]
		public readonly int Thickness = 2;

		[Desc("Boost core brightness like a supported Prism laser (matches Bright=yes on house-color lasers).")]
		public readonly bool Bright = false;

		public readonly int ZOffset = 0;
		public readonly WDist RenderDepthOffset = WDist.Zero;

		[WeaponReference]
		public readonly string ShrapnelWeapon = null;
		public readonly int ShrapnelCount = 0;
		public WeaponInfo FragmentWeapon { get; private set; }

		public void RulesetLoaded(Ruleset rules, WeaponInfo weapon)
		{
			if (Duration < 1 || Thickness < 1 || ShrapnelCount < 0)
				throw new YamlException("PrismLaser requires positive Duration/Thickness and nonnegative ShrapnelCount.");
			if (ShrapnelWeapon != null)
			{
				if (!rules.Weapons.TryGetValue(ShrapnelWeapon.ToLowerInvariant(), out var fragment))
					throw new YamlException("Missing prism fragment weapon: " + ShrapnelWeapon);
				if (fragment.Range.Length != 3 * 1024 && fragment.Range.Length != 5 * 1024)
					throw new YamlException("Stock prism fragment cell tables support ranges 3 and 5 only.");
				FragmentWeapon = fragment;
			}
		}

		public IProjectile Create(ProjectileArgs args) => new PrismLaser(this, args);
	}

	public sealed class PrismLaser : IProjectile, ISync
	{
		readonly PrismLaserInfo info;
		readonly ProjectileArgs args;
		readonly Color color;
		readonly int octant;
		readonly int thickness;
		readonly bool supported;
		[Sync]
		readonly WPos source, target;
		int ticks;

		public PrismLaser(PrismLaserInfo info, ProjectileArgs args)
		{
			this.info = info;
			this.args = args;
			color = args.SourceActor.Owner.Color;
			// Deferred fragments can outlive the actor that fired the original beam.
			var tower = args.SourceActor.Disposed ? null : args.SourceActor.TraitOrDefault<AttackPrism>();
			var towerSupported = tower != null && tower.SupportCount > 0;
			supported = towerSupported || info.Bright;
			thickness = towerSupported ? 5 : info.Thickness;
			if (towerSupported)
				args.DamageModifiers = args.DamageModifiers.Append(tower.DamageModifier).ToArray();
			// LaserDrawClass stores the endpoints at creation; it does not track moving actors.
			source = args.Source;
			target = args.PassiveTarget;
			var from = Rocketeer.FromWorld(source);
			var to = Rocketeer.FromWorld(target);
			octant = Ra2PrismMath.Octant(to.X - from.X, to.Y - from.Y);
		}

		public void Tick(World world)
		{
			if (ticks == 0)
			{
				var center = world.Map.CellContaining(target);
				var victim = args.GuidedTarget.Type == TargetType.Actor && args.GuidedTarget.IsValidFor(args.SourceActor)
					? args.GuidedTarget.Actor
					: world.ActorMap.GetActorsAt(center)
						.FirstOrDefault(a => a != args.SourceActor && !a.IsDead && !a.Disposed &&
							args.Weapon.IsValidAgainst(Target.FromActor(a), world, args.SourceActor));

				// RA2 1.006 BulletClass::Detonate runs Shrapnel_Weapon BEFORE DamageArea.
				// splits only when the hit cell's occupant is not a BuildingClass (What_Am_I != 6).
				var split = info.FragmentWeapon != null && (
					(victim != null && !victim.IsDead && victim.Info.HasTraitInfo<HealthInfo>() && !victim.Info.HasTraitInfo<BuildingInfo>()) ||
					world.ActorMap.GetActorsAt(center).Any(a => !a.IsDead && a.Info.HasTraitInfo<HealthInfo>() && !a.Info.HasTraitInfo<BuildingInfo>()));

				if (split)
					PrismFragments.Fire(world, args, target, info.FragmentWeapon, info.ShrapnelCount);

				var impact = new WarheadArgs(args)
				{
					ImpactPosition = target,
					ImpactOrientation = new WRot(WAngle.Zero, Util.GetVerticalAngle(source, target), args.Facing)
				};
				args.Weapon.Impact(victim == null ? Target.FromPos(target) : Target.FromActor(victim), impact);
			}

			if (++ticks >= info.Duration)
				world.AddFrameEndTask(w => w.Remove(this));
		}

		public IEnumerable<IRenderable> Render(WorldRenderer wr)
		{
			if (ticks < info.Duration && !(wr.World.FogObscures(source) && wr.World.FogObscures(target)))
				yield return new PrismLaserRenderable(source, target - source, color, thickness,
					supported, octant, ticks, info.Duration, info.ZOffset, info.RenderDepthOffset);
		}
	}

	static class PrismFragments
	{
		static readonly CVec[] Offsets = Ra2MathTables.BuildPrismCellOffsets();

		// BulletClass: scan the original ordered cell rings, then fill unused shots with random cells.
		public static void Fire(World world, ProjectileArgs parent, WPos source, WeaponInfo weapon, int count)
		{
			var center = world.Map.CellContaining(source);
			var radius = weapon.Range.Length / 1024;
			var end = radius == 3 ? 37 : 89;
			var buildingInfluence = world.WorldActor?.TraitOrDefault<BuildingInfluence>();

			bool IsEligible(Actor a) =>
				a != null && a != parent.SourceActor && !a.IsDead && !a.Disposed && a.IsInWorld &&
				parent.SourceActor.Owner.RelationshipWith(a.Owner) != PlayerRelationship.Ally &&
				weapon.IsValidAgainst(Target.FromActor(a), world, parent.SourceActor);

			for (var i = 1; i < end && count > 0; i++)
			{
				var cell = center + Offsets[i];
				var victim = world.ActorMap.GetActorsAt(cell).FirstOrDefault(IsEligible);
				if (victim == null && buildingInfluence != null && cell.Layer == 0)
					victim = buildingInfluence.GetBuildingsAt(cell).FirstOrDefault(IsEligible);

				if (victim == null)
					continue;
				Launch(world, parent, source, Target.FromActor(victim), weapon);
				count--;
			}

			for (; count > 0; count--)
			{
				// use inclusive [-2, 2], independently of the fragment weapon's range.
				var cell = center + new CVec(world.SharedRandom.Next(-2, 3), world.SharedRandom.Next(-2, 3));
				if (world.Map.Contains(cell))
					Launch(world, parent, source, Target.FromCell(world, cell), weapon);
			}
		}

		static void Launch(World world, ProjectileArgs parent, WPos source, Target target, WeaponInfo weapon)
		{
			var facing = (target.CenterPosition - source).Yaw;
			var fragment = new ProjectileArgs
			{
				Weapon = weapon, SourceActor = parent.SourceActor,
				Source = source, CurrentSource = () => source,
				PassiveTarget = target.CenterPosition, GuidedTarget = target,
				Facing = facing, CurrentMuzzleFacing = () => facing,
				// RA2 1.006: shrapnel uses raw ShrapnelWeapon->Damage (30 / 50), not firer firepower modifiers.
				DamageModifiers = Array.Empty<int>(),
				InaccuracyModifiers = Array.Empty<int>(), RangeModifiers = Array.Empty<int>()
			};
			world.AddFrameEndTask(w => w.Add(weapon.Projectile.Create(fragment)));
		}
	}
}
