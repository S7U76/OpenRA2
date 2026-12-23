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
using System.Security.Cryptography;
using System.Text;
using OpenRA.FileSystem;
using OpenRA.Primitives;

namespace OpenRA
{
	public sealed class ModIntegrity
	{
		public const string IntegrityFileName = "mod.integrity";

		public readonly string ModId;
		public readonly string Version;
		public readonly string RulesHash;
		public readonly string AssembliesHash;
		public readonly string ContentHash;
		public readonly string ExternalModId;
		public readonly string ExternalModContentHash;
		public readonly bool HasReleaseManifest;
		public readonly bool MatchesReleaseManifest;
		public readonly string ReleaseRulesHash;
		public readonly string ReleaseAssembliesHash;
		public readonly string ReleaseContentHash;

		public ModIntegrity(
			string modId,
			string version,
			string rulesHash,
			string assembliesHash,
			string contentHash,
			bool hasReleaseManifest,
			bool matchesReleaseManifest,
			string releaseRulesHash = null,
			string releaseAssembliesHash = null,
			string releaseContentHash = null,
			string externalModId = null,
			string externalModContentHash = null)
		{
			ModId = modId;
			Version = version;
			RulesHash = rulesHash;
			AssembliesHash = assembliesHash;
			ContentHash = contentHash;
			ExternalModId = externalModId ?? "";
			ExternalModContentHash = externalModContentHash ?? "";
			HasReleaseManifest = hasReleaseManifest;
			MatchesReleaseManifest = matchesReleaseManifest;
			ReleaseRulesHash = releaseRulesHash;
			ReleaseAssembliesHash = releaseAssembliesHash;
			ReleaseContentHash = releaseContentHash;
		}

		public static string ComputeCombinedHash(
			string modId,
			string version,
			string rulesHash,
			string assembliesHash,
			string externalModId = null,
			string externalModContentHash = null)
		{
			var raw = string.IsNullOrEmpty(externalModId) && string.IsNullOrEmpty(externalModContentHash)
				? $"{modId}:{version}:{rulesHash}:{assembliesHash}"
				: $"{modId}:{version}:{rulesHash}:{assembliesHash}:ext:{externalModId ?? ""}:{externalModContentHash ?? ""}";
			using (var sha = SHA256.Create())
			{
				var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
				return bytes.Select(b => b.ToString("x2")).JoinWith("");
			}
		}

		public static string ComputeTextFileHash(Stream stream)
		{
			if (stream == null)
				return null;

			// Normalize line endings to ensure deterministic hashes across Windows, Linux, and macOS
			string text;
			using (var reader = new StreamReader(stream, Encoding.UTF8, true, 1024, true))
				text = reader.ReadToEnd().Replace("\r\n", "\n").TrimEnd('\n');

			using (var sha = SHA256.Create())
			{
				var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
				return bytes.Select(b => b.ToString("x2")).JoinWith("");
			}
		}

		public static string ComputeBinaryFileHash(Stream stream)
		{
			if (stream == null)
				return null;

			using (var sha = SHA256.Create())
			{
				var bytes = sha.ComputeHash(stream);
				return bytes.Select(b => b.ToString("x2")).JoinWith("");
			}
		}

		public static string ComputeRulesHash(IReadOnlyFileSystem fileSystem, IEnumerable<string> ruleFiles, IEnumerable<string> weaponFiles)
		{
			var files = (ruleFiles ?? Enumerable.Empty<string>())
				.Concat(weaponFiles ?? Enumerable.Empty<string>())
				.OrderBy(f => f, StringComparer.Ordinal);

			var sb = new StringBuilder();
			foreach (var file in files)
			{
				try
				{
					if (fileSystem != null && fileSystem.TryOpen(file, out var stream))
					{
						using (stream)
						{
							var h = ComputeTextFileHash(stream);
							sb.Append($"{file}:{h}\n");
						}
					}
					else
					{
						sb.Append($"{file}:missing\n");
					}
				}
				catch (Exception ex)
				{
					sb.Append($"{file}:error({ex.GetType().Name})\n");
				}
			}

			using (var sha = SHA256.Create())
			{
				var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
				return bytes.Select(b => b.ToString("x2")).JoinWith("");
			}
		}

		public static string ComputeAssembliesHash(Manifest manifest, InstalledMods installedMods)
		{
			var assemblyPaths = new List<string>();

			// Include core engine assembly if available on disk
			try
			{
				var coreLocation = typeof(Game).Assembly.Location;
				if (!string.IsNullOrEmpty(coreLocation) && File.Exists(coreLocation))
					assemblyPaths.Add(Path.GetFullPath(coreLocation));
			}
			catch { }

			// Include manifest assemblies
			if (manifest?.Assemblies != null)
			{
				foreach (var asm in manifest.Assemblies)
				{
					try
					{
						var resolved = FileSystem.FileSystem.ResolveAssemblyPath(asm, manifest, installedMods);
						if (resolved != null && File.Exists(resolved))
							assemblyPaths.Add(Path.GetFullPath(resolved));
					}
					catch { }
				}
			}

			var distinctPaths = assemblyPaths.Distinct(StringComparer.OrdinalIgnoreCase)
				.OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase);

			var sb = new StringBuilder();
			foreach (var path in distinctPaths)
			{
				var fileName = Path.GetFileName(path).ToLowerInvariant();
				try
				{
					using (var s = File.OpenRead(path))
					{
						var h = ComputeBinaryFileHash(s);
						sb.Append($"{fileName}:{h}\n");
					}
				}
				catch (Exception ex)
				{
					sb.Append($"{fileName}:error({ex.GetType().Name})\n");
				}
			}

			using (var sha = SHA256.Create())
			{
				var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString()));
				return bytes.Select(b => b.ToString("x2")).JoinWith("");
			}
		}

		public static ModIntegrity Compute(Manifest manifest, IReadOnlyFileSystem fileSystem, InstalledMods installedMods)
		{
			if (manifest == null)
				throw new ArgumentNullException(nameof(manifest));

			var rulesHash = ComputeRulesHash(fileSystem, manifest.Rules, manifest.Weapons);
			var assembliesHash = ComputeAssembliesHash(manifest, installedMods);
			var contentHash = ComputeCombinedHash(
				manifest.Id,
				manifest.Metadata?.Version ?? "",
				rulesHash,
				assembliesHash,
				manifest.ExternalModId,
				manifest.ExternalModContentHash);

			// Check for trusted release manifest (mod.integrity)
			var hasReleaseManifest = false;
			var matchesReleaseManifest = true;
			string releaseRulesHash = null;
			string releaseAssembliesHash = null;
			string releaseContentHash = null;

			try
			{
				if (fileSystem != null && fileSystem.TryOpen(IntegrityFileName, out var stream))
				{
					using (stream)
					{
						hasReleaseManifest = true;
						var yaml = MiniYaml.FromStream(stream, IntegrityFileName);
						var integrityNode = yaml.FirstOrDefault(n => n.Key == "Integrity");
						if (integrityNode != null)
						{
							var dict = integrityNode.Value.ToDictionary();
							if (dict.TryGetValue("RulesHash", out var r))
								releaseRulesHash = r.Value;
							if (dict.TryGetValue("AssembliesHash", out var a))
								releaseAssembliesHash = a.Value;
							if (dict.TryGetValue("ContentHash", out var c))
								releaseContentHash = c.Value;

							matchesReleaseManifest =
								(releaseContentHash == null || string.Equals(releaseContentHash, contentHash, StringComparison.OrdinalIgnoreCase)) &&
								(releaseRulesHash == null || string.Equals(releaseRulesHash, rulesHash, StringComparison.OrdinalIgnoreCase)) &&
								(releaseAssembliesHash == null || string.Equals(releaseAssembliesHash, assembliesHash, StringComparison.OrdinalIgnoreCase));
						}
					}
				}
			}
			catch (Exception ex)
			{
				Log.Write("security", $"Failed to parse {IntegrityFileName}: {ex.Message}");
				matchesReleaseManifest = false;
			}

			return new ModIntegrity(
				manifest.Id,
				manifest.Metadata?.Version ?? "",
				rulesHash,
				assembliesHash,
				contentHash,
				hasReleaseManifest,
				matchesReleaseManifest,
				releaseRulesHash,
				releaseAssembliesHash,
				releaseContentHash,
				manifest.ExternalModId,
				manifest.ExternalModContentHash);
		}

		public static ModIntegrity Compute(ModData modData)
		{
			if (modData == null)
				throw new ArgumentNullException(nameof(modData));

			return Compute(modData.Manifest, modData.DefaultFileSystem, modData.InstalledMods);
		}

		public bool VerifyClient(string clientContentHash, out string failureReason)
		{
			if (string.IsNullOrEmpty(clientContentHash))
			{
				failureReason = "Missing integrity data";
				return false;
			}

			if (!string.Equals(clientContentHash, ContentHash, StringComparison.OrdinalIgnoreCase))
			{
				failureReason = $"Content hash mismatch (expected {ContentHash}, received {clientContentHash})";
				return false;
			}

			failureReason = null;
			return true;
		}

		public string SerializeManifest()
		{
			var nodes = new List<MiniYamlNode>
			{
				new MiniYamlNode("Integrity", null, new List<MiniYamlNode>
				{
					new MiniYamlNode("Mod", ModId),
					new MiniYamlNode("Version", Version),
					new MiniYamlNode("RulesHash", RulesHash),
					new MiniYamlNode("AssembliesHash", AssembliesHash),
					new MiniYamlNode("ContentHash", ContentHash)
				})
			};

			return nodes.WriteToString();
		}
	}
}
