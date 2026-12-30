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

using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Primitives;

namespace OpenRA.Test
{
	[TestFixture]
	public class RA2RadarColorsTest
	{
		static string FindRepoRoot()
		{
			var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
			while (dir != null)
			{
				if (Directory.Exists(Path.Combine(dir.FullName, "mods", "ra2")))
					return dir.FullName;

				dir = dir.Parent;
			}

			Assert.Fail("Could not locate repository root containing mods/ra2.");
			return null;
		}

		[TestCase(TestName = "RA2 radar terrain shading halves RGB channels while preserving alpha")]
		public void TerrainShadingHalvesRgb()
		{
			var urbanClear = Color.FromArgb(255, 0xB8, 0xB0, 0xA1);
			var shaded = RA2RadarTerrainShading.ShadeColor(urbanClear);

			Assert.That(shaded.A, Is.EqualTo(255));
			Assert.That(shaded.R, Is.EqualTo(0xB8 >> 1));
			Assert.That(shaded.G, Is.EqualTo(0xB0 >> 1));
			Assert.That(shaded.B, Is.EqualTo(0xA1 >> 1));
		}

		[TestCase(TestName = "BaseWorld declares RA2RadarTerrainShading after RA2ResourceRenderer")]
		public void BaseWorldOrdersTerrainShadingAfterResourceRenderer()
		{
			var worldYamlPath = Path.Combine(FindRepoRoot(), "mods", "ra2", "rules", "world.yaml");
			var nodes = MiniYaml.FromFile(worldYamlPath);
			var baseWorld = nodes.First(n => n.Key == "^BaseWorld").Value.Nodes;

			var resourceIndex = baseWorld.FindIndex(n => n.Key == "RA2ResourceRenderer");
			var shadingIndex = baseWorld.FindIndex(n => n.Key == "RA2RadarTerrainShading");

			Assert.That(resourceIndex, Is.GreaterThanOrEqualTo(0));
			Assert.That(shadingIndex, Is.GreaterThan(resourceIndex));
		}

		[TestCase(TestName = "Rocks and walls use dark RA2 radar color while regular trees are hidden from radar")]
		public void RocksWallsAndTreesUseClassicRadarDefaults()
		{
			var defaultsYamlPath = Path.Combine(FindRepoRoot(), "mods", "ra2", "rules", "defaults.yaml");
			var nodes = MiniYaml.FromFile(defaultsYamlPath);

			var rock = nodes.First(n => n.Key == "^Rock").Value.Nodes;
			Assert.That(rock.Any(n => n.Key == "AppearsOnRadar"), Is.True);
			var rockColor = rock.First(n => n.Key == "RA2RadarColor").Value.Nodes.First(n => n.Key == "Color").Value.Value;
			Assert.That(rockColor, Is.EqualTo("424142"));

			var wall = nodes.First(n => n.Key == "^Wall").Value.Nodes;
			var wallColor = wall.First(n => n.Key == "RA2RadarColor").Value.Nodes.First(n => n.Key == "Color").Value.Value;
			Assert.That(wallColor, Is.EqualTo("424142"));

			var tree = nodes.First(n => n.Key == "^Tree").Value.Nodes;
			Assert.That(tree.Any(n => n.Key == "-AppearsOnRadar"), Is.True);
			Assert.That(tree.Any(n => n.Key == "AppearsOnRadar"), Is.False);

			var oreDrill = nodes.First(n => n.Key == "^OreDrill").Value.Nodes;
			var drillColor = oreDrill.First(n => n.Key == "RA2RadarColor").Value.Nodes.First(n => n.Key == "Color").Value.Value;
			Assert.That(drillColor, Is.EqualTo("C8C8A0"));
		}

		[TestCase(TestName = "RectangularIsometric lobby map preview preserves true 2:1 isometric aspect ratio")]
		public void IsometricMapPreviewPreservesAspectRatio()
		{
			var renderBounds = new Rectangle(644, 50, 144, 86);
			var metal3MinimapSize = new float2(351, 316);

			MapPreviewWidget.CalculatePreviewLayout(renderBounds, metal3MinimapSize, MapGridType.RectangularIsometric, out _, out var isoRect);

			// Fits full width (144) with top/bottom letterboxing (~2.22:1) rather than stretching vertically into a square.
			Assert.That(isoRect.Width, Is.EqualTo(144));
			Assert.That(isoRect.Height, Is.InRange(63, 66));
			Assert.That(isoRect.X, Is.EqualTo(renderBounds.X));
			Assert.That(isoRect.Y, Is.GreaterThan(renderBounds.Y));

			// Rectangular grids remain unscaled vertically (1:1).
			MapPreviewWidget.CalculatePreviewLayout(renderBounds, new float2(100, 100), MapGridType.Rectangular, out _, out var rectGrid);
			Assert.That(rectGrid.Width, Is.EqualTo(86));
			Assert.That(rectGrid.Height, Is.EqualTo(86));
		}
	}
}
