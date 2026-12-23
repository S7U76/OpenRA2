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
using System.IO;
using System.Text;

namespace OpenRA.Mods.RA2.Graphics
{
	public readonly struct Ra2Matrix3D
	{
		public readonly float M00, M01, M02, M03;
		public readonly float M10, M11, M12, M13;
		public readonly float M20, M21, M22, M23;

		public static readonly Ra2Matrix3D Identity = new(
			1f, 0f, 0f, 0f,
			0f, 1f, 0f, 0f,
			0f, 0f, 1f, 0f);

		public Ra2Matrix3D(
			float m00, float m01, float m02, float m03,
			float m10, float m11, float m12, float m13,
			float m20, float m21, float m22, float m23)
		{
			M00 = m00; M01 = m01; M02 = m02; M03 = m03;
			M10 = m10; M11 = m11; M12 = m12; M13 = m13;
			M20 = m20; M21 = m21; M22 = m22; M23 = m23;
		}

		public static Ra2Matrix3D CreateRotationX(float radians)
		{
			var c = MathF.Cos(radians);
			var s = MathF.Sin(radians);
			return new Ra2Matrix3D(
				1f, 0f, 0f, 0f,
				0f, c, -s, 0f,
				0f, s, c, 0f);
		}

		public static Ra2Matrix3D CreateRotationY(float radians)
		{
			var c = MathF.Cos(radians);
			var s = MathF.Sin(radians);
			return new Ra2Matrix3D(
				c, 0f, s, 0f,
				0f, 1f, 0f, 0f,
				-s, 0f, c, 0f);
		}

		public static Ra2Matrix3D CreateRotationZ(float radians)
		{
			var c = MathF.Cos(radians);
			var s = MathF.Sin(radians);
			return new Ra2Matrix3D(
				c, -s, 0f, 0f,
				s, c, 0f, 0f,
				0f, 0f, 1f, 0f);
		}

		public static Ra2Matrix3D CreateTranslation(float x, float y, float z)
		{
			return new Ra2Matrix3D(
				1f, 0f, 0f, x,
				0f, 1f, 0f, y,
				0f, 0f, 1f, z);
		}

		public static Ra2Matrix3D CreateRampTilt(float axisZRadians, float tiltXRadians)
		{
			return Multiply(Multiply(CreateRotationZ(axisZRadians), CreateRotationX(tiltXRadians)), CreateRotationZ(-axisZRadians));
		}

		public static Ra2Matrix3D Multiply(in Ra2Matrix3D a, in Ra2Matrix3D b)
		{
			return new Ra2Matrix3D(
				a.M00 * b.M00 + a.M01 * b.M10 + a.M02 * b.M20,
				a.M00 * b.M01 + a.M01 * b.M11 + a.M02 * b.M21,
				a.M00 * b.M02 + a.M01 * b.M12 + a.M02 * b.M22,
				a.M00 * b.M03 + a.M01 * b.M13 + a.M02 * b.M23 + a.M03,

				a.M10 * b.M00 + a.M11 * b.M10 + a.M12 * b.M20,
				a.M10 * b.M01 + a.M11 * b.M11 + a.M12 * b.M21,
				a.M10 * b.M02 + a.M11 * b.M12 + a.M12 * b.M22,
				a.M10 * b.M03 + a.M11 * b.M13 + a.M12 * b.M23 + a.M13,

				a.M20 * b.M00 + a.M21 * b.M10 + a.M22 * b.M20,
				a.M20 * b.M01 + a.M21 * b.M11 + a.M22 * b.M21,
				a.M20 * b.M02 + a.M21 * b.M12 + a.M22 * b.M22,
				a.M20 * b.M03 + a.M21 * b.M13 + a.M22 * b.M23 + a.M23);
		}

		public float3 TransformPoint(in float3 v)
		{
			return new float3(
				M00 * v.X + M01 * v.Y + M02 * v.Z + M03,
				M10 * v.X + M11 * v.Y + M12 * v.Z + M13,
				M20 * v.X + M21 * v.Y + M22 * v.Z + M23);
		}

		public float3 TransformVector(in float3 v)
		{
			return new float3(
				M00 * v.X + M01 * v.Y + M02 * v.Z,
				M10 * v.X + M11 * v.Y + M12 * v.Z,
				M20 * v.X + M21 * v.Y + M22 * v.Z);
		}

		public float3 InverseRotateVector(in float3 v)
		{
			return new float3(
				M00 * v.X + M10 * v.Y + M20 * v.Z,
				M01 * v.X + M11 * v.Y + M21 * v.Z,
				M02 * v.X + M12 * v.Y + M22 * v.Z);
		}
	}

	public static class Ra2VoxelMath
	{
		// Exact RA2 isometric view matrix: Rotate_X(-60 deg) * Rotate_Z(-45 deg)
		public static readonly Ra2Matrix3D IsoView = Ra2Matrix3D.Multiply(
			Ra2Matrix3D.CreateRotationX(-60f * MathF.PI / 180f),
			Ra2Matrix3D.CreateRotationZ(-45f * MathF.PI / 180f));

		// Exact RA2 screen-space directional light vector: Rotate_Y(0.785375) * (-0.707106, -0.707106, 0)
		public static readonly float3 LightVector = Ra2Matrix3D.CreateRotationY(0.785375f)
			.TransformVector(new float3(-0.707106f, -0.707106f, 0f));

		// Exact RA2 shadow offset: (-6.0 * LightVector.X, 0, 0)
		public static readonly float3 ShadowOffset = new(-6f * LightVector.X, 0f, 0f);

		// Exact RA2 pixels-per-lepton factor: 60 / sqrt(2 * 256^2)
		public static readonly float PixelsPerLepton = (float)(60.0 / Math.Sqrt(2.0 * 256.0 * 256.0));

		// Exact RA2 ramp matrices for OpenRA/RA2 ramp indices 0..20
		public static readonly Ra2Matrix3D[] RampMatrices = BuildRampMatrices();

		static Ra2Matrix3D[] BuildRampMatrices()
		{
			var diag = Math.Sqrt(2.0 * 256.0 * 256.0);
			var levelHeight = (int)(Math.Tan(30.0 * Math.PI / 180.0) * diag * 0.5); // 104 leptons
			var halfSlope = (float)Math.Atan(levelHeight / 256.0);
			var fullSlope = (float)Math.Atan((2.0 * levelHeight) / diag);

			const float Pi = MathF.PI;
			var ramps = new Ra2Matrix3D[21];
			ramps[0] = Ra2Matrix3D.Identity;

			// 1..4: Two adjacent corners raised by half a cell
			ramps[1] = Ra2Matrix3D.CreateRampTilt(1.5f * Pi, fullSlope);
			ramps[2] = Ra2Matrix3D.CreateRampTilt(Pi, fullSlope);
			ramps[3] = Ra2Matrix3D.CreateRampTilt(0.5f * Pi, fullSlope);
			ramps[4] = Ra2Matrix3D.CreateRampTilt(0f, fullSlope);

			// 5..8: Single corner raised by half a cell
			ramps[5] = Ra2Matrix3D.CreateRampTilt(1.25f * Pi, halfSlope);
			ramps[6] = Ra2Matrix3D.CreateRampTilt(0.75f * Pi, halfSlope);
			ramps[7] = Ra2Matrix3D.CreateRampTilt(0.25f * Pi, halfSlope);
			ramps[8] = Ra2Matrix3D.CreateRampTilt(1.75f * Pi, halfSlope);

			// 9..12: Three corners raised by half a cell
			ramps[9] = Ra2Matrix3D.CreateRampTilt(1.25f * Pi, halfSlope);
			ramps[10] = Ra2Matrix3D.CreateRampTilt(0.75f * Pi, halfSlope);
			ramps[11] = Ra2Matrix3D.CreateRampTilt(0.25f * Pi, halfSlope);
			ramps[12] = Ra2Matrix3D.CreateRampTilt(1.75f * Pi, halfSlope);

			// 13..16: Full-tile slope (far corner raised by full cell)
			ramps[13] = Ra2Matrix3D.CreateRampTilt(1.25f * Pi, fullSlope);
			ramps[14] = Ra2Matrix3D.CreateRampTilt(0.75f * Pi, fullSlope);
			ramps[15] = Ra2Matrix3D.CreateRampTilt(0.25f * Pi, fullSlope);
			ramps[16] = Ra2Matrix3D.CreateRampTilt(1.75f * Pi, fullSlope);

			// 17..20: Saddle tiles (flat in both RA2 and OpenRA)
			ramps[17] = Ra2Matrix3D.Identity;
			ramps[18] = Ra2Matrix3D.Identity;
			ramps[19] = Ra2Matrix3D.Identity;
			ramps[20] = Ra2Matrix3D.Identity;

			return ramps;
		}

		public static Ra2Matrix3D GetRampMatrix(byte rampIndex)
		{
			return rampIndex < RampMatrices.Length ? RampMatrices[rampIndex] : Ra2Matrix3D.Identity;
		}

		public static int QuantizeFacingIndex(WAngle openRaFacing, int facings)
		{
			var step = 1024f / facings;
			var idx = (int)MathF.Floor((openRaFacing.Angle + step * 0.5f) / step);
			idx %= facings;
			if (idx < 0)
				idx += facings;
			return idx;
		}

		// Maps OpenRA WAngle (0=N, 256=W, 512=S, 768=E, CCW) to RA2 Rotate_Z radians.
		public static float FacingIndexToRa2YawRadians(int facingIndex, int facings)
		{
			var openRaRad = facingIndex * (2f * MathF.PI / facings);
			return openRaRad + 0.75f * MathF.PI;
		}

		public static float OpenRaAngleToRa2YawRadians(WAngle openRaFacing)
		{
			var openRaRad = openRaFacing.Angle * (2f * MathF.PI / 1024f);
			return openRaRad + 0.75f * MathF.PI;
		}

		// Matches RA2 UnitClass barrel/turret draw order (q == 1 || q == 2 => barrel drawn over turret).
		public static bool DrawBarrelOverTurret(WAngle turretWorldFacing)
		{
			var ra2Raw16 = Traits.Ra2MathTables.ToRa2Facing16(turretWorldFacing);
			var quarter = (((ra2Raw16 >> 13) + 1) >> 1) & 3;
			return quarter == 1 || quarter == 2;
		}

		// Projects a local X turret offset (in RA2 leptons) into screen pixels.
		public static float2 ProjectTurretOffsetPx(int turretOffsetLeptons, WAngle hullFacing, byte rampIndex)
		{
			if (turretOffsetLeptons == 0)
				return float2.Zero;

			var offsetPx = turretOffsetLeptons * PixelsPerLepton;
			var yaw = OpenRaAngleToRa2YawRadians(hullFacing);
			var worldMat = Ra2Matrix3D.Multiply(IsoView, Ra2Matrix3D.Multiply(GetRampMatrix(rampIndex), Ra2Matrix3D.CreateRotationZ(yaw)));
			var p = worldMat.TransformVector(new float3(offsetPx, 0f, 0f));
			return new float2(p.X, -p.Y);
		}
	}

	public sealed class Ra2VplFile
	{
		// 32 shade rows x 256 palette indices = 8192 bytes
		public readonly byte[] Table;

		public Ra2VplFile(Stream stream)
		{
			using var br = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);
			// Header: 16 bytes (remapStart, remapEnd, sectionCount, unknown) + 768 bytes embedded palette
			stream.Position += 16 + 768;
			Table = br.ReadBytes(32 * 256);
			if (Table.Length != 32 * 256)
				throw new InvalidDataException($"Invalid voxels.vpl length: expected {32 * 256} shade bytes, got {Table.Length}.");
		}
	}

	public sealed class Ra2VxlLimb
	{
		public readonly string Name;
		public readonly byte SizeX;
		public readonly byte SizeY;
		public readonly byte SizeZ;
		public readonly byte NormalMode;
		public readonly float Scale;
		public readonly float3 MinBounds;
		public readonly float3 MaxBounds;
		public readonly float3[] Corners;
		public readonly int[] SpanStarts;
		public readonly byte[] SpanData;

		public Ra2VxlLimb(
			string name,
			byte sizeX, byte sizeY, byte sizeZ, byte normalMode,
			float scale, float3 minBounds, float3 maxBounds,
			int[] spanStarts, byte[] spanData)
		{
			Name = name;
			SizeX = sizeX;
			SizeY = sizeY;
			SizeZ = sizeZ;
			NormalMode = normalMode;
			Scale = scale;
			MinBounds = minBounds;
			MaxBounds = maxBounds;
			SpanStarts = spanStarts;
			SpanData = spanData;

			// Exact RA2 8-corner ordering
			var x0 = minBounds.X; var y0 = minBounds.Y; var z0 = minBounds.Z;
			var x1 = maxBounds.X; var y1 = maxBounds.Y; var z1 = maxBounds.Z;
			Corners = new[]
			{
				new float3(x1, y1, z0),
				new float3(x1, y0, z0),
				new float3(x0, y0, z0),
				new float3(x0, y1, z0),
				new float3(x1, y1, z1),
				new float3(x1, y0, z1),
				new float3(x0, y0, z1),
				new float3(x0, y1, z1),
			};
		}
	}

	public sealed class Ra2VxlFile
	{
		public readonly Ra2VxlLimb[] Limbs;

		public Ra2VxlFile(Stream stream)
		{
			using var br = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);
			var magic = Encoding.ASCII.GetString(br.ReadBytes(16));
			if (!magic.StartsWith("Voxel Animation", StringComparison.Ordinal))
				throw new InvalidDataException($"Invalid VXL header: '{magic}'.");

			br.ReadUInt32(); // palette count
			var limbCount = br.ReadUInt32();
			br.ReadUInt32(); // limb count duplicate
			var bodySize = br.ReadUInt32();
			stream.Position += 2 + 768; // remap indices + embedded palette

			var names = new string[limbCount];
			for (var i = 0; i < limbCount; i++)
			{
				var raw = br.ReadBytes(16);
				var nullIdx = Array.IndexOf(raw, (byte)0);
				names[i] = Encoding.ASCII.GetString(raw, 0, nullIdx >= 0 ? nullIdx : 16);
				stream.Position += 12; // limbIndex, unknown1, unknown2
			}

			var body = br.ReadBytes((int)bodySize);
			Limbs = new Ra2VxlLimb[limbCount];

			// Read all limb footers first so high-poly / multi-limb VXLs (>255 limbs supported via uint)
			// slice only their own span data instead of duplicating the entire remaining body per limb.
			var spanStartOffs = new int[limbCount];
			var spanEndOffs = new int[limbCount];
			var spanDataOffs = new int[limbCount];
			var scales = new float[limbCount];
			var minBoundsArr = new float3[limbCount];
			var maxBoundsArr = new float3[limbCount];
			var sizeXs = new byte[limbCount];
			var sizeYs = new byte[limbCount];
			var sizeZs = new byte[limbCount];
			var normalModes = new byte[limbCount];

			var allSectionOffsets = new int[limbCount * 3];
			for (var i = 0; i < limbCount; i++)
			{
				spanStartOffs[i] = (int)br.ReadUInt32();
				spanEndOffs[i] = (int)br.ReadUInt32();
				spanDataOffs[i] = (int)br.ReadUInt32();
				scales[i] = br.ReadSingle();
				stream.Position += 48; // 3x4 transform (unused by RA2 rasterizer; HVA provides per-frame matrix)
				minBoundsArr[i] = new float3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
				maxBoundsArr[i] = new float3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
				sizeXs[i] = br.ReadByte();
				sizeYs[i] = br.ReadByte();
				sizeZs[i] = br.ReadByte();
				normalModes[i] = br.ReadByte();

				allSectionOffsets[i * 3] = spanStartOffs[i];
				allSectionOffsets[i * 3 + 1] = spanEndOffs[i];
				allSectionOffsets[i * 3 + 2] = spanDataOffs[i];
			}

			Array.Sort(allSectionOffsets);

			for (var i = 0; i < limbCount; i++)
			{
				var cellCount = sizeXs[i] * sizeYs[i];
				var spanStarts = new int[cellCount];
				var startOff = spanStartOffs[i];
				var startByteLen = cellCount * 4;
				if (startByteLen > 0 && startOff >= 0 && startOff + startByteLen <= body.Length)
					Buffer.BlockCopy(body, startOff, spanStarts, 0, startByteLen);
				else
					Array.Fill(spanStarts, -1);

				var dataOff = spanDataOffs[i];
				var dataEnd = body.Length;
				for (var k = 0; k < allSectionOffsets.Length; k++)
				{
					if (allSectionOffsets[k] > dataOff && allSectionOffsets[k] <= body.Length)
					{
						dataEnd = allSectionOffsets[k];
						break;
					}
				}

				var spanDataLen = dataOff >= 0 && dataOff < dataEnd ? dataEnd - dataOff : 0;
				var spanData = new byte[spanDataLen];
				if (spanDataLen > 0)
					Buffer.BlockCopy(body, dataOff, spanData, 0, spanDataLen);

				Limbs[i] = new Ra2VxlLimb(
					names[i], sizeXs[i], sizeYs[i], sizeZs[i], normalModes[i],
					scales[i], minBoundsArr[i], maxBoundsArr[i], spanStarts, spanData);
			}
		}
	}

	public sealed class Ra2HvaFile
	{
		public readonly int FrameCount;
		public readonly int LimbCount;
		readonly Ra2Matrix3D[] transforms;

		public Ra2HvaFile(Stream stream)
		{
			using var br = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);
			stream.Position += 16; // filename
			FrameCount = (int)br.ReadUInt32();
			LimbCount = (int)br.ReadUInt32();
			stream.Position += 16 * LimbCount; // limb names

			transforms = new Ra2Matrix3D[FrameCount * LimbCount];
			for (var i = 0; i < transforms.Length; i++)
			{
				if (stream.Position + 48 > stream.Length)
				{
					transforms[i] = Ra2Matrix3D.Identity;
					continue;
				}

				transforms[i] = new Ra2Matrix3D(
					br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle(),
					br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle(),
					br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
			}
		}

		public Ra2Matrix3D GetTransform(int frame, int limb)
		{
			if (FrameCount <= 0 || LimbCount <= 0)
				return Ra2Matrix3D.Identity;

			var f = frame % FrameCount;
			if (f < 0)
				f += FrameCount;
			if (limb < 0 || limb >= LimbCount)
				return Ra2Matrix3D.Identity;

			return transforms[f * LimbCount + limb];
		}

		// Exact port of RA2 HVA scale routine: scales all translation components by limb0.Scale.
		public void ScaleTranslations(float scale)
		{
			if (scale == 0f || scale == 1f)
				return;

			for (var i = 0; i < transforms.Length; i++)
			{
				var m = transforms[i];
				transforms[i] = new Ra2Matrix3D(
					m.M00, m.M01, m.M02, m.M03 * scale,
					m.M10, m.M11, m.M12, m.M13 * scale,
					m.M20, m.M21, m.M22, m.M23 * scale);
			}
		}
	}
}
