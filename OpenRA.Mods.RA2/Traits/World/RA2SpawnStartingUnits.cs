#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License as
 * published by the Free Software Foundation, either version 3 of the
 * License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Mods;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	public readonly record struct StartingUnitCandidate(string ActorName, int Cost, bool IsTank);

	[TraitLocation(SystemActors.World)]
	[Desc("Uses the Red Alert 2 starting-units budget and original Place_Unit compass-ring placement for numeric Unit Count options.")]
	public class RA2SpawnStartingUnitsInfo : TraitInfo, IStartingUnitsProviderInfo, ILobbyOptions
	{
		// Original RA2 1.006 / YR Place_Unit and Populate_Units constants.
		public const int MaxPlacementRadius = 32;
		public const int BaseFallbackStartRadius = 1;
		public const int UnholyExtraMcvStartRadius = 3;
		public const int SupportUnitStartRadius = 4;
		public const int MaxSpawnAttempts = 20; // YR: mov ebp, 0x14

		public const string BasesLobbyOptionId = "bases";
		public const string InitialVeteranLobbyOptionId = "initialveteran";
		public const string TechLevelLobbyOptionId = "techlevel";

		const int DefaultGrizzlyCost = 700;
		const int DefaultRhinoCost = 900;
		const int DefaultLasherCost = 700;
		const int DefaultGiCost = 200;
		const int DefaultConscriptCost = 100;
		const int DefaultInitiateCost = 200;
		const int DefaultEngineerCost = 500;
		const int DefaultDogCost = 200;

		static readonly WAngle DefaultRa2Facing = new(896); // RA2 DIR_N (0)

		static readonly CVec[] CompassDirections =
		{
			new(0, -1),  // 0: (X,     Y - r)
			new(1, -1),  // 1: (X + r, Y - r)
			new(1, 0),   // 2: (X + r, Y    )
			new(1, 1),   // 3: (X + r, Y + r)
			new(0, 1),   // 4: (X,     Y + r)
			new(-1, 1),  // 5: (X - r, Y + r)
			new(-1, 0),  // 6: (X - r, Y    )
			new(-1, -1), // 7: (X - r, Y - r)
		};

		static readonly HashSet<string> DefaultNavalWarBlockedStartingActors = new(StringComparer.OrdinalIgnoreCase)
		{
			// MPNaval.ini / MPNavalMD.ini set TechLevel=11 on MTNK, HTNK, LTNK.
			"mtnk", "htnk", "ltnk"
		};

		static readonly IReadOnlyDictionary<string, string> Counts = Enumerable.Range(0, 11)
			.Select(n => n.ToString(CultureInfo.InvariantCulture)).ToDictionary(n => n, n => n);

		[Desc("Default value for the Bases lobby option.")]
		public readonly bool DefaultBases = true;

		[Desc("Default value for the Initial Veteran lobby option.")]
		public readonly bool DefaultInitialVeteran = false;

		IReadOnlyDictionary<string, string> IStartingUnitsProviderInfo.Options => Counts;

		IEnumerable<LobbyOption> ILobbyOptions.LobbyOptions(MapPreview map)
		{
			yield return new LobbyBooleanOption(
				map,
				BasesLobbyOptionId,
				"Bases",
				"Players start with a Mobile Construction Vehicle.",
				true,
				10,
				DefaultBases,
				false);

			yield return new LobbyBooleanOption(
				map,
				InitialVeteranLobbyOptionId,
				"Initial Veteran",
				"Starting units begin at Veteran rank.",
				true,
				11,
				DefaultInitialVeteran,
				false);
		}

		public override object Create(ActorInitializer init) => this;

		string IStartingUnitsProviderInfo.UnitGroupClass(string option) => "none";

		IEnumerable<string> IStartingUnitsProviderInfo.SupportActors(World world, Player player, string option)
		{
			var count = int.Parse(option, CultureInfo.InvariantCulture);
			var sides = world.Players.Where(p => p.Playable && !p.Spectating).Select(p => p.Faction.Side);
			var gameModeRules = world.WorldActor.TraitOrDefault<RA2GameModeRules>();
			var mode = gameModeRules?.ActiveMode
				?? world.LobbyInfo.GlobalSettings.OptionOrDefault(RA2GameModeRulesInfo.LobbyOptionId, "battle");
			var techLevel = world.LobbyInfo.GlobalSettings.OptionOrDefault(TechLevelLobbyOptionId, "unrestricted");
			var bases = world.LobbyInfo.GlobalSettings.OptionOrDefault(BasesLobbyOptionId, DefaultBases);
			var hasYuriMcv = world.Map.Rules.Actors.ContainsKey("pcv");
			return StartingRosterForMode(
				count,
				player.Faction.Side,
				sides,
				mode,
				hasYuriMcv,
				gameModeRules != null ? gameModeRules.IsActorBlocked : null,
				techLevel,
				world.Map.Rules,
				includeBases: bases,
				randomNext: world.SharedRandom.Next);
		}

		bool IStartingUnitsProviderInfo.TrySpawnPlayerUnits(World world, Player player, StartingUnitsInfo unitGroup, string option)
		{
			var count = int.Parse(option, CultureInfo.InvariantCulture);
			var sides = world.Players.Where(p => p.Playable && !p.Spectating).Select(p => p.Faction.Side).ToArray();
			var gameModeRules = world.WorldActor.TraitOrDefault<RA2GameModeRules>();
			var mode = gameModeRules?.ActiveMode
				?? world.LobbyInfo.GlobalSettings.OptionOrDefault(RA2GameModeRulesInfo.LobbyOptionId, "battle");
			var techLevel = world.LobbyInfo.GlobalSettings.OptionOrDefault(TechLevelLobbyOptionId, "unrestricted");
			var bases = world.LobbyInfo.GlobalSettings.OptionOrDefault(BasesLobbyOptionId, DefaultBases);
			var initialVeteran = world.LobbyInfo.GlobalSettings.OptionOrDefault(InitialVeteranLobbyOptionId, DefaultInitialVeteran);
			var hasYuriMcv = world.Map.Rules.Actors.ContainsKey("pcv");
			Func<string, bool> isActorBlocked = gameModeRules != null ? gameModeRules.IsActorBlocked : null;

			var center = player.HomeLocation + unitGroup.BaseActorOffset;
			var baseFacing = unitGroup.BaseActorFacing ?? DefaultRa2Facing;
			var supportFacing = unitGroup.SupportActorsFacing ?? DefaultRa2Facing;

			GetCellBounds(world.Map, out var minX, out var maxX, out var minY, out var maxY);

			// 1. Populate_Base: skipped when Bases is Off.
			if (bases)
			{
				if (unitGroup.BaseActor != null)
				{
					var baseActorName = unitGroup.BaseActor.ToLowerInvariant();
					if (!TryPlaceActor(world, player, baseActorName, center, BaseFallbackStartRadius, baseFacing, skipMakeAnims: true,
						minX, maxX, minY, maxY, preferredCell: center, initialStance: null, out _))
					{
						Log.Write("debug", $"No cells available to spawn base unit {baseActorName} for player {player}");
					}
				}

				// Unholy Alliance extra MCVs: last MCV tries (center + (3, 3)) first, others/fallback use Place_Unit(startRadius = 3).
				if (mode == "unholy")
				{
					var extraMcvs = UnholyExtraMcvs(player.Faction.Side, hasYuriMcv, world.Map.Rules).ToArray();
					for (var i = 0; i < extraMcvs.Length; i++)
					{
						CPos? preferred = i == extraMcvs.Length - 1 ? center + new CVec(3, 3) : null;
						if (!TryPlaceActor(world, player, extraMcvs[i], center, UnholyExtraMcvStartRadius, baseFacing, skipMakeAnims: true,
							minX, maxX, minY, maxY, preferredCell: preferred, initialStance: null, out _))
						{
							Log.Write("debug", $"No cells available to spawn extra MCV {extraMcvs[i]} for player {player}");
						}
					}
				}
			}

			// 2. Populate_Units:
			//    budget = count * roundedAverageCost, 20 failed-attempt cap, Place_Unit(center, startRadius = 4),
			//    optional InitialVeteran promotion, MISSION_GUARD (human) vs MISSION_GUARD_AREA (AI),
			// and refund of any unspent remaining > 0 via HouseClass::Give_Money.
			var initialBudget = CalculateStartingBudget(count, player.Faction.Side, sides, mode, isActorBlocked, techLevel, world.Map.Rules);
			var (tanks, infantry) = GetEligibleUnits(player.Faction.Side, mode, isActorBlocked, techLevel, world.Map.Rules);
			var initialStance = InitialStanceForPlayer(player.IsBot);

			PopulateUnits(
				initialBudget,
				tanks,
				infantry,
				world.SharedRandom.Next,
				candidate =>
				{
					var lower = candidate.ActorName.ToLowerInvariant();
					if (!TryPlaceActor(world, player, lower, center, SupportUnitStartRadius, supportFacing, skipMakeAnims: false,
						minX, maxX, minY, maxY, preferredCell: null, initialStance: initialStance, out var spawned))
					{
						Log.Write("debug", $"No cells available to spawn starting unit {lower} for player {player}");
						return false;
					}

					// InitialVeteran: silently promote each starting unit by 1 level (Veteran).
					if (initialVeteran)
						spawned.TraitOrDefault<GainsExperience>()?.GiveLevels(1, silent: true);

					return true;
				},
				out var remainingBudget);

			// Refund any unspent positive budget back into player cash.
			if (remainingBudget > 0)
				player.PlayerActor.TraitOrDefault<PlayerResources>()?.GiveCash(remainingBudget);

			return true;
		}

		/// <summary>
		/// Faithful port of YR initial mission assignment:
		/// human players receive MISSION_GUARD (Defend), AI bots receive MISSION_GUARD_AREA (AttackAnything).
		/// </summary>
		public static UnitStance InitialStanceForPlayer(bool isBot)
		{
			return isBot ? UnitStance.AttackAnything : UnitStance.Defend;
		}

		static bool TryPlaceActor(
			World world,
			Player player,
			string actorName,
			CPos center,
			int startRadius,
			WAngle facing,
			bool skipMakeAnims,
			int minX,
			int maxX,
			int minY,
			int maxY,
			CPos? preferredCell,
			UnitStance? initialStance,
			out Actor createdActor)
		{
			createdActor = null;
			var actorRules = world.Map.Rules.Actors[actorName];
			var ip = actorRules.TraitInfo<IPositionableInfo>();

			bool CanPlaceAt(CPos cell) => CanPlaceUnitAt(world, ip, cell);

			CPos validCell;
			if (preferredCell.HasValue && CanPlaceAt(preferredCell.Value))
			{
				validCell = preferredCell.Value;
			}
			else if (!TryFindPlaceUnitCell(center, startRadius, CanPlaceAt, world.SharedRandom.Next,
				minX, maxX, minY, maxY, out validCell))
			{
				return false;
			}

			var subCell = ip.SharesCell ? world.ActorMap.FreeSubCell(validCell) : SubCell.FullCell;
			if (ip.SharesCell && subCell == SubCell.Invalid)
				return false;

			var init = new TypeDictionary
			{
				new OwnerInit(player),
				new LocationInit(validCell),
				new SubCellInit(subCell),
				new FacingInit(facing),
			};

			if (skipMakeAnims)
				init.Add(new SkipMakeAnimsInit());

			if (initialStance.HasValue)
			{
				var autoTargetInfo = actorRules.TraitInfoOrDefault<AutoTargetInfo>();
				if (autoTargetInfo != null)
					init.Add(new StanceInit(autoTargetInfo, initialStance.Value));
			}

			createdActor = world.CreateActor(actorName, init);
			return true;
		}

		static bool CanPlaceUnitAt(World world, IPositionableInfo ip, CPos cell)
		{
			if (!world.Map.ContainsPlayableCell(cell))
				return false;

			if (!ip.CanEnterCell(world, null, cell))
				return false;

			return !ip.SharesCell || world.ActorMap.FreeSubCell(cell) != SubCell.Invalid;
		}

		static void GetCellBounds(Map map, out int minX, out int maxX, out int minY, out int maxY)
		{
			var bounds = map.Bounds;
			var right = Math.Max(bounds.Left, bounds.Right - 1);
			var bottom = Math.Max(bounds.Top, bounds.Bottom - 1);

			var tl = new MPos(bounds.Left, bounds.Top).ToCPos(map);
			var tr = new MPos(right, bounds.Top).ToCPos(map);
			var bl = new MPos(bounds.Left, bottom).ToCPos(map);
			var br = new MPos(right, bottom).ToCPos(map);

			minX = Math.Min(Math.Min(tl.X, tr.X), Math.Min(bl.X, br.X)) - 1;
			maxX = Math.Max(Math.Max(tl.X, tr.X), Math.Max(bl.X, br.X)) + 1;
			minY = Math.Min(Math.Min(tl.Y, tr.Y), Math.Min(bl.Y, br.Y)) - 1;
			maxY = Math.Max(Math.Max(tl.Y, tr.Y), Math.Max(bl.Y, br.Y)) + 1;
		}

		/// <summary>
		/// Faithful port of original RA2 1.006 / YR Place_Unit:
		/// tries center first, then expands radius from startRadius..31. For each radius, picks one random
		/// starting compass direction (0..7) and runs two 8-direction clockwise passes:
		/// pass 0 tests the 8 exact compass offsets at Chebyshev distance `radius`;
		/// pass 1 jitters each compass offset by ±{0,1} on X and Y independently.
		/// </summary>
		public static bool TryFindPlaceUnitCell(
			CPos center,
			int startRadius,
			Func<CPos, bool> canPlaceAt,
			Func<int, int> randomNext,
			int minX,
			int maxX,
			int minY,
			int maxY,
			out CPos result)
		{
			if (canPlaceAt(center))
			{
				result = center;
				return true;
			}

			for (var radius = startRadius; radius < MaxPlacementRadius; radius++)
			{
				var dir = randomNext(8);
				for (var pass = 0; pass < 2; pass++)
				{
					for (var step = 0; step < 8; step++)
					{
						var d = CompassDirections[dir];
						var cx = Math.Clamp(center.X + d.X * radius, minX, maxX);
						var cy = Math.Clamp(center.Y + d.Y * radius, minY, maxY);

						if (pass > 0)
						{
							var dx = randomNext(2);
							cx = randomNext(100) < 50
								? Math.Min(maxX, cx + dx)
								: Math.Max(minX, cx - dx);

							var dy = randomNext(2);
							cy = randomNext(100) < 50
								? Math.Min(maxY, cy + dy)
								: Math.Max(minY, cy - dy);
						}

						var candidate = new CPos(cx, cy);
						if (candidate != center && canPlaceAt(candidate))
						{
							result = candidate;
							return true;
						}

						dir = (dir + 1) & 7;
					}
				}
			}

			result = CPos.Zero;
			return false;
		}

		public static IEnumerable<string> UnholyExtraMcvs(string side, bool hasYuriMcv, Ruleset rules = null)
		{
			// MPUnholy.ini (RA2): Allied + Soviet MCV. MPUnholyMD.ini (YR): Allied + Soviet + Yuri MCV + any 4th+ mod side MCVs.
			return RA2SideRegistry.GetUnholyExtraMcvs(side, hasYuriMcv, rules);
		}

		static string NormalizeMode(string mode)
		{
			return string.IsNullOrWhiteSpace(mode) ? "battle" : mode.Trim().ToLowerInvariant();
		}

		static int ResolveActorCost(string actorName, int defaultCost, Ruleset rules)
		{
			if (rules != null && rules.Actors.TryGetValue(actorName, out var actorInfo))
				return actorInfo.TraitInfoOrDefault<ValuedInfo>()?.Cost ?? defaultCost;

			return defaultCost;
		}

		static bool IsStartingActorBlocked(string actorName, string normalizedMode, Func<string, bool> isActorBlocked)
		{
			if (isActorBlocked != null)
				return isActorBlocked(actorName);

			return normalizedMode == "navalwar" && DefaultNavalWarBlockedStartingActors.Contains(actorName);
		}

		/// <summary>
		/// Returns the retail RA2 1.006 / YR 1.001 eligible starting tanks and infantry for a side in a given game mode,
		/// applying mode TechLevel=11 blocks (e.g. MPNaval.ini blocking MTNK/HTNK/LTNK), TechLevel (infantryonly),
		/// MPMW.ini Engineer inclusion, and MPDuel.ini Attack Dog rules.
		/// </summary>
		public static (IReadOnlyList<StartingUnitCandidate> Tanks, IReadOnlyList<StartingUnitCandidate> Infantry) GetEligibleUnits(
			string side,
			string mode,
			Func<string, bool> isActorBlocked = null,
			string techLevel = null,
			Ruleset rules = null)
		{
			var normalizedMode = NormalizeMode(mode);
			var infantryOnly = string.Equals(techLevel, "infantryonly", StringComparison.OrdinalIgnoreCase);

			var tanks = new List<StartingUnitCandidate>(1);
			var infantry = new List<StartingUnitCandidate>(2);

			void TryAdd(string actorName, int defaultCost, bool isTank)
			{
				if (isTank && infantryOnly)
					return;

				if (IsStartingActorBlocked(actorName, normalizedMode, isActorBlocked))
					return;

				if (rules != null && !rules.Actors.ContainsKey(actorName))
					return;

				var cost = ResolveActorCost(actorName, defaultCost, rules);
				if (cost <= 0)
					return;

				var candidate = new StartingUnitCandidate(actorName, cost, isTank);
				if (isTank)
					tanks.Add(candidate);
				else
					infantry.Add(candidate);
			}

			if (normalizedMode == "duel")
			{
				// MPDuel.ini / MPDuelMD.ini: Attack Dogs only (AllowedToStartInMultiplayer=yes on DOG/ADOG).
				TryAdd("dog", DefaultDogCost, isTank: false);
				return (tanks, infantry);
			}

			var isYuri = string.Equals(side, "Yuri", StringComparison.OrdinalIgnoreCase);
			var isAllies = string.Equals(side, "Allies", StringComparison.OrdinalIgnoreCase);
			var isSoviets = string.Equals(side, "Soviets", StringComparison.OrdinalIgnoreCase);

			if (isYuri)
			{
				TryAdd("ltnk", DefaultLasherCost, isTank: true);
				TryAdd("init", DefaultInitiateCost, isTank: false);
				if (normalizedMode == "megawealth")
					TryAdd("yeng", DefaultEngineerCost, isTank: false);
			}
			else if (isAllies)
			{
				TryAdd("mtnk", DefaultGrizzlyCost, isTank: true);
				TryAdd("e1", DefaultGiCost, isTank: false);
				if (normalizedMode == "megawealth")
					TryAdd("engineer", DefaultEngineerCost, isTank: false);
			}
			else if (isSoviets)
			{
				TryAdd("htnk", DefaultRhinoCost, isTank: true);
				TryAdd("e2", DefaultConscriptCost, isTank: false);
				if (normalizedMode == "megawealth")
					TryAdd("engineer", DefaultEngineerCost, isTank: false);
			}
			else
			{
				// Dynamic 4th+ side (e.g. Foehn Revolt / Mental Omega / custom mod sides)
				var (dynTanks, dynInfantry) = RA2SideRegistry.GetDynamicStartingUnits(side);
				foreach (var t in dynTanks)
					TryAdd(t, DefaultGrizzlyCost, isTank: true);
				foreach (var inf in dynInfantry)
					TryAdd(inf, DefaultGiCost, isTank: false);

				if (normalizedMode == "megawealth")
					TryAdd("engineer", DefaultEngineerCost, isTank: false);

				// Safe fallback if a dynamic side defined no starting units
				if (tanks.Count == 0 && infantry.Count == 0)
				{
					TryAdd("htnk", DefaultRhinoCost, isTank: true);
					TryAdd("e2", DefaultConscriptCost, isTank: false);
				}
			}

			return (tanks, infantry);
		}

		/// <summary>
		/// Faithful port of YR average cost &amp; budget calculation:
		/// averages all eligible starting unit types across the distinct participating sides with
		/// retail half-up integer rounding: avg = (totalCost + eligibleCount / 2) / eligibleCount, budget = count * avg.
		/// </summary>
		public static int CalculateStartingBudget(
			int count,
			string side,
			IEnumerable<string> participatingSides,
			string mode,
			Func<string, bool> isActorBlocked = null,
			string techLevel = null,
			Ruleset rules = null)
		{
			if (count <= 0)
				return 0;

			var distinctSides = new List<string>(3);
			var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			if (participatingSides != null)
			{
				foreach (var s in participatingSides)
				{
					if (!string.IsNullOrEmpty(s) && seen.Add(s))
						distinctSides.Add(s);
				}
			}

			if (distinctSides.Count == 0 && !string.IsNullOrEmpty(side))
				distinctSides.Add(side);

			var totalCost = 0;
			var eligibleCount = 0;

			foreach (var s in distinctSides)
			{
				var (tanks, infantry) = GetEligibleUnits(s, mode, isActorBlocked, techLevel, rules);
				foreach (var t in tanks)
				{
					totalCost += t.Cost;
					eligibleCount++;
				}

				foreach (var inf in infantry)
				{
					totalCost += inf.Cost;
					eligibleCount++;
				}
			}

			if (eligibleCount == 0)
				return 0;

			// Exact RA2/YR rounding: (totalCost + eligibleCount / 2) / eligibleCount.
			var averageCost = (totalCost + eligibleCount / 2) / eligibleCount;
			return count * averageCost;
		}

		/// <summary>
		/// Faithful port of original RA2 / YR Populate_Units loop:
		/// spends tanks while remaining &gt; initialBudget / 3, then infantry until remaining &lt;= 0,
		/// stopping early after 20 failed placement attempts (leaving remainingBudget &gt; 0 to be refunded via Give_Money).
		/// </summary>
		public static void PopulateUnits(
			int initialBudget,
			IReadOnlyList<StartingUnitCandidate> tanks,
			IReadOnlyList<StartingUnitCandidate> infantry,
			Func<int, int> randomNext,
			Func<StartingUnitCandidate, bool> trySpawnUnit,
			out int remainingBudget)
		{
			remainingBudget = initialBudget;
			if (remainingBudget <= 0)
				return;

			var attemptsLeft = MaxSpawnAttempts;
			var infantryThreshold = initialBudget / 3;

			while (remainingBudget > 0 && attemptsLeft > 0)
			{
				StartingUnitCandidate candidate;
				if (remainingBudget > infantryThreshold && tanks.Count > 0)
					candidate = tanks[randomNext(tanks.Count)];
				else if (infantry.Count > 0)
					candidate = infantry[randomNext(infantry.Count)];
				else
					break;

				if (trySpawnUnit(candidate))
					remainingBudget -= candidate.Cost;
				else
					attemptsLeft--;
			}
		}

		public static IEnumerable<string> StartingRosterForMode(
			int count,
			string side,
			IEnumerable<string> participatingSides,
			string mode,
			bool hasYuriMcv)
		{
			return StartingRosterForMode(
				count,
				side,
				participatingSides,
				mode,
				hasYuriMcv,
				isActorBlocked: null,
				techLevel: null,
				rules: null,
				includeBases: true,
				randomNext: null);
		}

		public static IEnumerable<string> StartingRosterForMode(
			int count,
			string side,
			IEnumerable<string> participatingSides,
			string mode,
			bool hasYuriMcv,
			Func<string, bool> isActorBlocked,
			string techLevel = null,
			Ruleset rules = null,
			bool includeBases = true,
			Func<int, int> randomNext = null)
		{
			var normalizedMode = NormalizeMode(mode);
			var results = new List<string>();

			if (normalizedMode == "unholy" && includeBases)
				results.AddRange(UnholyExtraMcvs(side, hasYuriMcv, rules));

			var budget = CalculateStartingBudget(count, side, participatingSides, normalizedMode, isActorBlocked, techLevel, rules);
			var (tanks, infantry) = GetEligibleUnits(side, normalizedMode, isActorBlocked, techLevel, rules);

			// For static lobby previews (randomNext == null), deterministically alternate across eligible candidates
			// so multi-entry pools (e.g. Megawealth infantry + Engineer) show a stable representative mix.
			var deterministicPick = 0;
			Func<int, int> selector = randomNext ?? (max => max <= 1 ? 0 : deterministicPick++ % max);

			PopulateUnits(
				budget,
				tanks,
				infantry,
				selector,
				candidate =>
				{
					results.Add(candidate.ActorName);
					return true;
				},
				out _);

			return results;
		}

		internal static IEnumerable<string> StartingRoster(int count, string side, IEnumerable<string> participatingSides)
		{
			return StartingRosterForMode(count, side, participatingSides, "battle", hasYuriMcv: false);
		}
	}
}
