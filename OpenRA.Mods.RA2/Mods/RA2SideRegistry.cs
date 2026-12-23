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
using System.Text;
using OpenRA.Primitives;

namespace OpenRA.Mods.RA2.Mods
{
	public sealed class RA2SideDefinition
	{
		public string Id { get; set; } = "";
		public string IniName { get; set; } = "";
		public int Index { get; set; }
		public string SidebarSuffix { get; set; } = "allies";
		public string FallbackSuffix { get; set; } = "allies";
		public string BaseUnit { get; set; } = "";
		public string BaseConstructionYard { get; set; } = "";
		public int AIBasePlanningSide { get; set; } = -1;
		public Color TooltipColor { get; set; } = Color.FromArgb(160, 208, 248);
		public int ClockColorRgb565 { get; set; } = 0x45BF;
		public int HoverColorRgb565 { get; set; } = 0xA69F;
		public Color LoadScreenTextColor { get; set; } = Color.FromArgb(0, 50, 255);
		public List<string> Countries { get; } = new();
		public List<string> StartingTanks { get; } = new();
		public List<string> StartingInfantry { get; } = new();
		public bool IsBuiltIn { get; set; }
	}

	public sealed class RA2CountryDefinition
	{
		public string IniName { get; set; } = "";
		public string InternalName { get; set; } = "";
		public string DisplayName { get; set; } = "";
		public string Description { get; set; } = "";
		public string SideId { get; set; } = "";
		public string ParentCountry { get; set; } = "";
		public string Suffix { get; set; } = "";
		public string BaseUnit { get; set; } = "";
		public bool Multiplay { get; set; } = true;
		public bool MultiplayPassive { get; set; }
		public string SidebarSuffix { get; set; } = "";
		public string FlagImage { get; set; } = "";
		public string LoadScreenImage { get; set; } = "";
		public string LoadScreenPalette { get; set; } = "";
		public string LoadScreenTitleKey { get; set; } = "";
		public string LoadScreenBriefKey { get; set; } = "";
		public int AIBasePlanningSide { get; set; } = -1;
		public bool IsBuiltIn { get; set; }
	}

	public sealed class RA2CompiledFactionData
	{
		public List<RA2SideDefinition> Sides { get; } = new();
		public List<RA2CountryDefinition> Countries { get; } = new();
		public Dictionary<string, int> ActorAIBasePlanningSide { get; } = new(StringComparer.OrdinalIgnoreCase);

		public byte[] SerializeToBytes()
		{
			if (Sides.Count == 0 && Countries.Count == 0 && ActorAIBasePlanningSide.Count == 0)
				return Array.Empty<byte>();

			var root = new List<MiniYamlNode>();

			var sideNodes = new List<MiniYamlNode>();
			foreach (var s in Sides)
			{
				var fields = new List<MiniYamlNode>
				{
					new("IniName", s.IniName ?? s.Id),
					new("Index", s.Index.ToString(CultureInfo.InvariantCulture)),
					new("SidebarSuffix", s.SidebarSuffix ?? "allies"),
					new("FallbackSuffix", s.FallbackSuffix ?? "allies"),
					new("BaseUnit", s.BaseUnit ?? ""),
					new("BaseConstructionYard", s.BaseConstructionYard ?? ""),
					new("AIBasePlanningSide", s.AIBasePlanningSide.ToString(CultureInfo.InvariantCulture)),
					new("TooltipColor", ColorToHex(s.TooltipColor)),
					new("ClockColorRgb565", s.ClockColorRgb565.ToString("X4", CultureInfo.InvariantCulture)),
					new("HoverColorRgb565", s.HoverColorRgb565.ToString("X4", CultureInfo.InvariantCulture)),
					new("LoadScreenTextColor", ColorToHex(s.LoadScreenTextColor)),
					new("IsBuiltIn", s.IsBuiltIn ? "true" : "false")
				};
				if (s.Countries.Count > 0)
					fields.Add(new MiniYamlNode("Countries", string.Join(", ", s.Countries)));
				if (s.StartingTanks.Count > 0)
					fields.Add(new MiniYamlNode("StartingTanks", string.Join(", ", s.StartingTanks)));
				if (s.StartingInfantry.Count > 0)
					fields.Add(new MiniYamlNode("StartingInfantry", string.Join(", ", s.StartingInfantry)));

				sideNodes.Add(new MiniYamlNode(s.Id, new MiniYaml("", fields)));
			}

			if (sideNodes.Count > 0)
				root.Add(new MiniYamlNode("Sides", new MiniYaml("", sideNodes)));

			var countryNodes = new List<MiniYamlNode>();
			foreach (var c in Countries)
			{
				var fields = new List<MiniYamlNode>
				{
					new("IniName", c.IniName ?? c.InternalName),
					new("DisplayName", c.DisplayName ?? c.IniName ?? c.InternalName),
					new("Description", (c.Description ?? "").Replace("\r", " ").Replace("\n", "\\n")),
					new("SideId", c.SideId ?? ""),
					new("ParentCountry", c.ParentCountry ?? ""),
					new("Suffix", c.Suffix ?? ""),
					new("BaseUnit", c.BaseUnit ?? ""),
					new("Multiplay", c.Multiplay ? "true" : "false"),
					new("MultiplayPassive", c.MultiplayPassive ? "true" : "false"),
					new("SidebarSuffix", c.SidebarSuffix ?? ""),
					new("FlagImage", c.FlagImage ?? ""),
					new("LoadScreenImage", c.LoadScreenImage ?? ""),
					new("LoadScreenPalette", c.LoadScreenPalette ?? ""),
					new("LoadScreenTitleKey", c.LoadScreenTitleKey ?? ""),
					new("LoadScreenBriefKey", c.LoadScreenBriefKey ?? ""),
					new("AIBasePlanningSide", c.AIBasePlanningSide.ToString(CultureInfo.InvariantCulture)),
					new("IsBuiltIn", c.IsBuiltIn ? "true" : "false")
				};
				countryNodes.Add(new MiniYamlNode(c.InternalName, new MiniYaml("", fields)));
			}

			if (countryNodes.Count > 0)
				root.Add(new MiniYamlNode("Countries", new MiniYaml("", countryNodes)));

			if (ActorAIBasePlanningSide.Count > 0)
			{
				var aiNodes = ActorAIBasePlanningSide
					.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
					.Select(kv => new MiniYamlNode(kv.Key, kv.Value.ToString(CultureInfo.InvariantCulture)))
					.ToList();
				root.Add(new MiniYamlNode("ActorAIBasePlanningSide", new MiniYaml("", aiNodes)));
			}

			return new UTF8Encoding(false).GetBytes(root.WriteToString());
		}

		public static RA2CompiledFactionData DeserializeFromBytes(byte[] bytes)
		{
			var data = new RA2CompiledFactionData();
			if (bytes == null || bytes.Length == 0)
				return data;

			var text = Encoding.UTF8.GetString(bytes);
			var nodes = MiniYaml.FromString(text, "ra2-compiled-mod-factions.yaml");
			foreach (var section in nodes)
			{
				if (section.Key.Equals("Sides", StringComparison.OrdinalIgnoreCase))
				{
					foreach (var sideNode in section.Value.Nodes)
					{
						var map = sideNode.Value.ToDictionary(n => n.Value);
						var s = new RA2SideDefinition
						{
							Id = sideNode.Key,
							IniName = GetString(map, "IniName", sideNode.Key),
							Index = GetInt(map, "Index", 0),
							SidebarSuffix = GetString(map, "SidebarSuffix", "allies"),
							FallbackSuffix = GetString(map, "FallbackSuffix", "allies"),
							BaseUnit = GetString(map, "BaseUnit", ""),
							BaseConstructionYard = GetString(map, "BaseConstructionYard", ""),
							AIBasePlanningSide = GetInt(map, "AIBasePlanningSide", -1),
							TooltipColor = ParseHexColor(GetString(map, "TooltipColor", "A0D0F8"), Color.FromArgb(160, 208, 248)),
							ClockColorRgb565 = ParseHexInt(GetString(map, "ClockColorRgb565", "45BF"), 0x45BF),
							HoverColorRgb565 = ParseHexInt(GetString(map, "HoverColorRgb565", "A69F"), 0xA69F),
							LoadScreenTextColor = ParseHexColor(GetString(map, "LoadScreenTextColor", "0032FF"), Color.FromArgb(0, 50, 255)),
							IsBuiltIn = GetBool(map, "IsBuiltIn", false)
						};
						AddCsv(s.Countries, GetString(map, "Countries", ""));
						AddCsv(s.StartingTanks, GetString(map, "StartingTanks", ""));
						AddCsv(s.StartingInfantry, GetString(map, "StartingInfantry", ""));
						data.Sides.Add(s);
					}
				}
				else if (section.Key.Equals("Countries", StringComparison.OrdinalIgnoreCase))
				{
					foreach (var countryNode in section.Value.Nodes)
					{
						var map = countryNode.Value.ToDictionary(n => n.Value);
						data.Countries.Add(new RA2CountryDefinition
						{
							InternalName = countryNode.Key,
							IniName = GetString(map, "IniName", countryNode.Key),
							DisplayName = GetString(map, "DisplayName", countryNode.Key),
							Description = GetString(map, "Description", ""),
							SideId = GetString(map, "SideId", ""),
							ParentCountry = GetString(map, "ParentCountry", ""),
							Suffix = GetString(map, "Suffix", ""),
							BaseUnit = GetString(map, "BaseUnit", ""),
							Multiplay = GetBool(map, "Multiplay", true),
							MultiplayPassive = GetBool(map, "MultiplayPassive", false),
							SidebarSuffix = GetString(map, "SidebarSuffix", ""),
							FlagImage = GetString(map, "FlagImage", ""),
							LoadScreenImage = GetString(map, "LoadScreenImage", ""),
							LoadScreenPalette = GetString(map, "LoadScreenPalette", ""),
							LoadScreenTitleKey = GetString(map, "LoadScreenTitleKey", ""),
							LoadScreenBriefKey = GetString(map, "LoadScreenBriefKey", ""),
							AIBasePlanningSide = GetInt(map, "AIBasePlanningSide", -1),
							IsBuiltIn = GetBool(map, "IsBuiltIn", false)
						});
					}
				}
				else if (section.Key.Equals("ActorAIBasePlanningSide", StringComparison.OrdinalIgnoreCase))
				{
					foreach (var n in section.Value.Nodes)
					{
						if (int.TryParse(n.Value.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sideIdx))
							data.ActorAIBasePlanningSide[n.Key] = sideIdx;
					}
				}
			}

			return data;
		}

		static string ColorToHex(Color c) => $"{c.R:X2}{c.G:X2}{c.B:X2}";

		static Color ParseHexColor(string hex, Color fallback)
		{
			return !string.IsNullOrWhiteSpace(hex) && Color.TryParse(hex.Trim(), out var c) ? c : fallback;
		}

		static int ParseHexInt(string hex, int fallback)
		{
			return !string.IsNullOrWhiteSpace(hex) && int.TryParse(hex.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)
				? v : fallback;
		}

		static string GetString(Dictionary<string, string> map, string key, string fallback)
		{
			return map.TryGetValue(key, out var v) && v != null ? v : fallback;
		}

		static int GetInt(Dictionary<string, string> map, string key, int fallback)
		{
			return map.TryGetValue(key, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : fallback;
		}

		static bool GetBool(Dictionary<string, string> map, string key, bool fallback)
		{
			if (!map.TryGetValue(key, out var v) || string.IsNullOrWhiteSpace(v))
				return fallback;
			return v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("yes", StringComparison.OrdinalIgnoreCase) || v == "1";
		}

		static void AddCsv(List<string> target, string csv)
		{
			if (string.IsNullOrWhiteSpace(csv))
				return;

			foreach (var item in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
				if (!target.Contains(item, StringComparer.OrdinalIgnoreCase))
					target.Add(item);
		}
	}

	/// <summary>
	/// Dynamic registry of RA2/YR/Ares/Mental Omega sides, countries, sidebar themes, load-screen metadata,
	/// and starting unit definitions. Always preserves exact vanilla Allies/Soviets/Yuri behavior while
	/// supporting 4+ arbitrary sides (e.g. Foehn Revolt) and unlimited subfactions without code edits.
	/// </summary>
	public static class RA2SideRegistry
	{
		// Vibrant deterministic theme palette for 4th+ custom sides when a mod doesn't specify explicit theme colors.
		static readonly (Color Tooltip, int Clock565, int Hover565, Color LoadText, string FallbackSuffix)[] CustomSideThemes =
		{
			(Color.FromArgb(120, 245, 220), 0x3F3B, 0x7FF7, Color.FromArgb(70, 225, 200), "allies"),  // Side 3 (e.g. Foehn cyan/teal)
			(Color.FromArgb(255, 192, 110), 0xFD68, 0xFEC0, Color.FromArgb(255, 160, 40), "soviets"), // Side 4 (amber/gold)
			(Color.FromArgb(150, 255, 140), 0x4FE8, 0x8FF0, Color.FromArgb(80, 220, 80), "yuri"),     // Side 5 (emerald)
			(Color.FromArgb(255, 160, 210), 0xFA9A, 0xFCBD, Color.FromArgb(240, 110, 180), "allies")  // Side 6+ (magenta)
		};

		static readonly Dictionary<string, RA2SideDefinition> SidesById = new(StringComparer.OrdinalIgnoreCase);
		static readonly Dictionary<string, RA2SideDefinition> SidesByIniName = new(StringComparer.OrdinalIgnoreCase);
		static readonly Dictionary<string, RA2CountryDefinition> CountriesByInternalName = new(StringComparer.OrdinalIgnoreCase);
		static readonly Dictionary<string, RA2CountryDefinition> CountriesByIniName = new(StringComparer.OrdinalIgnoreCase);
		static readonly Dictionary<string, int> ActorAIBasePlanningSide = new(StringComparer.OrdinalIgnoreCase);

		static RA2SideRegistry()
		{
			Reset();
		}

		public static bool HasDynamicSides => SidesById.Values.Any(s => !s.IsBuiltIn);
		public static IReadOnlyCollection<RA2SideDefinition> AllSides => SidesById.Values;
		public static IReadOnlyCollection<RA2CountryDefinition> AllCountries => CountriesByInternalName.Values;

		public static void Reset()
		{
			SidesById.Clear();
			SidesByIniName.Clear();
			CountriesByInternalName.Clear();
			CountriesByIniName.Clear();
			ActorAIBasePlanningSide.Clear();

			RegisterBuiltInDefaults();
		}

		static void RegisterBuiltInDefaults()
		{
			var allies = new RA2SideDefinition
			{
				Id = "Allies",
				IniName = "GDI",
				Index = 0,
				SidebarSuffix = "allies",
				FallbackSuffix = "allies",
				BaseUnit = "amcv",
				BaseConstructionYard = "gacnst",
				AIBasePlanningSide = 0,
				TooltipColor = Color.FromArgb(160, 208, 248),
				ClockColorRgb565 = 0x45BF,
				HoverColorRgb565 = 0xA69F,
				LoadScreenTextColor = Color.FromArgb(0, 50, 255),
				IsBuiltIn = true
			};
			allies.Countries.AddRange(new[] { "america", "germany", "england", "france", "korea" });
			allies.StartingTanks.Add("mtnk");
			allies.StartingInfantry.Add("e1");
			AddSideInternal(allies);

			var soviets = new RA2SideDefinition
			{
				Id = "Soviets",
				IniName = "Nod",
				Index = 1,
				SidebarSuffix = "soviets",
				FallbackSuffix = "soviets",
				BaseUnit = "smcv",
				BaseConstructionYard = "nacnst",
				AIBasePlanningSide = 1,
				TooltipColor = Color.FromArgb(255, 255, 0),
				ClockColorRgb565 = 0xFF0E,
				HoverColorRgb565 = 0xFFE0,
				LoadScreenTextColor = Color.FromArgb(255, 20, 0),
				IsBuiltIn = true
			};
			soviets.Countries.AddRange(new[] { "cuba", "libya", "iraq", "russia" });
			soviets.StartingTanks.Add("htnk");
			soviets.StartingInfantry.Add("e2");
			AddSideInternal(soviets);

			var yuri = new RA2SideDefinition
			{
				Id = "Yuri",
				IniName = "ThirdSide",
				Index = 2,
				SidebarSuffix = "yuri",
				FallbackSuffix = "yuri",
				BaseUnit = "pcv",
				BaseConstructionYard = "yacnst",
				AIBasePlanningSide = 2,
				TooltipColor = Color.FromArgb(224, 176, 255),
				ClockColorRgb565 = 0xC9BF,
				HoverColorRgb565 = 0xFFE0,
				LoadScreenTextColor = Color.FromArgb(215, 130, 255),
				IsBuiltIn = true
			};
			yuri.Countries.Add("yuri");
			yuri.StartingTanks.Add("ltnk");
			yuri.StartingInfantry.Add("init");
			AddSideInternal(yuri);

			var builtInCountries = new[]
			{
				("Americans", "america", "America", "Allies", "Allied", "ustates", "mpls.pal", "Para", "USA"),
				("Germans", "germany", "Germany", "Allies", "Allied", "germany", "mpls.pal", "TNKD", "Germans"),
				("British", "england", "England", "Allies", "Allied", "ukingdom", "mpls.pal", "SNIPE", "British"),
				("French", "france", "France", "Allies", "Allied", "france", "mpls.pal", "GTGCAN", "French"),
				("Alliance", "korea", "Korea", "Allies", "Allied", "korea", "mpls.pal", "BEAGLE", "Korea"),
				("Confederation", "cuba", "Cuba", "Soviets", "Soviet", "cuba", "mpls.pal", "TERROR", "Cuba"),
				("Africans", "libya", "Libya", "Soviets", "Soviet", "libya", "mpls.pal", "DTRUCK", "Lybia"),
				("Arabs", "iraq", "Iraq", "Soviets", "Soviet", "iraq", "mpls.pal", "DESO", "Iraq"),
				("Russians", "russia", "Russia", "Soviets", "Soviet", "russia", "mpls.pal", "TTNK", "Russia"),
				("YuriCountry", "yuri", "Yuri", "Yuri", "Yuri", "yuri", "mpyls.pal", "YURIPR", "YuriCountry")
			};

			foreach (var (ini, internalName, display, sideId, suffix, lsImg, lsPal, titleKey, briefKey) in builtInCountries)
			{
				AddCountryInternal(new RA2CountryDefinition
				{
					IniName = ini,
					InternalName = internalName,
					DisplayName = display,
					SideId = sideId,
					Suffix = suffix,
					SidebarSuffix = sideId.ToLowerInvariant(),
					FlagImage = internalName,
					LoadScreenImage = lsImg,
					LoadScreenPalette = lsPal,
					LoadScreenTitleKey = titleKey,
					LoadScreenBriefKey = briefKey,
					IsBuiltIn = true
				});
			}
		}

		public static void RegisterCompiledFactions(RA2CompiledFactionData data)
		{
			Reset();
			if (data == null)
				return;

			foreach (var side in data.Sides)
				AddSideInternal(side);

			foreach (var country in data.Countries)
				AddCountryInternal(country);

			foreach (var kv in data.ActorAIBasePlanningSide)
				ActorAIBasePlanningSide[kv.Key] = kv.Value;
		}

		static void AddSideInternal(RA2SideDefinition side)
		{
			if (side == null || string.IsNullOrWhiteSpace(side.Id))
				return;

			SidesById[side.Id] = side;
			if (!string.IsNullOrWhiteSpace(side.IniName))
				SidesByIniName[side.IniName] = side;
		}

		static void AddCountryInternal(RA2CountryDefinition country)
		{
			if (country == null || string.IsNullOrWhiteSpace(country.InternalName))
				return;

			CountriesByInternalName[country.InternalName] = country;
			if (!string.IsNullOrWhiteSpace(country.IniName))
				CountriesByIniName[country.IniName] = country;
		}

		public static (Color Tooltip, int Clock565, int Hover565, Color LoadText, string FallbackSuffix) GetDefaultThemeForSideIndex(int sideIndex)
		{
			return sideIndex switch
			{
				0 => (Color.FromArgb(160, 208, 248), 0x45BF, 0xA69F, Color.FromArgb(0, 50, 255), "allies"),
				1 => (Color.FromArgb(255, 255, 0), 0xFF0E, 0xFFE0, Color.FromArgb(255, 20, 0), "soviets"),
				2 => (Color.FromArgb(224, 176, 255), 0xC9BF, 0xFFE0, Color.FromArgb(215, 130, 255), "yuri"),
				_ => CustomSideThemes[Math.Abs(sideIndex - 3) % CustomSideThemes.Length]
			};
		}

		public static string NormalizeSideName(string rawSide)
		{
			if (string.IsNullOrWhiteSpace(rawSide))
				return "Allies";

			var trimmed = rawSide.Trim();
			if (trimmed.Equals("GDI", StringComparison.OrdinalIgnoreCase)
				|| trimmed.Equals("Allies", StringComparison.OrdinalIgnoreCase)
				|| trimmed.Equals("Allied", StringComparison.OrdinalIgnoreCase))
				return "Allies";

			if (trimmed.Equals("Nod", StringComparison.OrdinalIgnoreCase)
				|| trimmed.Equals("Soviets", StringComparison.OrdinalIgnoreCase)
				|| trimmed.Equals("Soviet", StringComparison.OrdinalIgnoreCase))
				return "Soviets";

			if (trimmed.Equals("ThirdSide", StringComparison.OrdinalIgnoreCase)
				|| trimmed.Equals("Yuri", StringComparison.OrdinalIgnoreCase)
				|| trimmed.Equals("YuriCountry", StringComparison.OrdinalIgnoreCase))
				return "Yuri";

			return trimmed;
		}

		public static string NormalizeCountryInternalName(string rawCountry)
		{
			if (string.IsNullOrWhiteSpace(rawCountry))
				return "";

			var trimmed = rawCountry.Trim();
			if (CountriesByIniName.TryGetValue(trimmed, out var byIni))
				return byIni.InternalName;
			if (CountriesByInternalName.TryGetValue(trimmed, out var byInt))
				return byInt.InternalName;

			// Common RA2/YR aliases
			return trimmed.ToLowerInvariant() switch
			{
				"americans" or "america" or "usa" => "america",
				"british" or "england" or "greatbritain" => "england",
				"french" or "france" => "france",
				"germans" or "germany" => "germany",
				"alliance" or "korea" => "korea",
				"confederation" or "cuba" => "cuba",
				"africans" or "libya" => "libya",
				"arabs" or "iraq" => "iraq",
				"russians" or "russia" => "russia",
				"yuricountry" or "yuri" => "yuri",
				_ => SanitizeIdentifier(trimmed)
			};
		}

		public static string SanitizeIdentifier(string raw)
		{
			if (string.IsNullOrWhiteSpace(raw))
				return "";

			var sb = new StringBuilder(raw.Length);
			foreach (var ch in raw.Trim())
			{
				if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '-')
					sb.Append(char.ToLowerInvariant(ch));
			}

			return sb.ToString();
		}

		public static bool TryGetSide(string sideIdOrIniName, out RA2SideDefinition side)
		{
			side = null;
			if (string.IsNullOrWhiteSpace(sideIdOrIniName))
				return false;

			var key = sideIdOrIniName.Trim();
			if (SidesById.TryGetValue(key, out side))
				return true;
			if (SidesByIniName.TryGetValue(key, out side))
				return true;

			var norm = NormalizeSideName(key);
			return SidesById.TryGetValue(norm, out side);
		}

		public static bool TryGetCountry(string internalOrIniName, out RA2CountryDefinition country)
		{
			country = null;
			if (string.IsNullOrWhiteSpace(internalOrIniName))
				return false;

			var key = internalOrIniName.Trim();
			return CountriesByInternalName.TryGetValue(key, out country)
				|| CountriesByIniName.TryGetValue(key, out country);
		}

		public static int GetSideIndex(string sideId)
		{
			if (TryGetSide(sideId, out var side))
				return side.Index;

			return 0;
		}

		public static string GetSidebarSuffix(string factionInternalName, string sideId = null)
		{
			if (TryGetCountry(factionInternalName, out var country))
			{
				if (!string.IsNullOrWhiteSpace(country.SidebarSuffix))
					return country.SidebarSuffix;

				if (TryGetSide(country.SideId, out var countrySide) && !string.IsNullOrWhiteSpace(countrySide.SidebarSuffix))
					return countrySide.SidebarSuffix;
			}

			if (!string.IsNullOrWhiteSpace(sideId) && TryGetSide(sideId, out var side) && !string.IsNullOrWhiteSpace(side.SidebarSuffix))
				return side.SidebarSuffix;

			return "allies";
		}

		public static string GetSidebarFallbackSuffix(string factionInternalName, string sideId = null)
		{
			if (TryGetCountry(factionInternalName, out var country) && TryGetSide(country.SideId, out var cSide))
				return string.IsNullOrWhiteSpace(cSide.FallbackSuffix) ? "allies" : cSide.FallbackSuffix;

			if (!string.IsNullOrWhiteSpace(sideId) && TryGetSide(sideId, out var side))
				return string.IsNullOrWhiteSpace(side.FallbackSuffix) ? "allies" : side.FallbackSuffix;

			return "allies";
		}

		public static Color GetTooltipColor(string sideId)
		{
			return TryGetSide(sideId, out var side) ? side.TooltipColor : Color.FromArgb(160, 208, 248);
		}

		public static (int ClockRgb565, int HoverRgb565) GetProductionColors(string sideId)
		{
			if (TryGetSide(sideId, out var side))
				return (side.ClockColorRgb565, side.HoverColorRgb565);

			return (0x45BF, 0xA69F);
		}

		public static Color GetLoadScreenTextColor(string sideId)
		{
			return TryGetSide(sideId, out var side) ? side.LoadScreenTextColor : Color.FromArgb(0, 50, 255);
		}

		public static bool TryGetActorAIBasePlanningSide(string actorId, out int sideIndex)
		{
			sideIndex = -1;
			return !string.IsNullOrWhiteSpace(actorId) && ActorAIBasePlanningSide.TryGetValue(actorId, out sideIndex);
		}

		public static IEnumerable<string> GetUnholyExtraMcvs(string ownSide, bool hasYuriMcv, Ruleset rules = null)
		{
			var emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

			// Exact vanilla RA2/YR order first: Allies -> Soviets -> Yuri
			if (!string.Equals(ownSide, "Allies", StringComparison.OrdinalIgnoreCase) && emitted.Add("amcv"))
				yield return "amcv";
			if (!string.Equals(ownSide, "Soviets", StringComparison.OrdinalIgnoreCase) && emitted.Add("smcv"))
				yield return "smcv";
			if (hasYuriMcv && !string.Equals(ownSide, "Yuri", StringComparison.OrdinalIgnoreCase) && emitted.Add("pcv"))
				yield return "pcv";

			// Dynamic 4th+ sides from RA2SideRegistry
			foreach (var side in SidesById.Values.Where(s => !s.IsBuiltIn).OrderBy(s => s.Index))
			{
				if (string.Equals(side.Id, ownSide, StringComparison.OrdinalIgnoreCase))
					continue;

				var mcv = side.BaseUnit?.Trim().ToLowerInvariant();
				if (string.IsNullOrEmpty(mcv))
					continue;

				if (rules != null && !rules.Actors.ContainsKey(mcv))
					continue;

				if (emitted.Add(mcv))
					yield return mcv;
			}
		}

		public static (IReadOnlyList<string> Tanks, IReadOnlyList<string> Infantry) GetDynamicStartingUnits(string sideId)
		{
			if (TryGetSide(sideId, out var side) && !side.IsBuiltIn)
				return (side.StartingTanks, side.StartingInfantry);

			return (Array.Empty<string>(), Array.Empty<string>());
		}
	}
}
