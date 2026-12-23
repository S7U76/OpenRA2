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

namespace OpenRA.Mods.RA2.FileFormats.Mpr
{
	public readonly record struct MprIniEntry(string Key, string Value, int LineNumber);

	public sealed class MprIniSection
	{
		readonly List<MprIniEntry> entries = new();
		readonly Dictionary<string, string> lookup = new(StringComparer.OrdinalIgnoreCase);

		public string Name { get; }
		public IReadOnlyList<MprIniEntry> Entries => entries;

		public MprIniSection(string name)
		{
			Name = name;
		}

		internal void Add(string key, string value, int lineNumber)
		{
			entries.Add(new MprIniEntry(key, value, lineNumber));
			lookup[key] = value;
		}

		public bool TryGetValue(string key, out string value) => lookup.TryGetValue(key, out value);

		public string GetValueOrDefault(string key, string defaultValue = null) =>
			lookup.TryGetValue(key, out var value) ? value : defaultValue;
	}

	public sealed class MprIniDocument
	{
		readonly List<MprIniSection> sections = new();
		readonly Dictionary<string, MprIniSection> byName = new(StringComparer.OrdinalIgnoreCase);

		public IReadOnlyList<MprIniSection> Sections => sections;

		internal MprIniSection GetOrAddSection(string name)
		{
			if (!byName.TryGetValue(name, out var section))
			{
				section = new MprIniSection(name);
				sections.Add(section);
				byName.Add(name, section);
			}

			return section;
		}

		public bool TryGetSection(string name, out MprIniSection section) => byName.TryGetValue(name, out section);

		public MprIniSection GetSectionOrNull(string name) =>
			byName.TryGetValue(name, out var section) ? section : null;

		public string GetValue(string sectionName, string key, string defaultValue = null) =>
			byName.TryGetValue(sectionName, out var section) ? section.GetValueOrDefault(key, defaultValue) : defaultValue;
	}

	public static class MprIniReader
	{
		static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

		public static MprIniDocument Parse(Stream stream, string sourceName = null, Action<string> logWarning = null)
		{
			if (stream == null)
				return new MprIniDocument();

			byte[] bytes;
			if (stream is MemoryStream ms && ms.TryGetBuffer(out var seg))
			{
				var remaining = (int)(ms.Length - ms.Position);
				bytes = remaining > 0 ? seg.Slice((int)ms.Position, remaining).ToArray() : Array.Empty<byte>();
			}
			else
			{
				using var copy = new MemoryStream();
				stream.CopyTo(copy);
				bytes = copy.ToArray();
			}

			var text = DecodeText(bytes);
			return Parse(text, sourceName, logWarning);
		}

		public static MprIniDocument Parse(string content, string sourceName = null, Action<string> logWarning = null)
		{
			var doc = new MprIniDocument();
			if (string.IsNullOrEmpty(content))
				return doc;

			var label = string.IsNullOrEmpty(sourceName) ? "<memory>" : sourceName;
			MprIniSection currentSection = null;
			var span = content.AsSpan();
			var lineNumber = 0;
			var index = 0;

			while (index < span.Length)
			{
				lineNumber++;
				var lineStart = index;
				while (index < span.Length && span[index] != '\r' && span[index] != '\n')
					index++;

				var line = span.Slice(lineStart, index - lineStart);
				if (index < span.Length)
				{
					if (span[index] == '\r' && index + 1 < span.Length && span[index + 1] == '\n')
						index += 2;
					else
						index++;
				}

				// Strip trailing NUL padding if present in legacy files.
				line = line.TrimEnd('\0');

				// Strip Westwood ';' comments.
				var commentIdx = line.IndexOf(';');
				if (commentIdx >= 0)
					line = line[..commentIdx];

				line = line.Trim();
				if (line.IsEmpty)
					continue;

				if (line[0] == '[')
				{
					var closeBracket = line.IndexOf(']');
					if (closeBracket <= 1)
					{
						logWarning?.Invoke($"[MPR:{label}] Line {lineNumber}: skipping malformed section header '{line.ToString()}'.");
						currentSection = null;
						continue;
					}

					var sectionName = line.Slice(1, closeBracket - 1).Trim().ToString();
					if (sectionName.Length == 0)
					{
						logWarning?.Invoke($"[MPR:{label}] Line {lineNumber}: skipping empty section header.");
						currentSection = null;
						continue;
					}

					currentSection = doc.GetOrAddSection(sectionName);
					continue;
				}

				if (currentSection == null)
				{
					logWarning?.Invoke($"[MPR:{label}] Line {lineNumber}: skipping entry outside any section: '{Truncate(line)}'.");
					continue;
				}

				var eqIdx = line.IndexOf('=');
				if (eqIdx < 0)
				{
					logWarning?.Invoke($"[MPR:{label}] Section [{currentSection.Name}] line {lineNumber}: skipping malformed line without '=': '{Truncate(line)}'.");
					continue;
				}

				var key = line[..eqIdx].Trim().ToString();
				if (key.Length == 0)
				{
					logWarning?.Invoke($"[MPR:{label}] Section [{currentSection.Name}] line {lineNumber}: skipping entry with empty key.");
					continue;
				}

				var value = line[(eqIdx + 1)..].Trim().ToString();
				currentSection.Add(key, value, lineNumber);
			}

			return doc;
		}

		static string DecodeText(byte[] bytes)
		{
			if (bytes.Length == 0)
				return string.Empty;

			var offset = 0;
			if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
				offset = 3;

			try
			{
				return StrictUtf8.GetString(bytes, offset, bytes.Length - offset);
			}
			catch (DecoderFallbackException)
			{
				return Encoding.Latin1.GetString(bytes, offset, bytes.Length - offset);
			}
		}

		static string Truncate(ReadOnlySpan<char> value) =>
			value.Length <= 64 ? value.ToString() : string.Concat(value[..64], "...");
	}
}
