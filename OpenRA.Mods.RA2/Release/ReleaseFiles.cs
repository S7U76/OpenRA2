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

namespace OpenRA.Mods.RA2
{
	public static class ReleaseFiles
	{
		public const string RuntimeManifest = "release-files.sha256";
		public const string ArtManifest = "local-art.sha256";
		public const string DefaultArtId = "current";

		public static Dictionary<string, string> Read(string path)
		{
			var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (var line in File.ReadLines(path))
			{
				if (line.Length < 67)
					throw new InvalidDataException($"Invalid release file entry: {line}");

				var hash = line[..64];
				var relative = line[66..];
				if (line[64..66] != "  " || hash.Any(c => !Uri.IsHexDigit(c)) ||
					relative.Split('/').Any(p => p.Length == 0 || p == "." || p == ".." ||
						p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || p.Contains('\\')))
					throw new InvalidDataException($"Invalid release file entry: {relative}");

				files.Add(relative, hash);
			}

			if (files.Count == 0)
				throw new InvalidDataException($"Empty release manifest: {path}");

			return files;
		}

		public static string Fingerprint(string directory, string manifest)
		{
			var path = Path.Combine(directory, manifest);
			using var stream = File.OpenRead(path);
			return CryptoUtil.SHA256Hash(stream);
		}

		public static void Verify(string directory, string manifest)
		{
			foreach (var file in Read(manifest))
			{
				var path = Path.Combine(directory, file.Key);
				using var stream = File.OpenRead(path);
				if (!string.Equals(file.Value, CryptoUtil.SHA256Hash(stream), StringComparison.OrdinalIgnoreCase))
					throw new InvalidDataException($"SHA-256 mismatch: {file.Key}");
			}
		}

		public static string ArtDirectory(string support, string artId = DefaultArtId)
		{
			var id = string.IsNullOrWhiteSpace(artId) ? DefaultArtId : artId.Trim();
			return Path.Combine(support, "Content", "ReleaseArt", id);
		}

		public static string ArtDirectoryFromManifest(string runtime, string support)
		{
			var manifestPath = Path.Combine(runtime, ArtManifest);
			if (!File.Exists(manifestPath))
				return ArtDirectory(support, DefaultArtId);

			return ArtDirectory(support, Fingerprint(runtime, ArtManifest)[..16]);
		}
	}
}
