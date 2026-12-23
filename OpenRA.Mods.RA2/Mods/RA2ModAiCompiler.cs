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
using OpenRA.Mods.RA2.FileFormats.Mpr;

namespace OpenRA.Mods.RA2.Mods
{
	public sealed class RA2AiTaskForce
	{
		public string Id { get; init; } = "";
		public string Name { get; init; } = "";
		public int Group { get; init; } = -1;
		public List<(int Count, string ActorId)> Units { get; } = new();
	}

	public sealed class RA2AiScriptType
	{
		public string Id { get; init; } = "";
		public string Name { get; init; } = "";
		public List<(int Action, int Arg)> Steps { get; } = new();
	}

	public enum RA2AiTriggerConditionType
	{
		Pool = -1,
		EnemyOwns = 0,
		OwnerOwns = 1,
		EnemyYellowPower = 2,
		EnemyRedPower = 3,
		OwnerHasMoney = 4,
		IronCurtainReady = 5,
		ChronosphereReady = 6,
		NeutralOwns = 7
	}

	public enum RA2AiCompareOp
	{
		LessThan = 0,
		LessOrEqual = 1,
		Equal = 2,
		GreaterOrEqual = 3,
		GreaterThan = 4,
		NotEqual = 5
	}

	public sealed class RA2AiTeamType
	{
		public string Id { get; init; } = "";
		public string Name { get; init; } = "";
		public string House { get; init; } = "";
		public string TaskForceId { get; init; } = "";
		public string ScriptId { get; init; } = "";
		public int VeteranLevel { get; init; } = 1;
		public int MindControlDecision { get; init; } = 0;
		public int Priority { get; init; } = 5;
		public int Max { get; init; } = 1;
		public int TechLevel { get; init; } = 0;
		public int Group { get; init; } = -1;
		public bool Loadable { get; init; }
		public bool Full { get; init; }
		public bool Annoyance { get; init; }
		public bool GuardSlower { get; init; }
		public bool Recruiter { get; init; }
		public bool Autocreate { get; init; }
		public bool Prebuild { get; init; }
		public bool Reinforce { get; init; }
		public bool Droppod { get; init; }
		public bool UseTransportOrigin { get; init; }
		public bool Whiner { get; init; }
		public bool LooseRecruit { get; init; }
		public bool Aggressive { get; init; }
		public bool Suicide { get; init; }
		public bool OnTransOnly { get; init; }
		public bool AvoidThreats { get; init; }
		public bool IonImmune { get; init; }
		public bool TransportsReturnOnUnload { get; init; }
		public bool AreTeamMembersRecruitable { get; init; }
		public bool IsBaseDefense { get; init; }
		public bool OnlyTargetHouseEnemy { get; init; }
	}

	public sealed class RA2AiTrigger
	{
		public string Id { get; init; } = "";
		public string Name { get; init; } = "";
		public string Team1Id { get; init; } = "";
		public string Team2Id { get; init; } = "";
		public string OwnerHouse { get; init; } = "";
		public int TechLevel { get; init; } = 1;
		public RA2AiTriggerConditionType ConditionType { get; init; } = RA2AiTriggerConditionType.Pool;
		public string ConditionObject { get; init; } = "";
		public int CompareCount { get; init; } = 0;
		public RA2AiCompareOp CompareOperator { get; init; } = RA2AiCompareOp.GreaterOrEqual;
		public double Weight { get; init; } = 50.0;
		public double MinWeight { get; init; } = 10.0;
		public double MaxWeight { get; init; } = 70.0;
		public bool EnabledInSkirmish { get; init; } = true;
		public int Side { get; init; } = 0; // 0 = All, 1 = Allies, 2 = Soviets, 3 = Yuri (4+ custom mod sides)
		public bool IsBaseDefense { get; init; }
		public bool Easy { get; init; } = true;
		public bool Medium { get; init; } = true;
		public bool Hard { get; init; } = true;

		public bool IsEnabledFor(int difficultyIndex) => difficultyIndex switch
		{
			0 => Hard,
			1 => Medium,
			2 => Easy,
			_ => Medium
		};
	}

	public sealed class RA2ModAiDocument
	{
		public Dictionary<string, RA2AiTaskForce> TaskForces { get; } = new(StringComparer.OrdinalIgnoreCase);
		public Dictionary<string, RA2AiScriptType> ScriptTypes { get; } = new(StringComparer.OrdinalIgnoreCase);
		public Dictionary<string, RA2AiTeamType> TeamTypes { get; } = new(StringComparer.OrdinalIgnoreCase);
		public List<RA2AiTrigger> AITriggers { get; } = new();
		public Dictionary<string, int> TaskForceUnitFrequencies { get; } = new(StringComparer.OrdinalIgnoreCase);
	}

	public sealed class RA2ModAiActorProfile
	{
		public string ActorId { get; init; }
		public RA2ActorCategory Category { get; init; }
		public int Cost { get; init; }
		public int TechLevel { get; init; }
		public int BuildLimit { get; init; }
		public bool IsCivilian { get; init; }
		public bool IsConstructionYard { get; init; }
		public bool IsRefinery { get; init; }
		public bool IsPowerPlant { get; init; }
		public bool IsBarracks { get; init; }
		public bool IsVehicleFactory { get; init; }
		public bool IsNavalFactory { get; init; }
		public bool IsAirFactory { get; init; }
		public bool IsDefense { get; init; }
		public bool IsTechBuilding { get; init; }
		public bool IsMcv { get; init; }
		public bool IsHarvester { get; init; }
		public bool IsKnownBase { get; init; }
		public string SuperWeaponOrderName { get; init; }
		public string SuperWeaponAITargeting { get; init; }
	}

	/// <summary>
	/// Mod AI compiler:
	/// Automatically generates OpenRA Skirmish AI build/unit/MCV/squad/superweapon rules for every
	///          custom mod side, building, and unit so the AI immediately plays 4+ sides and custom rosters.
	/// Parses ai.ini / aimd.ini / aimo.ini ([TaskForces], [ScriptTypes], [TeamTypes], [AITriggerTypes])
	///          to weight unit production according to the mod's original AI strategy.
	/// </summary>
	public static class RA2ModAiCompiler
	{
		static readonly string[] BaseConstructionYards = { "gacnst", "nacnst", "yacnst" };
		static readonly string[] BaseRefineries = { "garefn", "narefn", "yarefn" };
		static readonly string[] BasePowerPlants = { "gapowr", "napowr", "nanrct", "yapowr" };
		static readonly string[] BaseBarracks = { "gapile", "nahand", "yabrck" };
		static readonly string[] BaseVehicleFactories = { "gaweap", "naweap", "yaweap" };
		static readonly string[] BaseProduction = { "gapile", "nahand", "yabrck", "gaweap", "naweap", "yaweap", "gaairc", "amradr" };
		static readonly string[] BaseNavalProduction = { "nayard", "gayard", "yayard" };
		static readonly string[] BaseDefenses = { "gapill", "nasam", "gtgcan", "atesla", "naflak", "tesla", "nalasr", "yaggat", "yapsyt" };
		static readonly string[] BaseMcvs = { "amcv", "smcv", "pcv" };
		static readonly string[] BaseExcludeSquad = { "cmin", "harv", "smin", "amcv", "smcv", "pcv" };
		static readonly string[] BaseNavalUnits = { "dest", "aegis", "dlph", "carrier", "sub", "hyd", "sqd", "yhvr", "bsub" };
		static readonly string[] BaseAirUnits = { "jumpjet", "shad", "zep", "orca", "beag", "disk" };

		public static RA2ModAiDocument LastParsedAiDocument { get; private set; }

		public static void Reset() => LastParsedAiDocument = null;

		/// <summary>
		/// Parses merged ai*.ini documents ([TaskForces], [ScriptTypes], [TeamTypes], [AITriggerTypes]).
		/// </summary>
		public static RA2ModAiDocument ParseAiIni(IReadOnlyList<MprIniDocument> aiDocs)
		{
			var result = new RA2ModAiDocument();
			if (aiDocs == null || aiDocs.Count == 0)
				return result;

			var merged = RA2IniModLoader.MergeIniDocuments(aiDocs);

			var tfList = merged.GetSectionOrNull("TaskForces");
			if (tfList != null)
			{
				foreach (var entry in tfList.Entries)
				{
					var id = entry.Value?.Trim();
					if (string.IsNullOrWhiteSpace(id))
						continue;

					var sec = merged.GetSectionOrNull(id);
					if (sec == null)
						continue;

					var tf = new RA2AiTaskForce
					{
						Id = id,
						Name = sec.GetValueOrDefault("Name") ?? id,
						Group = ParseInt(sec.GetValueOrDefault("Group"), -1)
					};

					foreach (var kv in sec.Entries)
					{
						if (!int.TryParse(kv.Key.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
							continue;

						var parts = (kv.Value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
						if (parts.Length < 2)
							continue;

						if (int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var cnt) && cnt > 0)
						{
							var actorId = NormalizeAiActorId(parts[1]);
							tf.Units.Add((cnt, actorId));
							result.TaskForceUnitFrequencies[actorId] = result.TaskForceUnitFrequencies.TryGetValue(actorId, out var prev)
								? prev + cnt
								: cnt;
						}
					}

					result.TaskForces[id] = tf;
				}
			}

			var scriptList = merged.GetSectionOrNull("ScriptTypes");
			if (scriptList != null)
			{
				foreach (var entry in scriptList.Entries)
				{
					var id = entry.Value?.Trim();
					if (string.IsNullOrWhiteSpace(id))
						continue;

					var sec = merged.GetSectionOrNull(id);
					if (sec == null)
						continue;

					var st = new RA2AiScriptType
					{
						Id = id,
						Name = sec.GetValueOrDefault("Name") ?? id
					};

					foreach (var kv in sec.Entries)
					{
						if (!int.TryParse(kv.Key.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
							continue;

						var parts = (kv.Value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
						if (parts.Length >= 2
							&& int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var act)
							&& int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var arg))
						{
							st.Steps.Add((act, arg));
						}
					}

					result.ScriptTypes[id] = st;
				}
			}

			var teamList = merged.GetSectionOrNull("TeamTypes");
			if (teamList != null)
			{
				foreach (var entry in teamList.Entries)
				{
					var id = entry.Value?.Trim();
					if (string.IsNullOrWhiteSpace(id))
						continue;

					var sec = merged.GetSectionOrNull(id);
					if (sec == null)
						continue;

					result.TeamTypes[id] = new RA2AiTeamType
					{
						Id = id,
						Name = sec.GetValueOrDefault("Name") ?? id,
						House = sec.GetValueOrDefault("House") ?? "",
						TaskForceId = sec.GetValueOrDefault("TaskForce") ?? "",
						ScriptId = sec.GetValueOrDefault("Script") ?? "",
						VeteranLevel = ParseInt(sec.GetValueOrDefault("VeteranLevel"), 1),
						MindControlDecision = ParseInt(sec.GetValueOrDefault("MindControlDecision"), 0),
						Priority = ParseInt(sec.GetValueOrDefault("Priority"), 5),
						Max = ParseInt(sec.GetValueOrDefault("Max"), 1),
						TechLevel = ParseInt(sec.GetValueOrDefault("TechLevel"), 0),
						Group = ParseInt(sec.GetValueOrDefault("Group"), -1),
						Loadable = ParseBool(sec.GetValueOrDefault("Loadable")),
						Full = ParseBool(sec.GetValueOrDefault("Full")),
						Annoyance = ParseBool(sec.GetValueOrDefault("Annoyance")),
						GuardSlower = ParseBool(sec.GetValueOrDefault("GuardSlower")),
						Recruiter = ParseBool(sec.GetValueOrDefault("Recruiter")),
						Autocreate = ParseBool(sec.GetValueOrDefault("Autocreate")),
						Prebuild = ParseBool(sec.GetValueOrDefault("Prebuild")),
						Reinforce = ParseBool(sec.GetValueOrDefault("Reinforce")),
						Droppod = ParseBool(sec.GetValueOrDefault("Droppod")),
						UseTransportOrigin = ParseBool(sec.GetValueOrDefault("UseTransportOrigin")),
						Whiner = ParseBool(sec.GetValueOrDefault("Whiner")),
						LooseRecruit = ParseBool(sec.GetValueOrDefault("LooseRecruit")),
						Aggressive = ParseBool(sec.GetValueOrDefault("Aggressive")),
						Suicide = ParseBool(sec.GetValueOrDefault("Suicide")),
						OnTransOnly = ParseBool(sec.GetValueOrDefault("OnTransOnly")),
						AvoidThreats = ParseBool(sec.GetValueOrDefault("AvoidThreats")),
						IonImmune = ParseBool(sec.GetValueOrDefault("IonImmune")),
						TransportsReturnOnUnload = ParseBool(sec.GetValueOrDefault("TransportsReturnOnUnload")),
						AreTeamMembersRecruitable = ParseBool(sec.GetValueOrDefault("AreTeamMembersRecruitable")),
						IsBaseDefense = ParseBool(sec.GetValueOrDefault("IsBaseDefense")),
						OnlyTargetHouseEnemy = ParseBool(sec.GetValueOrDefault("OnlyTargetHouseEnemy"))
					};
				}
			}

			// 18-column CSV: Name,Team1,OwnerHouse,TechLevel,CondType,CondObj,HexComparator,Weight,MinWeight,MaxWeight,Skirmish,Unused,Side,BaseDefense,Team2,Easy,Medium,Hard
			var trigSec = merged.GetSectionOrNull("AITriggerTypes");
			if (trigSec != null)
			{
				foreach (var entry in trigSec.Entries)
				{
					var parts = (entry.Value ?? "").Split(',');
					if (parts.Length < 10)
						continue;

					var condType = (RA2AiTriggerConditionType)ParseInt(parts[4].Trim(), -1);
					var rawCondObj = parts[5].Trim();
					var condObj = string.Equals(rawCondObj, "<none>", StringComparison.OrdinalIgnoreCase)
						? ""
						: NormalizeAiActorId(rawCondObj);
					DecodeComparatorHex(parts[6].Trim(), out var compareCount, out var compareOp);

					var weight = ParseDouble(parts[7], 50.0);
					var minWeight = ParseDouble(parts[8], 10.0);
					var maxWeight = ParseDouble(parts[9], 70.0);
					var skirmish = parts.Length <= 10 || ParseInt(parts[10], 1) != 0;
					var side = parts.Length > 12 ? ParseInt(parts[12], 0) : 0;
					var isBaseDefense = parts.Length > 13 && ParseInt(parts[13], 0) != 0;
					var rawTeam2 = parts.Length > 14 ? parts[14].Trim() : "";
					var team2Id = string.Equals(rawTeam2, "<none>", StringComparison.OrdinalIgnoreCase) ? "" : rawTeam2;
					var easy = parts.Length <= 15 || ParseInt(parts[15], 1) != 0;
					var medium = parts.Length <= 16 || ParseInt(parts[16], 1) != 0;
					var hard = parts.Length <= 17 || ParseInt(parts[17], 1) != 0;

					result.AITriggers.Add(new RA2AiTrigger
					{
						Id = entry.Key.Trim(),
						Name = parts[0].Trim(),
						Team1Id = parts[1].Trim(),
						Team2Id = team2Id,
						OwnerHouse = parts[2].Trim(),
						TechLevel = ParseInt(parts[3].Trim(), 1),
						ConditionType = condType,
						ConditionObject = condObj,
						CompareCount = compareCount,
						CompareOperator = compareOp,
						Weight = weight,
						MinWeight = minWeight,
						MaxWeight = maxWeight,
						EnabledInSkirmish = skirmish,
						Side = side,
						IsBaseDefense = isBaseDefense,
						Easy = easy,
						Medium = medium,
						Hard = hard
					});
				}
			}

			LastParsedAiDocument = result;
			return result;
		}

		/// <summary>
		/// Emits Player AI BotModule MiniYaml overrides so OpenRA's Skirmish AI
		/// automatically builds every new mod building, unit, MCV, and fires custom Ares superweapons.
		/// </summary>
		public static int EmitModAiPlayerTraits(
			IReadOnlyList<RA2ModAiActorProfile> profiles,
			RA2ModAiDocument aiDoc,
			RA2ExternalModMode mode,
			string baseModId,
			List<MiniYamlNode> playerTraitNodes)
		{
			if (profiles == null || profiles.Count == 0 || playerTraitNodes == null)
				return 0;

			var newProfiles = mode == RA2ExternalModMode.Overlay
				? profiles.Where(p => !p.IsKnownBase && !p.IsCivilian).ToList()
				: profiles.Where(p => !p.IsCivilian).ToList();

			if (newProfiles.Count == 0 && (aiDoc == null || aiDoc.TaskForceUnitFrequencies.Count == 0))
				return 0;

			var isYr = string.Equals(baseModId, "yr", StringComparison.OrdinalIgnoreCase);

			HashSet<string> Seed(string[] defaults)
			{
				var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				if (mode == RA2ExternalModMode.Overlay)
				{
					foreach (var d in defaults)
					{
						if (!isYr && d.StartsWith("ya", StringComparison.OrdinalIgnoreCase)
							|| (!isYr && d is "pcv" or "smin" or "yhvr" or "bsub" or "disk"))
							continue;
						set.Add(d);
					}
				}
				return set;
			}

			var cyTypes = Seed(BaseConstructionYards);
			var refTypes = Seed(BaseRefineries);
			var powTypes = Seed(BasePowerPlants);
			var barTypes = Seed(BaseBarracks);
			var vfTypes = Seed(BaseVehicleFactories);
			var prodTypes = Seed(BaseProduction);
			var navalProdTypes = Seed(BaseNavalProduction);
			var defTypes = Seed(BaseDefenses);
			var mcvTypes = Seed(BaseMcvs);
			var excludeSquad = Seed(BaseExcludeSquad);
			var navalUnits = Seed(BaseNavalUnits);
			var airUnits = Seed(BaseAirUnits);

			var buildingLimits = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
			var buildingFractions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
			var unitsToBuild = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
			var unitLimits = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
			var swDecisions = new List<MiniYamlNode>();
			var emittedSwDecisionOrders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

			var addedCount = 0;

			foreach (var p in newProfiles)
			{
				if (p.Category == RA2ActorCategory.Building)
				{
					if (p.IsConstructionYard)
						cyTypes.Add(p.ActorId);

					if (p.TechLevel >= 1 && p.TechLevel <= 10 && p.Cost > 0)
					{
						if (p.IsRefinery)
						{
							refTypes.Add(p.ActorId);
							buildingLimits[p.ActorId] = 4;
							buildingFractions[p.ActorId] = 30;
							addedCount++;
						}
						else if (p.IsPowerPlant)
						{
							powTypes.Add(p.ActorId);
							buildingLimits[p.ActorId] = 8;
							buildingFractions[p.ActorId] = 30;
							addedCount++;
						}
						else if (p.IsBarracks)
						{
							barTypes.Add(p.ActorId);
							prodTypes.Add(p.ActorId);
							buildingLimits[p.ActorId] = 2;
							buildingFractions[p.ActorId] = 2;
							addedCount++;
						}
						else if (p.IsVehicleFactory)
						{
							vfTypes.Add(p.ActorId);
							prodTypes.Add(p.ActorId);
							buildingLimits[p.ActorId] = 2;
							buildingFractions[p.ActorId] = 2;
							addedCount++;
						}
						else if (p.IsNavalFactory)
						{
							navalProdTypes.Add(p.ActorId);
							buildingLimits[p.ActorId] = 1;
							buildingFractions[p.ActorId] = 1;
							addedCount++;
						}
						else if (p.IsAirFactory)
						{
							prodTypes.Add(p.ActorId);
							buildingLimits[p.ActorId] = 2;
							buildingFractions[p.ActorId] = 2;
							addedCount++;
						}
						else if (p.IsDefense)
						{
							defTypes.Add(p.ActorId);
							buildingFractions[p.ActorId] = p.TechLevel <= 4 ? 8 : 4;
							if (p.BuildLimit > 0)
								buildingLimits[p.ActorId] = p.BuildLimit;
							addedCount++;
						}
						else if (p.IsTechBuilding)
						{
							buildingLimits[p.ActorId] = p.BuildLimit > 0 ? p.BuildLimit : 1;
							buildingFractions[p.ActorId] = 1;
							addedCount++;
						}
					}

					if (!string.IsNullOrEmpty(p.SuperWeaponOrderName)
						&& !string.Equals(p.SuperWeaponAITargeting, "None", StringComparison.OrdinalIgnoreCase)
						&& emittedSwDecisionOrders.Add(p.SuperWeaponOrderName))
					{
						swDecisions.Add(BuildSupportPowerDecisionNode(p.SuperWeaponOrderName, p.SuperWeaponAITargeting));
						addedCount++;
					}
				}
				else
				{
					if (p.IsMcv)
					{
						mcvTypes.Add(p.ActorId);
						excludeSquad.Add(p.ActorId);
					}
					else if (p.IsHarvester)
					{
						excludeSquad.Add(p.ActorId);
						if (p.TechLevel >= 1 && p.TechLevel <= 10 && p.Cost > 0)
						{
							unitsToBuild[p.ActorId] = 12;
							unitLimits[p.ActorId] = 6;
							addedCount++;
						}
					}
					else if (p.TechLevel >= 1 && p.TechLevel <= 10 && p.Cost > 0)
					{
						if (p.Category == RA2ActorCategory.Ship)
							navalUnits.Add(p.ActorId);
						else if (p.Category == RA2ActorCategory.Aircraft)
							airUnits.Add(p.ActorId);

						// Compute balanced weight from cost, tech level, and ai*.ini TaskForce frequency
						var baseWeight = p.Category switch
						{
							RA2ActorCategory.Infantry => p.TechLevel <= 3 ? 55 : 20,
							RA2ActorCategory.Vehicle => p.TechLevel <= 4 ? 45 : 20,
							RA2ActorCategory.Ship => 15,
							RA2ActorCategory.Aircraft => 12,
							_ => 15
						};

						if (aiDoc != null && aiDoc.TaskForceUnitFrequencies.TryGetValue(p.ActorId, out var tfFreq) && tfFreq > 0)
							baseWeight = Math.Clamp(baseWeight + tfFreq * 5, 10, 120);

						unitsToBuild[p.ActorId] = baseWeight;
						if (p.BuildLimit > 0)
							unitLimits[p.ActorId] = p.BuildLimit;
						addedCount++;
					}
				}
			}

			// 1-4. Base building, MCVs, TaskForce production, Script execution, and Superweapons (incl. Ares SW.*)
			// are handled natively by RA2BaseBuilder + RA2TeamManager + RA2ScriptRunner + RA2TacticsManager.
			return addedCount;
		}

		static MiniYamlNode BuildSupportPowerDecisionNode(string orderName, string aiTargeting)
		{
			var isFriendly = aiTargeting is "Self" or "IronCurtain" or "ForceShield" or "Base";
			var against = isFriendly ? "Ally" : "Enemy";
			var targetTypes = isFriendly ? "Structure, Vehicle" : "Structure, Vehicle, Infantry";

			var key = $"modsw_{orderName.ToLowerInvariant()}";
			return new MiniYamlNode(key, new MiniYaml("", new List<MiniYamlNode>
			{
				new("OrderName", orderName),
				new("MinimumAttractiveness", "500"),
				new("Consideration@1", new MiniYaml("", new List<MiniYamlNode>
				{
					new("Against", against),
					new("Types", targetTypes),
					new("Attractiveness", "1"),
					new("TargetMetric", "Value"),
					new("CheckRadius", "5c0")
				}))
			}));
		}

		static string NormalizeAiActorId(string raw)
		{
			var normalized = MprMapMapper.NormalizeActorAlias(raw).ToLowerInvariant();
			return normalized == "yengineer" ? "yeng" : normalized;
		}

		static int ParseInt(string raw, int fallback) => !string.IsNullOrWhiteSpace(raw)
			&& int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : fallback;

		static double ParseDouble(string raw, double fallback) => !string.IsNullOrWhiteSpace(raw)
			&& double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;

		static bool ParseBool(string raw, bool fallback = false)
		{
			if (string.IsNullOrWhiteSpace(raw))
				return fallback;

			var s = raw.Trim();
			return s.Equals("yes", StringComparison.OrdinalIgnoreCase)
				|| s.Equals("true", StringComparison.OrdinalIgnoreCase)
				|| s == "1";
		}

		public static void DecodeComparatorHex(string hex, out int count, out RA2AiCompareOp op)
		{
			count = 0;
			op = RA2AiCompareOp.GreaterOrEqual;
			if (string.IsNullOrWhiteSpace(hex) || hex.Length < 16)
				return;

			// First 4 bytes (8 hex chars) = little-endian int32 count; next 4 bytes = little-endian int32 operator (0..5).
			if (TryReadLittleEndianInt32Hex(hex, 0, out var parsedCount))
				count = parsedCount;

			if (TryReadLittleEndianInt32Hex(hex, 8, out var parsedOp) && parsedOp >= 0 && parsedOp <= 5)
				op = (RA2AiCompareOp)parsedOp;
		}

		static bool TryReadLittleEndianInt32Hex(string hex, int offset, out int value)
		{
			value = 0;
			if (offset + 8 > hex.Length)
				return false;

			var result = 0;
			for (var b = 0; b < 4; b++)
			{
				if (!TryHexNibble(hex[offset + b * 2], out var hi) || !TryHexNibble(hex[offset + b * 2 + 1], out var lo))
					return false;

				result |= ((hi << 4) | lo) << (b * 8);
			}

			value = result;
			return true;
		}

		static bool TryHexNibble(char c, out int nibble)
		{
			if (c >= '0' && c <= '9') { nibble = c - '0'; return true; }
			if (c >= 'a' && c <= 'f') { nibble = c - 'a' + 10; return true; }
			if (c >= 'A' && c <= 'F') { nibble = c - 'A' + 10; return true; }
			nibble = 0;
			return false;
		}
	}
}
