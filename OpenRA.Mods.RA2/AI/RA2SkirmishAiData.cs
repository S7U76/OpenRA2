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
using System.Linq;
using OpenRA.FileSystem;
using OpenRA.Mods.RA2.FileFormats.Mpr;
using OpenRA.Mods.RA2.Mods;

namespace OpenRA.Mods.RA2.AI
{
	/// <summary>
	/// Parsed [AI], [General] (AI keys), and [IQ] configuration from original rules.ini / rulesmd.ini.
	/// All 3-element difficulty arrays follow RA2/YR order: [0] = Brutal, [1] = Medium, [2] = Easy.
	/// </summary>
	public sealed class RA2AiRulesConfig
	{
		// [AI] build lists (normalized lowercase actor ids)
		public string[] BuildConst { get; init; } = { "gacnst", "nacnst" };
		public string[] BuildPower { get; init; } = { "napowr", "gapowr" };
		public string[] BuildRefinery { get; init; } = { "narefn", "garefn" };
		public string[] BuildBarracks { get; init; } = { "nahand", "gapile" };
		public string[] BuildTech { get; init; } = { "natech", "gatech" };
		public string[] BuildWeapons { get; init; } = { "gaweap", "naweap" };
		public string[] BuildDefense { get; init; } = { "tesla", "atesla" };
		public string[] BuildPDefense { get; init; } = { "tesla", "atesla" };
		public string[] BuildAA { get; init; } = { "nasam", "naflak" };
		public string[] BuildHelipad { get; init; } = { "gaairc", "amradr" };
		public string[] BuildRadar { get; init; } = { "gaairc", "naradr", "amradr" };
		public string[] BuildNavalYard { get; init; } = { "nayard", "gayard" };
		public string[] BuildDummy { get; init; } = { "gapill", "nalasr" };
		public string[] NeutralTechBuildings { get; init; } = { "caairp", "cathosp", "caoild", "caoutp" };
		public string[] AlliedBaseDefenses { get; init; } = { "gapill", "atesla", "nasam" };
		public string[] SovietBaseDefenses { get; init; } = { "nalasr", "tesla", "naflak" };
		public string[] ThirdBaseDefenses { get; init; } = { "yaggat", "yapsyt" };
		public string[] RepairBay { get; init; } = { "gadept", "nadept" };
		public string[] HarvesterUnit { get; init; } = { "harv", "cmin" };
		public string[] PadAircraft { get; init; } = { "orca", "beag" };
		public string[] BuildingTypesByIndex { get; init; } = Array.Empty<string>();

		public string ResolveBuildingTypeIndex(int rawArg)
		{
			var idx = rawArg & 0xFFFF;
			if (idx < 0 || idx >= BuildingTypesByIndex.Length)
				return "";

			return BuildingTypesByIndex[idx];
		}

		// [AI] ratios, limits, spacing
		public int PowerSurplus { get; init; } = 50;
		public double PowerEmergency { get; init; } = 0.75;
		public int CreditReserve { get; init; } = 100;
		public int BaseSizeAdd { get; init; } = 3;
		public int AIBaseSpacing { get; init; } = 1;
		public int ComputerBaseDefenseResponse { get; init; } = 3;
		public int MaximumBaseDefenseValue { get; init; } = 60;
		public double RefineryRatio { get; init; } = 0.16;
		public int RefineryLimit { get; init; } = 4;
		public double BarracksRatio { get; init; } = 0.16;
		public int BarracksLimit { get; init; } = 2;
		public double WarRatio { get; init; } = 0.10;
		public int WarLimit { get; init; } = 2;
		public double DefenseRatio { get; init; } = 0.40;
		public int DefenseLimit { get; init; } = 40;
		public double AARatio { get; init; } = 0.14;
		public int AALimit { get; init; } = 10;
		public double TeslaRatio { get; init; } = 0.16;
		public int TeslaLimit { get; init; } = 10;
		public double HelipadRatio { get; init; } = 0.10;
		public int HelipadLimit { get; init; } = 2;
		public bool Paranoid { get; init; } = true;

		// [General] 3-difficulty arrays: [0] = Brutal, [1] = Medium, [2] = Easy
		public int[] TeamDelays { get; init; } = { 2000, 2500, 3500 };
		public int[] AIHateDelays { get; init; } = { 30, 50, 70 };
		public int[] MultiplayerAICM { get; init; } = { 400, 0, 0 };
		public int[] AIVirtualPurifiers { get; init; } = { 4, 2, 0 };
		public double PurifierBonus { get; init; } = 0.25;
		public int[] AISlaveMinerNumber { get; init; } = { 4, 3, 2 };
		public int[] HarvestersPerRefinery { get; init; } = { 2, 2, 1 };
		public int[] AIExtraRefineries { get; init; } = { 2, 1, 0 };
		public int[] FillEarliestTeamProbability { get; init; } = { 100, 100, 100 };
		public int[] MinimumAIDefensiveTeams { get; init; } = { 1, 1, 1 };
		public int[] MaximumAIDefensiveTeams { get; init; } = { 2, 2, 2 };
		public int[] TotalAITeamCap { get; init; } = { 30, 30, 30 };
		public int[] AlliedBaseDefenseCounts { get; init; } = { 25, 20, 6 };
		public int[] SovietBaseDefenseCounts { get; init; } = { 25, 22, 6 };
		public int[] ThirdBaseDefenseCounts { get; init; } = { 25, 22, 6 };
		public int[] AIPickWallDefensePercent { get; init; } = { 50, 25, 10 };
		public int[] AIAutoDeployFrameDelay { get; init; } = { 15, 25, 100 };
		public int[] AIForcePredictionFudge { get; init; } = { 5, 25, 80 };
		public int[] AISuperDefenseProbability { get; init; } = { 90, 50, 10 };

		// [General] scalar AI parameters
		public int DissolveUnfilledTeamDelay { get; init; } = 5000;
		public int AIAlternateProductionCreditCutoff { get; init; } = 1000;
		public int AISafeDistance { get; init; } = 20;
		public double AIMinorSuperReadyPercent { get; init; } = 0.7;
		public int AIRestrictReplaceTime { get; init; } = 400;
		public int AINavalYardAdjacency { get; init; } = 20;
		public int MaximumBuildingPlacementFailures { get; init; } = 3;
		public int AISuperDefenseFrames { get; init; } = 50;
		public int AISuperDefenseDistance { get; init; } = 12;
		public double AITriggerSuccessWeightDelta { get; init; } = 20.0;
		public double AITriggerFailureWeightDelta { get; init; } = -50.0;
		public bool UseMinDefenseRule { get; init; } = true;

		// [General] Superweapon targeting weights
		public int[] AIIonCannonConYardValue { get; init; } = { 10, 10, 10 };
		public int[] AIIonCannonWarFactoryValue { get; init; } = { 100, 100, 100 };
		public int[] AIIonCannonPowerValue { get; init; } = { 60, 60, 60 };
		public int[] AIIonCannonTechCenterValue { get; init; } = { 100, 100, 100 };
		public int[] AIIonCannonBaseDefenseValue { get; init; } = { 35, 35, 35 };
		public int[] AIIonCannonHarvesterValue { get; init; } = { 1, 1, 1 };
		public int[] AIIonCannonHelipadValue { get; init; } = { 20, 20, 20 };

		// [IQ] thresholds
		public int MaxIQLevels { get; init; } = 5;
		public int IQSuperWeapons { get; init; } = 4;
		public int IQProduction { get; init; } = 5;
		public int IQGuardArea { get; init; } = 2;
		public int IQRepairSell { get; init; } = 1;
		public int IQAutoCrush { get; init; } = 2;
		public int IQScatter { get; init; } = 2;
		public int IQContentScan { get; init; } = 3;
		public int IQAircraft { get; init; } = 3;
		public int IQHarvester { get; init; } = 2;
		public int IQSellBack { get; init; } = 2;

		public int GetBaseDefenseCount(int sideIndex, RA2AiDifficulty difficulty) => sideIndex switch
		{
			1 => difficulty.Select(AlliedBaseDefenseCounts, 20),
			2 => difficulty.Select(SovietBaseDefenseCounts, 20),
			3 => difficulty.Select(ThirdBaseDefenseCounts, 20),
			_ => difficulty.Select(AlliedBaseDefenseCounts, 20)
		};

		public int GetVirtualPurifierBonusPercent(RA2AiDifficulty difficulty) =>
			(int)Math.Round(difficulty.Select(AIVirtualPurifiers, 0) * PurifierBonus * 100.0);

		public static RA2AiRulesConfig Parse(MprIniDocument doc)
		{
			if (doc == null)
				return new RA2AiRulesConfig();

			var ai = doc.GetSectionOrNull("AI");
			var gen = doc.GetSectionOrNull("General");
			var iq = doc.GetSectionOrNull("IQ");
			var buildingTypesSec = doc.GetSectionOrNull("BuildingTypes");
			var buildingTypesList = buildingTypesSec != null
				? buildingTypesSec.Entries
					.Select(e => MprMapMapper.NormalizeActorAlias(e.Value ?? "").ToLowerInvariant())
					.Where(v => !string.IsNullOrEmpty(v))
					.ToArray()
				: Array.Empty<string>();

			static string[] List(MprIniSection sec, string key, string[] fallback)
			{
				var raw = sec?.GetValueOrDefault(key);
				if (string.IsNullOrWhiteSpace(raw))
					return fallback;

				var items = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
					.Select(v => MprMapMapper.NormalizeActorAlias(v).ToLowerInvariant())
					.Where(v => !string.IsNullOrEmpty(v))
					.ToArray();
				return items.Length > 0 ? items : fallback;
			}

			static int Int(MprIniSection sec, string key, int fallback) =>
				int.TryParse(sec?.GetValueOrDefault(key)?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;

			static double Double(MprIniSection sec, string key, double fallback)
			{
				var raw = sec?.GetValueOrDefault(key)?.Trim();
				if (string.IsNullOrWhiteSpace(raw))
					return fallback;

				if (raw.EndsWith('%'))
					return double.TryParse(raw[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var pct) ? pct / 100.0 : fallback;

				return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;
			}

			static bool Bool(MprIniSection sec, string key, bool fallback)
			{
				var raw = sec?.GetValueOrDefault(key)?.Trim();
				if (string.IsNullOrWhiteSpace(raw))
					return fallback;

				return raw.Equals("yes", StringComparison.OrdinalIgnoreCase)
					|| raw.Equals("true", StringComparison.OrdinalIgnoreCase)
					|| raw == "1";
			}

			static int[] IntTriple(MprIniSection sec, string key, int[] fallback)
			{
				var raw = sec?.GetValueOrDefault(key);
				if (string.IsNullOrWhiteSpace(raw))
					return fallback;

				var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
				if (parts.Length == 0)
					return fallback;

				var parsed = new List<int>(3);
				foreach (var p in parts)
					if (int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
						parsed.Add(v);

				if (parsed.Count == 0)
					return fallback;

				// Some RA2 keys (e.g. HarvestersPerRefinery=2) are scalar in RA2 and 3-element in YR.
				while (parsed.Count < 3)
					parsed.Add(parsed[^1]);

				return parsed.Take(3).ToArray();
			}

			return new RA2AiRulesConfig
			{
				BuildConst = List(ai, "BuildConst", new[] { "gacnst", "nacnst" }),
				BuildPower = List(ai, "BuildPower", new[] { "napowr", "gapowr" }),
				BuildRefinery = List(ai, "BuildRefinery", new[] { "narefn", "garefn" }),
				BuildBarracks = List(ai, "BuildBarracks", new[] { "nahand", "gapile" }),
				BuildTech = List(ai, "BuildTech", new[] { "natech", "gatech" }),
				BuildWeapons = List(ai, "BuildWeapons", new[] { "gaweap", "naweap" }),
				BuildDefense = List(ai, "BuildDefense", new[] { "tesla", "atesla" }),
				BuildPDefense = List(ai, "BuildPDefense", new[] { "tesla", "atesla" }),
				BuildAA = List(ai, "BuildAA", new[] { "nasam", "naflak" }),
				BuildHelipad = List(ai, "BuildHelipad", new[] { "gaairc", "amradr" }),
				BuildRadar = List(ai, "BuildRadar", new[] { "gaairc", "naradr", "amradr" }),
				BuildNavalYard = List(ai, "BuildNavalYard", new[] { "nayard", "gayard" }),
				BuildDummy = List(ai, "BuildDummy", new[] { "gapill", "nalasr" }),
				NeutralTechBuildings = List(ai, "NeutralTechBuildings", new[] { "caairp", "cathosp", "caoild", "caoutp" }),
				AlliedBaseDefenses = List(ai, "AlliedBaseDefenses", new[] { "gapill", "atesla", "nasam" }),
				SovietBaseDefenses = List(ai, "SovietBaseDefenses", new[] { "nalasr", "tesla", "naflak" }),
				ThirdBaseDefenses = List(ai, "ThirdBaseDefenses", new[] { "yaggat", "yapsyt" }),
				RepairBay = List(gen, "RepairBay", new[] { "gadept", "nadept" }),
				HarvesterUnit = List(gen, "HarvesterUnit", new[] { "harv", "cmin" }),
				PadAircraft = List(gen, "PadAircraft", new[] { "orca", "beag" }),
				BuildingTypesByIndex = buildingTypesList,

				PowerSurplus = Int(ai, "PowerSurplus", 50),
				PowerEmergency = Double(ai, "PowerEmergency", 0.75),
				CreditReserve = Int(ai, "CreditReserve", 100),
				BaseSizeAdd = Int(ai, "BaseSizeAdd", 3),
				AIBaseSpacing = Int(ai, "AIBaseSpacing", 1),
				ComputerBaseDefenseResponse = Int(ai, "ComputerBaseDefenseResponse", 3),
				MaximumBaseDefenseValue = Int(ai, "MaximumBaseDefenseValue", 60),
				RefineryRatio = Double(ai, "RefineryRatio", 0.16),
				RefineryLimit = Int(ai, "RefineryLimit", 4),
				BarracksRatio = Double(ai, "BarracksRatio", 0.16),
				BarracksLimit = Int(ai, "BarracksLimit", 2),
				WarRatio = Double(ai, "WarRatio", 0.10),
				WarLimit = Int(ai, "WarLimit", 2),
				DefenseRatio = Double(ai, "DefenseRatio", 0.40),
				DefenseLimit = Int(ai, "DefenseLimit", 40),
				AARatio = Double(ai, "AARatio", 0.14),
				AALimit = Int(ai, "AALimit", 10),
				TeslaRatio = Double(ai, "TeslaRatio", 0.16),
				TeslaLimit = Int(ai, "TeslaLimit", 10),
				HelipadRatio = Double(ai, "HelipadRatio", 0.10),
				HelipadLimit = Int(ai, "HelipadLimit", 2),
				Paranoid = Bool(ai, "Paranoid", true),

				TeamDelays = IntTriple(gen, "TeamDelays", new[] { 2000, 2500, 3500 }),
				AIHateDelays = IntTriple(gen, "AIHateDelays", new[] { 30, 50, 70 }),
				MultiplayerAICM = IntTriple(gen, "MultiplayerAICM", new[] { 400, 0, 0 }),
				AIVirtualPurifiers = IntTriple(gen, "AIVirtualPurifiers", new[] { 4, 2, 0 }),
				PurifierBonus = Double(gen, "PurifierBonus", 0.25),
				AISlaveMinerNumber = IntTriple(gen, "AISlaveMinerNumber", new[] { 4, 3, 2 }),
				HarvestersPerRefinery = IntTriple(gen, "HarvestersPerRefinery", new[] { 2, 2, 1 }),
				AIExtraRefineries = IntTriple(gen, "AIExtraRefineries", new[] { 2, 1, 0 }),
				FillEarliestTeamProbability = IntTriple(gen, "FillEarliestTeamProbability", new[] { 100, 100, 100 }),
				MinimumAIDefensiveTeams = IntTriple(gen, "MinimumAIDefensiveTeams", new[] { 1, 1, 1 }),
				MaximumAIDefensiveTeams = IntTriple(gen, "MaximumAIDefensiveTeams", new[] { 2, 2, 2 }),
				TotalAITeamCap = IntTriple(gen, "TotalAITeamCap", new[] { 30, 30, 30 }),
				AlliedBaseDefenseCounts = IntTriple(gen, "AlliedBaseDefenseCounts", new[] { 25, 20, 6 }),
				SovietBaseDefenseCounts = IntTriple(gen, "SovietBaseDefenseCounts", new[] { 25, 22, 6 }),
				ThirdBaseDefenseCounts = IntTriple(gen, "ThirdBaseDefenseCounts", new[] { 25, 22, 6 }),
				AIPickWallDefensePercent = IntTriple(gen, "AIPickWallDefensePercent", new[] { 50, 25, 10 }),
				AIAutoDeployFrameDelay = IntTriple(gen, "AIAutoDeployFrameDelay", new[] { 15, 25, 100 }),
				AIForcePredictionFudge = IntTriple(ai, "AIForcePredictionFudge", new[] { 5, 25, 80 }),
				AISuperDefenseProbability = IntTriple(gen, "AISuperDefenseProbability", new[] { 90, 50, 10 }),

				DissolveUnfilledTeamDelay = Int(gen, "DissolveUnfilledTeamDelay", 5000),
				AIAlternateProductionCreditCutoff = Int(gen, "AIAlternateProductionCreditCutoff", 1000),
				AISafeDistance = Int(gen, "AISafeDistance", 20),
				AIMinorSuperReadyPercent = Double(gen, "AIMinorSuperReadyPercent", 0.7),
				AIRestrictReplaceTime = Int(gen, "AIRestrictReplaceTime", 400),
				AINavalYardAdjacency = Int(gen, "AINavalYardAdjacency", 20),
				MaximumBuildingPlacementFailures = Int(gen, "MaximumBuildingPlacementFailures", 3),
				AISuperDefenseFrames = Int(gen, "AISuperDefenseFrames", 50),
				AISuperDefenseDistance = Int(gen, "AISuperDefenseDistance", 12),
				AITriggerSuccessWeightDelta = Double(gen, "AITriggerSuccessWeightDelta", 20.0),
				AITriggerFailureWeightDelta = Double(gen, "AITriggerFailureWeightDelta", -50.0),
				UseMinDefenseRule = Bool(gen, "UseMinDefenseRule", true),

				AIIonCannonConYardValue = IntTriple(gen, "AIIonCannonConYardValue", new[] { 10, 10, 10 }),
				AIIonCannonWarFactoryValue = IntTriple(gen, "AIIonCannonWarFactoryValue", new[] { 100, 100, 100 }),
				AIIonCannonPowerValue = IntTriple(gen, "AIIonCannonPowerValue", new[] { 60, 60, 60 }),
				AIIonCannonTechCenterValue = IntTriple(gen, "AIIonCannonTechCenterValue", new[] { 100, 100, 100 }),
				AIIonCannonBaseDefenseValue = IntTriple(gen, "AIIonCannonBaseDefenseValue", new[] { 35, 35, 35 }),
				AIIonCannonHarvesterValue = IntTriple(gen, "AIIonCannonHarvesterValue", new[] { 1, 1, 1 }),
				AIIonCannonHelipadValue = IntTriple(gen, "AIIonCannonHelipadValue", new[] { 20, 20, 20 }),

				MaxIQLevels = Int(iq, "MaxIQLevels", 5),
				IQSuperWeapons = Int(iq, "SuperWeapons", 4),
				IQProduction = Int(iq, "Production", 5),
				IQGuardArea = Int(iq, "GuardArea", 2),
				IQRepairSell = Int(iq, "RepairSell", 1),
				IQAutoCrush = Int(iq, "AutoCrush", 2),
				IQScatter = Int(iq, "Scatter", 2),
				IQContentScan = Int(iq, "ContentScan", 3),
				IQAircraft = Int(iq, "Aircraft", 3),
				IQHarvester = Int(iq, "Harvester", 2),
				IQSellBack = Int(iq, "SellBack", 2)
			};
		}
	}

	public sealed class RA2SkirmishAiDataset
	{
		public string ModId { get; }
		public RA2AiRulesConfig Rules { get; }
		public RA2ModAiDocument Ai { get; }

		public RA2SkirmishAiDataset(string modId, RA2AiRulesConfig rules, RA2ModAiDocument ai)
		{
			ModId = modId ?? "ra2";
			Rules = rules ?? new RA2AiRulesConfig();
			Ai = ai ?? new RA2ModAiDocument();
		}

		public IEnumerable<RA2AiTrigger> GetEligibleTriggers(int sideIndex, RA2AiDifficulty difficulty, string countryIniName = null)
		{
			var diffIdx = difficulty.ToRulesIndex();
			foreach (var trigger in Ai.AITriggers)
			{
				if (!trigger.EnabledInSkirmish)
					continue;
				if (!trigger.IsEnabledFor(diffIdx))
					continue;
				if (trigger.Side != 0 && trigger.Side != sideIndex)
					continue;
				if (!string.IsNullOrEmpty(countryIniName)
					&& !string.IsNullOrEmpty(trigger.OwnerHouse)
					&& !trigger.OwnerHouse.Equals("<all>", StringComparison.OrdinalIgnoreCase)
					&& !trigger.OwnerHouse.Equals(countryIniName, StringComparison.OrdinalIgnoreCase))
					continue;

				yield return trigger;
			}
		}
	}

	/// <summary>
	/// Loads and caches native RA2 (rules.ini + ai.ini) and YR (rulesmd.ini + aimd.ini) AI datasets once per mod.
	/// When an external mod (e.g. Mental Omega) is active, reuses its parsed ai*.ini automatically.
	/// </summary>
	public static class RA2SkirmishAiDataLoader
	{
		static readonly object CacheLock = new();
		static string cachedKey;
		static RA2SkirmishAiDataset cachedDataset;

		public static void ClearCache()
		{
			lock (CacheLock)
			{
				cachedKey = null;
				cachedDataset = null;
			}
		}

		public static RA2SkirmishAiDataset Load(ModData modData)
		{
			if (modData == null)
				return new RA2SkirmishAiDataset("ra2", new RA2AiRulesConfig(), new RA2ModAiDocument());

			var modId = modData.Manifest?.Id ?? "ra2";
			var externalAi = RA2ModAiCompiler.LastParsedAiDocument;
			var extFp = RA2ExternalModManager.ActiveModFingerprint ?? "";
			var key = $"{modId}|{extFp}|{(externalAi != null ? externalAi.AITriggers.Count : -1)}";

			lock (CacheLock)
			{
				if (cachedDataset != null && cachedKey == key)
					return cachedDataset;
			}

			var dataset = LoadFromFileSystem(modData.DefaultFileSystem, modId, externalAi);
			lock (CacheLock)
			{
				cachedKey = key;
				cachedDataset = dataset;
			}

			return dataset;
		}

		public static RA2SkirmishAiDataset LoadFromFileSystem(IReadOnlyFileSystem fs, string modId, RA2ModAiDocument externalAiOverride = null)
		{
			var isYr = string.Equals(modId, "yr", StringComparison.OrdinalIgnoreCase);
			var rulesFile = fs != null && fs.Exists("rulesmo.ini")
				? "rulesmo.ini"
				: (isYr && fs != null && fs.Exists("rulesmd.ini") ? "rulesmd.ini" : "rules.ini");
			var aiFile = fs != null && fs.Exists("aimo.ini")
				? "aimo.ini"
				: (isYr && fs != null && fs.Exists("aimd.ini") ? "aimd.ini" : "ai.ini");

			var rulesDoc = TryParseIni(fs, rulesFile);
			var rulesConfig = RA2AiRulesConfig.Parse(rulesDoc);

			RA2ModAiDocument aiDoc;
			if (externalAiOverride != null && externalAiOverride.AITriggers.Count > 0)
			{
				aiDoc = externalAiOverride;
			}
			else
			{
				var rawAiDoc = TryParseIni(fs, aiFile);
				aiDoc = rawAiDoc != null
					? RA2ModAiCompiler.ParseAiIni(new[] { rawAiDoc })
					: new RA2ModAiDocument();
			}

			return new RA2SkirmishAiDataset(modId, rulesConfig, aiDoc);
		}

		static MprIniDocument TryParseIni(IReadOnlyFileSystem fs, string filename)
		{
			if (fs == null || string.IsNullOrEmpty(filename) || !fs.TryOpen(filename, out var stream))
				return null;

			using (stream)
				return MprIniReader.Parse(stream, filename);
		}
	}
}
