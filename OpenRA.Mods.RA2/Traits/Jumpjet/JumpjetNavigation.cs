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
using System.Runtime.CompilerServices;

namespace OpenRA.Mods.RA2.Traits
{
	// OverlayClass::Mark and CellClass bridge marking.
	public sealed class JumpjetBridgeMap
	{
		static readonly ConditionalWeakTable<World, JumpjetBridgeMap> Worlds = new();
		readonly World world;
		readonly Dictionary<CPos, int> flags = new();
		bool dirty = true;
		bool hasBridges;
		public static JumpjetBridgeMap For(World world) { return Worlds.GetValue(world, w => new JumpjetBridgeMap(w)); }

		JumpjetBridgeMap(World world)
		{
			this.world = world;
			world.ActorAdded += Changed;
			world.ActorRemoved += Changed;
		}

		static bool IsOverlay(string name) { return name == "bridge1" || name == "bridge2" || name == "bridgb1" || name == "bridgb2"; }
		void Changed(Actor actor) { if (IsOverlay(actor.Info.Name)) dirty = true; }

		void EnsureClean()
		{
			flags.Clear();
			foreach (var actor in world.Actors)
			{
				if (actor.IsDead || !IsOverlay(actor.Info.Name)) continue;
				var step = actor.Info.Name.EndsWith("1", StringComparison.Ordinal) ? new CVec(0, -1) : new CVec(-1, 0);
				for (var i = -1; i <= 3; i++)
				{
					var c = actor.Location + i * step;
					flags.TryGetValue(c, out var old);
					flags[c] = old | (i <= 2 ? 0x100 : 0) | (i >= 0 ? 0x1000 : 0);
				}
			}

			hasBridges = flags.Count > 0;
			dirty = false;
		}

		public bool HasBridges
		{
			get
			{
				if (dirty)
					EnsureClean();
				return hasBridges;
			}
		}

		public int Flags(CPos cell)
		{
			if (dirty)
				EnsureClean();

			if (!hasBridges)
				return 0;

			return flags.TryGetValue(cell, out var value) ? value : 0;
		}
	}

	internal sealed class JumpjetTerrainCache
	{
		static readonly ConditionalWeakTable<World, JumpjetTerrainCache> Worlds = new();
		readonly Map map;
		bool evaluated;
		bool flatZero;

		public static JumpjetTerrainCache For(World world) { return Worlds.GetValue(world, w => new JumpjetTerrainCache(w.Map)); }

		JumpjetTerrainCache(Map map)
		{
			this.map = map;
			if (map.Grid.Type == MapGridType.Rectangular)
			{
				evaluated = true;
				flatZero = true;
			}
		}

		public bool IsFlatZero(World world)
		{
			if (map.MaxProjectedHeight != 0)
				return false;

			if (!evaluated)
			{
				if (world.WorldTick == 0)
					return false;

				var isFlat = true;
				var heightLayer = map.Height;
				var rampLayer = map.Ramp;
				var size = map.MapSize;
				for (var v = 0; v < size.Y && isFlat; v++)
				{
					for (var u = 0; u < size.X; u++)
					{
						var uv = new MPos(u, v);
						if (heightLayer[uv] != 0 || rampLayer[uv] != 0)
						{
							isFlat = false;
							break;
						}
					}
				}

				flatZero = isFlat;
				evaluated = true;
			}

			return flatZero;
		}
	}

	public static class JumpjetCellPosition
	{
		// CellClass::FindInfantrySubposition, offsets, priorities.
		static readonly int[,] Priorities = { { 1, 2, 3, 4 }, { 0, 2, 3, 4 }, { 0, 1, 4, 3 }, { 0, 1, 4, 2 }, { 0, 2, 3, 1 } };
		static readonly int[] X = { 128, 64, 192, 64, 192 }, Y = { 128, 64, 64, 192, 192 };

		// MapClass::Nearby_Location, the 1x1 Jumpjet Move_To call (zone Fly, no reference cell).
		public static JumpjetPosition? Nearby(JumpjetPosition point, int frame, int searchLimit,
			Func<JumpjetPosition, bool> canEnter, Func<JumpjetPosition, bool> preferred)
		{
			var candidates = new List<JumpjetPosition>(24);
			var visible = new List<JumpjetPosition>(24);
			void Add(int x, int y)
			{
				if (candidates.Count == 24) return;
				var p = new JumpjetPosition(x * 256 + 128, y * 256 + 128, 0);
				if (!canEnter(p)) return;
				candidates.Add(p);
				if (preferred(p)) visible.Add(p);
			}

			var cx = point.X / 256;
			var cy = point.Y / 256;
			for (var radius = 0; radius < Math.Min(searchLimit, 32); radius++)
			{
				for (var i = -radius; i <= radius && candidates.Count < 24; i++)
				{
					Add(cx + i, cy - radius);
					Add(cx + i, cy + radius);
				}

				for (var i = -radius + 1; i < radius && candidates.Count < 24; i++)
				{
					Add(cx - radius, cy + i);
					Add(cx + radius, cy + i);
				}

				if (visible.Count > 0 || candidates.Count == 24) break;
			}

			var choices = visible.Count > 0 ? visible : candidates;
			return choices.Count == 0 ? null : choices[frame % choices.Count];
		}

		// TacticalClass::CoordsToCell: find the cell occluding a ground coordinate.
		public static JumpjetPosition ProjectedCell(JumpjetPosition point, Func<JumpjetPosition, int> level,
			Func<JumpjetPosition, bool> bridge, bool adjustBridge)
		{
			var cx = point.X / 256;
			var cy = point.Y / 256;
			var height = level(point);
			var x = cx * 256 + 128 + 1536;
			var y = cy * 256 + 128 + 1536;
			while (true)
			{
				x -= 8;
				y -= 8;
				var p = new JumpjetPosition(x, y, 0);
				var delta = level(p) - height + (adjustBridge && bridge(p) ? 4 : 0);
				if ((x - delta * 128) / 256 <= cx && (y - delta * 128) / 256 <= cy || p.SameCell(point))
					return p;
			}
		}

		public static JumpjetPosition? Select(JumpjetPosition point, int occupied, Func<int, int> random)
		{
			if ((occupied & 0x60) != 0) return null;
			var x = point.X & 255;
			var y = point.Y & 255;
			var preferred = (int)JumpjetMath.Sqrt((x - 128) * (x - 128) + (y - 128) * (y - 128)) < 60 ? 0 :
				(x > 128 || y > 128 ? 1 + (x > 128 ? 1 : 0) + (y > 128 ? 2 : 0) : 0);
			var chosen = preferred;
			if (preferred == 0 || preferred == 1 || (occupied & (1 << preferred)) != 0)
			{
				var first = preferred == 0 ? random(4) : 0;
				chosen = -1;
				for (var i = 0; i < 4; i++)
				{
					var candidate = preferred == 0 ? (first + i) % 4 + 1 : Priorities[preferred, i];
					if (candidate <= 1 || (occupied & (1 << candidate)) != 0) continue;
					chosen = candidate;
					break;
				}
			}

			return chosen < 0 ? null : new JumpjetPosition(point.X / 256 * 256 + X[chosen], point.Y / 256 * 256 + Y[chosen], point.Z);
		}
	}
}
