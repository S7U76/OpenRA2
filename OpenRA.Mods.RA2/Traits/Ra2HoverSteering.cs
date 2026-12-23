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
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Stock RA2 Hover displacement and steering at the reference timestep.")]
	public sealed class Ra2HoverSteeringInfo : TraitInfo, Requires<AccelerationModifierInfo>
	{
		[FieldLoader.Require]
		[Desc("Speed from the original rules.")]
		public readonly byte ReferenceSpeed;

		public override object Create(ActorInitializer init) => new Ra2HoverSteering(ReferenceSpeed);
	}

	public sealed class Ra2HoverSteering : IRa2HoverSteering
	{
		public int ReferenceBudget { get; }

		public Ra2HoverSteering(byte referenceSpeed)
		{
			if (referenceSpeed == 0)
				throw new YamlException("Ra2HoverSteering requires a positive reference speed.");

			ReferenceBudget = Math.Min(255, referenceSpeed * 256 / 100);
		}

		public int Bearing(int2 delta) =>
			(int)((JumpjetMath.Atan2(-delta.Y, delta.X) - Math.PI / 2) * -10430.060040584269) & 0xffff;

		public int Distance(int2 delta) => (int)JumpjetMath.Sqrt((double)delta.X * delta.X + (double)delta.Y * delta.Y);

		public int2 Advance(int2 position, int bearing, int budget)
		{
			var angle = (unchecked((short)bearing) - 16383) * -0.00009587672516830327;
			return new int2(JumpjetMath.Position(position.X, budget * JumpjetMath.Cos(angle)),
				JumpjetMath.Position(position.Y, -budget * JumpjetMath.Sin(angle)));
		}
	}
}
