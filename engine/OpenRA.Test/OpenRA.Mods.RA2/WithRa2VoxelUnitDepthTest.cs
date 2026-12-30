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

using NUnit.Framework;
using OpenRA.FileFormats;
using OpenRA.Graphics;
using OpenRA.Mods.RA2.Traits.Render;
using OpenRA.Primitives;

namespace OpenRA.Test
{
	[TestFixture]
	public class WithRa2VoxelUnitDepthTest
	{
		[Test]
		public void DefaultDepthOffsetMatchesInfantryBaseline()
		{
			var info = new WithRa2VoxelUnitInfo();

			// RA2 ^Infantry uses Offset: 0, 0, 16 with ZRamp = 0.
			// in classic RA2 both InfantryClass and UnitClass share FootClass::Get_Z_Adjustment / Get_Z_Gradient
			// with zero extra bias (WalkLocomotionClass::Z_Adjust == DriveLocomotionClass::Z_Adjust == 0).
			Assert.That(info.DepthOffset, Is.EqualTo(16f));

			// An infantry in the adjacent south-west/south-east cell (+15 px) at DefaultSubCell 2 (-2.65 px)
			// has effective GPU depth +15 - 2.65 + 16 = +28.35 px relative to the tank's cell center.
			// The tank's barrel (depth + 1) must stay strictly behind that infantry.
			var frontInfantryDepth = 15f - (128f * 30f / 1448f) + 16f;
			Assert.That(info.DepthOffset + 1f, Is.LessThan(frontInfantryDepth));

			// An infantry in the adjacent east/west cell (0 px) at front subcell 1 or 3 (+2.65 px)
			// has effective GPU depth +2.65 + 16 = +18.65 px and must also draw in front of the tank.
			var sideFrontInfantryDepth = (128f * 30f / 1448f) + 16f;
			Assert.That(info.DepthOffset + 1f, Is.LessThan(sideFrontInfantryDepth));
		}

		[TestCase(10f, 16f, TestName = "Flat Grizzly tank keeps infantry-parity depth 16")]
		[TestCase(15f, 16f, TestName = "Flat harvester keeps infantry-parity depth 16")]
		[TestCase(18f, 19f, TestName = "Flat MCV clears southern ground tile without clipping")]
		[TestCase(20f, 21f, TestName = "Tank on ramp clears slope while staying behind front infantry")]
		[TestCase(32f, 33f, TestName = "Dreadnought clears water tiles across full hull")]
		public void ResolveDepthOffsetPreservesInfantryOrderAndTerrainClearance(float bodyBottomY, float expectedDepth)
		{
			var info = new WithRa2VoxelUnitInfo();
			Assert.That(WithRa2VoxelUnit.ResolveDepthOffset(info.DepthOffset, bodyBottomY), Is.EqualTo(expectedDepth));
		}

		[Test]
		public void ResolveAirborneDepthOffsetClearsBuildingsWithoutAffectingGroundUnits()
		{
			const float GroundDepth = 33f;

			// Ground units (height == 0) keep exact infantry-parity depth.
			Assert.That(WithRa2VoxelUnit.ResolveAirborneDepthOffset(GroundDepth, 0), Is.EqualTo(GroundDepth));

			// Rising Kirov clearing War Factory roof (height = 2000) clears War Factory Offset.Z = 70.
			var roofClearDepth = WithRa2VoxelUnit.ResolveAirborneDepthOffset(GroundDepth, 2000);
			Assert.That(roofClearDepth, Is.GreaterThan(70f));

			// Cruising Kirov (height = 5600) clears even tallest civilian/tech skyscrapers (Offset.Z = 100).
			var cruiseDepth = WithRa2VoxelUnit.ResolveAirborneDepthOffset(GroundDepth, 5600);
			Assert.That(cruiseDepth, Is.GreaterThan(100f));

			// Trimmed Kirov (groundDepth ~24.5) spawns behind War Factory front wall (Offset.Z = 56) at height = 0,
			// then clears Offset.Z = 56 cleanly once above the glass wall rim (height = 1600).
			Assert.That(WithRa2VoxelUnit.ResolveAirborneDepthOffset(24.5f, 0), Is.LessThan(56f));
			Assert.That(WithRa2VoxelUnit.ResolveAirborneDepthOffset(24.5f, 1600), Is.GreaterThan(56f));
		}

		[Test]
		public void SpriteScaleIsPreservedAcrossSheetBuilderSecondaryDataAndWithOffset()
		{
			using var sheet = new Sheet(SheetType.Indexed, new Size(256, 256));
			using var builder = new SheetBuilder(SheetType.Indexed, 256);

			var pixels1x = new byte[32 * 24];
			var pixels2x = new byte[64 * 48];
			var offset = new float3(3f, -2f, 0f);

			var sprite1x = builder.AddRowCommitted(pixels1x, SpriteFrameType.Indexed8, new Size(32, 24), 0f, offset, 1f);
			var sprite2x = builder.AddRowCommitted(pixels2x, SpriteFrameType.Indexed8, new Size(64, 48), 0f, offset, 0.5f);

			Assert.That(sprite1x.Scale, Is.EqualTo(1f));
			Assert.That(sprite2x.Scale, Is.EqualTo(0.5f));
			Assert.That(sprite2x.Bounds.Width, Is.EqualTo(64));
			Assert.That(sprite2x.Bounds.Height, Is.EqualTo(48));
			Assert.That(sprite2x.Size, Is.EqualTo(sprite1x.Size));

			var shifted2x = WithRa2VoxelUnit.WithOffset(sprite2x, new float2(4f, -3f), 16f);
			Assert.That(shifted2x.Scale, Is.EqualTo(0.5f));
			Assert.That(shifted2x.Size, Is.EqualTo(sprite1x.Size));
			Assert.That(shifted2x.Offset, Is.EqualTo(offset + new float3(4f, -3f, 16f)));

			var bodyBottom1x = sprite1x.Offset.Y + 0.5f * sprite1x.Size.Y;
			var bodyBottom2x = sprite2x.Offset.Y + 0.5f * sprite2x.Size.Y;
			Assert.That(WithRa2VoxelUnit.ResolveDepthOffset(16f, bodyBottom2x),
				Is.EqualTo(WithRa2VoxelUnit.ResolveDepthOffset(16f, bodyBottom1x)));

			var secondary = new SpriteWithSecondaryData(sprite2x, sheet, new Rectangle(0, 0, 64, 48), TextureChannel.Green);
			Assert.That(secondary.Scale, Is.EqualTo(0.5f));
			Assert.That(secondary.Size, Is.EqualTo(sprite1x.Size));

			var added2x = builder.Add(pixels2x, SpriteFrameType.Indexed8, new Size(64, 48), 0f, offset, 0.5f);
			Assert.That(added2x.Scale, Is.EqualTo(0.5f));
			Assert.That(added2x.Size, Is.EqualTo(sprite1x.Size));
		}
	}
}
