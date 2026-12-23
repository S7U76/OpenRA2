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
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using NUnit.Framework;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.FileFormats.Mpr;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Mods.RA2.Widgets.Logic;
using OpenRA.Traits;

namespace OpenRA.Test
{
	[TestFixture]
	public class RA2GameModesTest
	{
		static string FindRepoRoot()
		{
			var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
			while (dir != null)
			{
				if (Directory.Exists(Path.Combine(dir.FullName, "mods", "ra2"))
					&& Directory.Exists(Path.Combine(dir.FullName, "mods", "yr")))
					return dir.FullName;
				dir = dir.Parent;
			}

			return null;
		}

		[Test]
		public void UnholyAllianceSpawnsTwoMcvsInRa2AndThreeInYr()
		{
			var ra2Allies = RA2SpawnStartingUnitsInfo.StartingRosterForMode(0, "Allies", new[] { "Allies", "Soviets" }, "unholy", hasYuriMcv: false).ToArray();
			Assert.That(ra2Allies, Is.EqualTo(new[] { "smcv" }));

			var ra2Soviets = RA2SpawnStartingUnitsInfo.StartingRosterForMode(0, "Soviets", new[] { "Allies", "Soviets" }, "unholy", hasYuriMcv: false).ToArray();
			Assert.That(ra2Soviets, Is.EqualTo(new[] { "amcv" }));

			var yrAllies = RA2SpawnStartingUnitsInfo.StartingRosterForMode(0, "Allies", new[] { "Allies", "Soviets", "Yuri" }, "unholy", hasYuriMcv: true).ToArray();
			Assert.That(yrAllies, Is.EqualTo(new[] { "smcv", "pcv" }));

			var yrYuri = RA2SpawnStartingUnitsInfo.StartingRosterForMode(0, "Yuri", new[] { "Allies", "Soviets", "Yuri" }, "unholy", hasYuriMcv: true).ToArray();
			Assert.That(yrYuri, Is.EqualTo(new[] { "amcv", "smcv" }));
		}

		[Test]
		public void DuelSpawnsOnlyAttackDogs()
		{
			var dogs = RA2SpawnStartingUnitsInfo.StartingRosterForMode(5, "Allies", new[] { "Allies", "Soviets" }, "duel", hasYuriMcv: false).ToArray();
			Assert.That(dogs.Length, Is.EqualTo(5));
			Assert.That(dogs.All(u => u == "dog"), Is.True);
		}

		[Test]
		public void MegawealthIncludesFactionEngineersInEligibleInfantryPool()
		{
			// MPMW.ini / MPMWMD.ini add Engineer/SEngineer/YEngineer (cost 500) to AllowedToStartInMultiplayer=yes.
			// Average cost for Allies + Soviets: (700 + 200 + 500 + 900 + 100 + 500 + 3) / 6 = 483.
			var alliedSovietBudget = RA2SpawnStartingUnitsInfo.CalculateStartingBudget(
				4, "Allies", new[] { "Allies", "Soviets" }, "megawealth");
			Assert.That(alliedSovietBudget, Is.EqualTo(4 * 483));

			// Allies + Yuri: (700 + 200 + 500 + 700 + 200 + 500 + 3) / 6 = 467.
			var alliedYuriBudget = RA2SpawnStartingUnitsInfo.CalculateStartingBudget(
				4, "Yuri", new[] { "Allies", "Yuri" }, "megawealth");
			Assert.That(alliedYuriBudget, Is.EqualTo(4 * 467));

			// Tanks spend down to initialBudget / 3 first, then infantry phase picks from [e1, engineer] or [init, yeng].
			var alliedRoster = RA2SpawnStartingUnitsInfo.StartingRosterForMode(
				4, "Allies", new[] { "Allies", "Soviets" }, "megawealth", hasYuriMcv: false).ToArray();
			Assert.That(alliedRoster, Does.Contain("mtnk"));
			Assert.That(alliedRoster, Does.Contain("engineer"));
			Assert.That(alliedRoster[0], Is.EqualTo("mtnk"), "Megawealth spawns tanks before the infantry/engineer phase.");

			var yuriRoster = RA2SpawnStartingUnitsInfo.StartingRosterForMode(
				4, "Yuri", new[] { "Allies", "Yuri" }, "megawealth", hasYuriMcv: true).ToArray();
			Assert.That(yuriRoster, Does.Contain("ltnk"));
			Assert.That(yuriRoster, Does.Contain("yeng"));
			Assert.That(yuriRoster[0], Is.EqualTo("ltnk"));
		}

		[Test]
		public void ParticipatingSidesAverageCostIncludesYuriAndHalfUpRounding()
		{
			// Single sides: Allies (700+200)/2 = 450, Soviets (900+100)/2 = 500, Yuri (700+200)/2 = 450.
			Assert.That(RA2SpawnStartingUnitsInfo.CalculateStartingBudget(1, "Allies", new[] { "Allies" }, "battle"), Is.EqualTo(450));
			Assert.That(RA2SpawnStartingUnitsInfo.CalculateStartingBudget(1, "Soviets", new[] { "Soviets" }, "battle"), Is.EqualTo(500));
			Assert.That(RA2SpawnStartingUnitsInfo.CalculateStartingBudget(1, "Yuri", new[] { "Yuri" }, "battle"), Is.EqualTo(450));

			// Mixed pairs: Allies+Soviets = (1900+2)/4 = 475; Allies+Yuri = (1800+2)/4 = 450 (not 475!).
			Assert.That(RA2SpawnStartingUnitsInfo.CalculateStartingBudget(1, "Allies", new[] { "Allies", "Soviets" }, "battle"), Is.EqualTo(475));
			Assert.That(RA2SpawnStartingUnitsInfo.CalculateStartingBudget(1, "Allies", new[] { "Allies", "Yuri" }, "battle"), Is.EqualTo(450));

			// All three sides: (700+200 + 900+100 + 700+200) = 2800 / 6 -> half-up rounding (2800 + 3) / 6 = 467!
			Assert.That(RA2SpawnStartingUnitsInfo.CalculateStartingBudget(1, "Allies", new[] { "Allies", "Soviets", "Yuri" }, "battle"), Is.EqualTo(467));
			Assert.That(RA2SpawnStartingUnitsInfo.CalculateStartingBudget(10, "Yuri", new[] { "Allies", "Soviets", "Yuri" }, "battle"), Is.EqualTo(4670));
		}

		[Test]
		public void NavalWarAndInfantryOnlyTechLevelExcludeTanksWhileMeatGrinderKeepsBasicTanks()
		{
			// MPNaval.ini / MPNavalMD.ini set TechLevel=11 on MTNK/HTNK/LTNK -> infantry only.
			// Allies + Soviets + Yuri Naval War avg = (200 + 100 + 200 + 1) / 3 = 167.
			var navalAvg = RA2SpawnStartingUnitsInfo.CalculateStartingBudget(1, "Allies", new[] { "Allies", "Soviets", "Yuri" }, "navalwar");
			Assert.That(navalAvg, Is.EqualTo(167));

			var navalAllies = RA2SpawnStartingUnitsInfo.StartingRosterForMode(4, "Allies", new[] { "Allies", "Soviets" }, "navalwar", hasYuriMcv: false).ToArray();
			Assert.That(navalAllies, Is.Not.Empty);
			Assert.That(navalAllies.All(u => u == "e1"), Is.True, "Naval War must not spawn tanks.");

			// Infantry-only tech level excludes tanks even in Battle mode.
			var infOnlyAllies = RA2SpawnStartingUnitsInfo.StartingRosterForMode(
				4, "Allies", new[] { "Allies", "Soviets" }, "battle", hasYuriMcv: false,
				isActorBlocked: null, techLevel: "infantryonly").ToArray();
			Assert.That(infOnlyAllies, Is.Not.Empty);
			Assert.That(infOnlyAllies.All(u => u == "e1"), Is.True);

			// MPMeat.ini / MPMeatMD.ini do NOT block basic MTNK/HTNK/LTNK (only high-tech units & MCVs).
			var meatAllies = RA2SpawnStartingUnitsInfo.StartingRosterForMode(4, "Allies", new[] { "Allies", "Soviets" }, "meatgrind", hasYuriMcv: false).ToArray();
			Assert.That(meatAllies, Does.Contain("mtnk"));

			// Custom actor block predicate filters out any blocked starting unit cleanly.
			var customBlocked = RA2SpawnStartingUnitsInfo.StartingRosterForMode(
				4, "Soviets", new[] { "Soviets" }, "battle", hasYuriMcv: false,
				isActorBlocked: a => a == "htnk").ToArray();
			Assert.That(customBlocked, Is.Not.Empty);
			Assert.That(customBlocked.All(u => u == "e2"), Is.True);
		}

		[Test]
		public void PopulateUnitsStopsAfter20FailedAttemptsAndLeavesRemainingBudgetForRefund()
		{
			var (tanks, infantry) = RA2SpawnStartingUnitsInfo.GetEligibleUnits("Allies", "battle");
			const int Budget = 1800; // 4 * 450

			// Succeed on first tank (-700 -> 1100 remaining), then fail every subsequent placement.
			var spawnCalls = 0;
			var spawned = new List<string>();
			RA2SpawnStartingUnitsInfo.PopulateUnits(
				Budget,
				tanks,
				infantry,
				_ => 0,
				candidate =>
				{
					spawnCalls++;
					if (spawnCalls == 1)
					{
						spawned.Add(candidate.ActorName);
						return true;
					}

					return false;
				},
				out var remaining);

			Assert.That(spawned, Is.EqualTo(new[] { "mtnk" }));
			Assert.That(spawnCalls, Is.EqualTo(1 + RA2SpawnStartingUnitsInfo.MaxSpawnAttempts),
				"Must stop after exactly 20 failed placement attempts.");
			Assert.That(remaining, Is.EqualTo(1100),
				"Unspent budget after placement failure must be returned for GiveCash refund.");
		}

		[Test]
		public void InitialStanceAndBasesOffAndLobbyOptionsMatchRetailRa2()
		{
			// YR: human = MISSION_GUARD (Defend), AI = MISSION_GUARD_AREA (AttackAnything).
			Assert.That(RA2SpawnStartingUnitsInfo.InitialStanceForPlayer(isBot: false), Is.EqualTo(UnitStance.Defend));
			Assert.That(RA2SpawnStartingUnitsInfo.InitialStanceForPlayer(isBot: true), Is.EqualTo(UnitStance.AttackAnything));

			// Bases = Off omits Unholy extra MCVs while still spawning support units.
			var unholyNoBases = RA2SpawnStartingUnitsInfo.StartingRosterForMode(
				2, "Allies", new[] { "Allies", "Soviets" }, "unholy", hasYuriMcv: false,
				isActorBlocked: null, includeBases: false).ToArray();
			Assert.That(unholyNoBases, Does.Not.Contain("smcv"));
			Assert.That(unholyNoBases, Does.Not.Contain("amcv"));
			Assert.That(unholyNoBases, Does.Contain("mtnk"));

			// ILobbyOptions exposes Bases (default true) and Initial Veteran (default false).
			var modTranslationField = typeof(TranslationProvider).GetField("modTranslation", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
			var previousTranslation = modTranslationField.GetValue(null);
			try
			{
				if (previousTranslation == null)
					modTranslationField.SetValue(null, new Translation("en", "", _ => { }));

				var fakeMap = (MapPreview)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(MapPreview));
				var innerField = typeof(MapPreview).GetField("innerData", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
				innerField.SetValue(fakeMap, System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(innerField.FieldType));
				ILobbyOptions lobbyOptionsProvider = new RA2SpawnStartingUnitsInfo();
				var opts = lobbyOptionsProvider.LobbyOptions(fakeMap).ToDictionary(o => o.Id);
				Assert.That(opts.ContainsKey(RA2SpawnStartingUnitsInfo.BasesLobbyOptionId), Is.True);
				Assert.That(opts[RA2SpawnStartingUnitsInfo.BasesLobbyOptionId].DefaultValue, Is.EqualTo(true.ToString()));
				Assert.That(opts.ContainsKey(RA2SpawnStartingUnitsInfo.InitialVeteranLobbyOptionId), Is.True);
				Assert.That(opts[RA2SpawnStartingUnitsInfo.InitialVeteranLobbyOptionId].DefaultValue, Is.EqualTo(false.ToString()));
			}
			finally
			{
				modTranslationField.SetValue(null, previousTranslation);
			}
		}

		[Test]
		public void PlaceUnitTriesCenterThenExactEightCompassRingClockwise()
		{
			var center = new CPos(20, 20);
			var rngCalls = 0;

			// Center free: places at center without touching RNG.
			var foundCenter = RA2SpawnStartingUnitsInfo.TryFindPlaceUnitCell(
				center,
				RA2SpawnStartingUnitsInfo.SupportUnitStartRadius,
				_ => true,
				max => { rngCalls++; return 0; },
				0, 100, 0, 100,
				out var centerResult);

			Assert.That(foundCenter, Is.True);
			Assert.That(centerResult, Is.EqualTo(center));
			Assert.That(rngCalls, Is.EqualTo(0));

			// Center occupied: starts at random dir = 6 (West: -4, 0), sweeps clockwise 6 -> 7 -> 0 -> 1 ...
			var visited = new List<CPos>();
			var expected = new[]
			{
				new CPos(16, 20), // dir 6
				new CPos(16, 16), // dir 7
				new CPos(20, 16), // dir 0
				new CPos(24, 16), // dir 1
			};

			var foundRing = RA2SpawnStartingUnitsInfo.TryFindPlaceUnitCell(
				center,
				RA2SpawnStartingUnitsInfo.SupportUnitStartRadius,
				c =>
				{
					if (c == center)
						return false;
					visited.Add(c);
					return c == new CPos(24, 16);
				},
				max => max == 8 ? 6 : 0,
				0, 100, 0, 100,
				out var ringResult);

			Assert.That(foundRing, Is.True);
			Assert.That(ringResult, Is.EqualTo(new CPos(24, 16)));
			Assert.That(visited, Is.EqualTo(expected));
		}

		[Test]
		public void PlaceUnitPassOneJittersAndExpandsRadiusWhenRingBlocked()
		{
			var center = new CPos(30, 30);
			var exactRing4 = new HashSet<CPos>
			{
				new(30, 26), new(34, 26), new(34, 30), new(34, 34),
				new(30, 34), new(26, 34), new(26, 30), new(26, 26),
			};

			// Block center and all 8 exact compass cells at radius 4; pass 1 jitters dir 0 (30, 26) by (+1, -1) -> (31, 25).
			var rngQueue = new Queue<int>(new[]
			{
				0,       // initial dir = 0 -> (30, 26)
				1, 25,   // dx = 1, roll 25 < 50 -> +1 => x = 31
				1, 75,   // dy = 1, roll 75 >= 50 -> -1 => y = 25
			});

			var foundJitter = RA2SpawnStartingUnitsInfo.TryFindPlaceUnitCell(
				center,
				RA2SpawnStartingUnitsInfo.SupportUnitStartRadius,
				c => c != center && !exactRing4.Contains(c),
				_ => rngQueue.Count > 0 ? rngQueue.Dequeue() : 0,
				0, 100, 0, 100,
				out var jitterResult);

			Assert.That(foundJitter, Is.True);
			Assert.That(jitterResult, Is.EqualTo(new CPos(31, 25)));

			// Block everything within Chebyshev distance <= 4 -> must expand to radius 5 on exact compass point (30, 25).
			var foundRadius5 = RA2SpawnStartingUnitsInfo.TryFindPlaceUnitCell(
				center,
				RA2SpawnStartingUnitsInfo.SupportUnitStartRadius,
				c => Math.Max(Math.Abs(c.X - center.X), Math.Abs(c.Y - center.Y)) >= 5,
				_ => 0,
				0, 100, 0, 100,
				out var radius5Result);

			Assert.That(foundRadius5, Is.True);
			Assert.That(radius5Result, Is.EqualTo(new CPos(30, 25)));
		}

		[Test]
		public void PlaceUnitNeverSelectsCenterDuringRingScanAndStopsAtRadius32()
		{
			var center = new CPos(10, 10);
			var centerChecks = 0;

			// Even if startRadius == 1 and pass 1 jitters (10, 9) by (0, +1) back to (10, 10), center must be skipped in ring loop.
			var rngQueue = new Queue<int>(new[]
			{
				0,      // dir 0 -> (10, 9)
				0, 0,   // dx = 0
				1, 10,  // dy = +1 -> back to (10, 10)
			});

			var found = RA2SpawnStartingUnitsInfo.TryFindPlaceUnitCell(
				center,
				RA2SpawnStartingUnitsInfo.BaseFallbackStartRadius,
				c =>
				{
					if (c == center)
					{
						centerChecks++;
						return false;
					}

					return false;
				},
				_ => rngQueue.Count > 0 ? rngQueue.Dequeue() : 0,
				0, 100, 0, 100,
				out _);

			Assert.That(found, Is.False);
			Assert.That(centerChecks, Is.EqualTo(1), "Center should only be tested once before the ring loop.");
		}

		[Test]
		public void MprMapMapperResolvesRetailGameModesToCategories()
		{
			static string Resolve(string gameMode)
			{
				var ini = $"[Basic]\nName=Test\nGameMode={gameMode}\n";
				using var ms = new MemoryStream(Encoding.ASCII.GetBytes(ini));
				var doc = MprIniReader.Parse(ms, "test.mpr", null);
				return MprMapMapper.ResolveCategories(doc.GetSectionOrNull("Basic"));
			}

			Assert.That(Resolve("standard"), Is.EqualTo("Conquest"));
			Assert.That(Resolve("megawealth"), Is.EqualTo("Megawealth"));
			Assert.That(Resolve("duel"), Is.EqualTo("Duel"));
			Assert.That(Resolve("standard, meatgrind, navalwar"), Is.EqualTo("Conquest, MeatGrinder, NavalWar"));
			Assert.That(Resolve("standard, teamgame"), Is.EqualTo("Conquest, TeamGame"));
			Assert.That(Resolve(""), Is.EqualTo("Conquest"));
		}

		[Test]
		public void BattleModeOptionIdsAndCategoriesRoundTrip()
		{
			var pairs = new[]
			{
				(RA2BattleMode.Battle, "battle", "Conquest"),
				(RA2BattleMode.TeamGame, "teamgame", "TeamGame"),
				(RA2BattleMode.FreeForAll, "freeforall", "Conquest"),
				(RA2BattleMode.UnholyAlliance, "unholy", "Conquest"),
				(RA2BattleMode.Megawealth, "megawealth", "Megawealth"),
				(RA2BattleMode.Duel, "duel", "Duel"),
				(RA2BattleMode.MeatGrinder, "meatgrind", "MeatGrinder"),
				(RA2BattleMode.NavalWar, "navalwar", "NavalWar"),
			};

			foreach (var (mode, optId, cat) in pairs)
			{
				Assert.That(RA2CustomizeBattleLogic.ModeToOptionId(mode), Is.EqualTo(optId));
				Assert.That(RA2CustomizeBattleLogic.OptionIdToMode(optId), Is.EqualTo(mode));
				Assert.That(RA2CustomizeBattleLogic.RequiredCategory(mode), Is.EqualTo(cat));
			}
		}

		[Test]
		public void Ra2AndYrModeRulesRemainStrictlySeparated()
		{
			var root = FindRepoRoot();
			if (root == null)
				Assert.Ignore("Repository root not found.");

			var ra2WorldYaml = File.ReadAllText(Path.Combine(root, "mods", "ra2", "rules", "world.yaml"));
			var yrWorldYaml = File.ReadAllText(Path.Combine(root, "mods", "yr", "rules", "yuri-world.yaml"));

			Assert.That(ra2WorldYaml, Does.Contain("RA2GameModeRules:"));
			Assert.That(ra2WorldYaml, Does.Contain("megawealth: Megawealth"));
			Assert.That(ra2WorldYaml, Does.Contain("meatgrind: Meat Grinder"));
			Assert.That(ra2WorldYaml, Does.Contain("navalwar: Naval War"));
			Assert.That(ra2WorldYaml, Does.Not.Contain("teamgame:"), "RA2 must not contain YR-exclusive Team Game mode.");
			Assert.That(ra2WorldYaml, Does.Not.Contain("yarefn"), "RA2 blocked list must not reference YR actors.");

			Assert.That(yrWorldYaml, Does.Contain("RA2GameModeRules:"));
			Assert.That(yrWorldYaml, Does.Contain("teamgame: Team Game"));
			Assert.That(yrWorldYaml, Does.Contain("yarefn"));
			Assert.That(yrWorldYaml, Does.Contain("yappet"));

			var ra2MapsDir = Path.Combine(root, "mods", "ra2", "maps");
			var yrMapsDir = Path.Combine(root, "mods", "yr", "maps");
			Assert.That(Directory.GetFiles(ra2MapsDir, "*.yrm"), Is.Empty, "mods/ra2/maps must never contain .yrm files.");
			Assert.That(Directory.GetFiles(ra2MapsDir, "*.mpr"), Is.Empty, "mods/ra2/maps must not ship retail .mpr files in the Zero-EA repo.");
			if (Directory.Exists(yrMapsDir))
				Assert.That(Directory.GetFiles(yrMapsDir, "*.yrm"), Is.Empty, "mods/yr/maps must not ship retail .yrm files in the Zero-EA repo.");

			var ra2MprRecipes = JsonSerializer.Deserialize<string[]>(
				File.ReadAllText(Path.Combine(root, "mods", "ra2", "installer", "ra2-mpr-inputs.json")));
			var yrYrmRecipes = JsonSerializer.Deserialize<string[]>(
				File.ReadAllText(Path.Combine(root, "mods", "yr", "installer", "yr-yrm-inputs.json")));
			Assert.That(ra2MprRecipes, Is.Not.Null);
			Assert.That(yrYrmRecipes, Is.Not.Null);
			Assert.That(ra2MprRecipes.Count(id => id.EndsWith("mw", StringComparison.OrdinalIgnoreCase)), Is.GreaterThanOrEqualTo(18));
			Assert.That(ra2MprRecipes.Count(id => id.EndsWith("du", StringComparison.OrdinalIgnoreCase)), Is.GreaterThanOrEqualTo(11));
			Assert.That(yrYrmRecipes.Length, Is.GreaterThanOrEqualTo(150));
			Assert.That(yrYrmRecipes.Count(id => id.EndsWith("mw", StringComparison.OrdinalIgnoreCase)), Is.GreaterThanOrEqualTo(25));
			Assert.That(yrYrmRecipes.Count(id => id.EndsWith("du", StringComparison.OrdinalIgnoreCase)), Is.GreaterThanOrEqualTo(11));
		}
	}
}
