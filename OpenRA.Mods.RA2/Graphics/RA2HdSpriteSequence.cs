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
using System.Globalization;
using System.IO;
using System.Linq;
using OpenRA.FileSystem;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Graphics;
using OpenRA.Mods.Common.SpriteLoaders;
using OpenRA.Mods.RA2.Mods;
using OpenRA.Primitives;

namespace OpenRA.Mods.RA2.Graphics
{
	/// <summary>
	/// Shared helper for resolving HD PNG/DDS replacements and auto-detecting 2x/4x scale factors.
	/// </summary>
	public static class RA2HdAssetHelper
	{
		static readonly (string Suffix, float? ExplicitScale)[] HdCandidates =
		{
			("@4x.png", 4f),
			("@4x.dds", 4f),
			("@2x.png", 2f),
			("@2x.dds", 2f),
			(".png", null),
			(".dds", null),
		};

		public static bool IsHdRasterExtension(string filename)
		{
			if (string.IsNullOrEmpty(filename))
				return false;

			return filename.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
				|| filename.EndsWith(".dds", StringComparison.OrdinalIgnoreCase);
		}

		/// <summary>
		/// Attempts to find a higher-priority HD PNG/DDS replacement from the active external mod.
		/// Returns false when no external mod is active (preserving 100% vanilla behavior).
		/// </summary>
		public static bool TryResolveHdReplacement(
			IReadOnlyFileSystem fs,
			string requestedFilename,
			out string hdFilename,
			out float? explicitScale,
			bool requireExternalModPackage = true)
		{
			hdFilename = null;
			explicitScale = null;

			if (fs == null || string.IsNullOrWhiteSpace(requestedFilename))
				return false;

			if (requireExternalModPackage && (RA2ExternalModManager.ActiveMod == null || !RA2ExternalModManager.HasActiveModHdRasterFiles))
				return false;

			// Strip explicit mount prefix like "ra2|bits/cameos/foo.shp" so mod overrides can match by filename or subpath.
			var unprefixed = requestedFilename;
			var pipeIdx = unprefixed.IndexOf('|');
			if (pipeIdx >= 0 && pipeIdx + 1 < unprefixed.Length)
				unprefixed = unprefixed[(pipeIdx + 1)..];

			var baseFileName = Path.GetFileName(unprefixed);
			var stem = Path.GetFileNameWithoutExtension(baseFileName);
			var relStem = Path.ChangeExtension(unprefixed, null);

			var searchStems = new List<string>(3);
			if (!string.IsNullOrEmpty(relStem) && !relStem.Equals(stem, StringComparison.OrdinalIgnoreCase))
				searchStems.Add(relStem);
			if (!string.IsNullOrEmpty(stem))
				searchStems.Add(stem);
			if (!string.IsNullOrEmpty(baseFileName))
				searchStems.Add(baseFileName);

			foreach (var candidateStem in searchStems)
			{
				foreach (var (suffix, scale) in HdCandidates)
				{
					var candidate = candidateStem + suffix;
					if (requireExternalModPackage && !RA2ExternalModManager.ContainsActiveModHdRasterFile(candidate))
						continue;

					if (!fs.TryGetPackageContaining(candidate, out var pkg, out _))
						continue;

					if (requireExternalModPackage && !RA2ExternalModManager.IsExternalModPackage(pkg))
						continue;

					// Verify PNG/DDS magic bytes so 32-bit MIX CRC hash collisions never hijack sprites.
					if (!HasValidHdMagic(pkg, candidate))
						continue;

					hdFilename = candidate;
					explicitScale = scale;
					return true;
				}
			}

			return false;
		}

		static bool HasValidHdMagic(IReadOnlyPackage pkg, string candidate)
		{
			using var s = pkg.GetStream(candidate);
			if (s == null || s.Length < 4)
				return false;

			var magic = s.ReadUInt32();
			if (candidate.EndsWith(".dds", StringComparison.OrdinalIgnoreCase))
				return magic == 0x20534444; // "DDS "
			if (candidate.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
				return magic == 0x474E5089; // "\x89PNG"
			return false;
		}

		/// <summary>
		/// Detects the HD scale factor (e.g. 2f for 2x, 4f for 4x) from explicit suffix, mod metadata,
		/// PNG embedded metadata, or frame size ratio vs the original base sprite.
		/// </summary>
		public static float DetectHdScaleFactor(
			IReadOnlyFileSystem fs,
			ISpriteLoader[] loaders,
			string originalFilename,
			string hdFilename,
			float? explicitScale)
		{
			if (explicitScale.HasValue && explicitScale.Value > 0f)
				return explicitScale.Value;

			var modOverride = RA2ExternalModManager.ActiveMod?.HdScaleOverride;
			if (modOverride.HasValue && modOverride.Value > 0f)
				return modOverride.Value;

			if (fs == null || loaders == null || string.IsNullOrEmpty(hdFilename))
				return 1f;

			if (!TryLoadFirstFrame(fs, loaders, hdFilename, out var hdFrame, out var hdMeta))
				return 1f;

			// Check optional embedded PNG metadata ("HdScale": "2" or "4")
			var pngMeta = hdMeta?.GetOrDefault<PngSheetMetadata>();
			if (pngMeta != null
				&& pngMeta.Metadata.TryGetValue("HdScale", out var metaScaleStr)
				&& float.TryParse(metaScaleStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var metaScale)
				&& metaScale > 0f)
			{
				return metaScale;
			}

			// Compare against original base sprite dimensions if available
			if (!string.IsNullOrEmpty(originalFilename)
				&& !originalFilename.Equals(hdFilename, StringComparison.OrdinalIgnoreCase)
				&& TryLoadFirstFrame(fs, loaders, originalFilename, out var baseFrame, out _))
			{
				var ratio = ComputeCleanRatio(hdFrame.FrameSize, baseFrame.FrameSize);
				if (ratio > 1f)
					return ratio;
			}

			// Fallback for RA2/YR cameos (*icon.shp / *icnh.shp) whose standard 1x size is 60x48
			var baseName = Path.GetFileNameWithoutExtension(originalFilename ?? hdFilename) ?? "";
			if (baseName.EndsWith("icon", StringComparison.OrdinalIgnoreCase)
				|| baseName.EndsWith("icnh", StringComparison.OrdinalIgnoreCase))
			{
				var cameoRatio = ComputeCleanRatio(hdFrame.FrameSize, new Size(60, 48));
				if (cameoRatio > 1f)
					return cameoRatio;
			}

			return 1f;
		}

		public static float ComputeCleanRatio(Size hdSize, Size baseSize)
		{
			if (baseSize.Width <= 0 || baseSize.Height <= 0 || hdSize.Width <= baseSize.Width || hdSize.Height <= baseSize.Height)
				return 1f;

			var rw = hdSize.Width / (float)baseSize.Width;
			var rh = hdSize.Height / (float)baseSize.Height;

			if (rw < 1.5f || rh < 1.5f)
				return 1f;

			// Snap clean integer HD factors (2x, 3x, 4x, 8x) when aspect ratio matches closely
			var avg = (rw + rh) * 0.5f;
			if (Math.Abs(rw - rh) <= 0.35f)
			{
				foreach (var candidate in new[] { 2f, 3f, 4f, 6f, 8f })
					if (Math.Abs(avg - candidate) <= 0.12f)
						return candidate;

				return avg;
			}

			return 1f;
		}

		static bool TryLoadFirstFrame(
			IReadOnlyFileSystem fs,
			ISpriteLoader[] loaders,
			string filename,
			out ISpriteFrame firstFrame,
			out TypeDictionary metadata)
		{
			firstFrame = null;
			metadata = null;

			if (!fs.TryOpen(filename, out var stream))
				return false;

			using (stream)
			{
				var raw = stream.ReadAllBytes();
				using var ms = new MemoryStream(raw, writable: false);
				foreach (var loader in loaders)
				{
					ms.Position = 0;
					if (loader.TryParseSprite(ms, filename, out var frames, out metadata) && frames != null && frames.Length > 0)
					{
						firstFrame = frames[0];
						return true;
					}
				}
			}

			return false;
		}
	}

	/// <summary>
	/// Sprite sequence loader supporting RA2 tileset variants AND automatic HD PNG/DDS replacement with 2x/4x scale detection.
	/// </summary>
	public class RA2HdSpriteSequenceLoader : TilesetSpecificSpriteSequenceLoader
	{
		public RA2HdSpriteSequenceLoader(ModData modData)
			: base(modData) { }

		public override ISpriteSequence CreateSequence(ModData modData, string tileSet, SpriteCache cache, string image, string sequence, MiniYaml data, MiniYaml defaults)
		{
			return new RA2HdSpriteSequence(cache, this, image, sequence, data, defaults);
		}
	}

	[Desc("Tileset-specific sprite sequence with automatic HD PNG/DDS override and 2x/4x scale compensation.")]
	public class RA2HdSpriteSequence : TilesetSpecificSpriteSequence
	{
		float detectedHdFactor = 1f;

		protected override int ShadowNormalizePaletteIndex => 1;

		public RA2HdSpriteSequence(SpriteCache cache, ISpriteSequenceLoader loader, string image, string sequence, MiniYaml data, MiniYaml defaults)
			: base(cache, loader, image, sequence, data, defaults) { }

		protected override IEnumerable<ReservationInfo> ParseFilenames(ModData modData, string tileset, int[] frames, MiniYaml data, MiniYaml defaults)
		{
			var baseInfos = base.ParseFilenames(modData, tileset, frames, data, defaults).ToList();
			return ResolveHdReservations(modData, baseInfos);
		}

		protected override IEnumerable<ReservationInfo> ParseCombineFilenames(ModData modData, string tileset, int[] frames, MiniYaml data)
		{
			var baseInfos = base.ParseCombineFilenames(modData, tileset, frames, data).ToList();
			return ResolveHdReservations(modData, baseInfos);
		}

		IEnumerable<ReservationInfo> ResolveHdReservations(ModData modData, List<ReservationInfo> baseInfos)
		{
			if (modData == null || RA2ExternalModManager.ActiveMod == null)
				return baseInfos;

			var results = new List<ReservationInfo>(baseInfos.Count);
			foreach (var info in baseInfos)
			{
				if (!string.IsNullOrEmpty(info.Filename)
					&& RA2HdAssetHelper.TryResolveHdReplacement(modData.DefaultFileSystem, info.Filename, out var hdFile, out var explicitScale))
				{
					var factor = RA2HdAssetHelper.DetectHdScaleFactor(
						modData.DefaultFileSystem,
						modData.SpriteLoaders,
						info.Filename,
						hdFile,
						explicitScale);

					if (factor > detectedHdFactor)
						detectedHdFactor = factor;

					results.Add(new ReservationInfo(hdFile, info.LoadFrames, info.Frames, info.Location));
				}
				else
				{
					results.Add(info);
				}
			}

			return results;
		}

		public override void ResolveSprites(SpriteCache cache)
		{
			// Scale YAML 1x offsets up into HD pixel coordinates before base ResolveSprites combines them with HD frame offsets,
			// so GetScale() (= scale / detectedHdFactor) renders the sprite at the exact original in-world position and footprint.
			if (detectedHdFactor > 1f)
			{
				foreach (var reservation in spritesToLoad)
					reservation.Offset = detectedHdFactor * reservation.Offset;
			}

			base.ResolveSprites(cache);
		}

		protected override float GetScale()
		{
			return detectedHdFactor > 1f ? scale / detectedHdFactor : scale;
		}
	}
}
