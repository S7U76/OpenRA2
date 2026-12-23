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
using OpenRA.Activities;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Common.Activities
{
	public class Turn : Activity
	{
		readonly Mobile mobile;
		readonly IFacing facing;
		readonly WAngle desiredFacing;
		readonly int ra2TurnStep;
		int ra2TurnFrames;

		internal bool HasRa2TurnFrames => ra2TurnFrames != 0;

		public Turn(Actor self, WAngle desiredFacing)
		{
			mobile = self.TraitOrDefault<Mobile>();
			facing = self.Trait<IFacing>();
			this.desiredFacing = desiredFacing;
		}

		internal Turn(Mobile mobile, WAngle desiredFacing, int ra2TurnRate)
		{
			this.mobile = mobile;
			facing = mobile;
			this.desiredFacing = desiredFacing;

			// Native facings increase clockwise and use 65536 units per revolution.
			var delta = unchecked((short)((facing.Facing.Angle - desiredFacing.Angle) << 6));
			ra2TurnFrames = Math.Abs((int)delta) / (ra2TurnRate * 256);
			if (ra2TurnFrames != 0)
				ra2TurnStep = delta / ra2TurnFrames;
		}

		public override bool Tick(Actor self)
		{
			if (IsCanceling)
				return true;

			if (mobile != null && (mobile.IsTraitDisabled || mobile.IsTraitPaused))
				return false;

			if (ra2TurnStep != 0)
			{
				if (ra2TurnFrames == 0)
					return true;

				ra2TurnFrames--;
				var nativeFacing = -(desiredFacing.Angle << 6) - ra2TurnStep * ra2TurnFrames;
				facing.Facing = new WAngle(-(nativeFacing >> 6));
				return false;
			}

			if (desiredFacing == facing.Facing)
				return true;

			facing.Facing = Util.TickFacing(facing.Facing, desiredFacing, facing.TurnSpeed);

			return false;
		}
	}
}
