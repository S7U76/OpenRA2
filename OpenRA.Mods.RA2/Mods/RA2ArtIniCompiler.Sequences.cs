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
using OpenRA.Mods.RA2.FileFormats.Mpr;

namespace OpenRA.Mods.RA2.Mods
{
	public sealed partial class RA2ArtIniIndex
	{
		MiniYamlNode BuildInfantrySequence(IReadOnlyFileSystem fs, string actorKey, string imgStem, RA2ArtEntry art, bool isOverlayRebuild = false)
		{
			var shpFile = ResolveSpriteFilename(fs, imgStem, art);
			if (shpFile == null)
				return null;

			// RA2/YR/MO infantry SHPs store N body frames followed by N shadow frames in the second half.
			var hasInfShadow = TryInspectShpFrames(fs, shpFile, out var infMetrics) && infMetrics.TotalFrames >= 16;
			var infShadowHalf = hasInfShadow ? infMetrics.TotalFrames / 2 : 0;

			var children = new List<MiniYamlNode>();
			if (!isOverlayRebuild)
				children.Add(new MiniYamlNode("Inherits", "^Infantry"));
			children.Add(new MiniYamlNode("Defaults", new MiniYaml("", new List<MiniYamlNode>
			{
				new("Filename", shpFile)
			})));

			if (art != null && !string.IsNullOrWhiteSpace(art.SequenceName)
				&& infantrySequences.TryGetValue(art.SequenceName, out var seqDef))
			{
				void MapAction(string ra2Key, string openRaKey, int facings, int tick = 0)
				{
					if (!seqDef.Actions.TryGetValue(ra2Key, out var span))
						return;

					var nodes = new List<MiniYamlNode>();
					if (openRaKey == "prone-stand" && facings > 1)
					{
						// Emit explicit Frames list instead of Start + -Frames so overriding ^ProneInfantry
						// or any base infantry sequence never fails when Frames is absent.
						var step = span.FacingStride > 0 ? span.FacingStride : Math.Max(1, span.Length);
						var frameIndices = Enumerable.Range(0, facings).Select(f => span.Start + f * step).ToArray();
						nodes.Add(new MiniYamlNode("Frames", string.Join(", ", frameIndices)));
						nodes.Add(new MiniYamlNode("Length", "1"));
						nodes.Add(new MiniYamlNode("Facings", facings.ToString(CultureInfo.InvariantCulture)));

						if (hasInfShadow && frameIndices[^1] < infShadowHalf && frameIndices[^1] + infShadowHalf < infMetrics.TotalFrames)
							nodes.Add(new MiniYamlNode("ShadowStart", infShadowHalf.ToString(CultureInfo.InvariantCulture)));
					}
					else
					{
						nodes.Add(new MiniYamlNode("Start", span.Start.ToString(CultureInfo.InvariantCulture)));
						nodes.Add(new MiniYamlNode("Length", span.Length.ToString(CultureInfo.InvariantCulture)));
						if (facings > 1)
						{
							nodes.Add(new("Facings", facings.ToString(CultureInfo.InvariantCulture)));
							if (span.FacingStride > 0 && span.FacingStride != span.Length)
								nodes.Add(new("Stride", span.FacingStride.ToString(CultureInfo.InvariantCulture)));
						}

						if (hasInfShadow && span.Start < infShadowHalf)
						{
							var strideVal = facings > 1 ? Math.Max(span.Length, span.FacingStride) : span.Length;
							var maxBodyFrame = span.Start + (Math.Max(1, facings) - 1) * strideVal + Math.Max(1, span.Length) - 1;
							if (maxBodyFrame < infShadowHalf && maxBodyFrame + infShadowHalf < infMetrics.TotalFrames)
								nodes.Add(new MiniYamlNode("ShadowStart", (span.Start + infShadowHalf).ToString(CultureInfo.InvariantCulture)));
						}
					}

					if (tick > 0)
						nodes.Add(new("Tick", tick.ToString(CultureInfo.InvariantCulture)));

					children.Add(new MiniYamlNode(openRaKey, new MiniYaml("", nodes)));
				}

				MapAction("Ready", "stand", 8);
				MapAction("Walk", "run", 8, 100);
				MapAction("FireUp", "shoot", 8, 80);
				MapAction("Prone", "prone-stand", 8);
				MapAction("Crawl", "prone-run", 8, 100);
				MapAction("FireProne", "prone-shoot", 8, 80);
				MapAction("Down", "liedown", 8);
				MapAction("Up", "standup", 8);
				MapAction("Idle1", "idle1", 1, 120);
				MapAction("Idle2", "idle2", 1, 120);
				MapAction("Die1", "die1", 1, 80);
				MapAction("Die2", "die2", 1, 80);
				MapAction("Cheer", "cheer", 1, 120);
				MapAction("Paradrop", "paradrop", 1);
			}

			children.Add(new MiniYamlNode("icon", new MiniYaml("", new List<MiniYamlNode>
			{
				new("Filename", ResolveCameoFilename(fs, art)),
				new("TilesetFilenames", "")
			})));

			return new MiniYamlNode(actorKey, new MiniYaml("", children));
		}

		readonly record struct ShpFrameMetrics(
			int TotalFrames,
			bool Frame0NonEmpty,
			int FirstNonEmptyFrame,
			int LastNonEmptyFirstHalfFrame,
			int MaxFrameArea,
			int ImageWidth,
			int ImageHeight);

		static bool TryInspectShpFrames(IReadOnlyFileSystem fs, string filename, out ShpFrameMetrics metrics)
		{
			metrics = default;
			if (fs == null || string.IsNullOrWhiteSpace(filename)
				|| !filename.EndsWith(".shp", StringComparison.OrdinalIgnoreCase)
				|| !fs.TryOpen(filename, out var s))
			{
				return false;
			}

			using (s)
			{
				if (s.Length < 8)
					return false;

				using var br = new BinaryReader(s);
				var zero = br.ReadUInt16();
				var imgW = br.ReadUInt16();
				var imgH = br.ReadUInt16();
				var count = br.ReadUInt16();
				if (zero != 0 || count == 0 || s.Length < 8 + count * 24L)
					return false;

				var half = count >= 2 ? count / 2 : count;
				var frame0NonEmpty = false;
				var firstNonEmpty = -1;
				var lastNonEmptyFirstHalf = -1;
				var maxArea = 0;

				for (var i = 0; i < count; i++)
				{
					br.ReadUInt16(); // x
					br.ReadUInt16(); // y
					var cx = br.ReadUInt16();
					var cy = br.ReadUInt16();
					s.Seek(12, SeekOrigin.Current); // flags, radarColor, zero
					var offset = br.ReadUInt32();

					var nonEmpty = cx > 0 && cy > 0 && offset != 0;
					if (i == 0)
						frame0NonEmpty = nonEmpty;
					if (nonEmpty && firstNonEmpty < 0)
						firstNonEmpty = i;
					if (nonEmpty && i < half)
					{
						lastNonEmptyFirstHalf = i;
						var area = cx * cy;
						if (area > maxArea)
							maxArea = area;
					}
				}

				metrics = new ShpFrameMetrics(count, frame0NonEmpty, firstNonEmpty, lastNonEmptyFirstHalf, maxArea, imgW, imgH);
				return true;
			}
		}

		bool TryBuildAnimSequenceNodes(
			IReadOnlyFileSystem fs,
			string animName,
			out List<MiniYamlNode> seqChildren,
			out bool animHasShadow,
			out int animMaxArea,
			out string animPalette,
			out int animTotalFrames,
			int? zOffsetOverride = null,
			bool clearDepthSprite = false,
			int buildingOffX = 0,
			int buildingOffY = 0,
			int buildingOffZ = 0,
			bool lockToLastLoopFrame = false)
		{
			seqChildren = null;
			animHasShadow = false;
			animMaxArea = 0;
			animPalette = null;
			animTotalFrames = 0;
			if (string.IsNullOrWhiteSpace(animName)
				|| animName.Equals("none", StringComparison.OrdinalIgnoreCase)
				|| animName.Equals("dummyanim", StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}

			entries.TryGetValue(animName.Trim(), out var animArt);
			var animStem = ResolveArtImageStem(animName.Trim());
			var animFile = ResolveSpriteFilename(fs, animStem, animArt);
			if (animFile == null)
				return false;

			if (!TryInspectShpFrames(fs, animFile, out var m) || m.FirstNonEmptyFrame < 0)
				return false;

			animTotalFrames = m.TotalFrames;
			var hasShadow = (animArt?.HasShadow ?? false) && m.TotalFrames >= 2;
			if (!hasShadow && animArt != null && animArt.LoopEnd > 0 && m.TotalFrames >= (animArt.LoopEnd + 1) * 2)
				hasShadow = true;

			animHasShadow = hasShadow;
			animMaxArea = m.MaxFrameArea;
			if (TryResolveCustomPalette(fs, animName.Trim(), out var resolvedPal, out _))
				animPalette = resolvedPal;

			var bodyCount = hasShadow ? m.TotalFrames / 2 : m.TotalFrames;
			var shadowStart = hasShadow ? bodyCount : -1;

			var start = Math.Clamp(animArt?.Start ?? 0, 0, Math.Max(0, bodyCount - 1));
			if (start == 0 && !m.Frame0NonEmpty && m.FirstNonEmptyFrame < bodyCount)
				start = m.FirstNonEmptyFrame;

			var length = Math.Max(1, bodyCount - start);
			// Respect RA2 LoopStart..LoopEnd steady-state range so one-shot opening frames (e.g. NATBNK_A 0..8,
			// GAGATE_CT 14) do NOT replay over and over on every idle loop!
			if (animArt != null && animArt.LoopStart > 0 && animArt.LoopEnd >= animArt.LoopStart && animArt.LoopStart < bodyCount)
			{
				start = animArt.LoopStart;
				var clampedEnd = Math.Min(animArt.LoopEnd, bodyCount - 1);
				length = Math.Max(1, clampedEnd - start + 1);
			}
			else if (animArt != null && animArt.LoopEnd >= start && animArt.LoopEnd < bodyCount && (animArt.LoopEnd > 0 || animArt.LoopCount != 0))
			{
				length = Math.Max(1, animArt.LoopEnd - start + 1);
			}

			if (lockToLastLoopFrame && length > 1)
			{
				start = Math.Clamp(start + length - 1, 0, Math.Max(0, bodyCount - 1));
				length = 1;
			}

			var tick = animArt != null && animArt.Rate > 0
				? Math.Clamp((int)Math.Round(1000.0 / Math.Max(1.0, animArt.Rate / 15.0)), 40, 160)
				: 80;

			seqChildren = new List<MiniYamlNode>
			{
				new("Filename", animFile),
				new("Start", start.ToString(CultureInfo.InvariantCulture)),
				new("Length", length.ToString(CultureInfo.InvariantCulture)),
				new("ShadowStart", shadowStart.ToString(CultureInfo.InvariantCulture)),
				new("Tick", tick.ToString(CultureInfo.InvariantCulture))
			};

			// Respect Translucency / Translucent and Flat / Layer=surface so building shield domes & ground grids
			// (IRDMCELL 452x240, NANOGRID 454x228, PROTEFX 332x168, FAAVAL_A 184x94) render cleanly with proper
			// transparency and never sink half-underground in OpenRA's isometric depth buffer!
			var isFlatOrSurface = animArt != null
				&& (animArt.IsFlat || (animArt.Layer ?? "").Equals("surface", StringComparison.OrdinalIgnoreCase));
			var alpha = ResolveAlphaFromArt(animArt);
			if (!string.IsNullOrEmpty(alpha))
				seqChildren.Add(new MiniYamlNode("Alpha", alpha));

			if (clearDepthSprite)
			{
				if (isFlatOrSurface)
				{
					seqChildren.Add(new MiniYamlNode("ZRamp", "1"));
					seqChildren.Add(new MiniYamlNode("Offset", $"{buildingOffX}, {buildingOffY}, {Math.Max(buildingOffZ, 24)}"));
				}
				else if (!lockToLastLoopFrame && m.ImageHeight > 120)
				{
					var liftedZ = Math.Clamp(Math.Max(buildingOffZ, m.ImageHeight / 2 + 24), 45, 400);
					seqChildren.Add(new MiniYamlNode("Offset", $"{buildingOffX}, {buildingOffY}, {liftedZ}"));
				}
			}

			if (zOffsetOverride.HasValue)
			{
				seqChildren.Add(new MiniYamlNode("ZOffset", zOffsetOverride.Value.ToString(CultureInfo.InvariantCulture)));
				// Prevent overlay shadows from rendering IN FRONT of the building body (OpenRA defaults ShadowZOffset to -5)!
				if (shadowStart >= 0)
					seqChildren.Add(new MiniYamlNode("ShadowZOffset", "-2048"));
			}
			if (clearDepthSprite)
				seqChildren.Add(new MiniYamlNode("DepthSprite", ""));

			if (animArt != null && (animArt.IsTheater || animArt.IsNewTheater))
			{
				var animTs = BuildTilesetFilenameNodes(fs, animStem, animArt.IsNewTheater);
				if (animTs.Count > 0)
					seqChildren.Add(new MiniYamlNode("TilesetFilenames", new MiniYaml("", animTs)));
				else
					seqChildren.Add(new MiniYamlNode("TilesetFilenames", ""));
			}
			else
			{
				seqChildren.Add(new MiniYamlNode("TilesetFilenames", ""));
			}

			return true;
		}

		bool TryPickBestBuildingBodyAnim(
			IReadOnlyFileSystem fs,
			RA2ArtEntry art,
			out string chosenAnimName,
			out List<MiniYamlNode> bestIdle,
			out List<MiniYamlNode> bestDamagedIdle,
			out bool chosenHasShadow,
			out int chosenMaxArea)
		{
			chosenAnimName = null;
			bestIdle = null;
			bestDamagedIdle = null;
			chosenHasShadow = false;
			chosenMaxArea = 0;
			if (art == null)
				return false;

			var candidates = new[]
			{
				(art.ActiveAnim, art.ActiveAnimDamaged),
				(art.ActiveAnimTwo, art.ActiveAnimTwoDamaged),
				(art.ActiveAnimThree, art.ActiveAnimThreeDamaged),
				(art.ActiveAnimFour, art.ActiveAnimFourDamaged),
				(art.IdleAnim, art.IdleAnimDamaged),
				(art.SpecialAnim, art.SpecialAnimDamaged),
				(art.SuperAnim, art.SuperAnimDamaged)
			};

			var bestScore = -1L;
			string bestDamagedName = null;

			foreach (var (normalAnim, damagedAnim) in candidates)
			{
				if (!TryBuildAnimSequenceNodes(fs, normalAnim, out var nodes, out var hasShadow, out var maxArea, out _, out _))
					continue;

				// Prefer the main building body animation (Shadow=yes + largest pixel area, e.g. FANANO_A1 over FANANO_C,
				// FAELEV_A over FAELEV_B, GASCEA_B over GASCEA_A).
				var score = (hasShadow ? 10_000_000L : 0L) + maxArea;
				if (score > bestScore)
				{
					bestScore = score;
					chosenAnimName = normalAnim.Trim();
					bestDamagedName = damagedAnim;
					bestIdle = nodes;
					chosenHasShadow = hasShadow;
					chosenMaxArea = maxArea;
				}
			}

			if (bestIdle == null)
				return false;

			if (!TryBuildAnimSequenceNodes(fs, bestDamagedName, out bestDamagedIdle, out _, out _, out _, out _))
				bestDamagedIdle = new List<MiniYamlNode>(bestIdle);

			return true;
		}

		MiniYamlNode BuildBuildingSequence(
			IReadOnlyFileSystem fs,
			string actorKey,
			string imgStem,
			RA2ArtEntry art,
			RA2ActorCompileHint hint,
			Dictionary<string, List<RA2BuildingOverlayRef>> buildingOverlays,
			HashSet<string> actorsWithTurretSeq,
			bool isOverlayRebuild = false)
		{
			var isWall = hint.IsWall;
			var isGate = hint.IsGate || (art?.GateStages ?? 0) > 0;
			var isUpgrade = hint.IsUpgrade;
			var shpFile = ResolveSpriteFilename(fs, imgStem, art);
			if (shpFile == null)
				return null;

			var hasBaseMetrics = TryInspectShpFrames(fs, shpFile, out var baseMetrics);

			var w = art?.FoundationW ?? 2;
			var h = art?.FoundationH ?? 2;
			var offX = (h - w) * 15;
			var offY = -(w + h) * 15 / 2;
			// Add safe depth clearance for tall buildings (Height > 2, e.g. Foehn spires/superweapons) so isodepth.shp
			// never clips tall/wide structures into terrain tiles.
			var extraZ = Math.Clamp(Math.Max(0, (art?.Height ?? 2) - 2) * 8, 0, 80);
			var offZ = (w + h) * 15 / 2 + extraZ;
			if (isUpgrade && hasBaseMetrics && baseMetrics.ImageHeight > 0)
				offZ = Math.Max(offZ, Math.Clamp(baseMetrics.ImageHeight / 2 + 16, 45, 160));

			// PowersUpBuilding= upgrades, 3x1/1x3 Gate=yes structures, and Foundation=Custom (non-rectangular) buildings
			// get diagonally sliced by isodepth.shp; omit DepthSprite on them.
			// For rectangular asymmetric buildings (W != H, e.g. 5x3, 3x5, 4x3, 3x4, 3x2, 6x4), align isodepth.shp's ridge
			// with the front corner via DepthSpriteOffset: (H - W) * 30, 0 (matching vanilla gapile=-30,0 and gaweap=-60,0)!
			var omitDepthSprite = isUpgrade || isGate || (art?.IsCustomFoundation ?? false);
			var defaultChildren = new List<MiniYamlNode>
			{
				new("Filename", shpFile),
				new("Offset", $"{offX}, {offY}, {offZ}"),
				new("DepthSprite", omitDepthSprite ? "" : "isodepth.shp")
			};
			if (!omitDepthSprite && w != h)
				defaultChildren.Add(new MiniYamlNode("DepthSpriteOffset", $"{(h - w) * 30}, 0"));
			if (isUpgrade)
				defaultChildren.Add(new MiniYamlNode("ZOffset", "512"));

			// Emit TilesetFilenames for Theater/NewTheater buildings when theater variants exist in the mounted VFS.
			List<MiniYamlNode> baseTsNodes = null;
			if (art != null && (art.IsTheater || art.IsNewTheater))
			{
				var tsNodes = BuildTilesetFilenameNodes(fs, imgStem, art.IsNewTheater);
				if (tsNodes.Count > 0)
				{
					baseTsNodes = tsNodes;
					defaultChildren.Add(new MiniYamlNode("TilesetFilenames", new MiniYaml("", tsNodes)));
				}
				else if (isOverlayRebuild)
				{
					defaultChildren.Add(new MiniYamlNode("TilesetFilenames", ""));
				}
			}
			else if (isOverlayRebuild)
			{
				defaultChildren.Add(new MiniYamlNode("TilesetFilenames", ""));
			}

			var children = new List<MiniYamlNode>();
			if (!isOverlayRebuild)
				children.Add(new MiniYamlNode("Inherits", isWall ? "^Wall" : "^Structure"));
			children.Add(new MiniYamlNode("Defaults", new MiniYaml("", defaultChildren)));

			// Resolve buildup (make) SHP from explicit Buildup= tag or <imgStem>mk
			var makeStem = !string.IsNullOrWhiteSpace(art?.Buildup)
				? art.Buildup.Trim().ToLowerInvariant()
				: imgStem + "mk";
			var makeFile = ResolveSpriteFilename(fs, makeStem, art);
			if (makeFile == null && !makeStem.Equals(imgStem + "mk", StringComparison.OrdinalIgnoreCase))
				makeFile = ResolveSpriteFilename(fs, imgStem + "mk", art);

			ShpFrameMetrics makeMetrics = default;
			var hasMakeMetrics = makeFile != null && TryInspectShpFrames(fs, makeFile, out makeMetrics);
			var makeBodyFrames = hasMakeMetrics
				? (makeMetrics.TotalFrames >= 2 ? makeMetrics.TotalFrames / 2 : makeMetrics.TotalFrames)
				: 0;

			// Inspect base idle SHP: many Ares/Mental Omega buildings (e.g. Shield Command gascea, gastas,
			// fanano, faharb, faelev, natbnk) ship an all-empty 0x0 base SHP and draw their entire visible body
			// via ActiveAnim / IdleAnim / SpecialAnim / SuperAnim (or the final buildup frame).
			var idleShadowStart = 3;
			string promotedIdleAnimName = null;
			List<MiniYamlNode> resolvedIdle = null;
			List<MiniYamlNode> resolvedDamagedIdle = null;

			if (!isWall && hasBaseMetrics && !baseMetrics.Frame0NonEmpty)
			{
				if (TryPickBestBuildingBodyAnim(fs, art, out var candAnimName, out var candIdle, out var candDamaged, out var candHasShadow, out var candArea))
				{
					// Only promote an ActiveAnim as the main building body if it is an actual structure body (Shadow=yes or large >= 1600px^2),
					// NOT a tiny 12x8 status LED (e.g. FACOMP_A) or powerup glow (FGRAIL_A) when the buildup SHP has the real tower body!
					if (candHasShadow || candArea >= 1600 || !hasMakeMetrics || makeMetrics.LastNonEmptyFirstHalfFrame < 0)
					{
						promotedIdleAnimName = candAnimName;
						resolvedIdle = candIdle;
						resolvedDamagedIdle = candDamaged;
					}
				}

				if (resolvedIdle == null && hasMakeMetrics && makeMetrics.LastNonEmptyFirstHalfFrame >= 0)
				{
					// Fallback (e.g. turret-only buildings like gagun whose base SHP is empty):
					// display the final non-empty body frame of the buildup animation.
					var frameIdx = makeMetrics.LastNonEmptyFirstHalfFrame;
					var shadIdx = makeMetrics.TotalFrames >= 2 && frameIdx + makeBodyFrames < makeMetrics.TotalFrames
						? frameIdx + makeBodyFrames
						: -1;
					resolvedIdle = new List<MiniYamlNode>
					{
						new("Filename", makeFile),
						new("Start", frameIdx.ToString(CultureInfo.InvariantCulture)),
						new("Length", "1"),
						new("ShadowStart", shadIdx.ToString(CultureInfo.InvariantCulture)),
						new("TilesetFilenames", "")
					};
					resolvedDamagedIdle = new List<MiniYamlNode>(resolvedIdle);
				}

				if (resolvedIdle != null)
				{
					children.Add(new MiniYamlNode("idle", new MiniYaml("", resolvedIdle)));
					children.Add(new MiniYamlNode("damaged-idle", new MiniYaml("", resolvedDamagedIdle)));
				}
			}
			else if (!isWall && hasBaseMetrics && isGate && baseMetrics.TotalFrames >= 8)
			{
				// Gate SHPs pack GateStages healthy + GateStages damaged + matching shadow frames (e.g. 64 or 80 frames).
				// Override ^Structure's ShadowStart: 3 so frame 3 isn't rendered as a giant ghost shadow!
				var gateHalf = baseMetrics.TotalFrames / 2;
				var stages = art?.GateStages > 0 ? Math.Min(art.GateStages, gateHalf) : Math.Max(1, gateHalf / 2);
				var dmgStart = Math.Min(stages, gateHalf - 1);
				var dmgShad = Math.Min(gateHalf + dmgStart, baseMetrics.TotalFrames - 1);
				idleShadowStart = gateHalf;
				children.Add(new MiniYamlNode("idle", new MiniYaml("", new List<MiniYamlNode>
				{
					new("Start", "0"),
					new("Length", "1"),
					new("ShadowStart", gateHalf.ToString(CultureInfo.InvariantCulture))
				})));
				children.Add(new MiniYamlNode("damaged-idle", new MiniYaml("", new List<MiniYamlNode>
				{
					new("Start", dmgStart.ToString(CultureInfo.InvariantCulture)),
					new("Length", "1"),
					new("ShadowStart", dmgShad.ToString(CultureInfo.InvariantCulture))
				})));
			}
			else if (!isWall && hasBaseMetrics && baseMetrics.TotalFrames != 6)
			{
				// Adjust ShadowStart / damaged-idle Start for custom buildings whose frame count differs from vanilla 6
				if (baseMetrics.TotalFrames > 6)
				{
					var half = baseMetrics.TotalFrames / 2;
					idleShadowStart = half;
					children.Add(new MiniYamlNode("idle", new MiniYaml("", new List<MiniYamlNode> { new("ShadowStart", half.ToString(CultureInfo.InvariantCulture)) })));
					children.Add(new MiniYamlNode("damaged-idle", new MiniYaml("", new List<MiniYamlNode> { new("Start", "1"), new("ShadowStart", Math.Min(half + 1, baseMetrics.TotalFrames - 1).ToString(CultureInfo.InvariantCulture)) })));
				}
				else if (baseMetrics.TotalFrames >= 4)
				{
					idleShadowStart = 2;
					children.Add(new MiniYamlNode("idle", new MiniYaml("", new List<MiniYamlNode> { new("ShadowStart", "2") })));
					children.Add(new MiniYamlNode("damaged-idle", new MiniYaml("", new List<MiniYamlNode> { new("Start", "1"), new("ShadowStart", "3") })));
				}
				else if (baseMetrics.TotalFrames >= 2)
				{
					idleShadowStart = 1;
					children.Add(new MiniYamlNode("idle", new MiniYaml("", new List<MiniYamlNode> { new("ShadowStart", "1") })));
					children.Add(new MiniYamlNode("damaged-idle", new MiniYaml("", new List<MiniYamlNode> { new("Start", "0"), new("ShadowStart", "1") })));
				}
				else
				{
					idleShadowStart = -1;
					children.Add(new MiniYamlNode("idle", new MiniYaml("", new List<MiniYamlNode> { new("ShadowStart", "-1") })));
					children.Add(new MiniYamlNode("damaged-idle", new MiniYaml("", new List<MiniYamlNode> { new("Start", "0"), new("ShadowStart", "-1") })));
				}
			}

			else if (isOverlayRebuild && !isWall)
			{
				// Explicitly override idle/damaged-idle Filename + TilesetFilenames so stale vanilla sequences
				// (e.g. gaairc's explicit idle Filename: ggairc.shp / SNOW: gaairc.shp) never bleed through!
				var tsOverride = baseTsNodes != null
					? new MiniYamlNode("TilesetFilenames", new MiniYaml("", new List<MiniYamlNode>(baseTsNodes)))
					: new MiniYamlNode("TilesetFilenames", "");
				children.Add(new MiniYamlNode("idle", new MiniYaml("", new List<MiniYamlNode>
				{
					new("Filename", shpFile),
					new("Start", "0"),
					new("Length", "1"),
					new("ShadowStart", "3"),
					tsOverride
				})));
				var tsOverrideDmg = baseTsNodes != null
					? new MiniYamlNode("TilesetFilenames", new MiniYaml("", new List<MiniYamlNode>(baseTsNodes)))
					: new MiniYamlNode("TilesetFilenames", "");
				children.Add(new MiniYamlNode("damaged-idle", new MiniYaml("", new List<MiniYamlNode>
				{
					new("Filename", shpFile),
					new("Start", "1"),
					new("Length", "1"),
					new("ShadowStart", "4"),
					tsOverrideDmg
				})));
			}

			if (isOverlayRebuild && !isWall)
			{
				// Also patch already-emitted idle / damaged-idle (when TotalFrames != 6) with explicit Filename + TilesetFilenames
				foreach (var seqKey in new[] { "idle", "damaged-idle" })
				{
					var sn = children.FirstOrDefault(c => c.Key == seqKey);
					if (sn?.Value?.Nodes != null && !sn.Value.Nodes.Any(c => c.Key == "Filename"))
					{
						sn.Value.Nodes.Insert(0, new MiniYamlNode("Filename", shpFile));
						sn.Value.Nodes.Add(baseTsNodes != null
							? new MiniYamlNode("TilesetFilenames", new MiniYaml("", new List<MiniYamlNode>(baseTsNodes)))
							: new MiniYamlNode("TilesetFilenames", ""));
					}
				}
			}

			// Emit layered building overlays (BibShape + ActiveAnim* + IdleAnim) via WithIdleOverlay
			// NOTE: Do NOT emit SpecialAnim as a looping idle overlay — in RA2/YR SpecialAnim is strictly a triggered
			// action animation (e.g. Hammer Defense NAHAMM_A slam on fire, refinery unload, tank bunker lower).
			if (!isWall && art != null)
			{
				var emittedOverlays = new List<RA2BuildingOverlayRef>();
				var seenAnimNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				if (!string.IsNullOrEmpty(promotedIdleAnimName))
					seenAnimNames.Add(promotedIdleAnimName);

				if (!string.IsNullOrWhiteSpace(art.BibShape))
				{
					var bibFile = ResolveSpriteFilename(fs, art.BibShape.Trim().ToLowerInvariant(), art);
					if (bibFile != null && TryInspectShpFrames(fs, bibFile, out var bm) && bm.Frame0NonEmpty)
					{
						var bibShad = bm.TotalFrames >= 6 ? 3 : (bm.TotalFrames >= 4 ? 2 : (bm.TotalFrames >= 2 ? 1 : -1));
						children.Add(new MiniYamlNode("bib", new MiniYaml("", new List<MiniYamlNode>
						{
							new("Filename", bibFile),
							new("ShadowStart", bibShad.ToString(CultureInfo.InvariantCulture)),
							new("ShadowZOffset", "-2048"),
							new("ZOffset", "-1c511"),
							new("ZRamp", "1"),
							new("DepthSprite", ""),
							new("TilesetFilenames", "")
						})));
						emittedOverlays.Add(new RA2BuildingOverlayRef("bib", null));
					}
				}

				var overlayCandidates = new (string AnimName, int ZAdj)[]
				{
					(art.ActiveAnim, art.ActiveAnimZAdjust),
					(art.ActiveAnimTwo, art.ActiveAnimTwoZAdjust),
					(art.ActiveAnimThree, art.ActiveAnimThreeZAdjust),
					(art.ActiveAnimFour, art.ActiveAnimFourZAdjust),
					(art.IdleAnim, art.IdleAnimZAdjust)
				};

				var gateStageCount = art.GateStages > 0 ? art.GateStages : 16;
				var overlayIdx = 0;
				foreach (var (ovAnim, zAdj) in overlayCandidates)
				{
					if (overlayIdx >= 4 || string.IsNullOrWhiteSpace(ovAnim) || !seenAnimNames.Add(ovAnim.Trim()))
						continue;

					// Negative RA2 ZAdjust draws in front of the building; convert to positive OpenRA ZOffset.
					var ovZ = Math.Clamp(64 + Math.Max(0, -zAdj) * 4, 64, 1536);
					// On Gate=yes buildings, skip flat/gate-door stage overlays (e.g. GAGATE_CT / NAGATE_AT 64 frames)
					// which are open-gate ground tracks that otherwise clash with the closed gate idle frame;
					// keep translucent energy barriers (e.g. YAGATE_A2 7 frames) aligned with the gate base.
					if (isGate)
					{
						var isGateStageOverlay = entries.TryGetValue(ovAnim.Trim(), out var ovArtCheck)
							&& (ovArtCheck.IsFlat
								|| (ResolveSpriteFilename(fs, ResolveArtImageStem(ovAnim.Trim()), ovArtCheck) is string ovShpCheck
									&& TryInspectShpFrames(fs, ovShpCheck, out var ovMCheck)
									&& ovMCheck.TotalFrames >= gateStageCount * 2));
						if (isGateStageOverlay)
							continue;
					}

					if (TryBuildAnimSequenceNodes(
						fs, ovAnim, out var ovNodes, out _, out _, out var ovPal, out _,
						zOffsetOverride: ovZ,
						clearDepthSprite: true,
						buildingOffX: offX,
						buildingOffY: offY,
						buildingOffZ: offZ,
						lockToLastLoopFrame: isGate))
					{
						overlayIdx++;
						var seqName = $"overlay-{overlayIdx}";
						children.Add(new MiniYamlNode(seqName, new MiniYaml("", ovNodes)));
						emittedOverlays.Add(new RA2BuildingOverlayRef(seqName, ovPal));
					}
				}

				if (emittedOverlays.Count > 0)
					buildingOverlays[actorKey] = emittedOverlays;
			}

			// Emit rotating 32-facing SHP turret head sequence for Turret=yes buildings (TurretAnim=GAGUNTUR, etc.)
			if (!isWall && !string.IsNullOrWhiteSpace(hint.TurretAnim) && !hint.TurretAnimIsVoxel)
			{
				var turName = hint.TurretAnim.Trim();
				entries.TryGetValue(turName, out var turArt);
				var turStem = ResolveArtImageStem(turName);
				var turFile = ResolveSpriteFilename(fs, turStem, turArt ?? art);
				if (turFile != null && TryInspectShpFrames(fs, turFile, out var tm) && tm.TotalFrames >= 32)
				{
					var hasTurretShadow = tm.TotalFrames >= 64;
					var turNodes = new List<MiniYamlNode>
					{
						new("Filename", turFile),
						new("Facings", "32"),
						new("Length", "1"),
						new("ShadowStart", hasTurretShadow ? "32" : "-1"),
						new("ZOffset", "512"),
						new("DepthSprite", "")
					};
					// Ensure turret shadows always render BEHIND the building on the ground instead of on top at ZOffset +507!
					if (hasTurretShadow)
						turNodes.Add(new MiniYamlNode("ShadowZOffset", "-2048"));

					var turNewTheater = turArt?.IsNewTheater ?? art?.IsNewTheater ?? false;
					var turTheater = turArt?.IsTheater ?? art?.IsTheater ?? false;
					if (turNewTheater || turTheater)
					{
						var turTs = BuildTilesetFilenameNodes(fs, turStem, turNewTheater);
						if (turTs.Count > 0)
							turNodes.Add(new MiniYamlNode("TilesetFilenames", new MiniYaml("", turTs)));
						else
							turNodes.Add(new MiniYamlNode("TilesetFilenames", ""));
					}
					else
					{
						turNodes.Add(new MiniYamlNode("TilesetFilenames", ""));
					}

					children.Add(new MiniYamlNode("turret", new MiniYaml("", turNodes)));
					actorsWithTurretSeq.Add(actorKey);
				}
			}

			if (makeFile != null)
			{
				// Every RA2/YR/MO *mk.shp stores N buildup frames followed by N shadow frames.
				// Never use Length: * (which plays the shadow half and makes buildings vanish mid-construction!).
				var makeChildren = new List<MiniYamlNode>
				{
					new("Filename", makeFile)
				};

				if (hasMakeMetrics && makeMetrics.TotalFrames >= 2)
				{
					var makeLen = makeBodyFrames;
					if (isGate && art?.GateStages > 0 && makeMetrics.TotalFrames >= art.GateStages * 4)
						makeLen = art.GateStages;
					makeChildren.Add(new MiniYamlNode("Length", makeLen.ToString(CultureInfo.InvariantCulture)));
					makeChildren.Add(new MiniYamlNode("ShadowStart", makeBodyFrames.ToString(CultureInfo.InvariantCulture)));
					makeChildren.Add(new MiniYamlNode("Tick", (makeLen > 35 ? 30 : 40).ToString(CultureInfo.InvariantCulture)));
				}
				else
				{
					makeChildren.Add(new MiniYamlNode("Length", "1"));
					makeChildren.Add(new MiniYamlNode("ShadowStart", "-1"));
					makeChildren.Add(new MiniYamlNode("Tick", "40"));
				}

				if (art != null && (art.IsTheater || art.IsNewTheater))
				{
					var makeTs = BuildTilesetFilenameNodes(fs, makeStem, art.IsNewTheater);
					if (makeTs.Count > 0)
						makeChildren.Add(new MiniYamlNode("TilesetFilenames", new MiniYaml("", makeTs)));
					else
						makeChildren.Add(new MiniYamlNode("TilesetFilenames", ""));
				}
				else
				{
					makeChildren.Add(new MiniYamlNode("TilesetFilenames", ""));
				}

				children.Add(new MiniYamlNode("make", new MiniYaml("", makeChildren)));
			}
			else if (!isWall)
			{
				// Building has no *mk.shp: override ^Structure's Length:25/ShadowStart:25 so it cleanly shows frame 0
				// instead of clamping out-of-bounds frames onto a 4-frame idle SHP.
				if (resolvedIdle != null)
				{
					var fallbackMake = new List<MiniYamlNode>();
					foreach (var n in resolvedIdle)
					{
						if (n.Key == "Length")
							fallbackMake.Add(new MiniYamlNode("Length", "1"));
						else
							fallbackMake.Add(n);
					}

					children.Add(new MiniYamlNode("make", new MiniYaml("", fallbackMake)));
				}
				else
				{
					children.Add(new MiniYamlNode("make", new MiniYaml("", new List<MiniYamlNode>
					{
						new("Start", "0"),
						new("Length", "1"),
						new("ShadowStart", idleShadowStart.ToString(CultureInfo.InvariantCulture)),
						new("Tick", "40")
					})));
				}
			}

			children.Add(new MiniYamlNode("icon", new MiniYaml("", new List<MiniYamlNode>
			{
				new("Filename", ResolveCameoFilename(fs, art)),
				new("Offset", "0, 0"),
				new("TilesetFilenames", "")
			})));

			return new MiniYamlNode(actorKey, new MiniYaml("", children));
		}

		static List<MiniYamlNode> BuildTilesetFilenameNodes(IReadOnlyFileSystem fs, string imgStem, bool isNewTheater)
		{
			var list = new List<MiniYamlNode>();
			if (string.IsNullOrEmpty(imgStem))
				return list;

			foreach (var (tsName, ext, prefix) in Tilesets)
			{
				string matched = null;
				if (isNewTheater && imgStem.Length >= 3)
				{
					var variant = $"{imgStem[0]}{prefix}{imgStem[2..]}.shp";
					if (fs.Exists(variant))
						matched = variant;
				}

				if (matched == null && fs.Exists(imgStem + ext))
					matched = imgStem + ext;

				if (matched != null)
					list.Add(new MiniYamlNode(tsName, matched));
			}

			return list;
		}

		static string ResolveSpriteFilename(IReadOnlyFileSystem fs, string imgStem, RA2ArtEntry art)
		{
			if (string.IsNullOrWhiteSpace(imgStem))
				return null;

			var stem = imgStem.ToLowerInvariant();
			if (fs.Exists(stem + ".shp"))
				return stem + ".shp";
			if (fs.Exists(stem + ".png"))
				return stem + ".png";
			if (fs.Exists(stem + ".dds"))
				return stem + ".dds";

			if (art != null && (art.IsNewTheater || art.IsTheater) && stem.Length >= 3)
			{
				foreach (var (_, ext, prefix) in Tilesets)
				{
					var generic = $"{stem[0]}g{stem[2..]}.shp";
					if (fs.Exists(generic))
						return generic;
					var variant = $"{stem[0]}{prefix}{stem[2..]}.shp";
					if (fs.Exists(variant))
						return variant;
					if (fs.Exists(stem + ext))
						return stem + ext;
				}
			}

			return null;
		}

		public static string ResolvePcxOrCameoFile(IReadOnlyFileSystem fs, string pcxName, string shpName)
		{
			if (fs == null)
				return "xxicon.shp";

			if (!string.IsNullOrWhiteSpace(pcxName))
			{
				var pcx = NormalizePcxName(pcxName);
				if (pcx != null && IsValidPcxInFs(fs, pcx))
					return pcx;
			}

			if (!string.IsNullOrWhiteSpace(shpName))
			{
				var clean = shpName.Trim().ToLowerInvariant();
				if (clean.EndsWith(".pcx", StringComparison.OrdinalIgnoreCase) && IsValidPcxInFs(fs, clean))
					return clean;

				var stem = clean.EndsWith(".shp", StringComparison.OrdinalIgnoreCase) ? clean[..^4] : clean;
				if (fs.Exists(stem + ".pcx") && IsValidPcxInFs(fs, stem + ".pcx"))
					return stem + ".pcx";
				if (fs.Exists(stem + ".shp"))
					return stem + ".shp";
				if (fs.Exists(stem + ".png"))
					return stem + ".png";
				if (fs.Exists(stem + ".dds"))
					return stem + ".dds";
			}

			return "xxicon.shp";
		}

		static string NormalizePcxName(string raw)
		{
			if (string.IsNullOrWhiteSpace(raw))
				return null;

			var clean = raw.Trim().ToLowerInvariant();
			if (clean == "none")
				return null;

			return clean.EndsWith(".pcx", StringComparison.OrdinalIgnoreCase) ? clean : clean + ".pcx";
		}

		static bool IsValidPcxInFs(IReadOnlyFileSystem fs, string filename)
		{
			if (!fs.TryOpen(filename, out var s))
				return false;

			using (s)
			{
				if (s.Length < 128)
					return false;

				var b0 = s.ReadByte();
				var b1 = s.ReadByte();
				var b2 = s.ReadByte();
				var b3 = s.ReadByte();
				return b0 == 0x0A && (b2 == 0 || b2 == 1) && b3 == 8;
			}
		}

		static string ResolvePcxCameoFilename(IReadOnlyFileSystem fs, RA2ArtEntry art)
		{
			if (art == null)
				return null;

			foreach (var raw in new[] { art.CameoPcx, art.AltCameoPcx })
			{
				var pcx = NormalizePcxName(raw);
				if (pcx != null && IsValidPcxInFs(fs, pcx))
					return pcx;
			}

			return null;
		}

		static string ResolveCameoFilename(IReadOnlyFileSystem fs, RA2ArtEntry art)
		{
			if (art != null)
			{
				var pcx = ResolvePcxCameoFilename(fs, art);
				if (pcx != null)
					return pcx;

				foreach (var raw in new[] { art.Cameo, art.AltCameo })
				{
					if (string.IsNullOrWhiteSpace(raw))
						continue;

					var clean = raw.Trim().ToLowerInvariant();
					if (clean.EndsWith(".pcx", StringComparison.OrdinalIgnoreCase) && IsValidPcxInFs(fs, clean))
						return clean;

					var stem = clean.EndsWith(".shp", StringComparison.OrdinalIgnoreCase) ? clean[..^4] : clean;
					if (fs.Exists(stem + ".pcx") && IsValidPcxInFs(fs, stem + ".pcx"))
						return stem + ".pcx";
					if (fs.Exists(stem + ".shp"))
						return stem + ".shp";
					if (fs.Exists(stem + ".png"))
						return stem + ".png";
					if (fs.Exists(stem + ".dds"))
						return stem + ".dds";
				}
			}

			return "xxicon.shp";
		}

		/// <summary>
		/// Reads the TS/RA2 SHP header of pips.shp to locate the 3 consecutive small (<=4x6)
		/// green/yellow/red unit health pip frames (frames 15..17 in vanilla RA2/YR, 16..18 in Mental Omega).
		/// </summary>
		static int? DetectShiftedUnitHealthPipStart(IReadOnlyFileSystem fs)
		{
			if (fs == null || !fs.TryOpen("pips.shp", out var s))
				return null;

			using (s)
			{
				if (s.Length < 8)
					return null;

				using var br = new BinaryReader(s);
				var zero = br.ReadUInt16();
				var imgW = br.ReadUInt16();
				var imgH = br.ReadUInt16();
				var count = br.ReadUInt16();
				if (zero != 0 || count < 18 || s.Length < 8 + count * 24L)
					return null;

				var widths = new ushort[count];
				var heights = new ushort[count];
				for (var i = 0; i < count; i++)
				{
					br.ReadUInt16(); // x
					br.ReadUInt16(); // y
					widths[i] = br.ReadUInt16();
					heights[i] = br.ReadUInt16();
					s.Seek(16, SeekOrigin.Current); // flags, padding, dataOffset
				}

				static bool IsHealthPipSize(ushort w, ushort h) => w > 0 && w <= 4 && h > 0 && h <= 6;

				// Fast path: vanilla RA2/YR layout at 15..17
				if (IsHealthPipSize(widths[15], heights[15])
					&& IsHealthPipSize(widths[16], heights[16])
					&& IsHealthPipSize(widths[17], heights[17]))
					return 15;

				// Search nearby frames (14..count-3) for 3 consecutive unit health pips
				for (var i = 14; i + 2 < count; i++)
				{
					if (IsHealthPipSize(widths[i], heights[i])
						&& IsHealthPipSize(widths[i + 1], heights[i + 1])
						&& IsHealthPipSize(widths[i + 2], heights[i + 2]))
						return i;
				}
			}

			return null;
		}

		static bool IsYes(string value)
		{
			return value.Equals("yes", StringComparison.OrdinalIgnoreCase)
				|| value.Equals("true", StringComparison.OrdinalIgnoreCase)
				|| value == "1";
		}
	}
}
