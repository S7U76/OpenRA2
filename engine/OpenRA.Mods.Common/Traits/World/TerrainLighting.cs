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
using OpenRA.Primitives;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.Common.Traits
{
	[TraitLocation(SystemActors.World | SystemActors.EditorWorld)]
	[Desc("Add to the world actor to apply a global lighting tint and allow actors using the TerrainLightSource to add localised lighting.")]
	public class TerrainLightingInfo : TraitInfo, ILobbyCustomRulesIgnore
	{
		public readonly float Intensity = 1;
		public readonly float HeightStep = 0;
		public readonly float RedTint = 1;
		public readonly float GreenTint = 1;
		public readonly float BlueTint = 1;

		[Desc("Size of light source partition bins (cells)")]
		public readonly int BinSize = 10;

		public override object Create(ActorInitializer init) { return new TerrainLighting(init.World, this); }
	}

	public sealed class TerrainLighting : ITerrainLighting
	{
		sealed class LightSource
		{
			public readonly WPos Pos;
			public readonly CPos Cell;
			public readonly WDist Range;
			public readonly float Intensity;
			public readonly float3 Tint;

			public LightSource(WPos pos, CPos cell, WDist range, float intensity, in float3 tint)
			{
				Pos = pos;
				Cell = cell;
				Range = range;
				Intensity = intensity;
				Tint = tint;
			}
		}

		readonly TerrainLightingInfo info;
		readonly Map map;
		readonly Dictionary<int, LightSource> lightSources = new();
		readonly Dictionary<CPos, (int Intensity, int Green)> paletteLights = new();
		readonly SpatiallyPartitioned<LightSource> partitionedLightSources;
		readonly float3 globalTint;
		int nextLightSourceToken = 1;

		public event Action<MPos> CellChanged = null;
		public event Action<IReadOnlyList<MPos>> CellsChanged = null;
		readonly List<MPos> dirtyPaletteCells = new();

		public TerrainLighting(World world, TerrainLightingInfo info)
		{
			this.info = info;
			map = world.Map;
			globalTint = new float3(info.RedTint, info.GreenTint, info.BlueTint);

			var tileScale = map.Grid.TileScale;
			partitionedLightSources = new SpatiallyPartitioned<LightSource>(
				(map.MapSize.X + 1) * tileScale,
				(map.MapSize.Y + 1) * tileScale,
				info.BinSize * tileScale);
		}

		static Rectangle Bounds(LightSource source)
		{
			var c = source.Pos;
			var r = source.Range.Length;
			return new Rectangle(c.X - r, c.Y - r, 2 * r, 2 * r);
		}

		public int AddLightSource(WPos pos, WDist range, float intensity, in float3 tint)
		{
			var token = nextLightSourceToken++;
			var source = new LightSource(pos, map.CellContaining(pos), range, intensity, tint);
			var bounds = Bounds(source);
			lightSources.Add(token, source);
			partitionedLightSources.Add(source, bounds);

			if (CellChanged != null)
				foreach (var c in map.FindTilesInCircle(source.Cell, (source.Range.Length + 1023) / 1024))
					CellChanged(c.ToMPos(map));

			return token;
		}

		public void RemoveLightSource(int token)
		{
			if (!lightSources.TryGetValue(token, out var source))
				return;

			lightSources.Remove(token);
			partitionedLightSources.Remove(source);
			if (CellChanged != null)
				foreach (var c in map.FindTilesInCircle(source.Cell, (source.Range.Length + 1023) / 1024))
					CellChanged(c.ToMPos(map));
		}

		// RA2's cell light uses thousandths, a normalized palette, and a separate shade intensity.
		public void SetPaletteLight(CPos cell, int intensity, int green)
		{
			if (intensity == 0 && green == 0)
			{
				if (!paletteLights.Remove(cell))
					return;
			}
			else
			{
				var value = (intensity, green);
				if (paletteLights.TryGetValue(cell, out var existing) && existing == value)
					return;

				paletteLights[cell] = value;
			}

			CellChanged?.Invoke(cell.ToMPos(map));
		}

		public void SetPaletteLights(IReadOnlyDictionary<CPos, (int Intensity, int Green)> field, HashSet<CPos> litCells)
		{
			dirtyPaletteCells.Clear();

			foreach (var cell in litCells)
			{
				if (!field.ContainsKey(cell) && paletteLights.Remove(cell))
					dirtyPaletteCells.Add(cell.ToMPos(map));
			}

			litCells.Clear();
			foreach (var pair in field)
			{
				litCells.Add(pair.Key);
				if (!paletteLights.TryGetValue(pair.Key, out var existing) || existing != pair.Value)
				{
					paletteLights[pair.Key] = pair.Value;
					dirtyPaletteCells.Add(pair.Key.ToMPos(map));
				}
			}

			if (dirtyPaletteCells.Count == 0)
				return;

			if (CellsChanged != null)
				CellsChanged(dirtyPaletteCells);
			else if (CellChanged != null)
			{
				for (var i = 0; i < dirtyPaletteCells.Count; i++)
					CellChanged(dirtyPaletteCells[i]);
			}

			dirtyPaletteCells.Clear();
		}

		bool ITerrainLighting.IsCellTinted(WPos pos) => paletteLights.ContainsKey(map.CellContaining(pos));

		public static float3 PaletteTint(int brightness, int red, int green, int blue)
		{
			red = red.Clamp(0, 2000);
			green = green.Clamp(0, 2000);
			blue = blue.Clamp(0, 2000);
			var scale = (int)(Math.Max(red, Math.Max(green, blue)) * 65536d * .001);
			if (scale < 66)
				return float3.Zero;

			brightness = Math.Min(2000, brightness.Clamp(0, 2000) * scale >> 16);
			// Original DetailLevel=2: LightConvert palette cache quantizes each channel to 32/1000.
			return brightness / 1000f * new float3(
				Math.Min(1000, (int)(red * 65536d / scale)) & ~31,
				Math.Min(1000, (int)(green * 65536d / scale)) & ~31,
				Math.Min(1000, (int)(blue * 65536d / scale)) & ~31) / 1000;
		}

		float3 ITerrainLighting.TintAt(WPos pos)
		{
			using (new PerfSample("terrain_lighting"))
			{
				var uv = map.CellContaining(pos).ToMPos(map);
				var tint = globalTint;
				if (!map.Height.Contains(uv))
					return tint;

				var intensity = info.Intensity + info.HeightStep * map.Height[uv];
				if (lightSources.Count > 0)
				{
					foreach (var source in partitionedLightSources.At(new int2(pos.X, pos.Y)))
					{
						var range = source.Range.Length;
						var distance = (source.Pos - pos).Length;
						if (distance > range)
							continue;

						var falloff = (range - distance) * 1f / range;
						intensity += falloff * source.Intensity;
						tint += falloff * source.Tint;
					}
				}

				if (paletteLights.TryGetValue(map.CellContaining(pos), out var light))
					return PaletteTint((int)(intensity * 1000) + light.Intensity,
						(int)(tint.X * 1000), (int)(tint.Y * 1000) + light.Green, (int)(tint.Z * 1000));

				// Match RA2 1.006 CellClass::Calculate_Light and LightConvert::Normalize:
				// clamp RGB channels and brightness to [0, 2.0] so map lighting and overlapping lamps never blow out.
				var r = tint.X.Clamp(0f, 2f);
				var g = tint.Y.Clamp(0f, 2f);
				var b = tint.Z.Clamp(0f, 2f);
				var scale = Math.Max(r, Math.Max(g, b));
				if (scale < 0.001f)
					return float3.Zero;

				var brightness = Math.Min(2f, intensity.Clamp(0f, 2f) * scale);
				return brightness / scale * new float3(r, g, b);
			}
		}
	}
}
