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
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	public enum Ra2RangeCircleSource { Weapon, Shroud, Detection }

	[Desc("RA2's owner-colored radial indicator and building placement ellipse.")]
	public sealed class Ra2RangeCircleInfo : ConditionalTraitInfo, IPlaceBuildingDecorationInfo
	{
		public readonly Ra2RangeCircleSource RangeSource = Ra2RangeCircleSource.Weapon;
		public readonly bool HasRadialIndicator = false;
		public readonly bool ConcentricRadialIndicator = false;
		[Desc("Visual radius override; does not change the weapon or ability range.")]
		public readonly WDist RangeOverride = WDist.Zero;
		Lazy<WDist> placementRange;

		public override void RulesetLoaded(Ruleset rules, ActorInfo ai)
		{
			base.RulesetLoaded(rules, ai);
			if ((RangeSource == Ra2RangeCircleSource.Weapon && (!ai.HasTraitInfo<AttackBaseInfo>() || !ai.HasTraitInfo<ArmamentInfo>())) ||
				(RangeSource == Ra2RangeCircleSource.Shroud && !ai.HasTraitInfo<CreatesShroudInfo>()) ||
				(RangeSource == Ra2RangeCircleSource.Detection && !ai.HasTraitInfo<DetectCloakedInfo>()))
				throw new YamlException($"{ai.Name}: Ra2RangeCircle requires the ability selected by RangeSource.");

			// ArmamentInfo resolves ModifiedRange later in RulesetLoaded.
			placementRange = Exts.Lazy(() =>
			{
				switch (RangeSource)
				{
					case Ra2RangeCircleSource.Shroud:
						return ai.TraitInfos<CreatesShroudInfo>().Where(t => t.EnabledByDefault).Select(t => t.Range).DefaultIfEmpty(WDist.Zero).Max();
					case Ra2RangeCircleSource.Detection:
						return ai.TraitInfos<DetectCloakedInfo>().Where(t => t.EnabledByDefault).Select(t => t.Range).DefaultIfEmpty(WDist.Zero).Max();
					default:
						var names = ai.TraitInfos<AttackBaseInfo>().SelectMany(a => a.Armaments).ToHashSet();
						return ai.TraitInfos<ArmamentInfo>().Where(t => t.EnabledByDefault && names.Contains(t.Name))
							.Select(t => t.ModifiedRange).DefaultIfEmpty(WDist.Zero).Max();
				}
			});
		}

		internal WDist PlacementRange => RangeOverride != WDist.Zero ? RangeOverride : placementRange.Value;

		public static bool AreRangeCirclesEnabled(TargetLinesType? mode)
		{
			return mode != TargetLinesType.Disabled;
		}

		public IEnumerable<IRenderable> RenderAnnotations(WorldRenderer wr, World world, ActorInfo ai, WPos centerPosition)
		{
			if (!AreRangeCirclesEnabled(Game.Settings?.Game?.TargetLines))
				yield break;

			var owner = world.LocalPlayer;
			if (!EnabledByDefault || owner == null || PlacementRange == WDist.Zero)
				yield break;

			yield return new Ra2RangeCircleRenderable(centerPosition, PlacementRange, owner.Color,
				ConcentricRadialIndicator, RangeSource != Ra2RangeCircleSource.Weapon, world.WorldTick);

			// RA2 also draws the closest existing building of the exact same type.
			var closest = world.ActorsWithTrait<Ra2RangeCircle>()
				.Where(a => a.Actor.IsInWorld && !a.Actor.IsDead && a.Actor.Owner == owner && a.Actor.Info.Name == ai.Name)
				.Where(a => (a.Actor.CenterPosition - centerPosition).HorizontalLength <= 2 * PlacementRange.Length)
				.OrderBy(a => (a.Actor.CenterPosition - centerPosition).HorizontalLengthSquared)
				.ThenBy(a => a.Actor.ActorID).FirstOrDefault();
			if (closest.Actor != null)
				foreach (var circle in closest.Trait.RenderCircle(closest.Actor, world, true))
					yield return circle;
		}

		public override object Create(ActorInitializer init) => new Ra2RangeCircle(this);
	}

	public sealed class Ra2RangeCircle : ConditionalTrait<Ra2RangeCircleInfo>, IRenderAnnotationsWhenSelected
	{
		AttackBase[] attacks;
		CreatesShroud[] shroud;
		DetectCloaked[] detection;

		public Ra2RangeCircle(Ra2RangeCircleInfo info) : base(info) { }

		protected override void Created(Actor self)
		{
			attacks = self.TraitsImplementing<AttackBase>().ToArray();
			shroud = self.TraitsImplementing<CreatesShroud>().ToArray();
			detection = self.TraitsImplementing<DetectCloaked>().ToArray();
			base.Created(self);
		}

		internal WDist Range
		{
			get
			{
				switch (Info.RangeSource)
				{
					case Ra2RangeCircleSource.Shroud:
						return shroud.Where(t => !t.IsTraitDisabled).Select(t => t.Range).DefaultIfEmpty(WDist.Zero).Max();
					case Ra2RangeCircleSource.Detection:
						return detection.Select(t => t.Range).DefaultIfEmpty(WDist.Zero).Max();
					default:
						return attacks.Select(a => a.GetMaximumRange()).DefaultIfEmpty(WDist.Zero).Max();
				}
			}
		}

		internal IEnumerable<IRenderable> RenderCircle(Actor self, World world, bool placing)
		{
			if (!Ra2RangeCircleInfo.AreRangeCirclesEnabled(Game.Settings?.Game?.TargetLines)
				|| IsTraitDisabled || (!placing && !Info.HasRadialIndicator) || self.Owner != (world.RenderPlayer ?? world.LocalPlayer))
				yield break;

			var range = Range;
			if (range != WDist.Zero)
				yield return new Ra2RangeCircleRenderable(self.CenterPosition, Info.RangeOverride != WDist.Zero ? Info.RangeOverride : range, self.Owner.Color,
					Info.ConcentricRadialIndicator, Info.RangeSource != Ra2RangeCircleSource.Weapon, world.WorldTick);
		}

		IEnumerable<IRenderable> IRenderAnnotationsWhenSelected.RenderAnnotations(Actor self, WorldRenderer wr)
		{
			return RenderCircle(self, wr.World, false);
		}

		bool IRenderAnnotationsWhenSelected.SpatiallyPartitionable => false;
	}
}
