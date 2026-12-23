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
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using OpenRA.FileSystem;
using OpenRA.Mods.Cnc.FileFormats;
using OpenRA.Primitives;
using FS = OpenRA.FileSystem.FileSystem;

namespace OpenRA.Mods.Cnc.FileSystem
{
	public class MixLoader : IPackageLoader
	{
		public sealed class MixFile : IReadOnlyPackage
		{
			public string Name { get; }
			public IEnumerable<string> Contents => index.Keys;

			readonly Dictionary<string, PackageEntry> index;
			readonly Dictionary<uint, PackageEntry> entriesByHash;
			readonly bool isCncMix;
			readonly long dataStart;
			readonly Stream s;

			public MixFile(Stream s, string filename, string[] globalFilenames)
			{
				Name = filename;
				this.s = s;

				try
				{
					// Detect format type
					isCncMix = s.ReadUInt16() != 0;

					// The C&C mix format doesn't contain any flags or encryption
					var isEncrypted = false;
					if (!isCncMix)
						isEncrypted = (s.ReadUInt16() & 0x2) != 0;

					List<PackageEntry> entries;
					if (isEncrypted)
						entries = ParseHeader(DecryptHeader(s, 4, out dataStart), 0, out _);
					else
						entries = ParseHeader(s, isCncMix ? 0 : 4, out dataStart);

					entriesByHash = new Dictionary<uint, PackageEntry>(entries.Count);
					foreach (var entry in entries)
					{
						// Ignore corrupt/out-of-bounds decoy entries while keeping valid entries (matching classic YR tolerance)
						if (dataStart + entry.Offset < 0 || dataStart + entry.Offset + entry.Length > s.Length)
							continue;

						entriesByHash[entry.Hash] = entry;
					}

					index = ParseIndex(entriesByHash, globalFilenames);
				}
				catch (Exception)
				{
					Dispose();
					throw;
				}
			}

			Dictionary<string, PackageEntry> ParseIndex(Dictionary<uint, PackageEntry> entries, string[] globalFilenames)
			{
				var classicIndex = new Dictionary<string, PackageEntry>();
				var crcIndex = new Dictionary<string, PackageEntry>();
				var allPossibleFilenames = new HashSet<string>(globalFilenames);

				// Try and find a local mix database
				var dbNameClassic = PackageEntry.HashFilename("local mix database.dat", PackageHashType.Classic);
				var dbNameCRC = PackageEntry.HashFilename("local mix database.dat", PackageHashType.CRC32);
				foreach (var kv in entries)
				{
					if (kv.Key == dbNameClassic || kv.Key == dbNameCRC)
					{
						try
						{
							using (var content = GetContent(kv.Value))
							{
								var db = new XccLocalDatabase(content);
								allPossibleFilenames.EnsureCapacity(allPossibleFilenames.Count + db.Entries.Length);
								allPossibleFilenames.UnionWith(db.Entries);
							}
						}
						catch (Exception ex)
						{
							Log.Write("debug", $"{Name}: ignoring malformed local mix database ({ex.Message}); falling back to direct hash lookup.");
						}

						break;
					}
				}

				foreach (var filename in allPossibleFilenames)
				{
					var classicHash = PackageEntry.HashFilename(filename, PackageHashType.Classic);
					var crcHash = PackageEntry.HashFilename(filename, PackageHashType.CRC32);

					if (entries.TryGetValue(classicHash, out var e))
						classicIndex.Add(filename, e);

					if (entries.TryGetValue(crcHash, out e))
						crcIndex.Add(filename, e);
				}

				var bestIndex = crcIndex.Count > classicIndex.Count ? crcIndex : classicIndex;

				var unknown = entries.Count - bestIndex.Count;
				if (unknown > 0)
					Log.Write("debug", $"{Name}: failed to resolve filenames for {unknown} unknown hashes");

				return bestIndex;
			}

			static List<PackageEntry> ParseHeader(Stream s, long offset, out long headerEnd)
			{
				s.Seek(offset, SeekOrigin.Begin);
				var numFiles = s.ReadUInt16();
				/*uint dataSize = */s.ReadUInt32();

				var items = new List<PackageEntry>();
				for (var i = 0; i < numFiles; i++)
					items.Add(new PackageEntry(s));

				headerEnd = offset + 6 + numFiles * PackageEntry.Size;
				return items;
			}

			static MemoryStream DecryptHeader(Stream s, long offset, out long headerEnd)
			{
				s.Seek(offset, SeekOrigin.Begin);

				// Decrypt blowfish key
				var keyblock = s.ReadBytes(80);
				var blowfishKey = new BlowfishKeyProvider().DecryptKey(keyblock);
				var fish = new Blowfish(blowfishKey);

				// Decrypt first block to work out the header length
				var ms = Decrypt(ReadBlocks(s, offset + 80, 1), fish);
				var numFiles = ms.ReadUInt16();

				// Decrypt the full header - round bytes up to a full block
				var blockCount = (13 + numFiles * PackageEntry.Size) / 8;
				headerEnd = offset + 80 + blockCount * 8;

				return Decrypt(ReadBlocks(s, offset + 80, blockCount), fish);
			}

			static MemoryStream Decrypt(uint[] h, Blowfish fish)
			{
				var decrypted = fish.Decrypt(h);

				var ms = new MemoryStream(decrypted.Length * 4);
				var writer = new BinaryWriter(ms);
				foreach (var t in decrypted)
					writer.Write(t);
				writer.Flush();

				ms.Seek(0, SeekOrigin.Begin);
				return ms;
			}

			static uint[] ReadBlocks(Stream s, long offset, int count)
			{
				if (offset < 0)
					throw new ArgumentOutOfRangeException(nameof(offset), "Non-negative number required.");

				if (count < 0)
					throw new ArgumentOutOfRangeException(nameof(count), "Non-negative number required.");

				if (offset + count * 2 > s.Length)
					throw new ArgumentException($"Bytes to read {count * 2} and offset {offset} greater than stream length {s.Length}.");

				s.Seek(offset, SeekOrigin.Begin);

				// A block is a single encryption unit (represented as two 32-bit integers)
				var ret = new uint[2 * count];
				for (var i = 0; i < ret.Length; i++)
					ret[i] = s.ReadUInt32();

				return ret;
			}

			public Stream GetContent(PackageEntry entry)
			{
				return SegmentStream.CreateWithoutOwningStream(s, dataStart + entry.Offset, (int)entry.Length);
			}

			bool TryResolveEntry(string filename, out PackageEntry entry)
			{
				if (string.IsNullOrEmpty(filename))
				{
					entry = default;
					return false;
				}

				if (index.TryGetValue(filename, out entry))
					return true;

				// On-demand Westwood hash lookup (matches classic YR MixFileClass::Offset — works even on stripped/protected mod MIX files!)
				if (entriesByHash != null && entriesByHash.Count > 0)
				{
					// Reject paths with directory separators or explicit mount syntax from MIX hash probing
					if (filename.IndexOf('/') >= 0 || filename.IndexOf('\\') >= 0 || filename.IndexOf('|') >= 0)
						return false;

					if (!isCncMix)
					{
						var crcHash = PackageEntry.HashFilename(filename, PackageHashType.CRC32);
						if (entriesByHash.TryGetValue(crcHash, out entry))
							return true;
					}

					var classicHash = PackageEntry.HashFilename(filename, PackageHashType.Classic);
					if (entriesByHash.TryGetValue(classicHash, out entry))
						return true;
				}

				return false;
			}

			public Stream GetStream(string filename)
			{
				if (!TryResolveEntry(filename, out var e))
					return null;

				return GetContent(e);
			}

			public IReadOnlyDictionary<string, PackageEntry> Index
			{
				get
				{
					var absoluteIndex = index.ToDictionary(e => e.Key, e => new PackageEntry(e.Value.Hash, (uint)(e.Value.Offset + dataStart), e.Value.Length));
					return new ReadOnlyDictionary<string, PackageEntry>(absoluteIndex);
				}
			}

			public bool Contains(string filename)
			{
				return TryResolveEntry(filename, out _);
			}

			public IReadOnlyPackage OpenPackage(string filename, FS context)
			{
				var childStream = GetStream(filename);
				if (childStream == null)
					return null;

				if (context.TryParsePackage(childStream, filename, out var package))
					return package;

				childStream.Dispose();
				return null;
			}

			/// <summary>
			/// Discovers embedded Westwood audio index/bag pairs (.idx with "GABA" v2 header + matching .bag stream)
			/// even when the MIX lacks a local mix database or uses custom/numbered archive names (e.g. audiomo*.bag/idx).
			/// Also inspects embedded unencrypted sub-MIX archives that carry audio.bag/audio.idx pairs.
			/// </summary>
			public List<(Stream BagStream, Stream IdxStream, string DebugName)> FindEmbeddedAudioBags(int depth = 0)
			{
				var results = new List<(Stream, Stream, string)>();
				if (entriesByHash == null || entriesByHash.Count == 0 || depth > 1)
					return results;

				var matchedBags = new HashSet<uint>();
				var hdr = new byte[12];
				var entryBuf = new byte[36];

				foreach (var kv in entriesByHash)
				{
					var e = kv.Value;
					// 1. Direct Westwood .idx check ("GABA" magic, version 2, exact length == 12 + count * 36)
					if (e.Length >= 48 && e.Length <= 8 * 1024 * 1024 && (e.Length - 12) % 36 == 0)
					{
						s.Seek(dataStart + e.Offset, SeekOrigin.Begin);
						if (s.Read(hdr, 0, 12) == 12
							&& hdr[0] == (byte)'G' && hdr[1] == (byte)'A' && hdr[2] == (byte)'B' && hdr[3] == (byte)'A'
							&& BitConverter.ToInt32(hdr, 4) == 2)
						{
							var count = BitConverter.ToInt32(hdr, 8);
							if (count > 0 && 12L + count * 36L == e.Length)
							{
								long maxEnd = 0;
								for (var i = 0; i < count; i++)
								{
									if (s.Read(entryBuf, 0, 36) != 36)
										break;
									var sampleOff = BitConverter.ToUInt32(entryBuf, 16);
									var sampleLen = BitConverter.ToUInt32(entryBuf, 20);
									var end = (long)sampleOff + sampleLen;
									if (end > maxEnd)
										maxEnd = end;
								}

								if (maxEnd > 0)
								{
									PackageEntry bestBag = null;
									long bestDiff = long.MaxValue;
									foreach (var cand in entriesByHash.Values)
									{
										if (cand.Hash == e.Hash || matchedBags.Contains(cand.Hash))
											continue;
										if (cand.Length >= maxEnd && cand.Length - maxEnd <= 4096)
										{
											var diff = cand.Length - maxEnd;
											if (diff < bestDiff)
											{
												bestDiff = diff;
												bestBag = cand;
											}
										}
									}

									if (bestBag != null)
									{
										matchedBags.Add(bestBag.Hash);
										results.Add((GetContent(bestBag), GetContent(e), $"embedded-bag[{count} sounds]"));
									}
								}
							}
						}
					}
					// 2. Unencrypted nested .mix check (e.g. audiomo.mix / audiomd.mix with unknown hash containing audio.bag + audio.idx)
					else if (depth == 0 && e.Length >= 65536)
					{
						s.Seek(dataStart + e.Offset, SeekOrigin.Begin);
						if (s.Read(hdr, 0, 10) == 10 && hdr[0] == 0 && hdr[1] == 0 && (hdr[2] & 0x2) == 0 && hdr[3] == 0)
						{
							var subCount = BitConverter.ToUInt16(hdr, 4);
							var subDataSize = BitConverter.ToUInt32(hdr, 6);
							var expectedSize = 10L + subCount * 12L + subDataSize;
							if (subCount >= 2 && subCount <= 512 && expectedSize > 0 && expectedSize <= e.Length && e.Length - expectedSize <= 4096)
							{
								try
								{
									var subStream = GetContent(e);
									var subMix = new MixFile(subStream, $"{Name}|submix[0x{e.Hash:X8}]", Array.Empty<string>());
									var subBags = subMix.FindEmbeddedAudioBags(depth + 1);
									if (subBags.Count > 0)
										results.AddRange(subBags);
									else
										subMix.Dispose();
								}
								catch
								{
									// Not a valid sub-MIX; ignore
								}
							}
						}
					}
				}

				return results;
			}

			public void Dispose()
			{
				s.Dispose();
			}
		}

		string[] globalFilenames;

		bool IPackageLoader.TryParsePackage(Stream s, string filename, FS context, out IReadOnlyPackage package)
		{
			if (!filename.EndsWith(".mix", StringComparison.InvariantCultureIgnoreCase))
			{
				package = null;
				return false;
			}

			// Load the global mix database
			if (globalFilenames == null)
				if (context.TryOpen("global mix database.dat", out var mixDatabase))
					using (var db = new XccGlobalDatabase(mixDatabase))
						globalFilenames = db.Entries.ToHashSet().ToArray();

			package = new MixFile(s, filename, globalFilenames ?? Array.Empty<string>());
			return true;
		}
	}
}
