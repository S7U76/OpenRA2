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
	/// <summary>
	/// Dynamic compiler for art.ini / artmd.ini / artmo.ini generating OpenRA Sequences and ModelSequences MiniYaml.
	/// </summary>
	public sealed partial class RA2ArtIniIndex
	{
		static readonly (string Tileset, string Ext, char Prefix)[] Tilesets =
		{
			("TEMPERATE", ".tem", 't'),
			("SNOW", ".sno", 'a'),
			("URBAN", ".urb", 'u'),
			("DESERT", ".des", 'd'),
			("LUNAR", ".lun", 'l'),
			("NEWURBAN", ".ubn", 'n')
		};

		static readonly HashSet<string> InfantrySequenceKeys = new(StringComparer.OrdinalIgnoreCase)
		{
			"Ready", "Guard", "Prone", "Walk", "FireUp", "Down", "Crawl", "Up",
			"FireProne", "Idle1", "Idle2", "Die1", "Die2", "Die3", "Die4", "Die5",
			"Tread", "Swim", "WetAttack", "WetIdle1", "WetIdle2", "WetDie1", "WetDie2",
			"Cheer", "Panic", "Paradrop", "Deploy", "Deployed", "DeployedFire", "DeployedIdle", "Undeploy"
		};

		readonly Dictionary<string, RA2ArtEntry> entries = new(StringComparer.OrdinalIgnoreCase);
		readonly Dictionary<string, RA2InfantrySequenceDef> infantrySequences = new(StringComparer.OrdinalIgnoreCase);

		public int EntryCount => entries.Count;
		public int InfantrySequenceCount => infantrySequences.Count;

		public static RA2ArtIniIndex Parse(IEnumerable<MprIniDocument> artDocs)
		{
			var index = new RA2ArtIniIndex();
			if (artDocs == null)
				return index;

			foreach (var doc in artDocs)
			{
				if (doc == null)
					continue;

				foreach (var sec in doc.Sections)
				{
					if (sec.Entries.Count == 0 || string.IsNullOrWhiteSpace(sec.Name))
						continue;

					if (IsInfantrySequenceSection(sec))
					{
						index.MergeInfantrySequence(sec);
						continue;
					}

					index.MergeArtEntry(sec);
				}
			}

			return index;
		}

		static bool IsInfantrySequenceSection(MprIniSection sec)
		{
			var seqHits = 0;
			foreach (var e in sec.Entries)
			{
				if (InfantrySequenceKeys.Contains(e.Key))
					seqHits++;
			}

			return seqHits >= 3 && sec.GetValueOrDefault("Voxel") == null && sec.GetValueOrDefault("Foundation") == null;
		}

		void MergeInfantrySequence(MprIniSection sec)
		{
			if (!infantrySequences.TryGetValue(sec.Name, out var def))
			{
				def = new RA2InfantrySequenceDef { Name = sec.Name };
				infantrySequences[sec.Name] = def;
			}

			foreach (var e in sec.Entries)
			{
				if (!InfantrySequenceKeys.Contains(e.Key))
					continue;

				var parts = e.Value.Split(',');
				if (parts.Length < 2)
					continue;

				if (int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var start)
					&& int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count))
				{
					var stride = parts.Length >= 3 && int.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s)
						? s
						: count;
					def.Actions[e.Key] = new RA2InfantryActionSpan(Math.Max(0, start), Math.Max(1, count), Math.Max(0, stride));
				}
			}
		}

		void MergeArtEntry(MprIniSection sec)
		{
			if (!entries.TryGetValue(sec.Name, out var entry))
			{
				entry = new RA2ArtEntry { SectionName = sec.Name };
				entries[sec.Name] = entry;
			}

			foreach (var e in sec.Entries)
			{
				var key = e.Key;
				var val = e.Value?.Trim() ?? "";
				if (string.IsNullOrEmpty(val))
					continue;

				if (key.Equals("Image", StringComparison.OrdinalIgnoreCase)) entry.Image = val;
				else if (key.Equals("Voxel", StringComparison.OrdinalIgnoreCase)) entry.IsVoxel = IsYes(val);
				else if (key.Equals("Sequence", StringComparison.OrdinalIgnoreCase)) entry.SequenceName = val;
				else if (key.Equals("Cameo", StringComparison.OrdinalIgnoreCase)) entry.Cameo = val;
				else if (key.Equals("AltCameo", StringComparison.OrdinalIgnoreCase)) entry.AltCameo = val;
				else if (key.Equals("CameoPCX", StringComparison.OrdinalIgnoreCase)) entry.CameoPcx = val;
				else if (key.Equals("AltCameoPCX", StringComparison.OrdinalIgnoreCase)) entry.AltCameoPcx = val;
				else if (key.Equals("Foundation", StringComparison.OrdinalIgnoreCase))
				{
					entry.FoundationRaw = val;
					if (val.Equals("Custom", StringComparison.OrdinalIgnoreCase))
					{
						entry.IsCustomFoundation = true;
					}
					else if (TryParseFoundation(val, out var w, out var h))
					{
						entry.FoundationW = w;
						entry.FoundationH = h;
					}
				}
				else if (key.Equals("Foundation.X", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var fx) && fx >= 1 && fx <= 16)
				{
					entry.FoundationW = fx;
					entry.IsCustomFoundation = true;
				}
				else if (key.Equals("Foundation.Y", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var fy) && fy >= 1 && fy <= 16)
				{
					entry.FoundationH = fy;
					entry.IsCustomFoundation = true;
				}
				else if (key.StartsWith("Foundation.", StringComparison.OrdinalIgnoreCase) && key.Length > 11 && char.IsDigit(key[11]))
				{
					var cParts = val.Split(',');
					if (cParts.Length >= 2
						&& int.TryParse(cParts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cx)
						&& int.TryParse(cParts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cy))
					{
						entry.CustomFoundationCells.Add((cx, cy));
					}
				}
				else if (key.Equals("PrimaryFireFLH", StringComparison.OrdinalIgnoreCase)) entry.PrimaryFireFLH = val;
				else if (key.Equals("SecondaryFireFLH", StringComparison.OrdinalIgnoreCase)) entry.SecondaryFireFLH = val;
				else if (key.Equals("ElitePrimaryFireFLH", StringComparison.OrdinalIgnoreCase)) entry.ElitePrimaryFireFLH = val;
				else if (key.Equals("EliteSecondaryFireFLH", StringComparison.OrdinalIgnoreCase)) entry.EliteSecondaryFireFLH = val;
				else if (key.Equals("TurretOffset", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var toff)) entry.TurretOffset = toff;
				else if (key.Equals("Theater", StringComparison.OrdinalIgnoreCase)) entry.IsTheater = IsYes(val);
				else if (key.Equals("NewTheater", StringComparison.OrdinalIgnoreCase)) entry.IsNewTheater = IsYes(val);
				else if (key.Equals("Remapable", StringComparison.OrdinalIgnoreCase)) entry.Remapable = IsYes(val);
				else if (key.Equals("Shadow", StringComparison.OrdinalIgnoreCase)) entry.HasShadow = IsYes(val);
				else if (key.Equals("Height", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var h)) entry.Height = h;
				else if (key.Equals("ZAdjust", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var za)) entry.ZAdjust = za;
				else if (key.Equals("Rate", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rate)) entry.Rate = rate;
				else if (key.Equals("Start", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var st)) entry.Start = st;
				else if (key.Equals("LoopStart", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ls)) entry.LoopStart = ls;
				else if (key.Equals("LoopEnd", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var le)) entry.LoopEnd = le;
				else if (key.Equals("LoopCount", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var lc)) entry.LoopCount = lc;
				else if (key.Equals("GateStages", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var gs)) entry.GateStages = gs;
				else if (key.Equals("Translucency", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tr)) entry.Translucency = tr;
				else if (key.Equals("Translucent", StringComparison.OrdinalIgnoreCase)) entry.Translucent = IsYes(val);
				else if (key.Equals("Flat", StringComparison.OrdinalIgnoreCase)) entry.IsFlat = IsYes(val);
				else if (key.Equals("YDrawOffset", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ydo)) entry.YDrawOffset = ydo;
				else if (key.Equals("Report", StringComparison.OrdinalIgnoreCase)) entry.Report = val;
				else if (key.Equals("StartSound", StringComparison.OrdinalIgnoreCase)) entry.StartSound = val;
				else if (key.Equals("TrailerAnim", StringComparison.OrdinalIgnoreCase)) entry.TrailerAnim = val;
				else if (key.Equals("CustomPalette", StringComparison.OrdinalIgnoreCase) || key.Equals("Palette", StringComparison.OrdinalIgnoreCase)) entry.CustomPalette = val;
				else if (key.Equals("Layer", StringComparison.OrdinalIgnoreCase)) entry.Layer = val;
				else if (key.Equals("Buildup", StringComparison.OrdinalIgnoreCase)) entry.Buildup = val;
				else if (key.Equals("BibShape", StringComparison.OrdinalIgnoreCase)) entry.BibShape = val;
				else if (key.Equals("ActiveAnim", StringComparison.OrdinalIgnoreCase)) entry.ActiveAnim = val;
				else if (key.Equals("ActiveAnimDamaged", StringComparison.OrdinalIgnoreCase)) entry.ActiveAnimDamaged = val;
				else if (key.Equals("ActiveAnimZAdjust", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var az1)) entry.ActiveAnimZAdjust = az1;
				else if (key.Equals("ActiveAnimTwo", StringComparison.OrdinalIgnoreCase)) entry.ActiveAnimTwo = val;
				else if (key.Equals("ActiveAnimTwoDamaged", StringComparison.OrdinalIgnoreCase)) entry.ActiveAnimTwoDamaged = val;
				else if (key.Equals("ActiveAnimTwoZAdjust", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var az2)) entry.ActiveAnimTwoZAdjust = az2;
				else if (key.Equals("ActiveAnimThree", StringComparison.OrdinalIgnoreCase)) entry.ActiveAnimThree = val;
				else if (key.Equals("ActiveAnimThreeDamaged", StringComparison.OrdinalIgnoreCase)) entry.ActiveAnimThreeDamaged = val;
				else if (key.Equals("ActiveAnimThreeZAdjust", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var az3)) entry.ActiveAnimThreeZAdjust = az3;
				else if (key.Equals("ActiveAnimFour", StringComparison.OrdinalIgnoreCase)) entry.ActiveAnimFour = val;
				else if (key.Equals("ActiveAnimFourDamaged", StringComparison.OrdinalIgnoreCase)) entry.ActiveAnimFourDamaged = val;
				else if (key.Equals("ActiveAnimFourZAdjust", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var az4)) entry.ActiveAnimFourZAdjust = az4;
				else if (key.Equals("IdleAnim", StringComparison.OrdinalIgnoreCase)) entry.IdleAnim = val;
				else if (key.Equals("IdleAnimDamaged", StringComparison.OrdinalIgnoreCase)) entry.IdleAnimDamaged = val;
				else if (key.Equals("IdleAnimZAdjust", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var iz)) entry.IdleAnimZAdjust = iz;
				else if (key.Equals("SpecialAnim", StringComparison.OrdinalIgnoreCase)) entry.SpecialAnim = val;
				else if (key.Equals("SpecialAnimDamaged", StringComparison.OrdinalIgnoreCase)) entry.SpecialAnimDamaged = val;
				else if (key.Equals("SpecialAnimZAdjust", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var spz)) entry.SpecialAnimZAdjust = spz;
				else if (key.Equals("SuperAnim", StringComparison.OrdinalIgnoreCase)) entry.SuperAnim = val;
				else if (key.Equals("SuperAnimDamaged", StringComparison.OrdinalIgnoreCase)) entry.SuperAnimDamaged = val;
				else if (key.Equals("SuperAnimZAdjust", StringComparison.OrdinalIgnoreCase) && int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var suz)) entry.SuperAnimZAdjust = suz;
				else if (key.Equals("AlphaImage", StringComparison.OrdinalIgnoreCase)) entry.AlphaImage = val;
			}
		}

		public bool TryGet(string key, out RA2ArtEntry entry)
		{
			entry = null;
			if (string.IsNullOrWhiteSpace(key))
				return false;

			return entries.TryGetValue(key.Trim(), out entry);
		}

		public string ResolveArtImageStem(string actorId, string rulesImageOverride = null)
		{
			var current = !string.IsNullOrWhiteSpace(rulesImageOverride) ? rulesImageOverride.Trim() : actorId.Trim();
			for (var depth = 0; depth < 4; depth++)
			{
				if (entries.TryGetValue(current, out var e) && !string.IsNullOrWhiteSpace(e.Image)
					&& !e.Image.Equals(current, StringComparison.OrdinalIgnoreCase))
				{
					current = e.Image.Trim();
				}
				else
				{
					break;
				}
			}

			return current.ToLowerInvariant();
		}

		public static bool TryParseFoundation(string raw, out int w, out int h)
		{
			w = 1;
			h = 1;
			if (string.IsNullOrWhiteSpace(raw))
				return false;

			var parts = raw.Trim().ToLowerInvariant().Split('x');
			if (parts.Length == 2
				&& int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pw)
				&& int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ph)
				&& pw >= 1 && pw <= 16 && ph >= 1 && ph <= 16)
			{
				w = pw;
				h = ph;
				return true;
			}

			return false;
		}

		public static bool TryConvertFlhToLocalOffset(string rawFlh, out string localOffset)
		{
			localOffset = null;
			if (string.IsNullOrWhiteSpace(rawFlh))
				return false;

			var parts = rawFlh.Split(',');
			if (parts.Length < 3)
				return false;

			if (!int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var f)
				|| !int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)
				|| !int.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var h))
				return false;

			// Convert RA2 FLH leptons to OpenRA WVec (Forward, Right=-Left, Up) using RA2's ~4x WDist scale.
			var ox = Math.Clamp(f * 4, -4096, 4096);
			var oy = Math.Clamp(-l * 4, -4096, 4096);
			var oz = Math.Clamp(h * 4, -4096, 4096);
			localOffset = $"{ox},{oy},{oz}";
			return true;
		}

		public bool TryResolveCustomPalette(IReadOnlyFileSystem fs, string animOrArtKey, out string paletteId, out string palFilename)
		{
			paletteId = null;
			palFilename = null;
			if (fs == null || string.IsNullOrWhiteSpace(animOrArtKey))
				return false;

			if (!entries.TryGetValue(animOrArtKey.Trim(), out var entry) || string.IsNullOrWhiteSpace(entry.CustomPalette))
				return false;

			var raw = entry.CustomPalette.Trim().ToLowerInvariant();
			if (raw == "none" || raw == "anim.pal" || raw == "anim")
				return false;

			var file = raw.EndsWith(".pal", StringComparison.OrdinalIgnoreCase) ? raw : raw + ".pal";
			if (!fs.Exists(file))
				return false;

			var stem = file[..^4];
			var safe = new string(stem.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
			if (string.IsNullOrEmpty(safe))
				return false;

			paletteId = $"modpal_{safe}";
			palFilename = file;
			return true;
		}

		public bool HasValidAnimSprite(IReadOnlyFileSystem fs, string animId)
		{
			if (fs == null || string.IsNullOrWhiteSpace(animId)
				|| animId.Equals("none", StringComparison.OrdinalIgnoreCase)
				|| animId.Equals("dummyanim", StringComparison.OrdinalIgnoreCase))
				return false;

			entries.TryGetValue(animId.Trim(), out var art);
			var stem = ResolveArtImageStem(animId.Trim());
			return ResolveSpriteFilename(fs, stem, art) != null;
		}

		static string ResolveAlphaFromArt(RA2ArtEntry art)
		{
			if (art == null)
				return null;
			if (art.Translucency >= 75)
				return "0.25";
			if (art.Translucency >= 50 || art.Translucent)
				return "0.5";
			if (art.Translucency >= 25)
				return "0.75";
			return null;
		}

		public Dictionary<string, string> CollectAllCustomPalettes(IReadOnlyFileSystem fs)
		{
			var pals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			if (fs == null)
				return pals;

			foreach (var kv in entries)
			{
				if (TryResolveCustomPalette(fs, kv.Key, out var palId, out var palFile))
					pals[palId] = palFile;
			}

			return pals;
		}

		public RA2CompiledArtResult Compile(
			IReadOnlyFileSystem fs,
			IEnumerable<RA2ActorCompileHint> actors,
			IEnumerable<string> animationIds,
			HashSet<string> existingSequenceImages,
			HashSet<string> existingModelImages,
			RA2ExternalModMode mode,
			Dictionary<string, string> existingSequenceIcons = null,
			HashSet<string> baseActorsWithIdleOverlay = null)
		{
			var seqNodes = new List<MiniYamlNode>();
			var modelNodes = new List<MiniYamlNode>();
			var emittedSeq = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var emittedModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var buildingOverlays = new Dictionary<string, List<RA2BuildingOverlayRef>>(StringComparer.OrdinalIgnoreCase);
			var actorsWithTurretSeq = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var customPalettes = CollectAllCustomPalettes(fs);

			void TryEmitOverlayPcxIcon(string targetSeqKey, RA2ArtEntry artEntry, List<MiniYamlNode> extraNodes = null)
			{
				if (string.IsNullOrWhiteSpace(targetSeqKey) || !emittedSeq.Add(targetSeqKey))
					return;

				var children = new List<MiniYamlNode>();
				var pcxOverride = artEntry != null ? ResolvePcxCameoFilename(fs, artEntry) : null;
				if (pcxOverride != null)
				{
					children.Add(new MiniYamlNode("icon", new MiniYaml("", new List<MiniYamlNode>
					{
						new("Filename", pcxOverride),
						new("Offset", "0, 0"),
						new("TilesetFilenames", "")
					})));
				}

				if (extraNodes != null && extraNodes.Count > 0)
					children.AddRange(extraNodes);

				if (children.Count == 0)
				{
					emittedSeq.Remove(targetSeqKey);
					return;
				}

				seqNodes.Add(new MiniYamlNode(targetSeqKey, new MiniYaml("", children)));
			}

			foreach (var hint in actors)
			{
				var key = hint.ActorId.ToLowerInvariant();
				var artKey = !string.IsNullOrWhiteSpace(hint.ArtImageOverride) ? hint.ArtImageOverride : hint.ActorId;
				entries.TryGetValue(artKey, out var art);
				if (art == null && !artKey.Equals(hint.ActorId, StringComparison.OrdinalIgnoreCase))
					entries.TryGetValue(hint.ActorId, out art);

				var imgStem = ResolveArtImageStem(hint.ActorId, hint.ArtImageOverride);
				var isVoxel = art?.IsVoxel ?? (hint.Category is RA2ActorCategory.Vehicle or RA2ActorCategory.Ship or RA2ActorCategory.Aircraft && fs.Exists(imgStem + ".vxl"));

				var skipExistingSeq = mode == RA2ExternalModMode.Overlay && !hint.ForceRebuildSequence && existingSequenceImages != null && existingSequenceImages.Contains(key);
				var skipExistingModel = mode == RA2ExternalModMode.Overlay && !hint.ForceRebuildSequence && existingModelImages != null && existingModelImages.Contains(key);

				if (isVoxel && !skipExistingModel && emittedModels.Add(key))
				{
					var mNode = BuildVoxelModelSequence(fs, key, imgStem, hint.HasTurret);
					if (mNode != null)
						modelNodes.Add(mNode);
				}

				if (!skipExistingSeq && emittedSeq.Add(key))
				{
					var isOverlayRebuild = mode == RA2ExternalModMode.Overlay
						&& hint.ForceRebuildSequence
						&& existingSequenceImages != null
						&& existingSequenceImages.Contains(key);
					var sNode = hint.Category switch
					{
						RA2ActorCategory.Infantry => BuildInfantrySequence(fs, key, imgStem, art, isOverlayRebuild),
						RA2ActorCategory.Building => BuildBuildingSequence(fs, key, imgStem, art, hint, buildingOverlays, actorsWithTurretSeq, isOverlayRebuild),
						_ => isVoxel
							? BuildVoxelIconOnlySequence(fs, key, art)
							: BuildShpUnitSequence(fs, key, imgStem, art)
					};

					if (sNode != null)
						seqNodes.Add(sNode);
				}
				else if (skipExistingSeq && art != null)
				{
					// In Overlay mode, vanilla actors (e.g. napowr, nahand, narefn, naweap, smcv) keep their
					// base body animations, but Ares mods like Mental Omega replace their cameos with full-color
					// CameoPCX files (and replace cameo.pal), so we override their icon sequence with the PCX cameo.
					// Also, if a mod blanks out a vanilla building's base SHP (e.g. natbnk -> 0x0 ngtbnk.shp) and moves
					// its visible body to ActiveAnim/SpecialAnim/IdleAnim/SuperAnim, override idle/damaged-idle too.
					List<MiniYamlNode> extraOverlayNodes = null;
					if (hint.Category == RA2ActorCategory.Building && !hint.IsWall)
					{
						var baseShp = ResolveSpriteFilename(fs, imgStem, art);
						string promotedOverlayBody = null;
						if (baseShp != null && TryInspectShpFrames(fs, baseShp, out var bm) && !bm.Frame0NonEmpty)
						{
							if (TryPickBestBuildingBodyAnim(fs, art, out promotedOverlayBody, out var idleNodes, out var dmgNodes, out _, out _))
							{
								extraOverlayNodes = new List<MiniYamlNode>
								{
									new("idle", new MiniYaml("", idleNodes)),
									new("damaged-idle", new MiniYaml("", dmgNodes))
								};
							}
						}

						// If a vanilla Overlay building (e.g. Gap Generator gagap) has NO vanilla WithIdleOverlay
						// but the external mod splits its head/rotor into ActiveAnim* (e.g. GAGAP_A/B/C), emit those overlays!
						if ((baseActorsWithIdleOverlay == null || !baseActorsWithIdleOverlay.Contains(key))
							&& !string.IsNullOrWhiteSpace(art.ActiveAnim))
						{
							var ovW = art.FoundationW;
							var ovH = art.FoundationH;
							var ovOffX = (ovH - ovW) * 15;
							var ovOffY = -(ovW + ovH) * 15 / 2;
							var ovOffZ = (ovW + ovH) * 15 / 2 + Math.Clamp(Math.Max(0, art.Height - 2) * 5, 0, 45);
							var ovSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
							if (!string.IsNullOrEmpty(promotedOverlayBody))
								ovSeen.Add(promotedOverlayBody);
							var ovRefs = new List<RA2BuildingOverlayRef>();
							var ovCandidates = new (string AnimName, int ZAdj)[]
							{
								(art.ActiveAnim, art.ActiveAnimZAdjust),
								(art.ActiveAnimTwo, art.ActiveAnimTwoZAdjust),
								(art.ActiveAnimThree, art.ActiveAnimThreeZAdjust),
								(art.ActiveAnimFour, art.ActiveAnimFourZAdjust)
							};
							var ovIdx = 0;
							foreach (var (ovAnim, zAdj) in ovCandidates)
							{
								if (ovIdx >= 4 || string.IsNullOrWhiteSpace(ovAnim) || !ovSeen.Add(ovAnim.Trim()))
									continue;
								var ovZ = Math.Clamp(64 + Math.Max(0, -zAdj) * 4, 64, 1536);
								if (TryBuildAnimSequenceNodes(
									fs, ovAnim, out var ovNodes, out _, out _, out var ovPal, out _,
									zOffsetOverride: ovZ,
									clearDepthSprite: true,
									buildingOffX: ovOffX,
									buildingOffY: ovOffY,
									buildingOffZ: ovOffZ))
								{
									ovIdx++;
									var seqName = $"overlay-{ovIdx}";
									extraOverlayNodes ??= new List<MiniYamlNode>();
									extraOverlayNodes.Add(new MiniYamlNode(seqName, new MiniYaml("", ovNodes)));
									ovRefs.Add(new RA2BuildingOverlayRef(seqName, ovPal));
								}
							}
							if (ovRefs.Count > 0)
								buildingOverlays[key] = ovRefs;
						}
					}

					TryEmitOverlayPcxIcon(key, art, extraOverlayNodes);
				}

				// If an existing vanilla actor uses a different sequence image name (e.g. ghost -> seal, orca -> falc),
				// also override that sequence's icon with its CameoPCX.
				if (mode == RA2ExternalModMode.Overlay && existingSequenceImages != null
					&& !string.Equals(imgStem, key, StringComparison.OrdinalIgnoreCase)
					&& existingSequenceImages.Contains(imgStem))
				{
					entries.TryGetValue(imgStem, out var imgArt);
					TryEmitOverlayPcxIcon(imgStem, imgArt ?? art);
				}
			}

			// Overlay PCX icon sweep across ALL remaining existing vanilla sequences (e.g. adog, seal, falc, nadept,
			// natech, boris, ptroop, garobo) so no vanilla SHP icon is left rendered through a modded cameo.pal
			// whenever the mod ships a CameoPCX entry or matching <stem>.pcx file.
			if (mode == RA2ExternalModMode.Overlay && existingSequenceImages != null)
			{
				foreach (var seqKey in existingSequenceImages)
				{
					if (seqKey.StartsWith('^') || emittedSeq.Contains(seqKey))
						continue;

					if (entries.TryGetValue(seqKey, out var artEntry))
					{
						TryEmitOverlayPcxIcon(seqKey, artEntry);
						if (emittedSeq.Contains(seqKey))
							continue;
					}

					if (existingSequenceIcons != null && existingSequenceIcons.TryGetValue(seqKey, out var vanillaIcon))
					{
						var clean = vanillaIcon.Trim().ToLowerInvariant();
						var stem = clean.EndsWith(".shp", StringComparison.OrdinalIgnoreCase) ? clean[..^4] : clean;
						var pcxCandidate = stem + ".pcx";
						if (IsValidPcxInFs(fs, pcxCandidate) && emittedSeq.Add(seqKey))
						{
							seqNodes.Add(new MiniYamlNode(seqKey, new MiniYaml("", new List<MiniYamlNode>
							{
								new("icon", new MiniYaml("", new List<MiniYamlNode>
								{
									new("Filename", pcxCandidate),
									new("Offset", "0, 0"),
									new("TilesetFilenames", "")
								}))
							})));
						}
					}
				}
			}

			// Upgrade vanilla SupportPower `icon:` sequences (mods/ra2/sequences/misc.yaml & yuri-misc.yaml) to PCX
			// when the mod replaces cameo.pal and ships matching full-color .pcx cameos.
			if (mode == RA2ExternalModMode.Overlay && fs != null)
			{
				var vanillaSwIconMap = new (string SeqName, string[] PcxCandidates)[]
				{
					("gps", new[] { "asaticon.pcx" }),
					("invuln", new[] { "ircricon.pcx" }),
					("chrono", new[] { "chroicon.pcx" }),
					("abomb", new[] { "nukeicon.pcx" }),
					("paradrop", new[] { "paraicon.pcx" }),
					("airborne", new[] { "aparicon.pcx" }),
					("lightningstorm", new[] { "bolticon.pcx" }),
					("forceshield", new[] { "forcicon.pcx" }),
					("geneticmutator", new[] { "muteicon.pcx" }),
					("psychicdominator", new[] { "domnicon.pcx", "pdomicon.pcx" }),
					("spyplane", new[] { "camicon.pcx", "spypicon.pcx" })
				};
				var iconOverrides = new List<MiniYamlNode>();
				foreach (var (seqName, pcxCandidates) in vanillaSwIconMap)
				{
					var matchedPcx = pcxCandidates.FirstOrDefault(p => IsValidPcxInFs(fs, p));
					if (matchedPcx != null)
					{
						iconOverrides.Add(new MiniYamlNode(seqName, new MiniYaml("", new List<MiniYamlNode>
						{
							new("Filename", matchedPcx),
							new("Offset", "0, 0"),
							new("TilesetFilenames", "")
						})));
					}
				}
				if (iconOverrides.Count > 0)
					seqNodes.Add(new MiniYamlNode("icon", new MiniYaml("", iconOverrides)));
			}

			// Update vanilla yr-superfx.forceshield if the external mod replaces forcshld.shp with a different frame count/size
			// (e.g. Mental Omega's 7-frame 344x351 forcshld.shp vs vanilla YR's 22-frame bubble) so it never wraps or clips underground.
			if (mode == RA2ExternalModMode.Overlay && fs != null
				&& TryInspectShpFrames(fs, "forcshld.shp", out var fsMetrics) && fsMetrics.TotalFrames != 22 && fsMetrics.TotalFrames > 0)
			{
				var fsOffZ = Math.Clamp(fsMetrics.ImageHeight / 2 + 48, 96, 512);
				entries.TryGetValue("FORCSHLD", out var fsArt);
				var fsAlpha = ResolveAlphaFromArt(fsArt) ?? "0.5";
				seqNodes.Add(new MiniYamlNode("yr-superfx", new MiniYaml("", new List<MiniYamlNode>
				{
					new("forceshield", new MiniYaml("", new List<MiniYamlNode>
					{
						new("Filename", "forcshld.shp"),
						new("Length", fsMetrics.TotalFrames.ToString(CultureInfo.InvariantCulture)),
						new("Tick", "60"),
						new("Offset", $"0, -24, {fsOffZ}"),
						new("Alpha", fsAlpha),
						new("ZOffset", "4096")
					}))
				})));
			}

			if (animationIds != null)
			{
				foreach (var animId in animationIds)
				{
					if (string.IsNullOrWhiteSpace(animId))
						continue;

					var key = animId.Trim().ToLowerInvariant();
					if (mode == RA2ExternalModMode.Overlay && existingSequenceImages != null && existingSequenceImages.Contains(key))
						continue;

					if (!emittedSeq.Add(key))
						continue;

					entries.TryGetValue(animId, out var art);
					var imgStem = ResolveArtImageStem(animId);
					var shpFile = ResolveSpriteFilename(fs, imgStem, art);
					if (shpFile == null)
						continue;

					var hasAnimMetrics = TryInspectShpFrames(fs, shpFile, out var animM);
					var tick = art != null && art.Rate > 0
						? Math.Clamp((int)Math.Round(1000.0 / Math.Max(1, art.Rate / 15.0)), 25, 180)
						: 50;

					var isFlat = art != null && (art.IsFlat || (art.Layer ?? "").Equals("surface", StringComparison.OrdinalIgnoreCase));
					var isTopLayer = art != null && ((art.Layer ?? "").Equals("top", StringComparison.OrdinalIgnoreCase) || art.ZAdjust <= -100);
					var zOffset = isTopLayer ? "4096" : "2048";

					var idleChildren = new List<MiniYamlNode>
					{
						new("Filename", shpFile),
						new("Tick", tick.ToString(CultureInfo.InvariantCulture)),
						new("ZOffset", zOffset)
					};

					// Compute depth-buffer clearance so tall domes/shields/explosions (KBARRIER 260x210, FORCSHLD 344x351,
					// NUKEANIM 500x485, CRYOD_SSX) NEVER have their lower half clipped beneath terrain tiles.
					var yOff = art?.YDrawOffset ?? 0;
					if (isFlat)
					{
						idleChildren.Add(new MiniYamlNode("ZRamp", "1"));
						idleChildren.Add(new MiniYamlNode("Offset", $"0, {yOff}, 32"));
					}
					else
					{
						var offZ = hasAnimMetrics && animM.ImageHeight > 0
							? Math.Clamp(animM.ImageHeight / 2 + 48, 64, 512)
							: 96;
						idleChildren.Add(new MiniYamlNode("Offset", $"0, {yOff}, {offZ}"));
					}

					var alpha = ResolveAlphaFromArt(art);
					if (!string.IsNullOrEmpty(alpha))
						idleChildren.Add(new MiniYamlNode("Alpha", alpha));

					if (art != null && art.HasShadow && hasAnimMetrics && animM.TotalFrames >= 2)
					{
						var half = animM.TotalFrames / 2;
						idleChildren.Add(new MiniYamlNode("Length", half.ToString(CultureInfo.InvariantCulture)));
						idleChildren.Add(new MiniYamlNode("ShadowStart", half.ToString(CultureInfo.InvariantCulture)));
					}
					else
					{
						idleChildren.Add(new MiniYamlNode("Length", "*"));
					}

					if (art != null && (art.IsTheater || art.IsNewTheater))
					{
						var animTs = BuildTilesetFilenameNodes(fs, imgStem, art.IsNewTheater);
						if (animTs.Count > 0)
							idleChildren.Add(new MiniYamlNode("TilesetFilenames", new MiniYaml("", animTs)));
					}

					seqNodes.Add(new MiniYamlNode(key, new MiniYaml("", new List<MiniYamlNode>
					{
						new("idle", new MiniYaml("", idleChildren))
					})));
				}
			}

			// Detect shifted unit-health pip frames in modded pips.shp (e.g. Mental Omega inserts a 12x12 icon at frame 15,
			// shifting the 2x4 green/yellow/red unit health pips from frames 15..17 to 16..18).
			var unitHealthStart = DetectShiftedUnitHealthPipStart(fs);
			if (unitHealthStart.HasValue && unitHealthStart.Value != 15)
			{
				seqNodes.Add(new MiniYamlNode("pips", new MiniYaml("", new List<MiniYamlNode>
				{
					new("unit-health", new MiniYaml("", new List<MiniYamlNode>
					{
						new("Filename", "pips.shp"),
						new("Start", unitHealthStart.Value.ToString(CultureInfo.InvariantCulture)),
						new("Length", "3")
					}))
				})));
			}

			return new RA2CompiledArtResult
			{
				SequenceNodes = seqNodes,
				ModelSequenceNodes = modelNodes,
				BuildingOverlaySequences = buildingOverlays,
				ActorsWithTurretSequence = actorsWithTurretSeq,
				CustomPalettes = customPalettes
			};
		}

		MiniYamlNode BuildVoxelModelSequence(IReadOnlyFileSystem fs, string actorKey, string imgStem, bool hasTurret)
		{
			var hasBody = fs.Exists(imgStem + ".vxl");
			if (!hasBody)
				return null;

			var children = new List<MiniYamlNode>
			{
				new("idle", imgStem == actorKey ? "" : imgStem)
			};

			if (fs.Exists(imgStem + "tur.vxl"))
				children.Add(new MiniYamlNode("turret", imgStem + "tur"));
			else if (hasTurret && fs.Exists(actorKey + "tur.vxl"))
				children.Add(new MiniYamlNode("turret", actorKey + "tur"));

			if (fs.Exists(imgStem + "barl.vxl"))
				children.Add(new MiniYamlNode("barrel", imgStem + "barl"));
			else if (hasTurret && fs.Exists(actorKey + "barl.vxl"))
				children.Add(new MiniYamlNode("barrel", actorKey + "barl"));

			return new MiniYamlNode(actorKey, new MiniYaml("", children));
		}

		MiniYamlNode BuildVoxelIconOnlySequence(IReadOnlyFileSystem fs, string actorKey, RA2ArtEntry art)
		{
			var cameoFile = ResolveCameoFilename(fs, art);
			var children = new List<MiniYamlNode>
			{
				new("icon", new MiniYaml("", new List<MiniYamlNode>
				{
					new("Filename", cameoFile),
					new("TilesetFilenames", "")
				}))
			};

			return new MiniYamlNode(actorKey, new MiniYaml("", children));
		}

		MiniYamlNode BuildShpUnitSequence(IReadOnlyFileSystem fs, string actorKey, string imgStem, RA2ArtEntry art)
		{
			var shpFile = ResolveSpriteFilename(fs, imgStem, art);
			if (shpFile == null)
				return BuildVoxelIconOnlySequence(fs, actorKey, art);

			var idleNodes = new List<MiniYamlNode>
			{
				new("Facings", "32")
			};

			if (TryInspectShpFrames(fs, shpFile, out var m) && m.TotalFrames >= 64)
				idleNodes.Add(new MiniYamlNode("ShadowStart", "32"));

			var children = new List<MiniYamlNode>
			{
				new("Defaults", new MiniYaml("", new List<MiniYamlNode>
				{
					new("Filename", shpFile),
					new("Offset", "0, 0, 16")
				})),
				new("idle", new MiniYaml("", idleNodes)),
				new("icon", new MiniYaml("", new List<MiniYamlNode>
				{
					new("Filename", ResolveCameoFilename(fs, art)),
					new("Offset", "0, 0"),
					new("TilesetFilenames", "")
				}))
			};

			return new MiniYamlNode(actorKey, new MiniYaml("", children));
		}
	}
}
