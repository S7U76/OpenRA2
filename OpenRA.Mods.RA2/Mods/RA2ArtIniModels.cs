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
	public enum RA2ActorCategory
	{
		Infantry,
		Vehicle,
		Ship,
		Building,
		Aircraft
	}

	public sealed class RA2ActorCompileHint
	{
		public string ActorId { get; init; }
		public RA2ActorCategory Category { get; init; }
		public string ArtImageOverride { get; init; }
		public bool HasTurret { get; init; }
		public bool IsCivilian { get; init; }
		public bool IsWall { get; init; }
		public bool IsGate { get; init; }
		public bool IsUpgrade { get; init; }
		public string TurretAnim { get; init; }
		public bool TurretAnimIsVoxel { get; init; }
		public bool ForceRebuildSequence { get; set; }
	}

	public readonly record struct RA2BuildingOverlayRef(string Sequence, string Palette);

	public sealed class RA2ArtEntry
	{
		public string SectionName { get; set; }
		public string Image { get; set; }
		public bool IsVoxel { get; set; }
		public string SequenceName { get; set; }
		public string Cameo { get; set; }
		public string AltCameo { get; set; }
		public string CameoPcx { get; set; }
		public string AltCameoPcx { get; set; }
		public string FoundationRaw { get; set; }
		public int FoundationW { get; set; } = 1;
		public int FoundationH { get; set; } = 1;
		public bool IsCustomFoundation { get; set; }
		public List<(int X, int Y)> CustomFoundationCells { get; } = new();
		public string PrimaryFireFLH { get; set; }
		public string SecondaryFireFLH { get; set; }
		public string ElitePrimaryFireFLH { get; set; }
		public string EliteSecondaryFireFLH { get; set; }
		public int TurretOffset { get; set; }
		public bool IsTheater { get; set; }
		public bool IsNewTheater { get; set; }
		public bool Remapable { get; set; }
		public bool HasShadow { get; set; }
		public int Height { get; set; }
		public int ZAdjust { get; set; }
		public int Rate { get; set; }
		public int Start { get; set; }
		public int LoopStart { get; set; }
		public int LoopEnd { get; set; }
		public int LoopCount { get; set; }
		public int GateStages { get; set; }
		public int Translucency { get; set; }
		public bool Translucent { get; set; }
		public bool IsFlat { get; set; }
		public int YDrawOffset { get; set; }
		public string Report { get; set; }
		public string StartSound { get; set; }
		public string TrailerAnim { get; set; }
		public string CustomPalette { get; set; }
		public string Layer { get; set; }
		public string Buildup { get; set; }
		public string BibShape { get; set; }
		public string ActiveAnim { get; set; }
		public string ActiveAnimDamaged { get; set; }
		public int ActiveAnimZAdjust { get; set; }
		public string ActiveAnimTwo { get; set; }
		public string ActiveAnimTwoDamaged { get; set; }
		public int ActiveAnimTwoZAdjust { get; set; }
		public string ActiveAnimThree { get; set; }
		public string ActiveAnimThreeDamaged { get; set; }
		public int ActiveAnimThreeZAdjust { get; set; }
		public string ActiveAnimFour { get; set; }
		public string ActiveAnimFourDamaged { get; set; }
		public int ActiveAnimFourZAdjust { get; set; }
		public string IdleAnim { get; set; }
		public string IdleAnimDamaged { get; set; }
		public int IdleAnimZAdjust { get; set; }
		public string SpecialAnim { get; set; }
		public string SpecialAnimDamaged { get; set; }
		public int SpecialAnimZAdjust { get; set; }
		public string SuperAnim { get; set; }
		public string SuperAnimDamaged { get; set; }
		public int SuperAnimZAdjust { get; set; }
		public string AlphaImage { get; set; }

		public string BuildOpenRaFootprint()
		{
			var w = Math.Clamp(FoundationW, 1, 16);
			var h = Math.Clamp(FoundationH, 1, 16);
			if (IsCustomFoundation && CustomFoundationCells.Count > 0)
			{
				var grid = new char[h, w];
				for (var y = 0; y < h; y++)
					for (var x = 0; x < w; x++)
						grid[y, x] = '_';

				var any = false;
				foreach (var (cx, cy) in CustomFoundationCells)
				{
					if (cx >= 0 && cx < w && cy >= 0 && cy < h)
					{
						grid[cy, cx] = 'x';
						any = true;
					}
				}

				if (any)
				{
					var rows = new string[h];
					for (var y = 0; y < h; y++)
					{
						var chars = new char[w];
						for (var x = 0; x < w; x++)
							chars[x] = grid[y, x];
						rows[y] = new string(chars);
					}

					return string.Join(" ", rows);
				}
			}

			var row = new string('x', w);
			return string.Join(" ", Enumerable.Repeat(row, h));
		}
	}

	public readonly record struct RA2InfantryActionSpan(int Start, int Length, int FacingStride);

	public sealed class RA2InfantrySequenceDef
	{
		public string Name { get; init; }
		public Dictionary<string, RA2InfantryActionSpan> Actions { get; } = new(StringComparer.OrdinalIgnoreCase);
	}

	public sealed class RA2CompiledArtResult
	{
		public IReadOnlyList<MiniYamlNode> SequenceNodes { get; init; }
		public IReadOnlyList<MiniYamlNode> ModelSequenceNodes { get; init; }
		public IReadOnlyDictionary<string, List<RA2BuildingOverlayRef>> BuildingOverlaySequences { get; init; }
		public HashSet<string> ActorsWithTurretSequence { get; init; }
		public IReadOnlyDictionary<string, string> CustomPalettes { get; init; }
	}
}
