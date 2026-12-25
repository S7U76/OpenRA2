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
using OpenRA.Mods.RA2.Widgets;
using OpenRA.Mods.RA2.Widgets.Logic;

namespace OpenRA.Test
{
	[TestFixture]
	public class RA2UiAndGameplayFixesTest
	{
		[Test]
		public void TargetLinesSettingControlsOrderLines()
		{
			Assert.That(RA2DrawLineToTarget.ShouldShowOrderLine(TargetLinesType.Disabled, true, true), Is.False);
			Assert.That(RA2DrawLineToTarget.ShouldShowOrderLine(TargetLinesType.Disabled, false, false), Is.False);

			Assert.That(RA2DrawLineToTarget.ShouldShowOrderLine(TargetLinesType.Manual, true, false), Is.True);
			Assert.That(RA2DrawLineToTarget.ShouldShowOrderLine(TargetLinesType.Manual, false, true), Is.True);
			Assert.That(RA2DrawLineToTarget.ShouldShowOrderLine(TargetLinesType.Manual, false, false), Is.False);

			Assert.That(RA2DrawLineToTarget.ShouldShowOrderLine(TargetLinesType.Automatic, false, false), Is.True);
			Assert.That(RA2DrawLineToTarget.ShouldShowOrderLine(TargetLinesType.Automatic, true, false), Is.True);
		}

		[Test]
		public void TargetLinesSettingControlsRangeCircles()
		{
			Assert.That(Ra2RangeCircleInfo.AreRangeCirclesEnabled(TargetLinesType.Disabled), Is.False);
			Assert.That(Ra2RangeCircleInfo.AreRangeCirclesEnabled(TargetLinesType.Manual), Is.True);
			Assert.That(Ra2RangeCircleInfo.AreRangeCirclesEnabled(TargetLinesType.Automatic), Is.True);
			Assert.That(Ra2RangeCircleInfo.AreRangeCirclesEnabled(null), Is.True);
		}

		[Test]
		public void SlaveMinerAutoRelocateDefaultsAreEnabled()
		{
			var minerInfo = new YrSlaveMinerInfo();
			Assert.That(minerInfo.AutoRelocate, Is.True);
			Assert.That(minerInfo.HarvestSearchRadius, Is.EqualTo(12));
			Assert.That(minerInfo.RelocateIdleTicks, Is.GreaterThan(0));

			var mobileInfo = new YrSlaveMinerMobileInfo();
			Assert.That(mobileInfo.DeploySearchRadius, Is.GreaterThan(0));
			Assert.That(mobileInfo.MaxRelocateRetries, Is.GreaterThan(0));
		}

		[Test]
		public void CustomRulesHelperHandlesNullSafely()
		{
			Assert.That(RA2CustomizeBattleLogic.HasCustomRules(null), Is.False);
		}

		[Test]
		public void EndBannerFrameSelectsCampaignAndSkirmishFrames()
		{
			Assert.That(RA2EndBannerLogic.ResolveBannerFrame(isCampaign: true, WinState.Won), Is.EqualTo(0));
			Assert.That(RA2EndBannerLogic.ResolveBannerFrame(isCampaign: true, WinState.Lost), Is.EqualTo(1));
			Assert.That(RA2EndBannerLogic.ResolveBannerFrame(isCampaign: false, WinState.Won), Is.EqualTo(2));
			Assert.That(RA2EndBannerLogic.ResolveBannerFrame(isCampaign: false, WinState.Lost), Is.EqualTo(3));
		}

		[Test]
		public void LoadScreenSelectsYuriOrRa2LoadingMusic()
		{
			Assert.That(RA2LoadScreen.ResolveLoadingMusicKey("yr"), Is.EqualTo("bullykit"));
			Assert.That(RA2LoadScreen.ResolveLoadingMusicKey("YR"), Is.EqualTo("bullykit"));
			Assert.That(RA2LoadScreen.ResolveLoadingMusicKey("ra2"), Is.EqualTo("jank"));
		}

		[Test]
		public void YuriModUsesDedicatedYuriMusicConfig()
		{
			var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mods", "yr", "mod.yaml")))
				dir = dir.Parent;

			Assert.That(dir, Is.Not.Null, "Could not locate repository root containing mods/yr/mod.yaml.");

			var yrModYaml = MiniYaml.FromFile(Path.Combine(dir.FullName, "mods", "yr", "mod.yaml")).ToDictionary(n => n.Key, n => n.Value);
			var musicRefs = yrModYaml["Music"].Nodes.Select(n => n.Key).ToArray();
			Assert.That(musicRefs, Is.EqualTo(new[] { "yr|audio/music.yaml" }));

			var yrMusicPath = Path.Combine(dir.FullName, "mods", "yr", "audio", "music.yaml");
			Assert.That(File.Exists(yrMusicPath), Is.True);
			var yrTracks = MiniYaml.FromFile(yrMusicPath).Select(n => n.Key).ToHashSet();

			var expectedYrTracks = new[]
			{
				"drok", "brainfreeze", "deceiver", "phatattack", "bullykit",
				"defendthebase", "tactics", "trancelvania", "credits", "score"
			};
			foreach (var track in expectedYrTracks)
				Assert.That(yrTracks, Does.Contain(track));

			foreach (var ra2Track in new[] { "grinder", "hm2", "power", "jank", "blowitup", "destroy" })
				Assert.That(yrTracks, Does.Not.Contain(ra2Track));

			var yrWorldYaml = MiniYaml.FromFile(Path.Combine(dir.FullName, "mods", "yr", "rules", "yuri-world.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			var playlist = yrWorldYaml["^BaseWorld"].ToDictionary()["MusicPlaylist"].ToDictionary();
			Assert.That(playlist["ShellmapMusic"].Value, Is.EqualTo("drok"));
		}

		static DirectoryInfo FindRepoRoot()
		{
			var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
			while (dir != null && !File.Exists(Path.Combine(dir.FullName, "mods", "ra2", "mod.yaml")))
				dir = dir.Parent;
			Assert.That(dir, Is.Not.Null, "Could not locate repository root containing mods/ra2/mod.yaml.");
			return dir;
		}

		[Test]
		public void NuclearMissileDescentRendersAboveBuildings()
		{
			var root = FindRepoRoot();
			var miscSeq = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "sequences", "misc.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);

			var atomicDown = miscSeq["atomic"].ToDictionary()["down"].ToDictionary();
			var downOffset = FieldLoader.GetValue<float3>("Offset", atomicDown["Offset"].Value);
			var downZOffset = FieldLoader.GetValue<WDist>("ZOffset", atomicDown["ZOffset"].Value).Length;
			Assert.That(downOffset.Z, Is.GreaterThanOrEqualTo(200f));
			Assert.That(downZOffset, Is.GreaterThanOrEqualTo(1024));

			var smokeIdle = miscSeq["nukesmoke"].ToDictionary()["idle"].ToDictionary();
			Assert.That(FieldLoader.GetValue<float3>("Offset", smokeIdle["Offset"].Value).Z, Is.GreaterThanOrEqualTo(128f));

			var explosions = miscSeq["explosion"].ToDictionary();
			foreach (var key in new[] { "nuke_explosion", "nuke_ball" })
			{
				var seq = explosions[key].ToDictionary();
				Assert.That(FieldLoader.GetValue<float3>("Offset", seq["Offset"].Value).Z, Is.GreaterThanOrEqualTo(128f));
				Assert.That(FieldLoader.GetValue<WDist>("ZOffset", seq["ZOffset"].Value).Length, Is.GreaterThanOrEqualTo(1024));
			}
		}

		[Test]
		public void RubbleSequencesUseFlatGroundDepth()
		{
			var root = FindRepoRoot();
			var defaultsSeq = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "sequences", "defaults.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);

			foreach (var parent in new[] { "^CivStructure", "^TechStructure" })
			{
				var rubble = defaultsSeq[parent].ToDictionary()["rubble"].ToDictionary();
				Assert.That(rubble["ZRamp"].Value, Is.EqualTo("1"), $"{parent}.rubble must set ZRamp: 1");
				Assert.That(rubble.ContainsKey("DepthSprite"), Is.True, $"{parent}.rubble must explicitly clear DepthSprite");
				Assert.That(string.IsNullOrEmpty(rubble["DepthSprite"].Value), Is.True, $"{parent}.rubble DepthSprite must be empty");
				Assert.That(rubble.ContainsKey("OffsetZ"), Is.True, $"{parent}.rubble must override inherited building Offset.Z");
				var offsetZ = FieldLoader.GetValue<float>("OffsetZ", rubble["OffsetZ"].Value);
				Assert.That(offsetZ, Is.InRange(0f, 1f), $"{parent}.rubble OffsetZ must stay at ground level");
			}
		}

		[Test]
		public void SkirmishValueBoxMatchesPanelRegionWithoutTiling()
		{
			var root = FindRepoRoot();
			var ra2Chrome = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "chrome.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			var yrChrome = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "chrome.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);

			var valueBox = ra2Chrome["ra2-skirmish-value"].ToDictionary();
			var region = FieldLoader.GetValue<int[]>("PanelRegion", valueBox["PanelRegion"].Value);
			Assert.That(region, Is.EqualTo(new[] { 146, 600, 1, 1, 50, 24, 1, 1 }));
			Assert.That(ra2Chrome["ra2-skirmish-yr-value"].ToDictionary()["Inherits"].Value, Is.EqualTo("ra2-skirmish-value"));
			Assert.That(yrChrome.ContainsKey("ra2-skirmish-yr-value"), Is.False);
			Assert.That(yrChrome.ContainsKey("ra2-skirmish-yr-track"), Is.False);
		}

		[Test]
		public void SpySatRevealsMapOnlyForOwner()
		{
			var root = FindRepoRoot();
			var alliedStructures = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "rules", "allied-structures.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);

			var spysat = alliedStructures["gaspysat"].ToDictionary();
			var revealsMap = spysat["RevealsMap"].ToDictionary();
			Assert.That(FieldLoader.GetValue<bool>("OwnerOnly", revealsMap["OwnerOnly"].Value), Is.True);
			Assert.That(revealsMap["RequiresCondition"].Value, Does.Contain("!lowpower"));
			Assert.That(revealsMap["RequiresCondition"].Value, Does.Not.Contain("build-incomplete"));
		}

		[Test]
		public void ProductionQueuesEnforce30PerItemAnd30Total()
		{
			var root = FindRepoRoot();
			var playerRules = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "rules", "player.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);

			var player = playerRules["Player"].ToDictionary();
			foreach (var queueKey in new[] { "SharedProductionQueue@Vehicle", "SharedProductionQueue@Infantry", "SharedProductionQueue@Aircraft", "SharedProductionQueue@Ship" })
			{
				var q = player[queueKey].ToDictionary();
				Assert.That(FieldLoader.GetValue<int>("ItemLimit", q["ItemLimit"].Value), Is.EqualTo(30), queueKey);
				Assert.That(FieldLoader.GetValue<int>("QueueLimit", q["QueueLimit"].Value), Is.EqualTo(30), queueKey);
			}
		}

		[Test]
		public void InfantryAndDogAnimationAndLeapSpeedsAreBalanced()
		{
			var root = FindRepoRoot();
			var alliedInfRules = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "rules", "allied-infantry.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			var dog = alliedInfRules["dog"].ToDictionary();
			var dogLeap = dog["AttackLeap"].ToDictionary();
			Assert.That(FieldLoader.GetValue<int>("Speed", dogLeap["Speed"].Value), Is.InRange(140, 220));
			Assert.That(FieldLoader.GetValue<int>("ArcHeight", dogLeap["ArcHeight"].Value), Is.GreaterThan(0));
			Assert.That(dog["WithIdleOverlay@leap"].ToDictionary()["Sequence"].Value, Is.EqualTo("jump"));

			var defaultsSeq = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "sequences", "defaults.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			var animal = defaultsSeq["^Animal"].ToDictionary();
			Assert.That(FieldLoader.GetValue<int>("Tick", animal["run"].ToDictionary()["Tick"].Value), Is.EqualTo(120));
			Assert.That(FieldLoader.GetValue<int>("Tick", animal["die1"].ToDictionary()["Tick"].Value), Is.EqualTo(80));
			Assert.That(FieldLoader.GetValue<int>("Tick", animal["die2"].ToDictionary()["Tick"].Value), Is.EqualTo(80));

			var armed = defaultsSeq["^ArmedInfantry"].ToDictionary();
			Assert.That(FieldLoader.GetValue<int>("Tick", armed["shoot"].ToDictionary()["Tick"].Value), Is.EqualTo(80));

			var alliedInfSeq = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "sequences", "allied-infantry.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			Assert.That(FieldLoader.GetValue<int>("Tick", alliedInfSeq["adog"].ToDictionary()["run"].ToDictionary()["Tick"].Value), Is.EqualTo(80));
			var e1Seq = alliedInfSeq["e1"].ToDictionary();
			Assert.That(FieldLoader.GetValue<int>("Tick", e1Seq["deploy"].ToDictionary()["Tick"].Value), Is.EqualTo(40));
			Assert.That(FieldLoader.GetValue<int>("Tick", e1Seq["undeploy"].ToDictionary()["Tick"].Value), Is.EqualTo(40));

			var yrOverridesSeq = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "sequences", "yr-allied-soviet-overrides.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			var ggiSeq = yrOverridesSeq["ggi"].ToDictionary();
			Assert.That(FieldLoader.GetValue<int>("Tick", ggiSeq["deploy"].ToDictionary()["Tick"].Value), Is.EqualTo(40));
			Assert.That(FieldLoader.GetValue<int>("Tick", ggiSeq["undeploy"].ToDictionary()["Tick"].Value), Is.EqualTo(40));

			var yrInfSeq = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "sequences", "yuri-infantry.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			Assert.That(FieldLoader.GetValue<int>("Tick", yrInfSeq["init"].ToDictionary()["run"].ToDictionary()["Tick"].Value), Is.EqualTo(120));
			Assert.That(FieldLoader.GetValue<int>("Tick", yrInfSeq["brute"].ToDictionary()["run"].ToDictionary()["Tick"].Value), Is.EqualTo(120));
			Assert.That(FieldLoader.GetValue<int>("Tick", yrInfSeq["brute"].ToDictionary()["shoot"].ToDictionary()["Tick"].Value), Is.EqualTo(80));

			var sovInfSeq = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "sequences", "soviet-infantry.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			Assert.That(FieldLoader.GetValue<int>("Tick", sovInfSeq["deso"].ToDictionary()["deploy"].ToDictionary()["Tick"].Value), Is.EqualTo(40));
			var dogJump = sovInfSeq["dog"].ToDictionary()["jump"].ToDictionary();
			Assert.That(FieldLoader.GetValue<int>("Facings", dogJump["Facings"].Value), Is.EqualTo(32));
			Assert.That(FieldLoader.GetValue<int>("ShadowStart", dogJump["ShadowStart"].Value), Is.EqualTo(32));

			var skirmishSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Widgets", "Logic", "RA2SkirmishLobbyLogic.cs"));
			Assert.That(skirmishSrc, Does.Contain("Map.Status == MapStatus.Available"));
			Assert.That(skirmishSrc, Does.Not.Contain("mapHasCustomRules || (orders.LobbyInfo.GlobalSettings.MapStatus & Session.MapStatus.UnsafeCustomRules)"));

			var networkSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Widgets", "Logic", "RA2NetworkLobbyLogic.cs"));
			Assert.That(networkSrc, Does.Contain("currentMap.Status == MapStatus.Available"));
			Assert.That(networkSrc, Does.Not.Contain("mapHasCustomRules || (orders.LobbyInfo.GlobalSettings.MapStatus & Session.MapStatus.UnsafeCustomRules)"));

			// Lock Soviet and Yuri 52x32 repair/sell (dx=13,1) and 32x28 tab (dx=0,0,0,3) sidebar atlas alignment.
			var retailUiSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.AssetGenerator", "RetailUi.cs"));
			Assert.That(retailUiSrc, Does.Contain("var repairDx = yOff == 0 ? 0 : 13;"));
			Assert.That(retailUiSrc, Does.Contain("var sellDx = yOff == 0 ? 0 : 1;"));
			Assert.That(retailUiSrc, Does.Contain("var tabOffsets = yOff == 0 ? new[] { 6, 3, 0, 0 } : new[] { 0, 0, 0, 3 };"));

			var retailUiYuriSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.AssetGenerator", "RetailUi.Yuri.cs"));
			Assert.That(retailUiYuriSrc, Does.Contain("172 + 13, 124"));
			Assert.That(retailUiYuriSrc, Does.Contain("242 + 13, 124"));
			Assert.That(retailUiYuriSrc, Does.Contain("172 + 1, 158"));
			Assert.That(retailUiYuriSrc, Does.Contain("242 + 1, 158"));
			Assert.That(retailUiYuriSrc, Does.Contain("var tabOffsets = new[] { 0, 0, 0, 3 };"));
		}

		[Test]
		public void GameSpeedsAndLeapRespect16msFastestTimestep()
		{
			Assert.That(OpenRA.Mods.Cnc.Activities.Leap.ResolveStepSpeed(185, 16), Is.EqualTo(74));
			Assert.That(OpenRA.Mods.Cnc.Activities.Leap.ResolveStepSpeed(185, 40), Is.EqualTo(185));

			var root = FindRepoRoot();
			var expected = new (string Id, string Name, int Timestep)[]
			{
				("slowest", "options-game-speed.slowest", 50),
				("slower", "options-game-speed.slower", 40),
				("default", "options-game-speed.normal", 35),
				("fast", "options-game-speed.fast", 30),
				("faster", "options-game-speed.faster", 20),
				("fastest", "options-game-speed.fastest", 16),
			};

			foreach (var mod in new[] { "ra2", "yr" })
			{
				var modYaml = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", mod, "mod.yaml")).ToDictionary(n => n.Key, n => n.Value);
				var gameSpeeds = modYaml["GameSpeeds"].ToDictionary();
				Assert.That(gameSpeeds["DefaultSpeed"].Value, Is.EqualTo("default"));
				var speeds = gameSpeeds["Speeds"].Nodes;
				Assert.That(speeds.Count, Is.EqualTo(expected.Length), $"Unexpected speed count in {mod}/mod.yaml");
				for (var i = 0; i < expected.Length; i++)
				{
					var node = speeds[i];
					var fields = node.Value.ToDictionary();
					Assert.That(node.Key, Is.EqualTo(expected[i].Id));
					Assert.That(fields["Name"].Value, Is.EqualTo(expected[i].Name));
					Assert.That(FieldLoader.GetValue<int>("Timestep", fields["Timestep"].Value), Is.EqualTo(expected[i].Timestep));
				}
			}
		}

		[Test]
		public void RetailMoviesUsesBuiltInBinkDecoderWithoutFfmpeg()
		{
			var root = FindRepoRoot();
			var retailMoviesSource = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.AssetGenerator", "RetailMovies.cs"));
			Assert.That(retailMoviesSource, Does.Contain("new BinkVideo("));
			Assert.That(retailMoviesSource, Does.Not.Contain("ffmpeg").IgnoreCase);
			Assert.That(retailMoviesSource, Does.Not.Contain("ProcessStartInfo"));

			var assetHelperSource = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.AssetGenerator", "AssetPathHelper.cs"));
			Assert.That(assetHelperSource, Does.Not.Contain("ResolveFfmpegPath"));

			var buildScript = File.ReadAllText(Path.Combine(root.FullName, "packaging", "windows", "Build-WindowsRelease.ps1"));
			Assert.That(buildScript, Does.Not.Contain("ffmpeg.exe").IgnoreCase);
			Assert.That(buildScript, Does.Not.Contain("Resolve-OptionalFfmpeg"));

			// Verify a standard 44-byte stereo 44.1 kHz 16-bit PCM WAV header parses cleanly via OpenRA WavFormat.
			var samplePcm = new byte[1764];
			for (var i = 0; i < samplePcm.Length; i++)
				samplePcm[i] = (byte)(i & 0xFF);

			using var ms = new MemoryStream();
			using (var writer = new BinaryWriter(ms, System.Text.Encoding.ASCII, leaveOpen: true))
			{
				const short channels = 2;
				const int sampleRate = 44100;
				const short sampleBits = 16;
				const short blockAlign = channels * (sampleBits / 8);
				writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
				writer.Write(36 + samplePcm.Length);
				writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
				writer.Write(16);
				writer.Write((short)1);
				writer.Write(channels);
				writer.Write(sampleRate);
				writer.Write(sampleRate * blockAlign);
				writer.Write(blockAlign);
				writer.Write(sampleBits);
				writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));
				writer.Write(samplePcm.Length);
				writer.Write(samplePcm);
			}

			ms.Position = 0;
			using var wav = new OpenRA.Mods.Common.AudioLoaders.WavFormat(ms);
			Assert.That(wav.Channels, Is.EqualTo(2));
			Assert.That(wav.SampleRate, Is.EqualTo(44100));
			Assert.That(wav.SampleBits, Is.EqualTo(16));
			using var pcmOut = wav.GetPCMInputStream();
			Assert.That(pcmOut.ReadAllBytes(), Is.EqualTo(samplePcm));
		}

		[Test]
		public void ChronoUnitsUseGreenMoveCursorAndSpyDisguisePipIsOwnerOnly()
		{
			var root = FindRepoRoot();
			var alliedInfRules = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "rules", "allied-infantry.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			var sovietInfRules = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "rules", "soviet-infantry.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			var alliedStructRules = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "rules", "allied-structures.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);

			foreach (var (actorName, actorNode) in new[] { ("cleg", alliedInfRules["cleg"]), ("ccomand", alliedInfRules["ccomand"]), ("civan", sovietInfRules["civan"]) })
			{
				var chrono = actorNode.ToDictionary()["PortableChrono"].ToDictionary();
				Assert.That(chrono["TargetCursor"].Value, Is.EqualTo("move"), actorName);
				Assert.That(chrono["DeployCursor"].Value, Is.EqualTo("deploy"), actorName);
				Assert.That(chrono["DeployBlockedCursor"].Value, Is.EqualTo("deploy-blocked"), actorName);
			}

			var gacsph = alliedStructRules["gacsph"].ToDictionary()["ChronoshiftPower@chronoshift"].ToDictionary();
			Assert.That(gacsph["SelectionCursor"].Value, Is.EqualTo("chronosphere"));
			Assert.That(gacsph["TargetCursor"].Value, Is.EqualTo("chronosphere"));

			var spyDisguisePip = alliedInfRules["spy"].ToDictionary()["WithDecoration@disguise"].ToDictionary();
			Assert.That(FieldLoader.GetValue<bool>("OwnerOnly", spyDisguisePip["OwnerOnly"].Value), Is.True);

			var rocketeerProdSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Traits", "Jumpjet", "RocketeerProduction.cs"));
			Assert.That(rocketeerProdSrc, Does.Not.Contain("CreationExitSpeedPercentageInit(50)"));
		}

		[Test]
		public void InfantryAnimationParityAndBarracksExitNeverRegress()
		{
			var root = FindRepoRoot();

			// 1. Engine Animation.Tick() must advance deterministically by 40ms per simulation tick.
			var animSrc = File.ReadAllText(Path.Combine(root.FullName, "engine", "OpenRA.Game", "Graphics", "Animation.cs"));
			Assert.That(animSrc, Does.Contain("Tick(40);"));
			Assert.That(animSrc, Does.Not.Contain("world.Timestep"));

			static Dictionary<string, MiniYaml> LoadYaml(string path) =>
				MiniYaml.FromFile(path).ToDictionary(n => n.Key, n => n.Value);

			static void AssertTick(Dictionary<string, MiniYaml> seqs, string actor, string sequence, int expectedTick, string fileLabel)
			{
				var actorMap = seqs[actor].ToDictionary();
				var seqMap = actorMap[sequence].ToDictionary();
				Assert.That(FieldLoader.GetValue<int>("Tick", seqMap["Tick"].Value), Is.EqualTo(expectedTick), $"{fileLabel}: {actor}.{sequence}");
			}

			var defaultsSeq = LoadYaml(Path.Combine(root.FullName, "mods", "ra2", "sequences", "defaults.yaml"));
			var alliedSeq = LoadYaml(Path.Combine(root.FullName, "mods", "ra2", "sequences", "allied-infantry.yaml"));
			var sovietSeq = LoadYaml(Path.Combine(root.FullName, "mods", "ra2", "sequences", "soviet-infantry.yaml"));
			var yuriSeq = LoadYaml(Path.Combine(root.FullName, "mods", "yr", "sequences", "yuri-infantry.yaml"));
			var yrOverridesSeq = LoadYaml(Path.Combine(root.FullName, "mods", "yr", "sequences", "yr-allied-soviet-overrides.yaml"));

			// 2. Deploy / undeploy sequences must stay at Tick: 40 (1 sim tick per frame).
			AssertTick(alliedSeq, "e1", "deploy", 40, "allied-infantry");
			AssertTick(alliedSeq, "e1", "undeploy", 40, "allied-infantry");
			AssertTick(yrOverridesSeq, "ggi", "deploy", 40, "yr-overrides");
			AssertTick(yrOverridesSeq, "ggi", "undeploy", 40, "yr-overrides");
			AssertTick(sovietSeq, "deso", "deploy", 40, "soviet-infantry");
			AssertTick(sovietSeq, "terror", "deploy", 40, "soviet-infantry");
			AssertTick(sovietSeq, "ivan", "deploy", 40, "soviet-infantry");
			AssertTick(sovietSeq, "yuri", "deploy", 40, "soviet-infantry");
			AssertTick(sovietSeq, "yuri", "undeploy", 40, "soviet-infantry");

			// 3. Walk / idle / cheer (Tick: 120) and dog gallop (Tick: 80).
			AssertTick(alliedSeq, "adog", "run", 80, "allied-infantry");
			Assert.That(sovietSeq["dog"].ToDictionary().ContainsKey("run"), Is.False, "dog must inherit adog.run");
			AssertTick(defaultsSeq, "^Animal", "run", 120, "defaults");
			foreach (var actor in new[] { "e1", "seal", "tany", "jumpjet" })
				AssertTick(alliedSeq, actor, "run", 120, "allied-infantry");

			foreach (var actor in new[] { "e2", "flakt", "shk", "terror", "deso", "ivan" })
				AssertTick(sovietSeq, actor, "run", 120, "soviet-infantry");

			foreach (var actor in new[] { "init", "brute", "virus", "slav" })
				AssertTick(yuriSeq, actor, "run", 120, "yuri-infantry");

			foreach (var actor in new[] { "ggi", "boris" })
				AssertTick(yrOverridesSeq, actor, "run", 120, "yr-overrides");

			foreach (var seq in new[] { "idle1", "idle2", "cheer" })
			{
				AssertTick(defaultsSeq, "^BasicInfantry", seq, 120, "defaults");
				AssertTick(yrOverridesSeq, "ggi", seq, 120, "yr-overrides");
				AssertTick(yrOverridesSeq, "boris", seq, 120, "yr-overrides");
				AssertTick(alliedSeq, "jumpjet", seq, 120, "allied-infantry");
			}

			AssertTick(alliedSeq, "seal", "swim-run", 120, "allied-infantry");
			AssertTick(alliedSeq, "tany", "swim-run", 120, "allied-infantry");

			// 4. Combat / crawl / prone transition / death sequences (Tick: 80).
			AssertTick(defaultsSeq, "^Animal", "die1", 80, "defaults");
			AssertTick(defaultsSeq, "^Animal", "die2", 80, "defaults");
			foreach (var seq in new[] { "die1", "die2", "die4", "die5", "die6" })
				AssertTick(defaultsSeq, "^BasicInfantry", seq, 80, "defaults");

			foreach (var seq in new[] { "liedown", "standup", "prone-run" })
				AssertTick(defaultsSeq, "^ProneInfantry", seq, 80, "defaults");

			AssertTick(defaultsSeq, "^ArmedInfantry", "shoot", 80, "defaults");
			AssertTick(defaultsSeq, "^ArmedInfantry", "prone-shoot", 80, "defaults");
			AssertTick(alliedSeq, "e1", "shoot-deployed", 80, "allied-infantry");
			AssertTick(alliedSeq, "cleg", "shoot", 80, "allied-infantry");
			foreach (var seq in new[] { "prone-run", "shoot", "prone-shoot", "liedown", "standup", "fly", "shoot-air" })
				AssertTick(alliedSeq, "jumpjet", seq, 80, "allied-infantry");

			AssertTick(sovietSeq, "terror", "shoot", 80, "soviet-infantry");
			AssertTick(sovietSeq, "deso", "deployed-shoot", 80, "soviet-infantry");
			AssertTick(yuriSeq, "brute", "shoot", 80, "yuri-infantry");
			AssertTick(yuriSeq, "slav", "shoot", 80, "yuri-infantry");
			foreach (var seq in new[] { "shoot", "shoot-deployed", "prone-run", "liedown", "standup" })
				AssertTick(yrOverridesSeq, "ggi", seq, 80, "yr-overrides");

			foreach (var seq in new[] { "shoot", "prone-run", "liedown", "standup" })
				AssertTick(yrOverridesSeq, "boris", seq, 80, "yr-overrides");

			// 5. Barracks doorway offset & normal full-speed infantry exit invariant.
			Assert.That(new CreationExitSpeedPercentageInit(100).Value, Is.EqualTo(100));

			var alliedStructs = LoadYaml(Path.Combine(root.FullName, "mods", "ra2", "rules", "allied-structures.yaml"));
			var sovietStructs = LoadYaml(Path.Combine(root.FullName, "mods", "ra2", "rules", "soviet-structures.yaml"));
			var yuriStructs = LoadYaml(Path.Combine(root.FullName, "mods", "yr", "rules", "yuri-structures.yaml"));
			Assert.That(alliedStructs["gapile"].ToDictionary().ContainsKey("RocketeerProduction"), Is.True);
			Assert.That(sovietStructs["nahand"].ToDictionary().ContainsKey("RocketeerProduction"), Is.True);
			Assert.That(yuriStructs["yabrck"].ToDictionary().ContainsKey("RocketeerProduction"), Is.True);

			var rocketeerProdSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Traits", "Jumpjet", "RocketeerProduction.cs"));
			Assert.That(rocketeerProdSrc, Does.Contain("preferredExit == offset && nativeExitOffset != WVec.Zero"));
			Assert.That(rocketeerProdSrc, Does.Not.Contain("CreationExitSpeedPercentageInit(50)"));

			var mobileSrc = File.ReadAllText(Path.Combine(root.FullName, "engine", "OpenRA.Mods.Common", "Traits", "Mobile.cs"));
			Assert.That(mobileSrc, Does.Contain("init.GetValue<CreationExitSpeedPercentageInit, int>(100)"));
			Assert.That(mobileSrc, Does.Contain("SkipsCreationReturnToCell"));
		}

		[Test]
		public void HarvesterQueueTemporalChronoAndAircraftFixesNeverRegress()
		{
			var root = FindRepoRoot();

			// 1. Harvesters fall back to map-wide / immovable-only search and ClosestProc falls back when all refineries hit MaxUnloadQueue.
			var findDeliverSrc = File.ReadAllText(Path.Combine(root.FullName, "engine", "OpenRA.Mods.Common", "Activities", "FindAndDeliverResources.cs"));
			Assert.That(findDeliverSrc, Does.Contain("SearchHarvestableCell(self, procLoc ?? self.Location, procLoc, null, BlockedByActor.Stationary)"));
			Assert.That(findDeliverSrc, Does.Contain("SearchHarvestableCell(self, procLoc ?? self.Location, procLoc, null, BlockedByActor.Immovable)"));

			var harvesterSrc = File.ReadAllText(Path.Combine(root.FullName, "engine", "OpenRA.Mods.Common", "Traits", "Harvester.cs"));
			Assert.That(harvesterSrc, Does.Contain("preferred.Count > 0 ? preferred : allRefineries"));

			// 2. Selling an Airfield trims and refunds excess queued aircraft above ProducerCapacity().
			var prodQueueSrc = File.ReadAllText(Path.Combine(root.FullName, "engine", "OpenRA.Mods.Common", "Traits", "Player", "ProductionQueue.cs"));
			Assert.That(prodQueueSrc, Does.Contain("var capacity = ProducerCapacity();"));
			Assert.That(prodQueueSrc, Does.Contain("if (capacity != int.MaxValue && Queue.Count > capacity)"));

			// 3. RadBeam passes GuidedTarget directly and Attack overrides GetTargets so Ra2TemporalTarget freezes buildings reliably.
			var radBeamSrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Projectiles", "RadBeam.cs"));
			Assert.That(radBeamSrc, Does.Contain("args.GuidedTarget.IsValidFor(args.SourceActor) ? args.GuidedTarget : Target.FromPos(target)"));

			var attackSrc = File.ReadAllText(Path.Combine(root.FullName, "engine", "OpenRA.Mods.Common", "Activities", "Attack.cs"));
			Assert.That(attackSrc, Does.Contain("public override IEnumerable<Target> GetTargets(Actor self)"));

			// 4. RA2 & YR infantry subcell offsets match original spacing (0.50-0.71 cells).
			var ra2ModYaml = File.ReadAllText(Path.Combine(root.FullName, "mods", "ra2", "mod.yaml"));
			var yrModYaml = File.ReadAllText(Path.Combine(root.FullName, "mods", "yr", "mod.yaml"));
			Assert.That(ra2ModYaml, Does.Contain("SubCellsOffsets: 0,0,0, -362,0,0, 0,362,0, 362,0,0"));
			Assert.That(yrModYaml, Does.Contain("SubCellsOffsets: 0,0,0, -362,0,0, 0,362,0, 362,0,0"));

			// 5. Chrono units skip creation ReturnToCellActivity walking and ignore self when validating teleport destination.
			var chronoSrc = File.ReadAllText(Path.Combine(root.FullName, "engine", "OpenRA.Mods.Cnc", "Traits", "PortableChrono.cs"));
			Assert.That(chronoSrc, Does.Contain("public bool SkipsCreationReturnToCell => !IsTraitDisabled && Info.TeleportOnMove;"));

			var teleportSrc = File.ReadAllText(Path.Combine(root.FullName, "engine", "OpenRA.Mods.Cnc", "Activities", "Teleport.cs"));
			Assert.That(teleportSrc, Does.Contain("pos.CanEnterCell(tile, self)"));

			// 6. Fixed-wing planes (^Plane & pdplane) do not bob or climb over buildings, while VTOL takeoff respects AltitudeVelocity.
			var defaultsRules = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "rules", "defaults.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			var planeDict = defaultsRules["^Plane"].ToDictionary();
			Assert.That(planeDict.ContainsKey("Hovers@CRUISING"), Is.False);
			Assert.That(FieldLoader.GetValue<bool>("UseBuildingClearance", planeDict["Aircraft"].ToDictionary()["UseBuildingClearance"].Value), Is.False);

			var aircraftRules = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "rules", "aircraft.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			Assert.That(FieldLoader.GetValue<bool>("UseBuildingClearance", aircraftRules["pdplane"].ToDictionary()["Aircraft"].ToDictionary()["UseBuildingClearance"].Value), Is.False);
			Assert.That(FieldLoader.GetValue<int>("AltitudeVelocity", aircraftRules["zep"].ToDictionary()["Aircraft"].ToDictionary()["AltitudeVelocity"].Value), Is.EqualTo(45));

			var takeOffSrc = File.ReadAllText(Path.Combine(root.FullName, "engine", "OpenRA.Mods.Common", "Activities", "Air", "TakeOff.cs"));
			Assert.That(takeOffSrc, Does.Contain("var climbRate = aircraft.Info.VTOL"));

			// 7. War Factory hides closed-roof body during roof-open and sandwiches rising aircraft between back interior and front wall overlays.
			var warFactorySrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Traits", "WarFactoryProduction.cs"));
			Assert.That(warFactorySrc, Does.Contain("return WVec.Zero;"));

			var alliedStructs = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "rules", "allied-structures.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			var sovietStructs = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "rules", "soviet-structures.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			var yuriStructs = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "rules", "yuri-structures.yaml"))
				.ToDictionary(n => n.Key, n => n.Value);
			Assert.That(FieldLoader.GetValue<int>("Duration", alliedStructs["gaweap"].ToDictionary()["GrantConditionOnProduction@zeppelins"].ToDictionary()["Duration"].Value), Is.GreaterThanOrEqualTo(130));
			Assert.That(FieldLoader.GetValue<int>("Duration", sovietStructs["naweap"].ToDictionary()["GrantConditionOnProduction@zeppelins"].ToDictionary()["Duration"].Value), Is.GreaterThanOrEqualTo(130));
			Assert.That(alliedStructs["gaweap"].ToDictionary()["WithSpriteBody"].ToDictionary()["HideIdleCondition"].Value, Is.EqualTo("roof-open"));
			Assert.That(sovietStructs["naweap"].ToDictionary()["WithSpriteBody"].ToDictionary()["HideIdleCondition"].Value, Is.EqualTo("roof-open"));
			Assert.That(yuriStructs["yaweap"].ToDictionary()["WithSpriteBody"].ToDictionary()["HideIdleCondition"].Value, Is.EqualTo("roof-open"));
			Assert.That(alliedStructs["gaweap"].ToDictionary()["WithSpriteBody"].ToDictionary().ContainsKey("RequiresCondition"), Is.False);
			Assert.That(sovietStructs["naweap"].ToDictionary()["WithSpriteBody"].ToDictionary().ContainsKey("RequiresCondition"), Is.False);
			Assert.That(yuriStructs["yaweap"].ToDictionary()["WithSpriteBody"].ToDictionary().ContainsKey("RequiresCondition"), Is.False);

			var alliedSeq = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "sequences", "allied-structures.yaml"))
				.ToDictionary(n => n.Key, n => n.Value)["gaweap"].ToDictionary();
			var sovietSeq = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "ra2", "sequences", "soviet-structures.yaml"))
				.ToDictionary(n => n.Key, n => n.Value)["naweap"].ToDictionary();
			var yuriSeq = MiniYaml.FromFile(Path.Combine(root.FullName, "mods", "yr", "sequences", "yuri-structures.yaml"))
				.ToDictionary(n => n.Key, n => n.Value)["yaweap"].ToDictionary();
			Assert.That(alliedSeq["build-air-open"].ToDictionary()["Offset"].Value, Is.EqualTo("-30, -60, 56"));
			Assert.That(alliedSeq["build-air-inside"].ToDictionary()["Offset"].Value, Is.EqualTo("-30, -60, 1"));
			Assert.That(sovietSeq["build-air-open"].ToDictionary()["Offset"].Value, Is.EqualTo("-30, -60, 1"));
			Assert.That(sovietSeq["build-air-inside"].ToDictionary()["Offset"].Value, Is.EqualTo("-30, -60, 56"));
			Assert.That(yuriSeq["build-air-open"].ToDictionary()["Offset"].Value, Is.EqualTo("-30, -60, 56"));
			Assert.That(yuriSeq["build-air-inside"].ToDictionary()["Offset"].Value, Is.EqualTo("-30, -60, 1"));

			var exitOverlaySrc = File.ReadAllText(Path.Combine(root.FullName, "OpenRA.Mods.RA2", "Traits", "Render", "WithExitOverlay.cs"));
			Assert.That(exitOverlaySrc, Does.Contain("if (IsTraitDisabled || other == null || other.IsDead || other.Info.HasTraitInfo<AircraftInfo>())"));

			// 8. Chrono units distribute group destinations and teleport (instead of walking) when approaching attack/C4/attack-move targets.
			var orderGenSrc = File.ReadAllText(Path.Combine(root.FullName, "engine", "OpenRA.Mods.Common", "Orders", "UnitOrderGenerator.cs"));
			Assert.That(orderGenSrc, Does.Contain("o.Order.OrderID is \"Move\" or \"PortableChronoTeleport\""));

			Assert.That(chronoSrc, Does.Contain("public bool UsesTeleportMovement => !IsTraitDisabled && Info.TeleportOnMove;"));
			Assert.That(chronoSrc, Does.Contain("public Activity CreateTeleportActivity("));

			var moveAdjacentSrc = File.ReadAllText(Path.Combine(root.FullName, "engine", "OpenRA.Mods.Common", "Activities", "Move", "MoveAdjacentTo.cs"));
			Assert.That(moveAdjacentSrc, Does.Contain("ITeleportMover"));

			var moveWithinRangeSrc = File.ReadAllText(Path.Combine(root.FullName, "engine", "OpenRA.Mods.Common", "Activities", "Move", "MoveWithinRange.cs"));
			Assert.That(moveWithinRangeSrc, Does.Contain("SelectTeleportDestination"));

			var attackMoveSrc = File.ReadAllText(Path.Combine(root.FullName, "engine", "OpenRA.Mods.Common", "Traits", "AttackMove.cs"));
			Assert.That(attackMoveSrc, Does.Contain("ITeleportMover"));
		}
	}
}
