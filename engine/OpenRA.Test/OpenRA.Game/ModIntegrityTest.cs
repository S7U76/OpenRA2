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
using System.Text;
using NUnit.Framework;
using OpenRA.FileSystem;
using OpenRA.Network;

namespace OpenRA.Test
{
	[TestFixture]
	public class ModIntegrityTest
	{
		sealed class MockFileSystem : IReadOnlyFileSystem
		{
			readonly Dictionary<string, byte[]> files;

			public MockFileSystem(Dictionary<string, byte[]> files)
			{
				this.files = files;
			}

			public Stream Open(string filename)
			{
				if (files.TryGetValue(filename, out var data))
					return new MemoryStream(data);

				throw new FileNotFoundException(filename);
			}

			public bool TryOpen(string filename, out Stream s)
			{
				if (files.TryGetValue(filename, out var data))
				{
					s = new MemoryStream(data);
					return true;
				}

				s = null;
				return false;
			}

			public bool Exists(string filename) => files.ContainsKey(filename);

			public bool TryGetPackageContaining(string path, out IReadOnlyPackage package, out string filename)
			{
				package = null;
				filename = path;
				return false;
			}

			public bool IsExternalModFile(string filename) => false;
		}

		[TestCase(TestName = "Line ending normalization produces identical hash for CRLF and LF")]
		public void TestLineEndingNormalization()
		{
			var crlfData = Encoding.UTF8.GetBytes("Actor:\r\n\tHealth:\r\n\t\tHP: 100\r\n");
			var lfData = Encoding.UTF8.GetBytes("Actor:\n\tHealth:\n\t\tHP: 100\n");

			using var s1 = new MemoryStream(crlfData);
			using var s2 = new MemoryStream(lfData);

			var h1 = ModIntegrity.ComputeTextFileHash(s1);
			var h2 = ModIntegrity.ComputeTextFileHash(s2);

			Assert.That(h1, Is.EqualTo(h2));
			Assert.That(h1, Is.Not.Null);
			Assert.That(h1.Length, Is.EqualTo(64));
		}

		[TestCase(TestName = "Modified rule text produces different hash")]
		public void TestModifiedRuleDetected()
		{
			var original = Encoding.UTF8.GetBytes("Actor:\n\tHealth:\n\t\tHP: 100\n");
			var tampered = Encoding.UTF8.GetBytes("Actor:\n\tHealth:\n\t\tHP: 9999\n");

			using var s1 = new MemoryStream(original);
			using var s2 = new MemoryStream(tampered);

			var h1 = ModIntegrity.ComputeTextFileHash(s1);
			var h2 = ModIntegrity.ComputeTextFileHash(s2);

			Assert.That(h1, Is.Not.EqualTo(h2));
		}

		[TestCase(TestName = "Rules hash changes when any rule file is tampered")]
		public void TestRulesHashTampering()
		{
			var rules1 = new Dictionary<string, byte[]>
			{
				{ "rules/vehicles.yaml", Encoding.UTF8.GetBytes("htnk:\n\tValued:\n\t\tCost: 1000\n") },
				{ "weapons/bullets.yaml", Encoding.UTF8.GetBytes("120mm:\n\tWarhead@1:\n\t\tDamage: 100\n") }
			};

			var rules2 = new Dictionary<string, byte[]>
			{
				// Cheater modified vehicle cost from 1000 to 10
				{ "rules/vehicles.yaml", Encoding.UTF8.GetBytes("htnk:\n\tValued:\n\t\tCost: 10\n") },
				{ "weapons/bullets.yaml", Encoding.UTF8.GetBytes("120mm:\n\tWarhead@1:\n\t\tDamage: 100\n") }
			};

			var fs1 = new MockFileSystem(rules1);
			var fs2 = new MockFileSystem(rules2);

			var files = new[] { "rules/vehicles.yaml" };
			var weapons = new[] { "weapons/bullets.yaml" };

			var hash1 = ModIntegrity.ComputeRulesHash(fs1, files, weapons);
			var hash2 = ModIntegrity.ComputeRulesHash(fs2, files, weapons);

			Assert.That(hash1, Is.Not.EqualTo(hash2));
		}

		[TestCase(TestName = "Combined content hash changes if version, mod, or component hash changes")]
		public void TestCombinedHashChanges()
		{
			var baseHash = ModIntegrity.ComputeCombinedHash("ra2", "1.0.0", "rulesA", "asmA");

			// Same inputs = same hash
			var sameHash = ModIntegrity.ComputeCombinedHash("ra2", "1.0.0", "rulesA", "asmA");
			Assert.That(sameHash, Is.EqualTo(baseHash));

			// Mismatched mod
			var diffMod = ModIntegrity.ComputeCombinedHash("cnc", "1.0.0", "rulesA", "asmA");
			Assert.That(diffMod, Is.Not.EqualTo(baseHash));

			// Mismatched version
			var diffVersion = ModIntegrity.ComputeCombinedHash("ra2", "1.0.1", "rulesA", "asmA");
			Assert.That(diffVersion, Is.Not.EqualTo(baseHash));

			// Mismatched rules
			var diffRules = ModIntegrity.ComputeCombinedHash("ra2", "1.0.0", "rulesB", "asmA");
			Assert.That(diffRules, Is.Not.EqualTo(baseHash));

			// Mismatched assemblies
			var diffAsm = ModIntegrity.ComputeCombinedHash("ra2", "1.0.0", "rulesA", "asmB");
			Assert.That(diffAsm, Is.Not.EqualTo(baseHash));
		}

		[TestCase(TestName = "VerifyClient accepts matching client and rejects mismatched or empty hashes")]
		public void TestVerifyClientValidation()
		{
			var expectedContent = ModIntegrity.ComputeCombinedHash("ra2", "1.0.0", "rulesHash123", "asmHash123");
			var integrity = new ModIntegrity("ra2", "1.0.0", "rulesHash123", "asmHash123", expectedContent, false, true);

			// Valid matching client
			Assert.That(integrity.VerifyClient(expectedContent, out var reason), Is.True);
			Assert.That(reason, Is.Null);

			// Tampered / mismatched client hash
			var tamperedHash = ModIntegrity.ComputeCombinedHash("ra2", "1.0.0", "tamperedRules", "asmHash123");
			Assert.That(integrity.VerifyClient(tamperedHash, out reason), Is.False);
			Assert.That(reason, Does.Contain("mismatch"));

			// Empty client hash
			Assert.That(integrity.VerifyClient("", out reason), Is.False);
			Assert.That(reason, Does.Contain("Missing"));

			// Null client hash
			Assert.That(integrity.VerifyClient(null, out reason), Is.False);
			Assert.That(reason, Does.Contain("Missing"));
		}

		[TestCase(TestName = "HandshakeRequest and HandshakeResponse serialize and deserialize ModContentHash")]
		public void TestHandshakeSerializationRoundTrip()
		{
			var testHash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

			// HandshakeRequest round trip
			var req = new HandshakeRequest
			{
				Mod = "ra2",
				Version = "1.0.0",
				AuthToken = "token123",
				ModContentHash = testHash
			};

			var reqSerialized = req.Serialize();
			var reqDeserialized = HandshakeRequest.Deserialize(reqSerialized);
			Assert.That(reqDeserialized.Mod, Is.EqualTo("ra2"));
			Assert.That(reqDeserialized.Version, Is.EqualTo("1.0.0"));
			Assert.That(reqDeserialized.AuthToken, Is.EqualTo("token123"));
			Assert.That(reqDeserialized.ModContentHash, Is.EqualTo(testHash));

			// HandshakeResponse round trip
			var resp = new HandshakeResponse
			{
				Mod = "ra2",
				Version = "1.0.0",
				Password = "pass",
				OrdersProtocol = 7,
				Fingerprint = "fingerprint123",
				AuthSignature = "sig123",
				ModContentHash = testHash
			};

			var respSerialized = resp.Serialize();
			var respDeserialized = HandshakeResponse.Deserialize(respSerialized);
			Assert.That(respDeserialized.Mod, Is.EqualTo("ra2"));
			Assert.That(respDeserialized.Version, Is.EqualTo("1.0.0"));
			Assert.That(respDeserialized.Password, Is.EqualTo("pass"));
			Assert.That(respDeserialized.Fingerprint, Is.EqualTo("fingerprint123"));
			Assert.That(respDeserialized.AuthSignature, Is.EqualTo("sig123"));
			Assert.That(respDeserialized.ModContentHash, Is.EqualTo(testHash));

			// Backward compatibility: response string without ModContentHash
			var legacyYaml = @"
Handshake:
	Mod: ra2
	Version: 1.0.0
	OrdersProtocol: 7
Client:
";
			var legacyDeserialized = HandshakeResponse.Deserialize(legacyYaml);
			Assert.That(legacyDeserialized.Mod, Is.EqualTo("ra2"));
			Assert.That(legacyDeserialized.ModContentHash, Is.Null);
		}

		[TestCase(TestName = "Release manifest serialization and integrity checking")]
		public void TestReleaseManifest()
		{
			var integrity = new ModIntegrity("ra2", "1.0.0", "rulesA", "asmA", "contentA", true, true, "rulesA", "asmA", "contentA");
			var serialized = integrity.SerializeManifest();

			Assert.That(serialized, Does.Contain("Mod: ra2"));
			Assert.That(serialized, Does.Contain("Version: 1.0.0"));
			Assert.That(serialized, Does.Contain("RulesHash: rulesA"));
			Assert.That(serialized, Does.Contain("AssembliesHash: asmA"));
			Assert.That(serialized, Does.Contain("ContentHash: contentA"));

			var parsed = MiniYaml.FromString(serialized);
			Assert.That(parsed.Count, Is.EqualTo(1));
			Assert.That(parsed[0].Key, Is.EqualTo("Integrity"));
		}
	}
}
