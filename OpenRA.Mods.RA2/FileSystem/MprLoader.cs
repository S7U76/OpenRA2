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
using OpenRA.FileSystem;
using OpenRA.Mods.RA2.FileFormats.Mpr;
using FS = OpenRA.FileSystem.FileSystem;

namespace OpenRA.Mods.RA2.FileSystem
{
	/// <summary>
	/// Native read-only package loader for Red Alert 2 .mpr map files.
	/// Exposes deterministic in-memory map.yaml, map.bin, and lazy map.png streams
	/// directly to MapCache, MapPreview, and Map without writing anything to disk.
	/// </summary>
	public sealed class MprLoader : IPackageLoader
	{
		sealed class MprPackage : IReadOnlyPackage
		{
			static readonly string[] PackageContents = { "map.yaml", "map.bin", "map.png" };
			readonly MprMappedMap mapped;

			public string Name { get; }
			public IEnumerable<string> Contents => PackageContents;

			public MprPackage(string name, MprMappedMap mapped)
			{
				Name = name;
				this.mapped = mapped;
			}

			public Stream GetStream(string filename)
			{
				return filename switch
				{
					"map.yaml" => new MemoryStream(mapped.MapYamlBytes, writable: false),
					"map.bin" => new MemoryStream(mapped.MapBinBytes, writable: false),
					"map.png" => new MemoryStream(mapped.GetPreviewPngBytes(), writable: false),
					"preview.raw" => new MemoryStream(mapped.GetOriginalPreviewBytes(), writable: false),
					_ => null
				};
			}

			public bool Contains(string filename) =>
				filename == "map.yaml" || filename == "map.bin" || filename == "map.png" || filename == "preview.raw";

			public IReadOnlyPackage OpenPackage(string filename, FS context) => null;

			public void Dispose() { }
		}

		public bool TryParsePackage(Stream s, string filename, FS context, out IReadOnlyPackage package) =>
			TryParseMapPackage(s, filename, ".mpr", context, out package);

		internal static bool TryParseMapPackage(Stream s, string filename, string expectedExtension, FS context, out IReadOnlyPackage package)
		{
			package = null;
			if (s == null || string.IsNullOrEmpty(filename) || !filename.EndsWith(expectedExtension, StringComparison.OrdinalIgnoreCase))
				return false;

			var startPos = s.CanSeek ? s.Position : 0;
			var resolvedName = s is FileStream fs ? fs.Name : filename;

			try
			{
				// Ensure the debug channel exists when invoked from CLI utilities or unit tests.
				try { Log.AddChannel("debug", "debug.log"); }
				catch { Log.AddChannel("debug", null); }
				static void LogMpr(string message) => Log.Write("debug", message);

				var doc = MprIniReader.Parse(s, resolvedName, LogMpr);
				var catalog = MprRulesCatalog.ForFileSystem(context);
				if (!MprMapMapper.TryMap(doc, resolvedName, catalog, out var mapped, LogMpr))
				{
					if (s.CanSeek)
						s.Position = startPos;
					return false;
				}

				// Take ownership and close the underlying file handle immediately since all map data is in memory.
				s.Dispose();
				package = new MprPackage(resolvedName, mapped);
				return true;
			}
			catch (Exception ex)
			{
				Log.Write("debug", $"[MPR:{resolvedName}] Unexpected error while loading .mpr map: {ex.Message}");
				if (s.CanSeek)
				{
					try { s.Position = startPos; }
					catch { /* Stream may already be closed/unseekable */ }
				}

				return false;
			}
		}
	}

	/// <summary>
	/// Native read-only package loader for Yuri's Revenge .yrm map files.
	/// Registered exclusively in mods/yr/mod.yaml so base Red Alert 2 never loads .yrm maps.
	/// </summary>
	public sealed class YrmLoader : IPackageLoader
	{
		public bool TryParsePackage(Stream s, string filename, FS context, out IReadOnlyPackage package) =>
			MprLoader.TryParseMapPackage(s, filename, ".yrm", context, out package);
	}
}
