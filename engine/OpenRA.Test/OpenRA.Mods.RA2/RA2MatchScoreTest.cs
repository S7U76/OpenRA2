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

using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Mods.RA2.Widgets.Logic;

namespace OpenRA.Test
{
	[TestFixture]
	public class RA2MatchScoreTest
	{
		static string RepoRoot
		{
			get
			{
				var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
				while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mods", "ra2", "mod.yaml")))
					dir = dir.Parent;

				return dir?.FullName ?? TestContext.CurrentContext.TestDirectory;
			}
		}

		[Test]
		public void FinalScoreMatchesClassicFormulaAndWinnerBonusBounds()
		{
			Assert.That(RA2MatchScoreCalculator.ComputeFinalScore(-500, false, 1), Is.EqualTo(0));
			Assert.That(RA2MatchScoreCalculator.ComputeFinalScore(-500, true, 1), Is.EqualTo(0));
			Assert.That(RA2MatchScoreCalculator.ComputeFinalScore(0, true, 42), Is.EqualTo(0));

			// Defeated player keeps exact base score (1.0x)
			Assert.That(RA2MatchScoreCalculator.ComputeFinalScore(10000, false, 99), Is.EqualTo(10000));

			// Winner receives base + (base / 2) + random(base / 2, base) => strictly in [2.0x, 2.5x]
			const int BasePoints = 12340;
			var minExpected = BasePoints + (BasePoints / 2) + (BasePoints / 2);
			var maxExpected = BasePoints + (BasePoints / 2) + BasePoints;
			var observed = new HashSet<int>();

			for (var seed = 0; seed < 200; seed++)
			{
				var score = RA2MatchScoreCalculator.ComputeFinalScore(BasePoints, true, seed);
				Assert.That(score, Is.InRange(minExpected, maxExpected));
				observed.Add(score);
			}

			// Deterministic for identical seed, and varies across distinct seeds
			var deterministicA = RA2MatchScoreCalculator.ComputeFinalScore(BasePoints, true, 1337);
			var deterministicB = RA2MatchScoreCalculator.ComputeFinalScore(BasePoints, true, 1337);
			Assert.That(deterministicA, Is.EqualTo(deterministicB));
			Assert.That(observed.Count, Is.GreaterThan(10));
		}

		[Test]
		public void BackgroundSideAndAssetSelectionMatchFactionAndMod()
		{
			Assert.That(RA2MatchScoreCalculator.ResolveBackgroundSide("america", "ra2"), Is.EqualTo(RA2MatchScoreBackgroundSide.Allies));
			Assert.That(RA2MatchScoreCalculator.ResolveBackgroundSide("korea", "yr"), Is.EqualTo(RA2MatchScoreBackgroundSide.Allies));
			Assert.That(RA2MatchScoreCalculator.ResolveBackgroundSide("russia", "ra2"), Is.EqualTo(RA2MatchScoreBackgroundSide.Soviets));
			Assert.That(RA2MatchScoreCalculator.ResolveBackgroundSide("iraq", "yr"), Is.EqualTo(RA2MatchScoreBackgroundSide.Soviets));
			Assert.That(RA2MatchScoreCalculator.ResolveBackgroundSide("yuri", "yr"), Is.EqualTo(RA2MatchScoreBackgroundSide.Yuri));
			Assert.That(RA2MatchScoreCalculator.ResolveBackgroundSide(null, "yr"), Is.EqualTo(RA2MatchScoreBackgroundSide.Yuri));
			Assert.That(RA2MatchScoreCalculator.ResolveBackgroundSide(null, "ra2"), Is.EqualTo(RA2MatchScoreBackgroundSide.Allies));

			var allies = RA2MatchScoreCalculator.GetBackgroundAsset(RA2MatchScoreBackgroundSide.Allies);
			var soviets = RA2MatchScoreCalculator.GetBackgroundAsset(RA2MatchScoreBackgroundSide.Soviets);
			var yuri = RA2MatchScoreCalculator.GetBackgroundAsset(RA2MatchScoreBackgroundSide.Yuri);

			Assert.That(allies.ShpName, Is.EqualTo("mpascrnl.shp"));
			Assert.That(allies.PalName, Is.EqualTo("mpascrn.pal"));
			Assert.That(soviets.ShpName, Is.EqualTo("mpsscrnl.shp"));
			Assert.That(soviets.PalName, Is.EqualTo("mpsscrn.pal"));
			Assert.That(yuri.ShpName, Is.EqualTo("mpyscrnl.shp"));
			Assert.That(yuri.PalName, Is.EqualTo("mpyscrn.pal"));
		}

		[Test]
		public void GroupAndSortSupportsSixTeamsAndFfa()
		{
			var sixTeamRows = Enumerable.Range(1, 6).Select(t => new RA2MatchScorePlayerRow
			{
				Name = $"Commander {t}",
				Team = t,
				WinState = t == 4 ? WinState.Won : WinState.Lost,
				Score = t * 1000,
				Kills = t * 5
			}).ToList();

			var teamGroups = RA2MatchScoreCalculator.GroupAndSortPlayers(sixTeamRows);
			Assert.That(teamGroups.Count, Is.EqualTo(6));
			Assert.That(teamGroups.All(g => g.ShowHeader), Is.True);
			Assert.That(teamGroups[0].TeamNumber, Is.EqualTo(4), "Winning team should appear first.");
			Assert.That(teamGroups[1].TeamNumber, Is.EqualTo(6), "Remaining teams should sort by descending team score.");
			Assert.That(teamGroups[5].TeamNumber, Is.EqualTo(1));

			var ffaRows = Enumerable.Range(1, 8).Select(i => new RA2MatchScorePlayerRow
			{
				Name = $"Player {i}",
				Team = 0,
				WinState = i == 3 ? WinState.Won : WinState.Lost,
				Score = i * 500
			}).ToList();

			var ffaGroups = RA2MatchScoreCalculator.GroupAndSortPlayers(ffaRows);
			Assert.That(ffaGroups.Count, Is.EqualTo(1));
			Assert.That(ffaGroups[0].ShowHeader, Is.False);
			Assert.That(ffaGroups[0].Players.Count, Is.EqualTo(8));
			Assert.That(ffaGroups[0].Players[0].Name, Is.EqualTo("Player 3"));
			Assert.That(ffaGroups[0].Players[1].Name, Is.EqualTo("Player 8"));
		}

		[Test]
		public void FormattingHelpersHandleEdgeCases()
		{
			Assert.That(RA2MatchScoreCalculator.FormatElapsedTime(0), Is.EqualTo("00:00:00"));
			Assert.That(RA2MatchScoreCalculator.FormatElapsedTime(1122), Is.EqualTo("00:18:42"));
			Assert.That(RA2MatchScoreCalculator.FormatElapsedTime(999999), Is.EqualTo("99:59:59"));
			Assert.That(RA2MatchScoreCalculator.FormatRatio(0, 0), Is.EqualTo("0.00"));
			Assert.That(RA2MatchScoreCalculator.FormatRatio(2500, 0), Is.EqualTo("INF"));
			Assert.That(RA2MatchScoreCalculator.FormatRatio(3000, 1500), Is.EqualTo("2.00"));
			Assert.That(RA2MatchScoreCalculator.FormatCurrency(42500), Is.EqualTo("$42,500"));
		}

		[Test]
		public void CategoryCountersAndTotalsStayConsistent()
		{
			var row = new RA2MatchScorePlayerRow
			{
				InfantryBuilt = 14,
				VehiclesBuilt = 9,
				AircraftBuilt = 3,
				BuildingsBuilt = 11,
				InfantryKilled = 20,
				VehiclesKilled = 12,
				AircraftKilled = 4,
				BuildingsKilled = 7,
				InfantryDead = 8,
				VehiclesDead = 5,
				AircraftDead = 2,
				BuildingsDead = 3
			};
			row.Built = row.InfantryBuilt + row.VehiclesBuilt + row.AircraftBuilt + row.BuildingsBuilt;
			row.Kills = row.InfantryKilled + row.VehiclesKilled + row.AircraftKilled + row.BuildingsKilled;
			row.Losses = row.InfantryDead + row.VehiclesDead + row.AircraftDead + row.BuildingsDead;

			Assert.That(row.Built, Is.EqualTo(37));
			Assert.That(row.Kills, Is.EqualTo(43));
			Assert.That(row.Losses, Is.EqualTo(18));
		}

		[Test]
		public void MatchScoreChromeAndRulesAreProperlyRegistered()
		{
			var chromePath = Path.Combine(RepoRoot, "mods", "ra2", "chrome", "match-score.yaml");
			Assert.That(File.Exists(chromePath), Is.True, "match-score.yaml must exist.");

			var nodes = MiniYaml.FromFile(chromePath);
			Assert.That(nodes.Any(n => n.Key == "Container@RA2_MATCH_SCORE"), Is.True);

			var ra2Mod = File.ReadAllText(Path.Combine(RepoRoot, "mods", "ra2", "mod.yaml"));
			var yrMod = File.ReadAllText(Path.Combine(RepoRoot, "mods", "yr", "mod.yaml"));
			Assert.That(ra2Mod, Does.Contain("ra2|chrome/match-score.yaml"));
			Assert.That(yrMod, Does.Contain("ra2|chrome/match-score.yaml"));

			var playerYaml = File.ReadAllText(Path.Combine(RepoRoot, "mods", "ra2", "rules", "player.yaml"));
			Assert.That(playerYaml, Does.Contain("PlayerExperience:"));

			var defaultsYaml = File.ReadAllText(Path.Combine(RepoRoot, "mods", "ra2", "rules", "defaults.yaml"));
			Assert.That(defaultsYaml, Does.Contain("PlayerExperienceModifier: 100"));
		}

		[Test]
		public void DefenseTurretsLowPowerOverlaysAndBattleLabDepthStayFixed()
		{
			var yuriRules = File.ReadAllText(Path.Combine(RepoRoot, "mods", "yr", "rules", "yuri-structures.yaml"));
			Assert.That(yuriRules, Does.Contain("VisualOffset: 0, 5"), "Gattling Cannon turret must align flush with its pedestal without drooping.");
			Assert.That(yuriRules, Does.Contain("TurretPivotOffset: -56"), "Gattling Cannon turret pivot must stay centered over its pedestal across facings.");
			Assert.That(yuriRules, Does.Not.Contain("RequiresCondition: !build-incomplete && !lowpower && !power-outage"),
				"Yuri structure overlays must pause on low power rather than disappearing.");

			var yuriSeq = File.ReadAllText(Path.Combine(RepoRoot, "mods", "yr", "sequences", "yuri-structures.yaml"));
			Assert.That(yuriSeq, Does.Contain("Offset: -15, -37, 50"));
			Assert.That(yuriSeq, Does.Contain("DepthSpriteOffset: -30, 0"));

			var sovietSeq = File.ReadAllText(Path.Combine(RepoRoot, "mods", "ra2", "sequences", "soviet-structures.yaml"));
			Assert.That(sovietSeq, Does.Contain("Offset: 0, -9, 20"), "Sentry Gun native-turret must align flush with nglasr.shp.");

			var sovietRules = File.ReadAllText(Path.Combine(RepoRoot, "mods", "ra2", "rules", "soviet-structures.yaml"));
			Assert.That(sovietRules, Does.Not.Contain("Offset: 320,0,0"), "Sentry Gun Turreted offset must stay centered.");

			var scoreLogic = File.ReadAllText(Path.Combine(RepoRoot, "OpenRA.Mods.RA2", "Widgets", "Logic", "RA2MatchScoreLogic.cs"));
			Assert.That(scoreLogic, Does.Not.Contain("!p.Spectating"), "Ended-match players have Spectating==true; filter by Playable instead.");
			Assert.That(scoreLogic, Does.Not.Contain("!localPlayer.Spectating"), "Ended-match localPlayer has Spectating==true; check Playable instead.");
		}

		[Test]
		public void PsychicSensorAndPsychicRevealAreConfiguredFaithfully()
		{
			var origin = new WPos(0, 0, 0);
			var range = WDist.FromCells(15);
			Assert.That(Ra2PsychicSensor.IsTargetWithinSensorRange(origin, new WPos(10 * 1024, 0, 2048), range), Is.True);
			Assert.That(Ra2PsychicSensor.IsTargetWithinSensorRange(origin, new WPos(15 * 1024, 0, 0), range), Is.True);
			Assert.That(Ra2PsychicSensor.IsTargetWithinSensorRange(origin, new WPos(16 * 1024, 0, 0), range), Is.False);

			var sovietRules = File.ReadAllText(Path.Combine(RepoRoot, "mods", "ra2", "rules", "soviet-structures.yaml"));
			Assert.That(sovietRules, Does.Contain("Ra2PsychicSensor:"));

			var yuriRules = File.ReadAllText(Path.Combine(RepoRoot, "mods", "yr", "rules", "yuri-structures.yaml"));
			Assert.That(yuriRules, Does.Contain("SpawnActorPower@PSYCHICREVEAL:"));
			Assert.That(yuriRules, Does.Contain("DeploySound: spsyreve.wav"));

			var yuriMisc = File.ReadAllText(Path.Combine(RepoRoot, "mods", "yr", "sequences", "yuri-misc.yaml"));
			Assert.That(yuriMisc, Does.Contain("Filename: psyricon.shp"));
		}
	}
}
