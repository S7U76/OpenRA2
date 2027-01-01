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

namespace OpenRA.Test
{
	[TestFixture]
	public class Ra2YrParityTest
	{
		static string RepoRoot => Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", ".."));

		static Dictionary<string, MiniYaml> LoadYaml(params string[] relativePath)
		{
			var full = Path.Combine(new[] { RepoRoot }.Concat(relativePath).ToArray());
			return MiniYaml.FromFile(full).ToDictionary(n => n.Key, n => n.Value);
		}

		static int GetBuildOrder(Dictionary<string, MiniYaml> rules, string actor)
		{
			var buildable = rules[actor].ToDictionary()["Buildable"].ToDictionary();
			return int.Parse(buildable["BuildPaletteOrder"].Value);
		}

		[Test]
		public void BaseRa2CivilianGarrisonRestrictsOccupiersAndDisablesPassengerVeterancy()
		{
			var defaults = LoadYaml("mods", "ra2", "rules", "defaults.yaml");
			var civ = defaults["^CivGarrisonBuilding"].ToDictionary();
			var cargo = civ["Cargo"].ToDictionary();
			var attack = civ["AttackGarrisoned"].ToDictionary();

			Assert.That(cargo["AllowedPassengers"].Value, Is.EqualTo("e1, e2"));
			Assert.That(attack["Armaments"].Value, Is.EqualTo("occupy"));
			Assert.That(attack["GrantExperienceToPassengers"].Value, Is.EqualTo("false"));

			var alliedInf = LoadYaml("mods", "ra2", "rules", "allied-infantry.yaml");
			var sovietInf = LoadYaml("mods", "ra2", "rules", "soviet-infantry.yaml");
			Assert.That(alliedInf["e1"].ToDictionary()["Armament@occupy"].ToDictionary()["Weapon"].Value, Is.EqualTo("UCPara"));
			Assert.That(sovietInf["e2"].ToDictionary()["Armament@occupy"].ToDictionary()["Weapon"].Value, Is.EqualTo("UCM1Carbine"));

			var mgs = LoadYaml("mods", "ra2", "weapons", "mgs.yaml");
			Assert.That(mgs["UCPara"].ToDictionary()["Warhead@1Dam"].ToDictionary()["Versus"].ToDictionary()["Plate"].Value, Is.EqualTo("70"));
		}

		[Test]
		public void YrCivilianGarrisonAllowsInitiateUsesOccupyOnlyAndGrantsPassengerVeterancy()
		{
			var yrBalance = LoadYaml("mods", "yr", "rules", "yr-balance-overrides.yaml");
			var civ = yrBalance["^CivGarrisonBuilding"].ToDictionary();
			var cargo = civ["Cargo"].ToDictionary();
			var bf = civ["YrBattleFortress"].ToDictionary();

			Assert.That(cargo["AllowedPassengers"].Value, Is.EqualTo("e1, e2, init"));
			Assert.That(bf["Armaments"].Value, Is.EqualTo("occupy"), "YR civilian buildings must fire occupy weapon only, never primary+occupy double fire.");
			Assert.That(bf["GrantExperienceToPassengers"].Value, Is.EqualTo("true"));

			var yuriInf = LoadYaml("mods", "yr", "rules", "yuri-infantry.yaml");
			Assert.That(yuriInf["init"].ToDictionary()["Armament@occupy"].ToDictionary()["Weapon"].Value, Is.EqualTo("UCInitiate"));

			var yrWeapons = LoadYaml("mods", "yr", "weapons", "yr-balance-weapons.yaml");
			Assert.That(yrWeapons.ContainsKey("UCInitiate"), Is.True);
			Assert.That(yrWeapons.ContainsKey("UCEliteInitiate"), Is.True);
			Assert.That(yrWeapons["UCPara"].ToDictionary()["Warhead@1Dam"].ToDictionary()["Versus"].ToDictionary()["Plate"].Value, Is.EqualTo("80"));
		}

		[Test]
		public void BaseRa2TanyaHasNoBuildLimitAndNoneArmorWhileYrRestoresHeroLimits()
		{
			var alliedInf = LoadYaml("mods", "ra2", "rules", "allied-infantry.yaml");
			var ra2Tany = alliedInf["tany"].ToDictionary();
			var ra2Buildable = ra2Tany["Buildable"].ToDictionary();

			Assert.That(ra2Buildable.ContainsKey("BuildLimit"), Is.False, "Base RA2 Tanya must not have BuildLimit=1.");
			Assert.That(ra2Tany["Armor"].ToDictionary()["Type"].Value, Is.EqualTo("None"));

			var yrBalance = LoadYaml("mods", "yr", "rules", "yr-balance-overrides.yaml");
			var yrAllied = LoadYaml("mods", "yr", "rules", "yr-allied-overrides.yaml");
			Assert.That(yrBalance["tany"].ToDictionary()["Buildable"].ToDictionary()["BuildLimit"].Value, Is.EqualTo("1"));
			Assert.That(yrAllied["tany"].ToDictionary()["Armor"].ToDictionary()["Type"].Value, Is.EqualTo("Flak"));
		}

		[Test]
		public void YrSovietOverridesRemoveStolenYuriPrime()
		{
			var yrSoviet = LoadYaml("mods", "yr", "rules", "yr-soviet-overrides.yaml");
			Assert.That(yrSoviet.ContainsKey("yuripr"), Is.True);
			Assert.That(yrSoviet["yuripr"].ToDictionary().ContainsKey("-Buildable"), Is.True);
		}

		[Test]
		public void SidebarBuildPaletteOrderFollowsTechProgressionAcrossRa2AndYr()
		{
			var alliedStruct = LoadYaml("mods", "ra2", "rules", "allied-structures.yaml");
			var sovietStruct = LoadYaml("mods", "ra2", "rules", "soviet-structures.yaml");
			var alliedInf = LoadYaml("mods", "ra2", "rules", "allied-infantry.yaml");
			var sovietInf = LoadYaml("mods", "ra2", "rules", "soviet-infantry.yaml");
			var alliedVeh = LoadYaml("mods", "ra2", "rules", "allied-vehicles.yaml");
			var sovietVeh = LoadYaml("mods", "ra2", "rules", "soviet-vehicles.yaml");
			var alliedNav = LoadYaml("mods", "ra2", "rules", "allied-naval.yaml");
			var yrAllied = LoadYaml("mods", "yr", "rules", "yr-allied-overrides.yaml");
			var yrSoviet = LoadYaml("mods", "yr", "rules", "yr-soviet-overrides.yaml");
			var yuriStruct = LoadYaml("mods", "yr", "rules", "yuri-structures.yaml");
			var yuriInf = LoadYaml("mods", "yr", "rules", "yuri-infantry.yaml");

			// Buildings
			Assert.That(GetBuildOrder(sovietStruct, "naweap"), Is.LessThan(GetBuildOrder(sovietStruct, "nayard")));
			Assert.That(GetBuildOrder(sovietStruct, "natech"), Is.LessThan(GetBuildOrder(yrSoviet, "naindp")));
			Assert.That(GetBuildOrder(alliedStruct, "gadept"), Is.LessThan(GetBuildOrder(yrAllied, "garobo")));
			Assert.That(GetBuildOrder(yrAllied, "garobo"), Is.LessThan(GetBuildOrder(alliedStruct, "gatech")));

			// Defenses
			Assert.That(GetBuildOrder(alliedStruct, "atesla"), Is.LessThan(GetBuildOrder(alliedStruct, "gtgcan")));
			Assert.That(GetBuildOrder(alliedStruct, "gtgcan"), Is.LessThan(GetBuildOrder(alliedStruct, "gagap")));
			Assert.That(GetBuildOrder(sovietStruct, "naflak"), Is.LessThan(GetBuildOrder(yrSoviet, "nabnkr")));
			Assert.That(GetBuildOrder(yrSoviet, "nabnkr"), Is.LessThan(GetBuildOrder(sovietStruct, "tesla")));
			Assert.That(GetBuildOrder(yuriStruct, "yaggun"), Is.LessThan(GetBuildOrder(yuriStruct, "natbnk")));

			// Infantry
			Assert.That(GetBuildOrder(alliedInf, "dog"), Is.LessThan(GetBuildOrder(yrAllied, "ggi")));
			Assert.That(GetBuildOrder(yrAllied, "ggi"), Is.LessThan(GetBuildOrder(alliedInf, "snipe")));
			Assert.That(GetBuildOrder(yrAllied, "ghost"), Is.LessThan(GetBuildOrder(alliedInf, "spy")));
			Assert.That(GetBuildOrder(alliedInf, "cleg"), Is.LessThan(GetBuildOrder(alliedInf, "tany")));
			Assert.That(GetBuildOrder(sovietInf, "shk"), Is.LessThan(GetBuildOrder(sovietInf, "flakt")));
			Assert.That(GetBuildOrder(yuriInf, "brute"), Is.LessThan(GetBuildOrder(yuriInf, "virus")));

			// Vehicles & Ships
			Assert.That(GetBuildOrder(alliedVeh, "mtnk"), Is.LessThan(GetBuildOrder(alliedVeh, "fv")));
			Assert.That(GetBuildOrder(alliedVeh, "fv"), Is.LessThan(GetBuildOrder(yrAllied, "robo")));
			Assert.That(GetBuildOrder(yrAllied, "bfrt"), Is.LessThan(GetBuildOrder(alliedVeh, "amcv")));
			Assert.That(GetBuildOrder(sovietVeh, "htk"), Is.LessThan(GetBuildOrder(sovietVeh, "dron")));
			Assert.That(GetBuildOrder(sovietVeh, "dron"), Is.LessThan(GetBuildOrder(sovietVeh, "v3")));
			Assert.That(GetBuildOrder(sovietVeh, "dtruck"), Is.LessThan(GetBuildOrder(sovietVeh, "apoc")));
			Assert.That(GetBuildOrder(alliedNav, "aegis"), Is.LessThan(GetBuildOrder(alliedNav, "dlph")));
		}

		[Test]
		public void ReleasePackagingScriptsLockDeveloperModeOff()
		{
			var winScript = File.ReadAllText(Path.Combine(RepoRoot, "packaging", "windows", "Build-WindowsRelease.ps1"));
			var unixScript = File.ReadAllText(Path.Combine(RepoRoot, "packaging", "build-unix-release.sh"));

			foreach (var script in new[] { winScript, unixScript })
			{
				Assert.That(script, Does.Contain("mods/ra2/rules/player.yaml"));
				Assert.That(script, Does.Contain("mods/ra2/rules/campaign-rules.yaml"));
				Assert.That(script, Does.Contain("CheckboxEnabled: false"));
				Assert.That(script, Does.Contain("CheckboxLocked: true"));
				Assert.That(script, Does.Contain("CheckboxVisible: false"));
			}
		}
	}
}
