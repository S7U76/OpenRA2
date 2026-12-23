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
using System.IO;
using System.Linq;
using NUnit.Framework;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Traits;

namespace OpenRA.Test
{
	[TestFixture]
	public class Ra2FaithfulPortsTest
	{
		static string ModRoot => Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "mods", "ra2"));

		[Test]
		public void NuclearMissileUsesExactRa2FlightFrameCount()
		{
			var (ascent, descent) = Ra2NuclearMotion.FlightFrames;
			TestContext.Progress.WriteLine($"Ra2NuclearMotion.FlightFrames: ascent={ascent}, descent={descent}, total={ascent + descent}");
			// RA2 1.006 / YR 1.001 (WeaponTypeClass::Calculate_Speed overwrites NukePayload Speed=10 -> 235):
			// Reference timing at 62.22 FPS: ascent=195 frames (3.113s), descent=206 frames (3.297s),
			// impact=401 frames (6.410s), +21 frames NUKEBALL = 422 frames (6.782s).
			Assert.That(ascent, Is.InRange(190, 205), $"Unexpected GiantNukeUp ascent frames: {ascent}");
			Assert.That(descent, Is.InRange(195, 215), $"Unexpected GiantNukeDown descent frames: {descent}");
			Assert.That(ascent + descent, Is.InRange(390, 415), $"Total nuke flight frames to impact should match live game (~401), got {ascent + descent}");

			var sovietStructures = File.ReadAllText(Path.Combine(ModRoot, "rules", "soviet-structures.yaml"));
			Assert.That(sovietStructures, Does.Contain("\tRa2NukePower:"));
			Assert.That(sovietStructures, Does.Not.Contain("FlightDelay: 200"));
		}

		[Test]
		public void AirforceHqDestructionAndAirportBoundPlanesAreWired()
		{
			Assert.That(typeof(INotifyKilled).IsAssignableFrom(typeof(AirPads)), Is.True);
			Assert.That(typeof(Reservable).GetProperty(nameof(Reservable.ReservedActor)), Is.Not.Null);
			Assert.That(typeof(AircraftInfo).GetField(nameof(AircraftInfo.CrashIfNoResupplier)), Is.Not.Null);

			var aircraftYaml = File.ReadAllText(Path.Combine(ModRoot, "rules", "aircraft.yaml"));
			Assert.That(aircraftYaml, Does.Contain("CrashIfNoResupplier: true"));
		}

		[Test]
		public void CrazyIvanIfvChronoDelayAndCrNukeMatchRa21006()
		{
			var chronoInfo = new ChronoshiftableWithSpriteEffectInfo();
			Assert.That(chronoInfo.RevealDelay, Is.EqualTo(60));

			var explosionsYaml = File.ReadAllText(Path.Combine(ModRoot, "weapons", "explosions.yaml"));
			var crNukeStart = explosionsYaml.IndexOf("CRNuke:", StringComparison.Ordinal);
			Assert.That(crNukeStart, Is.GreaterThanOrEqualTo(0));
			var crNukeEnd = explosionsYaml.IndexOf("TerrorIFVExplosion:", crNukeStart, StringComparison.Ordinal);
			var crNukeSection = explosionsYaml[crNukeStart..crNukeEnd];

			Assert.That(crNukeSection, Does.Contain("Damage: 200"));
			Assert.That(crNukeSection, Does.Contain("ArmorPercentages: 100, 100, 100, 90, 50, 50, 60, 150, 20, 100, 100"));
			Assert.That(crNukeSection, Does.Contain("Explosions: terrorist_explosion"));
			Assert.That(crNukeSection, Does.Not.Contain("snukexpl.wav"));

			var alliedVehicles = File.ReadAllText(Path.Combine(ModRoot, "rules", "allied-vehicles.yaml"));
			Assert.That(alliedVehicles, Does.Not.Contain("RequiresCondition: !ifv-demo && !ifv-ivan"));
		}

		[Test]
		public void PrismTankCometWeaponsMatchRa21006Rules()
		{
			var zapsYaml = File.ReadAllText(Path.Combine(ModRoot, "weapons", "zaps.yaml"));
			var cometStart = zapsYaml.IndexOf("Comet:", StringComparison.Ordinal);
			var radStart = zapsYaml.IndexOf("RadBeamWeapon:", cometStart, StringComparison.Ordinal);
			var cometSection = zapsYaml[cometStart..radStart];

			Assert.That(cometSection, Does.Contain("InvalidTargets: Wall"));
			Assert.That(cometSection, Does.Contain("ShrapnelWeapon: CometFragment"));
			Assert.That(cometSection, Does.Contain("ShrapnelWeapon: SuperCometFragment"));
			Assert.That(cometSection, Does.Contain("ShrapnelCount: 5"));
			Assert.That(cometSection, Does.Contain("ShrapnelCount: 3"));
		}
	}
}
