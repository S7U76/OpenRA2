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
using System.Linq;
using OpenRA.Graphics;
using OpenRA.Primitives;
using OpenRA.Support;

namespace OpenRA.Mods.Common.Terrain
{
	public class TheaterTemplate
	{
		public readonly Sprite[] Sprites;
		public readonly float[] Scales;
		public readonly int Stride;
		public readonly int Variants;

		public TheaterTemplate(Sprite[] sprites, float[] scales, int stride, int variants)
		{
			Sprites = sprites;
			Scales = scales;
			Stride = stride;
			Variants = variants;
		}
	}

	public sealed class DefaultTileCache : IDisposable
	{
		readonly Dictionary<ushort, TheaterTemplate> templates = new();
		readonly Cache<SheetType, SheetBuilder> sheetBuilders;
		readonly MersenneTwister random;

		public Sprite MissingTile { get; }

		static readonly (string Suffix, float? ExplicitFactor)[] HdTileCandidates =
		{
			("@4x.png", 4f),
			("@4x.dds", 4f),
			("@2x.png", 2f),
			("@2x.dds", 2f),
			(".png", null),
			(".dds", null),
		};

		static bool HasValidHdMagic(OpenRA.FileSystem.IReadOnlyFileSystem fs, string candidate)
		{
			if (!fs.TryOpen(candidate, out var s))
				return false;

			using (s)
			{
				if (s.Length < 4)
					return false;

				var magic = s.ReadUInt32();
				if (candidate.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
					return magic == 0x20534444; // "DDS "
				if (candidate.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
					return magic == 0x474E5089; // "\x89PNG"
				return false;
			}
		}

		static HashSet<string> BuildNonMixHdRasterIndex(OpenRA.FileSystem.IReadOnlyFileSystem fs)
		{
			var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			if (fs is not OpenRA.FileSystem.FileSystem concreteFs)
				return set;

			foreach (var pkg in concreteFs.MountedPackages)
			{
				var name = pkg.Name ?? "";
				if (name.EndsWith(".mix", StringComparison.OrdinalIgnoreCase)
					|| name.StartsWith("compiled-ini", StringComparison.OrdinalIgnoreCase))
					continue;

				try
				{
					foreach (var entry in pkg.Contents)
					{
						if (entry.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
							|| entry.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
						{
							set.Add(entry.Replace('\\', '/'));
							set.Add(Path.GetFileName(entry));
						}
					}
				}
				catch
				{
					// Ignore non-enumerable packages
				}
			}

			return set;
		}

		static bool TryResolveHdTileImage(OpenRA.FileSystem.IReadOnlyFileSystem fs, HashSet<string> hdIndex, string originalImage, out string hdImage, out float? explicitFactor)
		{
			hdImage = null;
			explicitFactor = null;

			if (fs == null || hdIndex == null || hdIndex.Count == 0 || string.IsNullOrWhiteSpace(originalImage))
				return false;

			var stem = Path.GetFileNameWithoutExtension(originalImage);
			foreach (var candidateStem in new[] { stem, originalImage })
			{
				if (string.IsNullOrEmpty(candidateStem))
					continue;

				foreach (var (suffix, factor) in HdTileCandidates)
				{
					var candidate = candidateStem + suffix;
					if (!hdIndex.Contains(candidate))
						continue;

					// Verify PNG/DDS magic bytes so 32-bit MIX CRC hash collisions (e.g. russ06.dds)
					// never hijack legacy .tem/.sno/.urb/.des terrain tiles.
					if (fs.Exists(candidate) && HasValidHdMagic(fs, candidate))
					{
						hdImage = candidate;
						explicitFactor = factor;
						return true;
					}
				}
			}

			return false;
		}

		static float ComputeTileScale(Size frameSize, int baseTileWidth, float? explicitFactor)
		{
			if (explicitFactor.HasValue && explicitFactor.Value > 1f)
				return 1f / explicitFactor.Value;

			if (baseTileWidth <= 0 || frameSize.Width <= baseTileWidth)
				return 1f;

			var ratio = frameSize.Width / (float)baseTileWidth;
			if (ratio < 1.5f)
				return 1f;

			foreach (var clean in new[] { 2f, 3f, 4f, 6f, 8f })
				if (Math.Abs(ratio - clean) <= 0.12f)
					return 1f / clean;

			return 1f / ratio;
		}

		public DefaultTileCache(DefaultTerrain terrainInfo, Action<uint, string> onMissingImage = null)
		{
			var checkHdOverrides = !string.IsNullOrWhiteSpace(Game.Settings?.Game?.ExternalMod)
				|| !string.IsNullOrEmpty(Game.ModData?.Manifest?.ExternalModId);
			var hdRasterIndex = checkHdOverrides ? BuildNonMixHdRasterIndex(Game.ModData.DefaultFileSystem) : null;
			var gridTileWidth = Game.ModData.Manifest.Contains<MapGrid>()
				? Game.ModData.Manifest.Get<MapGrid>().TileSize.Width
				: 60;

			sheetBuilders = new Cache<SheetType, SheetBuilder>(t =>
			{
				var sheetSize = t == SheetType.BGRA && checkHdOverrides
					? Math.Max(terrainInfo.SheetSize, 2048)
					: terrainInfo.SheetSize;
				return new SheetBuilder(t, sheetSize);
			});

			random = new MersenneTwister();

			var frameCache = new FrameCache(Game.ModData.DefaultFileSystem, Game.ModData.SpriteLoaders);
			foreach (var t in terrainInfo.Templates)
			{
				var variants = new List<Sprite[]>();
				var variantScales = new List<float[]>();
				var templateInfo = (DefaultTerrainTemplateInfo)t.Value;

				for (var ii = 0; ii < templateInfo.Images.Length; ii++)
				{
					var i = templateInfo.Images[ii];
					var resolvedImage = i;
					float? hdExplicitFactor = null;
					var usingHdImage = checkHdOverrides && TryResolveHdTileImage(Game.ModData.DefaultFileSystem, hdRasterIndex, i, out resolvedImage, out hdExplicitFactor);
					if (!usingHdImage)
						resolvedImage = i;

					ISpriteFrame[] allFrames;
					ISpriteFrame[] depthFrames = null;

					if (onMissingImage != null)
					{
						try
						{
							allFrames = frameCache[resolvedImage];
						}
						catch (FileNotFoundException)
						{
							onMissingImage(t.Key, resolvedImage);
							continue;
						}
					}
					else
						allFrames = frameCache[resolvedImage];

					if (terrainInfo.EnableDepth && templateInfo.DepthImages != null && templateInfo.DepthImages.Length == templateInfo.Images.Length)
					{
						var di = templateInfo.DepthImages[ii];
						if (onMissingImage != null)
						{
							try
							{
								depthFrames = frameCache[di];
							}
							catch (FileNotFoundException)
							{
								onMissingImage(t.Key, di);
								continue;
							}
						}
						else
							depthFrames = frameCache[di];
					}

					var hasEmbeddedDepth = terrainInfo.EnableDepth && depthFrames == null && !usingHdImage;
					var frameCount = hasEmbeddedDepth ? allFrames.Length / 2 : allFrames.Length;
					var indices = templateInfo.Frames ?? Exts.MakeArray(t.Value.TilesCount, j => j);

					var start = indices.Min();
					var end = indices.Max();
					if (usingHdImage && (start < 0 || end >= frameCount))
					{
						// Fall back to the original non-HD terrain tile if an HD candidate lacks the required frame count.
						usingHdImage = false;
						resolvedImage = i;
						allFrames = frameCache[resolvedImage];
						hasEmbeddedDepth = terrainInfo.EnableDepth && depthFrames == null;
						frameCount = hasEmbeddedDepth ? allFrames.Length / 2 : allFrames.Length;
					}

					if (start < 0 || end >= frameCount)
					{
						if (checkHdOverrides)
						{
							if (frameCount <= 0)
							{
								onMissingImage?.Invoke(t.Key, resolvedImage);
								continue;
							}

							for (var k = 0; k < indices.Length; k++)
								indices[k] = Math.Clamp(indices[k], 0, frameCount - 1);
						}
						else
							throw new YamlException($"Template `{t.Key}` uses frames [{start}..{end}] of {resolvedImage}, but only [0..{frameCount - 1}] actually exist");
					}

					var scales = new float[indices.Length];
					var spritesForVariant = new Sprite[indices.Length];
					for (var idxPos = 0; idxPos < indices.Length; idxPos++)
					{
						var j = indices[idxPos];
						var f = allFrames[j];
						var tile = t.Value.Contains(j) ? (DefaultTerrainTileInfo)t.Value[j] : null;
						var tileScale = usingHdImage ? ComputeTileScale(f.Size, gridTileWidth, hdExplicitFactor) : 1f;
						scales[idxPos] = tileScale;

						// The internal z axis is inverted from expectation (negative is closer)
						var zOffset = tile != null ? -tile.ZOffset : 0;
						var zRamp = tile != null ? tile.ZRamp : 1f;
						var offset = new float3(f.Offset, zOffset);
						var type = SheetBuilder.FrameTypeToSheetType(f.Type);

						var s = sheetBuilders[type].Allocate(f.Size, zRamp, offset);
						OpenRA.Graphics.Util.FastCopyIntoChannel(s, f.Data, f.Type);

						if (terrainInfo.EnableDepth && (depthFrames != null || hasEmbeddedDepth))
						{
							var depthFrame = depthFrames != null ? depthFrames[j] : allFrames[j + frameCount];
							var depthType = SheetBuilder.FrameTypeToSheetType(depthFrame.Type);
							var ss = sheetBuilders[depthType].Allocate(depthFrame.Size, zRamp, offset);
							OpenRA.Graphics.Util.FastCopyIntoChannel(ss, depthFrame.Data, depthFrame.Type);
							s = new SpriteWithSecondaryData(s, ss.Sheet, ss.Bounds, ss.Channel);
						}

						spritesForVariant[idxPos] = s;
					}

					variants.Add(spritesForVariant);
					variantScales.Add(scales);
				}

				var allSprites = variants.SelectMany(s => s);
				var allScales = variantScales.SelectMany(s => s).ToArray();

				// Ignore the offsets baked into R8 sprites
				if (terrainInfo.IgnoreTileSpriteOffsets)
					allSprites = allSprites.Select(s => new Sprite(s.Sheet, s.Bounds, s.ZRamp, new float3(float2.Zero, s.Offset.Z), s.Channel, s.BlendMode));

				if ((onMissingImage != null || checkHdOverrides) && variants.Count == 0)
					continue;

				templates.Add(t.Value.Id, new TheaterTemplate(allSprites.ToArray(), allScales, variants.First().Length, templateInfo.Images.Length));
			}

			// 1x1px transparent tile
			var missingDataLength = 1;
			var missingFrameType = SpriteFrameType.Indexed8;
			var missingSheetType = SheetType.Indexed;

			// Avoid creating an indexed sheet if all tiles are BGRA
			var missing = sheetBuilders.FirstOrDefault();
			if (missing.Value != null && missing.Key == SheetType.BGRA)
			{
				missingDataLength = 4;
				missingFrameType = SpriteFrameType.Bgra32;
				missingSheetType = SheetType.BGRA;
			}

			MissingTile = sheetBuilders[missingSheetType].Add(new byte[missingDataLength], missingFrameType, new Size(1, 1));
			foreach (var sb in sheetBuilders.Values)
				sb.Current.ReleaseBuffer();
		}

		public bool HasTileSprite(TerrainTile r, int? variant = null)
		{
			return TileSprite(r, variant) != MissingTile;
		}

		public Sprite TileSprite(TerrainTile r, int? variant = null)
		{
			return TileSprite(r, out _, variant);
		}

		public Sprite TileSprite(TerrainTile r, out float scale, int? variant = null)
		{
			if (!templates.TryGetValue(r.Type, out var template))
			{
				scale = 1f;
				return MissingTile;
			}

			if (r.Index >= template.Stride)
			{
				scale = 1f;
				return MissingTile;
			}

			var start = template.Variants > 1 ? variant ?? random.Next(template.Variants) : 0;
			var index = start * template.Stride + r.Index;
			scale = template.Scales != null && index < template.Scales.Length ? template.Scales[index] : 1f;
			return template.Sprites[index];
		}

		public void Dispose()
		{
			foreach (var sb in sheetBuilders.Values)
				sb.Dispose();
		}
	}
}
