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
using NUnit.Framework;
using OpenRA.Mods.RA2.FileFormats.Mpr;
using OpenRA.Mods.RA2.FileSystem;
using OpenRA.Primitives;

namespace OpenRA.Test
{
	[TestFixture]
	public class YrmMapLoaderTest
	{
		static string BuildMinimalYrm(string theater, string extraSections = "")
		{
			return $@"; Yuri's Revenge test map
[Basic]
Name=YR Test {theater}
Author=Unit Tester
NewINIFormat=4
MultiplayerOnly=1

[Map]
Theater={theater}
Size=0,0,12,12
LocalSize=2,3,8,6

[Waypoints]
0=14006
1=16008
{extraSections}";
		}

		static MprRulesCatalog CreateYrCatalog()
		{
			var actors = new Dictionary<string, MprActorRuleProfile>(StringComparer.OrdinalIgnoreCase)
			{
				["yacnst"] = new("yacnst"),
				["ltnk"] = new("ltnk", new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
				{
					["Valued"] = new(StringComparer.OrdinalIgnoreCase) { ["Cost"] = "700" },
					["Health"] = new(StringComparer.OrdinalIgnoreCase) { ["HP"] = "300" },
					["Mobile"] = new(StringComparer.OrdinalIgnoreCase) { ["Speed"] = "70" },
				}),
				["bfrt"] = new("bfrt"),
				["boris"] = new("boris"),
				["ggi"] = new("ggi"),
			};

			var tilesets = new[]
			{
				new MprTilesetInfo("TEMPERATE", Color.FromArgb(255, 0x74, 0x55, 0x37), Color.FromArgb(255, 0xAA, 0xAA, 0x82),
					new Dictionary<ushort, Color[]> { [0] = new[] { Color.FromArgb(255, 0xA2, 0xA8, 0x50) } }),
				new MprTilesetInfo("SNOW", Color.FromArgb(255, 0x74, 0x55, 0x37), Color.FromArgb(255, 0xAA, 0xAA, 0x82),
					new Dictionary<ushort, Color[]> { [0] = new[] { Color.FromArgb(255, 0xDD, 0xE9, 0xED) } }),
				new MprTilesetInfo("URBAN", Color.FromArgb(255, 0x74, 0x55, 0x37), Color.FromArgb(255, 0xAA, 0xAA, 0x82),
					new Dictionary<ushort, Color[]> { [0] = new[] { Color.FromArgb(255, 0xB8, 0xB0, 0xA1) } }),
				new MprTilesetInfo("DESERT", Color.FromArgb(255, 0x74, 0x55, 0x37), Color.FromArgb(255, 0xAA, 0xAA, 0x82),
					new Dictionary<ushort, Color[]> { [0] = new[] { Color.FromArgb(255, 0xC8, 0xB0, 0x78) } }),
				new MprTilesetInfo("LUNAR", Color.FromArgb(255, 0x74, 0x55, 0x37), Color.FromArgb(255, 0xAA, 0xAA, 0x82),
					new Dictionary<ushort, Color[]> { [0] = new[] { Color.FromArgb(255, 0x80, 0x80, 0x88) } }),
				new MprTilesetInfo("NEWURBAN", Color.FromArgb(255, 0x74, 0x55, 0x37), Color.FromArgb(255, 0xAA, 0xAA, 0x82),
					new Dictionary<ushort, Color[]> { [0] = new[] { Color.FromArgb(255, 0x90, 0x90, 0x90) } }),
			};

			return new MprRulesCatalog(actors.Keys, tilesets, actors);
		}

		static MprRulesCatalog CreateRa2OnlyCatalog()
		{
			var tilesets = new[]
			{
				new MprTilesetInfo("TEMPERATE", Color.FromArgb(255, 0x74, 0x55, 0x37), Color.FromArgb(255, 0xAA, 0xAA, 0x82),
					new Dictionary<ushort, Color[]> { [0] = new[] { Color.FromArgb(255, 0xA2, 0xA8, 0x50) } }),
				new MprTilesetInfo("SNOW", Color.FromArgb(255, 0x74, 0x55, 0x37), Color.FromArgb(255, 0xAA, 0xAA, 0x82),
					new Dictionary<ushort, Color[]> { [0] = new[] { Color.FromArgb(255, 0xDD, 0xE9, 0xED) } }),
				new MprTilesetInfo("URBAN", Color.FromArgb(255, 0x74, 0x55, 0x37), Color.FromArgb(255, 0xAA, 0xAA, 0x82),
					new Dictionary<ushort, Color[]> { [0] = new[] { Color.FromArgb(255, 0xB8, 0xB0, 0xA1) } }),
			};

			return new MprRulesCatalog(Array.Empty<string>(), tilesets);
		}

		[Test]
		public void MprLoaderStrictlyRejectsYrmFiles()
		{
			var bytes = Encoding.ASCII.GetBytes(BuildMinimalYrm("DESERT"));
			using var stream = new MemoryStream(bytes);

			var loader = new MprLoader();
			var accepted = loader.TryParsePackage(stream, "sandstorm.yrm", null, out var pkg);

			Assert.That(accepted, Is.False);
			Assert.That(pkg, Is.Null);
		}

		[Test]
		public void YrmLoaderStrictlyRejectsMprFiles()
		{
			var bytes = Encoding.ASCII.GetBytes(BuildMinimalYrm("TEMPERATE"));
			using var stream = new MemoryStream(bytes);

			var loader = new YrmLoader();
			var accepted = loader.TryParsePackage(stream, "classic.mpr", null, out var pkg);

			Assert.That(accepted, Is.False);
			Assert.That(pkg, Is.Null);
		}

		[Test]
		public void YrmLoaderLoadsValidYrmPackage()
		{
			var bytes = Encoding.ASCII.GetBytes(BuildMinimalYrm("URBAN"));
			using var stream = new MemoryStream(bytes);

			var loader = new YrmLoader();
			Assert.That(loader.TryParsePackage(stream, "skirmish.yrm", null, out var pkg), Is.True);
			Assert.That(pkg, Is.Not.Null);

			using (pkg)
			{
				Assert.That(pkg.Contains("map.yaml"), Is.True);
				Assert.That(pkg.Contains("map.bin"), Is.True);
				Assert.That(pkg.Contains("map.png"), Is.True);

				var yaml = Encoding.UTF8.GetString(pkg.GetStream("map.yaml").ReadAllBytes());
				Assert.That(yaml, Does.Contain("Title: YR Test URBAN"));
				Assert.That(yaml, Does.Contain("Tileset: URBAN"));
			}
		}

		[TestCase("DESERT", "DESERT")]
		[TestCase("LUNAR", "LUNAR")]
		[TestCase("NEWURBAN", "NEWURBAN")]
		[TestCase("URBANN", "NEWURBAN")]
		public void YrCatalogMapsNewTheatersNatively(string rawTheater, string expectedTileset)
		{
			var warnings = new List<string>();
			var doc = MprIniReader.Parse(BuildMinimalYrm(rawTheater), "theater.yrm", warnings.Add);
			var catalog = CreateYrCatalog();

			Assert.That(MprMapMapper.TryMap(doc, "theater.yrm", catalog, out var mapped, warnings.Add), Is.True);
			Assert.That(mapped.Tileset, Is.EqualTo(expectedTileset));
			Assert.That(warnings.Any(w => w.Contains("fallback", StringComparison.OrdinalIgnoreCase)), Is.False);
		}

		[TestCase("DESERT", "TEMPERATE")]
		[TestCase("LUNAR", "TEMPERATE")]
		[TestCase("NEWURBAN", "URBAN")]
		public void Ra2OnlyCatalogStillFallsBackForYrTheaters(string rawTheater, string expectedFallback)
		{
			var warnings = new List<string>();
			var doc = MprIniReader.Parse(BuildMinimalYrm(rawTheater), "fallback.mpr", warnings.Add);
			var catalog = CreateRa2OnlyCatalog();

			Assert.That(MprMapMapper.TryMap(doc, "fallback.mpr", catalog, out var mapped, warnings.Add), Is.True);
			Assert.That(mapped.Tileset, Is.EqualTo(expectedFallback));
		}

		[Test]
		public void YrmRuleOverridesRecognizeYuriActors()
		{
			var extra = @"
[LTNK]
Cost=650
Strength=420
";
			var warnings = new List<string>();
			var doc = MprIniReader.Parse(BuildMinimalYrm("DESERT", extra), "yurimod.yrm", warnings.Add);
			var catalog = CreateYrCatalog();

			Assert.That(MprMapMapper.TryMap(doc, "yurimod.yrm", catalog, out var mapped, warnings.Add), Is.True);
			Assert.That(mapped.Tileset, Is.EqualTo("DESERT"));

			using var yamlStream = new MemoryStream(mapped.MapYamlBytes);
			var rules = MiniYaml.FromStream(yamlStream, "map.yaml").First(n => n.Key == "Rules").Value.ToDictionary();
			Assert.That(rules.ContainsKey("ltnk"), Is.True);
			var ltnk = rules["ltnk"].ToDictionary();
			Assert.That(ltnk["Valued"].ToDictionary()["Cost"].Value, Is.EqualTo("650"));
			Assert.That(ltnk["Health"].ToDictionary()["HP"].Value, Is.EqualTo("420"));
		}

		[Test]
		public void ModManifestsIsolateYrmToYrOnly()
		{
			var dir = TestContext.CurrentContext.TestDirectory;
			string repoRoot = null;
			for (var i = 0; i < 6 && !string.IsNullOrEmpty(dir); i++)
			{
				if (File.Exists(Path.Combine(dir, "mods", "ra2", "mod.yaml")) &&
					File.Exists(Path.Combine(dir, "mods", "yr", "mod.yaml")))
				{
					repoRoot = dir;
					break;
				}

				dir = Directory.GetParent(dir)?.FullName;
			}

			if (repoRoot == null)
				Assert.Ignore("Repository root not found from test directory.");

			var ra2Mod = MiniYaml.FromFile(Path.Combine(repoRoot, "mods", "ra2", "mod.yaml")).ToDictionary(n => n.Key, n => n.Value);
			var yrMod = MiniYaml.FromFile(Path.Combine(repoRoot, "mods", "yr", "mod.yaml")).ToDictionary(n => n.Key, n => n.Value);

			var ra2Formats = ra2Mod["PackageFormats"].Value.Split(',', StringSplitOptions.TrimEntries);
			var yrFormats = yrMod["PackageFormats"].Value.Split(',', StringSplitOptions.TrimEntries);

			Assert.That(ra2Formats, Does.Contain("Mpr"));
			Assert.That(ra2Formats, Does.Not.Contain("Yrm"));
			Assert.That(yrFormats, Does.Contain("Mpr"));
			Assert.That(yrFormats, Does.Contain("Yrm"));

			var yrTilesets = yrMod["TileSets"].Nodes.Select(n => n.Key).ToArray();
			Assert.That(yrTilesets, Does.Contain("yr|tilesets/desert.yaml"));
			Assert.That(yrTilesets, Does.Contain("yr|tilesets/lunar.yaml"));
			Assert.That(yrTilesets, Does.Contain("yr|tilesets/newurban.yaml"));
		}
	}
}
