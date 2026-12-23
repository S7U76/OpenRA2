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
using OpenRA.FileSystem;

namespace OpenRA.Mods.RA2.FileFormats
{
	/// <summary>
	/// Parser for Westwood Compiled String Table (.csf) files used by RA2, YR, Ares, and Mental Omega.
	/// </summary>
	public sealed class CsfFile
	{
		const uint CsfMagic = 0x43534620;  // " FSC"
		const uint LabelMagic = 0x4C424C20; // " LBL"
		const uint StrMagic = 0x53545220;   // " RTS"
		const uint StrwMagic = 0x53545257;  // "WRTS"

		readonly Dictionary<string, string> entries = new(StringComparer.OrdinalIgnoreCase);

		public IReadOnlyDictionary<string, string> Entries => entries;
		public int Version { get; }
		public int Language { get; }

		public CsfFile(Stream stream)
		{
			if (stream == null)
				throw new ArgumentNullException(nameof(stream));

			using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);

			byte[] ReadPayload(int size)
			{
				if (size < 0 || size > stream.Length - stream.Position)
					throw new InvalidDataException($"Invalid CSF payload length: {size}.");

				return reader.ReadBytes(size);
			}

			if (stream.Length < 24 || reader.ReadUInt32() != CsfMagic)
				throw new InvalidDataException("Invalid Red Alert 2 CSF header.");

			Version = reader.ReadInt32();
			var labelCount = reader.ReadInt32();
			_ = reader.ReadInt32(); // string count
			_ = reader.ReadInt32(); // unused
			Language = reader.ReadInt32();

			for (var i = 0; i < labelCount; i++)
			{
				if (stream.Position + 12 > stream.Length)
					break;

				if (reader.ReadUInt32() != LabelMagic)
					throw new InvalidDataException($"Invalid Red Alert 2 CSF label marker at index {i}.");

				var valueCount = reader.ReadInt32();
				var keyLength = reader.ReadInt32();
				var key = Encoding.ASCII.GetString(ReadPayload(keyLength));

				for (var j = 0; j < valueCount; j++)
				{
					if (stream.Position + 8 > stream.Length)
						break;

					var type = reader.ReadUInt32();
					if (type != StrMagic && type != StrwMagic)
						throw new InvalidDataException($"Unknown CSF value tag 0x{type:X8} for label '{key}'.");

					var charCount = reader.ReadInt32();
					var textBytes = ReadPayload(checked(charCount * 2));
					for (var b = 0; b < textBytes.Length; b++)
						textBytes[b] ^= 0xFF;

					var decoded = Encoding.Unicode.GetString(textBytes);
					if (j == 0 && !string.IsNullOrEmpty(key))
						entries[key] = decoded;

					if (type == StrwMagic)
					{
						var extraLen = reader.ReadInt32();
						_ = ReadPayload(extraLen);
					}
				}
			}
		}

		public bool TryGetString(string key, out string value)
		{
			if (string.IsNullOrEmpty(key))
			{
				value = null;
				return false;
			}

			return entries.TryGetValue(key, out value);
		}

		/// <summary>
		/// Serializes key/value pairs into a valid Westwood CSF v3 binary stream (useful for tests/tools).
		/// </summary>
		public static byte[] WriteToBytes(IReadOnlyDictionary<string, string> strings, int language = 0)
		{
			using var ms = new MemoryStream();
			using (var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
			{
				bw.Write(CsfMagic);
				bw.Write(3); // version 3
				bw.Write(strings.Count);
				bw.Write(strings.Count);
				bw.Write(0);
				bw.Write(language);

				foreach (var kv in strings)
				{
					var keyBytes = Encoding.ASCII.GetBytes(kv.Key);
					var valText = kv.Value ?? "";
					var valBytes = Encoding.Unicode.GetBytes(valText);
					for (var b = 0; b < valBytes.Length; b++)
						valBytes[b] ^= 0xFF;

					bw.Write(LabelMagic);
					bw.Write(1); // value count
					bw.Write(keyBytes.Length);
					bw.Write(keyBytes);
					bw.Write(StrMagic);
					bw.Write(valText.Length);
					bw.Write(valBytes);
				}
			}

			return ms.ToArray();
		}
	}

	/// <summary>
	/// Layered CSF string table combining base RA2/YR strings with external mod .csf overrides.
	/// </summary>
	public sealed class RA2CsfStringTable
	{
		readonly Dictionary<string, string> strings = new(StringComparer.OrdinalIgnoreCase);

		public int Count => strings.Count;
		public IReadOnlyDictionary<string, string> Entries => strings;

		public void Merge(CsfFile csf, bool overwrite = true)
		{
			if (csf == null)
				return;

			foreach (var kv in csf.Entries)
			{
				if (overwrite || !strings.ContainsKey(kv.Key))
					strings[kv.Key] = kv.Value;
			}
		}

		public bool TryLoadFromStream(Stream stream, bool overwrite = true)
		{
			if (stream == null)
				return false;

			try
			{
				var csf = new CsfFile(stream);
				Merge(csf, overwrite);
				return true;
			}
			catch (Exception ex)
			{
				Log.Write("debug", $"[CSF] Failed to parse CSF stream: {ex.Message}");
				return false;
			}
		}

		public bool TryLoadFromFileSystem(IReadOnlyFileSystem fs, string filename, bool overwrite = true)
		{
			if (fs == null || string.IsNullOrWhiteSpace(filename))
				return false;

			if (!fs.TryOpen(filename, out var stream))
				return false;

			using (stream)
				return TryLoadFromStream(stream, overwrite);
		}

		public bool TryLoadFromDisk(string path, bool overwrite = true)
		{
			if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
				return false;

			try
			{
				using var stream = File.OpenRead(path);
				return TryLoadFromStream(stream, overwrite);
			}
			catch (Exception ex)
			{
				Log.Write("debug", $"[CSF] Failed to open '{path}': {ex.Message}");
				return false;
			}
		}

		public void SetFallback(string key, string value)
		{
			if (!string.IsNullOrEmpty(key))
				strings.TryAdd(key, value);
		}

		public bool TryGetValue(string key, out string value)
		{
			if (string.IsNullOrEmpty(key))
			{
				value = null;
				return false;
			}

			return strings.TryGetValue(key, out value);
		}

		/// <summary>
		/// Resolves a RA2/YR UIName tag (e.g. "Name:MTNK") or falls back to the provided default.
		/// </summary>
		public string ResolveUiName(string uiNameTag, string fallback = null)
		{
			if (!string.IsNullOrWhiteSpace(uiNameTag))
			{
				if (strings.TryGetValue(uiNameTag.Trim(), out var resolved) && !string.IsNullOrEmpty(resolved))
					return resolved;

				var prefixed = "Name:" + uiNameTag.Trim();
				if (strings.TryGetValue(prefixed, out resolved) && !string.IsNullOrEmpty(resolved))
					return resolved;
			}

			return fallback ?? uiNameTag;
		}
	}
}
