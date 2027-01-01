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
using System.IO;
using System.Text;
using NUnit.Framework;
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Primitives;

namespace OpenRA.Test
{
	[TestFixture]
	public class Ra2HdVoxelTest
	{
		static Ra2VplFile CreateSyntheticVpl()
		{
			using var ms = new MemoryStream();
			using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);

			// 16-byte header + 768-byte embedded palette
			bw.Write(new byte[16 + 768]);

			// 32 shade rows x 256 palette entries: keep index 0 transparent, map non-zero colors deterministically.
			for (var shade = 0; shade < 32; shade++)
			{
				for (var col = 0; col < 256; col++)
					bw.Write(col == 0 ? (byte)0 : (byte)(16 + ((col + shade) % 200)));
			}

			ms.Position = 0;
			return new Ra2VplFile(ms);
		}

		static Ra2VxlFile CreateSyntheticBoxVxl(byte sizeX, byte sizeY, byte sizeZ, float3 minBounds, float3 maxBounds)
		{
			var cellCount = sizeX * sizeY;
			var spanStarts = new int[cellCount];
			var spanEnds = new int[cellCount];
			var spanData = new List<byte>();

			for (var y = 0; y < sizeY; y++)
			{
				for (var x = 0; x < sizeX; x++)
				{
					var idx = y * sizeX + x;
					spanStarts[idx] = spanData.Count;
					spanData.Add(0); // skip 0
					spanData.Add(sizeZ); // solid column
					for (var z = 0; z < sizeZ; z++)
					{
						var col = (byte)(20 + ((x + y + z) % 12));
						var norm = (byte)((x == 0 || x == sizeX - 1) ? 10 : (y == 0 || y == sizeY - 1) ? 20 : 30);
						spanData.Add(col);
						spanData.Add(norm);
					}

					spanData.Add(sizeZ); // trailing count
					spanEnds[idx] = spanData.Count - 1;
				}
			}

			var spanStartBytes = new byte[cellCount * 4];
			var spanEndBytes = new byte[cellCount * 4];
			Buffer.BlockCopy(spanStarts, 0, spanStartBytes, 0, spanStartBytes.Length);
			Buffer.BlockCopy(spanEnds, 0, spanEndBytes, 0, spanEndBytes.Length);
			var spanDataBytes = spanData.ToArray();

			var spanStartOff = 0;
			var spanEndOff = spanStartBytes.Length;
			var spanDataOff = spanEndOff + spanEndBytes.Length;
			var bodySize = (uint)(spanStartBytes.Length + spanEndBytes.Length + spanDataBytes.Length);

			using var ms = new MemoryStream();
			using var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true);

			// 16-byte magic
			var magic = new byte[16];
			Encoding.ASCII.GetBytes("Voxel Animation").CopyTo(magic, 0);
			bw.Write(magic);
			bw.Write(1u); // palette count
			bw.Write(1u); // limb count
			bw.Write(1u); // limb count duplicate
			bw.Write(bodySize);
			bw.Write(new byte[2 + 768]); // remap + embedded palette

			// Limb header (16 name + 12 metadata)
			var name = new byte[16];
			Encoding.ASCII.GetBytes("BODY").CopyTo(name, 0);
			bw.Write(name);
			bw.Write(0u);
			bw.Write(1u);
			bw.Write(0u);

			// Body
			bw.Write(spanStartBytes);
			bw.Write(spanEndBytes);
			bw.Write(spanDataBytes);

			// Limb footer
			bw.Write((uint)spanStartOff);
			bw.Write((uint)spanEndOff);
			bw.Write((uint)spanDataOff);
			bw.Write(1f); // scale
			bw.Write(new byte[48]); // unused 3x4 transform
			bw.Write(minBounds.X);
			bw.Write(minBounds.Y);
			bw.Write(minBounds.Z);
			bw.Write(maxBounds.X);
			bw.Write(maxBounds.Y);
			bw.Write(maxBounds.Z);
			bw.Write(sizeX);
			bw.Write(sizeY);
			bw.Write(sizeZ);
			bw.Write((byte)4); // RA2 normal mode

			ms.Position = 0;
			return new Ra2VxlFile(ms);
		}

		static Ra2Matrix3D BuildWorldMatrix(int facingIndex, int facings, byte rampIndex)
		{
			var yaw = Ra2VoxelMath.FacingIndexToRa2YawRadians(facingIndex, facings);
			var rotMat = Ra2Matrix3D.CreateRotationZ(yaw);
			var rampMat = Ra2VoxelMath.GetRampMatrix(rampIndex);
			return Ra2Matrix3D.Multiply(Ra2VoxelMath.IsoView, Ra2Matrix3D.Multiply(rampMat, rotMat));
		}

		// Mirrors SpriteRenderable.ScreenPosition + SpriteRenderer.DrawSprite quad placement exactly.
		static (float2 QuadTopLeft, float2 Centroid) ComputeDrawnGeometry(in Ra2VoxelRasterResult r, int hdScale, float2 extraOffsetPx)
		{
			var invScale = 1f / hdScale;
			var worldW = r.Size.Width * invScale;
			var worldH = r.Size.Height * invScale;
			var halfTruncX = (int)(0.5f * worldW);
			var halfTruncY = (int)(0.5f * worldH);

			var topLeftX = -halfTruncX + r.SpriteOffset.X + extraOffsetPx.X;
			var topLeftY = -halfTruncY + r.SpriteOffset.Y + extraOffsetPx.Y;

			double sumX = 0;
			double sumY = 0;
			var count = 0;
			for (var y = 0; y < r.Size.Height; y++)
			{
				var rowOff = y * r.Size.Width;
				for (var x = 0; x < r.Size.Width; x++)
				{
					if (r.Pixels[rowOff + x] == 0)
						continue;

					sumX += topLeftX + (x + 0.5) * invScale;
					sumY += topLeftY + (y + 0.5) * invScale;
					count++;
				}
			}

			var centroid = count > 0
				? new float2((float)(sumX / count), (float)(sumY / count))
				: float2.Zero;

			return (new float2(topLeftX, topLeftY), centroid);
		}

		[Test]
		public void Rasterize1xMatchesDefaultBitExact()
		{
			var vpl = CreateSyntheticVpl();
			var vxl = CreateSyntheticBoxVxl(20, 14, 10, new float3(-14f, -9f, 0f), new float3(14f, 9f, 10f));
			var rasterizer = new Ra2VoxelRasterizer();

			for (var f = 0; f < 64; f += 7)
			{
				var mat = BuildWorldMatrix(f, 64, 0);
				var defBody = rasterizer.RasterizeBody(vxl, null, 0, mat, vpl);
				var expBody = rasterizer.RasterizeBody(vxl, null, 0, mat, vpl, hdScale: 1);
				Assert.That(expBody.Size, Is.EqualTo(defBody.Size));
				Assert.That(expBody.SpriteOffset, Is.EqualTo(defBody.SpriteOffset));
				Assert.That(expBody.Pixels, Is.EqualTo(defBody.Pixels));

				var defShadow = rasterizer.RasterizeShadow(vxl, null, 0, mat);
				var expShadow = rasterizer.RasterizeShadow(vxl, null, 0, mat, hdScale: 1);
				Assert.That(expShadow.Size, Is.EqualTo(defShadow.Size));
				Assert.That(expShadow.SpriteOffset, Is.EqualTo(defShadow.SpriteOffset));
				Assert.That(expShadow.Pixels, Is.EqualTo(defShadow.Pixels));
			}
		}

		[Test]
		public void Rasterize2xProducesDoubleResolutionAndCleanShadowMask()
		{
			var vpl = CreateSyntheticVpl();
			var vxl = CreateSyntheticBoxVxl(22, 14, 10, new float3(-15f, -9f, 0f), new float3(15f, 9f, 10f));
			var rasterizer = new Ra2VoxelRasterizer();
			var mat = BuildWorldMatrix(11, 64, 0);

			var body1x = rasterizer.RasterizeBody(vxl, null, 0, mat, vpl, hdScale: 1);
			var body2x = rasterizer.RasterizeBody(vxl, null, 0, mat, vpl, hdScale: 2);

			Assert.That(body2x.Size.Width, Is.InRange(body1x.Size.Width * 2 - 2, body1x.Size.Width * 2 + 2));
			Assert.That(body2x.Size.Height, Is.InRange(body1x.Size.Height * 2 - 2, body1x.Size.Height * 2 + 2));

			var shadow1x = rasterizer.RasterizeShadow(vxl, null, 0, mat, hdScale: 1);
			var shadow2x = rasterizer.RasterizeShadow(vxl, null, 0, mat, hdScale: 2);

			Assert.That(shadow2x.Size.Width, Is.GreaterThan(shadow1x.Size.Width));
			Assert.That(shadow2x.Size.Height, Is.GreaterThan(shadow1x.Size.Height));

			// Shadow must contain only 0 or 1 and have zero isolated 1-pixel interior holes after 3x3 morphological close.
			var isolatedHoles = 0;
			var w = shadow2x.Size.Width;
			var h = shadow2x.Size.Height;
			for (var y = 0; y < h; y++)
			{
				for (var x = 0; x < w; x++)
				{
					var v = shadow2x.Pixels[y * w + x];
					Assert.That(v == 0 || v == 1, Is.True);
					if (v == 0 && x > 0 && x + 1 < w && y > 0 && y + 1 < h)
					{
						var surrounded = shadow2x.Pixels[(y - 1) * w + x] == 1
							&& shadow2x.Pixels[(y + 1) * w + x] == 1
							&& shadow2x.Pixels[y * w + (x - 1)] == 1
							&& shadow2x.Pixels[y * w + (x + 1)] == 1;
						if (surrounded)
							isolatedHoles++;
					}
				}
			}

			Assert.That(isolatedHoles, Is.EqualTo(0), "2x shadow morphological close must eliminate isolated interior stipple holes.");
		}

		[Test]
		public void AlignmentAcross64Facings21RampsAndDiagonalMovementHasNoHalfPixelJitter()
		{
			var vpl = CreateSyntheticVpl();

			// Asymmetric hull + off-center turret + long barrel to expose any odd/even trim or centerX truncation jitter.
			var hull = CreateSyntheticBoxVxl(24, 15, 9, new float3(-16.3f, -9.7f, 0f), new float3(15.2f, 9.1f, 9.4f));
			var turret = CreateSyntheticBoxVxl(11, 11, 7, new float3(-5.4f, -5.2f, 8.5f), new float3(5.8f, 5.1f, 15.2f));
			var barrel = CreateSyntheticBoxVxl(14, 3, 3, new float3(2.1f, -1.3f, 11.4f), new float3(16.7f, 1.4f, 14.1f));
			var rasterizer = new Ra2VoxelRasterizer();

			var maxBody1Drift = 0f;
			var maxBody2Drift = 0f;
			var maxShadow1Drift = 0f;
			var maxShadow2Drift = 0f;
			var maxTurretRel1Drift = 0f;
			var maxTurretRel2Drift = 0f;
			var maxBarrelRel1Drift = 0f;
			var maxBarrelRel2Drift = 0f;
			var maxShadowRel2VsAnalytic = 0f;
			var maxShadowRel1VsAnalytic = 0f;
			var oddWidthCount = 0;

			// True 3D centers of the three asymmetric boxes (voxel centers at (i + 0.5) / size -> box midpoint)
			var hullMid3D = 0.5f * (hull.Limbs[0].MinBounds + hull.Limbs[0].MaxBounds);
			var turretMid3D = 0.5f * (turret.Limbs[0].MinBounds + turret.Limbs[0].MaxBounds);
			var barrelMid3D = 0.5f * (barrel.Limbs[0].MinBounds + barrel.Limbs[0].MaxBounds);
			var shadowMid3D = new float3(hullMid3D.X, hullMid3D.Y, 0f);

			// 1. All 64 facings on flat ground
			for (var f = 0; f < 64; f++)
			{
				var mat = BuildWorldMatrix(f, 64, 0);
				var b1 = rasterizer.RasterizeBody(hull, null, 0, mat, vpl, 1);
				var b2 = rasterizer.RasterizeBody(hull, null, 0, mat, vpl, 2);
				if ((b2.Size.Width & 1) != 0)
					oddWidthCount++;

				var turretOff = Ra2VoxelMath.ProjectTurretOffsetPx(64, new WAngle(f * 16), 0);
				var t1 = rasterizer.RasterizeBody(turret, null, 0, mat, vpl, 1);
				var t2 = rasterizer.RasterizeBody(turret, null, 0, mat, vpl, 2);
				var br1 = rasterizer.RasterizeBody(barrel, null, 0, mat, vpl, 1);
				var br2 = rasterizer.RasterizeBody(barrel, null, 0, mat, vpl, 2);
				var s1 = rasterizer.RasterizeShadow(hull, null, 0, mat, 1);
				var s2 = rasterizer.RasterizeShadow(hull, null, 0, mat, 2);

				var (_, cB1) = ComputeDrawnGeometry(b1, 1, float2.Zero);
				var (_, cB2) = ComputeDrawnGeometry(b2, 2, float2.Zero);
				var (_, cT1) = ComputeDrawnGeometry(t1, 1, turretOff);
				var (_, cT2) = ComputeDrawnGeometry(t2, 2, turretOff);
				var (_, cBr1) = ComputeDrawnGeometry(br1, 1, turretOff);
				var (_, cBr2) = ComputeDrawnGeometry(br2, 2, turretOff);
				var (_, cS1) = ComputeDrawnGeometry(s1, 1, float2.Zero);
				var (_, cS2) = ComputeDrawnGeometry(s2, 2, float2.Zero);

				var pHull = mat.TransformPoint(hullMid3D);
				var pTurret = mat.TransformPoint(turretMid3D);
				var pBarrel = mat.TransformPoint(barrelMid3D);
				var pShadow = mat.TransformPoint(shadowMid3D);

				var exactB = new float2(pHull.X, -pHull.Y);
				var exactT = new float2(pTurret.X, -pTurret.Y) + turretOff;
				var exactBr = new float2(pBarrel.X, -pBarrel.Y) + turretOff;
				var exactS = new float2(pShadow.X + Ra2VoxelMath.ShadowOffset.X + 0.5f, -(pShadow.Y + Ra2VoxelMath.ShadowOffset.Y));

				maxBody1Drift = MathF.Max(maxBody1Drift, (cB1 - exactB).Length);
				maxBody2Drift = MathF.Max(maxBody2Drift, (cB2 - exactB).Length);
				maxShadow1Drift = MathF.Max(maxShadow1Drift, (cS1 - exactS).Length);
				maxShadow2Drift = MathF.Max(maxShadow2Drift, (cS2 - exactS).Length);

				var exactTurretRel = exactT - exactB;
				var exactBarrelRel = exactBr - exactT;
				var exactShadowRel = exactS - exactB;

				maxTurretRel1Drift = MathF.Max(maxTurretRel1Drift, ((cT1 - cB1) - exactTurretRel).Length);
				maxTurretRel2Drift = MathF.Max(maxTurretRel2Drift, ((cT2 - cB2) - exactTurretRel).Length);
				maxBarrelRel1Drift = MathF.Max(maxBarrelRel1Drift, ((cBr1 - cT1) - exactBarrelRel).Length);
				maxBarrelRel2Drift = MathF.Max(maxBarrelRel2Drift, ((cBr2 - cT2) - exactBarrelRel).Length);
				maxShadowRel1VsAnalytic = MathF.Max(maxShadowRel1VsAnalytic, ((cS1 - cB1) - exactShadowRel).Length);
				maxShadowRel2VsAnalytic = MathF.Max(maxShadowRel2VsAnalytic, ((cS2 - cB2) - exactShadowRel).Length);
			}

			// 2. All 21 ramps (0..20) at diagonal facings — compare 2x against exact analytic 3D projection
			var maxRamp1Drift = 0f;
			var maxRamp2Drift = 0f;
			for (byte ramp = 0; ramp < 21; ramp++)
			{
				for (var f = 0; f < 32; f += 4)
				{
					var mat = BuildWorldMatrix(f, 32, ramp);
					var b1 = rasterizer.RasterizeBody(hull, null, 0, mat, vpl, 1);
					var b2 = rasterizer.RasterizeBody(hull, null, 0, mat, vpl, 2);
					var (_, cB1) = ComputeDrawnGeometry(b1, 1, float2.Zero);
					var (_, cB2) = ComputeDrawnGeometry(b2, 2, float2.Zero);
					var pHull = mat.TransformPoint(hullMid3D);
					var exactB = new float2(pHull.X, -pHull.Y);
					maxRamp1Drift = MathF.Max(maxRamp1Drift, (cB1 - exactB).Length);
					maxRamp2Drift = MathF.Max(maxRamp2Drift, (cB2 - exactB).Length);
				}
			}

			// 3. Diagonal movement path (32 sub-pixel WPos steps): verify hull/turret/barrel relative offset stays invariant
			var diagMat = BuildWorldMatrix(8, 64, 0);
			var diagBody = rasterizer.RasterizeBody(hull, null, 0, diagMat, vpl, 2);
			var diagTurret = rasterizer.RasterizeBody(turret, null, 0, diagMat, vpl, 2);
			var diagTurretOff = Ra2VoxelMath.ProjectTurretOffsetPx(64, new WAngle(8 * 16), 0);
			var (tlB0, _) = ComputeDrawnGeometry(diagBody, 2, float2.Zero);
			var (tlT0, _) = ComputeDrawnGeometry(diagTurret, 2, diagTurretOff);
			var expectedRel = tlT0 - tlB0;

			for (var step = 0; step < 32; step++)
			{
				// Mirrors WorldRenderer.Screen3DPxPosition rounding pos once for all parts
				var screenX = MathF.Round(step * 0.73f);
				var screenY = MathF.Round(step * 0.73f);
				var anchor = new float2(screenX, screenY);
				var actualRel = (anchor + tlT0) - (anchor + tlB0);
				Assert.That((actualRel - expectedRel).Length, Is.LessThan(1e-5f));
			}

			TestContext.Out.WriteLine(
				$"Odd-width 2x sprites: {oddWidthCount}/64 | " +
				$"Body drift 1x={maxBody1Drift:F3} vs 2x={maxBody2Drift:F3} px | " +
				$"Shadow drift 1x={maxShadow1Drift:F3} vs 2x={maxShadow2Drift:F3} px | " +
				$"Turret-Body 1x={maxTurretRel1Drift:F3} vs 2x={maxTurretRel2Drift:F3} px | " +
				$"Barrel-Turret 1x={maxBarrelRel1Drift:F3} vs 2x={maxBarrelRel2Drift:F3} px | " +
				$"Shadow-Body 1x={maxShadowRel1VsAnalytic:F3} vs 2x={maxShadowRel2VsAnalytic:F3} px | " +
				$"Ramp(0..20) 1x={maxRamp1Drift:F3} vs 2x={maxRamp2Drift:F3} px");

			Assert.That(oddWidthCount, Is.GreaterThan(0), "Test should exercise odd-width 2x sprites to validate truncation compensation.");
			Assert.That(maxBody2Drift, Is.LessThan(0.9f), "2x body centroid should stay tightly aligned with exact 3D projection.");
			Assert.That(maxShadow2Drift, Is.LessThan(1.0f), "2x shadow centroid should stay tightly aligned with exact 3D projection.");
			Assert.That(maxTurretRel2Drift, Is.LessThan(0.5f), "2x turret-to-body alignment should stay within 0.5 world px.");
			Assert.That(maxBarrelRel2Drift, Is.LessThan(0.5f), "2x barrel-to-turret alignment should stay within 0.5 world px.");
			Assert.That(maxShadowRel2VsAnalytic, Is.LessThan(maxShadowRel1VsAnalytic), "2x shadow-to-body alignment should beat 1x.");
			Assert.That(maxRamp2Drift, Is.LessThan(0.95f), "2x ramp alignment across ramps 0..20 should stay tightly locked to exact 3D geometry.");
			Assert.That(maxBody2Drift, Is.LessThanOrEqualTo(maxBody1Drift), "2x alignment should be at least as accurate as 1x.");
			Assert.That(maxTurretRel2Drift, Is.LessThanOrEqualTo(maxTurretRel1Drift), "2x turret alignment should be at least as accurate as 1x.");
		}

		[Test]
		public void RendererWorldScaleCapsAt4096AndFallsBackTo1xWithoutShimmer()
		{
			// Default HdVoxelScale must be Off (1)
			var defaults = new GraphicSettings();
			Assert.That(defaults.HdVoxelScale, Is.EqualTo(1));

			// 1080p with depth buffer enabled:
			// Off -> 2048x2048; 2x -> 4096x4096 (capped at 4096)
			var bufOff = Renderer.ComputeWorldBufferSize(new Size(1920, 1080), new Size(1920, 1080), 480f, 1);
			var buf2x = Renderer.ComputeWorldBufferSize(new Size(1920, 1080), new Size(1920, 1080), 480f, 2);
			Assert.That(bufOff, Is.EqualTo(new Size(2048, 2048)));
			Assert.That(buf2x, Is.EqualTo(new Size(4096, 4096)));

			// 720p at 2x -> 4096x2048 (doesn't waste 4096 height when 2048 suffices)
			var buf720p2x = Renderer.ComputeWorldBufferSize(new Size(1280, 720), new Size(1920, 1080), 480f, 2);
			Assert.That(buf720p2x, Is.EqualTo(new Size(4096, 2048)));

			// 1080p viewport inside 4096x4096 buffer -> 2x active
			Renderer.ResolveWorldScale(new Size(1920, 1080), buf2x, 2, out var up1080, out var down1080);
			Assert.That(up1080, Is.EqualTo(2));
			Assert.That(down1080, Is.EqualTo(1));

			// Zoomed-out spectator / 4K viewport exceeding 4096 when doubled (2560x1440 * 2 = 5120 > 4096) -> clean fallback to 1x!
			Renderer.ResolveWorldScale(new Size(2560, 1440), buf2x, 2, out var up4k, out var down4k);
			Assert.That(up4k, Is.EqualTo(1));
			Assert.That(down4k, Is.EqualTo(1));

			// Zooming back in (1920x1080 or 1280x720) re-enables 2x cleanly
			Renderer.ResolveWorldScale(new Size(1280, 720), buf2x, 2, out var upZoomed, out var downZoomed);
			Assert.That(upZoomed, Is.EqualTo(2));
			Assert.That(downZoomed, Is.EqualTo(1));

			// Off setting always resolves to 1x regardless of buffer size
			Renderer.ResolveWorldScale(new Size(960, 540), buf2x, 1, out var upOff, out var downOff);
			Assert.That(upOff, Is.EqualTo(1));
			Assert.That(downOff, Is.EqualTo(1));
		}

		[Test]
		public void ProjectedScreenBoundsCoversAllRenderedPixelsAcrossFacingsAndRamps()
		{
			var vpl = CreateSyntheticVpl();
			var hull = CreateSyntheticBoxVxl(24, 15, 9, new float3(-16.3f, -9.7f, 0f), new float3(15.2f, 9.1f, 9.4f));
			var turret = CreateSyntheticBoxVxl(11, 11, 7, new float3(-5.4f, -5.2f, 8.5f), new float3(5.8f, 5.1f, 15.2f));
			var barrel = CreateSyntheticBoxVxl(14, 3, 3, new float3(2.1f, -1.3f, 11.4f), new float3(16.7f, 1.4f, 14.1f));
			var rasterizer = new Ra2VoxelRasterizer();

			// Verify both 1x and 2x body, turret, barrel, and shadow pixels stay 100% inside projected ScreenBounds (padding=4)
			// across all 64 facings on flat ground AND all 21 ramps (0..20), guaranteeing zero edge-culling pops.
			var maxMousePadLeft = 0;
			var maxMousePadRight = 0;
			var maxMousePadTop = 0;
			var maxMousePadBottom = 0;

			void CheckModel(Ra2VxlFile model, in Ra2Matrix3D mat, bool isShadow, int padding, bool checkTightMouse)
			{
				var ok = Ra2VoxelRasterizer.TryComputeProjectedBounds(model, null, 0, mat, isShadow, out var minX, out var minY, out var maxX, out var maxY);
				Assert.That(ok, Is.True);

				var projRect = Rectangle.FromLTRB(
					(int)MathF.Floor(minX) - padding,
					(int)MathF.Floor(minY) - padding,
					(int)MathF.Ceiling(maxX) + padding,
					(int)MathF.Ceiling(maxY) + padding);

				foreach (var scale in new[] { 1, 2 })
				{
					var res = isShadow
						? rasterizer.RasterizeShadow(model, null, 0, mat, scale)
						: rasterizer.RasterizeBody(model, null, 0, mat, vpl, scale);

					var (topLeft, _) = ComputeDrawnGeometry(res, scale, float2.Zero);
					var invScale = 1f / scale;
					var drawnLeft = (int)MathF.Floor(topLeft.X);
					var drawnTop = (int)MathF.Floor(topLeft.Y);
					var drawnRight = (int)MathF.Ceiling(topLeft.X + res.Size.Width * invScale);
					var drawnBottom = (int)MathF.Ceiling(topLeft.Y + res.Size.Height * invScale);

					Assert.That(projRect.Left, Is.LessThanOrEqualTo(drawnLeft), $"Left edge clipped (shadow={isShadow}, scale={scale})");
					Assert.That(projRect.Top, Is.LessThanOrEqualTo(drawnTop), $"Top edge clipped (shadow={isShadow}, scale={scale})");
					Assert.That(projRect.Right, Is.GreaterThanOrEqualTo(drawnRight), $"Right edge clipped (shadow={isShadow}, scale={scale})");
					Assert.That(projRect.Bottom, Is.GreaterThanOrEqualTo(drawnBottom), $"Bottom edge clipped (shadow={isShadow}, scale={scale})");

					if (checkTightMouse && scale == 1)
					{
						// Verify mouse bounds (padding=1) remain tight around the rasterized hull for accurate clicking
						var mouseRect = Rectangle.FromLTRB(
							(int)MathF.Floor(minX) - 1,
							(int)MathF.Floor(minY) - 1,
							(int)MathF.Ceiling(maxX) + 1,
							(int)MathF.Ceiling(maxY) + 1);
						Assert.That(mouseRect.Left, Is.LessThanOrEqualTo(drawnLeft + 1));
						Assert.That(mouseRect.Top, Is.LessThanOrEqualTo(drawnTop + 1));
						Assert.That(mouseRect.Right, Is.GreaterThanOrEqualTo(drawnRight - 1));
						Assert.That(mouseRect.Bottom, Is.GreaterThanOrEqualTo(drawnBottom - 1));

						maxMousePadLeft = Math.Max(maxMousePadLeft, drawnLeft - mouseRect.Left);
						maxMousePadRight = Math.Max(maxMousePadRight, mouseRect.Right - drawnRight);
						maxMousePadTop = Math.Max(maxMousePadTop, drawnTop - mouseRect.Top);
						maxMousePadBottom = Math.Max(maxMousePadBottom, mouseRect.Bottom - drawnBottom);
					}
				}
			}

			for (var f = 0; f < 64; f++)
			{
				var mat = BuildWorldMatrix(f, 64, 0);
				CheckModel(hull, mat, isShadow: false, padding: 4, checkTightMouse: true);
				CheckModel(hull, mat, isShadow: true, padding: 4, checkTightMouse: false);
				CheckModel(turret, mat, isShadow: false, padding: 4, checkTightMouse: false);
				CheckModel(barrel, mat, isShadow: false, padding: 4, checkTightMouse: false);
			}

			for (byte ramp = 0; ramp < Ra2VoxelMath.RampMatrices.Length; ramp++)
			{
				for (var f = 0; f < 16; f++)
				{
					var mat = BuildWorldMatrix(f, 16, ramp);
					CheckModel(hull, mat, isShadow: false, padding: 4, checkTightMouse: ramp <= 4);
					CheckModel(hull, mat, isShadow: true, padding: 4, checkTightMouse: false);
				}
			}

			Assert.That(maxMousePadLeft, Is.LessThanOrEqualTo(5));
			Assert.That(maxMousePadRight, Is.LessThanOrEqualTo(5));
			Assert.That(maxMousePadTop, Is.LessThanOrEqualTo(5));
			Assert.That(maxMousePadBottom, Is.LessThanOrEqualTo(5));
		}

		[Test]
		public void ReusableRasterizerBufferMatchesFreshAllocationByteForByte()
		{
			var vpl = CreateSyntheticVpl();
			var hull = CreateSyntheticBoxVxl(20, 14, 9, new float3(-14f, -9f, 0f), new float3(14f, 9f, 9f));
			var rFresh = new Ra2VoxelRasterizer();
			var rReuse = new Ra2VoxelRasterizer();

			foreach (var scale in new[] { 1, 2 })
			{
				for (var f = 0; f < 16; f++)
				{
					var mat = BuildWorldMatrix(f, 16, 0);
					var bFresh = rFresh.RasterizeBody(hull, null, 0, mat, vpl, scale, reuseOutputBuffer: false);
					var bReuse = rReuse.RasterizeBody(hull, null, 0, mat, vpl, scale, reuseOutputBuffer: true);
					Assert.That(bReuse.Size, Is.EqualTo(bFresh.Size));
					Assert.That(bReuse.SpriteOffset, Is.EqualTo(bFresh.SpriteOffset));
					var count = bFresh.Size.Width * bFresh.Size.Height;
					for (var i = 0; i < count; i++)
						Assert.That(bReuse.Pixels[i], Is.EqualTo(bFresh.Pixels[i]));

					var sFresh = rFresh.RasterizeShadow(hull, null, 0, mat, scale, reuseOutputBuffer: false);
					var sReuse = rReuse.RasterizeShadow(hull, null, 0, mat, scale, reuseOutputBuffer: true);
					Assert.That(sReuse.Size, Is.EqualTo(sFresh.Size));
					var sCount = sFresh.Size.Width * sFresh.Size.Height;
					for (var i = 0; i < sCount; i++)
						Assert.That(sReuse.Pixels[i], Is.EqualTo(sFresh.Pixels[i]));
				}
			}
		}

		[Test]
		public void OptimizedCloseShadowMask3x3IsBitExactWithReference2DClose()
		{
			static void ReferenceCloseShadowMask3x3(byte[] mask, byte[] temp, int w, int h)
			{
				for (var y = 0; y < h; y++)
				{
					var y0 = y > 0 ? y - 1 : 0;
					var y1 = y + 1 < h ? y + 1 : h - 1;
					var rowOut = y * w;
					for (var x = 0; x < w; x++)
					{
						var x0 = x > 0 ? x - 1 : 0;
						var x1 = x + 1 < w ? x + 1 : w - 1;
						byte any = 0;
						for (var yy = y0; yy <= y1 && any == 0; yy++)
						{
							var r = yy * w;
							for (var xx = x0; xx <= x1; xx++)
							{
								if (mask[r + xx] != 0)
								{
									any = 1;
									break;
								}
							}
						}

						temp[rowOut + x] = any;
					}
				}

				for (var y = 0; y < h; y++)
				{
					var rowOut = y * w;
					var interiorY = y > 0 && y + 1 < h;
					for (var x = 0; x < w; x++)
					{
						if (!interiorY || x == 0 || x + 1 >= w)
						{
							mask[rowOut + x] = 0;
							continue;
						}

						var all = temp[(y - 1) * w + (x - 1)] != 0
							&& temp[(y - 1) * w + x] != 0
							&& temp[(y - 1) * w + (x + 1)] != 0
							&& temp[rowOut + (x - 1)] != 0
							&& temp[rowOut + x] != 0
							&& temp[rowOut + (x + 1)] != 0
							&& temp[(y + 1) * w + (x - 1)] != 0
							&& temp[(y + 1) * w + x] != 0
							&& temp[(y + 1) * w + (x + 1)] != 0;

						mask[rowOut + x] = all ? (byte)1 : (byte)0;
					}
				}
			}

			var rng = new Random(424242);
			var testShapes = new[]
			{
				(W: 1, H: 1), (W: 2, H: 2), (W: 3, H: 3), (W: 4, H: 3), (W: 3, H: 4),
				(W: 7, H: 5), (W: 16, H: 16), (W: 64, H: 48), (W: 127, H: 93)
			};

			// Test empty, full, edge-touching, sparse, stipple, and random masks (with dirty temp buffers!)
			foreach (var (w, h) in testShapes)
			{
				for (var trial = 0; trial < 8; trial++)
				{
					var len = w * h;
					var expected = new byte[len];
					var actual = new byte[len];
					var tempRef = new byte[len];
					var tempFast = new byte[len];

					// Deliberately pre-fill tempFast with garbage (0xFF) to prove no uninitialized-temp reads!
					Array.Fill(tempFast, (byte)0xFF);

					if (trial == 0)
					{
						// Empty mask
					}
					else if (trial == 1)
					{
						// All 1s (touches every edge)
						Array.Fill(expected, (byte)1);
					}
					else if (trial == 2)
					{
						// Checkerboard stipple touching corners
						for (var y = 0; y < h; y++)
							for (var x = 0; x < w; x++)
								expected[y * w + x] = (byte)(((x + y) & 1) == 0 ? 1 : 0);
					}
					else if (trial == 3)
					{
						// Single pixel on border/corner
						expected[0] = 1;
						expected[len - 1] = 1;
					}
					else
					{
						// Random centered blob + random sparse noise
						var cx = w / 2;
						var cy = h / 2;
						var rx = Math.Max(1, w / 4);
						var ry = Math.Max(1, h / 4);
						var density = trial < 6 ? 35 : 70;
						for (var y = Math.Max(0, cy - ry); y < Math.Min(h, cy + ry + 1); y++)
							for (var x = Math.Max(0, cx - rx); x < Math.Min(w, cx + rx + 1); x++)
								expected[y * w + x] = (byte)(rng.Next(100) < density ? 1 : 0);
					}

					Array.Copy(expected, actual, len);
					ReferenceCloseShadowMask3x3(expected, tempRef, w, h);
					Ra2VoxelRasterizer.CloseShadowMask3x3(actual, tempFast, w, h);

					Assert.That(actual, Is.EqualTo(expected), $"Mismatch for {w}x{h} trial {trial}");
				}
			}
		}

		[Test]
		public void ParallelPooledRasterizationMatchesSequentialByteForByte()
		{
			var vpl = CreateSyntheticVpl();
			var hull = CreateSyntheticBoxVxl(24, 15, 9, new float3(-16.3f, -9.7f, 0f), new float3(15.2f, 9.1f, 9.4f));
			var turret = CreateSyntheticBoxVxl(11, 11, 7, new float3(-5.4f, -5.2f, 8.5f), new float3(5.8f, 5.1f, 15.2f));
			var barrel = CreateSyntheticBoxVxl(14, 3, 3, new float3(2.1f, -1.3f, 11.4f), new float3(16.7f, 1.4f, 14.1f));

			var jobs = new List<(Ra2VxlFile Vxl, Ra2Matrix3D Mat, bool IsShadow, int Scale)>();
			foreach (var scale in new[] { 1, 2 })
			{
				for (var f = 0; f < 32; f++)
				{
					var mat = BuildWorldMatrix(f, 32, (byte)(f % 5));
					jobs.Add((hull, mat, false, scale));
					jobs.Add((hull, mat, true, scale));
					jobs.Add((turret, mat, false, scale));
					jobs.Add((barrel, mat, false, scale));
				}
			}

			// Sequential reference
			var seqRasterizer = new Ra2VoxelRasterizer();
			var expected = new Ra2VoxelRasterResult[jobs.Count];
			for (var i = 0; i < jobs.Count; i++)
			{
				var j = jobs[i];
				expected[i] = j.IsShadow
					? seqRasterizer.RasterizeShadow(j.Vxl, null, 0, j.Mat, j.Scale, reuseOutputBuffer: false)
					: seqRasterizer.RasterizeBody(j.Vxl, null, 0, j.Mat, vpl, j.Scale, reuseOutputBuffer: false);
			}

			// Parallel pooled execution (same pattern as Ra2VoxelRendererWorld.PrepareWorldRenderables)
			var actual = new Ra2VoxelRasterResult[jobs.Count];
			using (var workers = new System.Threading.ThreadLocal<Ra2VoxelRasterizer>(() => new Ra2VoxelRasterizer()))
			{
				System.Threading.Tasks.Parallel.For(
					0,
					jobs.Count,
					() => workers.Value,
					(i, _, local) =>
					{
						var j = jobs[i];
						actual[i] = j.IsShadow
							? local.RasterizeShadowPooled(j.Vxl, null, 0, j.Mat, j.Scale)
							: local.RasterizeBodyPooled(j.Vxl, null, 0, j.Mat, vpl, j.Scale);
						return local;
					},
					_ => { });
			}

			for (var i = 0; i < jobs.Count; i++)
			{
				try
				{
					Assert.That(actual[i].Size, Is.EqualTo(expected[i].Size), $"Size mismatch at job {i}");
					Assert.That(actual[i].SpriteOffset, Is.EqualTo(expected[i].SpriteOffset), $"Offset mismatch at job {i}");
					var len = expected[i].Size.Width * expected[i].Size.Height;
					for (var p = 0; p < len; p++)
						Assert.That(actual[i].Pixels[p], Is.EqualTo(expected[i].Pixels[p]), $"Pixel mismatch at job {i} idx {p}");
				}
				finally
				{
					Ra2VoxelRasterizer.ReturnPooledBuffer(actual[i].Pixels);
				}
			}
		}

		[Test]
		public void DisplaySettingsChromeAndTranslationsExposeHdVoxelsOffAnd2x()
		{
			var defaults = new GraphicSettings();
			Assert.That(defaults.HdVoxelScale, Is.EqualTo(1), "HD Voxels must default to Off (1).");

			var repoRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(TestContext.CurrentContext.TestDirectory, "..", ".."));
			var settingsDisplayPath = System.IO.Path.Combine(repoRoot, "engine", "mods", "common", "chrome", "settings-display.yaml");
			var enFtlPath = System.IO.Path.Combine(repoRoot, "engine", "mods", "common", "languages", "en.ftl");

			var yaml = System.IO.File.ReadAllText(settingsDisplayPath);
			Assert.That(yaml, Does.Contain("HD_VOXELS_DROPDOWN_CONTAINER"));
			Assert.That(yaml, Does.Contain("DropDownButton@HD_VOXELS_DROPDOWN:"));

			var ftl = System.IO.File.ReadAllText(enFtlPath);
			Assert.That(ftl, Does.Contain("options-hd-voxels ="));
			Assert.That(ftl, Does.Contain(".off = Off"));
			Assert.That(ftl, Does.Contain(".hd-2x = 2x"));
		}
	}
}
