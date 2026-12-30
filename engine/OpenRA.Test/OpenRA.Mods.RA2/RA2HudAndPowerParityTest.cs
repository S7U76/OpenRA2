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

using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.RA2.Widgets;

namespace OpenRA.Test
{
	[TestFixture]
	public class RA2HudAndPowerParityTest
	{
		static string FindRepoRoot()
		{
			var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
			while (dir != null)
			{
				if (Directory.Exists(Path.Combine(dir.FullName, "mods", "ra2")))
					return dir.FullName;

				dir = dir.Parent;
			}

			Assert.Fail("Could not locate repository root containing mods/ra2.");
			return null;
		}

		[TestCase(TestName = "Engineers and harvesters use classic RA2 green target lines instead of red")]
		public void EngineersAndHarvestersUseGreenTargetLines()
		{
			var root = FindRepoRoot();

			var inf = MiniYaml.FromFile(Path.Combine(root, "mods", "ra2", "rules", "allied-infantry.yaml"))
				.ToDictionary(n => n.Key, n => n.Value.ToDictionary());
			var eng = inf["engineer"];
			Assert.That(eng["Captures"].ToDictionary()["TargetLineColor"].Value, Is.EqualTo("00AA00"));
			Assert.That(eng["InstantlyRepairs"].ToDictionary()["TargetLineColor"].Value, Is.EqualTo("00AA00"));
			Assert.That(eng["RepairsBridges"].ToDictionary()["TargetLineColor"].Value, Is.EqualTo("00AA00"));
			Assert.That(eng["DeliversCash"].ToDictionary()["TargetLineColor"].Value, Is.EqualTo("00AA00"));

			var alliedVeh = MiniYaml.FromFile(Path.Combine(root, "mods", "ra2", "rules", "allied-vehicles.yaml"))
				.ToDictionary(n => n.Key, n => n.Value.ToDictionary());
			var cminHarv = alliedVeh["cmin"]["Harvester"].ToDictionary();
			Assert.That(cminHarv["HarvestLineColor"].Value, Is.EqualTo("00AA00"));
			Assert.That(cminHarv["DeliverLineColor"].Value, Is.EqualTo("00AA00"));

			var sovietVeh = MiniYaml.FromFile(Path.Combine(root, "mods", "ra2", "rules", "soviet-vehicles.yaml"))
				.ToDictionary(n => n.Key, n => n.Value.ToDictionary());
			var harv = sovietVeh["harv"]["Harvester"].ToDictionary();
			Assert.That(harv["HarvestLineColor"].Value, Is.EqualTo("00AA00"));
			Assert.That(harv["DeliverLineColor"].Value, Is.EqualTo("00AA00"));
		}

		[TestCase(TestName = "Unpowered buildings keep animating on low power while powered buildings pause")]
		public void LowPowerBuildingAnimationsMatchRetailRules()
		{
			var root = FindRepoRoot();

			var allied = MiniYaml.FromFile(Path.Combine(root, "mods", "ra2", "rules", "allied-structures.yaml"))
				.ToDictionary(n => n.Key, n => n.Value.ToDictionary());

			// Airforce Command (gaairc), Construction Yard (gacnst), and Power Plant (gapowr) are Powered=no.
			foreach (var overlay in new[] { "WithIdleOverlay@top", "WithIdleOverlay@bottom", "WithIdleOverlay@mid", "WithIdleOverlay@lights" })
				Assert.That(allied["gaairc"][overlay].ToDictionary().ContainsKey("PauseOnCondition"), Is.False);
			Assert.That(allied["gaairc"]["ProvidesRadar"].ToDictionary()["RequiresCondition"].Value, Is.EqualTo("!lowpower"));
			Assert.That(allied["gacnst"]["WithIdleOverlay@fans"].ToDictionary().ContainsKey("PauseOnCondition"), Is.False);
			Assert.That(allied["gapowr"]["WithIdleOverlay@glow"].ToDictionary().ContainsKey("PauseOnCondition"), Is.False);

			// Ore Purifier (gaorep) is Powered=true and pauses its glow animation on low power.
			Assert.That(allied["gaorep"].ContainsKey("GrantConditionOnPowerState@LOWPOWER"), Is.True);
			Assert.That(allied["gaorep"]["WithIdleOverlay@glow"].ToDictionary()["PauseOnCondition"].Value, Is.EqualTo("lowpower"));

			var yrAllied = MiniYaml.FromFile(Path.Combine(root, "mods", "yr", "rules", "yr-allied-overrides.yaml"))
				.ToDictionary(n => n.Key, n => n.Value.ToDictionary());
			Assert.That(yrAllied["garobo"].ContainsKey("GrantConditionOnPowerState@LOWPOWER"), Is.True);
			Assert.That(yrAllied["garobo"]["WithIdleOverlay@lights"].ToDictionary()["PauseOnCondition"].Value, Is.EqualTo("lowpower || power-outage"));

			var yrSoviet = MiniYaml.FromFile(Path.Combine(root, "mods", "yr", "rules", "yr-soviet-overrides.yaml"))
				.ToDictionary(n => n.Key, n => n.Value.ToDictionary());
			Assert.That(yrSoviet["naindp"].ContainsKey("GrantConditionOnPowerState@LOWPOWER"), Is.True);
			Assert.That(yrSoviet["naindp"]["WithIdleOverlay@lights"].ToDictionary()["PauseOnCondition"].Value, Is.EqualTo("lowpower"));

			var soviet = MiniYaml.FromFile(Path.Combine(root, "mods", "ra2", "rules", "soviet-structures.yaml"))
				.ToDictionary(n => n.Key, n => n.Value.ToDictionary());
			Assert.That(soviet["naradr"]["WithIdleOverlay@dish"].ToDictionary()["PauseOnCondition"].Value, Is.EqualTo("lowpower"));
			Assert.That(allied["gaspysat"]["WithIdleOverlay@dish"].ToDictionary()["PauseOnCondition"].Value, Is.EqualTo("lowpower"));
		}

		[TestCase(TestName = "Classic RA2/YR HUD status messages match retail strings and formatting")]
		public void ClassicHudMessagesMatchRetailStrings()
		{
			Assert.That(WeatherStormWarningWidget.LowPowerMessage, Is.EqualTo("Low Power - Production Slowed"));
			Assert.That(WeatherStormWarningWidget.LightningStormApproachingMessage, Is.EqualTo("Warning: Catastrophic lightning storm approaching."));
			Assert.That(WeatherStormWarningWidget.LightningStormManifestingMessage, Is.EqualTo("Warning: Catastrophic lightning storm manifesting!"));
			Assert.That(WeatherStormWarningWidget.JustYouAndMeMessage, Is.EqualTo("From Computer: It's just you and me now!"));
			Assert.That(WeatherStormWarningWidget.FormatPlayerDefeated("Commander"), Is.EqualTo("Commander has been defeated!"));
			Assert.That(WeatherStormWarningWidget.FormatHasAllied("Allies", "Soviets"), Is.EqualTo("Allies has allied with Soviets"));
			Assert.That(WeatherStormWarningWidget.FormatAtWar("Allies", "Yuri"), Is.EqualTo("Allies declares war on Yuri"));
			Assert.That(WeatherStormWarningWidget.FormatPowerOffline(3750, 16), Is.EqualTo("Power Off-Line: 01:00"));
			Assert.That(WeatherStormWarningWidget.FormatPowerOffline(100, 16), Is.EqualTo("Power Off-Line: 00:02"));

			var playerYaml = MiniYaml.FromFile(Path.Combine(FindRepoRoot(), "mods", "ra2", "rules", "player.yaml"))
				.ToDictionary(n => n.Key, n => n.Value.ToDictionary());
			var pr = playerYaml["Player"]["PlayerResources"].ToDictionary();
			Assert.That(pr["InsufficientFundsNotification"].Value, Is.EqualTo("InsufficientFunds"));
			Assert.That(pr.ContainsKey("InsufficientFundsTextNotification"), Is.False);
		}
	}
}
