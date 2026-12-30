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
using System.Linq;
using NUnit.Framework;
using OpenRA.FileFormats;
using OpenRA.Graphics;
using OpenRA.Primitives;

namespace OpenRA.Test
{
	[TestFixture]
	public class Ra2VoxelSheetUploadTest
	{
		sealed class RecordingTexture : ITexture
		{
			readonly byte[] gpuBytes;
			public int FullUploads { get; private set; }
			public int RowUploads { get; private set; }
			public long TotalBytesUploaded { get; private set; }
			public Size Size { get; private set; }
			public TextureScaleFilter ScaleFilter { get; set; }

			public RecordingTexture(Size size)
			{
				Size = size;
				gpuBytes = new byte[4 * size.Width * size.Height];
			}

			public void SetData(byte[] colors, int width, int height)
			{
				Size = new Size(width, height);
				Array.Copy(colors, gpuBytes, 4 * width * height);
				FullUploads++;
				TotalBytesUploaded += 4L * width * height;
			}

			public void SetDataRows(byte[] colors, int width, int height, int firstRow, int rowCount)
			{
				if (Size != new Size(width, height))
				{
					SetData(colors, width, height);
					return;
				}

				var offset = 4 * width * firstRow;
				var length = 4 * width * rowCount;
				Array.Copy(colors, offset, gpuBytes, offset, length);
				RowUploads++;
				TotalBytesUploaded += length;
			}

			public void SetFloatData(float[] data, int width, int height) { }
			public byte[] GetData() => gpuBytes;
			public void Dispose() { }
		}

		// Indexed channels map to BGRA byte offsets via Util.ChannelMasks = { 2, 1, 0, 3 }.
		static readonly int[] ChannelByteOffset = { 2, 1, 0, 3 };

		[Test]
		public void AddRowCommittedPreservesEveryPixelAcrossChannelAndSheetRollover()
		{
			const int SheetDim = 128;
			var textures = new Dictionary<Sheet, RecordingTexture>();

			Sheet AllocateRecordingSheet()
			{
				var tex = new RecordingTexture(new Size(SheetDim, SheetDim));
				var sheet = new Sheet(SheetType.Indexed, tex);
				sheet.CreateBuffer();
				textures[sheet] = tex;
				return sheet;
			}

			using var builder = new SheetBuilder(SheetType.Indexed, AllocateRecordingSheet);
			var placed = new List<(Sprite Sprite, byte Value)>();

			// Pack 80 sprites of 36x36 across 128x128 indexed sheets:
			// Each channel fits 3x3 = 9 sprites -> 36 sprites per 4-channel sheet -> forces R->G->B->A AND Sheet 1 -> Sheet 2 -> Sheet 3 rollover!
			for (var i = 0; i < 80; i++)
			{
				var value = (byte)(1 + (i % 250));
				var pixels = new byte[36 * 36];
				Array.Fill(pixels, value);

				var sprite = builder.AddRowCommitted(pixels, SpriteFrameType.Indexed8, new Size(36, 36), 0f, float3.Zero);
				placed.Add((sprite, value));

				// Simulate frame-by-frame GPU texture commits (including mid-channel and right before rollover).
				if (i % 3 == 0)
				{
					foreach (var sheet in builder.AllSheets)
						sheet.GetTexture();
				}
			}

			// Final flush of all sheets (including released and active sheets).
			foreach (var sheet in builder.AllSheets)
				sheet.GetTexture();

			Assert.That(builder.AllSheets.Count(), Is.GreaterThanOrEqualTo(3),
				"Test must fill all 4 channels and roll over into at least 3 sheets.");

			// Verify every single sprite's pixels actually reached the mock GPU texture (zero dropped rows).
			foreach (var (sprite, expectedValue) in placed)
			{
				var gpuBytes = textures[sprite.Sheet].GetData();
				var channelOffset = ChannelByteOffset[(int)sprite.Channel];
				var b = sprite.Bounds;
				for (var y = b.Top; y < b.Bottom; y++)
				{
					for (var x = b.Left; x < b.Right; x++)
					{
						var actual = gpuBytes[4 * (y * SheetDim + x) + channelOffset];
						Assert.That(actual, Is.EqualTo(expectedValue),
							$"Missing/corrupted pixel at ({x},{y}) channel {sprite.Channel} on sheet rollover.");
					}
				}
			}
		}

		[Test]
		public void AddRowCommittedUploadsFarFewerBytesThanFullSheetCommit()
		{
			const int SheetDim = 1024;
			const int Frames = 64;
			const int SpritesPerFrame = 16;

			long RunPacking(bool rowCommitted, out int fullUploads, out int rowUploads)
			{
				var textures = new List<RecordingTexture>();
				Sheet AllocateRecordingSheet()
				{
					var tex = new RecordingTexture(new Size(SheetDim, SheetDim));
					var sheet = new Sheet(SheetType.Indexed, tex);
					sheet.CreateBuffer();
					textures.Add(tex);
					return sheet;
				}

				using var builder = new SheetBuilder(SheetType.Indexed, AllocateRecordingSheet);
				var pixels = new byte[48 * 48];
				Array.Fill(pixels, (byte)42);

				for (var f = 0; f < Frames; f++)
				{
					for (var s = 0; s < SpritesPerFrame; s++)
					{
						if (rowCommitted)
							builder.AddRowCommitted(pixels, SpriteFrameType.Indexed8, new Size(48, 48), 0f, float3.Zero);
						else
							builder.Add(pixels, SpriteFrameType.Indexed8, new Size(48, 48), 0f, float3.Zero);
					}

					foreach (var sheet in builder.AllSheets)
						sheet.GetTexture();
				}

				fullUploads = textures.Sum(t => t.FullUploads);
				rowUploads = textures.Sum(t => t.RowUploads);
				return textures.Sum(t => t.TotalBytesUploaded);
			}

			var fullBytes = RunPacking(false, out var fullModeFullUploads, out _);
			var rowBytes = RunPacking(true, out var rowModeFullUploads, out var rowModeRowUploads);

			TestContext.Out.WriteLine($"Full CommitBufferedData: {fullBytes / (1024.0 * 1024.0):F2} MB ({fullModeFullUploads} full uploads)");
			TestContext.Out.WriteLine($"Row  CommitBufferedRows: {rowBytes / (1024.0 * 1024.0):F2} MB ({rowModeFullUploads} full, {rowModeRowUploads} partial row uploads)");

			Assert.That(rowModeRowUploads, Is.GreaterThan(0));
			Assert.That(rowBytes, Is.LessThan(fullBytes / 4),
				"Row-committed uploads should cut GPU upload bandwidth by more than 4x across 64 cache-miss frames.");
		}
	}
}
