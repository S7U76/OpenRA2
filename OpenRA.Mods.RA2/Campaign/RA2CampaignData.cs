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
using OpenRA.Mods.RA2.FileFormats.Mpr;
using OpenRA.Primitives;

namespace OpenRA.Mods.RA2.Campaign
{
	public sealed class RA2CampaignData
	{
		public int Ra2Width;
		public int Ra2Height;
		public Rectangle? InitialLocalSize;
		public string PlayerHouse = "Player House";
		public string PlayerOpenRAName = "PlayerHouse";
		public string NextMission = "";
		public string IntroMovie = "";
		public string BriefMovie = "";
		public string WinMovie = "";
		public string LoseMovie = "";
		public string PostScoreMovie = "";
		public bool FreeRadar;
		public int HomeCell = -1;
		public int CampaignMoneyDeltaEasy = 50;
		public int CampaignMoneyDeltaHard = -50;
		public int[] TeamDelays = { 1000, 750, 500 };

		// Difficulty tables from rules.ini [Easy], [Normal], [Difficult]
		// Index 0 = Easy, 1 = Normal, 2 = Hard
		public float[] DiffBuildTime = { 0.8f, 1.0f, 1.0f };
		public float[] DiffArmor = { 1.2f, 1.0f, 0.8f };
		public float[] DiffRof = { 0.8f, 1.0f, 1.2f };
		public float[] DiffFirepower = { 1.0f, 1.0f, 1.0f };
		public float[] DiffGroundSpeed = { 1.0f, 1.0f, 1.0f };
		public float[] DiffAirSpeed = { 1.0f, 1.0f, 1.0f };
		public float[] DiffCost = { 1.0f, 1.0f, 1.0f };

		public readonly Dictionary<int, CampaignHouseData> HousesByIndex = new();
		public readonly Dictionary<string, CampaignHouseData> HousesByName = new(StringComparer.OrdinalIgnoreCase);
		public readonly Dictionary<string, CampaignHouseData> HousesByCountry = new(StringComparer.OrdinalIgnoreCase);

		public readonly Dictionary<int, CPos> Waypoints = new();
		public readonly Dictionary<int, (string Name, bool Initial)> LocalVariables = new();
		public readonly Dictionary<string, CampaignTagData> Tags = new(StringComparer.OrdinalIgnoreCase);
		public readonly Dictionary<string, CampaignTriggerData> Triggers = new(StringComparer.OrdinalIgnoreCase);
		public readonly List<CampaignTriggerData> TriggerList = new();
		public readonly Dictionary<CPos, string> CellTags = new();
		public readonly Dictionary<string, CampaignTaskForceData> TaskForces = new(StringComparer.OrdinalIgnoreCase);
		public readonly Dictionary<string, CampaignScriptData> Scripts = new(StringComparer.OrdinalIgnoreCase);
		public readonly List<CampaignScriptData> ScriptList = new();
		public readonly Dictionary<string, CampaignTeamTypeData> TeamTypes = new(StringComparer.OrdinalIgnoreCase);
		public readonly List<CampaignAITriggerData> AITriggers = new();

		// Pre-resolved 1.006 tables embedded in campaign.ini by the converter
		public readonly Dictionary<int, string> BuildingTypeByIndex = new();
		public readonly Dictionary<int, string> VehicleTypeByIndex = new();
		public readonly Dictionary<int, string> InfantryTypeByIndex = new();
		public readonly Dictionary<int, string> AircraftTypeByIndex = new();
		public readonly Dictionary<int, string> AnimationByIndex = new();
		public readonly Dictionary<int, string> ThemeByIndex = new();
		public readonly Dictionary<int, string> WeaponByIndex = new();
		public readonly Dictionary<int, string> SuperWeaponByIndex = new();
		public readonly Dictionary<int, string> ParticleSystemByIndex = new();
		public readonly Dictionary<string, string> CsfStrings = new(StringComparer.OrdinalIgnoreCase);
		public readonly Dictionary<string, string> EvaAlliedWav = new(StringComparer.OrdinalIgnoreCase);
		public readonly Dictionary<string, string> EvaSovietWav = new(StringComparer.OrdinalIgnoreCase);
		public readonly Dictionary<string, string> EvaYuriWav = new(StringComparer.OrdinalIgnoreCase);
		public readonly Dictionary<string, CampaignSoundEntry> Sounds = new(StringComparer.OrdinalIgnoreCase);
		public readonly Dictionary<int, string> SoundKeyByIndex = new();
		public readonly Dictionary<string, int> ObjectTechLevels = new(StringComparer.OrdinalIgnoreCase);

		// Maps OpenRA actor definition name (e.g. "Actor42") -> original RA2 Tag ID
		public readonly Dictionary<string, string> PlacedActorTags = new(StringComparer.OrdinalIgnoreCase);

		// Maps OpenRA actor definition name -> initial mission / deployed state if any
		public readonly Dictionary<string, string> PlacedActorMissions = new(StringComparer.OrdinalIgnoreCase);

		// Maps OpenRA actor definition name -> initial veterancy levels (1=Veteran, 2=Elite)
		public readonly Dictionary<string, int> PlacedActorVeterancy = new(StringComparer.OrdinalIgnoreCase);

		public static readonly Dictionary<string, string> ActorAliases = new(StringComparer.OrdinalIgnoreCase)
		{
			{ "adog", "dog" },
			{ "mcv", "amcv" },
			{ "sengineer", "engineer" },
			{ "horv", "harv" },
			{ "garadr", "gaairc" },
			{ "yengineer", "yeng" },
			{ "catime", "catime01" },
			{ "caurb03", "caurb01" }
		};

		public static string NormalizeActorType(string raw)
		{
			if (string.IsNullOrWhiteSpace(raw))
				return "";

			var lower = raw.Trim().ToLowerInvariant();
			return ActorAliases.TryGetValue(lower, out var mapped) ? mapped : lower;
		}

		public static int ParseWaypointString(string s)
		{
			if (string.IsNullOrWhiteSpace(s))
				return -1;

			s = s.Trim().ToUpperInvariant();
			if (s == "NONE" || s == "<NONE>")
				return -1;

			if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var num))
				return num;

			var val = 0;
			foreach (var ch in s)
			{
				if (ch < 'A' || ch > 'Z')
					return -1;

				val = val * 26 + (ch - 'A' + 1);
			}

			return val - 1;
		}

		public static string SanitizePlayerName(string houseName)
		{
			if (string.IsNullOrWhiteSpace(houseName))
				return "Neutral";

			var sb = new StringBuilder(houseName.Length);
			foreach (var ch in houseName)
			{
				if (char.IsLetterOrDigit(ch) || ch == '_')
					sb.Append(ch);
			}

			return sb.Length > 0 ? sb.ToString() : "Neutral";
		}

		public CampaignHouseData ResolveHouse(string houseOrCountry)
		{
			if (string.IsNullOrWhiteSpace(houseOrCountry))
				return null;

			var key = houseOrCountry.Trim();
			if (HousesByName.TryGetValue(key, out var h))
				return h;
			if (HousesByCountry.TryGetValue(key, out h))
				return h;
			if (int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx) &&
				HousesByIndex.TryGetValue(idx, out h))
				return h;

			return null;
		}

		public CampaignHouseData ResolveHouseByIndex(int index)
		{
			if (HousesByIndex.TryGetValue(index, out var h))
				return h;

			// Fallback for 0-based index when map uses 13-based
			if (HousesByIndex.TryGetValue(index + 13, out h))
				return h;

			return null;
		}

		public string ResolveCsf(string key)
		{
			if (string.IsNullOrWhiteSpace(key))
				return "";

			return CsfStrings.TryGetValue(key.Trim(), out var text) ? text : key.Trim();
		}

		public static RA2CampaignData Load(Stream stream, int mapWidth, int mapHeight)
		{
			using var reader = new StreamReader(stream, Encoding.UTF8, true);
			var sections = new Dictionary<string, List<(string Key, string Value)>>(StringComparer.OrdinalIgnoreCase);
			List<(string Key, string Value)> current = null;

			string rawLine;
			while ((rawLine = reader.ReadLine()) != null)
			{
				var semi = rawLine.IndexOf(';');
				var line = (semi >= 0 ? rawLine.Substring(0, semi) : rawLine).Trim();
				if (line.Length == 0)
					continue;

				if (line[0] == '[' && line[^1] == ']')
				{
					var name = line.Substring(1, line.Length - 2).Trim();
					if (!sections.TryGetValue(name, out current))
					{
						current = new List<(string, string)>();
						sections[name] = current;
					}
				}
				else if (current != null)
				{
					var eq = line.IndexOf('=');
					if (eq > 0)
					{
						var k = line.Substring(0, eq).Trim();
						var v = line.Substring(eq + 1).Trim();
						current.Add((k, v));
					}
				}
			}

			var data = new RA2CampaignData();
			string GetVal(string sec, string key, string def = "")
			{
				if (!sections.TryGetValue(sec, out var entries))
					return def;

				for (var i = entries.Count - 1; i >= 0; i--)
					if (string.Equals(entries[i].Key, key, StringComparison.OrdinalIgnoreCase))
						return entries[i].Value;

				return def;
			}

			int GetInt(string sec, string key, int def = 0)
			{
				return int.TryParse(GetVal(sec, key, ""), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : def;
			}

			float GetFloat(string sec, string key, float def = 1f)
			{
				return float.TryParse(GetVal(sec, key, ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : def;
			}

			bool GetBool(string sec, string key, bool def = false)
			{
				var s = GetVal(sec, key, "");
				if (string.IsNullOrEmpty(s))
					return def;

				return s.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
					s.Equals("true", StringComparison.OrdinalIgnoreCase) ||
					s == "1";
			}

			data.Ra2Width = GetInt("CampaignMeta", "Ra2Width", mapWidth);
			data.Ra2Height = GetInt("CampaignMeta", "Ra2Height", mapHeight / 2);
			var localSizeRaw = GetVal("CampaignMeta", "LocalSize", "");
			if (!string.IsNullOrEmpty(localSizeRaw))
			{
				var lsParts = localSizeRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
				if (lsParts.Length >= 4 &&
					int.TryParse(lsParts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var lx) &&
					int.TryParse(lsParts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ly) &&
					int.TryParse(lsParts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var lw) &&
					int.TryParse(lsParts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var lh) &&
					lw > 0 && lh > 0)
					data.InitialLocalSize = new Rectangle(lx, ly, lw, lh);
			}
			data.PlayerHouse = GetVal("CampaignMeta", "PlayerHouse", GetVal("Basic", "Player", "Player House"));
			data.PlayerOpenRAName = SanitizePlayerName(data.PlayerHouse);
			static string CleanMovieVal(string raw)
			{
				if (string.IsNullOrWhiteSpace(raw))
					return "";
				var v = raw.Trim();
				return v.Equals("none", StringComparison.OrdinalIgnoreCase) || v.Equals("<none>", StringComparison.OrdinalIgnoreCase) ? "" : v;
			}

			data.NextMission = GetVal("CampaignMeta", "NextMission", "");
			data.IntroMovie = CleanMovieVal(GetVal("Basic", "Intro", ""));
			data.BriefMovie = CleanMovieVal(GetVal("Basic", "Brief", ""));
			data.WinMovie = CleanMovieVal(GetVal("Basic", "Win", ""));
			data.LoseMovie = CleanMovieVal(GetVal("Basic", "Lose", ""));
			data.PostScoreMovie = CleanMovieVal(GetVal("Basic", "PostScore", ""));
			data.FreeRadar = GetBool("Basic", "FreeRadar", false);
			data.HomeCell = ParseWaypointString(GetVal("Basic", "HomeCell", ""));
			data.CampaignMoneyDeltaEasy = GetInt("General", "CampaignMoneyDeltaEasy",
				GetInt("CampaignMeta", "CampaignMoneyDeltaEasy", 50));
			data.CampaignMoneyDeltaHard = GetInt("General", "CampaignMoneyDeltaHard",
				GetInt("CampaignMeta", "CampaignMoneyDeltaHard", -50));

			var delaysRaw = GetVal("General", "TeamDelays", "1000,750,500").Split(',');
			if (delaysRaw.Length >= 3)
			{
				for (var i = 0; i < 3; i++)
					if (int.TryParse(delaysRaw[i].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var d))
						data.TeamDelays[i] = d;
			}

			var diffSecs = new[] { "DifficultyEasy", "DifficultyNormal", "DifficultyHard" };
			for (var i = 0; i < 3; i++)
			{
				if (sections.ContainsKey(diffSecs[i]))
				{
					data.DiffBuildTime[i] = GetFloat(diffSecs[i], "BuildTime", data.DiffBuildTime[i]);
					data.DiffArmor[i] = GetFloat(diffSecs[i], "Armor", data.DiffArmor[i]);
					data.DiffRof[i] = GetFloat(diffSecs[i], "ROF", data.DiffRof[i]);
					data.DiffFirepower[i] = GetFloat(diffSecs[i], "Firepower", data.DiffFirepower[i]);
					data.DiffGroundSpeed[i] = GetFloat(diffSecs[i], "Groundspeed", data.DiffGroundSpeed[i]);
					data.DiffAirSpeed[i] = GetFloat(diffSecs[i], "Airspeed", data.DiffAirSpeed[i]);
					data.DiffCost[i] = GetFloat(diffSecs[i], "Cost", data.DiffCost[i]);
				}
			}

			// Trigger events/actions encode HouseType index from rules [Countries] + map [Countries].
			var houseBaseIndex = GetInt("CampaignMeta", "HouseBaseIndex", 13);
			var baseCountries = houseBaseIndex >= 14
				? new[]
				{
					"Americans", "Alliance", "French", "Germans", "British",
					"Africans", "Arabs", "Confederation", "Russians", "YuriCountry",
					"GDI", "Nod", "Neutral", "Special"
				}
				: new[]
				{
					"Americans", "Alliance", "French", "Germans", "British",
					"Africans", "Arabs", "Confederation", "Russians",
					"GDI", "Nod", "Neutral", "Special"
				};

			var countryIndexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
			for (var i = 0; i < baseCountries.Length; i++)
				countryIndexByName[baseCountries[i]] = i;

			var nextCountryIdx = baseCountries.Length;
			if (sections.TryGetValue("Countries", out var mapCountries))
			{
				foreach (var (_, cName) in mapCountries)
				{
					var trimmed = cName.Trim();
					if (!string.IsNullOrEmpty(trimmed) && !countryIndexByName.ContainsKey(trimmed))
						countryIndexByName[trimmed] = nextCountryIdx++;
				}
			}

			if (sections.TryGetValue("Houses", out var houseList))
			{
				var slot = 0;
				foreach (var (_, hName) in houseList)
				{
					var country = GetVal(hName, "Country", hName);
					var alliesRaw = GetVal(hName, "Allies", "");
					var resolvedIdx = houseBaseIndex + slot;
					if (!string.IsNullOrEmpty(country) && countryIndexByName.TryGetValue(country, out var cIdx))
						resolvedIdx = cIdx;
					else if (countryIndexByName.TryGetValue(hName, out var hIdx))
						resolvedIdx = hIdx;

					var hd = new CampaignHouseData
					{
						Index = resolvedIdx,
						Name = hName,
						OpenRAPlayerName = SanitizePlayerName(hName),
						Country = country,
						Color = GetVal(hName, "Color", ""),
						TechLevel = GetInt(hName, "TechLevel", 10),
						Credits = GetInt(hName, "Credits", 0) * 100, // RA2 INI Credits are in 100s
						Edge = GetVal(hName, "Edge", "North"),
						PlayerControl = GetBool(hName, "PlayerControl", false),
						Allies = alliesRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
					};

					var nodeCount = GetInt(hName, "NodeCount", 0);
					if (nodeCount > 0 && sections.TryGetValue(hName, out var houseEntries))
					{
						foreach (var (nk, nv) in houseEntries)
						{
							if (!int.TryParse(nk, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
								continue;

							var parts = nv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
							if (parts.Length < 3)
								continue;

							if (!int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var nx) ||
								!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ny) ||
								(nx <= 0 && ny <= 0))
								continue;

							var actorType = NormalizeActorType(parts[0]);
							if (string.IsNullOrEmpty(actorType))
								continue;

							if (MprMapMapper.TryConvertRa2Cell(nx, ny, data.Ra2Width, mapWidth, mapHeight, out var nodeCell, out _))
								hd.BaseNodes.Add(new CampaignBaseNodeData { ActorType = actorType, Cell = nodeCell });
						}
					}

					data.HousesByIndex[hd.Index] = hd;
					data.HousesByName[hd.Name] = hd;
					if (!string.IsNullOrEmpty(hd.Country))
						data.HousesByCountry[hd.Country] = hd;
					slot++;
				}
			}

			if (sections.TryGetValue("Waypoints", out var wpList))
			{
				foreach (var (k, v) in wpList)
				{
					if (!int.TryParse(k, NumberStyles.Integer, CultureInfo.InvariantCulture, out var wpIdx) ||
						!int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var packed) ||
						packed <= 0)
						continue;

					var rx = packed % 1000;
					var ry = packed / 1000;
					if (MprMapMapper.TryConvertRa2Cell(rx, ry, data.Ra2Width, mapWidth, mapHeight, out var cell, out _))
						data.Waypoints[wpIdx] = cell;
				}
			}

			if (sections.TryGetValue("VariableNames", out var varList))
			{
				foreach (var (k, v) in varList)
				{
					if (!int.TryParse(k, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx))
						continue;

					var p = v.Split(',');
					var vName = p.Length > 0 ? p[0].Trim() : k;
					var initVal = p.Length > 1 && p[1].Trim() == "1";
					data.LocalVariables[idx] = (vName, initVal);
				}
			}

			if (sections.TryGetValue("CellTags", out var ctList))
			{
				foreach (var (k, v) in ctList)
				{
					if (!int.TryParse(k, NumberStyles.Integer, CultureInfo.InvariantCulture, out var packed) || packed <= 0)
						continue;

					var rx = packed % 1000;
					var ry = packed / 1000;
					if (MprMapMapper.TryConvertRa2Cell(rx, ry, data.Ra2Width, mapWidth, mapHeight, out var cell, out _))
						data.CellTags[cell] = v.Trim();
				}
			}

			if (sections.TryGetValue("Tags", out var tagList))
			{
				foreach (var (k, v) in tagList)
				{
					var p = v.Split(',');
					if (p.Length < 3)
						continue;

					int.TryParse(p[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rep);
					data.Tags[k] = new CampaignTagData
					{
						Id = k,
						RepeatMode = rep,
						Name = p[1].Trim(),
						TriggerId = p[2].Trim()
					};
				}
			}

			if (sections.TryGetValue("Triggers", out var trigList))
			{
				foreach (var (k, v) in trigList)
				{
					var p = v.Split(',');
					if (p.Length < 7)
						continue;

					var t = new CampaignTriggerData
					{
						Id = k,
						House = p[0].Trim(),
						LinkedTriggerId = p[1].Trim(),
						Name = p[2].Trim(),
						InitiallyDisabled = p[3].Trim() == "1",
						EnabledEasy = p[4].Trim() == "1",
						EnabledNormal = p[5].Trim() == "1",
						EnabledHard = p[6].Trim() == "1"
					};

					data.Triggers[k] = t;
					data.TriggerList.Add(t);
				}
			}

			if (sections.TryGetValue("Events", out var evList))
			{
				foreach (var (k, v) in evList)
				{
					if (!data.Triggers.TryGetValue(k, out var trig))
						continue;

					var p = v.Split(',');
					if (p.Length < 1 || !int.TryParse(p[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cnt))
						continue;

					var pos = 1;
					for (var i = 0; i < cnt && pos + 2 < p.Length; i++)
					{
						int.TryParse(p[pos].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var etype);
						int.TryParse(p[pos + 1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p1);
						var p2Raw = p[pos + 2].Trim();
						int.TryParse(p2Raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p2Int);
						var p3Raw = p1 == 2 && pos + 3 < p.Length ? p[pos + 3].Trim() : "";
						trig.Events.Add(new CampaignEventData
						{
							Type = etype,
							Param1 = p1,
							Param2Raw = p2Raw,
							Param2Int = p2Int,
							Param3Raw = p3Raw
						});

						// RA2 Event encoding: if p1 == 2, there is an extra 4th field (string) in some events
						pos += p1 == 2 ? 4 : 3;
					}
				}
			}

			if (sections.TryGetValue("Actions", out var actList))
			{
				foreach (var (k, v) in actList)
				{
					if (!data.Triggers.TryGetValue(k, out var trig))
						continue;

					var p = v.Split(',');
					if (p.Length < 1 || !int.TryParse(p[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cnt))
						continue;

					var pos = 1;
					for (var i = 0; i < cnt && pos + 7 < p.Length; i++)
					{
						int.TryParse(p[pos].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var atype);
						int.TryParse(p[pos + 1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ptype);
						var p1Raw = p[pos + 2].Trim();
						int.TryParse(p1Raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var p1Int);
						int.TryParse(p[pos + 3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p2);
						int.TryParse(p[pos + 4].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p3);
						int.TryParse(p[pos + 5].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p4);
						int.TryParse(p[pos + 6].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p5);
						var wpRaw = p[pos + 7].Trim();
						trig.Actions.Add(new CampaignActionData
						{
							Type = atype,
							ParamType = ptype,
							Param1Raw = p1Raw,
							Param1Int = p1Int,
							Param2 = p2,
							Param3 = p3,
							Param4 = p4,
							Param5 = p5,
							WaypointRaw = wpRaw,
							WaypointIndex = ParseWaypointString(wpRaw)
						});
						pos += 8;
					}
				}
			}

			if (sections.TryGetValue("TaskForces", out var tfList))
			{
				foreach (var (_, tfId) in tfList)
				{
					if (!sections.TryGetValue(tfId, out var tfEntries))
						continue;

					var tf = new CampaignTaskForceData { Id = tfId };
					foreach (var (ek, ev) in tfEntries)
					{
						if (ek.Equals("Name", StringComparison.OrdinalIgnoreCase))
							tf.Name = ev;
						else if (ek.Equals("Group", StringComparison.OrdinalIgnoreCase))
							int.TryParse(ev, NumberStyles.Integer, CultureInfo.InvariantCulture, out tf.Group);
						else if (int.TryParse(ek, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
						{
							var parts = ev.Split(',');
							if (parts.Length >= 2 && int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cnt))
							{
								tf.Entries.Add(new CampaignTaskForceEntry
								{
									Count = cnt,
									RawType = parts[1].Trim(),
									ActorType = NormalizeActorType(parts[1])
								});
							}
						}
					}

					data.TaskForces[tfId] = tf;
				}
			}

			if (sections.TryGetValue("ScriptTypes", out var scList))
			{
				foreach (var (_, scId) in scList)
				{
					if (!sections.TryGetValue(scId, out var scEntries))
						continue;

					var sc = new CampaignScriptData { Id = scId };
					var indexedSteps = new List<(int Idx, int Op, int Arg)>();
					foreach (var (ek, ev) in scEntries)
					{
						if (ek.Equals("Name", StringComparison.OrdinalIgnoreCase))
							sc.Name = ev;
						else if (int.TryParse(ek, NumberStyles.Integer, CultureInfo.InvariantCulture, out var stepIdx))
						{
							var parts = ev.Split(',');
							if (parts.Length >= 2 &&
								int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var op) &&
								int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var arg))
								indexedSteps.Add((stepIdx, op, arg));
						}
					}

					indexedSteps.Sort((a, b) => a.Idx.CompareTo(b.Idx));
					foreach (var (_, op, arg) in indexedSteps)
						sc.Steps.Add(new CampaignScriptStep { Action = op, Argument = arg });

					data.Scripts[scId] = sc;
					data.ScriptList.Add(sc);
				}
			}

			if (sections.TryGetValue("TeamTypes", out var tmList))
			{
				foreach (var (_, tmId) in tmList)
				{
					if (!sections.ContainsKey(tmId))
						continue;

					var tm = new CampaignTeamTypeData
					{
						Id = tmId,
						Name = GetVal(tmId, "Name", tmId),
						House = GetVal(tmId, "House", ""),
						TaskForceId = GetVal(tmId, "TaskForce", ""),
						ScriptId = GetVal(tmId, "Script", ""),
						WaypointIndex = ParseWaypointString(GetVal(tmId, "Waypoint", "")),
						TransportWaypointIndex = ParseWaypointString(GetVal(tmId, "TransportWaypoint", "")),
						TagId = GetVal(tmId, "Tag", ""),
						Full = GetBool(tmId, "Full", false),
						Droppod = GetBool(tmId, "Droppod", false),
						UseTransportOrigin = GetBool(tmId, "UseTransportOrigin", false),
						Whiner = GetBool(tmId, "Whiner", false),
						Autocreate = GetBool(tmId, "Autocreate", false),
						Prebuilt = GetBool(tmId, "Prebuilt", false),
						Reinforce = GetBool(tmId, "Reinforce", false),
						OnTransOnly = GetBool(tmId, "OnTransOnly", false),
						Aggressive = GetBool(tmId, "Aggressive", false),
						OnlyTargetHouseEnemy = GetBool(tmId, "OnlyTargetHouseEnemy", false),
						Recruiter = GetBool(tmId, "Recruiter", false),
						AreTeamMembersRecruitable = GetBool(tmId, "AreTeamMembersRecruitable", false),
						Max = GetInt(tmId, "Max", 5),
						Priority = GetInt(tmId, "Priority", 5)
					};
					if (tm.TagId.Equals("None", StringComparison.OrdinalIgnoreCase) || tm.TagId == "<none>")
						tm.TagId = "";

					data.TeamTypes[tmId] = tm;
				}
			}

			var aiEnable = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
			if (sections.TryGetValue("AITriggerTypesEnable", out var aieList))
			{
				foreach (var (k, v) in aieList)
					aiEnable[k] = v.Equals("yes", StringComparison.OrdinalIgnoreCase) || v == "1";
			}

			if (sections.TryGetValue("AITriggerTypes", out var aiList))
			{
				foreach (var (k, v) in aiList)
				{
					var p = v.Split(',');
					if (p.Length < 18)
						continue;

					int.TryParse(p[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var tech);
					int.TryParse(p[4].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var condType);
					var compHex = p[6].Trim();
					var compCount = 1;
					var compOp = 3; // >=
					if (compHex.Length >= 16)
					{
						compCount = ParseLittleEndianInt32Hex(compHex.Substring(0, 8));
						compOp = ParseLittleEndianInt32Hex(compHex.Substring(8, 8));
					}

					float.TryParse(p[7].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var w);
					float.TryParse(p[8].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var minW);
					float.TryParse(p[9].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var maxW);
					int.TryParse(p[13].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var aiSide);

					var team2 = p[14].Trim();
					if (team2.Equals("<none>", StringComparison.OrdinalIgnoreCase))
						team2 = "";

					var condObj = p[5].Trim();
					if (condObj.Equals("<none>", StringComparison.OrdinalIgnoreCase))
						condObj = "";

					data.AITriggers.Add(new CampaignAITriggerData
					{
						Id = k,
						Name = p[0].Trim(),
						Team1Id = p[1].Trim(),
						OwnerHouse = p[2].Trim(),
						TechLevel = tech,
						ConditionType = condType,
						ConditionObject = NormalizeActorType(condObj),
						ComparatorCount = compCount,
						ComparatorOp = compOp,
						Weight = w,
						MinWeight = minW,
						MaxWeight = maxW,
						Side = aiSide,
						Team2Id = team2,
						Easy = p[15].Trim() == "1",
						Normal = p[16].Trim() == "1",
						Hard = p[17].Trim() == "1",
						Enabled = !aiEnable.TryGetValue(k, out var en) || en
					});
				}
			}

			LoadDeduplicatedIndexedTable(sections, "BuildingTypesTable", data.BuildingTypeByIndex, normalize: true);
			LoadDeduplicatedIndexedTable(sections, "VehicleTypesTable", data.VehicleTypeByIndex, normalize: true);
			LoadDeduplicatedIndexedTable(sections, "InfantryTypesTable", data.InfantryTypeByIndex, normalize: true);
			LoadDeduplicatedIndexedTable(sections, "AircraftTypesTable", data.AircraftTypeByIndex, normalize: true);
			LoadDeduplicatedIndexedTable(sections, "AnimationsTable", data.AnimationByIndex, normalize: false);
			LoadIndexedTable(sections, "ThemesTable", data.ThemeByIndex, normalize: false);
			LoadDeduplicatedIndexedTable(sections, "WeaponsTable", data.WeaponByIndex, normalize: false);
			LoadDeduplicatedIndexedTable(sections, "SuperWeaponTypesTable", data.SuperWeaponByIndex, normalize: false);
			LoadDeduplicatedIndexedTable(sections, "ParticleSystemsTable", data.ParticleSystemByIndex, normalize: false);
			LoadIndexedTable(sections, "SoundIndexTable", data.SoundKeyByIndex, normalize: false);

			if (sections.TryGetValue("CsfStrings", out var csfList))
			{
				foreach (var (k, v) in csfList)
					data.CsfStrings[k] = v.Replace("\\n", "\n");
			}

			if (sections.TryGetValue("EvaAudio", out var evaList))
			{
				foreach (var (k, v) in evaList)
				{
					var p = v.Split(',');
					if (p.Length >= 1 && !string.IsNullOrWhiteSpace(p[0]))
						data.EvaAlliedWav[k] = p[0].Trim();
					if (p.Length >= 2 && !string.IsNullOrWhiteSpace(p[1]))
						data.EvaSovietWav[k] = p[1].Trim();
					if (p.Length >= 3 && !string.IsNullOrWhiteSpace(p[2]))
						data.EvaYuriWav[k] = p[2].Trim();
				}
			}

			if (sections.TryGetValue("SoundAudio", out var sndList))
			{
				foreach (var (k, v) in sndList)
				{
					// Format: files(space-separated)|flags|volume
					var p = v.Split('|');
					var files = p[0].Split(' ', StringSplitOptions.RemoveEmptyEntries)
						.Select(f => f.TrimStart('$'))
						.ToArray();
					var flags = p.Length > 1 ? p[1] : "";
					var vol = 100;
					if (p.Length > 2)
						int.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out vol);

					data.Sounds[k] = new CampaignSoundEntry
					{
						Key = k,
						Files = files,
						IsLoop = flags.Contains("loop", StringComparison.OrdinalIgnoreCase),
						IsAmbient = flags.Contains("ambient", StringComparison.OrdinalIgnoreCase),
						Volume = vol
					};
				}
			}

			if (sections.TryGetValue("PlacedActorTags", out var patList))
			{
				foreach (var (k, v) in patList)
					data.PlacedActorTags[k] = v;
			}

			if (sections.TryGetValue("PlacedActorMissions", out var pamList))
			{
				foreach (var (k, v) in pamList)
					data.PlacedActorMissions[k] = v;
			}

			if (sections.TryGetValue("PlacedActorVeterancy", out var pavList))
			{
				foreach (var (k, v) in pavList)
				{
					if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var lv) && lv > 0)
						data.PlacedActorVeterancy[k] = lv;
				}
			}

			if (sections.TryGetValue("ObjectTechLevels", out var otlList))
			{
				foreach (var (k, v) in otlList)
				{
					var norm = NormalizeActorType(k);
					if (!string.IsNullOrEmpty(norm) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var tl))
						data.ObjectTechLevels[norm] = tl;
				}
			}

			return data;
		}

		static void LoadDeduplicatedIndexedTable(
			Dictionary<string, List<(string Key, string Value)>> sections,
			string sectionName,
			Dictionary<int, string> target,
			bool normalize)
		{
			if (!sections.TryGetValue(sectionName, out var list))
				return;

			// Match RA2/YR Find_Or_Allocate: duplicate raw type names in rules*.ini
			// (e.g. NAPSYA in BuildingTypes; GAWEAP_1/TWLT100 in Animations) reuse the earlier index rather than shifting later entries.
			// Deduplicate on the raw INI name BEFORE actor alias normalization so distinct rulesmd.ini slots
			// (e.g. CATIME vs CATIME01, CAURB01 vs CAURB03) preserve exact runtime indices (314, 355, 369, 402..407).
			var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			var nextIdx = 0;
			foreach (var (_, _, v) in list
				.Select(kv => (Ok: int.TryParse(kv.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i), Idx: i, Val: kv.Value))
				.Where(x => x.Ok)
				.OrderBy(x => x.Idx))
			{
				var rawName = v.Trim();
				if (string.IsNullOrEmpty(rawName) || !seen.Add(rawName))
					continue;

				var name = normalize ? NormalizeActorType(rawName) : rawName;
				if (string.IsNullOrEmpty(name))
					continue;

				target[nextIdx++] = name;
			}
		}

		static void LoadIndexedTable(
			Dictionary<string, List<(string Key, string Value)>> sections,
			string sectionName,
			Dictionary<int, string> target,
			bool normalize)
		{
			if (!sections.TryGetValue(sectionName, out var list))
				return;

			foreach (var (k, v) in list)
			{
				if (int.TryParse(k, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx))
					target[idx] = normalize ? NormalizeActorType(v) : v.Trim();
			}
		}

		static int ParseLittleEndianInt32Hex(string hex8)
		{
			if (hex8.Length != 8)
				return 0;

			var b0 = Convert.ToInt32(hex8.Substring(0, 2), 16);
			var b1 = Convert.ToInt32(hex8.Substring(2, 2), 16);
			var b2 = Convert.ToInt32(hex8.Substring(4, 2), 16);
			var b3 = Convert.ToInt32(hex8.Substring(6, 2), 16);
			return b0 | (b1 << 8) | (b2 << 16) | (b3 << 24);
		}
	}
}
