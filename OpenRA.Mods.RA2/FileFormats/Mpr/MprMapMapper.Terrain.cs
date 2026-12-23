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
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using OpenRA.FileFormats;
using OpenRA.Graphics;
using OpenRA.Primitives;

namespace OpenRA.Mods.RA2.FileFormats.Mpr
{
	public static partial class MprMapMapper
	{
		static void DecodeIsoMapPack(
			MprIniSection section,
			MprPackCompression compression,
			int ra2Width,
			int mapWidth,
			int mapHeight,
			MprTilesetInfo tilesetInfo,
			TerrainTile[,] tiles,
			byte[,] heights,
			string label,
			Action<string> logWarning)
		{
			if (section == null || section.Entries.Count == 0)
			{
				logWarning?.Invoke($"[MPR:{label}] Missing [IsoMapPack5] section; initializing flat clear terrain.");
				return;
			}

			var data = MprPackDecoder.DecodeSection(section, compression, label, logWarning);
			if (data.Length == 0)
			{
				logWarning?.Invoke($"[MPR:{label}] Section [IsoMapPack5]: decoded 0 bytes; initializing flat clear terrain.");
				return;
			}

			if (data.Length % IsoMapRecordBytes != 0)
				logWarning?.Invoke($"[MPR:{label}] Section [IsoMapPack5]: byte length {data.Length} is not a multiple of {IsoMapRecordBytes}; ignoring trailing {data.Length % IsoMapRecordBytes} byte(s).");

			var recordCount = data.Length / IsoMapRecordBytes;
			var outOfBoundsCount = 0;
			var clampedHeightCount = 0;
			HashSet<(ushort, byte)> loggedUnknownTiles = null;

			var span = data.AsSpan();
			for (var i = 0; i < recordCount; i++)
			{
				var rec = span.Slice(i * IsoMapRecordBytes, IsoMapRecordBytes);
				int rx = BinaryPrimitives.ReadInt16LittleEndian(rec.Slice(0, 2));
				int ry = BinaryPrimitives.ReadInt16LittleEndian(rec.Slice(2, 2));
				var tileType = BinaryPrimitives.ReadUInt16LittleEndian(rec.Slice(4, 2));
				var subTile = rec[8];
				var height = rec[9];

				if (!TryConvertRa2Cell(rx, ry, ra2Width, mapWidth, mapHeight, out _, out var uv))
				{
					outOfBoundsCount++;
					continue;
				}

				if (tileType == 0xFFFF || tileType == 0xFFFE)
				{
					tileType = 0;
					subTile = 0;
				}
				else if (tilesetInfo != null && !tilesetInfo.IsValidTile(tileType, subTile))
				{
					loggedUnknownTiles ??= new HashSet<(ushort, byte)>();
					if (tilesetInfo.IsValidTile(tileType, 0))
					{
						if (loggedUnknownTiles.Add((tileType, subTile)))
							logWarning?.Invoke($"[MPR:{label}] Section [IsoMapPack5]: unknown sub-tile {tileType}:{subTile}, using {tileType}:0.");
						subTile = 0;
					}
					else
					{
						if (loggedUnknownTiles.Add((tileType, subTile)))
							logWarning?.Invoke($"[MPR:{label}] Section [IsoMapPack5]: unknown tile template {tileType}:{subTile}, falling back to Clear (0:0).");
						tileType = 0;
						subTile = 0;
					}
				}

				if (height > MaxTerrainHeight)
				{
					height = MaxTerrainHeight;
					clampedHeightCount++;
				}

				tiles[uv.U, uv.V] = new TerrainTile(tileType, subTile);
				heights[uv.U, uv.V] = height;
			}

			if (outOfBoundsCount > 0)
				logWarning?.Invoke($"[MPR:{label}] Section [IsoMapPack5]: skipped {outOfBoundsCount} out-of-bounds tile record(s).");

			if (clampedHeightCount > 0)
				logWarning?.Invoke($"[MPR:{label}] Section [IsoMapPack5]: clamped {clampedHeightCount} cell height(s) above {MaxTerrainHeight}.");
		}

		static void DecodeOverlays(
			MprIniSection overlaySection,
			MprIniSection overlayDataSection,
			int ra2Width,
			int mapWidth,
			int mapHeight,
			byte[,] heights,
			MprRulesCatalog catalog,
			ResourceTile[,] resources,
			List<PlacedActor> actors,
			List<ElevatedBridgeSpan> elevatedBridges,
			string label,
			Action<string> logWarning)
		{
			if (overlaySection == null || overlaySection.Entries.Count == 0)
				return;

			var overlayPack = MprPackDecoder.DecodeSection(overlaySection, MprPackCompression.Format80, label, logWarning);
			if (overlayPack.Length == 0)
				return;

			var expectedBytes = OverlayGridStride * OverlayGridStride;
			if (overlayPack.Length < expectedBytes)
				logWarning?.Invoke($"[MPR:{label}] Section [OverlayPack]: expected {expectedBytes} bytes, got {overlayPack.Length}; reading available cells.");

			var overlayDataPack = overlayDataSection != null && overlayDataSection.Entries.Count > 0
				? MprPackDecoder.DecodeSection(overlayDataSection, MprPackCompression.Format80, label, logWarning)
				: Array.Empty<byte>();

			if (overlayDataSection == null)
				logWarning?.Invoke($"[MPR:{label}] Missing [OverlayDataPack] while [OverlayPack] is present; defaulting overlay data values to 0.");

			var elevatedX = new Dictionary<CPos, string>();
			var elevatedY = new Dictionary<CPos, string>();
			Dictionary<byte, int> skippedOverlayCounts = null;

			var limit = Math.Min(overlayPack.Length, expectedBytes);
			for (var idx = 0; idx < limit; idx++)
			{
				var overlayId = overlayPack[idx];
				if (overlayId == 0xFF)
					continue;

				var rx = idx % OverlayGridStride;
				var ry = idx / OverlayGridStride;
				if (!TryConvertRa2Cell(rx, ry, ra2Width, mapWidth, mapHeight, out var cell, out var uv))
					continue;

				var overlayData = idx < overlayDataPack.Length ? overlayDataPack[idx] : (byte)0;

				// Gems: GEM01..GEM12 (27..38)
				if (overlayId >= 27 && overlayId <= 38)
				{
					var density = (byte)Math.Clamp(overlayData + 1, 1, 12);
					resources[uv.U, uv.V] = new ResourceTile(2, density);
					continue;
				}

				// Ore: TIB01..20 (102..121), TIB2_01..20 (127..146), TIB3_01..20 (147..166)
				if ((overlayId >= 102 && overlayId <= 121) ||
					(overlayId >= 127 && overlayId <= 146) ||
					(overlayId >= 147 && overlayId <= 166))
				{
					var density = (byte)Math.Clamp(overlayData + 1, 1, 12);
					resources[uv.U, uv.V] = new ResourceTile(1, density);
					continue;
				}

				// High / elevated bridges: 24 (BRIDGE1), 25 (BRIDGE2), 237 (BRIDGB1), 238 (BRIDGB2)
				if (overlayId == 24 || overlayId == 237)
				{
					elevatedX[cell] = overlayId == 24 ? "bridge1" : "bridgb1";
					continue;
				}

				if (overlayId == 25 || overlayId == 238)
				{
					elevatedY[cell] = overlayId == 25 ? "bridge2" : "bridgb2";
					continue;
				}

				// Low bridges: 74..101 (LOBRDG01..28, concrete), 205..232 (LOBRDB01..28, wood)
				if ((overlayId >= 74 && overlayId <= 101) || (overlayId >= 205 && overlayId <= 232))
				{
					// Low bridges span 3 cells in width; anchor is placed where overlayData == 0.
					if (overlayData != 0)
						continue;

					var prefix = overlayId >= 205 ? "lobrdb" : "lobrdg";
					var variant = (overlayId >= 205 ? overlayId - 205 : overlayId - 74) + 1;
					var bridgeActor = prefix + MapLowBridgeSuffix(variant);
					TryAddNeutralActor(bridgeActor, cell, catalog, actors, "OverlayPack", label, logWarning);
					continue;
				}

				var directActor = MapSimpleOverlayActor(overlayId);
				if (directActor != null)
				{
					TryAddNeutralActor(directActor, cell, catalog, actors, "OverlayPack", label, logWarning);
					continue;
				}

				skippedOverlayCounts ??= new Dictionary<byte, int>();
				skippedOverlayCounts.TryGetValue(overlayId, out var count);
				skippedOverlayCounts[overlayId] = count + 1;
			}

			EmitElevatedBridges(elevatedX, isXOrientation: true, mapWidth, mapHeight, heights, catalog, actors, elevatedBridges, label, logWarning);
			EmitElevatedBridges(elevatedY, isXOrientation: false, mapWidth, mapHeight, heights, catalog, actors, elevatedBridges, label, logWarning);

			if (skippedOverlayCounts != null)
			{
				foreach (var kv in skippedOverlayCounts.OrderBy(k => k.Key))
					logWarning?.Invoke($"[MPR:{label}] Section [OverlayPack]: skipped unsupported overlay ID {kv.Key} on {kv.Value} cell(s).");
			}
		}

		static string MapLowBridgeSuffix(int variant)
		{
			if (variant >= 1 && variant <= 4)
				return "_b";
			if ((variant >= 5 && variant <= 9) || variant == 27)
				return "_b_d";
			if (variant >= 10 && variant <= 13)
				return "_a";
			if ((variant >= 14 && variant <= 18) || variant == 28)
				return "_a_d";
			if (variant == 19 || variant == 20)
				return "_r_se";
			if (variant == 21 || variant == 22)
				return "_r_nw";
			if (variant == 23 || variant == 24)
				return "_r_ne";
			return "_r_sw";
		}

		static string MapSimpleOverlayActor(byte overlayId)
		{
			return overlayId switch
			{
				0 => "gasand",
				2 => "gawall",
				26 => "nawall",
				168 => "srock01",
				169 => "srock02",
				170 => "srock03",
				171 => "srock04",
				172 => "srock05",
				173 => "trock01",
				174 => "trock02",
				175 => "trock03",
				176 => "trock04",
				177 => "trock05",
				179 => "crate",
				202 => "gagate_a",
				203 => "cafncb",
				204 => "cafncw",
				240 => "cakrmw",
				241 => "cafncp",
				242 => "crate",
				243 => "gafwll",
				244 => "srock01",
				245 => "srock02",
				246 => "srock03",
				247 => "srock04",
				248 => "srock05",
				249 => "trock01",
				_ => null
			};
		}

		static void EmitElevatedBridges(
			Dictionary<CPos, string> cells,
			bool isXOrientation,
			int mapWidth,
			int mapHeight,
			byte[,] heights,
			MprRulesCatalog catalog,
			List<PlacedActor> actors,
			List<ElevatedBridgeSpan> spans,
			string label,
			Action<string> logWarning)
		{
			if (cells.Count == 0)
				return;

			// Identify center-line cells of the 3-wide bridge (or single-line cells if authored 1-wide).
			var centerCells = new List<(CPos Cell, string Actor)>();
			foreach (var kv in cells)
			{
				var c = kv.Key;
				var minus = isXOrientation ? new CPos(c.X, c.Y - 1) : new CPos(c.X - 1, c.Y);
				var plus = isXOrientation ? new CPos(c.X, c.Y + 1) : new CPos(c.X + 1, c.Y);
				var hasMinus = cells.ContainsKey(minus);
				var hasPlus = cells.ContainsKey(plus);
				if ((hasMinus && hasPlus) || (!hasMinus && !hasPlus))
					centerCells.Add((c, kv.Value));
			}

			centerCells.Sort((a, b) => isXOrientation
				? (a.Cell.Y != b.Cell.Y ? a.Cell.Y.CompareTo(b.Cell.Y) : a.Cell.X.CompareTo(b.Cell.X))
				: (a.Cell.X != b.Cell.X ? a.Cell.X.CompareTo(b.Cell.X) : a.Cell.Y.CompareTo(b.Cell.Y)));

			foreach (var item in centerCells)
				TryAddNeutralActor(item.Actor, item.Cell, catalog, actors, "OverlayPack", label, logWarning);

			// Group contiguous center-line cells into walkable ElevatedBridgePlaceholder spans.
			var i = 0;
			while (i < centerCells.Count)
			{
				var start = centerCells[i].Cell;
				var end = start;
				var j = i + 1;
				while (j < centerCells.Count)
				{
					var next = centerCells[j].Cell;
					var contiguous = isXOrientation
						? (next.Y == end.Y && next.X == end.X + 1)
						: (next.X == end.X && next.Y == end.Y + 1);
					if (!contiguous)
						break;

					end = next;
					j++;
				}

				i = j;

				var spanLoc = isXOrientation ? new CPos(start.X - 1, start.Y - 1) : new CPos(start.X - 1, start.Y - 1);
				var spanLen = isXOrientation ? (end.X - start.X) + 2 : (end.Y - start.Y) + 2;
				var bankStart = isXOrientation ? new CPos(start.X - 1, start.Y) : new CPos(start.X, start.Y - 1);
				var bankEnd = isXOrientation ? new CPos(end.X + 1, end.Y) : new CPos(end.X, end.Y + 1);

				if (!IsSpanInsideMap(spanLoc, isXOrientation, spanLen, mapWidth, mapHeight))
					continue;

				var underUv = start.ToMPos(MapGridType.RectangularIsometric);
				var underHeight = heights[underUv.U, underUv.V];
				var bankHeight = Math.Max(GetCellHeightOrZero(bankStart, mapWidth, mapHeight, heights), GetCellHeightOrZero(bankEnd, mapWidth, mapHeight, heights));
				var bridgeHeight = bankHeight > underHeight
					? bankHeight
					: (byte)Math.Clamp(underHeight + 4, 4, MaxTerrainHeight);

				spans.Add(new ElevatedBridgeSpan(spanLoc, isXOrientation ? "X" : "Y", spanLen, bridgeHeight));
			}
		}

		static bool IsSpanInsideMap(CPos loc, bool isXOrientation, int length, int mapWidth, int mapHeight)
		{
			var dimX = isXOrientation ? length + 1 : 3;
			var dimY = isXOrientation ? 3 : length + 1;
			for (var dy = 0; dy < dimY; dy++)
			{
				for (var dx = 0; dx < dimX; dx++)
				{
					var uv = new CPos(loc.X + dx, loc.Y + dy).ToMPos(MapGridType.RectangularIsometric);
					if (uv.U < 0 || uv.U >= mapWidth || uv.V < 0 || uv.V >= mapHeight)
						return false;
				}
			}

			return true;
		}

		static byte GetCellHeightOrZero(CPos cell, int mapWidth, int mapHeight, byte[,] heights)
		{
			var uv = cell.ToMPos(MapGridType.RectangularIsometric);
			return uv.U >= 0 && uv.U < mapWidth && uv.V >= 0 && uv.V < mapHeight ? heights[uv.U, uv.V] : (byte)0;
		}

		static List<SmudgePlacement> ParseSmudges(
			MprIniSection section,
			int ra2Width,
			int mapWidth,
			int mapHeight,
			string label,
			Action<string> logWarning)
		{
			var list = new List<SmudgePlacement>();
			if (section == null)
				return list;

			foreach (var entry in section.Entries)
			{
				var parts = entry.Value.Split(',');
				if (parts.Length < 3 ||
					!int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rx) ||
					!int.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ry))
				{
					logWarning?.Invoke($"[MPR:{label}] Section [Smudge] key '{entry.Key}': malformed entry '{entry.Value}', skipping.");
					continue;
				}

				if (!TryConvertRa2Cell(rx, ry, ra2Width, mapWidth, mapHeight, out var cell, out _))
				{
					logWarning?.Invoke($"[MPR:{label}] Section [Smudge] key '{entry.Key}': cell ({rx},{ry}) out of map bounds, skipping.");
					continue;
				}

				var rawType = parts[0].Trim();
				if (!TryMapSmudgeType(rawType, out var layerType, out var seq))
				{
					logWarning?.Invoke($"[MPR:{label}] Section [Smudge] key '{entry.Key}': unknown smudge '{rawType}', skipping.");
					continue;
				}

				list.Add(new SmudgePlacement(cell, layerType, seq, 0));
			}

			return list;
		}

		static bool TryMapSmudgeType(string rawType, out string layerType, out string sequence)
		{
			layerType = null;
			sequence = null;
			if (string.IsNullOrEmpty(rawType))
				return false;

			var upper = rawType.ToUpperInvariant();
			if (upper.StartsWith("CRATER", StringComparison.Ordinal) &&
				int.TryParse(upper.AsSpan(6), NumberStyles.Integer, CultureInfo.InvariantCulture, out var crNum) &&
				crNum >= 1 && crNum <= 12)
			{
				sequence = $"cr{crNum.ToString(CultureInfo.InvariantCulture)}";
				layerType = crNum <= 6 ? "SmallCrater" : crNum <= 10 ? "MediumCrater" : "LargeCrater";
				return true;
			}

			if (upper.StartsWith("CR", StringComparison.Ordinal) &&
				int.TryParse(upper.AsSpan(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out var legacyCr) &&
				legacyCr >= 1 && legacyCr <= 6)
			{
				sequence = $"cr{legacyCr.ToString(CultureInfo.InvariantCulture)}";
				layerType = "SmallCrater";
				return true;
			}

			ReadOnlySpan<char> burnSuffix = default;
			if (upper.StartsWith("BURNT", StringComparison.Ordinal))
				burnSuffix = upper.AsSpan(5);
			else if (upper.StartsWith("BURN", StringComparison.Ordinal))
				burnSuffix = upper.AsSpan(4);
			else if (upper.StartsWith("SC", StringComparison.Ordinal))
				burnSuffix = upper.AsSpan(2);

			if (!burnSuffix.IsEmpty &&
				int.TryParse(burnSuffix, NumberStyles.Integer, CultureInfo.InvariantCulture, out var scNum) &&
				scNum >= 1)
			{
				var clamped = ((scNum - 1) % 12) + 1;
				sequence = $"sc{clamped.ToString(CultureInfo.InvariantCulture)}";
				layerType = clamped <= 6 ? "SmallScorch" : clamped <= 10 ? "MediumScorch" : "LargeScorch";
				return true;
			}

			return false;
		}
	}
}
