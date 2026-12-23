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
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OpenRA.FileFormats;
using OpenRA.FileSystem;
using OpenRA.Mods.Cnc.FileFormats;
using OpenRA.Mods.RA2.FileFormats.Mpr;
using OpenRA.Mods.RA2.FileSystem;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Primitives;

namespace OpenRA.Test
{
	[TestFixture]
	public class MprMapLoaderTest
	{
		static string EncodeFramedFormat80Section(byte[] uncompressed, int chunkSize = 8192)
		{
			using var framed = new MemoryStream();
			Span<byte> hdr = stackalloc byte[4];
			var offset = 0;
			while (offset < uncompressed.Length)
			{
				var len = Math.Min(chunkSize, uncompressed.Length - offset);
				var slice = new byte[len];
				Array.Copy(uncompressed, offset, slice, 0, len);
				var compressed = LCWCompression.Encode(slice);

				BinaryPrimitives.WriteUInt16LittleEndian(hdr.Slice(0, 2), (ushort)compressed.Length);
				BinaryPrimitives.WriteUInt16LittleEndian(hdr.Slice(2, 2), (ushort)len);
				framed.Write(hdr);
				framed.Write(compressed, 0, compressed.Length);
				offset += len;
			}

			var b64 = Convert.ToBase64String(framed.ToArray());
			var sb = new StringBuilder();
			var lineIdx = 1;
			for (var i = 0; i < b64.Length; i += 70)
			{
				sb.Append(lineIdx++).Append('=').AppendLine(b64.Substring(i, Math.Min(70, b64.Length - i)));
			}

			return sb.ToString();
		}

		static string BuildMinimalValidMpr(string extraSections = "")
		{
			// 12x12 RA2 map => OpenRA MapSize 12x24
			const int W = 12;
			const int H = 12;

			// Build IsoMapPack5 records for two cells
			var isoBytes = new byte[2 * 11];

			// Record 0: rx=6, ry=14 => CPos(5, 2)
			BinaryPrimitives.WriteInt16LittleEndian(isoBytes.AsSpan(0, 2), 6);
			BinaryPrimitives.WriteInt16LittleEndian(isoBytes.AsSpan(2, 2), 14);
			BinaryPrimitives.WriteUInt16LittleEndian(isoBytes.AsSpan(4, 2), 0);
			isoBytes[8] = 0;
			isoBytes[9] = 4; // height 4

			// Record 1: unknown tile template 999:5 => should fall back to Clear (0:0) with warning
			BinaryPrimitives.WriteInt16LittleEndian(isoBytes.AsSpan(11, 2), 7);
			BinaryPrimitives.WriteInt16LittleEndian(isoBytes.AsSpan(13, 2), 15);
			BinaryPrimitives.WriteUInt16LittleEndian(isoBytes.AsSpan(15, 2), 999);
			isoBytes[19] = 5;
			isoBytes[20] = 25; // height > 16 => clamped to 16

			// Build OverlayPack & OverlayDataPack
			var overlayPack = new byte[512 * 512];
			Array.Fill(overlayPack, (byte)0xFF);
			var overlayData = new byte[512 * 512];

			// Ore at (6, 14), density 7 => index 8
			overlayPack[6 + 512 * 14] = 102;
			overlayData[6 + 512 * 14] = 7;

			// Gems at (8, 16), density 11 => index 12
			overlayPack[8 + 512 * 16] = 27;
			overlayData[8 + 512 * 16] = 11;

			// Allied wall at (5, 14)
			overlayPack[5 + 512 * 14] = 2;

			// Low bridge anchor at (6, 16) with overlayData=0 and secondary cell at (7, 16) with overlayData=1
			overlayPack[6 + 512 * 16] = 74; // lobrdg_b
			overlayData[6 + 512 * 16] = 0;
			overlayPack[7 + 512 * 16] = 74; // secondary cell -> skipped
			overlayData[7 + 512 * 16] = 1;

			return $@"; Red Alert 2 test map
[Basic]
Name=Test Skirmish #1
Author=Unit Tester
NewINIFormat=4
MultiplayerOnly=1

[Map]
Theater=TEMPERATE
Size=0,0,{W},{H}
LocalSize=2,3,8,6

[Waypoints]
0=14006
1=18008
98=16007

[Lighting]
Red=1.0
Green=0.95
Blue=0.9
Ambient=0.85
Ground=0.15
Level=0.032

[IsoMapPack5]
{EncodeFramedFormat80Section(isoBytes)}
[OverlayPack]
{EncodeFramedFormat80Section(overlayPack)}
[OverlayDataPack]
{EncodeFramedFormat80Section(overlayData)}
{extraSections}";
		}

		static MprRulesCatalog CreateTestCatalog()
		{
			var knownActors = new[]
			{
				"mpspawn", "waypoint", "gawall", "nawall", "gasand", "cafncb", "cafncw", "cafncp", "cakrmw", "gagate_a",
				"lobrdg_b", "lobrdg_a", "lobrdb_b", "bridge1", "bridge2", "bridgb1", "bridgb2",
				"srock01", "trock01", "crate", "tree01", "tibtre01",
				"gacnst", "nacnst", "gapile", "caoild", "amcv", "smcv", "mtnk", "htnk", "dron", "shad", "jumpjet", "e1", "e2", "dog", "engineer", "orca", "zep"
			};

			var templates = new Dictionary<ushort, Color[]>
			{
				{ 0, new[] { Color.FromArgb(255, 0xA2, 0xA8, 0x50) } },
				{ 1, new[] { Color.FromArgb(255, 0xD2, 0xD2, 0xDC) } }
			};

			var temperate = new MprTilesetInfo(
				"TEMPERATE",
				Color.FromArgb(255, 0x74, 0x55, 0x37),
				Color.FromArgb(255, 0xAA, 0xAA, 0x82),
				templates);

			var actorProfiles = new Dictionary<string, MprActorRuleProfile>(StringComparer.OrdinalIgnoreCase)
			{
				{
					"htnk",
					new MprActorRuleProfile("htnk", new Dictionary<string, Dictionary<string, string>>
					{
						{ "Health", new Dictionary<string, string> { { "HP", "400" } } },
						{ "Valued", new Dictionary<string, string> { { "Cost", "900" } } },
						{ "Armor", new Dictionary<string, string> { { "Type", "Heavy" } } },
						{ "RevealsShroud", new Dictionary<string, string> { { "Range", "8c0" } } },
						{ "GivesExperience", new Dictionary<string, string>() },
						{ "Turreted", new Dictionary<string, string> { { "TurnSpeed", "20" } } },
						{ "Armament@primary", new Dictionary<string, string> { { "Weapon", "120mm" } } },
						{ "Armament@elite", new Dictionary<string, string> { { "Weapon", "120mmE" } } },
						{ "MindControllable", new Dictionary<string, string>() },
						{ "Targetable@MC", new Dictionary<string, string>() },
						{ "Mobile", new Dictionary<string, string> { { "Speed", "90" }, { "TurnSpeed", "20" }, { "Ra2DriveSpeed", "6" }, { "Ra2DriveTurnRate", "5" }, { "Locomotor", "heavytracked" } } },
						{ "Buildable", new Dictionary<string, string> { { "Queue", "Vehicle" }, { "Prerequisites", "~naweap" } } }
					})
				},
				{
					"gapile",
					new MprActorRuleProfile("gapile", new Dictionary<string, Dictionary<string, string>>
					{
						{ "Health", new Dictionary<string, string> { { "HP", "500" } } },
						{ "Valued", new Dictionary<string, string> { { "Cost", "500" } } },
						{ "Armor", new Dictionary<string, string> { { "Type", "Steel" } } },
						{ "Power", new Dictionary<string, string> { { "Amount", "-10" } } },
						{ "Targetable", new Dictionary<string, string> { { "TargetTypes", "Ground, C4, DetonateAttack, Structure, SpyInfiltrate" } } },
						{ "Demolishable", new Dictionary<string, string>() },
						{ "Ra2IvanBomb", new Dictionary<string, string>() },
						{ "Capturable", new Dictionary<string, string> { { "Types", "building" } } },
						{ "CaptureNotification", new Dictionary<string, string>() },
						{ "CaptureManager", new Dictionary<string, string>() },
						{ "Buildable", new Dictionary<string, string> { { "Queue", "Building" }, { "Prerequisites", "power, ~structures.allies" } } },
						{ "RevealsShroud", new Dictionary<string, string> { { "Range", "5c0" } } }
					})
				},
				{
					"shad",
					new MprActorRuleProfile("shad", new Dictionary<string, Dictionary<string, string>>
					{
						{ "Health", new Dictionary<string, string> { { "HP", "175" } } },
						{ "Aircraft", new Dictionary<string, string> { { "Speed", "140" } } },
						{ "Cargo", new Dictionary<string, string> { { "Types", "Infantry, Vehicle" }, { "MaxWeight", "12" } } }
					})
				},
				{
					"jumpjet",
					new MprActorRuleProfile("jumpjet", new Dictionary<string, Dictionary<string, string>>
					{
						{ "Health", new Dictionary<string, string> { { "HP", "125" } } },
						{ "Rocketeer", new Dictionary<string, string>() },
						{ "RocketeerArmament@primary", new Dictionary<string, string> { { "Weapon", "20mm" } } },
						{ "RocketeerArmament@elite", new Dictionary<string, string> { { "Weapon", "20mmE" } } },
						{ "DamagedByTintedCells", new Dictionary<string, string>() }
					})
				},
				{
					"beag",
					new MprActorRuleProfile("beag", new Dictionary<string, Dictionary<string, string>>
					{
						{ "Health", new Dictionary<string, string> { { "HP", "200" } } },
						{ "Aircraft", new Dictionary<string, string> { { "Speed", "140" } } },
						{ "Armament", new Dictionary<string, string> { { "Weapon", "Maverick2" } } },
						{ "Armament@Elite", new Dictionary<string, string> { { "Weapon", "Maverick2E" } } }
					})
				}
			};

			var weaponProfiles = new Dictionary<string, MprWeaponRuleProfile>(StringComparer.OrdinalIgnoreCase)
			{
				{ "120mm", new MprWeaponRuleProfile("120mm", "Warhead@1Dam", hasProjectile: true) },
				{ "120mmE", new MprWeaponRuleProfile("120mmE", "Warhead@1Dam", hasProjectile: true) },
				{ "sabot", new MprWeaponRuleProfile("sabot", "Warhead@1Dam", hasProjectile: true) },
				{ "sabotE", new MprWeaponRuleProfile("sabotE", "Warhead@1Dam", hasProjectile: true) },
				{
					"Maverick2",
					new MprWeaponRuleProfile(
						"Maverick2",
						"Warhead@1Dam",
						hasProjectile: true,
						range: "6c0",
						reloadDelay: "10",
						report: "vbleatta.wav, vbleattb.wav",
						validTargets: "Ground, Water",
						projectileType: "Missile",
						projectileFields: new Dictionary<string, string> { { "Speed", "373" }, { "HorizontalRateOfTurn", "160" } })
				},
				{
					"Maverick2E",
					new MprWeaponRuleProfile(
						"Maverick2E",
						"Warhead@1Dam",
						hasProjectile: true,
						range: "9c0",
						reloadDelay: "10",
						report: "vbleatta.wav, vbleattb.wav",
						validTargets: "Ground, Water",
						projectileType: "Missile",
						projectileFields: new Dictionary<string, string> { { "Speed", "373" }, { "HorizontalRateOfTurn", "160" } })
				},
				{ "NukePayload", new MprWeaponRuleProfile("NukePayload", "Warhead@1Dam", hasProjectile: false) }
			};

			return new MprRulesCatalog(knownActors, new[] { temperate }, actorProfiles, weaponProfiles);
		}

		[Test]
		public void IniReaderHandlesCommentsDuplicatesAndMalformedLines()
		{
			var warnings = new List<string>();
			var ini = @"
orphan=outside_section
[Basic] ; inline comment
Name = Battle #42 ; keep hash in value, strip semicolon comment
MalformedLineWithoutEquals
=EmptyKey
[MalformedHeader
ShouldBeSkipped=1
[Basic]
Author=Westwood
";

			var doc = MprIniReader.Parse(ini, "test.mpr", warnings.Add);
			Assert.That(doc.GetValue("Basic", "Name"), Is.EqualTo("Battle #42"));
			Assert.That(doc.GetValue("Basic", "Author"), Is.EqualTo("Westwood"));
			Assert.That(warnings.Count, Is.GreaterThanOrEqualTo(4));
		}

		[Test]
		public void Format80AndLzoDecodersHandleValidAndCorruptStreamsSafely()
		{
			var payload = new byte[512];
			for (var i = 0; i < payload.Length; i++)
				payload[i] = (byte)((i / 8) % 7);

			var encoded = LCWCompression.Encode(payload);
			var decoded = new byte[payload.Length];
			Assert.That(MprFormat80Decoder.TryDecode(encoded, decoded, out var written, out var error), Is.True, error);
			Assert.That(written, Is.EqualTo(payload.Length));
			Assert.That(decoded, Is.EqualTo(payload));

			// Truncated stream must never throw
			var truncated = encoded[..(encoded.Length / 2)];
			var partialOut = new byte[payload.Length];
			Assert.DoesNotThrow(() =>
			{
				var ok = MprFormat80Decoder.TryDecode(truncated, partialOut, out _, out var truncErr);
				Assert.That(ok, Is.False);
				Assert.That(truncErr, Is.Not.Null.And.Not.Empty);
			});

			// Corrupt LZO1X input must never throw
			var badLzo = new byte[] { 0xFF, 0xFF, 0x7F, 0x00, 0x12 };
			var lzoOut = new byte[64];
			Assert.DoesNotThrow(() =>
			{
				var ok = MprPackDecoder.TryDecodeLzo1x(badLzo, lzoOut, out _, out var lzoErr);
				Assert.That(ok, Is.False);
				Assert.That(lzoErr, Is.Not.Null.And.Not.Empty);
			});
		}

		[Test]
		public void MapperMapsTerrainResourcesActorsSmudgesLightingAndSkipsBadEntries()
		{
			var extra = @"
[Terrain]
14005=TREE01
14009=UNKNOWN_TREE
999999=TREE01

[Structures]
0=Neutral,CAOILD,256,6,15,64,none,1,0
1=Americans,UNKNOWN_BLDG,256,6,15,0
2=MalformedStructureLine

[Units]
0=Neutral,MCV,128,7,15,0,Guard,None
1=Russians,HTNK,256,8,15,128,Hunt,None

[Infantry]
0=Neutral,ADOG,256,6,17,3,Guard,192,None

[Aircraft]
0=Neutral,ZEP,256,7,17,64,Guard,None

[Smudge]
0=CRATER02,6,14,0
1=BURNT08,7,14,0
2=BADSMUDGE,6,14,0
";
			var warnings = new List<string>();
			var doc = MprIniReader.Parse(BuildMinimalValidMpr(extra), "synthetic.mpr", warnings.Add);
			var catalog = CreateTestCatalog();

			var ok = MprMapMapper.TryMap(doc, "synthetic.mpr", catalog, out var mapped, warnings.Add);
			Assert.That(ok, Is.True);
			Assert.That(mapped, Is.Not.Null);
			Assert.That(mapped.Title, Is.EqualTo("Test Skirmish #1"));
			Assert.That(mapped.Author, Is.EqualTo("Unit Tester"));
			Assert.That(mapped.Tileset, Is.EqualTo("TEMPERATE"));
			Assert.That(mapped.MapSize, Is.EqualTo(new Size(12, 24)));
			Assert.That(mapped.PlayableBounds, Is.EqualTo(new Rectangle(2, 6, 8, 12)));
			Assert.That(mapped.Bounds, Is.EqualTo(new Rectangle(2, 1, 8, 20)));

			// Verify map.yaml parses cleanly via MiniYaml and contains expected actors/players/rules
			using var yamlStream = new MemoryStream(mapped.MapYamlBytes);
			var yamlNodes = MiniYaml.FromStream(yamlStream, "map.yaml").ToDictionary(n => n.Key, n => n.Value);

			Assert.That(yamlNodes["Title"].Value, Is.EqualTo("Test Skirmish #1"));
			Assert.That(yamlNodes["Players"].Nodes.Any(n => n.Key == "PlayerReference@Multi0"), Is.True);
			Assert.That(yamlNodes["Players"].Nodes.Any(n => n.Key == "PlayerReference@Multi1"), Is.True);

			var actorTypes = yamlNodes["Actors"].Nodes.Select(n => n.Value.Value).ToList();
			Assert.That(actorTypes, Does.Contain("mpspawn"));
			Assert.That(actorTypes, Does.Contain("waypoint"));
			Assert.That(actorTypes, Does.Contain("gawall"));
			Assert.That(actorTypes, Does.Contain("lobrdg_b"));
			Assert.That(actorTypes.Count(a => a == "lobrdg_b"), Is.EqualTo(1)); // secondary bridge cell skipped
			Assert.That(actorTypes, Does.Contain("tree01"));
			Assert.That(actorTypes, Does.Contain("caoild"));
			Assert.That(actorTypes, Does.Contain("amcv")); // MCV -> amcv alias
			Assert.That(actorTypes, Does.Contain("htnk"));
			Assert.That(actorTypes, Does.Contain("dog")); // ADOG -> dog alias
			Assert.That(actorTypes, Does.Contain("zep"));

			// Verify MCV health (128/256 => 50%) and Facing (0 => 896)
			var mcvNode = yamlNodes["Actors"].Nodes.First(n => n.Value.Value == "amcv").Value.ToDictionary();
			Assert.That(mcvNode["Health"].Value, Is.EqualTo("50"));
			Assert.That(mcvNode["Facing"].Value, Is.EqualTo("896"));

			// Verify smudges & lighting in Rules
			var rulesDict = yamlNodes["Rules"].ToDictionary();
			Assert.That(rulesDict.ContainsKey("^BaseWorld"), Is.True);
			Assert.That(rulesDict.ContainsKey("World"), Is.True);
			var worldRulesDict = rulesDict["World"].ToDictionary();
			var smudgeInfo = new RA2MapSmudgesInfo();
			FieldLoader.Load(smudgeInfo, worldRulesDict["RA2MapSmudges"]);
			Assert.That(smudgeInfo.InitialSmudges.Count, Is.EqualTo(2));

			// Verify map.bin header, height clamping, and Ore/Gems resources
			var bin = mapped.MapBinBytes;
			Assert.That(bin[0], Is.EqualTo(2));
			Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(bin.AsSpan(1, 2)), Is.EqualTo(12));
			Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(bin.AsSpan(3, 2)), Is.EqualTo(24));

			var heightsOffset = (int)BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(9, 4));
			var resourcesOffset = (int)BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(13, 4));

			// Cell (6, 14) => CPos(5, 2)
			Assert.That(MprMapMapper.TryConvertRa2Cell(6, 14, 12, 12, 24, out _, out var oreUv), Is.True);
			Assert.That(bin[heightsOffset + oreUv.U * 24 + oreUv.V], Is.EqualTo(4));
			var oreResIdx = resourcesOffset + (oreUv.U * 24 + oreUv.V) * 2;
			Assert.That(bin[oreResIdx], Is.EqualTo(1)); // Ore
			Assert.That(bin[oreResIdx + 1], Is.EqualTo(8));

			// Cell (7, 15) had height=25 => clamped to 16
			Assert.That(MprMapMapper.TryConvertRa2Cell(7, 15, 12, 12, 24, out _, out var clampedUv), Is.True);
			Assert.That(bin[heightsOffset + clampedUv.U * 24 + clampedUv.V], Is.EqualTo(16));

			// Cell (8, 16) => Gems (type 2, density 12)
			Assert.That(MprMapMapper.TryConvertRa2Cell(8, 16, 12, 12, 24, out _, out var gemUv), Is.True);
			var gemResIdx = resourcesOffset + (gemUv.U * 24 + gemUv.V) * 2;
			Assert.That(bin[gemResIdx], Is.EqualTo(2));
			Assert.That(bin[gemResIdx + 1], Is.EqualTo(12));

			// Verify fallback map.png generates valid PNG with exact MapPreviewWidget dimensions
			using var pngStream = new MemoryStream(mapped.GetPreviewPngBytes());
			var png = new Png(pngStream);
			Assert.That(png.Width, Is.EqualTo(2 * mapped.Bounds.Width - 1));
			Assert.That(png.Height, Is.EqualTo(mapped.Bounds.Height));

			// Verify warnings were logged for every skipped/bad item
			Assert.That(warnings.Any(w => w.Contains("999:5")), Is.True);
			Assert.That(warnings.Any(w => w.Contains("UNKNOWN_TREE")), Is.True);
			Assert.That(warnings.Any(w => w.Contains("UNKNOWN_BLDG")), Is.True);
			Assert.That(warnings.Any(w => w.Contains("BADSMUDGE")), Is.True);
		}

		[Test]
		public void PackageLoaderProducesDeterministicUidAndRejectsNonMprOrCorruptFiles()
		{
			var loader = new MprLoader();
			var mprBytes = Encoding.UTF8.GetBytes(BuildMinimalValidMpr());

			// Non-.mpr extension is ignored without consuming or closing the stream
			using (var nonMpr = new MemoryStream(mprBytes))
			{
				Assert.That(loader.TryParsePackage(nonMpr, "map.oramap", null, out var ignored), Is.False);
				Assert.That(ignored, Is.Null);
				Assert.That(nonMpr.Position, Is.EqualTo(0));
				Assert.That(nonMpr.CanRead, Is.True);
			}

			// Corrupt/empty .mpr returns false cleanly without throwing
			using (var corrupt = new MemoryStream(Encoding.UTF8.GetBytes("[Basic]\nName=BrokenOnly\n")))
			{
				Assert.That(loader.TryParsePackage(corrupt, "broken.mpr", null, out var rejected), Is.False);
				Assert.That(rejected, Is.Null);
			}

			// Valid .mpr loads into in-memory package and produces identical UID across repeated loads
			Assert.That(loader.TryParsePackage(new MemoryStream(mprBytes), "test1.mpr", null, out var pkg1), Is.True);
			Assert.That(loader.TryParsePackage(new MemoryStream(mprBytes), "test2.mpr", null, out var pkg2), Is.True);

			using (pkg1)
			using (pkg2)
			{
				Assert.That(pkg1.Contains("map.yaml"), Is.True);
				Assert.That(pkg1.Contains("map.bin"), Is.True);
				Assert.That(pkg1.Contains("map.png"), Is.True);

				var uid1 = Map.ComputeUID(pkg1);
				var uid2 = Map.ComputeUID(pkg2);
				Assert.That(uid1, Is.Not.Null.And.Not.Empty);
				Assert.That(uid1, Is.EqualTo(uid2));
			}
		}

		[Test]
		public void FolderOpenPackageDiscoversMprDirectlyWithoutWritingFilesToDisk()
		{
			var tempDir = Path.Combine(Path.GetTempPath(), "openra_mpr_test_" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(tempDir);
			try
			{
				var mprPath = Path.Combine(tempDir, "skirmish_direct.mpr");
				File.WriteAllText(mprPath, BuildMinimalValidMpr(), Encoding.UTF8);

				var fs = new OpenRA.FileSystem.FileSystem("ra2", new Dictionary<string, Manifest>(), new IPackageLoader[] { new MprLoader() });
				using var folderPkg = new Folder(tempDir);

				using var mapPkg = folderPkg.OpenPackage("skirmish_direct.mpr", fs);
				Assert.That(mapPkg, Is.Not.Null);
				Assert.That(mapPkg.Name, Is.EqualTo(mprPath));
				Assert.That(mapPkg.Contains("map.yaml"), Is.True);
				Assert.That(mapPkg.Contains("map.bin"), Is.True);
				Assert.That(mapPkg.Contains("map.png"), Is.True);

				// Ensure zero .oramap / map.yaml / map.bin / map.png files were created on disk
				var filesOnDisk = Directory.GetFiles(tempDir);
				Assert.That(filesOnDisk, Is.EquivalentTo(new[] { mprPath }));
			}
			finally
			{
				if (Directory.Exists(tempDir))
					Directory.Delete(tempDir, recursive: true);
			}
		}

		[Test]
		public void LoadsRealRa2MprWithLzoIsoMapPackAndPreviewPackWhenAvailable()
		{
			var samplePath = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", "red alert 2 recompile", "game", "roock2.mpr"));
			if (!File.Exists(samplePath))
				return;

			var loader = new MprLoader();
			using var fsStream = File.OpenRead(samplePath);
			Assert.That(loader.TryParsePackage(fsStream, samplePath, null, out var pkg), Is.True);
			using (pkg)
			{
				Assert.That(pkg.Name, Is.EqualTo(samplePath));
				var uid = Map.ComputeUID(pkg);
				Assert.That(uid, Has.Length.EqualTo(40));

				using var pngStream = pkg.GetStream("map.png");
				var preview = new Png(pngStream);
				Assert.That(preview.Width, Is.GreaterThan(100));
				Assert.That(preview.Height, Is.GreaterThan(100));
			}
		}

		[Test]
		public void RuleOverridesNoOverridesProducesByteIdenticalMapYaml()
		{
			var mprText = BuildMinimalValidMpr();
			var doc = MprIniReader.Parse(mprText, "clean.mpr");
			var catalog = CreateTestCatalog();

			Assert.That(MprMapMapper.TryMap(doc, "clean.mpr", null, out var withoutCatalog), Is.True);
			Assert.That(MprMapMapper.TryMap(doc, "clean.mpr", catalog, out var withCatalog), Is.True);
			Assert.That(withCatalog.MapYamlBytes, Is.EqualTo(withoutCatalog.MapYamlBytes));
		}

		[Test]
		public void RuleOverridesSupportActorsWeaponsWarheadsJumpjetBuildTreeAndGlobals()
		{
			var extra = @"
[CrateRules]
CrateMaximum=12
CrateMinimum=2
CrateRegen=2

[General]
GoldValue=50
GemValue=100

[CombatDamage]
AtomDamage=2500

[CustomAP]
CellSpread=.5
Verses=100%,90%,80%,70%,60%,50%,40%,30%,20%,10%,100%

[120mm]
Damage=350
ROF=30
Range=9
Burst=2
Warhead=CustomAP

[HTNK]
Strength=4000
Cost=1800
Speed=12
Armor=concrete
Sight=10
ROT=10
Points=40
Primary=SABOT
ImmuneToPsionics=yes
Crusher=no
ForbiddenHouses=Iraq
TechLevel=5

[GAPILE]
Power=-25
BuildLimit=2
Capturable=no
Immune=yes
TypeImmune=yes
ImmuneToVeins=yes

[BEAG]
Primary=NukePayload
ElitePrimary=NukePayload

[SHAD]
Speed=18
Passengers=6

[JUMPJET]
JumpjetSpeed=45
JumpjetClimb=15
JumpjetHeight=700
ImmuneToRadiation=yes

[DRON]
TechLevel=-1
";
			var warnings = new List<string>();
			var doc = MprIniReader.Parse(BuildMinimalValidMpr(extra), "full_overrides.mpr", warnings.Add);
			var catalog = CreateTestCatalog();

			Assert.That(MprMapMapper.TryMap(doc, "full_overrides.mpr", catalog, out var mapped, warnings.Add), Is.True);

			using var yamlStream = new MemoryStream(mapped.MapYamlBytes);
			var top = MiniYaml.FromStream(yamlStream, "map.yaml").ToDictionary(n => n.Key, n => n.Value);

			var rules = top["Rules"].ToDictionary();
			var htnk = rules["htnk"].ToDictionary();
			Assert.That(htnk["Health"].ToDictionary()["HP"].Value, Is.EqualTo("4000"));
			Assert.That(htnk["Valued"].ToDictionary()["Cost"].Value, Is.EqualTo("1800"));
			Assert.That(htnk["Mobile"].ToDictionary()["Speed"].Value, Is.EqualTo("180"));
			Assert.That(htnk["Mobile"].ToDictionary()["Ra2DriveSpeed"].Value, Is.EqualTo("12"));
			Assert.That(htnk["Mobile"].ToDictionary()["Locomotor"].Value, Is.EqualTo("wheeled"));
			Assert.That(htnk["GivesExperience"].ToDictionary()["Experience"].Value, Is.EqualTo("800"));
			Assert.That(htnk["Armament@primary"].ToDictionary()["Weapon"].Value, Is.EqualTo("sabot"));
			Assert.That(htnk["Armament@elite"].ToDictionary()["Weapon"].Value, Is.EqualTo("sabotE"));
			Assert.That(htnk.ContainsKey("-MindControllable"), Is.True);
			Assert.That(htnk["Buildable"].ToDictionary()["Prerequisites"].Value, Does.Contain("!faction.iraq"));
			Assert.That(htnk["Buildable"].ToDictionary()["Prerequisites"].Value, Does.Contain("techlevel.medium"));

			var gapile = rules["gapile"].ToDictionary();
			Assert.That(gapile["Power"].ToDictionary()["Amount"].Value, Is.EqualTo("-25"));
			Assert.That(gapile["Buildable"].ToDictionary()["BuildLimit"].Value, Is.EqualTo("2"));
			Assert.That(gapile["DamageMultiplier@MAPIMMUNE"].ToDictionary()["Modifier"].Value, Is.EqualTo("0"));
			Assert.That(gapile["Targetable"].ToDictionary()["TargetTypes"].Value, Is.EqualTo("ImmuneActor, SpyInfiltrate"));
			Assert.That(gapile.ContainsKey("-Demolishable"), Is.True);
			Assert.That(gapile.ContainsKey("-Ra2IvanBomb"), Is.True);
			Assert.That(gapile.ContainsKey("TypeImmuneDamageMultiplier"), Is.True);
			Assert.That(gapile.ContainsKey("-Capturable"), Is.True);

			var beag = rules["beag"].ToDictionary();
			Assert.That(beag["Armament"].ToDictionary()["Weapon"].Value, Is.EqualTo("mpr_fire_Maverick2_NukePayload"));
			Assert.That(beag["Armament@Elite"].ToDictionary()["Weapon"].Value, Is.EqualTo("mpr_fire_Maverick2E_NukePayload"));

			var shad = rules["shad"].ToDictionary();
			Assert.That(shad["Aircraft"].ToDictionary()["Speed"].Value, Is.EqualTo("180"));
			Assert.That(shad["Cargo"].ToDictionary()["MaxWeight"].Value, Is.EqualTo("18"));

			var jj = rules["jumpjet"].ToDictionary();
			Assert.That(jj["Rocketeer"].ToDictionary()["JumpjetSpeed"].Value, Is.EqualTo("45"));
			Assert.That(jj["Rocketeer"].ToDictionary()["JumpjetHeight"].Value, Is.EqualTo("700"));
			Assert.That(jj.ContainsKey("-DamagedByTintedCells"), Is.True);

			var dron = rules["dron"].ToDictionary();
			Assert.That(dron["Buildable"].ToDictionary()["Prerequisites"].Value, Is.EqualTo("~disabled"));

			var worldRules = rules["World"].ToDictionary();
			Assert.That(worldRules["CrateSpawner"].ToDictionary()["Maximum"].Value, Is.EqualTo("12"));
			Assert.That(worldRules["CrateSpawner"].ToDictionary()["SpawnInterval"].Value, Is.EqualTo("3000"));

			var basePlayer = rules["^BasePlayer"].ToDictionary();
			Assert.That(basePlayer["PlayerResources"].ToDictionary()["ResourceValues"].ToDictionary()["Ore"].Value, Is.EqualTo("50"));

			var weapons = top["Weapons"].ToDictionary();
			var w120 = weapons["120mm"].ToDictionary();
			Assert.That(w120["ReloadDelay"].Value, Is.EqualTo("30"));
			Assert.That(w120["Range"].Value, Is.EqualTo("9c0"));
			Assert.That(w120["Burst"].Value, Is.EqualTo("2"));
			Assert.That(w120["Warhead@1Dam"].ToDictionary()["Damage"].Value, Is.EqualTo("350"));
			Assert.That(w120["Warhead@1Dam"].ToDictionary()["Spread"].Value, Is.EqualTo("256"));
			Assert.That(w120["Warhead@1Dam"].ToDictionary()["Versus"].ToDictionary()["Heavy"].Value, Is.EqualTo("50"));

			var nuke = weapons["NukePayload"].ToDictionary();
			Assert.That(nuke["Warhead@1Dam"].ToDictionary()["Damage"].Value, Is.EqualTo("2500"));

			var synthBeagNuke = weapons["mpr_fire_Maverick2_NukePayload"].ToDictionary();
			Assert.That(synthBeagNuke["Inherits"].Value, Is.EqualTo("NukePayload"));
			Assert.That(synthBeagNuke["Range"].Value, Is.EqualTo("6c0"));
			Assert.That(synthBeagNuke["Projectile"].Value, Is.EqualTo("Missile"));
			Assert.That(synthBeagNuke["Projectile"].ToDictionary()["Speed"].Value, Is.EqualTo("373"));

			var synthBeagNukeElite = weapons["mpr_fire_Maverick2E_NukePayload"].ToDictionary();
			Assert.That(synthBeagNukeElite["Range"].Value, Is.EqualTo("9c0"));
		}

		[Test]
		public void LoadsMetal3TibEdMapOverridesWithRealModCatalogWhenPresent()
		{
			var modRoot = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "mods", "ra2"));
			if (!Directory.Exists(modRoot))
				return;

			var fs = new OpenRA.FileSystem.FileSystem("ra2", new Dictionary<string, Manifest>(), new IPackageLoader[] { new MprLoader() });
			fs.Mount(new Folder(modRoot), "ra2");

			var tibEdOverrides = @"
[BEAG]
Primary=NukePayload
ElitePrimary=NukePayload

[Maverick2]
Range=6

[GACNST]
Cost=9000
Immune=yes
TypeImmune=yes

[GAPILE]
Cost=100000

[E1]
Cost=900000

[GATECH]
Cost=900000
";
			var warnings = new List<string>();
			var doc = MprIniReader.Parse(BuildMinimalValidMpr(tibEdOverrides), "metal3_tibed_synthetic.mpr", warnings.Add);
			var catalog = MprRulesCatalog.ForFileSystem(fs);

			Assert.That(MprMapMapper.TryMap(doc, "metal3_tibed_synthetic.mpr", catalog, out var mapped, warnings.Add), Is.True);
			Assert.That(warnings.Where(w => w.Contains("unsupported override key")), Is.Empty);

			using var yamlStream = new MemoryStream(mapped.MapYamlBytes);
			var top = MiniYaml.FromStream(yamlStream, "map.yaml").ToDictionary(n => n.Key, n => n.Value);
			var rules = top["Rules"].ToDictionary();
			var weapons = top["Weapons"].ToDictionary();

			Assert.That(rules["beag"].ToDictionary()["Armament"].ToDictionary()["Weapon"].Value, Is.EqualTo("mpr_fire_Maverick2_NukePayload"));
			Assert.That(rules["beag"].ToDictionary()["Armament@Elite"].ToDictionary()["Weapon"].Value, Is.EqualTo("mpr_fire_Maverick2E_NukePayload"));
			Assert.That(weapons.ContainsKey("mpr_fire_Maverick2_NukePayload"), Is.True);
			Assert.That(weapons.ContainsKey("mpr_fire_Maverick2E_NukePayload"), Is.True);

			var gacnst = rules["gacnst"].ToDictionary();
			Assert.That(gacnst["Valued"].ToDictionary()["Cost"].Value, Is.EqualTo("9000"));
			Assert.That(gacnst["DamageMultiplier@MAPIMMUNE"].ToDictionary()["Modifier"].Value, Is.EqualTo("0"));
			Assert.That(gacnst["Targetable"].ToDictionary()["TargetTypes"].Value, Is.EqualTo("ImmuneActor"));
			Assert.That(gacnst.ContainsKey("-Demolishable"), Is.True);
			Assert.That(gacnst.ContainsKey("-Ra2IvanBomb"), Is.True);
			Assert.That(gacnst.ContainsKey("TypeImmuneDamageMultiplier"), Is.True);
			Assert.That(rules["gapile"].ToDictionary()["Valued"].ToDictionary()["Cost"].Value, Is.EqualTo("100000"));
			Assert.That(rules["e1"].ToDictionary()["Valued"].ToDictionary()["Cost"].Value, Is.EqualTo("900000"));
			Assert.That(rules["gatech"].ToDictionary()["Valued"].ToDictionary()["Cost"].Value, Is.EqualTo("900000"));
		}

		[Test]
		public void ComprehensiveFourScenarioSuiteValidatesRealModMergeAndDebugLogs()
		{
			var modRoot = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "mods", "ra2"));
			var commonRoot = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "mods", "common"));
			if (!Directory.Exists(modRoot) || !Directory.Exists(commonRoot))
				return;

			var fs = new OpenRA.FileSystem.FileSystem("ra2", new Dictionary<string, Manifest>(), new IPackageLoader[] { new MprLoader() });
			fs.Mount(new Folder(commonRoot), "common");
			fs.Mount(new Folder(modRoot), "ra2");
			var catalog = MprRulesCatalog.ForFileSystem(fs);

			// Scenario 1: Clean .mpr map has zero override warnings and identical output
			var cleanWarnings = new List<string>();
			var cleanDoc = MprIniReader.Parse(BuildMinimalValidMpr(), "scenario1_clean.mpr", cleanWarnings.Add);
			Assert.That(MprMapMapper.TryMap(cleanDoc, "scenario1_clean.mpr", catalog, out var cleanMapped, cleanWarnings.Add), Is.True);
			Assert.That(cleanWarnings.Where(w => !w.Contains("[IsoMapPack5]")), Is.Empty);
			using (var cleanStream = new MemoryStream(cleanMapped.MapYamlBytes))
			{
				var cleanTop = MiniYaml.FromStream(cleanStream, "map.yaml").ToDictionary(n => n.Key, n => n.Value);
				Assert.That(cleanTop.ContainsKey("Weapons"), Is.False);
				var cleanRules = cleanTop["Rules"].ToDictionary();
				Assert.That(cleanRules.Keys, Is.EquivalentTo(new[] { "^BaseWorld" }));
			}

			// Scenarios 2, 3, 4 combined on a full kitchen-sink TibEd .mpr against the REAL RA2 mod catalog
			var kitchenSinkOverrides = @"
[General]
GoldValue=500
GemValue=1000

[CrateRules]
CrateMinimum=10
CrateMaximum=20
CrateRegen=0.1

[CombatDamage]
AtomDamage=2500
IvanDamage=1500

[TestWarheadAP]
CellSpread=4
Verses=100%,90%,80%,70%,60%,50%,40%,30%,20%,10%,100%

[120mm]
Damage=2000
ROF=10
Range=12
MinimumRange=2
Burst=3
Speed=80
Warhead=TestWarheadAP

[HTNK]
Strength=4500
Cost=1800
Speed=10
ROT=12
Sight=11
Armor=concrete
Points=50
Primary=SABOT
Crusher=no
ImmuneToPsionics=yes
ForbiddenHouses=Iraq

[GACNST]
Cost=9000
Immune=yes
ImmuneToPsionics=yes
ImmuneToRadiation=yes
IsImmuneToRadiation=yes
ImmuneToVeins=yes
TypeImmune=yes
Capturable=no

[GAPOWR]
Power=2000
BuildLimit=3

[BEAG]
Primary=NukePayload
ElitePrimary=NukePayload
Ammo=3

[JUMPJET]
JumpjetSpeed=90
JumpjetHeight=1200
JumpjetClimb=20
JumpjetCrash=25
JumpjetAccel=8
JumpjetTurnRate=12
JumpjetWobbles=0.5
JumpjetDeviation=16
JumpjetNoWobbles=yes
ImmuneToRadiation=yes

[SHAD]
Speed=18
Passengers=8

[SNIPE]
RequiredHouses=Korea,France
Prerequisite=RADAR

[DRON]
TechLevel=-1

[SPY]
Soylent=2500

; Deliberate Scenario 4 malformed / out-of-range / unknown entries for debug.log audit:
[FAKE123]
Strength=500

[MTNK]
Strength=abc
Cost=-500
Speed=999999
Armor=bad_armor_name
Primary=NonExistentWeapon
";

			var sinkWarnings = new List<string>();
			var sinkDoc = MprIniReader.Parse(BuildMinimalValidMpr(kitchenSinkOverrides), "scenario_all.mpr", sinkWarnings.Add);
			Assert.That(MprMapMapper.TryMap(sinkDoc, "scenario_all.mpr", catalog, out var sinkMapped, sinkWarnings.Add), Is.True);

			// Verify zero unexpected warnings on all valid sections, and exact warnings on the 6 deliberate invalid entries:
			var validActorSections = new[] { "[General]", "[CrateRules]", "[CombatDamage]", "[TestWarheadAP]", "[120mm]", "[HTNK]", "[GACNST]", "[GAPOWR]", "[BEAG]", "[JUMPJET]", "[SHAD]", "[SNIPE]", "[DRON]", "[SPY]" };
			foreach (var validSec in validActorSections)
				Assert.That(sinkWarnings.Where(w => w.Contains(validSec)), Is.Empty, $"Unexpected warning for {validSec}: {string.Join(" | ", sinkWarnings)}");

			Assert.That(sinkWarnings.Any(w => w.Contains("[FAKE123]") && w.Contains("unknown")), Is.True);
			Assert.That(sinkWarnings.Any(w => w.Contains("[MTNK]") && w.Contains("'Strength'='abc'")), Is.True);
			Assert.That(sinkWarnings.Any(w => w.Contains("[MTNK]") && w.Contains("'Cost'='-500'") && w.Contains("clamped to 1")), Is.True);
			Assert.That(sinkWarnings.Any(w => w.Contains("[MTNK]") && w.Contains("'Speed'='999999'") && w.Contains("clamped")), Is.True);
			Assert.That(sinkWarnings.Any(w => w.Contains("[MTNK]") && w.Contains("'Armor'='bad_armor_name'")), Is.True);
			Assert.That(sinkWarnings.Any(w => w.Contains("[MTNK]") && w.Contains("'Primary'='NonExistentWeapon'")), Is.True);

			// Verify full MiniYaml merge against the REAL mod rules & weapons succeeds without any YamlException!
			using var modYamlStream = fs.Open("ra2|mod.yaml");
			var modNodes = MiniYaml.FromStream(modYamlStream, "ra2|mod.yaml").ToDictionary(n => n.Key, n => n.Value);
			using var mapYamlStream = new MemoryStream(sinkMapped.MapYamlBytes);
			var mapTop = MiniYaml.FromStream(mapYamlStream, "map.yaml").ToDictionary(n => n.Key, n => n.Value);

			var mergedRules = MiniYaml.Load(fs, modNodes["Rules"].Nodes.Select(n => n.Key), mapTop["Rules"]);
			var mergedWeapons = MiniYaml.Load(fs, modNodes["Weapons"].Nodes.Select(n => n.Key), mapTop["Weapons"]);

			var actorsByKey = mergedRules.ToDictionary(n => n.Key, n => n.Value, StringComparer.OrdinalIgnoreCase);
			var weaponsByKey = mergedWeapons.ToDictionary(n => n.Key, n => n.Value, StringComparer.OrdinalIgnoreCase);

			// Scenario 2 checks on merged real mod rules
			Assert.That(actorsByKey["gacnst"].ToDictionary()["Targetable"].ToDictionary()["TargetTypes"].Value, Is.EqualTo("ImmuneActor"));
			Assert.That(actorsByKey["gacnst"].ToDictionary().ContainsKey("Demolishable"), Is.False);
			Assert.That(actorsByKey["gacnst"].ToDictionary().ContainsKey("Ra2IvanBomb"), Is.False);
			Assert.That(actorsByKey["gacnst"].ToDictionary().ContainsKey("Capturable"), Is.False);
			Assert.That(actorsByKey["gacnst"].ToDictionary().ContainsKey("Ra2ImmuneTargetBlocker"), Is.True);
			Assert.That(actorsByKey["gapowr"].ToDictionary()["Power"].ToDictionary()["Amount"].Value, Is.EqualTo("2000"));
			Assert.That(actorsByKey["gapowr"].ToDictionary()["Buildable"].ToDictionary()["BuildLimit"].Value, Is.EqualTo("3"));
			Assert.That(actorsByKey["spy"].ToDictionary()["DeliversCash"].ToDictionary()["Payload"].Value, Is.EqualTo("2500"));

			// Scenario 3 checks on merged real mod rules & weapons
			Assert.That(actorsByKey["beag"].ToDictionary()["AmmoPool"].ToDictionary()["Ammo"].Value, Is.EqualTo("3"));
			Assert.That(weaponsByKey.ContainsKey("mpr_fire_Maverick2_NukePayload"), Is.True);
			var mergedSynthNuke = weaponsByKey["mpr_fire_Maverick2_NukePayload"].ToDictionary();
			Assert.That(mergedSynthNuke["Projectile"].Value, Is.EqualTo("Missile"));
			Assert.That(mergedSynthNuke["Range"].Value, Is.EqualTo("6c0"));
			Assert.That(mergedSynthNuke["Warhead@1Dam_impact"].ToDictionary()["Damage"].Value, Is.EqualTo("2500")); // AtomDamage=2500 propagated!

			var merged120 = weaponsByKey["120mm"].ToDictionary();
			Assert.That(merged120["ReloadDelay"].Value, Is.EqualTo("10"));
			Assert.That(merged120["Range"].Value, Is.EqualTo("12c0"));
			Assert.That(merged120["MinRange"].Value, Is.EqualTo("2c0"));
			Assert.That(merged120["Burst"].Value, Is.EqualTo("3"));
			Assert.That(merged120["Projectile"].Value, Is.EqualTo("Bullet"));
			Assert.That(merged120["Warhead@1Dam"].Value, Is.EqualTo("SpreadDamage"));
			Assert.That(merged120["Warhead@1Dam"].ToDictionary()["Damage"].Value, Is.EqualTo("2000"));
			Assert.That(merged120["Warhead@1Dam"].ToDictionary()["Spread"].Value, Is.EqualTo("2048"));

			var jjRocketeer = new RocketeerInfo();
			FieldLoader.Load(jjRocketeer, actorsByKey["jumpjet"].ToDictionary()["Rocketeer"]);
			Assert.That(jjRocketeer.JumpjetSpeed, Is.EqualTo(90));
			Assert.That(jjRocketeer.JumpjetHeight, Is.EqualTo(1200));
			Assert.That(jjRocketeer.JumpjetClimb, Is.EqualTo(20.0));
			Assert.That(jjRocketeer.JumpjetNoWobbles, Is.True);

			Assert.That(actorsByKey["dron"].ToDictionary()["Buildable"].ToDictionary()["Prerequisites"].Value, Is.EqualTo("~disabled"));
			var snipePrereq = actorsByKey["snipe"].ToDictionary()["Buildable"].ToDictionary()["Prerequisites"].Value;
			Assert.That(snipePrereq, Does.Contain("radar"));
			Assert.That(snipePrereq, Does.Contain("!faction.england"));
			Assert.That(snipePrereq, Does.Not.Contain("!faction.korea"));
			Assert.That(snipePrereq, Does.Not.Contain("!faction.france"));

			// Scenario 4 checks on merged World & Player
			Assert.That(actorsByKey["World"].ToDictionary()["CrateSpawner"].ToDictionary()["Minimum"].Value, Is.EqualTo("10"));
			Assert.That(actorsByKey["World"].ToDictionary()["CrateSpawner"].ToDictionary()["Maximum"].Value, Is.EqualTo("20"));
			Assert.That(actorsByKey["World"].ToDictionary()["CrateSpawner"].ToDictionary()["SpawnInterval"].Value, Is.EqualTo("150"));
			Assert.That(actorsByKey["Player"].ToDictionary()["PlayerResources"].ToDictionary()["ResourceValues"].ToDictionary()["Ore"].Value, Is.EqualTo("500"));
			Assert.That(actorsByKey["Player"].ToDictionary()["PlayerResources"].ToDictionary()["ResourceValues"].ToDictionary()["Gems"].Value, Is.EqualTo("1000"));
			Assert.That(weaponsByKey["IvanBombDetonation"].ToDictionary()["Warhead@1Dam"].Value, Is.EqualTo("Ra2AreaDamage"));
			Assert.That(weaponsByKey["IvanBombDetonation"].ToDictionary()["Warhead@1Dam"].ToDictionary()["Damage"].Value, Is.EqualTo("1500"));

			// Clamped MTNK values
			Assert.That(actorsByKey["mtnk"].ToDictionary()["Valued"].ToDictionary()["Cost"].Value, Is.EqualTo("1"));
			Assert.That(actorsByKey["mtnk"].ToDictionary()["Mobile"].ToDictionary()["Speed"].Value, Is.EqualTo("1500"));
		}

		[Test]
		public void RuleOverridesUnknownMalformedAndOutOfRangeValuesAreHandledSafely()
		{
			var extra = @"
[UNKNOWN_TIBED_SECTION]
Strength=500

[HTNK]
Strength=999999999999999999999
Cost=0
Speed=-15
Sight=not_a_number
Armor=unknown_armor
";
			var warnings = new List<string>();
			var doc = MprIniReader.Parse(BuildMinimalValidMpr(extra), "edgecases.mpr", warnings.Add);
			var catalog = CreateTestCatalog();

			Assert.That(MprMapMapper.TryMap(doc, "edgecases.mpr", catalog, out var mapped, warnings.Add), Is.True);

			using var yamlStream = new MemoryStream(mapped.MapYamlBytes);
			var rules = MiniYaml.FromStream(yamlStream, "map.yaml").First(n => n.Key == "Rules").Value.ToDictionary();
			Assert.That(rules.ContainsKey("UNKNOWN_TIBED_SECTION"), Is.False);

			var htnk = rules["htnk"].ToDictionary();
			Assert.That(htnk["Health"].ToDictionary()["HP"].Value, Is.EqualTo("1000000"));
			Assert.That(htnk["Valued"].ToDictionary()["Cost"].Value, Is.EqualTo("1"));
			Assert.That(htnk["Mobile"].ToDictionary()["Speed"].Value, Is.EqualTo("2"));
			Assert.That(htnk.ContainsKey("RevealsShroud"), Is.False);
			Assert.That(htnk.ContainsKey("Armor"), Is.False);
			Assert.That(warnings.Any(w => w.Contains("[UNKNOWN_TIBED_SECTION]")), Is.True);
			Assert.That(warnings.Count(w => w.Contains("[HTNK]") && w.Contains("clamped")), Is.EqualTo(3));
		}
	}
}
