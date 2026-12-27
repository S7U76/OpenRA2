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

namespace OpenRA.Mods.RA2.Mods
{
	public static partial class RA2IniModLoader
	{
		static readonly HashSet<string> BuiltInVanillaCountries = new(StringComparer.OrdinalIgnoreCase)
		{
			"america", "germany", "england", "france", "korea",
			"cuba", "libya", "iraq", "russia", "yuri"
		};

		static readonly HashSet<string> PassiveDefaultHouses = new(StringComparer.OrdinalIgnoreCase)
		{
			"Neutral", "Special", "Civilian"
		};

		sealed class FactionCompileContext
		{
			public Dictionary<string, RA2SideDefinition> SidesById { get; } = new(StringComparer.OrdinalIgnoreCase);
			public Dictionary<string, RA2SideDefinition> SidesByIniName { get; } = new(StringComparer.OrdinalIgnoreCase);
			public Dictionary<string, RA2CountryDefinition> CountriesByInternal { get; } = new(StringComparer.OrdinalIgnoreCase);
			public Dictionary<string, RA2CountryDefinition> CountriesByIniName { get; } = new(StringComparer.OrdinalIgnoreCase);
			public Dictionary<string, RA2SideDefinition> SideByConstructionYard { get; } = new(StringComparer.OrdinalIgnoreCase);
			public Dictionary<string, int> ActorAIBasePlanningSide { get; } = new(StringComparer.OrdinalIgnoreCase);
			public Dictionary<string, List<(string ActorId, int TechLevel)>> FallbackStartingTanks { get; } = new(StringComparer.OrdinalIgnoreCase);
			public Dictionary<string, List<(string ActorId, int TechLevel)>> FallbackStartingInfantry { get; } = new(StringComparer.OrdinalIgnoreCase);
			public Dictionary<string, string> GenericPrerequisites { get; } = new(StringComparer.OrdinalIgnoreCase);
			public Dictionary<string, List<string>> GenericPrerequisiteProviders { get; } = new(StringComparer.OrdinalIgnoreCase);
			public HashSet<string> AbsentVanillaCountries { get; } = new(StringComparer.OrdinalIgnoreCase);
			public bool HasExplicitSidesOrCountries { get; set; }
			public bool ReplacesVanillaCountries { get; set; }

			public bool TryGetSideByConstructionYard(string actorId, out RA2SideDefinition side)
			{
				side = null;
				return !string.IsNullOrWhiteSpace(actorId) && SideByConstructionYard.TryGetValue(actorId, out side);
			}

			public bool TryResolveSide(string token, out RA2SideDefinition side)
			{
				side = null;
				if (string.IsNullOrWhiteSpace(token))
					return false;

				var t = token.Trim();
				if (SidesById.TryGetValue(t, out side) || SidesByIniName.TryGetValue(t, out side))
					return true;

				var norm = RA2SideRegistry.NormalizeSideName(t);
				return SidesById.TryGetValue(norm, out side);
			}

			public bool TryResolveCountry(string token, out RA2CountryDefinition country)
			{
				country = null;
				if (string.IsNullOrWhiteSpace(token))
					return false;

				var t = token.Trim();
				if (CountriesByIniName.TryGetValue(t, out country) || CountriesByInternal.TryGetValue(t, out country))
					return true;

				if (OwnerFactionMap.TryGetValue(t, out var vanillaId) && CountriesByInternal.TryGetValue(vanillaId, out country))
					return true;

				var norm = RA2SideRegistry.SanitizeIdentifier(t);
				return CountriesByInternal.TryGetValue(norm, out country);
			}

			public RA2CompiledFactionData ToCompiledData()
			{
				var data = new RA2CompiledFactionData();
				foreach (var s in SidesById.Values.OrderBy(s => s.Index))
					data.Sides.Add(s);
				foreach (var c in CountriesByInternal.Values.OrderBy(c => c.SideId, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.InternalName, StringComparer.OrdinalIgnoreCase))
					data.Countries.Add(c);
				foreach (var kv in ActorAIBasePlanningSide)
					data.ActorAIBasePlanningSide[kv.Key] = kv.Value;
				return data;
			}
		}

		static FactionCompileContext ParseDynamicFactions(MprIniDocument mergedRules, RA2CsfStringTable strings, string baseModId)
		{
			var ctx = new FactionCompileContext();

			// Seed built-in vanilla sides & countries so Overlay mods referencing standard houses always resolve cleanly.
			var builtInSnapshot = new List<RA2SideDefinition>();
			var prevBuiltIns = new[]
			{
				("Allies", "GDI", 0, "allies", "amcv", "gacnst"),
				("Soviets", "Nod", 1, "soviets", "smcv", "nacnst"),
				("Yuri", "ThirdSide", 2, "yuri", "pcv", "yacnst")
			};

			foreach (var (id, ini, idx, suffix, mcv, cy) in prevBuiltIns)
			{
				var theme = RA2SideRegistry.GetDefaultThemeForSideIndex(idx);
				var s = new RA2SideDefinition
				{
					Id = id,
					IniName = ini,
					Index = idx,
					SidebarSuffix = suffix,
					FallbackSuffix = theme.FallbackSuffix,
					BaseUnit = mcv,
					BaseConstructionYard = cy,
					AIBasePlanningSide = idx,
					TooltipColor = theme.Tooltip,
					ClockColorRgb565 = theme.Clock565,
					HoverColorRgb565 = theme.Hover565,
					LoadScreenTextColor = theme.LoadText,
					IsBuiltIn = true
				};
				ctx.SidesById[id] = s;
				ctx.SidesByIniName[ini] = s;
				ctx.SideByConstructionYard[cy] = s;
				builtInSnapshot.Add(s);
			}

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
				var c = new RA2CountryDefinition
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
				};
				ctx.CountriesByInternal[internalName] = c;
				ctx.CountriesByIniName[ini] = c;
				if (ctx.SidesById.TryGetValue(sideId, out var side) && !side.Countries.Contains(internalName, StringComparer.OrdinalIgnoreCase))
					side.Countries.Add(internalName);
			}

			if (mergedRules == null || mergedRules.Sections.Count == 0)
				return ctx;

			var generalSec = mergedRules.GetSectionOrNull("General");
			var generalBaseUnits = (generalSec?.GetValueOrDefault("BaseUnit") ?? "")
				.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				.Select(u => MprMapMapper.NormalizeActorAlias(u).ToLowerInvariant())
				.ToList();

			var sidesSec = mergedRules.GetSectionOrNull("Sides");
			var countriesSec = mergedRules.GetSectionOrNull("Countries");
			ctx.HasExplicitSidesOrCountries = (sidesSec != null && sidesSec.Entries.Count > 0)
				|| (countriesSec != null && countriesSec.Entries.Count > 0);

			// Map country INI name -> side ID from [Sides]
			var countryToSideFromSidesSec = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			var nextSideIndex = 3;

			if (sidesSec != null)
			{
				foreach (var entry in sidesSec.Entries)
				{
					var rawSideKey = entry.Key?.Trim();
					if (string.IsNullOrWhiteSpace(rawSideKey))
						continue;

					var sideId = RA2SideRegistry.NormalizeSideName(rawSideKey);
					if (!ctx.SidesById.TryGetValue(sideId, out var sideDef))
					{
						var sideIdx = nextSideIndex++;
						var theme = RA2SideRegistry.GetDefaultThemeForSideIndex(sideIdx);
						sideDef = new RA2SideDefinition
						{
							Id = sideId,
							IniName = rawSideKey,
							Index = sideIdx,
							SidebarSuffix = RA2SideRegistry.SanitizeIdentifier(sideId),
							FallbackSuffix = theme.FallbackSuffix,
							AIBasePlanningSide = sideIdx,
							TooltipColor = theme.Tooltip,
							ClockColorRgb565 = theme.Clock565,
							HoverColorRgb565 = theme.Hover565,
							LoadScreenTextColor = theme.LoadText,
							IsBuiltIn = false
						};

						if (sideIdx < generalBaseUnits.Count && !string.IsNullOrWhiteSpace(generalBaseUnits[sideIdx]))
							sideDef.BaseUnit = generalBaseUnits[sideIdx];

						ctx.SidesById[sideId] = sideDef;
					}

					ctx.SidesByIniName[rawSideKey] = sideDef;

					// Optional [SideName] metadata section (Ares/custom mods)
					var sideMetaSec = mergedRules.GetSectionOrNull(rawSideKey) ?? mergedRules.GetSectionOrNull(sideId);
					if (sideMetaSec != null)
						ApplySideThemeOverrides(sideDef, sideMetaSec);

					var members = (entry.Value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
					foreach (var member in members)
					{
						if (PassiveDefaultHouses.Contains(member))
							continue;

						countryToSideFromSidesSec[member] = sideId;
					}
				}
			}

			// Collect all country INI names from [Countries] + [Sides]
			var orderedCountryNames = new List<string>();
			var seenCountryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

			if (countriesSec != null)
			{
				foreach (var entry in countriesSec.Entries)
				{
					var val = entry.Value?.Trim();
					if (!string.IsNullOrWhiteSpace(val) && seenCountryNames.Add(val))
						orderedCountryNames.Add(val);
				}
			}

			foreach (var member in countryToSideFromSidesSec.Keys)
			{
				if (seenCountryNames.Add(member))
					orderedCountryNames.Add(member);
			}

			// Parse each country section with ParentCountry= inheritance support
			string ResolveInheritedValue(string countryIniName, string key)
			{
				var current = countryIniName;
				for (var depth = 0; depth < 6 && !string.IsNullOrWhiteSpace(current); depth++)
				{
					var sec = mergedRules.GetSectionOrNull(current);
					if (sec == null)
						break;

					var val = sec.GetValueOrDefault(key);
					if (!string.IsNullOrWhiteSpace(val))
						return val.Trim();

					current = sec.GetValueOrDefault("ParentCountry")?.Trim();
				}

				return null;
			}

			var explicitPlayableInternalNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var countryIniName in orderedCountryNames)
			{
				var sec = mergedRules.GetSectionOrNull(countryIniName);
				var isPassive = PassiveDefaultHouses.Contains(countryIniName)
					|| IsYes(ResolveInheritedValue(countryIniName, "MultiplayPassive"));

				var multiplayRaw = ResolveInheritedValue(countryIniName, "Multiplay");
				var isMultiplay = !isPassive && (string.IsNullOrWhiteSpace(multiplayRaw) || IsYes(multiplayRaw));

				if (isPassive || !isMultiplay)
					continue;

				var parentCountry = sec?.GetValueOrDefault("ParentCountry")?.Trim() ?? "";
				var rawSide = countryToSideFromSidesSec.TryGetValue(countryIniName, out var sideFromList)
					? sideFromList
					: ResolveInheritedValue(countryIniName, "Side");

				if (string.IsNullOrWhiteSpace(rawSide))
				{
					// Infer side from built-in mapping if available
					if (ctx.CountriesByIniName.TryGetValue(countryIniName, out var existingBuiltIn))
						rawSide = existingBuiltIn.SideId;
					else
						rawSide = "Allies";
				}

				var sideId = RA2SideRegistry.NormalizeSideName(rawSide);
				if (!ctx.SidesById.TryGetValue(sideId, out var sideDef))
				{
					var sideIdx = nextSideIndex++;
					var theme = RA2SideRegistry.GetDefaultThemeForSideIndex(sideIdx);
					sideDef = new RA2SideDefinition
					{
						Id = sideId,
						IniName = rawSide.Trim(),
						Index = sideIdx,
						SidebarSuffix = RA2SideRegistry.SanitizeIdentifier(sideId),
						FallbackSuffix = theme.FallbackSuffix,
						AIBasePlanningSide = sideIdx,
						TooltipColor = theme.Tooltip,
						ClockColorRgb565 = theme.Clock565,
						HoverColorRgb565 = theme.Hover565,
						LoadScreenTextColor = theme.LoadText,
						IsBuiltIn = false
					};
					if (sideIdx < generalBaseUnits.Count && !string.IsNullOrWhiteSpace(generalBaseUnits[sideIdx]))
						sideDef.BaseUnit = generalBaseUnits[sideIdx];

					ctx.SidesById[sideId] = sideDef;
					ctx.SidesByIniName[rawSide.Trim()] = sideDef;
				}

				var internalName = OwnerFactionMap.TryGetValue(countryIniName, out var vanillaMapped)
					? vanillaMapped
					: RA2SideRegistry.SanitizeIdentifier(countryIniName);

				if (string.IsNullOrEmpty(internalName))
					continue;

				var uiNameKey = ResolveInheritedValue(countryIniName, "UIName") ?? $"Name:{countryIniName}";
				var fallbackDisplay = ResolveInheritedValue(countryIniName, "Name") ?? countryIniName;
				var displayName = strings != null ? strings.ResolveUiName(uiNameKey, fallbackDisplay) : fallbackDisplay;
				if (displayName.Equals(uiNameKey, StringComparison.OrdinalIgnoreCase) && uiNameKey.StartsWith("Name:", StringComparison.OrdinalIgnoreCase))
					displayName = fallbackDisplay;

				var briefKey = ResolveInheritedValue(countryIniName, "LoadScreenBrief") ?? $"LoadBrief:{countryIniName}";
				var desc = strings != null && strings.TryGetValue(briefKey, out var csfBrief) && !string.IsNullOrWhiteSpace(csfBrief)
					? csfBrief
					: $"{displayName}\n{sideId} Faction";

				var countryBaseUnit = ResolveInheritedValue(countryIniName, "BaseUnit");
				if (!string.IsNullOrWhiteSpace(countryBaseUnit))
				{
					var normMcv = MprMapMapper.NormalizeActorAlias(countryBaseUnit.Split(',')[0].Trim()).ToLowerInvariant();
					if (string.IsNullOrWhiteSpace(sideDef.BaseUnit))
						sideDef.BaseUnit = normMcv;
					countryBaseUnit = normMcv;
				}
				else
				{
					countryBaseUnit = sideDef.BaseUnit;
				}

				// Infer Construction Yard from BaseUnit's DeploysInto=
				if (!string.IsNullOrWhiteSpace(sideDef.BaseUnit) && string.IsNullOrWhiteSpace(sideDef.BaseConstructionYard))
				{
					var mcvSec = mergedRules.GetSectionOrNull(sideDef.BaseUnit);
					var deploysInto = mcvSec?.GetValueOrDefault("DeploysInto")?.Trim();
					if (!string.IsNullOrWhiteSpace(deploysInto))
					{
						var normCy = MprMapMapper.NormalizeActorAlias(deploysInto).ToLowerInvariant();
						sideDef.BaseConstructionYard = normCy;
						ctx.SideByConstructionYard[normCy] = sideDef;
					}
				}

				var suffix = ResolveInheritedValue(countryIniName, "Suffix") ?? sideDef.SidebarSuffix;
				var sidebarTheme = ResolveInheritedValue(countryIniName, "SidebarTheme")
					?? ResolveInheritedValue(countryIniName, "SidebarSuffix")
					?? sideDef.SidebarSuffix;
				var flagImage = ResolveInheritedValue(countryIniName, "File.Flag") ?? internalName;
				var lsImage = ResolveInheritedValue(countryIniName, "File.LoadScreen") ?? ResolveInheritedValue(countryIniName, "LoadScreen") ?? "";
				var lsPal = ResolveInheritedValue(countryIniName, "File.LoadScreenPAL") ?? "";
				var lsTitleKey = ResolveInheritedValue(countryIniName, "LoadScreenName") ?? countryIniName;
				var aiSide = ParseInt(ResolveInheritedValue(countryIniName, "AIBasePlanningSide"), sideDef.AIBasePlanningSide);

				if (ctx.CountriesByInternal.TryGetValue(internalName, out var countryDef))
				{
					// Update existing built-in country with any mod-specific overrides
					countryDef.IniName = countryIniName;
					countryDef.DisplayName = displayName;
					if (!string.IsNullOrWhiteSpace(desc) && !countryDef.IsBuiltIn)
						countryDef.Description = desc;
					countryDef.SideId = sideId;
					countryDef.ParentCountry = parentCountry;
					countryDef.Suffix = suffix;
					countryDef.BaseUnit = countryBaseUnit ?? "";
					countryDef.SidebarSuffix = sidebarTheme;
					countryDef.AIBasePlanningSide = aiSide;
					if (!string.IsNullOrWhiteSpace(lsImage))
						countryDef.LoadScreenImage = lsImage;
					if (!string.IsNullOrWhiteSpace(lsPal))
						countryDef.LoadScreenPalette = lsPal;
				}
				else
				{
					countryDef = new RA2CountryDefinition
					{
						IniName = countryIniName,
						InternalName = internalName,
						DisplayName = displayName,
						Description = desc,
						SideId = sideId,
						ParentCountry = parentCountry,
						Suffix = suffix,
						BaseUnit = countryBaseUnit ?? "",
						Multiplay = true,
						MultiplayPassive = false,
						SidebarSuffix = sidebarTheme,
						FlagImage = flagImage,
						LoadScreenImage = lsImage,
						LoadScreenPalette = lsPal,
						LoadScreenTitleKey = lsTitleKey,
						LoadScreenBriefKey = briefKey,
						AIBasePlanningSide = aiSide,
						IsBuiltIn = false
					};
					ctx.CountriesByInternal[internalName] = countryDef;
				}

				ctx.CountriesByIniName[countryIniName] = countryDef;
				explicitPlayableInternalNames.Add(internalName);
				if (!sideDef.Countries.Contains(internalName, StringComparer.OrdinalIgnoreCase))
					sideDef.Countries.Add(internalName);
			}

			// Detect full country-roster replacement mods (e.g. Mental Omega defining 12 completely new countries
			// with none of the vanilla 10 present): strip defunct vanilla countries so only playable mod countries appear!
			var presentVanillaCount = BuiltInVanillaCountries.Count(vc => explicitPlayableInternalNames.Contains(vc));
			if (countriesSec != null && explicitPlayableInternalNames.Count >= 6 && presentVanillaCount == 0)
			{
				ctx.ReplacesVanillaCountries = true;
				foreach (var vc in BuiltInVanillaCountries)
				{
					ctx.AbsentVanillaCountries.Add(vc);
					if (ctx.CountriesByInternal.TryGetValue(vc, out var defunct))
						defunct.Multiplay = false;
					foreach (var side in ctx.SidesById.Values)
						side.Countries.RemoveAll(c => c.Equals(vc, StringComparison.OrdinalIgnoreCase));
				}
			}

			// Second pass: ensure every side's BaseUnit / ConstructionYard is linked if BaseUnit was declared on a building or vehicle
			foreach (var side in ctx.SidesById.Values)
			{
				if (!string.IsNullOrWhiteSpace(side.BaseUnit) && string.IsNullOrWhiteSpace(side.BaseConstructionYard))
				{
					var mcvSec = mergedRules.GetSectionOrNull(side.BaseUnit);
					var deploysInto = mcvSec?.GetValueOrDefault("DeploysInto")?.Trim();
					if (!string.IsNullOrWhiteSpace(deploysInto))
					{
						var normCy = MprMapMapper.NormalizeActorAlias(deploysInto).ToLowerInvariant();
						side.BaseConstructionYard = normCy;
						ctx.SideByConstructionYard[normCy] = side;
					}
				}
			}

			return ctx;
		}

		static void ApplySideThemeOverrides(RA2SideDefinition side, MprIniSection sec)
		{
			var themeSuffix = sec.GetValueOrDefault("SidebarTheme") ?? sec.GetValueOrDefault("SidebarSuffix");
			if (!string.IsNullOrWhiteSpace(themeSuffix))
				side.SidebarSuffix = RA2SideRegistry.SanitizeIdentifier(themeSuffix);

			var fallback = sec.GetValueOrDefault("FallbackSuffix");
			if (!string.IsNullOrWhiteSpace(fallback))
				side.FallbackSuffix = RA2SideRegistry.SanitizeIdentifier(fallback);

			var baseUnit = sec.GetValueOrDefault("BaseUnit");
			if (!string.IsNullOrWhiteSpace(baseUnit))
				side.BaseUnit = MprMapMapper.NormalizeActorAlias(baseUnit.Split(',')[0].Trim()).ToLowerInvariant();

			var tipColor = sec.GetValueOrDefault("TooltipColor");
			if (!string.IsNullOrWhiteSpace(tipColor) && OpenRA.Primitives.Color.TryParse(tipColor.Trim(), out var parsedColor))
				side.TooltipColor = parsedColor;

			var aiSide = sec.GetValueOrDefault("AIBasePlanningSide");
			if (!string.IsNullOrWhiteSpace(aiSide) && int.TryParse(aiSide.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedAi))
				side.AIBasePlanningSide = parsedAi;
		}

		static void RecordActorFactionMetadata(string actorId, MprIniSection sec, RA2ActorCategory category, FactionCompileContext factionCtx)
		{
			var aiSideRaw = sec.GetValueOrDefault("AIBasePlanningSide");
			if (!string.IsNullOrWhiteSpace(aiSideRaw)
				&& int.TryParse(aiSideRaw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var aiSideIdx)
				&& aiSideIdx >= 0)
			{
				factionCtx.ActorAIBasePlanningSide[actorId] = aiSideIdx;
			}

			// Detect Construction Yard or MCV for dynamic sides if not already known
			if (category == RA2ActorCategory.Vehicle)
			{
				var deploysInto = sec.GetValueOrDefault("DeploysInto")?.Trim();
				if (!string.IsNullOrWhiteSpace(deploysInto))
				{
					var ownerSides = ResolveOwnerSideIds(sec.GetValueOrDefault("Owner"), factionCtx);
					foreach (var sid in ownerSides)
					{
						if (factionCtx.SidesById.TryGetValue(sid, out var sDef) && !sDef.IsBuiltIn)
						{
							if (string.IsNullOrWhiteSpace(sDef.BaseUnit))
								sDef.BaseUnit = actorId;
							if (string.IsNullOrWhiteSpace(sDef.BaseConstructionYard))
							{
								var normCy = MprMapMapper.NormalizeActorAlias(deploysInto).ToLowerInvariant();
								sDef.BaseConstructionYard = normCy;
								factionCtx.SideByConstructionYard[normCy] = sDef;
							}
						}
					}
				}
			}

			// Track AllowedToStartInMultiplayer=yes (and fallback low-tech buildable tank/infantry) for dynamic sides
			if (category is RA2ActorCategory.Vehicle or RA2ActorCategory.Infantry)
			{
				var techLevel = ParseInt(sec.GetValueOrDefault("TechLevel"), -1);
				var cost = ParseInt(sec.GetValueOrDefault("Cost"), 0);
				var isCivilian = IsYes(sec.GetValueOrDefault("Civilian"));
				var isHarvester = IsYes(sec.GetValueOrDefault("Harvester"));
				var isMcv = !string.IsNullOrWhiteSpace(sec.GetValueOrDefault("DeploysInto"));

				if (isCivilian || isHarvester || isMcv || cost <= 0)
					return;

				var ownerSides = ResolveOwnerSideIds(sec.GetValueOrDefault("Owner"), factionCtx);
				var explicitStart = IsYes(sec.GetValueOrDefault("AllowedToStartInMultiplayer"));

				foreach (var sid in ownerSides)
				{
					if (!factionCtx.SidesById.TryGetValue(sid, out var sDef) || sDef.IsBuiltIn)
						continue;

					if (explicitStart)
					{
						var list = category == RA2ActorCategory.Vehicle ? sDef.StartingTanks : sDef.StartingInfantry;
						if (!list.Contains(actorId, StringComparer.OrdinalIgnoreCase))
							list.Add(actorId);
					}
					else if (techLevel >= 1 && techLevel <= 5)
					{
						var map = category == RA2ActorCategory.Vehicle ? factionCtx.FallbackStartingTanks : factionCtx.FallbackStartingInfantry;
						if (!map.TryGetValue(sid, out var candidates))
						{
							candidates = new List<(string, int)>();
							map[sid] = candidates;
						}
						candidates.Add((actorId, techLevel));
					}
				}
			}
		}

		static List<string> ResolveOwnerSideIds(string rawOwners, FactionCompileContext factionCtx)
		{
			var result = new List<string>();
			if (string.IsNullOrWhiteSpace(rawOwners))
				return result;

			foreach (var tok in rawOwners.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
			{
				if (factionCtx.TryResolveSide(tok, out var side))
				{
					if (!result.Contains(side.Id, StringComparer.OrdinalIgnoreCase))
						result.Add(side.Id);
				}
				else if (factionCtx.TryResolveCountry(tok, out var country) && !string.IsNullOrWhiteSpace(country.SideId))
				{
					if (!result.Contains(country.SideId, StringComparer.OrdinalIgnoreCase))
						result.Add(country.SideId);
				}
			}

			return result;
		}

		static string InferSingleOwnerSide(MprIniSection sec, FactionCompileContext factionCtx)
		{
			var sides = ResolveOwnerSideIds(sec.GetValueOrDefault("Owner"), factionCtx);
			return sides.Count == 1 ? sides[0] : null;
		}

		static void FinalizeAndEmitDynamicFactions(
			FactionCompileContext factionCtx,
			RA2IniCompilationOptions options,
			List<MiniYamlNode> baseWorldTraitNodes,
			List<MiniYamlNode> worldTraitNodes,
			List<MiniYamlNode> playerTraitNodes,
			Dictionary<string, string> baseFactionKeysByInternal = null)
		{
			// Ensure every dynamic side has at least one fallback starting tank & infantry if none explicitly flagged AllowedToStartInMultiplayer
			foreach (var side in factionCtx.SidesById.Values.Where(s => !s.IsBuiltIn))
			{
				if (side.StartingTanks.Count == 0 && factionCtx.FallbackStartingTanks.TryGetValue(side.Id, out var tankCands) && tankCands.Count > 0)
					side.StartingTanks.Add(tankCands.OrderBy(c => c.TechLevel).First().ActorId);

				if (side.StartingInfantry.Count == 0 && factionCtx.FallbackStartingInfantry.TryGetValue(side.Id, out var infCands) && infCands.Count > 0)
					side.StartingInfantry.Add(infCands.OrderBy(c => c.TechLevel).First().ActorId);
			}

			// Remove defunct vanilla Faction@* traits on ^BaseWorld when a full-conversion mod replaces the entire country roster
			if (factionCtx.ReplacesVanillaCountries && baseFactionKeysByInternal != null)
			{
				foreach (var absent in factionCtx.AbsentVanillaCountries)
				{
					if (baseFactionKeysByInternal.TryGetValue(absent, out var baseTraitKey))
						baseWorldTraitNodes.Add(new MiniYamlNode($"-{baseTraitKey}", ""));
				}
			}

			// Collect newly added playable countries (not in vanilla 10)
			var newCountries = factionCtx.CountriesByInternal.Values
				.Where(c => c.Multiplay && !c.MultiplayPassive && !BuiltInVanillaCountries.Contains(c.InternalName))
				.OrderBy(c => factionCtx.SidesById.TryGetValue(c.SideId, out var s) ? s.Index : 99)
				.ThenBy(c => c.InternalName, StringComparer.OrdinalIgnoreCase)
				.ToList();

			var newSides = factionCtx.SidesById.Values
				.Where(s => !s.IsBuiltIn && s.Countries.Count > 0)
				.OrderBy(s => s.Index)
				.ToList();

			var emittedPlayerPrereqs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

			// Emit Faction@mod_<country> on ^BaseWorld and ProvidesPrerequisite@faction-<country> on Player
			foreach (var c in newCountries)
			{
				baseWorldTraitNodes.Add(new MiniYamlNode($"Faction@mod_{c.InternalName}", new MiniYaml("", new List<MiniYamlNode>
				{
					new("Name", SanitizeYamlScalar(c.DisplayName)),
					new("InternalName", c.InternalName),
					new("Side", SanitizeYamlScalar(c.SideId)),
					new("Description", SanitizeYamlScalar(c.Description))
				})));

				var pKey = $"ProvidesPrerequisite@faction-{c.InternalName}";
				if (emittedPlayerPrereqs.Add(pKey))
				{
					playerTraitNodes.Add(new MiniYamlNode(pKey, new MiniYaml("", new List<MiniYamlNode>
					{
						new("Prerequisite", $"faction.{c.InternalName}"),
						new("Factions", c.InternalName)
					})));
				}
			}

			// Emit side-level ProvidesPrerequisite@faction-<side> for Yuri (missing from vanilla player.yaml),
			// any modified built-in side that gained new countries, and every new dynamic side.
			foreach (var side in factionCtx.SidesById.Values.OrderBy(s => s.Index))
			{
				if (side.Countries.Count == 0)
					continue;

				var sideLower = side.Id.ToLowerInvariant();
				var hasNewCountriesInSide = side.Countries.Any(c => !BuiltInVanillaCountries.Contains(c));
				var shouldEmitSidePrereq = !side.IsBuiltIn
					|| sideLower == "yuri"
					|| hasNewCountriesInSide;

				if (!shouldEmitSidePrereq)
					continue;

				var pKey = $"ProvidesPrerequisite@faction-{sideLower}";
				if (emittedPlayerPrereqs.Add(pKey))
				{
					playerTraitNodes.Add(new MiniYamlNode(pKey, new MiniYaml("", new List<MiniYamlNode>
					{
						new("Prerequisite", $"faction.{sideLower}"),
						new("Factions", string.Join(", ", side.Countries))
					})));
				}
			}

			// Emit Random side selectors + updated Faction@random + StartingUnits for new dynamic sides
			if (newSides.Count > 0 || newCountries.Count > 0)
			{
				var randomMembers = new List<string> { "random-allies", "random-soviets" };
				if (!factionCtx.ReplacesVanillaCountries
					&& (string.Equals(options.BaseModId, "yr", StringComparison.OrdinalIgnoreCase)
						|| factionCtx.CountriesByInternal.ContainsKey("yuri")))
					randomMembers.Add("yuri");

				// If an Allied or Soviet side gained new countries, update their random-allies / random-soviets pools
				if (factionCtx.SidesById.TryGetValue("Allies", out var alliesSide) && alliesSide.Countries.Count > 0
					&& (factionCtx.ReplacesVanillaCountries || alliesSide.Countries.Any(c => !BuiltInVanillaCountries.Contains(c))))
				{
					baseWorldTraitNodes.Add(new MiniYamlNode("Faction@allies", new MiniYaml("", new List<MiniYamlNode>
					{
						new("RandomFactionMembers", string.Join(", ", alliesSide.Countries))
					})));
				}

				if (factionCtx.SidesById.TryGetValue("Soviets", out var sovietsSide) && sovietsSide.Countries.Count > 0
					&& (factionCtx.ReplacesVanillaCountries || sovietsSide.Countries.Any(c => !BuiltInVanillaCountries.Contains(c))))
				{
					baseWorldTraitNodes.Add(new MiniYamlNode("Faction@soviets", new MiniYaml("", new List<MiniYamlNode>
					{
						new("RandomFactionMembers", string.Join(", ", sovietsSide.Countries))
					})));
				}

				if (factionCtx.SidesById.TryGetValue("Yuri", out var yuriSide) && yuriSide.Countries.Count > 0
					&& (factionCtx.ReplacesVanillaCountries || yuriSide.Countries.Any(c => !BuiltInVanillaCountries.Contains(c))))
				{
					if (yuriSide.Countries.Count > 1)
					{
						baseWorldTraitNodes.Add(new MiniYamlNode("Faction@random_yuri", new MiniYaml("", new List<MiniYamlNode>
						{
							new("Name", "Epsilon / Yuri"),
							new("InternalName", "random-yuri"),
							new("RandomFactionMembers", string.Join(", ", yuriSide.Countries)),
							new("Side", "Randoms"),
							new("Description", "Random Yuri / Epsilon Country\\nA random country from this side will be chosen when the game starts.")
						})));
						randomMembers.Add("random-yuri");
					}
					else
					{
						foreach (var yc in yuriSide.Countries)
							randomMembers.Add(yc);
					}
				}

				// Emit StartingUnits@mod_<side>_* for EVERY side (existing or new) that has non-vanilla countries
				// so RA2SpawnStartingUnits / SpawnStartingUnits always resolves the side's MCV cleanly across all classes.
				foreach (var side in factionCtx.SidesById.Values)
				{
					if (string.IsNullOrWhiteSpace(side.BaseUnit))
						continue;

					var extraCountries = side.Countries
						.Where(c => !BuiltInVanillaCountries.Contains(c))
						.Distinct(StringComparer.OrdinalIgnoreCase)
						.ToList();
					if (extraCountries.Count == 0)
						continue;

					var sideLower = RA2SideRegistry.SanitizeIdentifier(side.Id);
					var factionCsv = string.Join(", ", extraCountries);
					foreach (var (cls, clsName) in new[]
					{
						("none", "options-starting-units.mcv-only"),
						("light", "options-starting-units.light"),
						("medium", "options-starting-units.medium"),
						("heavy", "options-starting-units.heavy")
					})
					{
						worldTraitNodes.Add(new MiniYamlNode($"StartingUnits@mod_{sideLower}_{cls}", new MiniYaml("", new List<MiniYamlNode>
						{
							new("Class", cls),
							new("ClassName", clsName),
							new("Factions", factionCsv),
							new("BaseActor", side.BaseUnit),
							new("BaseActorFacing", "896"),
							new("SupportActorsFacing", "896"),
							new("InnerSupportRadius", "3"),
							new("OuterSupportRadius", "5")
						})));
					}
				}

				foreach (var side in newSides)
				{
					var sideLower = RA2SideRegistry.SanitizeIdentifier(side.Id);
					if (side.Countries.Count > 1)
					{
						var randomSideId = $"random-{sideLower}";
						baseWorldTraitNodes.Add(new MiniYamlNode($"Faction@random_{sideLower}", new MiniYaml("", new List<MiniYamlNode>
						{
							new("Name", SanitizeYamlScalar(side.Id)),
							new("InternalName", randomSideId),
							new("RandomFactionMembers", string.Join(", ", side.Countries)),
							new("Side", "Randoms"),
							new("Description", SanitizeYamlScalar($"Random {side.Id} Country\\nA random {side.Id} country will be chosen when the game starts."))
						})));
						randomMembers.Add(randomSideId);
					}
					else
					{
						randomMembers.Add(side.Countries[0]);
					}
				}

				baseWorldTraitNodes.Add(new MiniYamlNode("Faction@random", new MiniYaml("", new List<MiniYamlNode>
				{
					new("RandomFactionMembers", string.Join(", ", randomMembers.Distinct(StringComparer.OrdinalIgnoreCase)))
				})));
			}
		}

		static void ApplyOverlayTechTreeRestrictions(
			string actorId,
			MprIniSection sec,
			RA2ActorCategory category,
			FactionCompileContext factionCtx,
			HashSet<string> baseActorsWithBuildable,
			List<MiniYamlNode> actorNodes,
			List<MiniYamlNode> playerTraitNodes)
		{
			if (baseActorsWithBuildable != null && !baseActorsWithBuildable.Contains(actorId))
				return;
			var rawTech = sec.GetValueOrDefault("TechLevel");
			var hasTechOverride = !string.IsNullOrWhiteSpace(rawTech);
			var techLevel = ParseInt(rawTech, 1);

			var rawReqHouses = sec.GetValueOrDefault("RequiredHouses");
			var rawForbidHouses = sec.GetValueOrDefault("ForbiddenHouses");
			var rawNegPrereq = sec.GetValueOrDefault("Prerequisite.Negative");
			var rawBuildLimit = sec.GetValueOrDefault("BuildLimit");
			var rawBuildLimitGroup = sec.GetValueOrDefault("BuildLimitGroup.Types");
			var rawPrereqList = sec.GetValueOrDefault("Prerequisite.List") ?? sec.GetValueOrDefault("Prerequisite.List1");

			var hasDisableTech = hasTechOverride && (techLevel < 0 || techLevel >= 11);
			var hasRestrictions = !string.IsNullOrWhiteSpace(rawReqHouses)
				|| !string.IsNullOrWhiteSpace(rawForbidHouses)
				|| !string.IsNullOrWhiteSpace(rawNegPrereq)
				|| !string.IsNullOrWhiteSpace(rawBuildLimit)
				|| !string.IsNullOrWhiteSpace(rawBuildLimitGroup)
				|| !string.IsNullOrWhiteSpace(rawPrereqList);

			if (!hasDisableTech && !hasRestrictions)
				return;

			var targetNode = actorNodes.FirstOrDefault(n => n.Key.Equals(actorId, StringComparison.OrdinalIgnoreCase));
			if (targetNode == null)
			{
				targetNode = new MiniYamlNode(actorId, new MiniYaml("", new List<MiniYamlNode>()));
				actorNodes.Add(targetNode);
			}

			if (hasDisableTech)
			{
				targetNode.Value.Nodes.RemoveAll(n => n.Key.Equals("Buildable", StringComparison.OrdinalIgnoreCase));
				if (!targetNode.Value.Nodes.Any(n => n.Key.Equals("-Buildable", StringComparison.OrdinalIgnoreCase)))
					targetNode.Value.Nodes.Add(new MiniYamlNode("-Buildable", ""));
				return;
			}

			var extraPrereqs = new List<string>();
			var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			AppendHouseAndNegativePrerequisites(actorId, sec, factionCtx, playerTraitNodes, extraPrereqs, seen);

			var buildLimit = ParseInt(rawBuildLimit, 0);
			var hasBlg = !string.IsNullOrWhiteSpace(rawBuildLimitGroup);
			if (extraPrereqs.Count == 0 && buildLimit <= 0 && !hasBlg)
				return;

			var buildableNode = targetNode.Value.Nodes.FirstOrDefault(n => n.Key.Equals("Buildable", StringComparison.OrdinalIgnoreCase));
			if (buildableNode == null)
			{
				buildableNode = new MiniYamlNode("Buildable", new MiniYaml("", new List<MiniYamlNode>()));
				targetNode.Value.Nodes.Add(buildableNode);
			}

			if (buildLimit > 0 && buildLimit <= 1000)
			{
				buildableNode.Value.Nodes.RemoveAll(n => n.Key.Equals("BuildLimit", StringComparison.OrdinalIgnoreCase));
				buildableNode.Value.Nodes.Add(new MiniYamlNode("BuildLimit", buildLimit.ToString(CultureInfo.InvariantCulture)));
			}

			RA2AresPhobosCompiler.AppendBuildLimitGroupAndExplicitFactories(sec, buildableNode.Value.Nodes, null);

			if (extraPrereqs.Count > 0)
			{
				var existingPrereqNode = buildableNode.Value.Nodes.FirstOrDefault(n => n.Key.Equals("Prerequisites", StringComparison.OrdinalIgnoreCase));
				if (existingPrereqNode != null && !string.IsNullOrWhiteSpace(existingPrereqNode.Value.Value))
				{
					var merged = existingPrereqNode.Value.Value
						.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
						.Concat(extraPrereqs)
						.Distinct(StringComparer.OrdinalIgnoreCase);
					existingPrereqNode.Value.Value = string.Join(", ", merged);
				}
				else
				{
					var prereqs = BuildPrerequisiteList(actorId, sec, category, Math.Clamp(techLevel, 1, 10), factionCtx, playerTraitNodes);
					if (prereqs.Count > 0)
						buildableNode.Value.Nodes.Add(new MiniYamlNode("Prerequisites", string.Join(", ", prereqs)));
				}
			}
		}

		static List<string> BuildPrerequisiteList(
			string actorId,
			MprIniSection sec,
			RA2ActorCategory category,
			int techLevel,
			FactionCompileContext factionCtx,
			List<MiniYamlNode> playerTraitNodes)
		{
			var result = new List<string>();
			var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

			var rawPrereqs = sec.GetValueOrDefault("PrerequisiteOverride") ?? sec.GetValueOrDefault("Prerequisite");
			if (!string.IsNullOrWhiteSpace(rawPrereqs))
			{
				foreach (var tok in rawPrereqs.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
				{
					var mapped = MapPrerequisiteToken(tok, factionCtx);
					if (!string.IsNullOrEmpty(mapped) && seen.Add(mapped))
						result.Add(mapped);
				}
			}

			// Owner= (supports countries AND sides, including multi-country OR sets via dynamic Player ProvidesPrerequisite)
			var rawOwners = sec.GetValueOrDefault("Owner");
			if (!string.IsNullOrWhiteSpace(rawOwners))
			{
				var ownerCountries = ExpandHouseTokensToCountries(rawOwners, factionCtx);
				var matchingSide = TryMatchExactSingleSide(ownerCountries, factionCtx);
				if (matchingSide != null)
				{
					var sp = $"~faction.{matchingSide.Id.ToLowerInvariant()}";
					if (seen.Add(sp))
						result.Add(sp);
				}
				else if (ownerCountries.Count == 1)
				{
					var fp = $"~faction.{ownerCountries[0]}";
					if (seen.Add(fp))
						result.Add(fp);
				}
				else if (ownerCountries.Count > 1)
				{
					// Emit an OR prerequisite on Player if this subset doesn't span all playable countries
					var totalPlayable = factionCtx.CountriesByInternal.Values.Count(c => c.Multiplay && !c.MultiplayPassive);
					if (ownerCountries.Count < totalPlayable)
					{
						var prereqName = $"owner.{actorId}";
						EnsurePlayerCompositePrerequisite(playerTraitNodes, $"ProvidesPrerequisite@owner_{actorId}", prereqName, ownerCountries);
						if (seen.Add($"~{prereqName}"))
							result.Add($"~{prereqName}");
					}
				}
			}

			// RequiredHouses=, ForbiddenHouses=, and Ares Prerequisite.Negative=
			AppendHouseAndNegativePrerequisites(actorId, sec, factionCtx, playerTraitNodes, result, seen);

			// TechLevel=1..10 -> OpenRA techlevel.* prerequisite
			var techPrereq = MapTechLevelPrerequisite(techLevel, category);
			if (!string.IsNullOrEmpty(techPrereq) && seen.Add(techPrereq))
				result.Add(techPrereq);

			// Fallback factory/structure prerequisite if none specified
			if (!result.Any(p => !p.StartsWith("~faction.", StringComparison.OrdinalIgnoreCase)
				&& !p.StartsWith("~!faction.", StringComparison.OrdinalIgnoreCase)
				&& !p.StartsWith("~owner.", StringComparison.OrdinalIgnoreCase)
				&& !p.StartsWith("~reqhouse.", StringComparison.OrdinalIgnoreCase)
				&& !p.StartsWith("~techlevel.", StringComparison.OrdinalIgnoreCase)
				&& !p.StartsWith("!", StringComparison.Ordinal)))
			{
				var singleSide = InferSingleOwnerSide(sec, factionCtx);
				var defaultPrereq = category switch
				{
					RA2ActorCategory.Infantry => "~barracks",
					RA2ActorCategory.Vehicle => "~factory",
					RA2ActorCategory.Ship => "~gayard",
					RA2ActorCategory.Aircraft => "~gaairc",
					_ => !string.IsNullOrWhiteSpace(singleSide) ? $"~structures.{singleSide.ToLowerInvariant()}" : "~structures.allies"
				};
				if (seen.Add(defaultPrereq))
					result.Add(defaultPrereq);
			}

			return result;
		}

		static void AppendHouseAndNegativePrerequisites(
			string actorId,
			MprIniSection sec,
			FactionCompileContext factionCtx,
			List<MiniYamlNode> playerTraitNodes,
			List<string> result,
			HashSet<string> seen)
		{
			// RequiredHouses= (exclusive country/house whitelist)
			var rawRequired = sec.GetValueOrDefault("RequiredHouses");
			if (!string.IsNullOrWhiteSpace(rawRequired))
			{
				var reqCountries = ExpandHouseTokensToCountries(rawRequired, factionCtx);
				if (reqCountries.Count == 1)
				{
					var fp = $"~faction.{reqCountries[0]}";
					if (seen.Add(fp))
						result.Add(fp);
				}
				else if (reqCountries.Count > 1)
				{
					var prereqName = $"reqhouse.{actorId}";
					EnsurePlayerCompositePrerequisite(playerTraitNodes, $"ProvidesPrerequisite@reqhouse_{actorId}", prereqName, reqCountries);
					if (seen.Add($"~{prereqName}"))
						result.Add($"~{prereqName}");
				}
			}

			// ForbiddenHouses= (negative faction prerequisites using OpenRA ~!faction.<country>)
			var rawForbidden = sec.GetValueOrDefault("ForbiddenHouses");
			if (!string.IsNullOrWhiteSpace(rawForbidden))
			{
				var forbidCountries = ExpandHouseTokensToCountries(rawForbidden, factionCtx);
				foreach (var fc in forbidCountries)
				{
					var neg = $"~!faction.{fc}";
					if (seen.Add(neg))
						result.Add(neg);
				}
			}

			// Ares Prerequisite.Negative= (cannot build while owning any listed prerequisite)
			var rawNeg = sec.GetValueOrDefault("Prerequisite.Negative");
			if (!string.IsNullOrWhiteSpace(rawNeg))
			{
				foreach (var tok in rawNeg.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
				{
					var mapped = MapPrerequisiteToken(tok, factionCtx);
					if (!string.IsNullOrEmpty(mapped))
					{
						var negToken = mapped.StartsWith("!", StringComparison.Ordinal) ? mapped : $"!{mapped}";
						if (seen.Add(negToken))
							result.Add(negToken);
					}
				}
			}

			// Ares Prerequisite.List / Prerequisite.List1..9 (multi-OR alternative prerequisite branches)
			var altBranches = new List<string>();
			foreach (var listKey in new[] { "Prerequisite.List", "Prerequisite.List1", "Prerequisite.List2", "Prerequisite.List3", "Prerequisite.List4", "Prerequisite.List5", "Prerequisite.List6", "Prerequisite.List7", "Prerequisite.List8", "Prerequisite.List9" })
			{
				var rawList = sec.GetValueOrDefault(listKey)?.Trim();
				if (string.IsNullOrWhiteSpace(rawList))
					continue;

				var mappedTerms = rawList.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
					.Select(t => MapPrerequisiteToken(t, factionCtx))
					.Where(t => !string.IsNullOrEmpty(t))
					.Distinct(StringComparer.OrdinalIgnoreCase)
					.ToList();
				if (mappedTerms.Count > 0)
					altBranches.Add(string.Join(", ", mappedTerms));
			}

			if (altBranches.Count > 0)
			{
				var altPrereqName = $"altprereq.{actorId.ToLowerInvariant()}";
				var traitKey = $"AresAlternativePrerequisites@alt_{actorId.ToLowerInvariant()}";
				if (!playerTraitNodes.Any(n => n.Key.Equals(traitKey, StringComparison.OrdinalIgnoreCase)))
				{
					playerTraitNodes.Add(new MiniYamlNode(traitKey, new MiniYaml("", new List<MiniYamlNode>
					{
						new("Prerequisite", altPrereqName),
						new("Branches", string.Join("; ", altBranches))
					})));
				}

				if (seen.Add($"~{altPrereqName}"))
					result.Add($"~{altPrereqName}");
			}
		}

		static string MapPrerequisiteToken(string tok, FactionCompileContext factionCtx)
		{
			if (string.IsNullOrWhiteSpace(tok))
				return null;

			var trimmed = tok.Trim();
			if (factionCtx != null && factionCtx.GenericPrerequisites.TryGetValue(trimmed, out var genMapped))
				return genMapped;

			if (PrerequisiteMap.TryGetValue(trimmed, out var mapped))
				return mapped;

			var lower = MprMapMapper.NormalizeActorAlias(trimmed).ToLowerInvariant();
			if (factionCtx != null && factionCtx.TryGetSideByConstructionYard(lower, out var cySide))
				return $"structures.{cySide.Id.ToLowerInvariant()}";

			return lower;
		}

		static List<string> ExpandHouseTokensToCountries(string csv, FactionCompileContext factionCtx)
		{
			var countries = new List<string>();
			if (string.IsNullOrWhiteSpace(csv))
				return countries;

			foreach (var tok in csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
			{
				if (factionCtx.TryResolveCountry(tok, out var country))
				{
					if (!countries.Contains(country.InternalName, StringComparer.OrdinalIgnoreCase))
						countries.Add(country.InternalName);
				}
				else if (factionCtx.TryResolveSide(tok, out var side))
				{
					foreach (var c in side.Countries)
						if (!countries.Contains(c, StringComparer.OrdinalIgnoreCase))
							countries.Add(c);
				}
				else if (OwnerFactionMap.TryGetValue(tok, out var vanillaId))
				{
					if (!countries.Contains(vanillaId, StringComparer.OrdinalIgnoreCase))
						countries.Add(vanillaId);
				}
			}

			return countries;
		}

		static RA2SideDefinition TryMatchExactSingleSide(List<string> countries, FactionCompileContext factionCtx)
		{
			if (countries == null || countries.Count == 0)
				return null;

			foreach (var side in factionCtx.SidesById.Values)
			{
				if (side.Countries.Count == 0 || side.Countries.Count != countries.Count)
					continue;

				if (side.Countries.All(sc => countries.Contains(sc, StringComparer.OrdinalIgnoreCase)))
					return side;
			}

			return null;
		}

		static void EnsurePlayerCompositePrerequisite(
			List<MiniYamlNode> playerTraitNodes,
			string traitKey,
			string prereqName,
			List<string> factions)
		{
			if (playerTraitNodes.Any(n => n.Key.Equals(traitKey, StringComparison.OrdinalIgnoreCase)))
				return;

			playerTraitNodes.Add(new MiniYamlNode(traitKey, new MiniYaml("", new List<MiniYamlNode>
			{
				new("Prerequisite", prereqName),
				new("Factions", string.Join(", ", factions))
			})));
		}

		static string MapTechLevelPrerequisite(int techLevel, RA2ActorCategory category)
		{
			if (techLevel <= 0 || techLevel >= 11)
				return null;

			if (category == RA2ActorCategory.Infantry && techLevel <= 2)
				return "~techlevel.infonly";
			if (techLevel <= 5)
				return "~techlevel.low";
			if (techLevel <= 8)
				return "~techlevel.medium";
			return "~techlevel.unrestricted";
		}

		static string InferLocomotor(MprIniSection sec, RA2ActorCategory category)
		{
			var rawLoco = (sec.GetValueOrDefault("Locomotor") ?? "").Trim();
			if (IsYes(sec.GetValueOrDefault("Subterranean"))
				|| rawLoco.Equals("{4A582743-9839-11d1-B709-00A024DDAFD1}", StringComparison.OrdinalIgnoreCase))
				return "subterranean";

			if (category == RA2ActorCategory.Infantry)
				return "foot";
			if (category == RA2ActorCategory.Ship)
				return "naval";

			var speedType = (sec.GetValueOrDefault("SpeedType") ?? "").Trim().ToLowerInvariant();
			var moveZone = (sec.GetValueOrDefault("MovementZone") ?? "").Trim().ToLowerInvariant();

			if (speedType == "hover" || moveZone.Contains("amphib"))
				return IsYes(sec.GetValueOrDefault("Crusher")) ? "lcraft_heavy" : "lcraft";
			if (speedType == "track" || IsYes(sec.GetValueOrDefault("Crusher")))
				return "heavytracked";
			return "wheeled";
		}
	}
}
