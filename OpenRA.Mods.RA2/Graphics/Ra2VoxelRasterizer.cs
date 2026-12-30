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
using OpenRA.Primitives;

namespace OpenRA.Mods.RA2.Graphics
{
	public readonly struct Ra2VoxelRasterResult
	{
		public readonly byte[] Pixels;
		public readonly Size Size;
		public readonly float3 SpriteOffset;
		public readonly int DstX;
		public readonly int DstY;

		public Ra2VoxelRasterResult(byte[] pixels, Size size, float3 spriteOffset, int dstX, int dstY)
		{
			Pixels = pixels;
			Size = size;
			SpriteOffset = spriteOffset;
			DstX = dstX;
			DstY = dstY;
		}
	}

	public sealed class Ra2VoxelRasterizer
	{
		// Exact RA2 corner traversal table
		readonly struct CornerTraversal
		{
			public readonly byte ZMode;
			public readonly byte C0;
			public readonly byte CX;
			public readonly byte CY;
			public readonly byte CZ;
			public readonly byte StartXMax;
			public readonly byte StartYMax;
			public readonly sbyte StepX;
			public readonly sbyte StepY;

			public CornerTraversal(byte zMode, byte c0, byte cx, byte cy, byte cz, byte startXMax, byte startYMax, sbyte stepX, sbyte stepY)
			{
				ZMode = zMode;
				C0 = c0;
				CX = cx;
				CY = cy;
				CZ = cz;
				StartXMax = startXMax;
				StartYMax = startYMax;
				StepX = stepX;
				StepY = stepY;
			}
		}

		static readonly CornerTraversal[] Traversals =
		{
			new(0, 0, 3, 1, 4, 1, 1, -1, -1),
			new(0, 1, 2, 0, 5, 1, 0, -1, 1),
			new(0, 2, 1, 3, 6, 0, 0, 1, 1),
			new(0, 3, 0, 2, 7, 0, 1, 1, -1),
			new(1, 4, 7, 5, 0, 1, 1, -1, -1),
			new(1, 5, 6, 4, 1, 1, 0, -1, 1),
			new(1, 6, 5, 7, 2, 0, 0, 1, 1),
			new(1, 7, 4, 6, 3, 0, 1, 1, -1),
		};

		struct LimbRecord
		{
			public Ra2VxlLimb Limb;
			public float3[] ProjectedCorners;
			public float MaxZ;
			public int NearCorner;
		}

		const int DefaultCanvasDim = 256;
		const int MaxCanvasDim = 1024;

		int canvasDim = DefaultCanvasDim;
		byte[] canvas = new byte[DefaultCanvasDim * DefaultCanvasDim];
		byte[] hdCanvas = Array.Empty<byte>();
		byte[] morphScratch = Array.Empty<byte>();
		byte[] outputScratch = Array.Empty<byte>();
		readonly byte[] lightTable = new byte[256];
		readonly uint[] zStepTable = new uint[257];
		readonly int[] zStepX = new int[257];
		readonly int[] zStepY = new int[257];
		LimbRecord[] limbRecords = Array.Empty<LimbRecord>();

		void EnsureCanvasDim(int requiredDim)
		{
			var target = DefaultCanvasDim;
			while (target < requiredDim && target < MaxCanvasDim)
				target <<= 1;

			if (target > canvasDim)
			{
				canvasDim = target;
				canvas = new byte[canvasDim * canvasDim];
			}
		}

		void EnsureHdBuffers(int requiredPixels, bool needMorphScratch)
		{
			if (hdCanvas.Length < requiredPixels)
				hdCanvas = new byte[requiredPixels];

			if (needMorphScratch && morphScratch.Length < requiredPixels)
				morphScratch = new byte[requiredPixels];
		}

		// Exact RA2 Blinn-Phong + Schlick specular lighting table
		public void BuildLightTable(in Ra2Matrix3D worldMat, byte normalMode, float specularPower = 3f)
		{
			Array.Clear(lightTable, 0, 256);

			var l = worldMat.InverseRotateVector(Ra2VoxelMath.LightVector);

			// Critical RA2 detail: V uses unrotated screen view (0, 0, 1) directly.
			var hx = l.X;
			var hy = l.Y;
			var hz = l.Z + 1f;
			var hLen = MathF.Sqrt(hx * hx + hy * hy + hz * hz);
			if (hLen > 1e-6f)
			{
				var inv = 1f / hLen;
				hx *= inv;
				hy *= inv;
				hz *= inv;
			}

			var normals = Ra2VoxelNormalTables.GetTable(normalMode);
			var normalLimit = Math.Min(normals.Length, 253);
			for (var i = 0; i < normalLimit; i++)
			{
				var n = normals[i];
				var ndotl = n.X * l.X + n.Y * l.Y + n.Z * l.Z;
				var ndoth = n.X * hx + n.Y * hy + n.Z * hz;

				var spec = 0f;
				if (ndoth > 0f)
				{
					var denom = specularPower - specularPower * ndoth + ndoth;
					if (denom > 1e-6f)
						spec = ndoth / denom;
				}

				var diff = ndotl > 0f ? ndotl : 0f;
				var val = diff + spec;
				if (val <= 0f)
					lightTable[i] = 0;
				else
				{
					var shade = (int)(val * 16f);
					lightTable[i] = (byte)(shade > 31 ? 31 : shade);
				}
			}

			// Fullbright / unlit special normal indices in RA2
			lightTable[253] = 16;
			lightTable[254] = 16;
			lightTable[255] = 16;
		}

		public static bool TryComputeProjectedBounds(
			Ra2VxlFile vxl,
			Ra2HvaFile hva,
			int frame,
			in Ra2Matrix3D worldMat,
			bool isShadow,
			out float minX,
			out float minY,
			out float maxX,
			out float maxY)
		{
			minX = float.MaxValue;
			minY = float.MaxValue;
			maxX = float.MinValue;
			maxY = float.MinValue;

			var limbCount = vxl?.Limbs.Length ?? 0;
			if (limbCount == 0)
				return false;

			var anyValid = false;
			for (var i = 0; i < limbCount; i++)
			{
				var limb = vxl.Limbs[i];
				if (limb.SizeX == 0 || limb.SizeY == 0 || limb.SizeZ == 0)
					continue;

				anyValid = true;
				var hvaMat = hva != null ? hva.GetTransform(frame, i) : Ra2Matrix3D.Identity;
				var limbMat = Ra2Matrix3D.Multiply(worldMat, hvaMat);

				if (isShadow)
				{
					for (var c = 0; c < 4; c++)
					{
						var src = limb.Corners[c];
						var p = limbMat.TransformPoint(new float3(src.X, src.Y, 0f));
						var sx = p.X + Ra2VoxelMath.ShadowOffset.X;
						var sy = -(p.Y + Ra2VoxelMath.ShadowOffset.Y);
						if (sx < minX) minX = sx;
						if (sy < minY) minY = sy;
						if (sx > maxX) maxX = sx;
						if (sy > maxY) maxY = sy;
					}
				}
				else
				{
					for (var c = 0; c < 8; c++)
					{
						var p = limbMat.TransformPoint(limb.Corners[c]);
						var sx = p.X;
						var sy = -p.Y;
						if (sx < minX) minX = sx;
						if (sy < minY) minY = sy;
						if (sx > maxX) maxX = sx;
						if (sy > maxY) maxY = sy;
					}
				}
			}

			if (!anyValid)
				return false;

			if (isShadow)
				maxX += 2f;

			return true;
		}

		public Ra2VoxelRasterResult RasterizeBody(Ra2VxlFile vxl, Ra2HvaFile hva, int frame, in Ra2Matrix3D worldMat, Ra2VplFile vpl, int hdScale = 1, bool reuseOutputBuffer = false)
		{
			var scale = hdScale > 1 ? 2 : 1;
			var limbCount = vxl.Limbs.Length;
			if (limbCount == 0)
				return new Ra2VoxelRasterResult(Array.Empty<byte>(), new Size(0, 0), float3.Zero, 0, 0);

			if (limbRecords.Length < limbCount)
			{
				limbRecords = new LimbRecord[limbCount];
				for (var i = 0; i < limbCount; i++)
					limbRecords[i].ProjectedCorners = new float3[8];
			}

			var gMinX = 10000f;
			var gMinY = 10000f;
			var gMaxX = -10000f;
			var gMaxY = -10000f;

			for (var i = 0; i < limbCount; i++)
			{
				var limb = vxl.Limbs[i];
				var hvaMat = hva != null ? hva.GetTransform(frame, i) : Ra2Matrix3D.Identity;
				var limbMat = Ra2Matrix3D.Multiply(worldMat, hvaMat);

				var pts = limbRecords[i].ProjectedCorners;
				var minZ = 10000f;
				var maxZ = -10000f;
				var nearCorner = 0;

				for (var c = 0; c < 8; c++)
				{
					var p = limbMat.TransformPoint(limb.Corners[c]);
					p = new float3(p.X, -p.Y, p.Z);
					pts[c] = p;

					if (p.X < gMinX) gMinX = p.X;
					if (p.Y < gMinY) gMinY = p.Y;
					if (p.X > gMaxX) gMaxX = p.X;
					if (p.Y > gMaxY) gMaxY = p.Y;

					if (p.Z < minZ)
					{
						minZ = p.Z;
						nearCorner = c;
					}

					if (p.Z > maxZ)
						maxZ = p.Z;
				}

				limbRecords[i].Limb = limb;
				limbRecords[i].MaxZ = maxZ;
				limbRecords[i].NearCorner = nearCorner;
			}

			// Sort limbs back-to-front by maxZ (insertion sort, limbCount is typically 1..6)
			for (var i = 1; i < limbCount; i++)
			{
				var key = limbRecords[i];
				var j = i - 1;
				while (j >= 0 && limbRecords[j].MaxZ > key.MaxZ)
				{
					limbRecords[j + 1] = limbRecords[j];
					j--;
				}

				limbRecords[j + 1] = key;
			}

			var centerX = 0.5f * (gMinX + gMaxX);
			var centerY = 0.5f * (gMinY + gMaxY);

			var rawW = (int)(gMaxX - gMinX) + 8;
			var rawH = (int)(gMaxY - gMinY) + 8;
			EnsureCanvasDim(Math.Max(rawW, rawH));

			var dim = canvasDim;
			var halfDim = dim / 2;
			var useFast256 = dim == DefaultCanvasDim;

			var w = rawW;
			var h = rawH;
			var srcX = halfDim - ((int)(gMaxX - gMinX) / 2) - 4;
			var srcY = halfDim - ((int)(gMaxY - gMinY) / 2) - 4;
			if (srcX < 0) srcX = 0;
			if (srcY < 0) srcY = 0;
			if (srcX + w > dim) w = dim - srcX;
			if (srcY + h > dim) h = dim - srcY;
			if (w <= 0 || h <= 0)
				return new Ra2VoxelRasterResult(Array.Empty<byte>(), new Size(0, 0), float3.Zero, 0, 0);

			var vplTable = vpl.Table;
			var lastNormalMode = (byte)255;

			if (scale == 1)
			{
				RasterizeBodyPass(limbCount, worldMat, vplTable, ref lastNormalMode, srcX, srcY, w, h, dim, halfDim, useFast256, centerX, centerY, 0, 0);
				return ExtractSprite(srcX, srcY, w, h, centerX, centerY, reuseOutputBuffer);
			}

			var hdW = w * scale;
			var hdH = h * scale;
			EnsureHdBuffers(hdW * hdH, false);

			for (var gy = 0; gy < scale; gy++)
			{
				var subDy = -(gy * 256 / scale);
				for (var gx = 0; gx < scale; gx++)
				{
					var subDx = -(gx * 256 / scale);
					RasterizeBodyPass(limbCount, worldMat, vplTable, ref lastNormalMode, srcX, srcY, w, h, dim, halfDim, useFast256, centerX, centerY, subDx, subDy);

					for (var y = 0; y < h; y++)
					{
						var srcRow = (srcY + y) * dim + srcX;
						var dstRow = (y * scale + gy) * hdW + gx;
						for (var x = 0; x < w; x++)
							hdCanvas[dstRow + x * scale] = canvas[srcRow + x];
					}
				}
			}

			return ExtractHdSprite(hdW, hdH, scale, srcX, srcY, halfDim, centerX, centerY, reuseOutputBuffer);
		}

		void RasterizeBodyPass(
			int limbCount,
			in Ra2Matrix3D worldMat,
			byte[] vplTable,
			ref byte lastNormalMode,
			int srcX,
			int srcY,
			int w,
			int h,
			int dim,
			int halfDim,
			bool useFast256,
			float centerX,
			float centerY,
			int subDx,
			int subDy)
		{
			// Clear only the dirty bounding box in the scratch canvas
			for (var row = srcY; row < srcY + h; row++)
				Array.Clear(canvas, row * dim + srcX, w);

			Span<byte> colColors = stackalloc byte[256];
			Span<byte> colNorms = stackalloc byte[256];
			Span<byte> colZs = stackalloc byte[256];

			for (var i = 0; i < limbCount; i++)
			{
				ref var rec = ref limbRecords[i];
				var limb = rec.Limb;
				if (limb.SizeX == 0 || limb.SizeY == 0 || limb.SizeZ == 0)
					continue;

				if (limb.NormalMode != lastNormalMode)
				{
					BuildLightTable(worldMat, limb.NormalMode);
					lastNormalMode = limb.NormalMode;
				}

				var t = Traversals[rec.NearCorner];
				var pts = rec.ProjectedCorners;
				var p0 = pts[t.C0];
				var pxEnd = pts[t.CX];
				var pyEnd = pts[t.CY];
				var pzEnd = pts[t.CZ];

				var sx = (int)limb.SizeX;
				var sy = (int)limb.SizeY;
				var sz = (int)limb.SizeZ;

				var fx0 = (int)((p0.X + halfDim - centerX) * 256f) + subDx;
				var fy0 = (int)((p0.Y + halfDim - centerY) * 256f) + subDy;

				var dxX = (int)(((pxEnd.X - p0.X) / sx) * 256f);
				var dxY = (int)(((pxEnd.Y - p0.Y) / sx) * 256f);
				var dyX = (int)(((pyEnd.X - p0.X) / sy) * 256f);
				var dyY = (int)(((pyEnd.Y - p0.Y) / sy) * 256f);
				var dzX = (int)(((pzEnd.X - p0.X) / sz) * 256f);
				var dzY = (int)(((pzEnd.Y - p0.Y) / sz) * 256f);

				var startX = t.StartXMax != 0 ? sx - 1 : 0;
				var startY = t.StartYMax != 0 ? sy - 1 : 0;
				var colIdxRow = startY * sx + startX;
				var colStepX = (int)t.StepX;
				var colStepY = t.StepY * sx;

				var spanStarts = limb.SpanStarts;
				var spanData = limb.SpanData;

				if (useFast256)
				{
					// Pack into exact RA2 32-bit unsigned 8.8 fixed-point pairs ((y & 0xFFFF) << 16) | (x & 0xFFFF)
					var basePos = PackFixed(fx0, fy0);
					var stepPosX = PackFixed(dxX, dxY);
					var stepPosY = PackFixed(dyX, dyY);
					var stepPosZ = PackFixed(dzX, dzY);

					// Precompute Z skip table exactly
					var accZx = 0;
					var accZy = 0;
					for (var z = 0; z <= sz; z++)
					{
						zStepTable[z] = PackFixed(accZx, accZy);
						accZx += dzX;
						accZy += dzY;
					}

					if (t.ZMode == 0)
					{
						var rowPos = basePos;
						for (var y = 0; y < sy; y++)
						{
							var colPos = rowPos;
							var colIdx = colIdxRow;
							for (var x = 0; x < sx; x++)
							{
								var so = spanStarts[colIdx];
								if (so >= 0)
								{
									var p = so;
									var rem = sz;
									var pos = colPos;
									while (rem > 0 && p < spanData.Length)
									{
										var skip = spanData[p++];
										rem -= skip;
										pos += zStepTable[Math.Min(skip, sz)];
										if (rem <= 0 || p >= spanData.Length)
											break;

										var cnt = spanData[p++];
										for (var k = 0; k < cnt && p + 1 < spanData.Length; k++)
										{
											var col = spanData[p];
											var norm = spanData[p + 1];
											p += 2;
											rem--;

											var px = (int)((pos >> 8) & 0xFF);
											var py = (int)((pos >> 24) & 0xFF);
											canvas[(py << 8) | px] = vplTable[(lightTable[norm] << 8) | col];
											pos += stepPosZ;
										}

										p++; // trailing count byte
									}
								}

								colPos += stepPosX;
								colIdx += colStepX;
							}

							rowPos += stepPosY;
							colIdxRow += colStepY;
						}
					}
					else
					{
						// ZMode == 1 (top-to-bottom Z traversal)
						var rowPos = basePos;
						for (var y = 0; y < sy; y++)
						{
							var colPos = rowPos;
							var colIdx = colIdxRow;
							for (var x = 0; x < sx; x++)
							{
								var so = spanStarts[colIdx];
								if (so >= 0)
								{
									var p = so;
									var zCur = 0;
									var count = 0;
									while (zCur < sz && p < spanData.Length)
									{
										var skip = spanData[p++];
										zCur += skip;
										if (zCur >= sz || p >= spanData.Length)
											break;

										var cnt = spanData[p++];
										for (var k = 0; k < cnt && zCur < sz && p + 1 < spanData.Length && count < 256; k++)
										{
											colZs[count] = (byte)zCur;
											colColors[count] = spanData[p];
											colNorms[count] = spanData[p + 1];
											count++;
											p += 2;
											zCur++;
										}

										p++;
									}

									for (var k = count - 1; k >= 0; k--)
									{
										var pos = colPos + zStepTable[(sz - 1) - colZs[k]];
										var px = (int)((pos >> 8) & 0xFF);
										var py = (int)((pos >> 24) & 0xFF);
										canvas[(py << 8) | px] = vplTable[(lightTable[colNorms[k]] << 8) | colColors[k]];
									}
								}

								colPos += stepPosX;
								colIdx += colStepX;
							}

							rowPos += stepPosY;
							colIdxRow += colStepY;
						}
					}
				}
				else
				{
					// High-poly / large-projection path (>256px canvas, up to 1024x1024 without 8-bit wrap clipping)
					var accZx = 0;
					var accZy = 0;
					for (var z = 0; z <= sz; z++)
					{
						zStepX[z] = accZx;
						zStepY[z] = accZy;
						accZx += dzX;
						accZy += dzY;
					}

					if (t.ZMode == 0)
					{
						var rowX = fx0;
						var rowY = fy0;
						for (var y = 0; y < sy; y++)
						{
							var colX = rowX;
							var colY = rowY;
							var colIdx = colIdxRow;
							for (var x = 0; x < sx; x++)
							{
								var so = spanStarts[colIdx];
								if (so >= 0)
								{
									var p = so;
									var rem = sz;
									var curX = colX;
									var curY = colY;
									while (rem > 0 && p < spanData.Length)
									{
										var skip = spanData[p++];
										rem -= skip;
										var sIdx = Math.Min(skip, sz);
										curX += zStepX[sIdx];
										curY += zStepY[sIdx];
										if (rem <= 0 || p >= spanData.Length)
											break;

										var cnt = spanData[p++];
										for (var k = 0; k < cnt && p + 1 < spanData.Length; k++)
										{
											var col = spanData[p];
											var norm = spanData[p + 1];
											p += 2;
											rem--;

											var px = curX >> 8;
											var py = curY >> 8;
											if ((uint)px < (uint)dim && (uint)py < (uint)dim)
												canvas[py * dim + px] = vplTable[(lightTable[norm] << 8) | col];
											curX += dzX;
											curY += dzY;
										}

										p++;
									}
								}

								colX += dxX;
								colY += dxY;
								colIdx += colStepX;
							}

							rowX += dyX;
							rowY += dyY;
							colIdxRow += colStepY;
						}
					}
					else
					{
						var rowX = fx0;
						var rowY = fy0;
						for (var y = 0; y < sy; y++)
						{
							var colX = rowX;
							var colY = rowY;
							var colIdx = colIdxRow;
							for (var x = 0; x < sx; x++)
							{
								var so = spanStarts[colIdx];
								if (so >= 0)
								{
									var p = so;
									var zCur = 0;
									var count = 0;
									while (zCur < sz && p < spanData.Length)
									{
										var skip = spanData[p++];
										zCur += skip;
										if (zCur >= sz || p >= spanData.Length)
											break;

										var cnt = spanData[p++];
										for (var k = 0; k < cnt && zCur < sz && p + 1 < spanData.Length && count < 256; k++)
										{
											colZs[count] = (byte)zCur;
											colColors[count] = spanData[p];
											colNorms[count] = spanData[p + 1];
											count++;
											p += 2;
											zCur++;
										}

										p++;
									}

									for (var k = count - 1; k >= 0; k--)
									{
										var zIdx = (sz - 1) - colZs[k];
										var px = (colX + zStepX[zIdx]) >> 8;
										var py = (colY + zStepY[zIdx]) >> 8;
										if ((uint)px < (uint)dim && (uint)py < (uint)dim)
											canvas[py * dim + px] = vplTable[(lightTable[colNorms[k]] << 8) | colColors[k]];
									}
								}

								colX += dxX;
								colY += dxY;
								colIdx += colStepX;
							}

							rowX += dyX;
							rowY += dyY;
							colIdxRow += colStepY;
						}
					}
				}
			}
		}

		// Exact RA2 shadow rasterizer
		// Projects each limb's non-empty (x, y) footprint onto the ramp plane (z = 0 in unit/ramp space)
		// and plots index 1 (OpenRA ShadowIndex) 2 pixels wide.
		public Ra2VoxelRasterResult RasterizeShadow(Ra2VxlFile vxl, Ra2HvaFile hva, int frame, in Ra2Matrix3D worldMat, int hdScale = 1, bool reuseOutputBuffer = false)
		{
			var scale = hdScale > 1 ? 2 : 1;
			var limbCount = vxl.Limbs.Length;
			if (limbCount == 0)
				return new Ra2VoxelRasterResult(Array.Empty<byte>(), new Size(0, 0), float3.Zero, 0, 0);

			if (limbRecords.Length < limbCount)
			{
				limbRecords = new LimbRecord[limbCount];
				for (var i = 0; i < limbCount; i++)
					limbRecords[i].ProjectedCorners = new float3[8];
			}

			var gMinX = 10000f;
			var gMinY = 10000f;
			var gMaxX = -10000f;
			var gMaxY = -10000f;

			for (var i = 0; i < limbCount; i++)
			{
				var limb = vxl.Limbs[i];
				var hvaMat = hva != null ? hva.GetTransform(frame, i) : Ra2Matrix3D.Identity;
				var limbMat = Ra2Matrix3D.Multiply(worldMat, hvaMat);
				var pts = limbRecords[i].ProjectedCorners;

				for (var c = 0; c < 4; c++)
				{
					var src = limb.Corners[c];
					var flat = new float3(src.X, src.Y, 0f);
					var p = limbMat.TransformPoint(flat);
					p = new float3(
						p.X + Ra2VoxelMath.ShadowOffset.X,
						-(p.Y + Ra2VoxelMath.ShadowOffset.Y),
						p.Z + Ra2VoxelMath.ShadowOffset.Z);
					pts[c] = p;

					if (p.X < gMinX) gMinX = p.X;
					if (p.Y < gMinY) gMinY = p.Y;
					if (p.X > gMaxX) gMaxX = p.X;
					if (p.Y > gMaxY) gMaxY = p.Y;
				}

				limbRecords[i].Limb = limb;
			}

			var centerX = 0.5f * (gMinX + gMaxX);
			var centerY = 0.5f * (gMinY + gMaxY);

			var rawW = (int)(gMaxX - gMinX) + 8;
			var rawH = (int)(gMaxY - gMinY) + 8;
			EnsureCanvasDim(Math.Max(rawW, rawH));

			var dim = canvasDim;
			var halfDim = dim / 2;

			var w = rawW;
			var h = rawH;
			var srcX = halfDim - ((int)(gMaxX - gMinX) / 2) - 4;
			var srcY = halfDim - ((int)(gMaxY - gMinY) / 2) - 4;
			if (srcX < 0) srcX = 0;
			if (srcY < 0) srcY = 0;
			if (srcX + w > dim) w = dim - srcX;
			if (srcY + h > dim) h = dim - srcY;
			if (w <= 0 || h <= 0)
				return new Ra2VoxelRasterResult(Array.Empty<byte>(), new Size(0, 0), float3.Zero, 0, 0);

			if (scale == 1)
			{
				RasterizeShadowPass(limbCount, srcX, srcY, w, h, dim, halfDim, centerX, centerY, 0, 0);
				return ExtractSprite(srcX, srcY, w, h, centerX, centerY, reuseOutputBuffer);
			}

			var hdW = w * scale;
			var hdH = h * scale;
			EnsureHdBuffers(hdW * hdH, true);

			for (var gy = 0; gy < scale; gy++)
			{
				var subDy = -(gy * 256 / scale);
				for (var gx = 0; gx < scale; gx++)
				{
					var subDx = -(gx * 256 / scale);
					RasterizeShadowPass(limbCount, srcX, srcY, w, h, dim, halfDim, centerX, centerY, subDx, subDy);

					for (var y = 0; y < h; y++)
					{
						var srcRow = (srcY + y) * dim + srcX;
						var dstRow = (y * scale + gy) * hdW + gx;
						for (var x = 0; x < w; x++)
							hdCanvas[dstRow + x * scale] = canvas[srcRow + x];
					}
				}
			}

			CloseShadowMask3x3(hdCanvas, morphScratch, hdW, hdH);
			return ExtractHdSprite(hdW, hdH, scale, srcX, srcY, halfDim, centerX, centerY, reuseOutputBuffer);
		}

		void RasterizeShadowPass(
			int limbCount,
			int srcX,
			int srcY,
			int w,
			int h,
			int dim,
			int halfDim,
			float centerX,
			float centerY,
			int subDx,
			int subDy)
		{
			for (var row = srcY; row < srcY + h; row++)
				Array.Clear(canvas, row * dim + srcX, w);

			for (var i = 0; i < limbCount; i++)
			{
				var limb = limbRecords[i].Limb;
				var sx = (int)limb.SizeX;
				var sy = (int)limb.SizeY;
				if (sx == 0 || sy == 0)
					continue;

				var pts = limbRecords[i].ProjectedCorners;
				var p0 = pts[2]; // (minX, minY)
				var pX = pts[1]; // (maxX, minY)
				var pY = pts[3]; // (minX, maxY)

				var fx0 = (int)((p0.X + halfDim - centerX) * 256f) + subDx;
				var fy0 = (int)((p0.Y + halfDim - centerY) * 256f) + subDy;
				var dxX = (int)(((pX.X - p0.X) / sx) * 256f);
				var dxY = (int)(((pX.Y - p0.Y) / sx) * 256f);
				var dyX = (int)(((pY.X - p0.X) / sy) * 256f);
				var dyY = (int)(((pY.Y - p0.Y) / sy) * 256f);

				var spanStarts = limb.SpanStarts;
				var rowX = fx0;
				var rowY = fy0;
				var idx = 0;

				for (var y = 0; y < sy; y++)
				{
					var cx = rowX;
					var cy = rowY;
					for (var x = 0; x < sx; x++)
					{
						if (spanStarts[idx] != -1)
						{
							var px = cx >> 8;
							var py = cy >> 8;
							if ((uint)px < (uint)dim && (uint)py < (uint)dim)
							{
								var ofs = py * dim + px;
								canvas[ofs] = 1;
								if (px + 1 < dim)
									canvas[ofs + 1] = 1;
							}
						}

						cx += dxX;
						cy += dxY;
						idx++;
					}

					rowX += dyX;
					rowY += dyY;
				}
			}
		}

		// 3x3 morphological close (dilate then erode) to eliminate diagonal/stipple holes in interleaved HD shadows
		// while preserving crisp 2x outer silhouettes.
		static void CloseShadowMask3x3(byte[] mask, byte[] temp, int w, int h)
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

		byte[] AcquireOutputBuffer(int requiredPixels, bool reuseOutputBuffer)
		{
			if (!reuseOutputBuffer)
				return new byte[requiredPixels];

			if (outputScratch.Length < requiredPixels)
				outputScratch = new byte[requiredPixels];

			return outputScratch;
		}

		Ra2VoxelRasterResult ExtractHdSprite(int hdW, int hdH, int scale, int srcX, int srcY, int halfDim, float centerX, float centerY, bool reuseOutputBuffer)
		{
			var minX = hdW;
			var minY = hdH;
			var maxX = -1;
			var maxY = -1;

			for (var y = 0; y < hdH; y++)
			{
				var rowOff = y * hdW;
				for (var x = 0; x < hdW; x++)
				{
					if (hdCanvas[rowOff + x] == 0)
						continue;

					if (x < minX) minX = x;
					if (x > maxX) maxX = x;
					if (y < minY) minY = y;
					if (y > maxY) maxY = y;
				}
			}

			if (maxX < minX || maxY < minY)
				return new Ra2VoxelRasterResult(Array.Empty<byte>(), new Size(0, 0), float3.Zero, 0, 0);

			var trimW = maxX - minX + 1;
			var trimH = maxY - minY + 1;
			var pixels = AcquireOutputBuffer(trimW * trimH, reuseOutputBuffer);
			for (var y = 0; y < trimH; y++)
				Buffer.BlockCopy(hdCanvas, (minY + y) * hdW + minX, pixels, y * trimW, trimW);

			// Exact fractional origin in 1x world pixels:
			// Sub-pixel interleaving with -(gx * 256 / scale) shifts the mean pixel center by -(scale - 1) / (2 * scale),
			// so adding +(scale - 1) / (2 * scale) aligns the 2x centroid to the exact 1x world projection.
			var invScale = 1f / scale;
			var subpixelCenterBias = (scale - 1) * 0.5f * invScale;
			var worldTopLeftX = (srcX - halfDim) + centerX + subpixelCenterBias + minX * invScale;
			var worldTopLeftY = (srcY - halfDim) + centerY + subpixelCenterBias + minY * invScale;

			// Compensate for SpriteRenderable.ScreenPosition truncating (0.5f * sprite.Size) to int
			// so odd-width/height 2x sprites never jitter by 0.5 world px across facings.
			var halfTruncX = (int)(0.5f * (trimW * invScale));
			var halfTruncY = (int)(0.5f * (trimH * invScale));
			var spriteOffset = new float3(worldTopLeftX + halfTruncX, worldTopLeftY + halfTruncY, 0f);

			return new Ra2VoxelRasterResult(pixels, new Size(trimW, trimH), spriteOffset, (int)MathF.Floor(worldTopLeftX), (int)MathF.Floor(worldTopLeftY));
		}

		Ra2VoxelRasterResult ExtractSprite(int srcX, int srcY, int w, int h, float centerX, float centerY, bool reuseOutputBuffer)
		{
			var dstX = (int)centerX - (w / 2);
			var dstY = (int)centerY - (h / 2);

			// Trim empty transparent borders around the projected 3D bounding box so GPU depth
			// (bodyBottomY in WithRa2VoxelUnit), mouse bounds, and atlas packing match actual pixels.
			var minX = w;
			var minY = h;
			var maxX = -1;
			var maxY = -1;
			for (var y = 0; y < h; y++)
			{
				var rowOff = (srcY + y) * canvasDim + srcX;
				for (var x = 0; x < w; x++)
				{
					if (canvas[rowOff + x] == 0)
						continue;

					if (x < minX)
						minX = x;
					if (x > maxX)
						maxX = x;
					if (y < minY)
						minY = y;
					if (y > maxY)
						maxY = y;
				}
			}

			if (maxX < minX || maxY < minY)
				return new Ra2VoxelRasterResult(Array.Empty<byte>(), new Size(0, 0), float3.Zero, 0, 0);

			var trimW = maxX - minX + 1;
			var trimH = maxY - minY + 1;
			var trimDstX = dstX + minX;
			var trimDstY = dstY + minY;

			var pixels = AcquireOutputBuffer(trimW * trimH, reuseOutputBuffer);
			for (var y = 0; y < trimH; y++)
				Buffer.BlockCopy(canvas, (srcY + minY + y) * canvasDim + srcX + minX, pixels, y * trimW, trimW);

			// SpriteRenderable places sprite top-left at: actorCenter - (trimW/2, trimH/2) + sprite.Offset.
			var spriteOffset = new float3(trimDstX + (trimW / 2), trimDstY + (trimH / 2), 0f);
			return new Ra2VoxelRasterResult(pixels, new Size(trimW, trimH), spriteOffset, trimDstX, trimDstY);
		}

		static uint PackFixed(int x, int y)
		{
			return (((uint)y & 0xFFFFu) << 16) | ((uint)x & 0xFFFFu);
		}
	}
}
