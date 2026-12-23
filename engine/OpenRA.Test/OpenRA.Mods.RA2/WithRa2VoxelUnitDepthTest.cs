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
using OpenRA.Mods.RA2.Traits.Render;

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
	}
}
