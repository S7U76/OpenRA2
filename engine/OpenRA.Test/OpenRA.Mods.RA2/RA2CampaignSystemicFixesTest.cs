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
			Assert.That(eventsSrc, Does.Contain("world.ActorsWithTrait<Mobile>()"));
			Assert.That(eventsSrc, Does.Contain("world.ActorsWithTrait<Aircraft>()"));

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
			Assert.That(engineSrc, Does.Contain("y * 2 - 5"));
			Assert.That(engineSrc, Does.Contain("(y + h) * 2 + 3"));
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

		[Test]
		public void YuriGattlingCannonAlignmentMuzzleAndAirWeaponAreFaithful()
		{
			var root = FindRepoRoot();
			var yrStructs = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "rules", "yuri-structures.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			var yaggun = yrStructs["yaggun"].ToDictionary();

			Assert.That(yaggun["RevealsShroud"].ToDictionary()["Range"].Value, Is.EqualTo("12c0"));
			var voxel = yaggun["WithRa2VoxelUnit"].ToDictionary();
			Assert.That(voxel.ContainsKey("VisualOffset"), Is.False);
			Assert.That(voxel["TurretPivotOffset"].Value, Is.EqualTo("-56"));
			Assert.That(voxel["AnimateTurretWhileFiring"].Value, Is.EqualTo("true"));
			Assert.That(voxel["AimTurretPitch"].Value, Is.EqualTo("true"));
			Assert.That(yaggun.ContainsKey("WithMuzzleOverlay"), Is.True);
			Assert.That(yaggun["Armament@primary"].ToDictionary()["MuzzleSequence"].Value, Is.EqualTo("muzzle"));
			Assert.That(yaggun["Armament@primary2"].ToDictionary()["MuzzleSequence"].Value, Is.EqualTo("muzzle-stage2"));
			Assert.That(yaggun["Armament@primary3"].ToDictionary()["MuzzleSequence"].Value, Is.EqualTo("muzzle-stage3"));
			Assert.That(yaggun["Armament@secondary"].ToDictionary()["Weapon"].Value, Is.EqualTo("YrGattlingCannonAir"));
			Assert.That(yaggun["Armament@secondary"].ToDictionary()["MuzzleSequence"].Value, Is.EqualTo("muzzle"));
			Assert.That(yaggun["Armament@secondary3"].ToDictionary()["MuzzleSequence"].Value, Is.EqualTo("muzzle-stage3"));
			Assert.That(yaggun["YrGattling"].ToDictionary()["StageReloadModifiers"].Value, Is.EqualTo("100, 50, 25"));
			Assert.That(yaggun["YrGattling"].ToDictionary()["StageConditions"].Value, Is.EqualTo("gattling-s1, gattling-s2, gattling-s3"));

			var yrStructSeqs = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "sequences", "yuri-structures.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			Assert.That(yrStructSeqs["yaggun"].ToDictionary()["Inherits@Muzzle"].Value, Is.EqualTo("^WithMachineGunMuzzle"));
			Assert.That(yrStructSeqs["yaggun"].ToDictionary()["muzzle-stage2"].ToDictionary()["Filename"].Value, Is.EqualTo("gunfire.shp"));
			Assert.That(yrStructSeqs["yaggun"].ToDictionary()["muzzle-stage3"].ToDictionary()["Filename"].Value, Is.EqualTo("vtmuzzle.shp"));

			var yrVehSeqs = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "sequences", "yuri-vehicles.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			Assert.That(yrVehSeqs["ytnk"].ToDictionary()["Inherits@Muzzle"].Value, Is.EqualTo("^WithMachineGunMuzzle"));

			var yrWeapons = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "weapons", "yuri-weapons.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			var gattAir = yrWeapons["YrGattlingAir"].ToDictionary();
			Assert.That(gattAir["Projectile"].ToDictionary()["Blockable"].Value, Is.EqualTo("false"));
			Assert.That(gattAir["Warhead@2Eff"].ToDictionary()["ValidTargets"].Value, Does.Contain("Air"));

			var gattCannAir = yrWeapons["YrGattlingCannonAir"].ToDictionary();
			Assert.That(gattCannAir["Range"].Value, Is.EqualTo("12c0"));
			Assert.That(gattCannAir["Warhead@1Dam"].ToDictionary()["Damage"].Value, Is.EqualTo("30"));
		}

		[Test]
		public void CampaignTimingEnableTriggerIdempotenceAndSmoothCameraPanWork()
		{
			// Smooth camera pan steps monotonically and reaches target cleanly.
			var start = new WPos(0, 0, 0);
			var target = new WPos(3000, 4000, 0); // horizontal distance = 5000
			var slowPos = RA2CampaignEngine.StepCameraPan(start, target, speedParam: 1, out var slowReached);
			var fastPos = RA2CampaignEngine.StepCameraPan(start, target, speedParam: 4, out var fastReached);
			Assert.That(slowReached, Is.False);
			Assert.That(fastReached, Is.False);
			Assert.That((fastPos - start).HorizontalLength, Is.GreaterThan((slowPos - start).HorizontalLength));

			var cur = start;
			var steps = 0;
			var reached = false;
			while (!reached && steps < 100)
			{
				cur = RA2CampaignEngine.StepCameraPan(cur, target, speedParam: 2, out reached);
				steps++;
			}

			Assert.That(reached, Is.True);
			Assert.That(cur, Is.EqualTo(target));
			Assert.That(steps, Is.InRange(5, 20));

			var root = FindRepoRoot();
			var actionsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Actions.cs"));
			Assert.That(actionsSrc, Does.Contain("!etr.Destroyed && !etr.Enabled"));
			Assert.That(actionsSrc, Does.Contain("StartCameraPan("));
			Assert.That(actionsSrc, Does.Contain("world.IsLoadingGameSave"));

			var radarSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Widgets", "Logic", "RA2RadarDisplayLogic.cs"));
			Assert.That(radarSrc, Does.Contain("campaign?.HasFreeRadar == true"));
		}

		[Test]
		public void CampaignBaseNodesLinkedTriggersAuditGapsAndTechOverridesWork()
		{
			const string SampleCampaignIni = """
[CampaignMeta]
Ra2Width=65
Ra2Height=120
PlayerHouse=Americans
HouseBaseIndex=14

[Basic]
Player=Americans
FreeRadar=yes

[Houses]
0=Americans
1=Confederation

[Americans]
Country=Americans
PlayerControl=yes
NodeCount=0

[Confederation]
Country=Confederation
PlayerControl=no
NodeCount=2
000=YAPPPT,46,69
001=GAPOWR,0,0

[Triggers]
T1=Americans,T2,HeadTrigger,0,1,1,1,0
T2=Americans,T3,MidTrigger,0,1,1,1,0
T3=Americans,<none>,TailTrigger,0,1,1,1,0

[Events]
T1=1,13,0,5
T2=1,13,0,5
T3=1,13,0,5

[Actions]
T1=0
T2=0
T3=0

[Tags]
TAG_CHAIN=2,LinkedChain,T1
""";
			using var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(SampleCampaignIni));
			var parsed = RA2CampaignData.Load(ms, mapWidth: 65, mapHeight: 240);

			Assert.That(parsed.FreeRadar, Is.True);
			Assert.That(parsed.HousesByName["Confederation"].BaseNodes.Count, Is.EqualTo(1), "Valid BaseNode must parse while invalid (0,0) node is skipped.");
			Assert.That(parsed.HousesByName["Confederation"].BaseNodes[0].ActorType, Is.EqualTo("yapppt"));

			var trigToTag = RA2CampaignEngine.BuildTriggerToTagMap(parsed);
			Assert.That(trigToTag["T1"], Is.EqualTo("TAG_CHAIN"));
			Assert.That(trigToTag["T2"], Is.EqualTo("TAG_CHAIN"));
			Assert.That(trigToTag["T3"], Is.EqualTo("TAG_CHAIN"));

			// Audit gaps closed across all 40 missions.
			Assert.That(RA2CampaignEngine.SupportedActionTypes.Contains(89), Is.True);
			Assert.That(RA2CampaignEngine.SupportedScriptActions.Contains(18), Is.True);

			// Action 106 tech override extraction skips factories and negations.
			var extracted = RA2CampaignTechOverrides.ExtractUnlockPrerequisites(
				new[] { "~naweap", "naradr", "~vehicles.russia", "~!aircraft.korea", "~aircraft.korea" }).ToArray();
			Assert.That(extracted, Is.EqualTo(new[] { "naradr", "vehicles.russia", "aircraft.korea" }));

			var root = FindRepoRoot();
			var aiYaml = File.ReadAllText(Path.Combine(root.FullName, "mods", "ra2", "rules", "ai.yaml"));
			Assert.That(aiYaml, Does.Contain("Bots: ra2_easy, ra2_medium, ra2_brutal, ra2_ultimate, campaign"));
			Assert.That(aiYaml, Does.Contain("RequiresCondition: enable-harvester-bot"));

			var campaignRules = File.ReadAllText(Path.Combine(root.FullName, "mods", "ra2", "rules", "campaign-rules.yaml"));
			Assert.That(campaignRules, Does.Contain("RA2CampaignTechOverrides:"));

			var eventsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Events.cs"));
			Assert.That(eventsSrc, Does.Contain("Array.Clear(tr.EventDelayTicks, 0, tr.EventDelayTicks.Length);"));
			Assert.That(eventsSrc, Does.Contain("primaryTagByTriggerId.TryGetValue("));

			var teamsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Teams.cs"));
			Assert.That(teamsSrc, Does.Contain("case 18:"));
			Assert.That(teamsSrc, Does.Contain("deploy.Undeploy();"));
		}

		[Test]
		public void CampaignBuildingTypesTableDeduplicatesAndYaggunTurretHasZeroVerticalOffset()
		{
			const string SampleIni = """
[CampaignMeta]
Ra2Width=64
Ra2Height=64

[BuildingTypesTable]
0=GAPOWR
1=NAPSYA
2=GACNST
3=NAPSYA
4=CALUNR02
5=CAPOWR01
""";
			using var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(SampleIni));
			var parsed = RA2CampaignData.Load(ms, mapWidth: 64, mapHeight: 128);

			// Duplicate NAPSYA must not shift later building indices (matches YR Find_Or_Allocate).
			Assert.That(parsed.BuildingTypeByIndex.Count, Is.EqualTo(5));
			Assert.That(parsed.BuildingTypeByIndex[0], Is.EqualTo("gapowr"));
			Assert.That(parsed.BuildingTypeByIndex[1], Is.EqualTo("napsya"));
			Assert.That(parsed.BuildingTypeByIndex[2], Is.EqualTo("gacnst"));
			Assert.That(parsed.BuildingTypeByIndex[3], Is.EqualTo("calunr02"));
			Assert.That(parsed.BuildingTypeByIndex[4], Is.EqualTo("capowr01"));

			var root = FindRepoRoot();
			var yuriStructs = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "rules", "yuri-structures.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			var yaggunVoxel = yuriStructs["yaggun"].ToDictionary()["WithRa2VoxelUnit"].ToDictionary();
			Assert.That(yaggunVoxel["TurretPivotOffset"].Value, Is.EqualTo("-56"));
			Assert.That(yaggunVoxel.ContainsKey("VisualOffset"), Is.False);

			// Campaign diplomacy must keep ambient/utility houses passive while preserving combat custom houses.
			Assert.That(RA2CampaignEngine.IsPassiveHouseName("Neutral", "Neutral"), Is.True);
			Assert.That(RA2CampaignEngine.IsPassiveHouseName("Civie1 House", "Civilian"), Is.True);
			Assert.That(RA2CampaignEngine.IsPassiveHouseName("PowerHouse", "PowerHouse Country"), Is.True);
			Assert.That(RA2CampaignEngine.IsPassiveHouseName("BridgeHouse", "Bridge Country"), Is.True);
			Assert.That(RA2CampaignEngine.IsPassiveHouseName("CivilianArmy", "Civilian"), Is.False);
			Assert.That(RA2CampaignEngine.IsPassiveHouseName("Soviet2House", "Soviet2 Country"), Is.False);
			Assert.That(RA2CampaignEngine.IsPassiveHouseName("PPTFHouse", "PPTF Country"), Is.False);
			Assert.That(RA2CampaignEngine.IsPassiveHouseName("PPADHouse", "PPAD Country"), Is.False);
			Assert.That(RA2CampaignEngine.IsPassiveHouseName("Special", "Special"), Is.False);
		}

		[Test]
		public void CampaignScriptAction49DefeatBuildingFilterAndGrandCannonDownhillPitchWork()
		{
			var root = FindRepoRoot();

			// 1. ScriptAction 49 (Success), 53 (Gather at enemy), 54 (Gather at base), and 55 (Iron Curtain Me)
			// must advance cleanly without sending base-defense teams into Hunt or flashing them.
			var teamsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Teams.cs"));
			Assert.That(teamsSrc, Does.Contain("case 49: // Success"));
			Assert.That(teamsSrc, Does.Contain("case 54: // Gather at friendly base"));
			Assert.That(teamsSrc, Does.Contain("case 55: // Iron Curtain Me"));
			Assert.That(teamsSrc, Does.Not.Contain("case 49: // Attack enemy base / Hunt"));
			Assert.That(teamsSrc, Does.Not.Contain("case 54: // FlashTeam"));

			// 2. CountHouseBuildings must exclude insignificant civilian/tech props lacking MustBeDestroyedInfo (e.g. cabarr02).
			var snapshotsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Snapshots.cs"));
			Assert.That(snapshotsSrc, Does.Contain("a.Info.HasTraitInfo<MustBeDestroyedInfo>()"));

			// 3. Grand Cannon downhill pitch must never depress below horizontal (pitchStep <= 8),
			// while flat/uphill shots preserve upward ballistic elevation (pitchStep < 8).
			var downhillAngle = Ra2DefenseAim.CannonPitch(distance: 1500, height: -400, range: 7680);
			var downhillStep = ((downhillAngle + 1024) >> 11) & 31;
			Assert.That(downhillStep, Is.LessThanOrEqualTo(8));

			var steepCliffAngle = Ra2DefenseAim.CannonPitch(distance: 1000, height: -600, range: 7680);
			var steepCliffStep = ((steepCliffAngle + 1024) >> 11) & 31;
			Assert.That(steepCliffStep, Is.LessThanOrEqualTo(8));

			var uphillAngle = Ra2DefenseAim.CannonPitch(distance: 2500, height: 300, range: 3840);
			var uphillStep = ((uphillAngle + 1024) >> 11) & 31;
			Assert.That(uphillStep, Is.LessThan(8));

			// AssetGenerator must also pivot gtgcanbarl around its trunnion (20, 0, 34).
			var retailVoxelsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.AssetGenerator", "RetailVoxels.cs"));
			Assert.That(retailVoxelsSrc, Does.Contain("CreateTranslation(20f, 0f, 34f)"));

			// 4. Campaign tick performance & AI team cap guards against unbounded unit spam and per-tick O(N*M) scans.
			Assert.That(snapshotsSrc, Does.Contain("CountLivingAISpawnedForTeamType("));
			Assert.That(snapshotsSrc, Does.Contain("MaxAiHouseMobileUnits"));
			Assert.That(snapshotsSrc, Does.Contain("EnsureActorCountsFresh()"));
			Assert.That(snapshotsSrc, Does.Contain("FindProductionFactoryForTeam("));

			var eventsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Events.cs"));
			Assert.That(eventsSrc, Does.Contain("world.ActorsWithTrait<Aircraft>()"));

			// 5. YR campaign landmarks avoid snow placeholder SHPs, friendly Action 46 enters buildings,
			// mission timers use ClassicEventTicksPerUnit, and minimap movies trigger IncomingTransmission.
			var yrSeqs = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "sequences", "yr-campaign-actors.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			Assert.That(yrSeqs["calond05"].ToDictionary()["Defaults"].ToDictionary()["Filename"].Value, Is.EqualTo("cnlond05.shp"));
			Assert.That(yrSeqs["caegyp01"].ToDictionary()["Defaults"].ToDictionary()["Filename"].Value, Is.EqualTo("cgegyp01.shp"));
			Assert.That(yrSeqs["casydn02"].ToDictionary()["Defaults"].ToDictionary()["Filename"].Value, Is.EqualTo("cgsydn02.shp"));
			Assert.That(yrSeqs["camorr01"].ToDictionary()["Defaults"].ToDictionary()["Filename"].Value, Is.EqualTo("cgmorr01.shp"));
			Assert.That(yrSeqs["camorr02"].ToDictionary()["Defaults"].ToDictionary()["Filename"].Value, Is.EqualTo("cgmorr02.shp"));
			Assert.That(yrSeqs["casanf16"].ToDictionary()["Defaults"].ToDictionary()["Filename"].Value, Is.EqualTo("cnsanf16.shp"));
			Assert.That(yrSeqs["casanf16"].ToDictionary()["idle"].ToDictionary()["ShadowStart"].Value, Is.EqualTo("4"));
			Assert.That(yrSeqs["casanf16"].ToDictionary()["damaged-idle"].ToDictionary()["ShadowStart"].Value, Is.EqualTo("5"));

			Assert.That(teamsSrc, Does.Contain("var isFriendlyBuilding = target.Owner == team.Owner"));

			var actionsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Actions.cs"));
			Assert.That(actionsSrc, Does.Contain("act.Param1Int * ClassicEventTicksPerUnit"));
			Assert.That(actionsSrc, Does.Contain("TickEvaSpeechQueue()"));

			var radarSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Widgets", "Logic", "RA2RadarDisplayLogic.cs"));
			Assert.That(radarSrc, Does.Contain("\"IncomingTransmission\""));

			// 6. Campaign select removes Briefing button, Start Mission plays intro video first,
			// and RadarPings.Add uses classic shrinking square when UseClassicCombatAlerts is true.
			var campaignYaml = File.ReadAllText(Path.Combine(root.FullName, "mods", "ra2", "chrome", "campaign.yaml"));
			Assert.That(campaignYaml, Does.Not.Contain("Button@BRIEFING_BUTTON:"));

			var browserSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Widgets", "Logic", "RA2CampaignBrowserLogic.cs"));
			Assert.That(browserSrc, Does.Contain("startBtn.OnClick = StartSelectedMissionWithVideo;"));

			var classicPingsInfo = new OpenRA.Mods.Common.Traits.RadarPingsInfo();
			typeof(OpenRA.Mods.Common.Traits.RadarPingsInfo).GetField(nameof(OpenRA.Mods.Common.Traits.RadarPingsInfo.UseClassicCombatAlerts))!
				.SetValue(classicPingsInfo, true);
			var classicPings = new OpenRA.Mods.Common.Traits.RadarPings(classicPingsInfo);
			var campaignPing = classicPings.Add(() => true, WPos.Zero, Color.Yellow, 150);
			var drawAsSquare = (bool)typeof(OpenRA.Mods.Common.Traits.RadarPing)
				.GetProperty("DrawAsCombatAlert", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
				.GetValue(campaignPing)!;
			Assert.That(drawAsSquare, Is.True);
		}

		[Test]
		public void YrAllies06CrashFlashBridgeGarrisonVipAndNavalFixesHold()
		{
			var root = FindRepoRoot();

			// 1. ForceShield / SupportPowerManager must guard missing power keys and transfer cleanly on owner change.
			var spmSrc = File.ReadAllText(Path.Combine(root.FullName, "engine", "OpenRA.Mods.Common", "Traits", "SupportPowers", "SupportPowerManager.cs"));
			Assert.That(spmSrc, Does.Contain("if (!Powers.TryGetValue(key, out var power))"));
			var spSrc = File.ReadAllText(Path.Combine(root.FullName, "engine", "OpenRA.Mods.Common", "Traits", "SupportPowers", "SupportPower.cs"));
			Assert.That(spSrc, Does.Contain("void INotifyOwnerChanged.OnOwnerChanged("));

			// 2. Voxel shadows must be marked as decorations and campaign flashes must use multiplicative brighten (no paper-cutout).
			var voxelSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Traits", "Render", "WithRa2VoxelUnit.cs"));
			Assert.That(voxelSrc, Does.Contain("TintModifiers.IgnoreWorldTint, true);"));
			var actionsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Actions.cs"));
			var teamsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Teams.cs"));
			Assert.That(actionsSrc, Does.Not.Contain("Color.White, 0.75f"));
			Assert.That(teamsSrc, Does.Not.Contain("Color.White, 0.75f"));

			// 3. Height-0 bridge support subtiles in newurban/temperat/snow/desert must not stamp ZOffset: -15 / ZRamp: 0 over bridge decks.
			var newUrban = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "tilesets", "newurban.yaml"));
			var t288Start = newUrban.IndexOf("Template@288:", System.StringComparison.Ordinal);
			var t288End = newUrban.IndexOf("Template@289:", t288Start, System.StringComparison.Ordinal);
			var t288Block = newUrban.Substring(t288Start, t288End - t288Start);
			var subtile7 = t288Block.Substring(t288Block.IndexOf("\t\t\t7: Cliff", System.StringComparison.Ordinal), 120);
			Assert.That(subtile7, Does.Not.Contain("ZOffset: -15"));
			Assert.That(subtile7, Does.Not.Contain("ZRamp: 0"));

			// 4. capars09 must have aligned DepthSpriteOffset (-60, 0) and neutral garrisoning support.
			var civSeqs = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "sequences", "civilian-structures.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			Assert.That(civSeqs["capars09"].ToDictionary()["Defaults"].ToDictionary()["DepthSpriteOffset"].Value, Is.EqualTo("-60, 0"));

			var civRules = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "rules", "civilian-structures.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			Assert.That(civRules["capars09"].ToDictionary()["Inherits@garrison"].Value, Is.EqualTo("^CivGarrisonBuilding"));
			Assert.That(civRules["cawash07"].ToDictionary()["Inherits@garrison"].Value, Is.EqualTo("^CivGarrisonBuilding"));
			Assert.That(civRules["canewy12"].ToDictionary()["Inherits@garrison"].Value, Is.EqualTo("^CivGarrisonBuilding"));

			var defaultsRules = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "rules", "defaults.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			var garrisonCargo = defaultsRules["^CivGarrisonBuilding"].ToDictionary()["Cargo"].ToDictionary();
			Assert.That(garrisonCargo["AllowNeutralGarrison"].Value, Is.EqualTo("true"));
			Assert.That(garrisonCargo["MaxWeight"].Value, Is.EqualTo("10"));

			var yrBalance = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "rules", "yr-balance-overrides.yaml"));
			Assert.That(yrBalance, Does.Contain("^CivGarrisonBuilding:\r\n\t-AttackGarrisoned:").Or.Contain("^CivGarrisonBuilding:\n\t-AttackGarrisoned:"));

			// 5. Friendly Action 46 restricts entry to infantry only and uses footprint edge distance; Unload mode 2 drops transports.
			Assert.That(teamsSrc, Does.Contain("FindClosestBuildingApproachCell("));
			Assert.That(teamsSrc, Does.Contain("MinDistanceToBuildingFootprintSq("));
			Assert.That(teamsSrc, Does.Contain("m.Info.HasTraitInfo<WithInfantryBodyInfo>()"));

			// 6. SovietLoad resolves to Red both in importer and at runtime; same-tick spawns share reservation sets.
			Assert.That(RA2CampaignEngine.TryResolveCampaignHouseColor("SovietLoad", out var sovRed), Is.True);
			Assert.That(sovRed.R, Is.EqualTo(0xFF));
			Assert.That(sovRed.G, Is.EqualTo(0x18));
			Assert.That(sovRed.B, Is.EqualTo(0x18));
			Assert.That(RA2CampaignEngine.TryResolveCampaignHouseColor("AlliedLoad", out var allBlue), Is.True);
			Assert.That(allBlue.B, Is.EqualTo(0xFF));
			Assert.That(teamsSrc, Does.Contain("var reservedVehicles = tickSpawnReservedVehicles;"));

			// 7. Naval & amphibious landing craft locomotors must pass freely underneath elevated bridges.
			var worldYaml = File.ReadAllText(Path.Combine(root.FullName, "mods", "ra2", "rules", "world.yaml"));
			Assert.That(worldYaml, Does.Not.Contain("TooBigToFitUnderBridge: true"));
		}

		[Test]
		public void CampaignHouseTechLevelAndAction106LockUnlockAreDataDriven()
		{
			// 1. ExtractUnlockPrerequisites must never grant the global "disabled" token.
			var extracted = RA2CampaignTechOverrides.ExtractUnlockPrerequisites(
				new[] { "~disabled", "~aircraft.korea", "~gaweap", "~!structures.america" }).ToArray();
			Assert.That(extracted, Is.EqualTo(new[] { "aircraft.korea" }));

			// 2. Data-driven [ObjectTechLevels] enforcement for early-mission TechLevel (e.g. yr-allies-01 TL=3).
			var overrides = new RA2CampaignTechOverrides(null);
			var sampleTechLevels = new Dictionary<string, int>(System.StringComparer.OrdinalIgnoreCase)
			{
				["gapowr"] = 1,
				["gapile"] = 1,
				["gaweap"] = 2,
				["gaairc"] = 3,
				["gatech"] = 6,
				["bfrt"] = 8,
				["gacsph"] = 10,
				["gaweat"] = 10,
				["orca"] = 5,
				["beag"] = -1,
				["tany"] = -1
			};

			overrides.ConfigureCampaignTechLevel(3, sampleTechLevels);
			Assert.That(overrides.IsActorBlocked("gapowr"), Is.False);
			Assert.That(overrides.IsActorBlocked("gaweap"), Is.False);
			Assert.That(overrides.IsActorBlocked("gaairc"), Is.False);
			Assert.That(overrides.IsActorBlocked("gatech"), Is.True);
			Assert.That(overrides.IsActorBlocked("bfrt"), Is.True);
			Assert.That(overrides.IsActorBlocked("gacsph"), Is.True);
			Assert.That(overrides.IsActorBlocked("gaweat"), Is.True);

			// 3. TechLevel=9 mission (e.g. yr-soviet-05) allows TechLevel<=9 but blocks TechLevel=10 superweapons.
			overrides.ConfigureCampaignTechLevel(9, sampleTechLevels);
			Assert.That(overrides.IsActorBlocked("gatech"), Is.False);
			Assert.That(overrides.IsActorBlocked("bfrt"), Is.False);
			Assert.That(overrides.IsActorBlocked("gacsph"), Is.True);
			Assert.That(overrides.IsActorBlocked("gaweat"), Is.True);

			// 4. Bidirectional Action 106 (e.g. yr-allies-05: lock ORCA at 11, unlock BEAG at 3 without unlocking TANY).
			overrides.ConfigureCampaignTechLevel(10, sampleTechLevels);
			Assert.That(overrides.IsActorBlocked("orca"), Is.False);
			Assert.That(overrides.IsActorBlocked("beag"), Is.True);
			Assert.That(overrides.IsActorBlocked("tany"), Is.True);

			overrides.ApplyTechLevelOverride(null, "ORCA", 11);
			overrides.ApplyTechLevelOverride(null, "BEAG", 3);
			Assert.That(overrides.IsActorBlocked("orca"), Is.True);
			Assert.That(overrides.IsActorBlocked("beag"), Is.False);
			Assert.That(overrides.IsActorDisabledOverrideUnlocked("beag"), Is.True);
			Assert.That(overrides.IsActorDisabledOverrideUnlocked("tany"), Is.False);
			Assert.That(overrides.IsActorBlocked("tany"), Is.True);

			// 5. RA2CampaignData.Load parses both [House] TechLevel and [ObjectTechLevels].
			const string SampleIni = """
				[CampaignMeta]
				Ra2Width=60
				Ra2Height=60
				PlayerHouse=Americans
				PlayerOpenRAName=Americans

				[Houses]
				0=Americans

				[Americans]
				Country=Americans
				TechLevel=3
				Color=DarkBlue
				PlayerControl=yes

				[ObjectTechLevels]
				GAPOWR=1
				GATECH=6
				GACSPH=10
				GAWEAT=-1
				""";
			using var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(SampleIni));
			var parsed = RA2CampaignData.Load(ms, 60, 120);
			Assert.That(parsed.HousesByName["Americans"].TechLevel, Is.EqualTo(3));
			Assert.That(parsed.ObjectTechLevels["gapowr"], Is.EqualTo(1));
			Assert.That(parsed.ObjectTechLevels["gatech"], Is.EqualTo(6));
			Assert.That(parsed.ObjectTechLevels["gacsph"], Is.EqualTo(10));
			Assert.That(parsed.ObjectTechLevels["gaweat"], Is.EqualTo(-1));

			// 6. Verify AssetGenerator, Campaign Importer, and INI Mod Loader emit data-driven TechLevels.
			var root = FindRepoRoot();
			var retailMapsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.AssetGenerator", "RetailMaps.cs"));
			Assert.That(retailMapsSrc, Does.Contain("AppendObjectTechLevels(sb, rules);"));
			var importerSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "UtilityCommands", "ImportRA2CampaignMapCommand.cs"));
			Assert.That(importerSrc, Does.Contain("[ObjectTechLevels]"));
			var iniLoaderSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Mods", "RA2IniModLoader.Actors.cs"));
			Assert.That(iniLoaderSrc, Does.Contain("new(\"TechLevel\", techLevel.ToString(CultureInfo.InvariantCulture))"));
			Assert.That(iniLoaderSrc, Does.Contain("\"CanBeOccupied\""));

			// 7. Moon mission Cosmonaut (lunr) is buildable on Moon, fires LunarLaser, uses CosmonautVoice & lunricon.shp.
			var yrCampaignActors = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "rules", "yr-campaign-actors.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			var lunrFields = yrCampaignActors["lunr"].ToDictionary();
			Assert.That(lunrFields.ContainsKey("Buildable"), Is.True);
			Assert.That(lunrFields["RocketeerArmament@primary"].ToDictionary()["Weapon"].Value, Is.EqualTo("LunarLaser"));
			Assert.That(lunrFields["Voiced"].ToDictionary()["VoiceSet"].Value, Is.EqualTo("CosmonautVoice"));
			Assert.That(yrCampaignActors["calond01"].ToDictionary()["Inherits@garrison"].Value, Is.EqualTo("^CivGarrisonBuilding"));

			var yrCampaignSeqs = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "sequences", "yr-campaign-actors.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			Assert.That(yrCampaignSeqs["lunr"].ToDictionary()["icon"].ToDictionary()["Filename"].Value, Is.EqualTo("lunricon.shp"));

			// 8. Remaining asymmetric structures (camov01, narefn, nanrct) have DepthSpriteOffset aligned.
			var civSeqs = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "sequences", "civilian-structures.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			Assert.That(civSeqs["camov01"].ToDictionary()["Defaults"].ToDictionary()["DepthSpriteOffset"].Value, Is.EqualTo("90, 0"));

			var sovSeqs = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "sequences", "soviet-structures.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			var narefnSeqs = sovSeqs["narefn"].ToDictionary();
			Assert.That(narefnSeqs["Defaults"].ToDictionary()["DepthSpriteOffset"].Value, Is.EqualTo("-26, 0"));
			foreach (var bibKey in new[] { "idle-bib", "damaged-idle-bib" })
			{
				var bib = narefnSeqs[bibKey].ToDictionary();
				Assert.That(bib["Offset"].Value, Is.EqualTo("-13, -53, 12"));
				Assert.That(bib["ZRamp"].Value, Is.EqualTo("1"));
				Assert.That(bib.ContainsKey("DepthSprite"), Is.True);
				Assert.That(bib["DepthSprite"].Value ?? string.Empty, Is.EqualTo(string.Empty));
			}

			Assert.That(sovSeqs["nanrct"].ToDictionary()["Defaults"].ToDictionary()["DepthSpriteOffset"].Value, Is.EqualTo("-24, 0"));
		}

		[Test]
		public void PhobosCampaignEventsActionsAndScriptActionsWorkDeterministically()
		{
			// 1. Verify all 6 Phobos comparison ops (==, <, >, <=, >=, !=)
			Assert.That(RA2CampaignEngine.EvaluatePhobosComparison(5, 5, 0), Is.True);
			Assert.That(RA2CampaignEngine.EvaluatePhobosComparison(4, 5, 1), Is.True);
			Assert.That(RA2CampaignEngine.EvaluatePhobosComparison(6, 5, 2), Is.True);
			Assert.That(RA2CampaignEngine.EvaluatePhobosComparison(5, 5, 3), Is.True);
			Assert.That(RA2CampaignEngine.EvaluatePhobosComparison(5, 5, 4), Is.True);
			Assert.That(RA2CampaignEngine.EvaluatePhobosComparison(4, 5, 5), Is.True);
			Assert.That(RA2CampaignEngine.EvaluatePhobosComparison(5, 5, 5), Is.False);

			// 2. Verify all 12 Phobos variable operations (Set, Add, Sub, Mul, Div, Mod, Shl, Shr, Invert, And, Or, Xor)
			Assert.That(RA2CampaignEngine.ApplyPhobosVariableOperation(10, 42, 0), Is.EqualTo(42));
			Assert.That(RA2CampaignEngine.ApplyPhobosVariableOperation(10, 5, 1), Is.EqualTo(15));
			Assert.That(RA2CampaignEngine.ApplyPhobosVariableOperation(10, 3, 2), Is.EqualTo(7));
			Assert.That(RA2CampaignEngine.ApplyPhobosVariableOperation(10, 4, 3), Is.EqualTo(40));
			Assert.That(RA2CampaignEngine.ApplyPhobosVariableOperation(20, 4, 4), Is.EqualTo(5));
			Assert.That(RA2CampaignEngine.ApplyPhobosVariableOperation(20, 0, 4), Is.EqualTo(20)); // div-by-zero safe
			Assert.That(RA2CampaignEngine.ApplyPhobosVariableOperation(23, 5, 5), Is.EqualTo(3));
			Assert.That(RA2CampaignEngine.ApplyPhobosVariableOperation(1, 3, 6), Is.EqualTo(8));
			Assert.That(RA2CampaignEngine.ApplyPhobosVariableOperation(16, 2, 7), Is.EqualTo(4));
			Assert.That(RA2CampaignEngine.ApplyPhobosVariableOperation(0b1100, 0b1010, 9), Is.EqualTo(0b1000));
			Assert.That(RA2CampaignEngine.ApplyPhobosVariableOperation(0b1100, 0b1010, 10), Is.EqualTo(0b1110));
			Assert.That(RA2CampaignEngine.ApplyPhobosVariableOperation(0b1100, 0b1010, 11), Is.EqualTo(0b0110));

			// 3. Verify Phobos trigger events (500-535, 600-606), actions (500-511, 600-605), and script actions (71-76, 10000+) are registered
			for (var ev = 500; ev <= 535; ev++)
				Assert.That(RA2CampaignEngine.SupportedEventTypes.Contains(ev), Is.True, $"Missing Phobos Event {ev}");
			foreach (var ev in new[] { 600, 601, 602, 603, 604, 605, 606 })
				Assert.That(RA2CampaignEngine.SupportedEventTypes.Contains(ev), Is.True, $"Missing Phobos Event {ev}");
			foreach (var act in new[] { 500, 501, 502, 503, 504, 505, 506, 510, 511, 600, 601, 602, 603, 604, 605 })
				Assert.That(RA2CampaignEngine.SupportedActionTypes.Contains(act), Is.True, $"Missing Phobos Action {act}");
			foreach (var sa in new[] { 71, 72, 73, 74, 75, 76, 10000, 10001, 10050, 10100, 10101, 12000, 14000, 16000, 18000, 18004 })
				Assert.That(RA2CampaignEngine.SupportedScriptActions.Contains(sa), Is.True, $"Missing Phobos ScriptAction {sa}");
		}

		[Test]
		public void CampaignEngineP0P1P2FixesAndYrVisualParityHold()
		{
			var root = FindRepoRoot();

			// 1. Event 41 (FirstDamagedAnySource) must NOT filter by Param2Int house index; CellTags track actor cells to stop RepeatMode==2 spam
			var eventsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Events.cs"));
			Assert.That(eventsSrc, Does.Not.Contain("eventType == 41 || eventType == 44"));
			Assert.That(eventsSrc, Does.Contain("lastActorCellForCellTags"));
			Assert.That(eventsSrc, Does.Contain("CountLivingActorOfType(null, aType) >= Math.Max(1, ev.Param2Int)"));

			// 2. Determinism: PlayCampaignSound uses CosmeticRandom; Action 61/62 uses toggle.SetEnabled (never IssueOrder inside ITick)
			var actionsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Actions.cs"));
			Assert.That(actionsSrc, Does.Contain("Game.CosmeticRandom.Next("));
			Assert.That(actionsSrc, Does.Not.Contain("entry.Files[world.SharedRandom.Next("));
			Assert.That(actionsSrc, Does.Contain("toggle.SetEnabled(a, true)"));
			Assert.That(actionsSrc, Does.Contain("toggle.SetEnabled(a, false)"));
			Assert.That(actionsSrc, Does.Not.Contain("world.IssueOrder(new Order(\"PowerDown\""));
			Assert.That(actionsSrc, Does.Contain("OnPlayFullscreenMovie"));
			Assert.That(actionsSrc, Does.Contain("BridgeHutInfo"));
			Assert.That(actionsSrc, Does.Contain("radarBlackoutRemainingTicks"));

			// 3. Teams: ScriptAction 64 supports YrBattleFortressInfo; 61 targets natbnk & 63 targets nabnkr
			var teamsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Teams.cs"));
			Assert.That(teamsSrc, Does.Contain("YrBattleFortressInfo"));
			Assert.That(teamsSrc, Does.Contain("natbnk"));
			Assert.That(teamsSrc, Does.Contain("case 63:"));

			// 4. Snapshots: Cargo passengers register actor types; IsNavalLocomotor covers naval_small & lcraft_heavy; BaseNodes skip unaffordable cleanly
			var snapshotsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Snapshots.cs"));
			Assert.That(snapshotsSrc, Does.Contain("cachedGlobalActorTypeCounts"));
			Assert.That(snapshotsSrc, Does.Contain("naval_small"));
			Assert.That(snapshotsSrc, Does.Contain("lcraft_heavy"));
			Assert.That(snapshotsSrc, Does.Contain("DoesAITriggerMatchPlayer("));

			// 5. UI & Metadata fixes: RA2 Score SHP fallback & real elapsed seconds, IngameMenu anti-loop, Message wrapping, RetailMaps LoadBrief/Yuri EVA, Importer Aircraft tagIdx=7
			var scoreSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Widgets", "Logic", "RA2CampaignScoreLogic.cs"));
			Assert.That(scoreSrc, Does.Contain("ascrbk.shp"));
			Assert.That(scoreSrc, Does.Contain("TicksPerCampaignSecond"));

			var ingameMenuSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Widgets", "Logic", "RA2IngameMenuLogic.cs"));
			Assert.That(ingameMenuSrc, Does.Contain("lastScoreShownWorld"));

			var msgSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Widgets", "RA2CampaignMessageWidget.cs"));
			Assert.That(msgSrc, Does.Contain("WidgetUtils.WrapText("));

			var retailMapsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.AssetGenerator", "RetailMaps.cs"));
			Assert.That(retailMapsSrc, Does.Contain("\"LoadBrief:\""));
			Assert.That(retailMapsSrc, Does.Contain("dSec.GetValueOrDefault(\"Yuri\", \"\")"));

			var importerSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "UtilityCommands", "ImportRA2CampaignMapCommand.cs"));
			Assert.That(importerSrc, Does.Contain("\"Aircraft\" => 7"));
			Assert.That(importerSrc, Does.Contain("[PlacedActorVeterancy]"));

			var inMemSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2InMemoryCampaignLoader.cs"));
			Assert.That(inMemSrc, Does.Contain("\"AITriggerTypesEnable\""));
			Assert.That(inMemSrc, Does.Contain("ra2|rules/campaign-rules.yaml"));

			// 6. YR Campaign actors: objective buildings carry MustBeDestroyed, yarock named cleanly, caeast01 armed, ALL YR dead sequences flattened
			var yrActors = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "rules", "yr-campaign-actors.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			foreach (var objId in new[] { "yacomd", "yapppt", "catran03", "caeast01", "caeast02", "yarock" })
				Assert.That(yrActors[objId].ToDictionary().ContainsKey("MustBeDestroyed"), Is.True, $"{objId} must carry MustBeDestroyed.");
			Assert.That(yrActors["yarock"].ToDictionary()["Tooltip"].ToDictionary()["Name"].Value, Is.EqualTo("Yuri's Lunar Rocket"));
			Assert.That(yrActors["caeast01"].ToDictionary()["Armament"].ToDictionary()["Weapon"].Value, Is.EqualTo("PrismShot"));

			var yrSeqs = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "sequences", "yr-campaign-actors.yaml"));
			var deadChecked = 0;
			foreach (var actorNode in yrSeqs)
			{
				var seqMap = actorNode.Value.ToDictionary();
				if (!seqMap.TryGetValue("dead", out var deadNode))
					continue;
				var deadFields = deadNode.ToDictionary();
				Assert.That(deadFields.ContainsKey("DepthSprite"), Is.True, $"{actorNode.Key}.dead missing DepthSprite:");
				Assert.That(deadFields["OffsetZ"].Value, Is.EqualTo("0.5"), $"{actorNode.Key}.dead OffsetZ must be 0.5");
				Assert.That(deadFields["ZRamp"].Value, Is.EqualTo("1"), $"{actorNode.Key}.dead ZRamp must be 1");
				deadChecked++;
			}

			Assert.That(deadChecked, Is.GreaterThanOrEqualTo(70));

			var yrBalance = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "rules", "yr-balance-overrides.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			Assert.That(yrBalance["caairp"].ToDictionary().ContainsKey("ParatroopersPower@Yuri"), Is.True);
			Assert.That(yrBalance["caslab"].ToDictionary().ContainsKey("ProvidesPrerequisite@SECRETLAB"), Is.True);
		}

		[Test]
		public void Action36AllChangeHouseNeverTransfersPlayerActorOrSystemActorsAndFlatLightingSupportsPaletteReplace()
		{
			// Behavioral checks: Player, World, EditorPlayer, EditorWorld, and non-Techno proxies must NEVER change owner.
			Assert.That(RA2CampaignEngine.IsTransferableCampaignActorInfo(null), Is.False);
			Assert.That(RA2CampaignEngine.IsTransferableCampaignActorInfo(new ActorInfo("Player", new OpenRA.Traits.TraitInfo[] { new OpenRA.Mods.Common.Traits.BuildingInfo() })), Is.False);
			Assert.That(RA2CampaignEngine.IsTransferableCampaignActorInfo(new ActorInfo("World", System.Array.Empty<OpenRA.Traits.TraitInfo>())), Is.False);
			Assert.That(RA2CampaignEngine.IsTransferableCampaignActorInfo(new ActorInfo("EditorPlayer", System.Array.Empty<OpenRA.Traits.TraitInfo>())), Is.False);
			Assert.That(RA2CampaignEngine.IsTransferableCampaignActorInfo(new ActorInfo("camera", System.Array.Empty<OpenRA.Traits.TraitInfo>())), Is.False);
			Assert.That(RA2CampaignEngine.IsTransferableCampaignActorInfo(new ActorInfo("barracks.infiltrated", System.Array.Empty<OpenRA.Traits.TraitInfo>())), Is.False);

			// Real TechnoClass actors (structures, ground units/infantry, aircraft) MUST remain transferable.
			Assert.That(RA2CampaignEngine.IsTransferableCampaignActorInfo(new ActorInfo("nacnst", new OpenRA.Traits.TraitInfo[] { new OpenRA.Mods.Common.Traits.BuildingInfo() })), Is.True);
			Assert.That(RA2CampaignEngine.IsTransferableCampaignActorInfo(new ActorInfo("smcv", new OpenRA.Traits.TraitInfo[] { new OpenRA.Mods.Common.Traits.MobileInfo() })), Is.True);
			Assert.That(RA2CampaignEngine.IsTransferableCampaignActorInfo(new ActorInfo("beag", new OpenRA.Traits.TraitInfo[] { new OpenRA.Mods.Common.Traits.AircraftInfo() })), Is.True);

			var root = FindRepoRoot();

			// Regression for YR Allied 07 (Operation: Brain Dead): Action 36 (AllChangeHouse) on Americans at t=0
			// previously called ChangeOwner() on Americans.PlayerActor, detaching SharedProductionQueue@Building
			// from the player so capturing the Soviet Construction Yard (nacnst) showed an empty build sidebar.
			var actionsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Actions.cs"));
			Assert.That(actionsSrc, Does.Contain("IsTransferableCampaignActor("));
			Assert.That(actionsSrc, Does.Contain("actor == actor.Owner?.PlayerActor"));
			Assert.That(actionsSrc, Does.Contain("SystemActors.Player.ToString()"));

			// Also verify RA2FlatLighting allows replacing existing player palettes when campaign.ini repairs legacy #C8C8C8 house colors.
			var flatLightingSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Traits", "RA2FlatLighting.cs"));
			Assert.That(flatLightingSrc, Does.Not.Contain("RA2FlatLighting does not support replacing existing player palettes"));
			Assert.That(flatLightingSrc, Does.Contain("wr.AddPalette(nativeName,"));
			Assert.That(flatLightingSrc, Does.Contain("true, replaceExisting"));
		}

		[Test]
		public void CampaignCutsceneSyncRemovesMovieEvaStallImmediateTriggerLagAndVsyncTickDrift()
		{
			// 1. Behavioral test: ShouldEvaluateImmediatelyOnEnable matches EV=13,0 / EV=8 / EV=66,0 and rejects timed delays.
			static CampaignTriggerData MakeTrigger(params (int Type, int Param2)[] events)
			{
				var t = new CampaignTriggerData { Id = "T_TEST", Name = "Test" };
				foreach (var (type, p2) in events)
					t.Events.Add(new CampaignEventData { Type = type, Param2Int = p2 });
				return t;
			}

			Assert.That(RA2CampaignEngine.ShouldEvaluateImmediatelyOnEnable(null), Is.False);
			Assert.That(RA2CampaignEngine.ShouldEvaluateImmediatelyOnEnable(MakeTrigger()), Is.False);
			Assert.That(RA2CampaignEngine.ShouldEvaluateImmediatelyOnEnable(MakeTrigger((13, 0))), Is.True);
			Assert.That(RA2CampaignEngine.ShouldEvaluateImmediatelyOnEnable(MakeTrigger((8, 0))), Is.True);
			Assert.That(RA2CampaignEngine.ShouldEvaluateImmediatelyOnEnable(MakeTrigger((66, 0))), Is.True);
			Assert.That(RA2CampaignEngine.ShouldEvaluateImmediatelyOnEnable(MakeTrigger((13, 0), (37, 47))), Is.True);
			Assert.That(RA2CampaignEngine.ShouldEvaluateImmediatelyOnEnable(MakeTrigger((13, 5))), Is.False);
			Assert.That(RA2CampaignEngine.ShouldEvaluateImmediatelyOnEnable(MakeTrigger((13, 0), (13, 5))), Is.False);
			Assert.That(RA2CampaignEngine.ShouldEvaluateImmediatelyOnEnable(MakeTrigger((51, 10))), Is.False);
			Assert.That(RA2CampaignEngine.ShouldEvaluateImmediatelyOnEnable(MakeTrigger((36, 5))), Is.False);

			// 2. Behavioral test: speed-3 camera pan covers 8 cells (8192 WDist) in 8 ticks (1 cell/tick).
			var pos = new WPos(0, 0, 0);
			var dst = new WPos(8192, 0, 0);
			var ticks = 0;
			var reached = false;
			while (!reached && ticks < 20)
			{
				pos = RA2CampaignEngine.StepCameraPan(pos, dst, speedParam: 3, out reached);
				ticks++;
			}

			Assert.That(reached, Is.True);
			Assert.That(ticks, Is.EqualTo(8));

			var root = FindRepoRoot();

			// 3. Sidebar radar movies must start immediately without a 1.25s artificial lead stall and never block EVA speech.
			var radarSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Widgets", "Logic", "RA2RadarDisplayLogic.cs"));
			Assert.That(radarSrc, Does.Not.Contain("IncomingTransmissionLeadMs"));
			Assert.That(radarSrc, Does.Contain("\"IncomingTransmission\""));

			var actionsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Actions.cs"));
			Assert.That(actionsSrc, Does.Not.Contain("IsPlayingIngameMovie ||"));
			Assert.That(actionsSrc, Does.Not.Contain("|| IsPlayingIngameMovie"));
			Assert.That(actionsSrc, Does.Contain("ShouldEvaluateImmediatelyOnEnable(etr.Data)"));

			// 4. Same-tick immediate trigger drain prevents cyclic double-firing and camera pan ticks right after EvaluateTriggers.
			var eventsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Events.cs"));
			Assert.That(eventsSrc, Does.Contain("pendingImmediateTriggers.Dequeue()"));
			Assert.That(eventsSrc, Does.Contain("tr.LastFiredTick == currentTick"));
			Assert.That(eventsSrc.IndexOf("EvaluateTriggers();", System.StringComparison.Ordinal),
				Is.LessThan(eventsSrc.IndexOf("TickCameraPan();", System.StringComparison.Ordinal)));

			// 5. Game loop must not throttle 30ms fast/campaign timesteps behind 60Hz VSync / 30fps render frames.
			var gameSrc = File.ReadAllText(Path.Combine(root.FullName, "engine", "OpenRA.Game", "Game.cs"));
			Assert.That(gameSrc, Does.Contain("logicInterval > 33"));
			Assert.That(gameSrc, Does.Not.Contain("logicInterval >= 25"));
			Assert.That(gameSrc, Does.Contain("? 20 : MinReplayFps;"));

			// 6. Server connection loop must keep active-game poll timeout short (<= 2ms) so lockstep ACKs on 30ms fast
			// campaigns (90ms NetFrameInterval) are never trapped behind a 100ms idle poll (which caused a 1-tick stall
			// every 6 ticks -> 35ms/tick instead of 30ms/tick).
			Assert.That(OpenRA.Server.Connection.ComputePollTimeoutMicroseconds(hasQueuedData: true, gameActive: false, bulkActive: false), Is.EqualTo(0));
			Assert.That(OpenRA.Server.Connection.ComputePollTimeoutMicroseconds(hasQueuedData: false, gameActive: true, bulkActive: false), Is.LessThanOrEqualTo(2000));
			Assert.That(OpenRA.Server.Connection.ComputePollTimeoutMicroseconds(hasQueuedData: false, gameActive: false, bulkActive: true), Is.LessThanOrEqualTo(2000));
			Assert.That(OpenRA.Server.Connection.ComputePollTimeoutMicroseconds(hasQueuedData: false, gameActive: false, bulkActive: false), Is.EqualTo(100000));
		}

		[Test]
		public void YrSoviet01TimeShiftAlcatrazIntroAndBuildingIndexFixesHold()
		{
			var root = FindRepoRoot();

			// 1. Campaign data must parse Basic.HomeCell and deduplicate BuildingTypesTable by raw INI name
			// so distinct rulesmd.ini slots (CATIME vs CATIME01, CAURB01 vs CAURB03) never shift downstream indices.
			const string SampleIni = """
[CampaignMeta]
Ra2Width=58
Ra2Height=140
PlayerHouse=Russians

[Basic]
Player=Russians
HomeCell=699

[BuildingTypesTable]
0=NAPSYA
1=NAPSYA
2=CATIME
3=CAURB01
4=CAURB03
5=CAPOWR
6=CATIME01
""";
			using (var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(SampleIni)))
			{
				var parsed = RA2CampaignData.Load(ms, 58, 280);
				Assert.That(parsed.HomeCell, Is.EqualTo(699));
				Assert.That(parsed.BuildingTypeByIndex[0], Is.EqualTo("napsya"));
				Assert.That(parsed.BuildingTypeByIndex[1], Is.EqualTo("catime01"));
				Assert.That(parsed.BuildingTypeByIndex[2], Is.EqualTo("caurb01"));
				Assert.That(parsed.BuildingTypeByIndex[3], Is.EqualTo("caurb01"));
				Assert.That(parsed.BuildingTypeByIndex[4], Is.EqualTo("capowr"));
				Assert.That(parsed.BuildingTypeByIndex[5], Is.EqualTo("catime01"));
			}

			// 2. Time Machine actors have Power trait (and catime02 has MustBeDestroyed); yr-soviet-01 sets catime01 Power=-800.
			var yrCampaignActors = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "rules", "yr-campaign-actors.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			Assert.That(yrCampaignActors["catime01"].ToDictionary().ContainsKey("Power"), Is.True);
			Assert.That(yrCampaignActors["catime02"].ToDictionary().ContainsKey("Power"), Is.True);
			Assert.That(yrCampaignActors["catime02"].ToDictionary().ContainsKey("MustBeDestroyed"), Is.True);

			var sov01Rules = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "installer", "campaign-metadata", "yr-soviet-01", "rules.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			Assert.That(sov01Rules["catime01"].ToDictionary()["Power"].ToDictionary()["Amount"].Value, Is.EqualTo("-800"));

			// 3. Gattling Cannon (yaggun) uses 7c0 ground range while Gattling Tank keeps 6c0.
			var yrWeapons = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "weapons", "yuri-weapons.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			Assert.That(yrWeapons["YrGattlingGround"].ToDictionary()["Range"].Value, Is.EqualTo("6c0"));
			Assert.That(yrWeapons["YrGattlingCannonGround"].ToDictionary()["Range"].Value, Is.EqualTo("7c0"));

			var yrStructs = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "rules", "yuri-structures.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			Assert.That(yrStructs["yaggun"].ToDictionary()["Armament@primary"].ToDictionary()["Weapon"].Value, Is.EqualTo("YrGattlingCannonGround"));

			// 4. TRexBite must not deal 100% full damage to Rocket/special_2 armor (catime02 on Dinosaur Island).
			var yrWepOverrides = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "weapons", "yr-weapons-overrides.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			var rocketVersus = int.Parse(yrWepOverrides["TRexBite"].ToDictionary()["Warhead@1Dam"].ToDictionary()["Versus"].ToDictionary()["Rocket"].Value);
			Assert.That(rocketVersus, Is.LessThanOrEqualTo(10));

			// 5. Campaign engine centers on HomeCell, prevents immediate AirportBound fighter crashes, and drives Action 127 chrono warp widget.
			var engineSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.cs"));
			Assert.That(engineSrc, Does.Contain("data.HomeCell"));
			Assert.That(engineSrc, Does.Contain("ChronoScreenEffectRemainingTicks"));

			var teamsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Teams.cs"));
			Assert.That(teamsSrc, Does.Contain("new FlyIdle(actor, 2)"));
			Assert.That(teamsSrc, Does.Contain("member.QueueActivity(true, new FlyOffMap(member))"));

			var ingameWorld = File.ReadAllText(Path.Combine(root.FullName, "mods", "ra2", "chrome", "ingame-world.yaml"));
			Assert.That(ingameWorld, Does.Contain("RA2ChronoWarp@CHRONO_WARP_OVERLAY:"));
		}

		[Test]
		public void YrSoviet01CursorRubbleSquidTransportAndBorisFixesHold()
		{
			var root = FindRepoRoot();

			// 1. Chrono warp overlay widget must return null from GetCursor so world hover cursors are never hijacked.
			var warpWidgetSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Widgets", "RA2ChronoWarpWidget.cs"));
			Assert.That(warpWidgetSrc, Does.Contain("public override string GetCursor(int2 pos) => null;"));

			// 2. Boris MiGs (bpln / YrMigMaverick) match retail YR [BPLN] Ammo=1 and [MIGWH] CellSpread=0 (TargetDamage, DirectHitTarget).
			var yrSoviets = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "rules", "yr-soviet-overrides.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			Assert.That(yrSoviets["bpln"].ToDictionary()["AmmoPool"].ToDictionary()["Ammo"].Value, Is.EqualTo("1"));

			var yrWepOverrides = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "weapons", "yr-weapons-overrides.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			var migDict = yrWepOverrides["YrMigMaverick"].ToDictionary();
			Assert.That(migDict["Warhead@1Dam"].Value, Is.EqualTo("TargetDamage"));
			Assert.That(migDict["Warhead@1Dam"].ToDictionary()["Damage"].Value, Is.EqualTo("750"));
			Assert.That(migDict["Projectile"].ToDictionary()["DirectHitTarget"].Value, Is.EqualTo("true"));

			var borisSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Traits", "Yuri", "YrBorisAirstrike.cs"));
			Assert.That(borisSrc, Does.Contain("Ra2BorisLaserTargetEffect"));
			Assert.That(borisSrc, Does.Contain("bomber?.SetTarget(capturedTarget)"));

			// 3. Health=0 structures emit .rubble actors on import and casanf10.rubble exists for the Golden Gate Bridge.
			var yrCampaignActors = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "rules", "yr-campaign-actors.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			Assert.That(yrCampaignActors.ContainsKey("casanf10.rubble"), Is.True);

			var importerSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "UtilityCommands", "ImportRA2CampaignMapCommand.cs"));
			Assert.That(importerSrc, Does.Contain("if (sectionType == \"Structures\" && rawHealth <= 0)"));

			// 4. Giant Squid pending-release recruitment, transport exit unblocking, and non-blocking HasHumanExitingTeam.
			var actionsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Actions.cs"));
			Assert.That(actionsSrc, Does.Contain("!member.Info.HasTraitInfo<CargoInfo>()"));

			var teamsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Teams.cs"));
			Assert.That(teamsSrc, Does.Contain("pendingReleasedSquids"));
			Assert.That(teamsSrc, Does.Contain("assignedExitEdgeCells"));
			Assert.That(teamsSrc, Does.Contain("class CampaignExitDrag"));
		}

		[Test]
		public void YrSoviet01Part3OwnerRaceAudioCaseShipExitAndChronoPixelWarpHold()
		{
			var root = FindRepoRoot();

			// 1. Authentic live-framebuffer ChronoScreenEffect refracts pixels at mid-warp and settles cleanly at edges.
			const int W = 96;
			const int H = 96;
			var worldPx = new byte[W * H * 4];
			var overlayPx = new byte[W * H * 4];
			for (var y = 0; y < H; y++)
			{
				for (var x = 0; x < W; x++)
				{
					var off = 4 * (y * W + x);
					worldPx[off] = (byte)((x * 3) & 255);
					worldPx[off + 1] = (byte)((y * 3) & 255);
					worldPx[off + 2] = (byte)(((x + y) * 2) & 255);
					worldPx[off + 3] = 255;
				}
			}

			Assert.That(OpenRA.Mods.RA2.Effects.Ra2ChronoScreenWarpRenderable.ComputeEnvelopeIntensity(0f), Is.EqualTo(0f));
			Assert.That(OpenRA.Mods.RA2.Effects.Ra2ChronoScreenWarpRenderable.ComputeEnvelopeIntensity(0.30f), Is.EqualTo(1f));
			Assert.That(OpenRA.Mods.RA2.Effects.Ra2ChronoScreenWarpRenderable.ComputeEnvelopeIntensity(1f), Is.EqualTo(0f));

			OpenRA.Mods.RA2.Effects.Ra2ChronoScreenWarpRenderable.BlendChronoWarpPixels(worldPx, overlayPx, W, H, W, W, 0.30f);
			var changedPixels = 0;
			for (var i = 0; i < W * H; i++)
			{
				var off = i * 4;
				Assert.That(overlayPx[off + 3], Is.EqualTo(255));
				if (overlayPx[off] != worldPx[off] || overlayPx[off + 1] != worldPx[off + 1] || overlayPx[off + 2] != worldPx[off + 2])
					changedPixels++;
			}

			Assert.That(changedPixels, Is.GreaterThan(W * H / 2));

			var actionsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Actions.cs"));
			Assert.That(actionsSrc, Does.Contain("new Ra2ChronoScreenWarpEffect(w, durationTicks)"));

			// 2. Pending owner transfers & newly added actors are reflected synchronously before FrameEndTask runs,
			// preventing same-tick Action 36 + Action 53 false Mission Failed (e.g. yr-soviet-01 Audio_Sov Base Gained -> _Lose_Condition).
			var engineSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.cs"));
			Assert.That(engineSrc, Does.Contain("pendingOwnerChanges"));
			Assert.That(engineSrc, Does.Contain("TransferActorOwner("));
			Assert.That(engineSrc, Does.Contain("pendingAddedActors"));
			Assert.That(actionsSrc, Does.Not.Contain("a.ChangeOwner("));

			// 3. Case-insensitive EVA & campaign audio lookup fixes uppercase YR PIP voices (S01_p03 -> s01_p03.wav, A01_p01..S07_p01).
			Assert.That(actionsSrc, Does.Contain("ResolveCampaignAudioFile("));

			// 4. Smooth lane-preserving off-map ship exit avoids backward jumps and edge blocking.
			var teamsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Teams.cs"));
			Assert.That(teamsSrc, Does.Contain("FindBestPlayableExitCell("));
			Assert.That(teamsSrc, Does.Contain("StartActorOffMapExit("));
			Assert.That(teamsSrc, Does.Contain("protected override void OnFirstRun(Actor self)"));
		}

		[Test]
		public void TechTreeCacheAresPrereqVersionGateAndActiveTickUpgradesPreventYrAllies02FpsDrop()
		{
			var root = FindRepoRoot();

			var techTreeSrc = File.ReadAllText(Path.Combine(root.FullName, "engine", "OpenRA.Mods.Common", "Traits", "Player", "TechTree.cs"));
			Assert.That(techTreeSrc, Does.Contain("public int Version { get; private set; }"));
			Assert.That(techTreeSrc, Does.Contain("cachedOwnedPrerequisites"));

			var aresSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Traits", "AresPhobos", "AresExtendedTraits.cs"));
			Assert.That(aresSrc, Does.Contain("if (version == lastTechTreeVersion)"));

			var cratesSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignCrates.cs"));
			Assert.That(cratesSrc, Does.Contain("IActiveTick"));
			Assert.That(cratesSrc, Does.Contain("GrantInvulnerability("));

			var defaults = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "rules", "defaults.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			var treeTraits = defaults["^Tree"].ToDictionary();
			Assert.That(treeTraits.ContainsKey("-RA2DrawLineToTarget"), Is.True);
		}

		[Test]
		public void YrSoviet03LocalSizeHeadroomAndArmedHostileSubHousesHold()
		{
			var root = FindRepoRoot();
			var engineSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.cs"));
			Assert.That(engineSrc, Does.Contain("CollectArmedHostilePlayers("));
			Assert.That(engineSrc, Does.Contain("p.OverrideNonCombatant(false);"));
			Assert.That(engineSrc, Does.Contain("worldRenderer.Viewport.ClearDynamicBounds();"));
			Assert.That(engineSrc, Does.Contain("y * 2 - 5"));

			var playerSrc = File.ReadAllText(Path.Combine(root.FullName, "engine", "OpenRA.Game", "Player.cs"));
			Assert.That(playerSrc, Does.Contain("public void OverrideNonCombatant(bool nonCombatant)"));

			var teamsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Teams.cs"));
			Assert.That(teamsSrc, Does.Contain("class CampaignEntryDrag"));
			Assert.That(teamsSrc, Does.Contain("IsActorEnteringFromOffMap("));

			var snapshotsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Snapshots.cs"));
			Assert.That(snapshotsSrc, Does.Contain("new CampaignEntryDrag("));
		}

		[Test]
		public void DisjointCutsceneLocalSizeDeferralAndSyncTeleportPreventShroudFlash()
		{
			var root = FindRepoRoot();
			var engineSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.cs"));
			Assert.That(engineSrc, Does.Contain("pendingLocalSizeBounds"));
			Assert.That(engineSrc, Does.Contain("void ApplyCampaignLocalSizeBounds("));
			Assert.That(engineSrc, Does.Contain("void FlushPendingLocalSizeBounds()"));

			var actionsSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Campaign", "RA2CampaignEngine.Actions.cs"));
			Assert.That(actionsSrc, Does.Contain("ApplyCampaignLocalSizeBounds(act.Param2, act.Param3, act.Param4, act.Param5);"));
			Assert.That(actionsSrc, Does.Contain("FlushPendingLocalSizeBounds();"));

			// Action 128 (TeleportAllToWaypoint) must move units synchronously so AffectsShroud updates
			// before any same-tick Action 51 (ReshroudMap) and Shroud.Tick() resolve visibility.
			var case128Start = actionsSrc.IndexOf("case 128:", System.StringComparison.Ordinal);
			var case129Start = actionsSrc.IndexOf("case 129:", case128Start, System.StringComparison.Ordinal);
			var case128Body = actionsSrc[case128Start..case129Start];
			Assert.That(case128Body, Does.Not.Contain("AddFrameEndTask"));
			Assert.That(case128Body, Does.Contain("mob.SetPosition("));

			// Campaign briefing video -> mission load transition must keep blackout active and keep menu music paused.
			var browserSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Widgets", "Logic", "RA2CampaignBrowserLogic.cs"));
			Assert.That(browserSrc, Does.Contain("selectRoot.IsVisible = () => !showingBriefing && !launchingMission;"));
			Assert.That(browserSrc, Does.Contain("briefingRoot.IsVisible = () => showingBriefing && !launchingMission;"));
			Assert.That(browserSrc, Does.Contain("resumeMusicOnFinish: false"));

			var videoSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Widgets", "Logic", "RA2CampaignVideoLogic.cs"));
			Assert.That(videoSrc, Does.Contain("PlayFullscreenMovies("));
			Assert.That(videoSrc, Does.Contain("holdBlackoutUntilGameStart"));
		}
	}
}
