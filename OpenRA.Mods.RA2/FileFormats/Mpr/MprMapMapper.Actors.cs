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
		static void ParseTerrainActors(
			MprIniSection section,
			int ra2Width,
			int mapWidth,
			int mapHeight,
			MprRulesCatalog catalog,
			List<PlacedActor> actors,
			string label,
			Action<string> logWarning)
		{
			if (section == null)
				return;

			foreach (var entry in section.Entries)
			{
				if (!int.TryParse(entry.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var coord) || coord <= 0)
				{
					logWarning?.Invoke($"[MPR:{label}] Section [Terrain] key '{entry.Key}': invalid cell coordinate, skipping.");
					continue;
				}

				var rx = coord % 1000;
				var ry = coord / 1000;
				if (!TryConvertRa2Cell(rx, ry, ra2Width, mapWidth, mapHeight, out var cell, out _))
				{
					logWarning?.Invoke($"[MPR:{label}] Section [Terrain] key '{entry.Key}': cell ({rx},{ry}) out of map bounds, skipping '{entry.Value}'.");
					continue;
				}

				var rawType = entry.Value.Split(',')[0].Trim();
				TryAddNeutralActor(rawType, cell, catalog, actors, "Terrain", label, logWarning);
			}
		}

		static void ParseWaypoints(
			MprIniSection section,
			int ra2Width,
			int mapWidth,
			int mapHeight,
			MprRulesCatalog catalog,
			List<CPos> mpSpawnCells,
			List<PlacedActor> waypointActors,
			string label,
			Action<string> logWarning)
		{
			if (section == null)
				return;

			var parsed = new List<(int Index, CPos Cell)>();
			foreach (var entry in section.Entries)
			{
				if (!int.TryParse(entry.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var wpIdx) || wpIdx < 0)
				{
					logWarning?.Invoke($"[MPR:{label}] Section [Waypoints] key '{entry.Key}': invalid waypoint index, skipping.");
					continue;
				}

				if (!int.TryParse(entry.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var coord) || coord <= 0)
				{
					logWarning?.Invoke($"[MPR:{label}] Section [Waypoints] key '{entry.Key}': invalid waypoint coordinate '{entry.Value}', skipping.");
					continue;
				}

				var rx = coord % 1000;
				var ry = coord / 1000;
				if (!TryConvertRa2Cell(rx, ry, ra2Width, mapWidth, mapHeight, out var cell, out _))
				{
					logWarning?.Invoke($"[MPR:{label}] Section [Waypoints] key '{entry.Key}': waypoint ({rx},{ry}) out of map bounds, skipping.");
					continue;
				}

				parsed.Add((wpIdx, cell));
			}

			parsed.Sort((a, b) => a.Index.CompareTo(b.Index));
			foreach (var (wpIdx, cell) in parsed)
			{
				if (wpIdx < 8)
				{
					if (catalog == null || catalog.IsKnownActor("mpspawn"))
					{
						mpSpawnCells.Add(cell);
						waypointActors.Add(new PlacedActor("mpspawn", cell, "Neutral", null, null, null));
					}
				}
				else if (catalog == null || catalog.IsKnownActor("waypoint"))
				{
					waypointActors.Add(new PlacedActor("waypoint", cell, "Neutral", null, null, null));
				}
			}
		}

		static HashSet<string> CollectPlayerControlledHouses(MprIniDocument doc)
		{
			var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var sec in doc.Sections)
			{
				if (IsTruthyIniBool(sec.GetValueOrDefault("PlayerControl")))
					result.Add(sec.Name);
			}

			return result;
		}

		static string ResolveActorOwner(
			string rawHouse,
			MprIniDocument doc,
			HashSet<string> playerControlledHouses,
			Dictionary<string, string> customOwnedHouses)
		{
			if (string.IsNullOrWhiteSpace(rawHouse) || NeutralHouseNames.Contains(rawHouse.Trim()))
				return "Neutral";

			var trimmed = rawHouse.Trim();
			if (playerControlledHouses.Contains(trimmed))
			{
				var sanitized = SanitizeIdentifier(trimmed);
				if (!customOwnedHouses.ContainsKey(sanitized))
				{
					var houseSec = doc.GetSectionOrNull(trimmed);
					var country = houseSec?.GetValueOrDefault("Country") ?? houseSec?.GetValueOrDefault("ActsLike") ?? trimmed;
					var faction = CountryToFaction.TryGetValue(country.Trim(), out var mapped) ? mapped : "Random";
					customOwnedHouses[sanitized] = faction;
				}

				return sanitized;
			}

			return "Creeps";
		}

		static void ParseStructures(
			MprIniSection section,
			int ra2Width,
			int mapWidth,
			int mapHeight,
			MprRulesCatalog catalog,
			MprIniDocument doc,
			HashSet<string> playerControlledHouses,
			Dictionary<string, string> customOwnedHouses,
			List<PlacedActor> actors,
			string label,
			Action<string> logWarning)
		{
			if (section == null)
				return;

			// [Structures] format: Index=Owner,Type,Health,X,Y,Facing,...
			foreach (var entry in section.Entries)
			{
				var parts = entry.Value.Split(',');
				if (parts.Length < 6 ||
					!int.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rawHealth) ||
					!int.TryParse(parts[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rx) ||
					!int.TryParse(parts[4].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ry) ||
					!int.TryParse(parts[5].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rawFacing))
				{
					logWarning?.Invoke($"[MPR:{label}] Section [Structures] key '{entry.Key}': malformed entry '{entry.Value}', skipping.");
					continue;
				}

				if (!TryConvertRa2Cell(rx, ry, ra2Width, mapWidth, mapHeight, out var cell, out _))
				{
					logWarning?.Invoke($"[MPR:{label}] Section [Structures] key '{entry.Key}': cell ({rx},{ry}) out of map bounds, skipping '{parts[1].Trim()}'.");
					continue;
				}

				var actorType = ResolveActorType(parts[1], catalog);
				if (actorType == null)
				{
					logWarning?.Invoke($"[MPR:{label}] Section [Structures] key '{entry.Key}': unknown structure '{parts[1].Trim()}', skipping.");
					continue;
				}

				var owner = ResolveActorOwner(parts[0], doc, playerControlledHouses, customOwnedHouses);
				if (rawHealth <= 0)
				{
					var rubbleType = actorType + ".rubble";
					if (catalog.IsKnownActor(rubbleType))
					{
						actors.Add(new PlacedActor(rubbleType, cell, owner, ConvertRa2Facing(rawFacing), null, null));
						continue;
					}
				}

				var health = ConvertRa2Health(rawHealth);
				var facing = ConvertRa2Facing(rawFacing);
				actors.Add(new PlacedActor(actorType, cell, owner, facing, health < 100 ? health : null, null));
			}
		}

		static void ParseUnits(
			MprIniSection section,
			string sectionLabel,
			int ra2Width,
			int mapWidth,
			int mapHeight,
			MprRulesCatalog catalog,
			MprIniDocument doc,
			HashSet<string> playerControlledHouses,
			Dictionary<string, string> customOwnedHouses,
			List<PlacedActor> actors,
			string label,
			Action<string> logWarning)
		{
			if (section == null)
				return;

			// [Units] and [Aircraft] format: Index=Owner,Type,Health,X,Y,Facing,Mission,...
			foreach (var entry in section.Entries)
			{
				var parts = entry.Value.Split(',');
				if (parts.Length < 6 ||
					!int.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rawHealth) ||
					!int.TryParse(parts[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rx) ||
					!int.TryParse(parts[4].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ry) ||
					!int.TryParse(parts[5].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rawFacing))
				{
					logWarning?.Invoke($"[MPR:{label}] Section [{sectionLabel}] key '{entry.Key}': malformed entry '{entry.Value}', skipping.");
					continue;
				}

				if (!TryConvertRa2Cell(rx, ry, ra2Width, mapWidth, mapHeight, out var cell, out _))
				{
					logWarning?.Invoke($"[MPR:{label}] Section [{sectionLabel}] key '{entry.Key}': cell ({rx},{ry}) out of map bounds, skipping '{parts[1].Trim()}'.");
					continue;
				}

				var actorType = ResolveActorType(parts[1], catalog);
				if (actorType == null)
				{
					logWarning?.Invoke($"[MPR:{label}] Section [{sectionLabel}] key '{entry.Key}': unknown actor '{parts[1].Trim()}', skipping.");
					continue;
				}

				var owner = ResolveActorOwner(parts[0], doc, playerControlledHouses, customOwnedHouses);
				var health = ConvertRa2Health(rawHealth);
				var facing = ConvertRa2Facing(rawFacing);
				actors.Add(new PlacedActor(actorType, cell, owner, facing, health < 100 ? health : null, null));
			}
		}

		static void ParseInfantry(
			MprIniSection section,
			int ra2Width,
			int mapWidth,
			int mapHeight,
			MprRulesCatalog catalog,
			MprIniDocument doc,
			HashSet<string> playerControlledHouses,
			Dictionary<string, string> customOwnedHouses,
			List<PlacedActor> actors,
			string label,
			Action<string> logWarning)
		{
			if (section == null)
				return;

			// [Infantry] format: Index=Owner,Type,Health,X,Y,SubCell,Mission,Facing,...
			foreach (var entry in section.Entries)
			{
				var parts = entry.Value.Split(',');
				if (parts.Length < 8 ||
					!int.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rawHealth) ||
					!int.TryParse(parts[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rx) ||
					!int.TryParse(parts[4].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ry) ||
					!int.TryParse(parts[5].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rawSubCell) ||
					!int.TryParse(parts[7].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rawFacing))
				{
					logWarning?.Invoke($"[MPR:{label}] Section [Infantry] key '{entry.Key}': malformed entry '{entry.Value}', skipping.");
					continue;
				}

				if (!TryConvertRa2Cell(rx, ry, ra2Width, mapWidth, mapHeight, out var cell, out _))
				{
					logWarning?.Invoke($"[MPR:{label}] Section [Infantry] key '{entry.Key}': cell ({rx},{ry}) out of map bounds, skipping '{parts[1].Trim()}'.");
					continue;
				}

				var actorType = ResolveActorType(parts[1], catalog);
				if (actorType == null)
				{
					logWarning?.Invoke($"[MPR:{label}] Section [Infantry] key '{entry.Key}': unknown infantry '{parts[1].Trim()}', skipping.");
					continue;
				}

				var owner = ResolveActorOwner(parts[0], doc, playerControlledHouses, customOwnedHouses);
				var health = ConvertRa2Health(rawHealth);
				var facing = ConvertRa2Facing(rawFacing);
				var subCell = ConvertRa2SubCell(rawSubCell);
				actors.Add(new PlacedActor(actorType, cell, owner, facing, health < 100 ? health : null, subCell));
			}
		}

		static void TryAddNeutralActor(
			string rawActorType,
			CPos cell,
			MprRulesCatalog catalog,
			List<PlacedActor> actors,
			string sectionName,
			string label,
			Action<string> logWarning)
		{
			var resolved = ResolveActorType(rawActorType, catalog);
			if (resolved == null)
			{
				logWarning?.Invoke($"[MPR:{label}] Section [{sectionName}]: unknown actor '{rawActorType}', skipping.");
				return;
			}

			actors.Add(new PlacedActor(resolved, cell, "Neutral", null, null, null));
		}

		static string ResolveActorType(string rawName, MprRulesCatalog catalog)
		{
			var normalized = NormalizeActorAlias(rawName);
			if (normalized == null || (catalog != null && !catalog.IsKnownActor(normalized)))
				return null;

			return normalized;
		}

		internal static string NormalizeActorAlias(string rawName)
		{
			if (string.IsNullOrWhiteSpace(rawName))
				return null;

			var normalized = rawName.Trim().ToLowerInvariant();
			return ActorAliases.TryGetValue(normalized, out var alias) ? alias : normalized;
		}
	}
}
