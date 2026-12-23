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

namespace OpenRA.Mods.Common.Pathfinder
{
	public static class Ra2PathTiming
	{
		// At solo speed 5, the native wait uses one unit of timeGetTime() >> 4.
		public const int ReferenceTimestep = 16;
		// Observed retry calls are eight frames apart at the reference speed.
		internal const int PathRetryIntervalFrames = 8;
		internal const int BlockageDelayFrames = 60;

		internal static bool IsFlatBridge(World world, CPos from, CPos to)
		{
			if ((from.Layer != CustomMovementLayerType.ElevatedBridge && to.Layer != CustomMovementLayerType.ElevatedBridge) ||
				(from.Layer != 0 && from.Layer != CustomMovementLayerType.ElevatedBridge) ||
				(to.Layer != 0 && to.Layer != CustomMovementLayerType.ElevatedBridge))
				return false;

			var layers = world.GetCustomMovementLayers();
			if (layers.Length <= CustomMovementLayerType.ElevatedBridge ||
				layers[CustomMovementLayerType.ElevatedBridge] is not ElevatedBridgeLayer)
				return false;

			var fromCenter = from.Layer == 0 ? world.Map.CenterOfCell(from) : layers[from.Layer].CenterOfCell(from);
			var toCenter = to.Layer == 0 ? world.Map.CenterOfCell(to) : layers[to.Layer].CenterOfCell(to);
			if ((from.Layer != 0 && fromCenter == WPos.Zero) || (to.Layer != 0 && toCenter == WPos.Zero))
				return false;
			return fromCenter.Z == toCenter.Z;
		}

		internal static bool IsFlatBridgePart(World world, WPos from, WPos to)
		{
			if (from.Z != to.Z)
				return false;
			var start = world.Map.CellContaining(from);
			var end = world.Map.CellContaining(to);
			if (world.Map.CenterOfCell(start).Z != from.Z)
				start = new CPos(start.X, start.Y, CustomMovementLayerType.ElevatedBridge);
			if (world.Map.CenterOfCell(end).Z != to.Z)
				end = new CPos(end.X, end.Y, CustomMovementLayerType.ElevatedBridge);
			if (!IsFlatBridge(world, start, end))
				return false;
			var deck = start.Layer != 0 ? start : end;
			return world.GetCustomMovementLayers()[CustomMovementLayerType.ElevatedBridge].CenterOfCell(deck).Z == from.Z;
		}

		public static int ToTicks(int frames, int timestep)
		{
			if (frames < 0)
				throw new ArgumentOutOfRangeException(nameof(frames));
			if (timestep <= 0)
				throw new ArgumentOutOfRangeException(nameof(timestep));

			return checked((int)(((long)frames * ReferenceTimestep + timestep - 1) / timestep));
		}
	}
}
