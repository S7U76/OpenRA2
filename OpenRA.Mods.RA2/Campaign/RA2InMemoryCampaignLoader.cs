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
using OpenRA.Mods.RA2.FileFormats;
using OpenRA.Mods.RA2.FileFormats.Mpr;
using OpenRA.Mods.RA2.Mods;

namespace OpenRA.Mods.RA2.Campaign
{
	public sealed class RA2CampaignMissionDescriptor
	{
		public string Id { get; init; } = "";
		public string ScenarioFile { get; init; } = "";
		public string Title { get; init; } = "";
		public string Side { get; init; } = "Allies";
		public string Briefing { get; init; } = "";
		public string LoadScreenImage { get; init; } = "";
		public string LoadScreenPalette { get; init; } = "";
		public string NextMission { get; init; } = "";
		public int OrderIndex { get; init; }
	}

	/// <summary>
	/// In-memory IReadOnlyPackage representing a dynamically converted RA2 / YR / Mental Omega campaign mission.
	/// Enables native Map loading directly from .mix archives or loose .map files without any pre-conversion step,
	/// while leaving existing pre-converted campaign maps and Skirmish completely untouched.
	/// </summary>
	public sealed class RA2InMemoryCampaignPackage : IReadOnlyPackage
	{
		readonly MprMappedMap mappedMap;
		readonly Dictionary<string, byte[]> entries = new(StringComparer.OrdinalIgnoreCase);

		public string Name { get; }
		public IEnumerable<string> Contents => entries.Keys.Append("map.png");

		public RA2InMemoryCampaignPackage(
			string name,
			MprMappedMap mappedMap,
			byte[] mapYamlBytes,
			byte[] campaignIniBytes,
			byte[] campaignRulesYamlBytes)
		{
			Name = name;
			this.mappedMap = mappedMap;
			entries["map.yaml"] = mapYamlBytes;
			entries["map.bin"] = mappedMap.MapBinBytes;
			entries["campaign.ini"] = campaignIniBytes;
			entries["campaign-rules.yaml"] = campaignRulesYamlBytes;
		}

		public Stream GetStream(string filename)
		{
			if (filename.Equals("map.png", StringComparison.OrdinalIgnoreCase))
				return new MemoryStream(mappedMap.GetPreviewPngBytes(), writable: false);

			return entries.TryGetValue(filename, out var bytes)
				? new MemoryStream(bytes, writable: false)
				: null;
		}

		public bool Contains(string filename)
		{
			return filename.Equals("map.png", StringComparison.OrdinalIgnoreCase)
				|| entries.ContainsKey(filename);
		}

		public IReadOnlyPackage OpenPackage(string filename, OpenRA.FileSystem.FileSystem context) => null;

		public void Dispose() { }
	}

	/// <summary>
	/// On-the-Fly In-Memory Campaign Loader for RA2, Yuri's Revenge, and Ares/Phobos/Mental Omega mods.
	/// Discovers campaigns from battle*.ini / mission*.ini and converts raw .map streams into playable
	/// OpenRA Map packages in memory, wiring triggers/tags/events/actions/teams/scripts directly into RA2CampaignEngine.
	/// </summary>
	public static class RA2InMemoryCampaignLoader
	{
		static readonly string[] BattleIniCandidates = { "battlemo.ini", "battlemd.ini", "battle.ini" };
		static readonly string[] MissionIniCandidates = { "missionmo.ini", "missionmd.ini", "mission.ini" };

		static readonly string[] CampaignIniSectionsToCopy =
		{
			"Basic", "General", "Houses", "Countries", "Triggers", "Tags",
			"Events", "Actions", "TeamTypes", "TaskForces", "ScriptTypes",
			"AITriggerTypes", "AITriggerTypesEnable", "Waypoints", "CellTags", "VariableNames",
			"Easy", "Normal", "Difficult", "SpecialFlags", "Lighting"
		};

		/// <summary>
		/// Discovers campaign mission tracks declared in battle*.ini and mission*.ini from the active VFS
		/// (supports mounted .mix archives like maps01.mix / mapsmd03.mix / mapsmo*.mix and loose mod files).
		/// </summary>
		public static IReadOnlyList<RA2CampaignMissionDescriptor> DiscoverMissions(
			IReadOnlyFileSystem fs,
			RA2CsfStringTable strings = null)
		{
			var results = new List<RA2CampaignMissionDescriptor>();
			if (fs == null)
				return results;

			strings ??= RA2ExternalModManager.ActiveStrings;

			MprIniDocument battleDoc = null;
			foreach (var name in BattleIniCandidates)
			{
				if (fs.TryOpen(name, out var s))
				{
					using (s)
						battleDoc = MprIniReader.Parse(s);
					break;
				}
			}

			MprIniDocument missionDoc = null;
			foreach (var name in MissionIniCandidates)
			{
				if (fs.TryOpen(name, out var s))
				{
					using (s)
						missionDoc = MprIniReader.Parse(s);
					break;
				}
			}

			var battleSec = battleDoc?.GetSectionOrNull("Battles");
			if (battleSec != null && battleSec.Entries.Count > 0)
			{
				var order = 0;
				foreach (var entry in battleSec.Entries)
				{
					var battleId = entry.Value?.Trim();
					if (string.IsNullOrWhiteSpace(battleId))
						continue;

					var sec = battleDoc.GetSectionOrNull(battleId);
					if (sec == null)
						continue;

					var scenario = sec.GetValueOrDefault("Scenario")?.Trim();
					if (string.IsNullOrWhiteSpace(scenario))
						continue;

					var rawDesc = sec.GetValueOrDefault("Description") ?? battleId;
					var title = strings != null ? strings.ResolveUiName(rawDesc, rawDesc) : rawDesc;
					var side = RA2SideRegistry.NormalizeSideName(sec.GetValueOrDefault("Side") ?? InferSideFromFilename(scenario));

					var mSec = missionDoc?.GetSectionOrNull(scenario) ?? missionDoc?.GetSectionOrNull(Path.GetFileNameWithoutExtension(scenario));
					var briefKey = mSec?.GetValueOrDefault("Briefing") ?? mSec?.GetValueOrDefault("LS640BriefLoc") ?? "";
					var briefing = !string.IsNullOrWhiteSpace(briefKey) && strings != null ? strings.ResolveUiName(briefKey, briefKey) : briefKey;

					results.Add(new RA2CampaignMissionDescriptor
					{
						Id = battleId,
						ScenarioFile = scenario,
						Title = title,
						Side = side,
						Briefing = briefing,
						LoadScreenImage = mSec?.GetValueOrDefault("LS800BkgdName") ?? "",
						LoadScreenPalette = mSec?.GetValueOrDefault("LS800BkgdPal") ?? "",
						NextMission = sec.GetValueOrDefault("NextScenario") ?? "",
						OrderIndex = order++
					});
				}
			}
			else if (missionDoc != null)
			{
				var order = 0;
				foreach (var sec in missionDoc.Sections)
				{
					if (!sec.Name.EndsWith(".map", StringComparison.OrdinalIgnoreCase))
						continue;

					var rawTitle = sec.GetValueOrDefault("UIName") ?? sec.GetValueOrDefault("Name") ?? Path.GetFileNameWithoutExtension(sec.Name);
					var title = strings != null ? strings.ResolveUiName(rawTitle, rawTitle) : rawTitle;
					var rawBrief = sec.GetValueOrDefault("Briefing") ?? "";
					var briefing = !string.IsNullOrWhiteSpace(rawBrief) && strings != null ? strings.ResolveUiName(rawBrief, rawBrief) : rawBrief;

					results.Add(new RA2CampaignMissionDescriptor
					{
						Id = Path.GetFileNameWithoutExtension(sec.Name),
						ScenarioFile = sec.Name,
						Title = title,
						Side = InferSideFromFilename(sec.Name),
						Briefing = briefing,
						LoadScreenImage = sec.GetValueOrDefault("LS800BkgdName") ?? "",
						LoadScreenPalette = sec.GetValueOrDefault("LS800BkgdPal") ?? "",
						OrderIndex = order++
					});
				}
			}

			return results;
		}

		/// <summary>
		/// Loads a raw RA2/YR/MO .map stream directly into an in-memory OpenRA Map package wired to RA2CampaignEngine.
		/// </summary>
		public static bool TryBuildInMemoryCampaignPackage(
			ModData modData,
			Stream mapStream,
			string sourceName,
			out RA2InMemoryCampaignPackage package,
			out RA2CampaignData parsedCampaignData,
			RA2CampaignMissionDescriptor descriptor = null,
			RA2CsfStringTable strings = null,
			Action<string> logWarning = null)
		{
			package = null;
			parsedCampaignData = null;

			if (modData == null || mapStream == null)
				return false;

			var doc = MprIniReader.Parse(mapStream);
			if (doc == null || doc.Sections.Count == 0)
				return false;

			var catalog = MprRulesCatalog.ForFileSystem(modData.DefaultFileSystem);
			if (!MprMapMapper.TryMap(doc, sourceName, catalog, out var mapped, logWarning))
				return false;

			strings ??= RA2ExternalModManager.ActiveStrings;

			var isYrOrMod = modData.Manifest.Id.Equals("yr", StringComparison.OrdinalIgnoreCase)
				|| RA2SideRegistry.HasDynamicSides;
			var campaignIniBytes = BuildCampaignIniBytes(doc, mapped, descriptor, isYrOrMod, strings);

			// Parse immediately to verify campaign scripting integrity
			using (var verifyMs = new MemoryStream(campaignIniBytes, writable: false))
				parsedCampaignData = RA2CampaignData.Load(verifyMs, mapped.MapSize.Width, mapped.MapSize.Height);

			var side = descriptor?.Side ?? InferSideFromFilename(sourceName);
			var campaignRulesBytes = BuildCampaignRulesYamlBytes(doc, descriptor, side, strings);

			// Patch in-memory map.yaml so it references campaign-rules.yaml (preserving any map rules overrides from MprMapMapper!)
			var patchedMapYamlBytes = AttachCampaignRulesToMapYaml(mapped.MapYamlBytes);

			package = new RA2InMemoryCampaignPackage(
				$"inmem-campaign:{Path.GetFileName(sourceName ?? "mission.map")}",
				mapped,
				patchedMapYamlBytes,
				campaignIniBytes,
				campaignRulesBytes);

			return true;
		}

		/// <summary>
		/// Convenience helper: builds an in-memory campaign package from VFS filename and opens it as a live OpenRA Map.
		/// </summary>
		public static bool TryLoadInMemoryCampaignMap(
			ModData modData,
			string scenarioFilename,
			out Map map,
			out RA2CampaignData parsedData,
			RA2CampaignMissionDescriptor descriptor = null,
			Action<string> logWarning = null)
		{
			map = null;
			parsedData = null;

			if (modData == null || string.IsNullOrWhiteSpace(scenarioFilename))
				return false;

			if (!modData.DefaultFileSystem.TryOpen(scenarioFilename, out var stream))
				return false;

			using (stream)
			{
				if (!TryBuildInMemoryCampaignPackage(modData, stream, scenarioFilename, out var pkg, out parsedData, descriptor, RA2ExternalModManager.ActiveStrings, logWarning))
					return false;

				map = new Map(modData, pkg);
				return true;
			}
		}

		static byte[] BuildCampaignIniBytes(
			MprIniDocument doc,
			MprMappedMap mapped,
			RA2CampaignMissionDescriptor descriptor,
			bool isYrOrMod,
			RA2CsfStringTable strings)
		{
			var sb = new StringBuilder();
			var basic = doc.GetSectionOrNull("Basic");
			var mapSec = doc.GetSectionOrNull("Map");

			var ra2W = mapped.MapSize.Width;
			var ra2H = Math.Max(1, mapped.MapSize.Height / 2);
			var sizeRaw = mapSec?.GetValueOrDefault("Size")?.Split(',');
			if (sizeRaw is { Length: >= 4 }
				&& int.TryParse(sizeRaw[2].Trim(), out var sw)
				&& int.TryParse(sizeRaw[3].Trim(), out var sh))
			{
				ra2W = sw;
				ra2H = sh;
			}

			var playerHouse = basic?.GetValueOrDefault("Player")?.Trim();
			if (string.IsNullOrWhiteSpace(playerHouse))
				playerHouse = "Player House";

			sb.AppendLine("[CampaignMeta]");
			sb.AppendLine($"Ra2Width={ra2W.ToString(CultureInfo.InvariantCulture)}");
			sb.AppendLine($"Ra2Height={ra2H.ToString(CultureInfo.InvariantCulture)}");
			var localSizeRaw = mapSec?.GetValueOrDefault("LocalSize")?.Trim();
			if (!string.IsNullOrEmpty(localSizeRaw))
				sb.AppendLine($"LocalSize={localSizeRaw}");
			sb.AppendLine($"PlayerHouse={playerHouse}");
			sb.AppendLine($"HouseBaseIndex={(isYrOrMod ? 14 : 13)}");
			if (!string.IsNullOrWhiteSpace(descriptor?.NextMission))
				sb.AppendLine($"NextMission={descriptor.NextMission}");
			sb.AppendLine();

			// Copy core scripting sections verbatim
			foreach (var secName in CampaignIniSectionsToCopy)
			{
				var sec = doc.GetSectionOrNull(secName);
				if (sec == null || sec.Entries.Count == 0)
					continue;

				sb.AppendLine($"[{secName}]");
				foreach (var entry in sec.Entries)
					sb.AppendLine($"{entry.Key}={entry.Value}");
				sb.AppendLine();
			}

			// Copy individual House, TaskForce, ScriptType, and TeamType detail sections
			var referencedSections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var listSecName in new[] { "Houses", "TaskForces", "ScriptTypes", "TeamTypes" })
			{
				var listSec = doc.GetSectionOrNull(listSecName);
				if (listSec == null)
					continue;

				foreach (var entry in listSec.Entries)
				{
					var val = entry.Value?.Trim();
					if (!string.IsNullOrWhiteSpace(val))
						referencedSections.Add(val);
				}
			}

			foreach (var refName in referencedSections)
			{
				var sec = doc.GetSectionOrNull(refName);
				if (sec == null || sec.Entries.Count == 0)
					continue;

				sb.AppendLine($"[{refName}]");
				foreach (var entry in sec.Entries)
					sb.AppendLine($"{entry.Key}={entry.Value}");
				sb.AppendLine();
			}

			// Copy map-local type tables and object tech levels so index-based triggers & TechLevel enforcement work in-memory
			foreach (var (srcSec, dstSec) in new[]
			{
				("BuildingTypes", "BuildingTypesTable"),
				("VehicleTypes", "VehicleTypesTable"),
				("InfantryTypes", "InfantryTypesTable"),
				("AircraftTypes", "AircraftTypesTable"),
				("Animations", "AnimationsTable")
			})
			{
				var sec = doc.GetSectionOrNull(srcSec);
				if (sec == null || sec.Entries.Count == 0)
					continue;

				sb.AppendLine($"[{dstSec}]");
				var idx = 0;
				foreach (var entry in sec.Entries)
				{
					var v = entry.Value?.Trim();
					if (!string.IsNullOrWhiteSpace(v))
						sb.AppendLine($"{idx++}={v}");
				}

				sb.AppendLine();
			}

			var techLevels = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
			foreach (var sec in doc.Sections)
			{
				var rawTl = sec.GetValueOrDefault("TechLevel")?.Trim();
				if (!string.IsNullOrWhiteSpace(rawTl) && int.TryParse(rawTl, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tl))
				{
					var norm = RA2CampaignData.NormalizeActorType(sec.Name);
					if (!string.IsNullOrEmpty(norm))
						techLevels[norm] = tl;
				}
			}

			if (techLevels.Count > 0)
			{
				sb.AppendLine("[ObjectTechLevels]");
				foreach (var kv in techLevels)
					sb.AppendLine($"{kv.Key}={kv.Value.ToString(CultureInfo.InvariantCulture)}");
				sb.AppendLine();
			}

			// Embed any CSF strings referenced by Actions (TextTrigger/Message) or Briefing
			if (strings != null && strings.Count > 0)
			{
				var neededKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				var actionsSec = doc.GetSectionOrNull("Actions");
				if (actionsSec != null)
				{
					foreach (var entry in actionsSec.Entries)
					{
						foreach (var tok in (entry.Value ?? "").Split(','))
						{
							var trimmed = tok.Trim();
							if (trimmed.Contains(':') && strings.TryGetValue(trimmed, out _))
								neededKeys.Add(trimmed);
						}
					}
				}

				if (neededKeys.Count > 0)
				{
					sb.AppendLine("[CsfStrings]");
					foreach (var k in neededKeys.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
					{
						if (strings.TryGetValue(k, out var val))
							sb.AppendLine($"{k}={val.Replace("\r", " ").Replace("\n", "\\n")}");
					}
					sb.AppendLine();
				}
			}

			return new UTF8Encoding(false).GetBytes(sb.ToString());
		}

		static byte[] BuildCampaignRulesYamlBytes(
			MprIniDocument doc,
			RA2CampaignMissionDescriptor descriptor,
			string side,
			RA2CsfStringTable strings)
		{
			var basic = doc.GetSectionOrNull("Basic");
			var rawTitle = descriptor?.Title ?? basic?.GetValueOrDefault("Name") ?? "Mod Campaign Mission";
			var title = strings != null ? strings.ResolveUiName(rawTitle, rawTitle) : rawTitle;
			var brief = (descriptor?.Briefing ?? "").Replace("\r", " ").Replace("\n", "\\n");

			var engineFields = new List<MiniYamlNode>
			{
				new("CampaignFile", "campaign.ini"),
				new("CampaignSide", SanitizeYaml(side)),
				new("LoadMessage", SanitizeYaml(title))
			};

			if (!string.IsNullOrWhiteSpace(descriptor?.LoadScreenImage))
				engineFields.Add(new MiniYamlNode("LoadScreenImage", SanitizeYaml(descriptor.LoadScreenImage)));
			if (!string.IsNullOrWhiteSpace(descriptor?.LoadScreenPalette))
				engineFields.Add(new MiniYamlNode("LoadScreenPalette", SanitizeYaml(descriptor.LoadScreenPalette)));
			if (!string.IsNullOrWhiteSpace(brief))
				engineFields.Add(new MiniYamlNode("LoadBriefing", SanitizeYaml(brief)));

			var root = new List<MiniYamlNode>
			{
				new("World", new MiniYaml("", new List<MiniYamlNode>
				{
					new("RA2CampaignEngine", new MiniYaml("", engineFields))
				}))
			};

			return new UTF8Encoding(false).GetBytes(root.WriteToString());
		}

		static byte[] AttachCampaignRulesToMapYaml(byte[] mapYamlBytes)
		{
			var text = Encoding.UTF8.GetString(mapYamlBytes);
			var nodes = MiniYaml.FromString(text, "map.yaml");

			var required = new[] { "ra2|rules/campaign-rules.yaml", "campaign-rules.yaml" };
			var rulesNode = nodes.FirstOrDefault(n => n.Key == "Rules");
			if (rulesNode == null)
			{
				nodes.Add(new MiniYamlNode("Rules", string.Join(", ", required)));
			}
			else if (string.IsNullOrWhiteSpace(rulesNode.Value.Value))
			{
				// Inline Rules: block exists -> attach campaign rules files alongside inline overrides
				rulesNode.Value.Value = string.Join(", ", required);
			}
			else
			{
				var existing = rulesNode.Value.Value
					.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
					.ToList();
				foreach (var req in required)
				{
					if (!existing.Contains(req, StringComparer.OrdinalIgnoreCase))
						existing.Add(req);
				}

				rulesNode.Value.Value = string.Join(", ", existing);
			}

			return new UTF8Encoding(false).GetBytes(nodes.WriteToString());
		}

		static string InferSideFromFilename(string filename)
		{
			var f = (Path.GetFileName(filename) ?? "").ToLowerInvariant();
			if (f.StartsWith("sov") || f.Contains("soviet"))
				return "Soviets";
			if (f.StartsWith("yur") || f.StartsWith("eps") || f.Contains("yuri") || f.Contains("epsilon"))
				return "Yuri";
			if (f.StartsWith("foe") || f.Contains("foehn"))
				return "Foehn";
			return "Allies";
		}

		static string SanitizeYaml(string s) => (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
	}
}
