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
using System.Text;
using OpenRA.FileSystem;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Campaign;
using OpenRA.Mods.RA2.FileFormats.Mpr;
using OpenRA.Primitives;

namespace OpenRA.Mods.RA2.UtilityCommands
{
	sealed class ImportRA2CampaignMapCommand : IUtilityCommand
	{
		string IUtilityCommand.Name => "--import-ra2-campaign-map";
		bool IUtilityCommand.ValidateArguments(string[] args) => args.Length >= 4;

		static readonly Dictionary<string, string> Ra2Colors = new(StringComparer.OrdinalIgnoreCase)
		{
			{ "DarkBlue", "2A62FF" },
			{ "Blue", "2A62FF" },
			{ "AlliedLoad", "2A62FF" },
			{ "DarkSky", "2A62FF" },
			{ "LightBlue", "64B4FF" },
			{ "DarkRed", "FF1818" },
			{ "Red", "FF1818" },
			{ "SovietLoad", "FF1818" },
			{ "Gold", "FFD800" },
			{ "LightGold", "FFD800" },
			{ "Yellow", "FFD800" },
			{ "Green", "00D000" },
			{ "NeonGreen", "00FF60" },
			{ "DarkGreen", "009000" },
			{ "Orange", "FF8400" },
			{ "Purple", "B430FF" },
			{ "Purple2", "B430FF" },
			{ "Purple3", "B430FF" },
			{ "YuriLoad", "B430FF" },
			{ "Grey", "C8C8C8" },
			{ "LightGrey", "C8C8C8" },
			{ "White", "FFFFFF" },
			{ "Teal", "00E0D0" },
			{ "NeonBlue", "40D0FF" },
			{ "Magenta", "FF40C0" },
		};

		static readonly Dictionary<string, string> CountryToFaction = new(StringComparer.OrdinalIgnoreCase)
		{
			{ "Americans", "america" },
			{ "America", "america" },
			{ "Alliance", "korea" },
			{ "French", "france" },
			{ "Germans", "germany" },
			{ "British", "england" },
			{ "GDI", "america" },
			{ "Russians", "russia" },
			{ "Africans", "libya" },
			{ "Arabs", "iraq" },
			{ "Confederation", "cuba" },
			{ "Nod", "russia" },
			{ "YuriCountry", "yuri" },
			{ "Yuri", "yuri" },
			{ "ThirdSide", "yuri" },
			{ "Neutral", "america" },
			{ "Civilian", "america" },
			{ "Special", "america" },
		};

		static readonly HashSet<string> CampaignOnlyActors = new(StringComparer.OrdinalIgnoreCase)
		{
			"ctech", "mayan", "napsya", "napsyb", "snonitlamp",
			"vlad", "v3rocket", "casin01e", "casin01s", "casin01w", "casin01n"
		};

		static readonly HashSet<string> VerbatimCampaignSections = new(StringComparer.OrdinalIgnoreCase)
		{
			"Basic", "General", "Houses", "Countries", "Waypoints", "VariableNames",
			"CellTags", "Tags", "Triggers", "Events", "Actions",
			"TaskForces", "ScriptTypes", "TeamTypes", "AITriggerTypes", "AITriggerTypesEnable"
		};

		[Desc("MAP_PATH META_INI_PATH OUT_DIR", "Convert an original RA2 1.006 campaign .map into an OpenRA campaign map directory.")]
		void IUtilityCommand.Run(Utility utility, string[] args)
		{
			Game.ModData = utility.ModData;

			var mapPath = args[1];
			var metaIniPath = args[2];
			var outDir = args[3];

			MprIniDocument doc;
			using (var ms = File.OpenRead(mapPath))
				doc = MprIniReader.Parse(ms);
			MprIniDocument metaDoc;
			using (var ms = File.OpenRead(metaIniPath))
				metaDoc = MprIniReader.Parse(ms);
			var catalog = MprRulesCatalog.ForFileSystem(utility.ModData.DefaultFileSystem);

			var warnings = new List<string>();
			if (!MprMapMapper.TryMap(doc, Path.GetFileName(mapPath), catalog, out var mapped, w => warnings.Add(w)))
				throw new InvalidDataException($"MprMapMapper failed for {mapPath}: {string.Join("; ", warnings)}");

			Directory.CreateDirectory(outDir);
			File.WriteAllBytes(Path.Combine(outDir, "map.bin"), mapped.MapBinBytes);
			File.WriteAllBytes(Path.Combine(outDir, "map.png"), mapped.GetPreviewPngBytes());

			// Parse Map dimensions
			var mapSec = doc.GetSectionOrNull("Map");
			var sizeParts = mapSec.GetValueOrDefault("Size", "0,0,100,100").Split(',').Select(s => int.Parse(s.Trim(), CultureInfo.InvariantCulture)).ToArray();
			var ra2Width = sizeParts[2];
			var ra2Height = sizeParts[3];
			var mapWidth = mapped.MapSize.Width;
			var mapHeight = mapped.MapSize.Height;

			// Expand Bounds/PlayableBounds to cover any Action 40 (ResizePlayerView) regions (e.g. yr-soviet-01 Jurassic Island)
			var (effectiveBounds, effectivePlayableBounds) = ExpandBoundsForResizeViewActions(doc, mapped.Bounds, mapped.PlayableBounds, mapWidth, mapHeight);

			// Parse generated map.yaml from MprMapMapper to keep exact Bounds, Tileset, Overlay/Terrain actors, and Lighting/Bridge rules
			var baseNodes = MiniYaml.FromStream(new MemoryStream(mapped.MapYamlBytes), "map.yaml");

			// Determine which actor types come from Structures/Units/Infantry/Aircraft so we replace only those
			// Keep all overlay actors (bridges, walls, fences, rocks, trees, lamps, waypoints) from MprMapMapper!
			var overlayAndTerrainActors = new List<MiniYamlNode>();
			var existingActorsNode = baseNodes.FirstOrDefault(n => n.Key == "Actors");
			if (existingActorsNode != null)
			{
				// Identify exact cells placed by Structures/Units/Infantry/Aircraft in the raw INI
				var unitCells = CollectPlacedSectionCells(doc, ra2Width, mapWidth, mapHeight);
				foreach (var actorNode in existingActorsNode.Value.Nodes)
				{
					var type = actorNode.Value.Value;
					var locNode = actorNode.Value.Nodes.FirstOrDefault(n => n.Key == "Location");
					var isWaypointOrSpawn = type.Equals("mpspawn", StringComparison.OrdinalIgnoreCase) ||
						type.Equals("waypoint", StringComparison.OrdinalIgnoreCase);

					if (isWaypointOrSpawn)
						continue; // Campaign maps use campaign.ini [Waypoints], not mpspawn!

					if (locNode != null && unitCells.Contains((type.ToLowerInvariant(), locNode.Value.Value)))
						continue; // Will be re-emitted below with exact campaign House owner & tag!

					var isHighBridge = type.StartsWith("bridge", StringComparison.OrdinalIgnoreCase) ||
						type.StartsWith("bridgb", StringComparison.OrdinalIgnoreCase);
					var isLowBridge = type.StartsWith("lobrd", StringComparison.OrdinalIgnoreCase);
					if (locNode != null)
					{
						var lp = locNode.Value.Value.Split(',');
						if (lp.Length == 2 &&
							int.TryParse(lp[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var lx) &&
							int.TryParse(lp[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ly))
						{
							if (isLowBridge)
							{
								// Low bridges have 3x1 or 1x3 footprints + neighbor checks; keep all footprint cells safely inside MapSize
								var isA = type.Contains("_a", StringComparison.OrdinalIgnoreCase) ||
									type.EndsWith("_ne", StringComparison.OrdinalIgnoreCase) ||
									type.EndsWith("_sw", StringComparison.OrdinalIgnoreCase);
								var outOfMap = false;
								for (var d = 0; d < 3; d++)
								{
									var fuv = new CPos(isA ? lx + d : lx, isA ? ly : ly + d).ToMPos(MapGridType.RectangularIsometric);
									if (fuv.U < 1 || fuv.U >= mapWidth - 1 || fuv.V < 1 || fuv.V >= mapHeight - 1)
									{
										outOfMap = true;
										break;
									}
								}

								if (outOfMap)
									continue;
							}
							else if (!isHighBridge)
							{
								var uv = new CPos(lx, ly).ToMPos(MapGridType.RectangularIsometric);
								if (uv.U < 0 || uv.U >= mapWidth || uv.V < 0 || uv.V >= mapHeight)
									continue;
							}
						}
					}

					overlayAndTerrainActors.Add(actorNode);
				}
			}

			// Build Campaign Players from [Houses]
			var housesSec = doc.GetSectionOrNull("Houses");
			var houseOrder = new List<string>();
			var houseMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // rawName -> OpenRA player name
			var houseCountries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			var housePlayerControl = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
			var houseColors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			var houseAllies = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
			var housePassive = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

			var basicPlayer = doc.GetSectionOrNull("Basic")?.GetValueOrDefault("Player")?.Trim() ?? "";
			if (housesSec != null)
			{
				foreach (var entry in housesSec.Entries)
				{
					var rawName = entry.Value.Trim();
					if (string.IsNullOrEmpty(rawName) || houseMap.ContainsKey(rawName))
						continue;

					var openName = RA2CampaignData.SanitizePlayerName(rawName);
					var hSec = doc.GetSectionOrNull(rawName);
					var country = hSec?.GetValueOrDefault("Country")?.Trim() ?? rawName;
					var cSec = doc.GetSectionOrNull(country);
					var parentCountry = cSec?.GetValueOrDefault("ParentCountry")?.Trim() ?? country;
					var side = cSec?.GetValueOrDefault("Side")?.Trim() ?? "";
					var faction = ResolveFaction(parentCountry, side);
					var isHuman = !string.IsNullOrEmpty(basicPlayer)
						? rawName.Equals(basicPlayer, StringComparison.OrdinalIgnoreCase)
						: IsTruthy(hSec?.GetValueOrDefault("PlayerControl"));
					var colorName = hSec?.GetValueOrDefault("Color")?.Trim() ?? cSec?.GetValueOrDefault("Color")?.Trim() ?? "Grey";
					var colorHex = Ra2Colors.TryGetValue(colorName, out var hex) ? hex : "C8C8C8";
					var passive = IsTruthy(cSec?.GetValueOrDefault("MultiplayPassive"));

					houseOrder.Add(rawName);
					houseMap[rawName] = openName;
					houseCountries[rawName] = faction;
					housePlayerControl[rawName] = isHuman;
					houseColors[rawName] = colorHex;
					housePassive[rawName] = passive;
					houseAllies[rawName] = (hSec?.GetValueOrDefault("Allies") ?? "")
						.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
						.ToList();
				}
			}

			var playerNodes = new List<MiniYamlNode>();
			var pIdx = 0;

			// Neutral & Creeps first
			playerNodes.Add(BuildPlayerNode(pIdx++, "Neutral", "america", "EEEEEE", false, true, false, null, null));
			playerNodes.Add(BuildPlayerNode(pIdx++, "Creeps", "russia", "EEEEEE", false, true, false, null, null));

			var emittedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Neutral", "Creeps" };
			var allOpenNames = houseOrder.Select(h => houseMap[h])
				.Where(n => !emittedNames.Contains(n))
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.ToList();
			var combatTeamHouses = CollectCombatTeamHouses(doc);
			var passiveOpenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var rawName in houseOrder)
			{
				if (housePlayerControl[rawName])
					continue;

				var hSec = doc.GetSectionOrNull(rawName);
				var country = hSec?.GetValueOrDefault("Country")?.Trim() ?? rawName;
				var hasCombatTeams = combatTeamHouses.Contains(rawName) || combatTeamHouses.Contains(country);
				if (IsPassiveCampaignHouseName(rawName, country) ||
					(housePassive[rawName] && !hasCombatTeams && !rawName.Contains("Other", StringComparison.OrdinalIgnoreCase)))
					passiveOpenNames.Add(houseMap[rawName]);
			}

			foreach (var rawName in houseOrder)
			{
				var openName = houseMap[rawName];
				if (!emittedNames.Add(openName))
					continue;
				var isHuman = housePlayerControl[rawName];
				var isPassive = passiveOpenNames.Contains(openName);

				var allies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				if (!isPassive)
				{
					foreach (var aRaw in houseAllies[rawName])
					{
						if (houseMap.TryGetValue(aRaw, out var aOpen) &&
							!aOpen.Equals(openName, StringComparison.OrdinalIgnoreCase) &&
							!passiveOpenNames.Contains(aOpen) &&
							!aOpen.Equals("Neutral", StringComparison.OrdinalIgnoreCase))
							allies.Add(aOpen);
					}
				}

				var enemies = new List<string>();
				if (!isPassive)
				{
					foreach (var other in allOpenNames)
					{
						if (other.Equals(openName, StringComparison.OrdinalIgnoreCase) || allies.Contains(other))
							continue;
						// RA2/YR passive civilian/neutral houses stay Neutral (neither Ally nor Enemy):
						// mutually non-hostile AND never leaking shroud vision to HumanPlayer.
						if (passiveOpenNames.Contains(other) ||
							other.Equals("Neutral", StringComparison.OrdinalIgnoreCase))
							continue;
						enemies.Add(other);
					}
				}

				var isBot = !isHuman && !isPassive && enemies.Count > 0;
				playerNodes.Add(BuildPlayerNode(
					pIdx++,
					openName,
					houseCountries[rawName],
					houseColors[rawName],
					isHuman,
					isPassive,
					isBot,
					allies.ToList(),
					enemies));
			}

			// Emit Actors (overlay/terrain first, then Structures/Units/Infantry/Aircraft with exact owners & tags)
			var finalActors = new List<MiniYamlNode>();
			var placedActorTags = new List<(string ActorId, string TagId)>();
			var placedActorMissions = new List<(string ActorId, string Mission)>();
			var placedActorVeterancy = new List<(string ActorId, int Levels)>();
			var actorCounter = 0;

			foreach (var ov in overlayAndTerrainActors)
				finalActors.Add(new MiniYamlNode($"Actor{actorCounter++}", ov.Value));

			var neutralOnlyActors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var kv in utility.ModData.DefaultRules.Actors)
			{
				var rso = kv.Value.TraitInfoOrDefault<RequiresSpecificOwnersInfo>();
				if (rso != null && rso.ValidOwnerNames.Contains("Neutral") && rso.ValidOwnerNames.Count == 1)
					neutralOnlyActors.Add(kv.Key);
			}

			// Campaign missions intentionally place hidden power plants/radars in the shroud border outside camera Bounds;
			// keep any structure inside MapSize and let the FrozenUnderFog projection pass below prune unprojectable edge props.
			var mapGridBounds = new Rectangle(0, 0, mapWidth, mapHeight);
			EmitPlacedSection(doc.GetSectionOrNull("Structures"), "Structures", ra2Width, mapWidth, mapHeight, mapGridBounds, catalog, houseMap, neutralOnlyActors,
				finalActors, placedActorTags, placedActorMissions, placedActorVeterancy, ref actorCounter);
			EmitPlacedSection(doc.GetSectionOrNull("Units"), "Units", ra2Width, mapWidth, mapHeight, mapGridBounds, catalog, houseMap, neutralOnlyActors,
				finalActors, placedActorTags, placedActorMissions, placedActorVeterancy, ref actorCounter);
			EmitPlacedSection(doc.GetSectionOrNull("Infantry"), "Infantry", ra2Width, mapWidth, mapHeight, mapGridBounds, catalog, houseMap, neutralOnlyActors,
				finalActors, placedActorTags, placedActorMissions, placedActorVeterancy, ref actorCounter);
			EmitPlacedSection(doc.GetSectionOrNull("Aircraft"), "Aircraft", ra2Width, mapWidth, mapHeight, mapGridBounds, catalog, houseMap, neutralOnlyActors,
				finalActors, placedActorTags, placedActorMissions, placedActorVeterancy, ref actorCounter);

			// Build map.yaml
			var metaSec = metaDoc.GetSectionOrNull("CampaignMeta");
			var title = metaSec?.GetValueOrDefault("Title")?.Trim();
			if (string.IsNullOrEmpty(title))
				title = mapped.Title;

			var modId = utility.ModData.Manifest.Id;
			var rulesIncludes = modId.Equals("yr", StringComparison.OrdinalIgnoreCase) && utility.ModData.DefaultFileSystem.Exists("yr|rules/yr-campaign-rules.yaml")
				? "ra2|rules/campaign-rules.yaml, yr|rules/yr-campaign-rules.yaml, rules.yaml"
				: "ra2|rules/campaign-rules.yaml, rules.yaml";

			var existingRulesNode = baseNodes.FirstOrDefault(n => n.Key == "Rules");
			var mapYamlNodes = new List<MiniYamlNode>
			{
				new("MapFormat", "11"),
				new("RequiresMod", modId),
				new("Title", title),
				new("Author", "Westwood Studios"),
				new("Tileset", mapped.Tileset),
				new("MapSize", $"{mapped.MapSize.Width},{mapped.MapSize.Height}"),
				new("Bounds", $"{effectiveBounds.X},{effectiveBounds.Y},{effectiveBounds.Width},{effectiveBounds.Height}"),
				new("PlayableBounds", $"{effectivePlayableBounds.X},{effectivePlayableBounds.Y},{effectivePlayableBounds.Width},{effectivePlayableBounds.Height}"),
				new("Visibility", "MissionSelector"),
				new("Categories", "Campaign"),
				new("Players", new MiniYaml("", playerNodes)),
				new("Actors", new MiniYaml("", finalActors)),
				new("Rules", new MiniYaml(rulesIncludes, existingRulesNode?.Value.Nodes ?? new List<MiniYamlNode>()))
			};

			var existingWeaponsNode = baseNodes.FirstOrDefault(n => n.Key == "Weapons");
			var weaponsYamlPath = Path.Combine(outDir, "weapons.yaml");
			var hasWeaponsFile = File.Exists(weaponsYamlPath);
			var embeddedWeaponNodes = existingWeaponsNode?.Value.Nodes ?? new List<MiniYamlNode>();
			if (hasWeaponsFile && embeddedWeaponNodes.Count > 0)
			{
				var explicitWeaponKeys = new HashSet<string>(
					MiniYaml.FromFile(weaponsYamlPath).Select(n => n.Key),
					StringComparer.OrdinalIgnoreCase);
				embeddedWeaponNodes = embeddedWeaponNodes
					.Where(n => !explicitWeaponKeys.Contains(n.Key))
					.ToList();
			}

			if (hasWeaponsFile || embeddedWeaponNodes.Count > 0)
				mapYamlNodes.Add(new MiniYamlNode("Weapons", new MiniYaml(hasWeaponsFile ? "weapons.yaml" : "", embeddedWeaponNodes)));

			File.WriteAllText(Path.Combine(outDir, "map.yaml"), mapYamlNodes.WriteToString(), new UTF8Encoding(false));

			// Validate every actor with FrozenUnderFog against exact map cell projection so elevated edge props never crash FrozenActor..ctor
			var prunedCount = 0;
			using (var folder = new Folder(outDir))
			{
				var checkMap = new Map(utility.ModData, folder);
				var keptActors = new List<MiniYamlNode>(finalActors.Count);
				var prunedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

				foreach (var actorNode in finalActors)
				{
					var type = actorNode.Value.Value?.ToLowerInvariant() ?? "";
					var locNode = actorNode.Value.Nodes.FirstOrDefault(n => n.Key == "Location");
					if (locNode != null && checkMap.Rules.Actors.TryGetValue(type, out var ai) && ai.HasTraitInfo<FrozenUnderFogInfo>())
					{
						var lp = locNode.Value.Value.Split(',');
						if (lp.Length == 2 &&
							int.TryParse(lp[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var lx) &&
							int.TryParse(lp[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ly))
						{
							var loc = new CPos(lx, ly);
							var buildingInfo = ai.TraitInfoOrDefault<BuildingInfo>();
							var footprintCells = buildingInfo?.FrozenUnderFogTiles(loc).ToList() ?? new List<CPos> { loc };
							var hasProjected = footprintCells
								.SelectMany(c => checkMap.ProjectedCellsCovering(c.ToMPos(checkMap)))
								.Any(p => p.U >= 0 && p.U < mapWidth && p.V >= 0 && p.V < mapHeight);
							if (!hasProjected)
							{
								prunedIds.Add(actorNode.Key);
								prunedCount++;
								continue;
							}
						}
					}

					keptActors.Add(actorNode);
				}

				if (prunedCount > 0)
				{
					finalActors = keptActors;
					placedActorTags.RemoveAll(t => prunedIds.Contains(t.ActorId));
					placedActorMissions.RemoveAll(m => prunedIds.Contains(m.ActorId));
					var actorsIdx = mapYamlNodes.FindIndex(n => n.Key == "Actors");
					mapYamlNodes[actorsIdx] = new MiniYamlNode("Actors", new MiniYaml("", finalActors));
					File.WriteAllText(Path.Combine(outDir, "map.yaml"), mapYamlNodes.WriteToString(), new UTF8Encoding(false));
				}
			}

			// Build campaign.ini
			var ini = new StringBuilder();
			ini.AppendLine("; Auto-generated from original RA2 1.006 mission data. Do not invent values.");
			ini.AppendLine("[CampaignMeta]");
			ini.AppendLine($"Ra2Width={ra2Width}");
			ini.AppendLine($"Ra2Height={ra2Height}");
			if (effectiveBounds != mapped.Bounds || effectivePlayableBounds != mapped.PlayableBounds)
			{
				var rawLocalSize = mapSec?.GetValueOrDefault("LocalSize")?.Trim();
				if (!string.IsNullOrEmpty(rawLocalSize))
					ini.AppendLine($"LocalSize={rawLocalSize}");
			}

			ini.AppendLine($"HouseBaseIndex={metaSec?.GetValueOrDefault("HouseBaseIndex") ?? "13"}");
			ini.AppendLine($"PlayerHouse={doc.GetSectionOrNull("Basic")?.GetValueOrDefault("Player") ?? "Player House"}");
			ini.AppendLine($"NextMission={metaSec?.GetValueOrDefault("NextMission") ?? ""}");
			ini.AppendLine();

			// Collect dynamic section names referenced by Houses/TaskForces/ScriptTypes/TeamTypes
			var dynamicSections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var secName in new[] { "Houses", "TaskForces", "ScriptTypes", "TeamTypes" })
			{
				var s = doc.GetSectionOrNull(secName);
				if (s != null)
					foreach (var e in s.Entries)
						dynamicSections.Add(e.Value.Trim());
			}

			foreach (var sec in doc.Sections)
			{
				if (!VerbatimCampaignSections.Contains(sec.Name) && !dynamicSections.Contains(sec.Name))
					continue;

				ini.AppendLine($"[{sec.Name}]");
				foreach (var e in sec.Entries)
					ini.AppendLine($"{e.Key}={e.Value}");
				ini.AppendLine();
			}

			ini.AppendLine("[PlacedActorTags]");
			foreach (var (aid, tid) in placedActorTags)
				ini.AppendLine($"{aid}={tid}");
			ini.AppendLine();

			ini.AppendLine("[PlacedActorMissions]");
			foreach (var (aid, m) in placedActorMissions)
				ini.AppendLine($"{aid}={m}");
			ini.AppendLine();

			if (placedActorVeterancy.Count > 0)
			{
				ini.AppendLine("[PlacedActorVeterancy]");
				foreach (var (aid, lv) in placedActorVeterancy)
					ini.AppendLine($"{aid}={lv.ToString(CultureInfo.InvariantCulture)}");
				ini.AppendLine();
			}

			// Append pre-resolved 1.006 tables from metaIniPath (skipping CampaignMeta which we already emitted)
			// and append map-local type additions ([BuildingTypes], [VehicleTypes], [InfantryTypes], [AircraftTypes])
			// with RA2/YR Find_Or_Allocate deduplication so map-local clones (e.g. CAPOWR01..08) match trigger indices.
			var localTypeMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
			{
				["BuildingTypesTable"] = "BuildingTypes",
				["VehicleTypesTable"] = "VehicleTypes",
				["InfantryTypesTable"] = "InfantryTypes",
				["AircraftTypesTable"] = "AircraftTypes"
			};
			var objectTechLevels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
			foreach (var sec in metaDoc.Sections)
			{
				if (sec.Name.Equals("CampaignMeta", StringComparison.OrdinalIgnoreCase))
					continue;

				if (sec.Name.Equals("ObjectTechLevels", StringComparison.OrdinalIgnoreCase))
				{
					foreach (var e in sec.Entries)
					{
						var norm = RA2CampaignData.NormalizeActorType(e.Key);
						if (!string.IsNullOrEmpty(norm) && int.TryParse(e.Value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var tl))
							objectTechLevels[norm] = tl;
					}

					continue;
				}

				ini.AppendLine($"[{sec.Name}]");
				if (localTypeMap.TryGetValue(sec.Name, out var mapSecName))
				{
					var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
					var nextIdx = 0;
					foreach (var e in sec.Entries)
					{
						var v = e.Value?.Trim();
						if (!string.IsNullOrEmpty(v) && seen.Add(v))
							ini.AppendLine($"{nextIdx++}={v}");
					}

					var mapTypeSec = doc.GetSectionOrNull(mapSecName);
					if (mapTypeSec != null)
					{
						foreach (var e in mapTypeSec.Entries)
						{
							var v = e.Value?.Trim();
							if (!string.IsNullOrEmpty(v) && seen.Add(v))
								ini.AppendLine($"{nextIdx++}={v}");
						}
					}
				}
				else
				{
					foreach (var e in sec.Entries)
						ini.AppendLine($"{e.Key}={e.Value}");
				}

				ini.AppendLine();
			}

			// Overlay any map-local [Object] TechLevel= overrides on top of rules.ini/rulesmd.ini [ObjectTechLevels].
			foreach (var sec in doc.Sections)
			{
				if (VerbatimCampaignSections.Contains(sec.Name) || dynamicSections.Contains(sec.Name) || houseMap.ContainsKey(sec.Name))
					continue;

				var rawTl = sec.GetValueOrDefault("TechLevel");
				if (!string.IsNullOrWhiteSpace(rawTl) && int.TryParse(rawTl.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var localTl))
				{
					var norm = RA2CampaignData.NormalizeActorType(sec.Name);
					if (!string.IsNullOrEmpty(norm))
						objectTechLevels[norm] = localTl;
				}
			}

			if (objectTechLevels.Count > 0)
			{
				ini.AppendLine("[ObjectTechLevels]");
				foreach (var kv in objectTechLevels.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
					ini.AppendLine($"{kv.Key}={kv.Value.ToString(CultureInfo.InvariantCulture)}");
				ini.AppendLine();
			}

			File.WriteAllText(Path.Combine(outDir, "campaign.ini"), ini.ToString(), new UTF8Encoding(false));

			Console.WriteLine($"Converted campaign map '{title}' -> {outDir}");
			Console.WriteLine($"  Houses: {houseOrder.Count}, Actors: {finalActors.Count}, TaggedActors: {placedActorTags.Count}, Warnings: {warnings.Count}");
		}

		static HashSet<(string Type, string Loc)> CollectPlacedSectionCells(MprIniDocument doc, int ra2Width, int mapWidth, int mapHeight)
		{
			var set = new HashSet<(string, string)>();
			foreach (var secName in new[] { "Structures", "Units", "Infantry", "Aircraft" })
			{
				var sec = doc.GetSectionOrNull(secName);
				if (sec == null)
					continue;

				foreach (var e in sec.Entries)
				{
					var p = e.Value.Split(',');
					if (p.Length < 5)
						continue;
					if (!int.TryParse(p[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rx) ||
						!int.TryParse(p[4].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ry))
						continue;

					if (MprMapMapper.TryConvertRa2Cell(rx, ry, ra2Width, mapWidth, mapHeight, out var cell, out _))
					{
						var type = RA2CampaignData.NormalizeActorType(p[1]);
						set.Add((type, $"{cell.X},{cell.Y}"));
					}
				}
			}

			return set;
		}

		static void EmitPlacedSection(
			MprIniSection section,
			string sectionType,
			int ra2Width,
			int mapWidth,
			int mapHeight,
			Rectangle mapBounds,
			MprRulesCatalog catalog,
			Dictionary<string, string> houseMap,
			HashSet<string> neutralOnlyActors,
			List<MiniYamlNode> finalActors,
			List<(string, string)> placedActorTags,
			List<(string, string)> placedActorMissions,
			List<(string, int)> placedActorVeterancy,
			ref int actorCounter)
		{
			if (section == null)
				return;

			foreach (var e in section.Entries)
			{
				var p = e.Value.Split(',');
				if (p.Length < 6)
					continue;

				var rawOwner = p[0].Trim();
				var actorType = RA2CampaignData.NormalizeActorType(p[1]);
				if (catalog != null && !catalog.IsKnownActor(actorType) && !CampaignOnlyActors.Contains(actorType))
				{
					Console.WriteLine($"  Skipping unknown campaign actor '{actorType}' in [{sectionType}]");
					continue;
				}

				if (!int.TryParse(p[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rawHealth) ||
					!int.TryParse(p[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rx) ||
					!int.TryParse(p[4].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ry))
					continue;

				if (!MprMapMapper.TryConvertRa2Cell(rx, ry, ra2Width, mapWidth, mapHeight, out var cell, out var uv))
					continue;

				if (sectionType == "Structures" && !IsStructureFootprintInsideBounds(actorType, cell, mapBounds))
					continue;

				var owner = neutralOnlyActors.Contains(actorType)
					? "Neutral"
					: (houseMap.TryGetValue(rawOwner, out var mappedOwner) ? mappedOwner : "Neutral");
				var facingField = sectionType == "Infantry" ? (p.Length > 7 ? p[7] : "0") : p[5];
				int.TryParse(facingField.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rawFacing);
				var facing = MprMapMapper.ConvertRa2Facing(rawFacing);

				var emittedType = actorType;
				var startedAsRubble = false;
				if (sectionType == "Structures" && rawHealth <= 0)
				{
					var rubbleType = actorType + ".rubble";
					if (catalog != null && catalog.IsKnownActor(rubbleType))
					{
						emittedType = rubbleType;
						startedAsRubble = true;
					}
				}

				var health = MprMapMapper.ConvertRa2Health(rawHealth);

				var actorNodes = new List<MiniYamlNode>
				{
					new("Owner", owner),
					new("Location", $"{cell.X},{cell.Y}")
				};

				if (sectionType == "Infantry" && p.Length > 5 && int.TryParse(p[5].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rawSub))
					actorNodes.Add(new MiniYamlNode("SubCell", MprMapMapper.ConvertRa2SubCell(rawSub).ToString(CultureInfo.InvariantCulture)));

				if (sectionType != "Structures")
					actorNodes.Add(new MiniYamlNode("Facing", facing.ToString(CultureInfo.InvariantCulture)));

				if (!startedAsRubble && health < 100)
					actorNodes.Add(new MiniYamlNode("Health", health.ToString(CultureInfo.InvariantCulture)));

				var actorKey = $"Actor{actorCounter++}";
				finalActors.Add(new MiniYamlNode(actorKey, new MiniYaml(emittedType, actorNodes)));

				// Tag index: Structures=6, Units=7, Infantry=8, Aircraft=7 (RA2/YR: Owner,Type,Health,X,Y,Facing,Mission,Tag,Veteran,...)
				var tagIdx = sectionType switch
				{
					"Structures" => 6,
					"Units" => 7,
					"Infantry" => 8,
					"Aircraft" => 7,
					_ => 6
				};

				if (p.Length > tagIdx)
				{
					var tag = p[tagIdx].Trim();
					if (!string.IsNullOrEmpty(tag) && !tag.Equals("None", StringComparison.OrdinalIgnoreCase))
						placedActorTags.Add((actorKey, tag));
				}

				// Mission index: Units=6, Infantry=6, Aircraft=6
				if ((sectionType == "Units" || sectionType == "Infantry" || sectionType == "Aircraft") && p.Length > 6)
				{
					var mission = p[6].Trim();
					if (!string.IsNullOrEmpty(mission))
						placedActorMissions.Add((actorKey, mission));
				}

				// Veteran index: Units=8, Aircraft=8, Infantry=9 (0..99=Rookie, 100..199=Veteran, 200+=Elite)
				var vetIdx = sectionType switch
				{
					"Units" => 8,
					"Aircraft" => 8,
					"Infantry" => 9,
					_ => -1
				};
				if (vetIdx > 0 && p.Length > vetIdx &&
					int.TryParse(p[vetIdx].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rawVet) &&
					rawVet >= 100)
				{
					var levels = rawVet >= 200 ? 2 : 1;
					placedActorVeterancy.Add((actorKey, levels));
				}
			}
		}

		static MiniYamlNode BuildPlayerNode(
			int index,
			string name,
			string faction,
			string colorHex,
			bool playable,
			bool nonCombatant,
			bool isBot,
			List<string> allies,
			List<string> enemies)
		{
			var nodes = new List<MiniYamlNode>
			{
				new("Name", name),
				new("AllowBots", "False"),
				new("Faction", faction),
				new("Color", colorHex),
				new("LockFaction", "True"),
				new("LockColor", "True"),
				new("LockSpawn", "True"),
				new("LockTeam", "True")
			};

			if (playable)
			{
				nodes.Add(new MiniYamlNode("Playable", "True"));
				nodes.Add(new MiniYamlNode("Required", "True"));
			}
			else if (nonCombatant)
			{
				nodes.Add(new MiniYamlNode("NonCombatant", "True"));
				nodes.Add(new MiniYamlNode("OwnsWorld", name == "Neutral" ? "True" : "False"));
			}
			else if (isBot)
			{
				nodes.Add(new MiniYamlNode("Bot", "campaign"));
			}

			if (allies != null && allies.Count > 0)
				nodes.Add(new MiniYamlNode("Allies", string.Join(", ", allies)));
			if (enemies != null && enemies.Count > 0)
				nodes.Add(new MiniYamlNode("Enemies", string.Join(", ", enemies)));

			return new MiniYamlNode($"PlayerReference@{name}", new MiniYaml("", nodes));
		}

		static readonly HashSet<string> SovietFactions = new(StringComparer.OrdinalIgnoreCase) { "russia", "libya", "iraq", "cuba" };
		static readonly HashSet<string> AlliedFactions = new(StringComparer.OrdinalIgnoreCase) { "america", "korea", "france", "germany", "england" };

		static string ResolveFaction(string parentCountry, string side)
		{
			string pf = null;
			var hasParent = !string.IsNullOrEmpty(parentCountry) && CountryToFaction.TryGetValue(parentCountry, out pf);
			if (side.Equals("ThirdSide", StringComparison.OrdinalIgnoreCase))
				return "yuri";
			if (side.Equals("Nod", StringComparison.OrdinalIgnoreCase))
				return hasParent && SovietFactions.Contains(pf) ? pf : "russia";
			if (side.Equals("GDI", StringComparison.OrdinalIgnoreCase))
				return hasParent && AlliedFactions.Contains(pf) ? pf : "america";

			return hasParent ? pf : "america";
		}

		static bool IsStructureFootprintInsideBounds(string actorType, CPos topLeft, Rectangle mapBounds)
		{
			var dimX = 1;
			var dimY = 1;
			var rules = Game.ModData?.DefaultRules;
			if (rules != null && rules.Actors.TryGetValue(actorType, out var ai))
			{
				var bi = ai.TraitInfoOrDefault<BuildingInfo>();
				if (bi != null)
				{
					dimX = Math.Max(1, bi.Dimensions.X);
					dimY = Math.Max(1, bi.Dimensions.Y);
				}
			}

			for (var dy = 0; dy < dimY; dy++)
			{
				for (var dx = 0; dx < dimX; dx++)
				{
					var uv = new CPos(topLeft.X + dx, topLeft.Y + dy).ToMPos(MapGridType.RectangularIsometric);
					if (mapBounds.Contains(uv.U, uv.V))
						return true;
				}
			}

			return false;
		}

		static (Rectangle Bounds, Rectangle PlayableBounds) ExpandBoundsForResizeViewActions(
			MprIniDocument doc, Rectangle bounds, Rectangle playableBounds, int mapWidth, int mapHeight)
		{
			var actionsSec = doc.GetSectionOrNull("Actions");
			if (actionsSec == null)
				return (bounds, playableBounds);

			foreach (var e in actionsSec.Entries)
			{
				var parts = e.Value.Split(',');
				if (parts.Length < 9 || !int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var count))
					continue;

				var idx = 1;
				for (var i = 0; i < count && idx + 7 < parts.Length; i++, idx += 8)
				{
					if (parts[idx].Trim() != "40")
						continue;

					if (!int.TryParse(parts[idx + 3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var lx) ||
						!int.TryParse(parts[idx + 4].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ly) ||
						!int.TryParse(parts[idx + 5].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var lw) ||
						!int.TryParse(parts[idx + 6].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var lh) ||
						lw < 2 || lh < 2)
						continue;

					var playX = Math.Clamp(lx, 1, Math.Max(1, mapWidth - 2));
					var playY = Math.Clamp(2 * ly, 1, Math.Max(1, mapHeight - 2));
					var playW = Math.Clamp(lw, 1, Math.Max(1, mapWidth - 1 - playX));
					var playH = Math.Clamp(2 * lh, 1, Math.Max(1, mapHeight - 1 - playY));
					playableBounds = Rectangle.Union(playableBounds, new Rectangle(playX, playY, playW, playH));

					var bLeft = Math.Clamp(lx, 1, Math.Max(1, mapWidth - 2));
					var bRight = Math.Clamp(lx + lw, bLeft + 1, Math.Max(bLeft + 1, mapWidth - 1));
					var bTop = Math.Clamp(2 * ly - 5, 1, Math.Max(1, mapHeight - 2));
					var bBottom = Math.Clamp(2 * (ly + lh) + 3, bTop + 1, Math.Max(bTop + 1, mapHeight - 1));
					bounds = Rectangle.Union(bounds, Rectangle.FromLTRB(bLeft, bTop, bRight, bBottom));
				}
			}

			return (bounds, playableBounds);
		}

		static bool IsPassiveCampaignHouseName(string rawName, string country)
		{
			if (string.IsNullOrWhiteSpace(rawName))
				return true;

			if (rawName.Contains("Army", StringComparison.OrdinalIgnoreCase))
				return false;

			if (rawName.Contains("Neutral", StringComparison.OrdinalIgnoreCase) ||
				rawName.Equals("PowerHouse", StringComparison.OrdinalIgnoreCase) ||
				rawName.Equals("BridgeHouse", StringComparison.OrdinalIgnoreCase) ||
				rawName.Contains("Civ", StringComparison.OrdinalIgnoreCase))
				return true;

			if (!string.IsNullOrWhiteSpace(country) &&
				(country.Contains("Neutral", StringComparison.OrdinalIgnoreCase) ||
				 (country.Contains("Civ", StringComparison.OrdinalIgnoreCase) && !country.Contains("Army", StringComparison.OrdinalIgnoreCase))))
				return true;

			return false;
		}

		static HashSet<string> CollectCombatTeamHouses(MprIniDocument doc)
		{
			var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var teamTypes = doc.GetSectionOrNull("TeamTypes");
			if (teamTypes == null)
				return result;

			foreach (var e in teamTypes.Entries)
			{
				var ts = doc.GetSectionOrNull(e.Value.Trim());
				var house = ts?.GetValueOrDefault("House")?.Trim();
				var tfId = ts?.GetValueOrDefault("TaskForce")?.Trim();
				if (string.IsNullOrEmpty(house) || string.IsNullOrEmpty(tfId))
					continue;

				var tf = doc.GetSectionOrNull(tfId);
				if (tf == null)
					continue;

				foreach (var te in tf.Entries)
				{
					if (!int.TryParse(te.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
						continue;
					var comma = te.Value.IndexOf(',');
					if (comma < 0)
						continue;
					var unitType = te.Value[(comma + 1)..].Trim();
					if (!IsAmbientCivilianActorType(unitType))
					{
						result.Add(house);
						break;
					}
				}
			}

			return result;
		}

		static bool IsAmbientCivilianActorType(string rawType)
		{
			if (string.IsNullOrWhiteSpace(rawType))
				return true;
			var t = rawType.Trim().ToLowerInvariant();
			return t.StartsWith("civ", StringComparison.Ordinal) ||
				t is "car" or "bus" or "taxi" or "ptruck" or "cop" or "cona" or "cblc" or "caml" or "cow" or "limo" or "euroc" or "jeep" or "stang" or "suvb" or "wini" or "dnoaa" or "dnob";
		}

		static bool IsTruthy(string v)
		{
			if (string.IsNullOrWhiteSpace(v))
				return false;
			v = v.Trim();
			return v.Equals("yes", StringComparison.OrdinalIgnoreCase) || v.Equals("true", StringComparison.OrdinalIgnoreCase) || v == "1";
		}
	}
}
