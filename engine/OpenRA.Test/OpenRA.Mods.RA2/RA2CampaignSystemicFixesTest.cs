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
using OpenRA.Graphics;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.RA2.Campaign;
using OpenRA.Mods.RA2.FileFormats.Mpr;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Mods.RA2.Widgets.Logic;
using OpenRA.Primitives;

namespace OpenRA.Test
{
	[TestFixture]
	public class RA2CampaignSystemicFixesTest
	{
		static DirectoryInfo FindRepoRoot()
		{
			var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mods", "ra2", "mod.yaml")))
				dir = dir.Parent;
			Assert.That(dir, Is.Not.Null, "Could not locate repository root containing mods/ra2/mod.yaml.");
			return dir;
		}

		[Test]
		public void CampaignLaunchesAtFastSpeedAndUsesClassic15TickEventUnits()
		{
			Assert.That(RA2CampaignBrowserLogic.DefaultCampaignGameSpeed, Is.EqualTo("fast"));
			Assert.That(RA2CampaignEngine.ClassicEventTicksPerUnit, Is.EqualTo(15));

			var root = FindRepoRoot();
			var browserSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Widgets", "Logic", "RA2CampaignBrowserLogic.cs"));
			Assert.That(browserSrc, Does.Not.Contain("option gamespeed fastest"));
			Assert.That(browserSrc, Does.Contain("DefaultCampaignGameSpeed"));

			var eventsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Events.cs"));
			Assert.That(eventsSrc, Does.Contain("ev.Param2Int * ClassicEventTicksPerUnit"));
			Assert.That(eventsSrc, Does.Contain("currentTick / ClassicEventTicksPerUnit >= ev.Param2Int"));

			var teamsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Teams.cs"));
			Assert.That(teamsSrc, Does.Contain("step.Argument * ClassicEventTicksPerUnit"));
			Assert.That(teamsSrc, Does.Contain("Math.Max(1, step.Argument) * ClassicEventTicksPerUnit"));
		}

		[Test]
		public void YuriGattlingCannonAndPsychicTowerStayActiveUnderLowPower()
		{
			var root = FindRepoRoot();
			var yrStructs = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "rules", "yuri-structures.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);

			var yaggun = yrStructs["yaggun"].ToDictionary();
			Assert.That(yaggun.ContainsKey("GrantConditionOnPowerState@LOWPOWER"), Is.False);
			var yaggunAtk = yaggun["AttackTurreted"].ToDictionary();
			Assert.That(yaggunAtk["PauseOnCondition"].Value, Is.EqualTo("power-outage"));

			var yapsyt = yrStructs["yapsyt"].ToDictionary();
			Assert.That(yapsyt.ContainsKey("GrantConditionOnPowerState@LOWPOWER"), Is.False);
			Assert.That(yapsyt["AttackOmni"].ToDictionary()["PauseOnCondition"].Value, Is.EqualTo("power-outage"));
			Assert.That(yapsyt["MindController"].ToDictionary()["PauseOnCondition"].Value, Is.EqualTo("power-outage"));
			Assert.That(yapsyt["WithIdleOverlay@lights"].ToDictionary()["PauseOnCondition"].Value, Is.EqualTo("power-outage"));

			// Powered=yes Yuri structures must still pause on lowpower.
			var yagntc = yrStructs["yagntc"].ToDictionary();
			Assert.That(yagntc["YrGeneticMutatorPower"].ToDictionary()["PauseOnCondition"].Value, Does.Contain("lowpower"));
		}

		[Test]
		public void AirbornePlaneMotionStartsInFlightAndLineEventsIncludeAircraft()
		{
			var motion = new RA2PlaneMotion(new JumpjetPosition(0, 0, 200), 0);
			Assert.That(motion.Phase, Is.EqualTo(RA2PlanePhase.Parked));
			Assert.That(motion.Throttle, Is.EqualTo(0.0));

			motion.StartInFlight();
			Assert.That(motion.Phase, Is.EqualTo(RA2PlanePhase.Flight));
			Assert.That(motion.Throttle, Is.EqualTo(1.0));

			var root = FindRepoRoot();
			var dynamicsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Traits", "RA2PlaneDynamics.cs"));
			Assert.That(dynamicsSrc, Does.Contain("Motion.StartInFlight();"));

			var eventsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Events.cs"));
			Assert.That(eventsSrc, Does.Contain("!actor.Info.HasTraitInfo<MobileInfo>() && !actor.Info.HasTraitInfo<AircraftInfo>()"));

			var teamsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Teams.cs"));
			Assert.That(teamsSrc, Does.Contain("ResolveInitialTeamFacing("));
			Assert.That(teamsSrc, Does.Contain("HandleCompletedAircraftTeam("));
		}

		[Test]
		public void CampaignFlashScheduleProducesClearVisiblePulseDuration()
		{
			var (tmCount, tmInterval) = RA2CampaignEngine.ResolveFlashSchedule(75);
			Assert.That(tmInterval, Is.EqualTo(8));
			Assert.That(tmCount, Is.EqualTo(10));
			Assert.That(tmCount * tmInterval, Is.GreaterThanOrEqualTo(75));

			var (ppCount, ppInterval) = RA2CampaignEngine.ResolveFlashSchedule(60);
			Assert.That(ppInterval, Is.EqualTo(8));
			Assert.That(ppCount, Is.EqualTo(8));

			// Ensure FlashTarget overload with holdHalfInterval exists.
			var ctor = typeof(FlashTarget).GetConstructor(new[]
			{
				typeof(Actor), typeof(Color), typeof(float), typeof(int), typeof(int), typeof(int), typeof(bool)
			});
			Assert.That(ctor, Is.Not.Null);

			var root = FindRepoRoot();
			var actionsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Actions.cs"));
			Assert.That(actionsSrc, Does.Contain("holdHalfInterval: true"));
		}

		[Test]
		public void MprRulesOverrideMapperCapsExcessiveSightAtRa2Max11Cells()
		{
			const string Ini = """
[GTGCAN]
Sight=64
""";
			var doc = MprIniReader.Parse(Ini);
			var profile = new MprActorRuleProfile(
				"gtgcan",
				new Dictionary<string, Dictionary<string, string>>
				{
					["RevealsShroud"] = new() { ["Range"] = "6c0" }
				});
			var catalog = new MprRulesCatalog(
				knownActors: new[] { "gtgcan" },
				tilesets: System.Array.Empty<MprTilesetInfo>(),
				actorProfiles: new Dictionary<string, MprActorRuleProfile> { ["gtgcan"] = profile });

			var warnings = new List<string>();
			var overrides = MprRulesOverrideMapper.BuildOverrides(doc, catalog, "yr-allies-01.map", warnings.Add);

			var gtgcanNode = overrides.ActorRuleNodes.Single(n => n.Key == "gtgcan");
			var reveals = gtgcanNode.Value.Nodes.Single(n => n.Key == "RevealsShroud");
			var range = reveals.Value.Nodes.Single(n => n.Key == "Range").Value.Value;

			Assert.That(range, Is.EqualTo("11c0"));
			Assert.That(warnings.Any(w => w.Contains("clamped to 11")), Is.True);

			var root = FindRepoRoot();
			var actionsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Actions.cs"));
			Assert.That(actionsSrc, Does.Contain("CollectRevealCellsAround("));
			Assert.That(actionsSrc, Does.Contain("CollectRevealZoneCells("));
		}

		[Test]
		public void CampaignAnimationResolverMapsAction41AndAction88EffectsToExistingSequences()
		{
			var expected = new Dictionary<string, string>
			{
				{ "H2O_EXP1", "huge_watersplash" },
				{ "H2O_EXP2", "large_watersplash" },
				{ "H2O_EXP3", "small_watersplash" },
				{ "WAKE1", "small_watersplash" },
				{ "GUNFIRE", "piffpiff" },
				{ "DEATH_E", "small_explosion" },
				{ "NAMISL_HD", "nuke_explosion" },
				{ "MONEY", "ionring" },
				{ "XGRYSML1", "tiny_grey_explosion" },
			};

			var root = FindRepoRoot();
			var miscSeq = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "sequences", "misc.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			var explosionSeqs = miscSeq["explosion"].ToDictionary();

			foreach (var (rawAnim, expectedSeq) in expected)
			{
				var resolved = RA2CampaignEngine.ResolveCampaignExplosionSequence(rawAnim);
				Assert.That(resolved, Is.EqualTo(expectedSeq), rawAnim);
				Assert.That(explosionSeqs.ContainsKey(resolved), Is.True, $"Sequence explosion.{resolved} missing from misc.yaml");
			}

			var actionsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Actions.cs"));
			Assert.That(actionsSrc, Does.Contain("case 88:"));
			Assert.That(actionsSrc, Does.Contain("PlayCampaignAnimationAt(act.Param1Int, animCell);"));
		}

		[Test]
		public void CivilianInfantryUsesClassicSpeedWithoutDoublePanicSpeed()
		{
			var root = FindRepoRoot();
			var defaults = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "rules", "defaults.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);

			var civ = defaults["^CivilianInfantry"].ToDictionary();
			Assert.That(civ["Mobile"].ToDictionary()["Speed"].Value, Is.EqualTo("60"));
			Assert.That(civ["ScaredyCat"].ToDictionary()["PanicSpeedModifier"].Value, Is.EqualTo("100"));
		}

		[Test]
		public void AllStructuresWithRallyPointUseRa2RallyPointLines()
		{
			var root = FindRepoRoot();
			var ruleFiles = Directory.GetFiles(Path.Combine(root.FullName, "mods", "ra2", "rules"), "*.yaml")
				.Concat(Directory.GetFiles(Path.Combine(root.FullName, "mods", "yr", "rules"), "*.yaml"));

			var checkedCount = 0;
			foreach (var file in ruleFiles)
			{
				foreach (var actorNode in MiniYaml.FromFile(file))
				{
					var traits = actorNode.Value.ToDictionary();
					if (!traits.TryGetValue("RallyPoint", out var rallyNode))
						continue;

					checkedCount++;
					var rallyFields = rallyNode.ToDictionary();
					Assert.That(traits.ContainsKey("WithRa2RallyPointLines"), Is.True,
						$"{actorNode.Key} in {Path.GetFileName(file)} is missing WithRa2RallyPointLines.");
					Assert.That(rallyFields.ContainsKey("Image") && string.IsNullOrEmpty(rallyFields["Image"].Value), Is.True,
						$"{actorNode.Key} in {Path.GetFileName(file)} must clear RallyPoint.Image so the default flag does not appear.");
					Assert.That(rallyFields.ContainsKey("LineWidth") && rallyFields["LineWidth"].Value == "0", Is.True,
						$"{actorNode.Key} in {Path.GetFileName(file)} must set RallyPoint.LineWidth: 0.");
				}
			}

			Assert.That(checkedCount, Is.GreaterThanOrEqualTo(14));
		}

		[Test]
		public void DynamicCampaignBoundsEliminateBottomLetterboxBlackBarsOnTallMonitors()
		{
			// Dinosaur Island (yr-soviet-01 Action 40) is ~990px tall on a 1080p viewport (1752x1056 visible).
			var zoomed1080p = Viewport.CalculateDynamicBoundsMinimumZoom(1f, 2f, new Size(3180, 990), new Size(1752, 1056), 1f);
			Assert.That(zoomed1080p, Is.EqualTo(1056f / 990f).Within(0.001f));
			Assert.That(1056f / zoomed1080p, Is.LessThanOrEqualTo(990.1f));

			// Full-size maps keep normal baseMinZoom untouched.
			var normalMap = Viewport.CalculateDynamicBoundsMinimumZoom(1f, 2f, new Size(3180, 2400), new Size(1752, 1056), 1f);
			Assert.That(normalMap, Is.EqualTo(1f));

			// Extreme 4K monitor clamps safely at MaxZoom.
			var clamped4k = Viewport.CalculateDynamicBoundsMinimumZoom(1f, 2f, new Size(3180, 990), new Size(3600, 2136), 1f);
			Assert.That(clamped4k, Is.EqualTo(2f));

			var root = FindRepoRoot();
			var engineSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.cs"));
			Assert.That(engineSrc, Does.Contain("var topPad = y <= 6 ? 4 : 0;"));
		}

		[Test]
		public void Ra2BootCampIsEnabledInRa2OnlyAndAbsentFromYurisRevenge()
		{
			var root = FindRepoRoot();
			var ra2Missions = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "missions.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			Assert.That(ra2Missions.ContainsKey("Boot Camp"), Is.True);
			var bootCampEntries = ra2Missions["Boot Camp"].Nodes.Select(n => n.Key).ToArray();
			Assert.That(bootCampEntries, Is.EqualTo(new[] { "bootcamp-01", "bootcamp-02" }));

			var yrMissions = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "missions.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			Assert.That(yrMissions.ContainsKey("Boot Camp"), Is.False);

			var inputsJson = File.ReadAllText(Path.Combine(root.FullName, "mods", "ra2", "installer", "campaign-inputs.json"));
			Assert.That(inputsJson, Does.Contain("\"bootcamp-01\""));
			Assert.That(inputsJson, Does.Contain("\"trn01t.map\""));
			Assert.That(inputsJson, Does.Contain("\"bootcamp-02\""));
			Assert.That(inputsJson, Does.Contain("\"trn02t.map\""));

			Assert.That(File.Exists(Path.Combine(root.FullName, "mods", "ra2", "installer", "campaign-metadata", "bootcamp-01", "rules.yaml")), Is.True);
			Assert.That(File.Exists(Path.Combine(root.FullName, "mods", "ra2", "installer", "campaign-metadata", "bootcamp-01", "mission.lua")), Is.True);
			Assert.That(File.Exists(Path.Combine(root.FullName, "mods", "ra2", "installer", "campaign-metadata", "bootcamp-02", "rules.yaml")), Is.True);
			Assert.That(File.Exists(Path.Combine(root.FullName, "mods", "ra2", "installer", "campaign-metadata", "bootcamp-02", "mission.lua")), Is.True);
		}

		[Test]
		public void CampaignProgressLocksSubsequentMissionsPersistsVictoryAndSupportsTestUnlock()
		{
			var tempDir = Path.Combine(Path.GetTempPath(), "openra2_camp_prog_" + System.Guid.NewGuid().ToString("N"));
			var tempFile = Path.Combine(tempDir, "campaign-progress.json");
			try
			{
				var ordered = new[] { "yr-soviet-01", "yr-soviet-02", "yr-soviet-03" };
				var progress = new RA2CampaignProgress(tempFile);

				// Fresh save: only mission 1 is unlocked.
				Assert.That(progress.IsMissionUnlocked("yr", ordered, 0), Is.True);
				Assert.That(progress.IsMissionUnlocked("yr", ordered, 1), Is.False);
				Assert.That(progress.IsMissionUnlocked("yr", ordered, 2), Is.False);
				Assert.That(progress.GetDefaultSelectedIndex("yr", ordered), Is.EqualTo(0));

				// Winning mission 1 records completion and unlocks mission 2 permanently on disk.
				progress.RecordMissionVictory("yr", "yr-soviet-01", "yr-soviet-02", "normal");
				progress.Save();

				var reloaded = new RA2CampaignProgress(tempFile);
				Assert.That(reloaded.GetCompletedDifficulty("yr", "yr-soviet-01"), Is.EqualTo("normal"));
				Assert.That(reloaded.IsMissionUnlocked("yr", ordered, 0), Is.True);
				Assert.That(reloaded.IsMissionUnlocked("yr", ordered, 1), Is.True);
				Assert.That(reloaded.IsMissionUnlocked("yr", ordered, 2), Is.False);
				Assert.That(reloaded.GetDefaultSelectedIndex("yr", ordered), Is.EqualTo(1));

				// Unlock All for Test unlocks every mission and toggling off restores normal progression lock.
				reloaded.UnlockAllForTest = true;
				Assert.That(reloaded.IsMissionUnlocked("yr", ordered, 2), Is.True);
				reloaded.UnlockAllForTest = false;
				Assert.That(reloaded.IsMissionUnlocked("yr", ordered, 2), Is.False);
			}
			finally
			{
				if (Directory.Exists(tempDir))
					Directory.Delete(tempDir, recursive: true);
			}
		}

		[Test]
		public void TacticalCommandDeckCampaignUiHasMissionListUnlockAllButtonAndNoBlueButtons()
		{
			var root = FindRepoRoot();
			var yaml = File.ReadAllText(Path.Combine(root.FullName, "mods", "ra2", "chrome", "campaign.yaml"));
			var selectStart = yaml.IndexOf("Container@CAMPAIGN_SELECT_ROOT:", System.StringComparison.Ordinal);
			var briefStart = yaml.IndexOf("Container@BRIEFING_ROOT:", System.StringComparison.Ordinal);
			Assert.That(selectStart, Is.GreaterThan(0));
			Assert.That(briefStart, Is.GreaterThan(selectStart));

			var selectBlock = yaml.Substring(selectStart, briefStart - selectStart);
			Assert.That(selectBlock, Does.Not.Contain("ra2-ingame-button-allies"));
			Assert.That(selectBlock, Does.Contain("RA2BattleScrollPanel@MISSION_LIST:"));
			Assert.That(selectBlock, Does.Contain("Button@UNLOCK_ALL_TEST_BUTTON:"));
			Assert.That(selectBlock, Does.Contain("Text: Unlock All for Test"));
			Assert.That(selectBlock, Does.Contain("Button@BOOTCAMP_SIDE_BUTTON:"));
			Assert.That(selectBlock, Does.Contain("Button@START_MISSION_BUTTON:"));

			var scoreSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Widgets", "Logic", "RA2CampaignScoreLogic.cs"));
			Assert.That(scoreSrc, Does.Contain("RA2CampaignProgress.RecordMissionVictoryGlobal("));
			Assert.That(scoreSrc, Does.Contain("RA2CampaignBrowserLogic.DefaultCampaignGameSpeed"));
		}
	}
}
