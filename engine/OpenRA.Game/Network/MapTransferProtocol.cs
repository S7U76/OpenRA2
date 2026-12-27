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
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using OpenRA.FileSystem;

namespace OpenRA.Network
{
	public static class MapTransferProtocol
	{
		public const int ProtocolVersion = 1;
		public const int MaxCompressedTransferBytes = 10 * 1024 * 1024;
		public const int MaxUncompressedMapBytes = 25 * 1024 * 1024;
		public const int MaxZipEntries = 64;
		public const int ChunkSizeBytes = 8 * 1024;
		public const int ApproxWireBytesPerChunk = 11000;

		public const int MinAckIntervalMs = 25;
		public const int DeferredAckTimeoutMs = 50;
		public const int InfoTimeoutMs = 5000;
		public const int DownloadStallTimeoutMs = 15000;

		public const string ReadyOrder = "MapTransferReady";
		public const string InfoOrder = "MapTransferInfo";
		public const string UnavailableOrder = "MapTransferUnavailable";
		public const string StartOrder = "MapTransferStart";
		public const string ChunkOrder = "MapTransferChunk";
		public const string AbortOrder = "MapTransferAbort";

		public const string InfoCommand = "map_info";
		public const string DownloadCommand = "map_download";
		public const string AckCommand = "map_ack";
		public const string CancelCommand = "map_cancel";

		public const string CompressionNone = "none";
		public const string CompressionGZip = "gzip";

		static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

		public static bool IsServerTransferOrderName(string orderString)
		{
			return orderString == ReadyOrder
				|| orderString == InfoOrder
				|| orderString == UnavailableOrder
				|| orderString == StartOrder
				|| orderString == ChunkOrder
				|| orderString == AbortOrder;
		}

		public static bool IsClientTransferCommand(string command)
		{
			if (string.IsNullOrEmpty(command))
				return false;

			return command == CancelCommand
				|| command.StartsWith(InfoCommand + " ", StringComparison.Ordinal)
				|| command.StartsWith(DownloadCommand + " ", StringComparison.Ordinal)
				|| command.StartsWith(AckCommand + " ", StringComparison.Ordinal);
		}

		public static bool ShouldExcludeFromReplay(Order order)
		{
			if (order == null)
				return false;

			if (IsServerTransferOrderName(order.OrderString))
				return true;

			if (order.OrderString == "Command" && IsClientTransferCommand(order.TargetString))
				return true;

			return false;
		}

		public static bool PacketContainsTransferOrder(OrderPacket packet)
		{
			if (packet == null)
				return false;

			foreach (var o in packet.GetOrders(null))
				if (ShouldExcludeFromReplay(o))
					return true;

			return false;
		}

		public static bool IsExtensionAllowed(string extension, IEnumerable<string> supportedPackageFormats)
		{
			if (string.IsNullOrEmpty(extension))
				return false;

			if (extension.Equals(".oramap", StringComparison.OrdinalIgnoreCase))
				return true;

			if (supportedPackageFormats == null)
				return false;

			if (extension.Equals(".mpr", StringComparison.OrdinalIgnoreCase))
				return supportedPackageFormats.Any(f => f.Equals("Mpr", StringComparison.OrdinalIgnoreCase));

			if (extension.Equals(".yrm", StringComparison.OrdinalIgnoreCase))
				return supportedPackageFormats.Any(f => f.Equals("Yrm", StringComparison.OrdinalIgnoreCase));

			return false;
		}

		public static string ComputeSha256Hex(byte[] data)
		{
			var hash = SHA256.HashData(data);
			return Convert.ToHexString(hash).ToLowerInvariant();
		}

		public static string FormatChunkMessage(string uid, int chunkIndex, int ackEveryChunks, byte[] payload, int offset, int count)
		{
			var base64 = Convert.ToBase64String(payload, offset, count);
			return $"{uid}|{chunkIndex.ToString(CultureInfo.InvariantCulture)}|{ackEveryChunks.ToString(CultureInfo.InvariantCulture)}|{base64}";
		}

		public static bool TryParseChunkMessage(string targetString, out string uid, out int chunkIndex, out int ackEveryChunks, out byte[] data)
		{
			uid = null;
			chunkIndex = -1;
			ackEveryChunks = 1;
			data = null;

			if (string.IsNullOrEmpty(targetString))
				return false;

			var p1 = targetString.IndexOf('|');
			if (p1 <= 0)
				return false;

			var p2 = targetString.IndexOf('|', p1 + 1);
			if (p2 <= p1 + 1)
				return false;

			var p3 = targetString.IndexOf('|', p2 + 1);
			if (p3 <= p2 + 1)
				return false;

			uid = targetString[..p1];
			if (!int.TryParse(targetString.AsSpan(p1 + 1, p2 - p1 - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out chunkIndex) || chunkIndex < 0)
				return false;

			if (!int.TryParse(targetString.AsSpan(p2 + 1, p3 - p2 - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out ackEveryChunks) || ackEveryChunks < 1)
				return false;

			try
			{
				data = Convert.FromBase64String(targetString[(p3 + 1)..]);
				return true;
			}
			catch (FormatException)
			{
				return false;
			}
		}

		public static string BuildSafeFileName(string title, string uid, string extension)
		{
			var sb = new StringBuilder();
			if (!string.IsNullOrWhiteSpace(title))
			{
				foreach (var ch in title.Trim())
				{
					if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9') || ch == '-' || ch == '_')
						sb.Append(ch);
					else if (char.IsWhiteSpace(ch))
						sb.Append('_');

					if (sb.Length >= 48)
						break;
				}
			}

			var cleanTitle = sb.ToString().Trim('_', '-');
			if (string.IsNullOrEmpty(cleanTitle))
				cleanTitle = "map";

			var shortUid = new string((uid ?? "").Where(char.IsLetterOrDigit).Take(8).ToArray());
			if (string.IsNullOrEmpty(shortUid))
				shortUid = "00000000";

			var normalizedExt = extension.ToLowerInvariant();
			return $"{cleanTitle}-{shortUid}{normalizedExt}";
		}

		public static IReadWritePackage ResolveUserMapFolder(MapCache mapCache, string modId)
		{
			if (mapCache == null)
				return null;

			var userFolders = mapCache.MapLocations
				.Where(kv => kv.Value == MapClassification.User)
				.Select(kv => kv.Key)
				.OfType<IReadWritePackage>()
				.ToList();

			if (userFolders.Count == 0)
				return null;

			if (!string.IsNullOrEmpty(modId))
			{
				var expectedSuffix = $"/maps/{modId}".ToLowerInvariant();
				var exact = userFolders.FirstOrDefault(p =>
				{
					var normalized = (p.Name ?? "").Replace('\\', '/').TrimEnd('/').ToLowerInvariant();
					return normalized.EndsWith(expectedSuffix, StringComparison.Ordinal);
				});

				if (exact != null)
					return exact;
			}

			return userFolders[^1];
		}

		public static string FormatByteSize(long bytes)
		{
			if (bytes >= 1024 * 1024)
				return $"{bytes / (1024.0 * 1024.0):0.0} MB";

			var kb = Math.Max(1, (bytes + 1023) / 1024);
			return $"{kb} KB";
		}

		public static bool HasValidPngSignature(byte[] bytes)
		{
			if (bytes == null || bytes.Length < PngSignature.Length)
				return false;

			for (var i = 0; i < PngSignature.Length; i++)
				if (bytes[i] != PngSignature[i])
					return false;

			return true;
		}
	}

	public sealed class MapTransferInfoPayload
	{
		public string Uid;
		public string Title;
		public string Author;
		public string[] Categories = Array.Empty<string>();
		public int Players;
		public string TileSet;
		public string Extension;
		public int TransferBytes;
		public int UncompressedBytes;
		public bool UnsafeCustomRules;

		public string Serialize()
		{
			return FieldSaver.Save(this).Nodes.WriteToString();
		}

		public static MapTransferInfoPayload Deserialize(string data)
		{
			var yaml = new MiniYaml("", MiniYaml.FromString(data));
			return FieldLoader.Load<MapTransferInfoPayload>(yaml);
		}
	}

	public sealed class MapTransferStartPayload
	{
		public string Uid;
		public string Extension;
		public string Compression;
		public int TransferBytes;
		public int UncompressedBytes;
		public int TotalChunks;
		public int ChunkSize;
		public string Sha256;
		public string Title;

		public string Serialize()
		{
			return FieldSaver.Save(this).Nodes.WriteToString();
		}

		public static MapTransferStartPayload Deserialize(string data)
		{
			var yaml = new MiniYaml("", MiniYaml.FromString(data));
			return FieldLoader.Load<MapTransferStartPayload>(yaml);
		}
	}

	public sealed class PackagedMapTransfer
	{
		public string Uid { get; }
		public string Title { get; }
		public string Author { get; }
		public string[] Categories { get; }
		public int Players { get; }
		public string TileSet { get; }
		public string Extension { get; }
		public string Compression { get; }
		public byte[] PayloadBytes { get; }
		public int UncompressedBytes { get; }
		public string Sha256 { get; }
		public int TotalChunks { get; }
		public bool UnsafeCustomRules { get; }

		public PackagedMapTransfer(
			string uid,
			string title,
			string author,
			string[] categories,
			int players,
			string tileSet,
			string extension,
			string compression,
			byte[] payloadBytes,
			int uncompressedBytes,
			string sha256,
			bool unsafeCustomRules)
		{
			Uid = uid;
			Title = title;
			Author = author;
			Categories = categories ?? Array.Empty<string>();
			Players = players;
			TileSet = tileSet;
			Extension = extension;
			Compression = compression;
			PayloadBytes = payloadBytes;
			UncompressedBytes = uncompressedBytes;
			Sha256 = sha256;
			TotalChunks = (payloadBytes.Length + MapTransferProtocol.ChunkSizeBytes - 1) / MapTransferProtocol.ChunkSizeBytes;
			UnsafeCustomRules = unsafeCustomRules;
		}
	}

	public static class MapTransferPackager
	{
		public static bool TryPackageMap(
			MapPreview map,
			IEnumerable<string> supportedPackageFormats,
			bool unsafeCustomRules,
			out PackagedMapTransfer packaged,
			out string error)
		{
			packaged = null;
			error = null;

			if (map == null || map.Status != MapStatus.Available || map.Package == null)
			{
				error = "Map is not locally available on the server.";
				return false;
			}

			var packageName = map.Package.Name;
			if (string.IsNullOrEmpty(packageName))
			{
				error = "Map package path is unavailable.";
				return false;
			}

			try
			{
				byte[] payloadBytes;
				int uncompressedBytes;
				string extension;
				string compression;

				if (packageName.EndsWith(".mpr", StringComparison.OrdinalIgnoreCase)
					|| packageName.EndsWith(".yrm", StringComparison.OrdinalIgnoreCase))
				{
					extension = Path.GetExtension(packageName).ToLowerInvariant();
					if (!MapTransferProtocol.IsExtensionAllowed(extension, supportedPackageFormats))
					{
						error = $"Map format '{extension}' is not enabled for this mod.";
						return false;
					}

					if (!File.Exists(packageName))
					{
						error = "Map source file was not found on disk.";
						return false;
					}

					var fileInfo = new FileInfo(packageName);
					if (fileInfo.Length <= 0 || fileInfo.Length > MapTransferProtocol.MaxUncompressedMapBytes)
					{
						error = "Map exceeds the maximum allowed uncompressed size.";
						return false;
					}

					var rawBytes = File.ReadAllBytes(packageName);
					uncompressedBytes = rawBytes.Length;
					payloadBytes = CompressGZip(rawBytes);
					compression = MapTransferProtocol.CompressionGZip;

					if (payloadBytes.Length > MapTransferProtocol.MaxCompressedTransferBytes)
					{
						error = "Compressed map exceeds the maximum allowed transfer size.";
						return false;
					}
				}
				else if (map.Package is Folder || Directory.Exists(packageName))
				{
					extension = ".oramap";
					compression = MapTransferProtocol.CompressionNone;

					if (!TryPackFolderAsOramap(packageName, out payloadBytes, out uncompressedBytes, out error))
						return false;
				}
				else if (File.Exists(packageName))
				{
					extension = ".oramap";
					compression = MapTransferProtocol.CompressionNone;

					var fileInfo = new FileInfo(packageName);
					if (fileInfo.Length <= 0 || fileInfo.Length > MapTransferProtocol.MaxCompressedTransferBytes)
					{
						error = "Map archive exceeds the maximum allowed transfer size.";
						return false;
					}

					payloadBytes = File.ReadAllBytes(packageName);
					if (!TryValidateOramapArchive(payloadBytes, out uncompressedBytes, out error))
						return false;
				}
				else
				{
					error = "Unsupported map package source.";
					return false;
				}

				if (payloadBytes.Length == 0 || payloadBytes.Length > MapTransferProtocol.MaxCompressedTransferBytes)
				{
					error = "Transfer payload exceeds maximum size limit.";
					return false;
				}

				var sha256 = MapTransferProtocol.ComputeSha256Hex(payloadBytes);
				packaged = new PackagedMapTransfer(
					map.Uid,
					map.Title,
					map.Author,
					map.Categories,
					map.PlayerCount,
					map.TileSet,
					extension,
					compression,
					payloadBytes,
					uncompressedBytes,
					sha256,
					unsafeCustomRules);

				return true;
			}
			catch (Exception ex)
			{
				error = ex.Message;
				return false;
			}
		}

		public static bool TryPackFolderAsOramap(string folderPath, out byte[] zipBytes, out int totalUncompressedBytes, out string error)
		{
			zipBytes = null;
			totalUncompressedBytes = 0;
			error = null;

			if (string.IsNullOrEmpty(folderPath) || !Directory.Exists(folderPath))
			{
				error = "Map folder does not exist.";
				return false;
			}

			if (Directory.GetDirectories(folderPath).Length > 0)
			{
				error = "Map folder contains unsupported subdirectories.";
				return false;
			}

			// Preserve Folder.Contents StringComparer.Ordinal ordering so Map.ComputeUID matches identically.
			var files = Directory.GetFiles(folderPath, "*", SearchOption.TopDirectoryOnly)
				.Select(Path.GetFileName)
				.OrderBy(f => f, StringComparer.Ordinal)
				.ToList();

			if (files.Count == 0 || files.Count > MapTransferProtocol.MaxZipEntries)
			{
				error = "Map folder entry count is invalid.";
				return false;
			}

			using (var ms = new MemoryStream())
			{
				using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
				{
					foreach (var file in files)
					{
						var fullPath = Path.Combine(folderPath, file);
						var fileInfo = new FileInfo(fullPath);
						if (fileInfo.Length > MapTransferProtocol.MaxUncompressedMapBytes
							|| totalUncompressedBytes + fileInfo.Length > MapTransferProtocol.MaxUncompressedMapBytes)
						{
							error = "Map exceeds maximum uncompressed size limit.";
							return false;
						}

						var data = File.ReadAllBytes(fullPath);
						totalUncompressedBytes += data.Length;

						var entry = archive.CreateEntry(file, CompressionLevel.Optimal);
						using (var es = entry.Open())
							es.Write(data, 0, data.Length);
					}
				}

				zipBytes = ms.ToArray();
			}

			if (zipBytes.Length > MapTransferProtocol.MaxCompressedTransferBytes)
			{
				zipBytes = null;
				error = "Compressed map exceeds maximum transfer size limit.";
				return false;
			}

			if (!TryValidateOramapArchive(zipBytes, out totalUncompressedBytes, out error))
			{
				zipBytes = null;
				return false;
			}

			return true;
		}

		public static bool TryUnpackAndValidatePayload(
			byte[] transferBytes,
			string extension,
			string compression,
			string expectedSha256,
			IEnumerable<string> supportedPackageFormats,
			out byte[] finalFileBytes,
			out string error)
		{
			finalFileBytes = null;
			error = null;

			if (transferBytes == null || transferBytes.Length == 0 || transferBytes.Length > MapTransferProtocol.MaxCompressedTransferBytes)
			{
				error = "Transfer payload size is invalid.";
				return false;
			}

			if (!MapTransferProtocol.IsExtensionAllowed(extension, supportedPackageFormats))
			{
				error = $"Extension '{extension}' is not allowed.";
				return false;
			}

			var actualSha = MapTransferProtocol.ComputeSha256Hex(transferBytes);
			if (string.IsNullOrEmpty(expectedSha256) || !actualSha.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
			{
				error = "Map transfer checksum mismatch.";
				return false;
			}

			if (extension.Equals(".oramap", StringComparison.OrdinalIgnoreCase))
			{
				if (!string.Equals(compression, MapTransferProtocol.CompressionNone, StringComparison.OrdinalIgnoreCase))
				{
					error = "Unexpected compression mode for .oramap archive.";
					return false;
				}

				if (!TryValidateOramapArchive(transferBytes, out _, out error))
					return false;

				finalFileBytes = transferBytes;
				return true;
			}

			if (string.Equals(compression, MapTransferProtocol.CompressionGZip, StringComparison.OrdinalIgnoreCase))
			{
				if (!TryDecompressGZipBounded(transferBytes, MapTransferProtocol.MaxUncompressedMapBytes, out finalFileBytes, out error))
					return false;

				return true;
			}

			if (string.Equals(compression, MapTransferProtocol.CompressionNone, StringComparison.OrdinalIgnoreCase))
			{
				if (transferBytes.Length > MapTransferProtocol.MaxUncompressedMapBytes)
				{
					error = "Map exceeds maximum uncompressed size.";
					return false;
				}

				finalFileBytes = transferBytes;
				return true;
			}

			error = "Unsupported compression mode.";
			return false;
		}

		public static bool TryValidateOramapArchive(byte[] zipBytes, out int totalUncompressedBytes, out string error)
		{
			totalUncompressedBytes = 0;
			error = null;

			if (zipBytes == null || zipBytes.Length == 0 || zipBytes.Length > MapTransferProtocol.MaxCompressedTransferBytes)
			{
				error = "Map archive size is invalid.";
				return false;
			}

			try
			{
				using var ms = new MemoryStream(zipBytes, writable: false);
				using var archive = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);

				if (archive.Entries.Count == 0 || archive.Entries.Count > MapTransferProtocol.MaxZipEntries)
				{
					error = "Map archive entry count is outside allowed bounds.";
					return false;
				}

				var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				var entriesByName = new Dictionary<string, byte[]>(StringComparer.Ordinal);
				var totalBytes = 0L;

				foreach (var entry in archive.Entries)
				{
					var name = entry.FullName;
					if (string.IsNullOrEmpty(name)
						|| name.Contains('/')
						|| name.Contains('\\')
						|| name.Contains("..", StringComparison.Ordinal)
						|| Path.IsPathRooted(name))
					{
						error = $"Invalid archive entry path '{name}'.";
						return false;
					}

					if (!seenNames.Add(name))
					{
						error = $"Duplicate archive entry '{name}'.";
						return false;
					}

					if (entry.Length < 0 || entry.Length > MapTransferProtocol.MaxUncompressedMapBytes)
					{
						error = $"Archive entry '{name}' exceeds uncompressed size limit.";
						return false;
					}

					if (!TryReadStreamBounded(entry.Open(), MapTransferProtocol.MaxUncompressedMapBytes - totalBytes, out var entryBytes, out error))
						return false;

					totalBytes += entryBytes.Length;
					entriesByName[name] = entryBytes;
				}

				if (!entriesByName.TryGetValue("map.yaml", out var mapYamlBytes) || !entriesByName.ContainsKey("map.bin"))
				{
					error = "Map archive is missing required map.yaml or map.bin.";
					return false;
				}

				if (!TryReadMapFormat(mapYamlBytes, out var mapFormat))
				{
					error = "MapFormat is missing or invalid in map.yaml.";
					return false;
				}

				if (mapFormat < Map.SupportedMapFormat)
				{
					error = $"MapFormat {mapFormat} is not supported.";
					return false;
				}

				foreach (var kv in entriesByName)
				{
					var name = kv.Key;
					if (name.EndsWith(".yaml", StringComparison.Ordinal)
						|| name.EndsWith(".bin", StringComparison.Ordinal)
						|| name.EndsWith(".lua", StringComparison.Ordinal))
					{
						continue;
					}

					if (name == "map.png")
					{
						if (mapFormat < 12)
						{
							error = "map.png is not allowed in MapFormat < 12 transfers because it is not covered by Map.ComputeUID.";
							return false;
						}

						if (!MapTransferProtocol.HasValidPngSignature(kv.Value))
						{
							error = "map.png does not have a valid PNG header.";
							return false;
						}

						continue;
					}

					error = $"File '{name}' is not allowed in direct map transfers.";
					return false;
				}

				totalUncompressedBytes = (int)totalBytes;
				return true;
			}
			catch (InvalidDataException)
			{
				error = "Map archive is corrupted or not a valid ZIP file.";
				return false;
			}
			catch (Exception ex)
			{
				error = ex.Message;
				return false;
			}
		}

		public static bool TryReadMapFormat(byte[] mapYamlBytes, out int format)
		{
			format = 0;
			if (mapYamlBytes == null || mapYamlBytes.Length == 0)
				return false;

			using var ms = new MemoryStream(mapYamlBytes, writable: false);
			using var reader = new StreamReader(ms, Encoding.UTF8);
			string line;
			while ((line = reader.ReadLine()) != null)
			{
				var match = Regex.Match(line, @"^MapFormat:\s*(\d+)\s*$");
				if (match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out format))
					return true;
			}

			return false;
		}

		public static byte[] CompressGZip(byte[] rawBytes)
		{
			using var output = new MemoryStream();
			using (var gz = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
				gz.Write(rawBytes, 0, rawBytes.Length);

			return output.ToArray();
		}

		public static bool TryDecompressGZipBounded(byte[] compressedBytes, int maxBytes, out byte[] decompressed, out string error)
		{
			decompressed = null;
			error = null;

			try
			{
				using var input = new MemoryStream(compressedBytes, writable: false);
				using var gz = new GZipStream(input, CompressionMode.Decompress, leaveOpen: false);
				return TryReadStreamBounded(gz, maxBytes, out decompressed, out error);
			}
			catch (InvalidDataException)
			{
				error = "Compressed map data is corrupted.";
				return false;
			}
			catch (Exception ex)
			{
				error = ex.Message;
				return false;
			}
		}

		static bool TryReadStreamBounded(Stream stream, long maxBytes, out byte[] result, out string error)
		{
			result = null;
			error = null;

			if (maxBytes < 0)
			{
				error = "Map exceeds maximum uncompressed size limit.";
				return false;
			}

			using (stream)
			using (var output = new MemoryStream())
			{
				var buffer = new byte[16384];
				long totalRead = 0;
				while (true)
				{
					var read = stream.Read(buffer, 0, buffer.Length);
					if (read <= 0)
						break;

					totalRead += read;
					if (totalRead > maxBytes)
					{
						error = "Map exceeds maximum uncompressed size limit.";
						return false;
					}

					output.Write(buffer, 0, read);
				}

				result = output.ToArray();
				return true;
			}
		}
	}

	/// <summary>
	/// Simple delivery-rate-based shared upload window controller (simple_rate).
	/// Measures total wire bytes delivered across active transfers and sizes the shared
	/// in-flight window to rate * (minRtt + 200ms) so slow shared links stay under 500ms
	/// queueing delay while fast and high-RTT links scale automatically without jitter collapse.
	/// </summary>
	public sealed class MapTransferRateController
	{
		public const int MinCapChunks = 3;
		public const int MaxCapChunks = 256;
		const double QueueBudgetSec = 0.20;
		const double MinTargetTimeSec = 0.30;
		const double MaxTargetTimeSec = 2.00;
		const double MinRateWindowSec = 0.60;
		const double MinSampleDurationSec = 0.25;

		readonly Queue<(long TimeMs, long CumulativeWireBytes)> deliveredHistory = new();
		long totalDeliveredWireBytes;
		double minRttSec;
		bool hasMinRtt;

		public int SharedCapChunks { get; private set; } = MinCapChunks;
		public double CurrentMinRttSec => hasMinRtt ? minRttSec : 0.10;

		public void Reset(long nowMs, double initialRttSec = 0.10)
		{
			deliveredHistory.Clear();
			totalDeliveredWireBytes = 0;
			SharedCapChunks = MinCapChunks;
			hasMinRtt = initialRttSec > 0;
			minRttSec = hasMinRtt ? Math.Clamp(initialRttSec, 0.005, 1.80) : 0.10;
			deliveredHistory.Enqueue((nowMs, 0));
		}

		public void SeedLobbyPingMs(int recentPingMs)
		{
			if (recentPingMs <= 0)
				return;

			var rttSec = Math.Clamp(recentPingMs / 1000.0, 0.005, 1.80);
			if (!hasMinRtt || rttSec < minRttSec)
			{
				minRttSec = rttSec;
				hasMinRtt = true;
			}
		}

		public void RecordAck(long nowMs, int newlyAckedChunks, double sampleRttSec)
		{
			if (newlyAckedChunks <= 0)
				return;

			if (deliveredHistory.Count == 0)
				deliveredHistory.Enqueue((nowMs, 0));

			if (sampleRttSec > 0)
			{
				var clampedRtt = Math.Clamp(sampleRttSec, 0.005, 1.80);
				if (!hasMinRtt || clampedRtt < minRttSec)
				{
					minRttSec = clampedRtt;
					hasMinRtt = true;
				}
			}

			totalDeliveredWireBytes += (long)newlyAckedChunks * MapTransferProtocol.ApproxWireBytesPerChunk;
			deliveredHistory.Enqueue((nowMs, totalDeliveredWireBytes));

			var rtprop = CurrentMinRttSec;
			var windowMs = (long)(Math.Max(MinRateWindowSec, rtprop * 1.5) * 1000.0);
			while (deliveredHistory.Count > 2)
			{
				var first = deliveredHistory.Peek();
				if (nowMs - first.TimeMs > windowMs)
					deliveredHistory.Dequeue();
				else
					break;
			}

			var oldest = deliveredHistory.Peek();
			var dtSec = (nowMs - oldest.TimeMs) / 1000.0;
			var minDtSec = Math.Max(MinSampleDurationSec, rtprop * 0.5);
			if (dtSec < minDtSec)
				return;

			var rateWirePerSec = (totalDeliveredWireBytes - oldest.CumulativeWireBytes) / dtSec;
			var targetTimeSec = Math.Clamp(rtprop + QueueBudgetSec, MinTargetTimeSec, MaxTargetTimeSec);
			var targetChunks = (int)Math.Ceiling((rateWirePerSec * targetTimeSec) / MapTransferProtocol.ApproxWireBytesPerChunk);
			SharedCapChunks = Math.Clamp(targetChunks, MinCapChunks, MaxCapChunks);
		}

		public int PerGuestCapChunks(int activeGuestCount)
		{
			var count = Math.Max(1, activeGuestCount);
			return Math.Max(1, (SharedCapChunks + count - 1) / count);
		}

		public int AckEveryChunks(int activeGuestCount)
		{
			return Math.Clamp(PerGuestCapChunks(activeGuestCount) / 2, 1, 48);
		}
	}
}
