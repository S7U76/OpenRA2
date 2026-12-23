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

namespace OpenRA.Mods.Common.UtilityCommands
{
	public sealed class ModIntegrityCommand : IUtilityCommand
	{
		string IUtilityCommand.Name => "--mod-integrity";

		bool IUtilityCommand.ValidateArguments(string[] args) => args.Length == 1;

		[Desc("Print the multiplayer integrity fingerprint and individual file hashes for comparison between computers.")]
		void IUtilityCommand.Run(Utility utility, string[] args)
		{
			var modData = utility.ModData;
			Console.WriteLine(modData.Integrity.Value.SerializeManifest());
			Console.WriteLine("Rules and weapons (normalized text SHA256):");
			foreach (var file in modData.Manifest.Rules.Concat(modData.Manifest.Weapons).OrderBy(f => f, StringComparer.Ordinal))
			{
				using var stream = modData.DefaultFileSystem.Open(file);
				Console.WriteLine($"{file}: {ModIntegrity.ComputeTextFileHash(stream)}");
			}

			Console.WriteLine("Engine and mod libraries (binary SHA256):");
			var paths = modData.Manifest.Assemblies.Select(a =>
				OpenRA.FileSystem.FileSystem.ResolveAssemblyPath(a, modData.Manifest, modData.InstalledMods))
				.Append(typeof(Game).Assembly.Location)
				.Distinct(StringComparer.OrdinalIgnoreCase)
				.OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase);
			foreach (var path in paths)
			{
				using var stream = File.OpenRead(path);
				Console.WriteLine($"{Path.GetFileName(path)}: {ModIntegrity.ComputeBinaryFileHash(stream)}");
			}
		}
	}
}
