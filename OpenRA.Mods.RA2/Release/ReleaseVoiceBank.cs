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
using OpenRA.Mods.Cnc.FileSystem;
using OpenRA.Mods.Common.Installer;

namespace OpenRA.Mods.RA2
{
	public static class ReleaseVoiceBank
	{
		const string BagName = "audio.bag";
		const string IndexName = "audio.idx";
		const string BagHash = "8917fb579eb9f312b09f626e8b6b085958a36d0aa86b4e7db3f4cfb87016f69f";
		const string IndexHash = "b3be1ac75032d062dce3d7415cb7dbe7ceec0b479bc6450241dee3148b7c12c1";

		static string VoiceDirectory(string support) => Path.Combine(support, "Content", "ra2", "yr-voices");

		public static void Import(string langmd, string support)
		{
			using var outer = new MixLoader.MixFile(File.OpenRead(langmd), "langmd.mix", new[] { "audiomd.mix" });
			using var nested = outer.GetStream("audiomd.mix")
				?? throw new InvalidDataException("The selected langmd.mix does not contain audiomd.mix.");
			using var audio = new MixLoader.MixFile(nested, "audiomd.mix", new[] { BagName, IndexName });
			using var bag = audio.GetStream(BagName);
			using var index = audio.GetStream(IndexName);
			if (!Matches(bag, index))
				throw new InvalidDataException("Use langmd.mix from the matching English Yuri's Revenge installation.");

			Install(bag, index, VoiceDirectory(support));
		}

		public static void MigrateExisting(string support)
		{
			var destination = VoiceDirectory(support);
			if (File.Exists(Path.Combine(destination, BagName)) && File.Exists(Path.Combine(destination, IndexName)))
				return;

			var legacy = Path.Combine(support, "Content", "ra2");
			var bagPath = Path.Combine(legacy, BagName);
			var indexPath = Path.Combine(legacy, IndexName);
			if (!File.Exists(bagPath) || !File.Exists(indexPath))
				return;

			using var bag = File.OpenRead(bagPath);
			using var index = File.OpenRead(indexPath);
			if (Matches(bag, index))
				Install(bag, index, destination);
		}

		static bool Matches(Stream bag, Stream index) =>
			bag != null && index != null && CryptoUtil.SHA256Hash(bag) == BagHash && CryptoUtil.SHA256Hash(index) == IndexHash;

		static void Install(Stream bag, Stream index, string destination)
		{
			var parent = Path.GetDirectoryName(destination);
			Directory.CreateDirectory(parent);
			using var importLock = File.Open(Path.Combine(parent, ".voice-import.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
			var installedBag = Path.Combine(destination, BagName);
			var installedIndex = Path.Combine(destination, IndexName);
			if (File.Exists(installedBag) && File.Exists(installedIndex))
			{
				using var existingBag = File.OpenRead(installedBag);
				using var existingIndex = File.OpenRead(installedIndex);
				if (Matches(existingBag, existingIndex))
					return;
			}

			var staging = destination + "." + Guid.NewGuid().ToString("N");
			Directory.CreateDirectory(staging);
			try
			{
				Copy(bag, Path.Combine(staging, BagName));
				Copy(index, Path.Combine(staging, IndexName));

				// Preserve any incomplete or previously imported pair if the user explicitly reimports.
				var previous = Directory.Exists(destination) ? staging + ".previous" : null;
				if (previous != null)
					Directory.Move(destination, previous);

				try
				{
					Directory.Move(staging, destination);
				}
				catch
				{
					if (previous != null)
						Directory.Move(previous, destination);
					throw;
				}
			}
			finally
			{
				if (Directory.Exists(staging))
					Directory.Delete(staging, true);
			}
		}

		static void Copy(Stream source, string path)
		{
			source.Position = 0;
			using var output = File.Create(path);
			source.CopyTo(output);
		}
	}

	public sealed class ImportRa2VoicesSourceAction : ISourceAction
	{
		public void RunActionOnSource(MiniYaml action, string path, ModData modData, List<string> extracted, Action<string> updateMessage)
		{
			updateMessage("Importing original Yuri's Revenge unit voices...");
			var source = OpenRA.FileSystem.FileSystem.ResolveCaseInsensitivePath(Path.Combine(path, action.Value));
			ReleaseVoiceBank.Import(source, Platform.SupportDir);
		}
	}
}
