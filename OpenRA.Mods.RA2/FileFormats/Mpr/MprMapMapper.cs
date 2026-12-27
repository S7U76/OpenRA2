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
	public sealed class MprMappedMap
	{
		readonly Func<byte[]> previewFactory;
		readonly Func<byte[]> originalPreviewFactory;
		byte[] cachedPreviewBytes;
		byte[] cachedOriginalPreviewBytes;
		readonly object previewLock = new();

		public byte[] MapYamlBytes { get; }
		public byte[] MapBinBytes { get; }
		public string Title { get; }
		public string Author { get; }
		public string Tileset { get; }
		public Size MapSize { get; }
		public Rectangle Bounds { get; }
		public Rectangle PlayableBounds { get; }

		public MprMappedMap(
			byte[] mapYamlBytes,
			byte[] mapBinBytes,
			Func<byte[]> previewFactory,
			Func<byte[]> originalPreviewFactory,
			string title,
			string author,
			string tileset,
			Size mapSize,
			Rectangle bounds,
			Rectangle playableBounds)
		{
			MapYamlBytes = mapYamlBytes;
			MapBinBytes = mapBinBytes;
			this.previewFactory = previewFactory;
			this.originalPreviewFactory = originalPreviewFactory;
			Title = title;
			Author = author;
			Tileset = tileset;
			MapSize = mapSize;
			Bounds = bounds;
			PlayableBounds = playableBounds;
		}

		public byte[] GetPreviewPngBytes()
		{
			if (cachedPreviewBytes != null)
				return cachedPreviewBytes;

			lock (previewLock)
			{
				cachedPreviewBytes ??= previewFactory();
				return cachedPreviewBytes;
			}
		}

		// Original [Preview] raster: int32 width, int32 height, then w*h*3 bytes RGB.
		// Used by the YR loading screen, which draws the raw preview image, not map.png.
		public byte[] GetOriginalPreviewBytes()
		{
			if (cachedOriginalPreviewBytes != null)
				return cachedOriginalPreviewBytes;

			lock (previewLock)
			{
				cachedOriginalPreviewBytes ??= originalPreviewFactory();
				return cachedOriginalPreviewBytes;
			}
		}
	}

	/// <summary>
	/// Maps a parsed Red Alert 2 .mpr document into deterministic in-memory OpenRA map streams
	/// (map.yaml, map.bin, and lazy map.png) with resilient bad-input handling.
	/// </summary>
	public static partial class MprMapMapper
	{
		const int OutputMapFormat = 11;
		const byte BinaryTileFormat = 2;
		const byte MaxTerrainHeight = 16;
		const int OverlayGridStride = 512;
		const int IsoMapRecordBytes = 11;

		static readonly Dictionary<string, string> ActorAliases = new(StringComparer.OrdinalIgnoreCase)
		{
			{ "mcv", "amcv" },
			{ "adog", "dog" },
			{ "sengineer", "engineer" },
			{ "yengineer", "yeng" }
		};

		static readonly HashSet<string> NeutralHouseNames = new(StringComparer.OrdinalIgnoreCase)
		{
			"Neutral", "Civilian", "Special", "JP"
		};

		static readonly Dictionary<string, string> CountryToFaction = new(StringComparer.OrdinalIgnoreCase)
		{
			{ "Americans", "america" },
			{ "America", "america" },
			{ "UnitedStates", "america" },
			{ "Alliance", "korea" },
			{ "Korea", "korea" },
			{ "French", "france" },
			{ "France", "france" },
			{ "Germans", "germany" },
			{ "Germany", "germany" },
			{ "British", "england" },
			{ "England", "england" },
			{ "GreatBritain", "england" },
			{ "GDI", "america" },
			{ "Africans", "libya" },
			{ "Libya", "libya" },
			{ "Arabs", "iraq" },
			{ "Iraq", "iraq" },
			{ "Confederation", "cuba" },
			{ "Cuba", "cuba" },
			{ "Russians", "russia" },
			{ "Russia", "russia" },
			{ "USSR", "russia" },
			{ "Nod", "russia" }
		};

		readonly record struct PlacedActor(string Type, CPos Location, string Owner, int? Facing, int? Health, int? SubCell);
		readonly record struct SmudgePlacement(CPos Location, string LayerType, string Sequence, int Depth);
		readonly record struct ElevatedBridgeSpan(CPos Location, string Orientation, int Length, byte Height);

		public static bool TryMap(
			MprIniDocument doc,
			string sourceName,
			MprRulesCatalog catalog,
			out MprMappedMap mapped,
			Action<string> logWarning = null)
		{
			mapped = null;
			var label = string.IsNullOrEmpty(sourceName) ? "<memory>" : Path.GetFileName(sourceName);

			if (doc == null || doc.Sections.Count == 0)
			{
				logWarning?.Invoke($"[MPR:{label}] File is empty or contains no valid INI sections.");
				return false;
			}

			var mapSection = doc.GetSectionOrNull("Map");
			if (mapSection == null)
			{
				logWarning?.Invoke($"[MPR:{label}] Missing required [Map] section.");
				return false;
			}

			if (!TryParseRect4(mapSection.GetValueOrDefault("Size"), out _, out _, out var ra2Width, out var ra2Height) ||
				ra2Width < 2 || ra2Height < 2 || ra2Width > 512 || ra2Height > 512)
			{
				logWarning?.Invoke($"[MPR:{label}] Section [Map]: missing or invalid Size='{mapSection.GetValueOrDefault("Size")}'.");
				return false;
			}

			var mapWidth = ra2Width;
			var mapHeight = 2 * ra2Height;
			var mapSize = new Size(mapWidth, mapHeight);

			if (!TryParseRect4(mapSection.GetValueOrDefault("LocalSize"), out var localX, out var localY, out var localW, out var localH) ||
				localW < 2 || localH < 2)
			{
				localX = Math.Min(2, Math.Max(1, ra2Width - 2));
				localY = Math.Min(4, Math.Max(1, ra2Height - 2));
				localW = Math.Max(2, ra2Width - 2 * localX);
				localH = Math.Max(2, ra2Height - 2 * localY);
				logWarning?.Invoke($"[MPR:{label}] Section [Map]: missing or invalid LocalSize, falling back to {localX},{localY},{localW},{localH}.");
			}

			var playX = Math.Clamp(localX, 1, Math.Max(1, mapWidth - 2));
			var playY = Math.Clamp(2 * localY, 1, Math.Max(1, mapHeight - 2));
			var playW = Math.Clamp(localW, 1, Math.Max(1, mapWidth - 1 - playX));
			var playH = Math.Clamp(2 * localH, 1, Math.Max(1, mapHeight - 1 - playY));
			var playableBounds = new Rectangle(playX, playY, playW, playH);

			var boundsLeft = Math.Clamp(localX, 1, Math.Max(1, mapWidth - 2));
			var boundsRight = Math.Clamp(localX + localW, boundsLeft + 1, Math.Max(boundsLeft + 1, mapWidth - 1));
			var boundsTop = Math.Clamp(2 * localY - 5, 1, Math.Max(1, mapHeight - 2));
			var boundsBottom = Math.Clamp(2 * (localY + localH) + 3, boundsTop + 1, Math.Max(boundsTop + 1, mapHeight - 1));
			var bounds = Rectangle.FromLTRB(boundsLeft, boundsTop, boundsRight, boundsBottom);

			var basicSection = doc.GetSectionOrNull("Basic");
			var title = ResolveTitle(basicSection, sourceName);
			var author = ResolveAuthor(basicSection);
			var tileset = ResolveTileset(mapSection.GetValueOrDefault("Theater"), catalog, label, logWarning);
			var tilesetInfo = catalog?.GetTileset(tileset);

			var newIniFormat = ParseIntOrDefault(basicSection?.GetValueOrDefault("NewINIFormat"), 4);
			var isoCompression = newIniFormat < 4 ? MprPackCompression.Format80 : MprPackCompression.Lzo1xOrFormat80;

			var tiles = new TerrainTile[mapWidth, mapHeight];
			var heights = new byte[mapWidth, mapHeight];
			var resources = new ResourceTile[mapWidth, mapHeight];

			DecodeIsoMapPack(
				doc.GetSectionOrNull("IsoMapPack5"),
				isoCompression,
				ra2Width,
				mapWidth,
				mapHeight,
				tilesetInfo,
				tiles,
				heights,
				label,
				logWarning);

			var actors = new List<PlacedActor>();
			var elevatedBridges = new List<ElevatedBridgeSpan>();

			DecodeOverlays(
				doc.GetSectionOrNull("OverlayPack"),
				doc.GetSectionOrNull("OverlayDataPack"),
				ra2Width,
				mapWidth,
				mapHeight,
				heights,
				catalog,
				resources,
				actors,
				elevatedBridges,
				label,
				logWarning);

			var smudges = ParseSmudges(doc.GetSectionOrNull("Smudge"), ra2Width, mapWidth, mapHeight, label, logWarning);

			ParseTerrainActors(doc.GetSectionOrNull("Terrain"), ra2Width, mapWidth, mapHeight, catalog, actors, label, logWarning);

			var mpSpawnCells = new List<CPos>();
			var waypointActors = new List<PlacedActor>();
			ParseWaypoints(doc.GetSectionOrNull("Waypoints"), ra2Width, mapWidth, mapHeight, catalog, mpSpawnCells, waypointActors, label, logWarning);

			var playerControlledHouses = CollectPlayerControlledHouses(doc);
			var customOwnedHouses = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

			ParseStructures(doc.GetSectionOrNull("Structures"), ra2Width, mapWidth, mapHeight, catalog, doc, playerControlledHouses, customOwnedHouses, actors, label, logWarning);
			ParseUnits(doc.GetSectionOrNull("Units"), "Units", ra2Width, mapWidth, mapHeight, catalog, doc, playerControlledHouses, customOwnedHouses, actors, label, logWarning);
			ParseInfantry(doc.GetSectionOrNull("Infantry"), ra2Width, mapWidth, mapHeight, catalog, doc, playerControlledHouses, customOwnedHouses, actors, label, logWarning);
			ParseUnits(doc.GetSectionOrNull("Aircraft"), "Aircraft", ra2Width, mapWidth, mapHeight, catalog, doc, playerControlledHouses, customOwnedHouses, actors, label, logWarning);

			actors.AddRange(waypointActors);

			var playersNode = BuildPlayersYaml(basicSection, mpSpawnCells.Count, customOwnedHouses);
			var actorsNode = BuildActorsYaml(actors);
			var ruleOverrides = MprRulesOverrideMapper.BuildOverrides(doc, catalog, label, logWarning);
			var rulesNode = BuildRulesYaml(doc, doc.GetSectionOrNull("Lighting"), smudges, elevatedBridges, ruleOverrides, label, logWarning);

			var categories = ResolveCategories(basicSection);
			var mapYamlBytes = SerializeMapYaml(
				title,
				author,
				tileset,
				mapSize,
				bounds,
				playableBounds,
				categories,
				playersNode,
				actorsNode,
				rulesNode,
				ruleOverrides.WeaponNodes);

			var mapBinBytes = SerializeMapBin(mapWidth, mapHeight, tiles, heights, resources);

			var previewSection = doc.GetSectionOrNull("Preview");
			var previewPackSection = doc.GetSectionOrNull("PreviewPack");
			Func<byte[]> previewFactory = () => BuildPreviewPngBytes(
				previewSection,
				previewPackSection,
				isoCompression,
				ra2Width,
				ra2Height,
				bounds,
				tiles,
				resources,
				tilesetInfo,
				label,
				logWarning);
			Func<byte[]> originalPreviewFactory = () => BuildOriginalPreviewBytes(
				previewSection,
				previewPackSection,
				isoCompression,
				ra2Width,
				localX,
				localY,
				label,
				logWarning);

			mapped = new MprMappedMap(
				mapYamlBytes,
				mapBinBytes,
				previewFactory,
				originalPreviewFactory,
				title,
				author,
				tileset,
				mapSize,
				bounds,
				playableBounds);

			return true;
		}

		public static bool TryConvertRa2Cell(int rx, int ry, int ra2Width, int mapWidth, int mapHeight, out CPos cell, out MPos uv)
		{
			cell = new CPos(rx - 1, ry - ra2Width);
			uv = cell.ToMPos(MapGridType.RectangularIsometric);
			return uv.U >= 0 && uv.U < mapWidth && uv.V >= 0 && uv.V < mapHeight;
		}

		public static int ConvertRa2Facing(int ra2Facing)
		{
			return (896 - ((ra2Facing & 0xFF) * 4)) & 1023;
		}

		public static int ConvertRa2Health(int ra2Health)
		{
			if (ra2Health <= 0)
				return 1;
			if (ra2Health >= 256)
				return 100;

			return Math.Clamp((ra2Health * 100 + 128) / 256, 1, 100);
		}

		public static int ConvertRa2SubCell(int ra2SubCell)
		{
			return ra2SubCell switch
			{
				1 => 1,
				2 => 2,
				3 => 3,
				0 => 2,
				_ => (Math.Abs(ra2SubCell) % 3) + 1
			};
		}

		static string ResolveTitle(MprIniSection basic, string sourceName)
		{
			var name = basic?.GetValueOrDefault("Name")?.Trim();
			if (!string.IsNullOrEmpty(name) && !string.Equals(name, "No Name", StringComparison.OrdinalIgnoreCase))
				return name;

			if (!string.IsNullOrEmpty(sourceName))
			{
				var stem = Path.GetFileNameWithoutExtension(sourceName)?.Trim();
				if (!string.IsNullOrEmpty(stem))
					return stem;
			}

			return "Unnamed MPR Map";
		}

		static string ResolveAuthor(MprIniSection basic)
		{
			var author = basic?.GetValueOrDefault("Author")?.Trim();
			if (!string.IsNullOrEmpty(author))
				return author;

			var official = basic?.GetValueOrDefault("Official");
			if (IsTruthyIniBool(official))
				return "Westwood Studios";

			return "Unknown Author";
		}

		static string ResolveTileset(string rawTheater, MprRulesCatalog catalog, string label, Action<string> logWarning)
		{
			if (string.IsNullOrWhiteSpace(rawTheater))
			{
				logWarning?.Invoke($"[MPR:{label}] Section [Map]: missing Theater, defaulting to TEMPERATE.");
				return "TEMPERATE";
			}

			var normalized = rawTheater.Trim().ToUpperInvariant();
			switch (normalized)
			{
				case "TEMPERATE":
				case "TEMPERAT":
					return "TEMPERATE";
				case "SNOW":
					return "SNOW";
				case "URBAN":
					return "URBAN";
				case "NEWURBAN":
				case "URBANN":
					if (catalog != null && catalog.HasTileset("NEWURBAN"))
						return "NEWURBAN";
					logWarning?.Invoke($"[MPR:{label}] Section [Map]: Theater '{rawTheater}' mapped to URBAN fallback.");
					return "URBAN";
				case "DESERT":
					if (catalog != null && catalog.HasTileset("DESERT"))
						return "DESERT";
					logWarning?.Invoke($"[MPR:{label}] Section [Map]: Theater '{rawTheater}' mapped to TEMPERATE fallback.");
					return "TEMPERATE";
				case "LUNAR":
					if (catalog != null && catalog.HasTileset("LUNAR"))
						return "LUNAR";
					logWarning?.Invoke($"[MPR:{label}] Section [Map]: Theater '{rawTheater}' mapped to TEMPERATE fallback.");
					return "TEMPERATE";
				default:
					logWarning?.Invoke($"[MPR:{label}] Section [Map]: unknown Theater '{rawTheater}', defaulting to TEMPERATE.");
					return "TEMPERATE";
			}
		}

		static MiniYamlNode BuildPlayersYaml(MprIniSection basic, int mpSpawnCount, Dictionary<string, string> customOwnedHouses)
		{
			int slotCount;
			if (mpSpawnCount > 0)
				slotCount = Math.Clamp(mpSpawnCount, 1, 8);
			else if (basic != null && int.TryParse(basic.GetValueOrDefault("MaxPlayer"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var maxP) && maxP > 0)
				slotCount = Math.Clamp(maxP, 1, 8);
			else if (customOwnedHouses.Count > 0)
				slotCount = 0;
			else
				slotCount = 2;

			var playableNames = new List<string>();
			for (var i = 0; i < slotCount; i++)
				playableNames.Add($"Multi{i.ToString(CultureInfo.InvariantCulture)}");
			foreach (var customHouse in customOwnedHouses.Keys.OrderBy(k => k, StringComparer.Ordinal))
				playableNames.Add(customHouse);

			var enemiesList = string.Join(", ", playableNames);
			var playerNodes = new List<MiniYamlNode>
			{
				new("PlayerReference@Neutral", new MiniYaml("", new List<MiniYamlNode>
				{
					new("Name", "Neutral"),
					new("OwnsWorld", "True"),
					new("NonCombatant", "True"),
					new("Faction", "Random")
				})),
				new("PlayerReference@Creeps", new MiniYaml("", new List<MiniYamlNode>
				{
					new("Name", "Creeps"),
					new("NonCombatant", "True"),
					new("Faction", "Random"),
					new("Enemies", enemiesList)
				}))
			};

			for (var i = 0; i < slotCount; i++)
			{
				var multiName = $"Multi{i.ToString(CultureInfo.InvariantCulture)}";
				playerNodes.Add(new MiniYamlNode($"PlayerReference@{multiName}", new MiniYaml("", new List<MiniYamlNode>
				{
					new("Name", multiName),
					new("Playable", "True"),
					new("Faction", "Random"),
					new("Enemies", "Creeps")
				})));
			}

			foreach (var kv in customOwnedHouses.OrderBy(k => k.Key, StringComparer.Ordinal))
			{
				playerNodes.Add(new MiniYamlNode($"PlayerReference@{kv.Key}", new MiniYaml("", new List<MiniYamlNode>
				{
					new("Name", kv.Key),
					new("Playable", "True"),
					new("Faction", kv.Value),
					new("Enemies", "Creeps")
				})));
			}

			return new MiniYamlNode("Players", new MiniYaml("", playerNodes));
		}

		static MiniYamlNode BuildActorsYaml(List<PlacedActor> actors)
		{
			var actorNodes = new List<MiniYamlNode>(actors.Count);
			for (var i = 0; i < actors.Count; i++)
			{
				var a = actors[i];
				var props = new List<MiniYamlNode>(4)
				{
					new("Location", string.Create(CultureInfo.InvariantCulture, $"{a.Location.X},{a.Location.Y}")),
					new("Owner", a.Owner)
				};

				if (a.Facing.HasValue)
					props.Add(new MiniYamlNode("Facing", a.Facing.Value.ToString(CultureInfo.InvariantCulture)));
				if (a.Health.HasValue)
					props.Add(new MiniYamlNode("Health", a.Health.Value.ToString(CultureInfo.InvariantCulture)));
				if (a.SubCell.HasValue)
					props.Add(new MiniYamlNode("SubCell", a.SubCell.Value.ToString(CultureInfo.InvariantCulture)));

				actorNodes.Add(new MiniYamlNode($"Actor{i.ToString(CultureInfo.InvariantCulture)}", new MiniYaml(a.Type, props)));
			}

			return new MiniYamlNode("Actors", new MiniYaml("", actorNodes));
		}

		static readonly string[] LampRuleSections =
		{
			"INGALITE", "NEGLAMP", "INYELWLAMP", "INPURPLAMP",
			"INORANLAMP", "INGRNLMP", "INREDLMP", "INBLULMP", "SNONITLAMP"
		};

		static MiniYamlNode BuildRulesYaml(
			MprIniDocument doc,
			MprIniSection lightingSection,
			List<SmudgePlacement> smudges,
			List<ElevatedBridgeSpan> elevatedBridges,
			MprMappedRuleOverrides ruleOverrides,
			string label,
			Action<string> logWarning)
		{
			var rulesChildren = new List<MiniYamlNode>();

			if (lightingSection != null && lightingSection.Entries.Count > 0)
			{
				var lightingNodes = new List<MiniYamlNode>();
				var hasAmbient = TryParseDouble(lightingSection.GetValueOrDefault("Ambient"), out var ambient);
				var hasGround = TryParseDouble(lightingSection.GetValueOrDefault("Ground"), out var ground);

				if (hasAmbient || hasGround)
				{
					var intensity = Math.Clamp((hasAmbient ? ambient : 1.0) + (hasGround ? ground : 0.0), 0.1, 4.0);
					lightingNodes.Add(new MiniYamlNode("Intensity", FormatDouble(intensity)));
				}

				if (TryParseDouble(lightingSection.GetValueOrDefault("Level"), out var level))
					lightingNodes.Add(new MiniYamlNode("HeightStep", FormatDouble(Math.Clamp(level, 0.0, 1.0))));
				if (TryParseDouble(lightingSection.GetValueOrDefault("Red"), out var red))
					lightingNodes.Add(new MiniYamlNode("RedTint", FormatDouble(Math.Clamp(red, 0.0, 4.0))));
				if (TryParseDouble(lightingSection.GetValueOrDefault("Green"), out var green))
					lightingNodes.Add(new MiniYamlNode("GreenTint", FormatDouble(Math.Clamp(green, 0.0, 4.0))));
				if (TryParseDouble(lightingSection.GetValueOrDefault("Blue"), out var blue))
					lightingNodes.Add(new MiniYamlNode("BlueTint", FormatDouble(Math.Clamp(blue, 0.0, 4.0))));

				if (lightingNodes.Count > 0)
				{
					rulesChildren.Add(new MiniYamlNode("^BaseWorld", new MiniYaml("", new List<MiniYamlNode>
					{
						new("TerrainLighting", new MiniYaml("", lightingNodes))
					})));
				}
				else
				{
					logWarning?.Invoke($"[MPR:{label}] Section [Lighting]: no valid numeric lighting values found, using mod defaults.");
				}
			}

			if (doc != null)
			{
				foreach (var lamp in LampRuleSections)
				{
					var lampSection = doc.GetSectionOrNull(lamp);
					if (lampSection == null || lampSection.Entries.Count == 0)
						continue;

					var lampLightNodes = new List<MiniYamlNode>();
					var rawVis = lampSection.GetValueOrDefault("LightVisibility");
					if (!string.IsNullOrWhiteSpace(rawVis) &&
						int.TryParse(rawVis.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var visibility) &&
						visibility >= 0)
					{
						lampLightNodes.Add(new MiniYamlNode("Range", FieldSaver.FormatValue(new WDist(visibility * 4))));
					}

					if (TryParseDouble(lampSection.GetValueOrDefault("LightIntensity")?.Replace(',', '.'), out var lampIntensity))
						lampLightNodes.Add(new MiniYamlNode("Intensity", FormatDouble(lampIntensity)));
					if (TryParseDouble(lampSection.GetValueOrDefault("LightRedTint")?.Replace(',', '.'), out var lampRed))
						lampLightNodes.Add(new MiniYamlNode("RedTint", FormatDouble(lampRed)));
					if (TryParseDouble(lampSection.GetValueOrDefault("LightGreenTint")?.Replace(',', '.'), out var lampGreen))
						lampLightNodes.Add(new MiniYamlNode("GreenTint", FormatDouble(lampGreen)));
					if (TryParseDouble(lampSection.GetValueOrDefault("LightBlueTint")?.Replace(',', '.'), out var lampBlue))
						lampLightNodes.Add(new MiniYamlNode("BlueTint", FormatDouble(lampBlue)));

					if (lampLightNodes.Count > 0)
					{
						rulesChildren.Add(new MiniYamlNode(lamp, new MiniYaml("", new List<MiniYamlNode>
						{
							new("TerrainLightSource", new MiniYaml("", lampLightNodes))
						})));
					}
				}
			}

			var worldTraitNodes = new List<MiniYamlNode>();
			if (smudges.Count > 0)
			{
				var smudgeNodes = new List<MiniYamlNode>(smudges.Count);
				var byCell = new Dictionary<CPos, SmudgePlacement>();
				foreach (var s in smudges)
					byCell[s.Location] = s;

				foreach (var s in byCell.Values.OrderBy(x => x.Location.Y).ThenBy(x => x.Location.X))
				{
					var cellKey = string.Create(CultureInfo.InvariantCulture, $"{s.Location.X},{s.Location.Y}");
					var cellVal = string.Create(CultureInfo.InvariantCulture, $"{s.LayerType},{s.Sequence},{s.Depth}");
					smudgeNodes.Add(new MiniYamlNode(cellKey, cellVal));
				}

				worldTraitNodes.Add(new MiniYamlNode("RA2MapSmudges", new MiniYaml("", new List<MiniYamlNode>
				{
					new("InitialSmudges", new MiniYaml("", smudgeNodes))
				})));
			}

			if (elevatedBridges.Count > 0)
			{
				worldTraitNodes.Add(new MiniYamlNode("ElevatedBridgeLayer", new MiniYaml("")));
				for (var i = 0; i < elevatedBridges.Count; i++)
				{
					var b = elevatedBridges[i];
					worldTraitNodes.Add(new MiniYamlNode($"ElevatedBridgePlaceholder@{i.ToString(CultureInfo.InvariantCulture)}", new MiniYaml("", new List<MiniYamlNode>
					{
						new("Location", string.Create(CultureInfo.InvariantCulture, $"{b.Location.X},{b.Location.Y}")),
						new("Height", b.Height.ToString(CultureInfo.InvariantCulture)),
						new("Orientation", b.Orientation),
						new("Length", b.Length.ToString(CultureInfo.InvariantCulture))
					})));
				}
			}

			if (ruleOverrides != null && ruleOverrides.WorldTraitNodes.Count > 0)
				worldTraitNodes.AddRange(ruleOverrides.WorldTraitNodes);

			if (worldTraitNodes.Count > 0)
				rulesChildren.Add(new MiniYamlNode("World", new MiniYaml("", worldTraitNodes)));

			if (ruleOverrides != null && ruleOverrides.BasePlayerTraitNodes.Count > 0)
				rulesChildren.Add(new MiniYamlNode("^BasePlayer", new MiniYaml(null, ruleOverrides.BasePlayerTraitNodes.ToList())));

			if (ruleOverrides != null && ruleOverrides.ActorRuleNodes.Count > 0)
				rulesChildren.AddRange(ruleOverrides.ActorRuleNodes);

			return new MiniYamlNode("Rules", new MiniYaml("", rulesChildren));
		}

		public static string ResolveCategories(MprIniSection basicSection)
		{
			var raw = basicSection?.GetValueOrDefault("GameMode");
			if (string.IsNullOrWhiteSpace(raw))
				return "Conquest";

			var categories = new List<string>();
			foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
			{
				var mapped = part.ToLowerInvariant() switch
				{
					"standard" or "battle" or "freeforall" or "unholy" or "man vs machine" => "Conquest",
					"megawealth" => "Megawealth",
					"duel" => "Duel",
					"meatgrind" or "meatgrinder" => "MeatGrinder",
					"navalwar" => "NavalWar",
					"teamgame" => "TeamGame",
					_ => null
				};

				if (mapped != null && !categories.Contains(mapped))
					categories.Add(mapped);
			}

			return categories.Count > 0 ? string.Join(", ", categories) : "Conquest";
		}

		static byte[] SerializeMapYaml(
			string title,
			string author,
			string tileset,
			Size mapSize,
			Rectangle bounds,
			Rectangle playableBounds,
			string categories,
			MiniYamlNode playersNode,
			MiniYamlNode actorsNode,
			MiniYamlNode rulesNode,
			IReadOnlyList<MiniYamlNode> weaponOverrideNodes = null)
		{
			var root = new List<MiniYamlNode>
			{
				new("MapFormat", OutputMapFormat.ToString(CultureInfo.InvariantCulture)),
				new("RequiresMod", "ra2"),
				new("Title", title),
				new("Author", author),
				new("Tileset", tileset),
				new("MapSize", string.Create(CultureInfo.InvariantCulture, $"{mapSize.Width},{mapSize.Height}")),
				new("Bounds", string.Create(CultureInfo.InvariantCulture, $"{bounds.Left},{bounds.Top},{bounds.Width},{bounds.Height}")),
				new("PlayableBounds", string.Create(CultureInfo.InvariantCulture, $"{playableBounds.Left},{playableBounds.Top},{playableBounds.Width},{playableBounds.Height}")),
				new("Visibility", "Lobby"),
				new("Categories", categories),
				playersNode,
				actorsNode,
				rulesNode
			};

			if (weaponOverrideNodes != null && weaponOverrideNodes.Count > 0)
				root.Add(new MiniYamlNode("Weapons", new MiniYaml(null, weaponOverrideNodes.ToList())));

			return Encoding.UTF8.GetBytes(root.WriteToString());
		}

		static byte[] SerializeMapBin(
			int mapWidth,
			int mapHeight,
			TerrainTile[,] tiles,
			byte[,] heights,
			ResourceTile[,] resources)
		{
			var cellCount = mapWidth * mapHeight;
			var tilesOffset = 17u;
			var heightsOffset = (uint)(17 + 3 * cellCount);
			var resourcesOffset = (uint)(17 + 4 * cellCount);
			var totalLength = 17 + 6 * cellCount;

			var buffer = new byte[totalLength];
			var span = buffer.AsSpan();
			span[0] = BinaryTileFormat;
			BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(1, 2), (ushort)mapWidth);
			BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(3, 2), (ushort)mapHeight);
			BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(5, 4), tilesOffset);
			BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(9, 4), heightsOffset);
			BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(13, 4), resourcesOffset);

			var tPos = (int)tilesOffset;
			var hPos = (int)heightsOffset;
			var rPos = (int)resourcesOffset;

			for (var u = 0; u < mapWidth; u++)
			{
				for (var v = 0; v < mapHeight; v++)
				{
					var tile = tiles[u, v];
					BinaryPrimitives.WriteUInt16LittleEndian(span.Slice(tPos, 2), tile.Type);
					span[tPos + 2] = tile.Index;
					tPos += 3;

					span[hPos++] = heights[u, v];

					var res = resources[u, v];
					span[rPos] = res.Type;
					span[rPos + 1] = res.Index;
					rPos += 2;
				}
			}

			return buffer;
		}

		static byte[] BuildPreviewPngBytes(
			MprIniSection previewSection,
			MprIniSection previewPackSection,
			MprPackCompression compression,
			int ra2Width,
			int ra2Height,
			Rectangle bounds,
			TerrainTile[,] tiles,
			ResourceTile[,] resources,
			MprTilesetInfo tilesetInfo,
			string label,
			Action<string> logWarning)
		{
			// RectangularIsometric MapPreviewWidget expects width = 2 * Bounds.Width - 1, height = Bounds.Height.
			var outWidth = Math.Max(1, 2 * bounds.Width - 1);
			var outHeight = Math.Max(1, bounds.Height);
			var rgba = new byte[outWidth * outHeight * 4];

			if (TryRenderEmbeddedPreview(previewSection, previewPackSection, compression, ra2Width, ra2Height, bounds, outWidth, outHeight, rgba, label, logWarning))
				return new Png(rgba, SpriteFrameType.Rgba32, outWidth, outHeight).Save();

			RenderTerrainFallbackPreview(bounds, outWidth, outHeight, tiles, resources, tilesetInfo, rgba);
			return new Png(rgba, SpriteFrameType.Rgba32, outWidth, outHeight).Save();
		}

		// Decodes the map's own [Preview] Size + [PreviewPack] raster untouched
		// (w, h, localX, localY, ra2Width header + RGB24). Mirrors the original gamemd PreviewClass loader;
		// returns empty array when the map has no usable preview.
		static byte[] BuildOriginalPreviewBytes(
			MprIniSection previewSection,
			MprIniSection previewPackSection,
			MprPackCompression compression,
			int ra2Width,
			int localX,
			int localY,
			string label,
			Action<string> logWarning)
		{
			if (previewSection == null || previewPackSection == null || previewPackSection.Entries.Count == 0)
				return Array.Empty<byte>();

			if (!TryParseRect4(previewSection.GetValueOrDefault("Size"), out _, out _, out var pw, out var ph) || pw <= 0 || ph <= 0)
				return Array.Empty<byte>();

			if (previewPackSection.Entries.Count <= 2 &&
				previewPackSection.Entries[0].Value.StartsWith("yAsAIAXQ5PDQ5PDQ", StringComparison.Ordinal))
				return Array.Empty<byte>();

			var rgb = MprPackDecoder.DecodeSection(previewPackSection, compression, label, logWarning);
			var expectedBytes = pw * ph * 3;
			if (rgb.Length < expectedBytes)
				return Array.Empty<byte>();

			var hasNonBlackPixel = false;
			for (var i = 0; i < expectedBytes; i++)
			{
				if (rgb[i] != 0)
				{
					hasNonBlackPixel = true;
					break;
				}
			}

			if (!hasNonBlackPixel)
				return Array.Empty<byte>();

			var result = new byte[20 + expectedBytes];
			BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(0, 4), pw);
			BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4, 4), ph);
			BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(8, 4), localX);
			BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(12, 4), localY);
			BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(16, 4), ra2Width);
			Buffer.BlockCopy(rgb, 0, result, 20, expectedBytes);
			return result;
		}

		static bool TryRenderEmbeddedPreview(
			MprIniSection previewSection,
			MprIniSection previewPackSection,
			MprPackCompression compression,
			int ra2Width,
			int ra2Height,
			Rectangle bounds,
			int outWidth,
			int outHeight,
			byte[] rgba,
			string label,
			Action<string> logWarning)
		{
			if (previewSection == null || previewPackSection == null || previewPackSection.Entries.Count == 0)
				return false;

			if (!TryParseRect4(previewSection.GetValueOrDefault("Size"), out _, out _, out var pw, out var ph) || pw <= 0 || ph <= 0)
				return false;

			// Guard against FinalAlert2 "No Preview" placeholder pack lines.
			if (previewPackSection.Entries.Count <= 2 &&
				previewPackSection.Entries[0].Value.StartsWith("yAsAIAXQ5PDQ5PDQ", StringComparison.Ordinal))
				return false;

			var rgb = MprPackDecoder.DecodeSection(previewPackSection, compression, label, logWarning);
			var expectedBytes = pw * ph * 3;
			if (rgb.Length < expectedBytes)
			{
				logWarning?.Invoke($"[MPR:{label}] Section [PreviewPack]: expected {expectedBytes} RGB bytes for {pw}x{ph}, got {rgb.Length}; generating terrain preview instead.");
				return false;
			}

			var hasNonBlackPixel = false;
			for (var i = 0; i < expectedBytes; i++)
			{
				if (rgb[i] != 0)
				{
					hasNonBlackPixel = true;
					break;
				}
			}

			if (!hasNonBlackPixel)
				return false;

			var fullIsoWidth = 2 * ra2Width;
			var isFullMapRaster = pw == fullIsoWidth && ph == ra2Height;

			for (var y = 0; y < outHeight; y++)
			{
				var srcY = isFullMapRaster
					? Math.Clamp((bounds.Top + y) / 2, 0, ph - 1)
					: Math.Clamp((int)((long)y * ph / outHeight), 0, ph - 1);

				for (var x = 0; x < outWidth; x++)
				{
					var srcX = isFullMapRaster
						? Math.Clamp(2 * bounds.Left + x, 0, pw - 1)
						: Math.Clamp((int)((long)x * pw / outWidth), 0, pw - 1);

					var srcIdx = (srcY * pw + srcX) * 3;
					var dstIdx = (y * outWidth + x) * 4;
					rgba[dstIdx] = rgb[srcIdx];
					rgba[dstIdx + 1] = rgb[srcIdx + 1];
					rgba[dstIdx + 2] = rgb[srcIdx + 2];
					rgba[dstIdx + 3] = 255;
				}
			}

			return true;
		}

		static void RenderTerrainFallbackPreview(
			Rectangle bounds,
			int outWidth,
			int outHeight,
			TerrainTile[,] tiles,
			ResourceTile[,] resources,
			MprTilesetInfo tilesetInfo,
			byte[] rgba)
		{
			var defaultColor = tilesetInfo?.DefaultColor ?? Color.FromArgb(255, 0x74, 0x55, 0x37);
			var oreColor = tilesetInfo?.OreColor ?? Color.FromArgb(255, 0xAA, 0xAA, 0x82);
			var mapW = tiles.GetLength(0);
			var mapH = tiles.GetLength(1);

			for (var y = 0; y < outHeight; y++)
			{
				var v = Math.Clamp(bounds.Top + y, 0, mapH - 1);
				var oddRow = (v & 1) == 1;
				for (var x = 0; x < bounds.Width; x++)
				{
					var u = Math.Clamp(bounds.Left + x, 0, mapW - 1);
					Color c;
					if (resources[u, v].Type != 0)
						c = oreColor;
					else if (tilesetInfo != null)
						c = tilesetInfo.GetTileColor(tiles[u, v].Type, tiles[u, v].Index);
					else
						c = defaultColor;

					var px = x * 2 + (oddRow ? 1 : 0);
					WritePixel(rgba, outWidth, outHeight, px, y, c);
					if (px + 1 < outWidth)
						WritePixel(rgba, outWidth, outHeight, px + 1, y, c);
					if (x == 0 && oddRow)
						WritePixel(rgba, outWidth, outHeight, 0, y, c);
				}
			}
		}

		static void WritePixel(byte[] rgba, int width, int height, int x, int y, Color c)
		{
			if ((uint)x >= (uint)width || (uint)y >= (uint)height)
				return;

			var idx = (y * width + x) * 4;
			rgba[idx] = c.R;
			rgba[idx + 1] = c.G;
			rgba[idx + 2] = c.B;
			rgba[idx + 3] = 255;
		}

		static bool TryParseRect4(string value, out int a, out int b, out int c, out int d)
		{
			a = b = c = d = 0;
			if (string.IsNullOrWhiteSpace(value))
				return false;

			var parts = value.Split(',');
			return parts.Length >= 4 &&
				int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out a) &&
				int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out b) &&
				int.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out c) &&
				int.TryParse(parts[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out d);
		}

		static int ParseIntOrDefault(string value, int defaultValue) =>
			!string.IsNullOrWhiteSpace(value) && int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
				? parsed
				: defaultValue;

		static bool TryParseDouble(string value, out double result)
		{
			result = 0;
			return !string.IsNullOrWhiteSpace(value) &&
				double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out result) &&
				double.IsFinite(result);
		}

		static string FormatDouble(double value) =>
			value.ToString("0.######", CultureInfo.InvariantCulture);

		static bool IsTruthyIniBool(string value)
		{
			if (string.IsNullOrWhiteSpace(value))
				return false;

			var v = value.Trim();
			return v.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
				v.Equals("true", StringComparison.OrdinalIgnoreCase) ||
				v.Equals("1", StringComparison.OrdinalIgnoreCase);
		}

		static string SanitizeIdentifier(string value)
		{
			var sb = new StringBuilder(value.Length);
			foreach (var ch in value)
				if (char.IsLetterOrDigit(ch) || ch == '_')
					sb.Append(ch);

			return sb.Length > 0 ? sb.ToString() : "House";
		}
	}
}
