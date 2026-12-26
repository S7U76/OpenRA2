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

using System.Linq;
using OpenRA.GameRules;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Common.Warheads
{
	public enum DamageCalculationType { HitShape, ClosestTargetablePosition, CenterPosition }

	[Desc("Apply damage in a specified range.")]
	public class SpreadDamageWarhead : DamageWarhead, IRulesetLoaded<WeaponInfo>
	{
		[Desc("Range between falloff steps.")]
		public readonly WDist Spread = new(43);

		[Desc("Damage percentage at each range step")]
		public readonly int[] Falloff = { 100, 37, 14, 5, 0 };

		[Desc("Ranges at which each Falloff step is defined. Overrides Spread.")]
		public readonly WDist[] Range = null;

		[Desc("Controls the way damage is calculated. Possible values are 'HitShape', 'ClosestTargetablePosition' and 'CenterPosition'.")]
		public readonly DamageCalculationType DamageCalculationType = DamageCalculationType.HitShape;

		WDist[] effectiveRange;

		void IRulesetLoaded<WeaponInfo>.RulesetLoaded(Ruleset rules, WeaponInfo info)
		{
			if (Range != null)
			{
				if (Range.Length != 1 && Range.Length != Falloff.Length)
					throw new YamlException("Number of range values must be 1 or equal to the number of Falloff values.");

				for (var i = 0; i < Range.Length - 1; i++)
					if (Range[i] > Range[i + 1])
						throw new YamlException("Range values must be specified in an increasing order.");

				effectiveRange = Range;
			}
			else
				effectiveRange = Exts.MakeArray(Falloff.Length, i => i * Spread);
		}

		struct SpreadImpactVisitor : ActorMap.IActorVisitor
		{
			public SpreadDamageWarhead Warhead;
			public WPos Pos;
			public Actor FiredBy;
			public WarheadArgs Args;

			public void Visit(Actor victim)
			{
				Warhead.ApplyImpactToVictim(victim, Pos, FiredBy, Args);
			}
		}

		protected override void DoImpact(WPos pos, Actor firedBy, WarheadArgs args)
		{
			var debugVis = firedBy.World.WorldActor.TraitOrDefault<DebugVisualizations>();
			if (debugVis != null && debugVis.CombatGeometry)
				firedBy.World.WorldActor.Trait<WarheadDebugOverlay>().AddImpact(pos, effectiveRange, DebugOverlayColor);

			if (firedBy.World.ActorMap is ActorMap am)
			{
				var visitor = new SpreadImpactVisitor
				{
					Warhead = this,
					Pos = pos,
					FiredBy = firedBy,
					Args = args
				};
				am.VisitActorsInCircle(pos, effectiveRange[^1] + am.LargestActorRadius, ref visitor);
				return;
			}

			foreach (var victim in firedBy.World.FindActorsOnCircle(pos, effectiveRange[^1]))
				ApplyImpactToVictim(victim, pos, firedBy, args);
		}

		void ApplyImpactToVictim(Actor victim, WPos pos, Actor firedBy, WarheadArgs args)
		{
			if (!IsValidAgainst(victim, firedBy))
				return;

			HitShape closestActiveShape = null;
			var closestDistance = int.MaxValue;

			// PERF: Direct array scan avoids EnabledTargetablePositions LINQ iterator allocation.
			var targetablePositions = victim.TargetablePositionsArray;
			if (targetablePositions != null)
			{
				for (var i = 0; i < targetablePositions.Length; i++)
				{
					if (targetablePositions[i] is HitShape h && !h.IsTraitDisabled)
					{
						var distance = h.DistanceFromEdge(victim, pos).Length;
						if (distance < closestDistance)
						{
							closestDistance = distance;
							closestActiveShape = h;
						}
					}
				}
			}

			// Cannot be damaged without an active HitShape.
			if (closestActiveShape == null)
				return;

			var falloffDistance = 0;
			switch (DamageCalculationType)
			{
				case DamageCalculationType.HitShape:
					falloffDistance = closestDistance;
					break;
				case DamageCalculationType.ClosestTargetablePosition:
					falloffDistance = (victim.ClosestTargetablePosition(pos) - pos).Length;
					break;
				case DamageCalculationType.CenterPosition:
					falloffDistance = (victim.CenterPosition - pos).Length;
					break;
			}

			// The range to target is more than the range the warhead covers, so GetDamageFalloff() is going to give us 0 and we're going to do 0 damage anyway, so bail early.
			if (falloffDistance > effectiveRange[^1].Length)
				return;

			var falloff = GetDamageFalloff(falloffDistance);
			if (GetType() == typeof(SpreadDamageWarhead))
			{
				var a = (decimal)Damage;
				var mods = args.DamageModifiers;
				for (var i = 0; i < mods.Length; i++)
					a *= mods[i] / 100m;
				a *= falloff / 100m;
				a *= DamageVersus(victim, closestActiveShape, args) / 100m;
				victim.InflictDamage(firedBy, new Damage((int)a, DamageTypes));
				return;
			}

			var oldMods = args.DamageModifiers;
			var localModifiers = new int[oldMods.Length + 1];
			System.Array.Copy(oldMods, localModifiers, oldMods.Length);
			localModifiers[oldMods.Length] = falloff;

			var impactOrientation = args.ImpactOrientation;

			// If a warhead lands outside the victim's HitShape, we need to calculate the vertical and horizontal impact angles
			// from impact position, rather than last projectile facing/angle.
			if (falloffDistance > 0)
			{
				var towardsTargetYaw = (victim.CenterPosition - args.ImpactPosition).Yaw;
				var impactAngle = Util.GetVerticalAngle(args.ImpactPosition, victim.CenterPosition);
				impactOrientation = new WRot(WAngle.Zero, impactAngle, towardsTargetYaw);
			}

			var updatedWarheadArgs = new WarheadArgs(args)
			{
				DamageModifiers = localModifiers,
				ImpactOrientation = impactOrientation,
			};

			InflictDamage(victim, firedBy, closestActiveShape, updatedWarheadArgs);
		}

		int GetDamageFalloff(int distance)
		{
			var inner = effectiveRange[0].Length;
			for (var i = 1; i < effectiveRange.Length; i++)
			{
				var outer = effectiveRange[i].Length;
				if (outer > distance)
					return int2.Lerp(Falloff[i - 1], Falloff[i], distance - inner, outer - inner);

				inner = outer;
			}

			return 0;
		}
	}
}
