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
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Detects incoming enemy unit orders targeting positions within range and renders classic RA2 Psychic Sensor warning lines.")]
	public class Ra2PsychicSensorInfo : ConditionalTraitInfo
	{
		[Desc("Detection radius within which incoming enemy attacks and movements are revealed.")]
		public readonly WDist Range = WDist.FromCells(15);

		[Desc("Color of detected enemy attack order lines.")]
		public readonly Color AttackColor = Color.FromArgb(255, 173, 0, 0);

		[Desc("Color of detected enemy movement order lines.")]
		public readonly Color MoveColor = Color.FromArgb(255, 0, 170, 0);

		public override object Create(ActorInitializer init) => new Ra2PsychicSensor(this);
	}

	public class Ra2PsychicSensor : ConditionalTrait<Ra2PsychicSensorInfo>, IRenderAnnotations
	{
		const long MinLineLengthSquared = 64L * 64L;

		public Ra2PsychicSensor(Ra2PsychicSensorInfo info)
			: base(info) { }

		bool IRenderAnnotations.SpatiallyPartitionable => false;

		public static bool IsTargetWithinSensorRange(WPos sensorPos, WPos targetPos, WDist range)
		{
			var maxRangeSq = (long)range.Length * range.Length;
			return (targetPos - sensorPos).HorizontalLengthSquared <= maxRangeSq;
		}

		IEnumerable<IRenderable> IRenderAnnotations.RenderAnnotations(Actor self, WorldRenderer wr)
		{
			if (IsTraitDisabled || self.IsDead || !self.IsInWorld)
				yield break;

			var renderPlayer = self.World.RenderPlayer;
			if (renderPlayer == null || !self.Owner.IsAlliedWith(renderPlayer))
				yield break;

			foreach (var actor in self.World.Actors)
			{
				if (actor == self || actor.IsDead || !actor.IsInWorld)
					continue;

				if (actor.Owner.NonCombatant || actor.Owner.RelationshipWith(self.Owner) != PlayerRelationship.Enemy)
					continue;

				if (!RA2DrawLineToTarget.TryGetActiveOrderTarget(actor, out var targetPos, out var isAttack))
					continue;

				if (!IsTargetWithinSensorRange(self.CenterPosition, targetPos, Info.Range))
					continue;

				if ((targetPos - actor.CenterPosition).HorizontalLengthSquared <= MinLineLengthSquared)
					continue;

				if (!IsPrimarySensorFor(self, renderPlayer, targetPos))
					continue;

				yield return new RA2OrderLineRenderable(
					actor.CenterPosition,
					targetPos,
					isAttack ? Info.AttackColor : Info.MoveColor);
			}
		}

		static bool IsPrimarySensorFor(Actor self, Player renderPlayer, WPos targetPos)
		{
			foreach (var pair in self.World.ActorsWithTrait<Ra2PsychicSensor>())
			{
				var sensorActor = pair.Actor;
				var sensor = pair.Trait;
				if (sensor.IsTraitDisabled || sensorActor.IsDead || !sensorActor.IsInWorld)
					continue;

				if (!sensorActor.Owner.IsAlliedWith(renderPlayer))
					continue;

				if (!IsTargetWithinSensorRange(sensorActor.CenterPosition, targetPos, sensor.Info.Range))
					continue;

				return sensorActor == self;
			}

			return true;
		}
	}
}
