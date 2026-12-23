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
using System.Linq;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.RA2.Widgets.Logic
{
	public enum RA2MatchScoreBackgroundSide
	{
		Allies,
		Soviets,
		Yuri
	}

	public readonly struct RA2ScoreBackgroundAsset
	{
		public readonly string ShpName;
		public readonly string PalName;

		public RA2ScoreBackgroundAsset(string shpName, string palName)
		{
			ShpName = shpName;
			PalName = palName;
		}
	}

	public sealed class RA2MatchScorePlayerRow
	{
		public string Name;
		public string FactionInternalName;
		public int Team;
		public WinState WinState;
		public bool IsLocalPlayer;
		public int Kills;
		public int Losses;
		public int Built;
		public int Score;
		public int InfantryBuilt;
		public int VehiclesBuilt;
		public int AircraftBuilt;
		public int BuildingsBuilt;
		public int InfantryKilled;
		public int VehiclesKilled;
		public int AircraftKilled;
		public int BuildingsKilled;
		public int InfantryDead;
		public int VehiclesDead;
		public int AircraftDead;
		public int BuildingsDead;
		public int KillsCost;
		public int DeathsCost;
		public int Apm;
		public int VisionPercent;
		public int Earned;
		public int Spent;
		public int AssetsValue;
		public int CashAndResources;
		public int Harvesters;
	}

	public sealed class RA2MatchScoreTeamGroup
	{
		public int TeamNumber;
		public bool ShowHeader;
		public List<RA2MatchScorePlayerRow> Players = new();
	}

	public static class RA2MatchScoreCalculator
	{
		public const int HarvestPointsPerBail = 5;

		/// <summary>
		/// Computes final post-match score using classic RA2/YR rules:
		/// defeated players keep their clamped base point total (1.0x), while
		/// victorious players receive base + (base / 2) + random(base / 2, base) (2.0x to 2.5x).
		/// </summary>
		public static int ComputeFinalScore(int basePoints, bool isWinner, int winnerSeed)
		{
			var clamped = Math.Max(0, basePoints);
			if (!isWinner || clamped == 0)
				return clamped;

			var half = clamped / 2;
			var range = clamped - half;
			var bonusRoll = half;
			if (range > 0)
			{
				// Deterministic roll from match seed so score never flickers across UI refreshes.
				var rng = new Random(winnerSeed);
				bonusRoll = half + rng.Next(0, range + 1);
			}

			var total = (long)clamped + half + bonusRoll;
			return total > int.MaxValue ? int.MaxValue : (int)total;
		}

		public static int ComputeBaseScore(PlayerStatistics stats)
		{
			if (stats == null)
				return 0;

			return Math.Max(0, stats.KillPoints + stats.CapturePoints + stats.HarvestPoints);
		}

		public static int CreatePlayerScoreSeed(int worldTick, int clientIndex, int basePoints)
		{
			unchecked
			{
				var hash = 17;
				hash = (hash * 31) + worldTick;
				hash = (hash * 31) + clientIndex;
				hash = (hash * 31) + basePoints;
				return hash;
			}
		}

		public static RA2MatchScoreBackgroundSide ResolveBackgroundSide(string factionInternalName, string modId)
		{
			if (!string.IsNullOrEmpty(factionInternalName))
			{
				switch (factionInternalName.ToLowerInvariant())
				{
					case "yuri":
						return RA2MatchScoreBackgroundSide.Yuri;
					case "cuba":
					case "libya":
					case "iraq":
					case "russia":
					case "soviet":
					case "soviets":
						return RA2MatchScoreBackgroundSide.Soviets;
					case "america":
					case "germany":
					case "england":
					case "france":
					case "korea":
					case "allies":
					case "allied":
						return RA2MatchScoreBackgroundSide.Allies;
				}
			}

			if (!string.IsNullOrEmpty(modId) && modId.Equals("yr", StringComparison.OrdinalIgnoreCase))
				return RA2MatchScoreBackgroundSide.Yuri;

			return RA2MatchScoreBackgroundSide.Allies;
		}

		public static RA2ScoreBackgroundAsset GetBackgroundAsset(RA2MatchScoreBackgroundSide side)
		{
			return side switch
			{
				RA2MatchScoreBackgroundSide.Soviets => new RA2ScoreBackgroundAsset("mpsscrnl.shp", "mpsscrn.pal"),
				RA2MatchScoreBackgroundSide.Yuri => new RA2ScoreBackgroundAsset("mpyscrnl.shp", "mpyscrn.pal"),
				_ => new RA2ScoreBackgroundAsset("mpascrnl.shp", "mpascrn.pal")
			};
		}

		public static string FormatElapsedTime(int totalSeconds)
		{
			var clamped = Math.Clamp(totalSeconds, 0, (99 * 3600) + (59 * 60) + 59);
			var hours = clamped / 3600;
			var minutes = (clamped % 3600) / 60;
			var seconds = clamped % 60;
			return $"{hours:D2}:{minutes:D2}:{seconds:D2}";
		}

		public static string FormatRatio(int killsCost, int deathsCost)
		{
			if (deathsCost <= 0)
				return killsCost > 0 ? "INF" : "0.00";

			return ((float)killsCost / deathsCost).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
		}

		public static string FormatCurrency(int value)
		{
			return "$" + value.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
		}

		public static List<RA2MatchScoreTeamGroup> GroupAndSortPlayers(IEnumerable<RA2MatchScorePlayerRow> rows)
		{
			var list = rows?.ToList() ?? new List<RA2MatchScorePlayerRow>();
			var result = new List<RA2MatchScoreTeamGroup>();
			if (list.Count == 0)
				return result;

			var hasTeams = list.Any(r => r.Team > 0);
			if (!hasTeams)
			{
				var ffaGroup = new RA2MatchScoreTeamGroup
				{
					TeamNumber = 0,
					ShowHeader = false,
					Players = list
						.OrderByDescending(p => p.WinState == WinState.Won)
						.ThenByDescending(p => p.Score)
						.ThenByDescending(p => p.Kills)
						.ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
						.ToList()
				};
				result.Add(ffaGroup);
				return result;
			}

			var grouped = list
				.GroupBy(p => p.Team)
				.OrderBy(g => g.Key == 0 ? int.MaxValue : g.Key)
				.Select(g => new RA2MatchScoreTeamGroup
				{
					TeamNumber = g.Key,
					ShowHeader = true,
					Players = g
						.OrderByDescending(p => p.WinState == WinState.Won)
						.ThenByDescending(p => p.Score)
						.ThenByDescending(p => p.Kills)
						.ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
						.ToList()
				})
				.OrderByDescending(g => g.Players.Any(p => p.WinState == WinState.Won))
				.ThenByDescending(g => g.Players.Sum(p => (long)p.Score))
				.ThenBy(g => g.TeamNumber == 0 ? int.MaxValue : g.TeamNumber);

			result.AddRange(grouped);
			return result;
		}
	}
}
