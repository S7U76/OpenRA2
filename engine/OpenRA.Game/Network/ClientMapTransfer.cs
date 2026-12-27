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
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OpenRA.FileSystem;

namespace OpenRA.Network
{
	public sealed class ClientMapTransfer : IDisposable
	{
		readonly OrderManager orderManager;

		string pendingInfoUid;
		long pendingInfoSentMs;
		Action pendingInfoFallback;

		string activeUid;
		MapTransferStartPayload startInfo;
		byte[] transferBuffer;
		bool[] receivedChunkFlags;
		int receivedChunks;
		int receivedBytes;
		int contiguousChunkIndex;
		int chunksSinceAck;
		int lastAckEvery = 1;
		long lastAckSentMs;
		long firstUnackedChunkMs;
		long lastActivityMs;
		bool installing;
		Action activeOnSuccess;
		CancellationTokenSource installCts;
		bool disposed;

		public bool ServerSupportsDirectTransfer { get; private set; }
		public bool IsDownloading => activeUid != null;
		public string ActiveDownloadUid => activeUid;

		public ClientMapTransfer(OrderManager orderManager)
		{
			this.orderManager = orderManager;
		}

		public void OnServerReady()
		{
			ServerSupportsDirectTransfer = true;
		}

		public void QueryMapInfo(MapPreview map, Action fallbackToRepository)
		{
			if (disposed || map == null || string.IsNullOrEmpty(map.Uid))
				return;

			if (!ServerSupportsDirectTransfer)
			{
				fallbackToRepository?.Invoke();
				return;
			}

			if (pendingInfoUid == map.Uid)
				return;

			pendingInfoUid = map.Uid;
			pendingInfoSentMs = Game.RunTime;
			pendingInfoFallback = fallbackToRepository;

			map.SetDirectDownloadSearching();
			orderManager.IssueOrder(Order.Command($"{MapTransferProtocol.InfoCommand} {map.Uid}"));
		}

		public void HandleInfo(string data)
		{
			if (disposed || string.IsNullOrEmpty(data) || Game.ModData == null)
				return;

			MapTransferInfoPayload info;
			try
			{
				info = MapTransferInfoPayload.Deserialize(data);
			}
			catch (Exception ex)
			{
				Log.Write("debug", $"[MapTransfer] Failed to parse MapTransferInfo: {ex.Message}");
				return;
			}

			if (info == null || string.IsNullOrEmpty(info.Uid))
				return;

			var isPending = pendingInfoUid == info.Uid;
			if (!isPending && orderManager.LobbyInfo.GlobalSettings.Map != info.Uid)
				return;

			var fallback = isPending ? pendingInfoFallback : null;
			if (isPending)
				ClearPendingInfo();

			if (info.TransferBytes <= 0
				|| info.TransferBytes > MapTransferProtocol.MaxCompressedTransferBytes
				|| info.UncompressedBytes <= 0
				|| info.UncompressedBytes > MapTransferProtocol.MaxUncompressedMapBytes
				|| !MapTransferProtocol.IsExtensionAllowed(info.Extension, Game.ModData.Manifest.PackageFormats))
			{
				Log.Write("debug", $"[MapTransfer] Rejected MapTransferInfo for '{info.Uid}': invalid size or extension '{info.Extension}'.");
				fallback?.Invoke();
				return;
			}

			var preview = Game.ModData.MapCache[info.Uid];
			if (preview.Status == MapStatus.Available)
				return;

			preview.UpdateDirectDownloadInfo(info);
		}

		public void HandleUnavailable(string data)
		{
			if (disposed)
				return;

			var sep = data?.IndexOf('|') ?? -1;
			var uid = sep > 0 ? data[..sep] : data;
			var reason = sep > 0 && sep + 1 < data.Length ? data[(sep + 1)..] : "Unavailable";

			if (!string.IsNullOrEmpty(uid) && pendingInfoUid == uid)
			{
				var fallback = pendingInfoFallback;
				ClearPendingInfo();
				Log.Write("debug", $"[MapTransfer] Server reported map '{uid}' unavailable ({reason}); falling back to repository.");

				if (fallback != null)
					fallback();
				else if (Game.ModData != null)
					Game.ModData.MapCache[uid].ResetDirectDownloadToUnavailable();
			}

			if (!string.IsNullOrEmpty(uid) && activeUid == uid)
			{
				Log.Write("debug", $"[MapTransfer] Active download '{uid}' unavailable: {reason}");
				FailActiveDownload(reason);
			}
		}

		public bool StartDownload(MapPreview map, Action onSuccess)
		{
			if (disposed || map == null || string.IsNullOrEmpty(map.Uid) || !ServerSupportsDirectTransfer || !map.DirectDownloadAvailable)
				return false;

			if (activeUid != null)
				CancelDownload(sendCancelCommand: true);

			activeUid = map.Uid;
			startInfo = null;
			transferBuffer = null;
			receivedChunkFlags = null;
			receivedChunks = 0;
			receivedBytes = 0;
			contiguousChunkIndex = -1;
			chunksSinceAck = 0;
			lastAckEvery = 1;
			lastAckSentMs = 0;
			firstUnackedChunkMs = 0;
			lastActivityMs = Game.RunTime;
			installing = false;
			activeOnSuccess = onSuccess;

			map.SetDirectDownloadProgress(map.DownloadBytes, 0);
			orderManager.IssueOrder(Order.Command($"{MapTransferProtocol.DownloadCommand} {map.Uid}"));
			return true;
		}

		public void HandleStart(string data)
		{
			if (disposed || string.IsNullOrEmpty(data) || activeUid == null || Game.ModData == null)
				return;

			MapTransferStartPayload start;
			try
			{
				start = MapTransferStartPayload.Deserialize(data);
			}
			catch (Exception ex)
			{
				Log.Write("debug", $"[MapTransfer] Failed to parse MapTransferStart: {ex.Message}");
				FailActiveDownload("Invalid transfer header.");
				return;
			}

			if (start == null || start.Uid != activeUid)
				return;

			var expectedChunks = start.ChunkSize > 0
				? (start.TransferBytes + start.ChunkSize - 1) / start.ChunkSize
				: 0;

			if (start.ChunkSize != MapTransferProtocol.ChunkSizeBytes
				|| start.TransferBytes <= 0
				|| start.TransferBytes > MapTransferProtocol.MaxCompressedTransferBytes
				|| start.UncompressedBytes <= 0
				|| start.UncompressedBytes > MapTransferProtocol.MaxUncompressedMapBytes
				|| start.TotalChunks <= 0
				|| start.TotalChunks != expectedChunks
				|| string.IsNullOrEmpty(start.Sha256)
				|| !MapTransferProtocol.IsExtensionAllowed(start.Extension, Game.ModData.Manifest.PackageFormats))
			{
				Log.Write("debug", $"[MapTransfer] Rejected invalid MapTransferStart for '{start.Uid}'.");
				FailActiveDownload("Rejected invalid transfer parameters.");
				orderManager.IssueOrder(Order.Command(MapTransferProtocol.CancelCommand));
				return;
			}

			startInfo = start;
			transferBuffer = new byte[start.TransferBytes];
			receivedChunkFlags = new bool[start.TotalChunks];
			receivedChunks = 0;
			receivedBytes = 0;
			contiguousChunkIndex = -1;
			chunksSinceAck = 0;
			lastAckEvery = 1;
			lastAckSentMs = 0;
			firstUnackedChunkMs = 0;
			lastActivityMs = Game.RunTime;
			installing = false;

			Game.ModData.MapCache[activeUid].SetDirectDownloadProgress(start.TransferBytes, 0);
		}

		public void HandleChunk(string data)
		{
			if (disposed || activeUid == null || startInfo == null || installing || Game.ModData == null)
				return;

			if (!MapTransferProtocol.TryParseChunkMessage(data, out var uid, out var chunkIndex, out var ackEvery, out var chunkBytes))
			{
				FailActiveDownload("Received malformed map chunk.");
				orderManager.IssueOrder(Order.Command(MapTransferProtocol.CancelCommand));
				return;
			}

			if (uid != activeUid)
				return;

			if (chunkIndex < 0 || chunkIndex >= startInfo.TotalChunks)
			{
				FailActiveDownload("Received out-of-range map chunk.");
				orderManager.IssueOrder(Order.Command(MapTransferProtocol.CancelCommand));
				return;
			}

			var offset = chunkIndex * startInfo.ChunkSize;
			var expectedLength = Math.Min(startInfo.ChunkSize, startInfo.TransferBytes - offset);
			if (chunkBytes.Length != expectedLength)
			{
				FailActiveDownload("Received map chunk with unexpected length.");
				orderManager.IssueOrder(Order.Command(MapTransferProtocol.CancelCommand));
				return;
			}

			lastActivityMs = Game.RunTime;
			lastAckEvery = Math.Clamp(ackEvery, 1, 48);

			if (!receivedChunkFlags[chunkIndex])
			{
				Buffer.BlockCopy(chunkBytes, 0, transferBuffer, offset, expectedLength);
				receivedChunkFlags[chunkIndex] = true;
				receivedChunks++;
				receivedBytes += expectedLength;

				while (contiguousChunkIndex + 1 < startInfo.TotalChunks && receivedChunkFlags[contiguousChunkIndex + 1])
				{
					contiguousChunkIndex++;
					chunksSinceAck++;
				}

				if (chunksSinceAck > 0 && firstUnackedChunkMs == 0)
					firstUnackedChunkMs = lastActivityMs;

				Game.ModData.MapCache[activeUid].SetDirectDownloadProgress(startInfo.TransferBytes, receivedBytes);
			}

			if (receivedChunks == startInfo.TotalChunks)
			{
				SendAck(force: true);
				BeginInstall();
				return;
			}

			if (chunksSinceAck >= lastAckEvery)
				SendAck(force: false);
		}

		public void HandleAbort(string data)
		{
			if (disposed || activeUid == null)
				return;

			var sep = data?.IndexOf('|') ?? -1;
			var uid = sep > 0 ? data[..sep] : data;
			var reason = sep > 0 && sep + 1 < data.Length ? data[(sep + 1)..] : "Transfer aborted by server.";

			if (!string.IsNullOrEmpty(uid) && uid != activeUid)
				return;

			FailActiveDownload(reason);
		}

		public void CancelDownload(bool sendCancelCommand = true)
		{
			var cancelledUid = activeUid;
			ClearActiveDownloadState();

			if (cancelledUid != null && Game.ModData != null)
			{
				var preview = Game.ModData.MapCache[cancelledUid];
				if (preview.Status == MapStatus.Downloading)
				{
					if (preview.DirectDownloadAvailable)
						preview.RestoreDirectDownloadAvailable();
					else
						preview.ResetDirectDownloadToUnavailable();
				}
			}

			if (sendCancelCommand && !disposed)
				orderManager.IssueOrder(Order.Command(MapTransferProtocol.CancelCommand));
		}

		public void OnMapChanged(string newUid)
		{
			if (pendingInfoUid != null && pendingInfoUid != newUid)
				ClearPendingInfo();

			if (activeUid != null && activeUid != newUid)
				CancelDownload(sendCancelCommand: false);
		}

		public void OnGameStarting()
		{
			ClearPendingInfo();
			CancelDownload(sendCancelCommand: false);
		}

		public void Tick()
		{
			if (disposed)
				return;

			var now = Game.RunTime;

			if (pendingInfoUid != null && (now - pendingInfoSentMs) >= MapTransferProtocol.InfoTimeoutMs)
			{
				var uid = pendingInfoUid;
				var fallback = pendingInfoFallback;
				ClearPendingInfo();
				Log.Write("debug", $"[MapTransfer] Timed out waiting for MapTransferInfo for '{uid}'; falling back to repository.");

				if (fallback != null)
					fallback();
				else if (Game.ModData != null)
					Game.ModData.MapCache[uid].ResetDirectDownloadToUnavailable();
			}

			if (activeUid != null && !installing)
			{
				if ((now - lastActivityMs) >= MapTransferProtocol.DownloadStallTimeoutMs)
				{
					Log.Write("debug", $"[MapTransfer] Download stalled for '{activeUid}' after {MapTransferProtocol.DownloadStallTimeoutMs}ms.");
					FailActiveDownload("Map download timed out.");
					orderManager.IssueOrder(Order.Command(MapTransferProtocol.CancelCommand));
					return;
				}

				if (chunksSinceAck > 0 && (now - lastAckSentMs) >= MapTransferProtocol.MinAckIntervalMs)
				{
					var hitThreshold = chunksSinceAck >= lastAckEvery;
					var hitDeferredTimer = firstUnackedChunkMs > 0 && (now - firstUnackedChunkMs) >= MapTransferProtocol.DeferredAckTimeoutMs;
					if (hitThreshold || hitDeferredTimer)
						SendAck(force: false);
				}
			}
		}

		void SendAck(bool force)
		{
			if (activeUid == null || contiguousChunkIndex < 0)
				return;

			var now = Game.RunTime;
			if (!force && lastAckSentMs > 0 && (now - lastAckSentMs) < MapTransferProtocol.MinAckIntervalMs)
				return;

			chunksSinceAck = 0;
			firstUnackedChunkMs = 0;
			lastAckSentMs = now;
			orderManager.IssueOrder(Order.Command(
				$"{MapTransferProtocol.AckCommand} {activeUid} {contiguousChunkIndex.ToString(CultureInfo.InvariantCulture)}"));
		}

		void BeginInstall()
		{
			installing = true;

			var uid = activeUid;
			var info = startInfo;
			var payload = transferBuffer;
			var onSuccess = activeOnSuccess;
			var modData = Game.ModData;

			installCts?.Cancel();
			installCts?.Dispose();
			installCts = new CancellationTokenSource();
			var ct = installCts.Token;

			Task.Run(() =>
			{
				string stagingPath = null;
				try
				{
					if (ct.IsCancellationRequested || modData == null)
						return;

					if (!MapTransferPackager.TryUnpackAndValidatePayload(
						payload,
						info.Extension,
						info.Compression,
						info.Sha256,
						modData.Manifest.PackageFormats,
						out var finalBytes,
						out var error))
					{
						FinishInstallFailure(uid, error, ct);
						return;
					}

					var targetFolder = MapTransferProtocol.ResolveUserMapFolder(modData.MapCache, modData.Manifest.Id);
					if (targetFolder == null || string.IsNullOrEmpty(targetFolder.Name))
					{
						FinishInstallFailure(uid, "User maps directory is unavailable.", ct);
						return;
					}

					// Stage outside maps/ so MapDirectoryTracker's FileSystemWatcher never sees .tmp files.
					var stagingDir = Path.Combine(Platform.SupportDir, "MapTransferTmp");
					Directory.CreateDirectory(stagingDir);
					stagingPath = Path.Combine(stagingDir, $"{Guid.NewGuid():N}{info.Extension.ToLowerInvariant()}");
					File.WriteAllBytes(stagingPath, finalBytes);

					if (ct.IsCancellationRequested)
						return;

					string computedUid;
					using (var verifyPackage = OpenStagedPackage(stagingPath, modData.ModFiles))
					{
						if (verifyPackage == null)
						{
							FinishInstallFailure(uid, "Downloaded map could not be opened.", ct);
							return;
						}

						computedUid = Map.ComputeUID(verifyPackage);
					}

					if (!string.Equals(computedUid, uid, StringComparison.OrdinalIgnoreCase))
					{
						FinishInstallFailure(uid, "Downloaded map UID does not match the lobby map.", ct);
						return;
					}

					if (ct.IsCancellationRequested)
						return;

					var safeFileName = MapTransferProtocol.BuildSafeFileName(info.Title, uid, info.Extension);
					Directory.CreateDirectory(targetFolder.Name);
					var finalPath = Path.Combine(targetFolder.Name, safeFileName);
					File.Move(stagingPath, finalPath, overwrite: true);
					stagingPath = null;

					var installedPackage = targetFolder.OpenPackage(safeFileName, modData.ModFiles);
					if (installedPackage == null)
					{
						FinishInstallFailure(uid, "Installed map package could not be loaded.", ct);
						return;
					}

					Game.RunAfterTick(() =>
					{
						if (disposed || ct.IsCancellationRequested)
						{
							installedPackage.Dispose();
							return;
						}

						try
						{
							var preview = modData.MapCache[uid];
							preview.CompleteDirectInstall(installedPackage, targetFolder);
							if (activeUid == uid)
								ClearActiveDownloadState();

							Log.Write("debug", $"[MapTransfer] Installed direct map '{safeFileName}' (UID {uid}).");
							onSuccess?.Invoke();
						}
						catch (Exception ex)
						{
							installedPackage.Dispose();
							Log.Write("debug", $"[MapTransfer] Failed finalizing map '{uid}': {ex.Message}");
							if (activeUid == uid)
								FailActiveDownload("Failed to load installed map.");
						}
					});
				}
				catch (Exception ex)
				{
					Log.Write("debug", $"[MapTransfer] Error verifying/installing map '{uid}': {ex}");
					FinishInstallFailure(uid, "An error occurred while installing the map.", ct);
				}
				finally
				{
					if (!string.IsNullOrEmpty(stagingPath))
					{
						try
						{
							if (File.Exists(stagingPath))
								File.Delete(stagingPath);
						}
						catch
						{
						}
					}
				}
			}, ct);
		}

		static IReadOnlyPackage OpenStagedPackage(string stagingPath, FileSystem.FileSystem modFiles)
		{
			if (ZipFileLoader.TryParseReadWritePackage(stagingPath, out var zipPkg))
				return zipPkg;

			var stream = File.OpenRead(stagingPath);
			if (modFiles.TryParsePackage(stream, stagingPath, out var package))
				return package;

			stream.Dispose();
			return null;
		}

		void FinishInstallFailure(string uid, string reason, CancellationToken ct)
		{
			Game.RunAfterTick(() =>
			{
				if (disposed || ct.IsCancellationRequested)
					return;

				if (activeUid == uid)
					FailActiveDownload(reason);
			});
		}

		void FailActiveDownload(string reason)
		{
			var uid = activeUid;
			ClearActiveDownloadState();

			if (uid != null && Game.ModData != null)
				Game.ModData.MapCache[uid].SetDirectDownloadError(reason);
		}

		void ClearPendingInfo()
		{
			pendingInfoUid = null;
			pendingInfoSentMs = 0;
			pendingInfoFallback = null;
		}

		void ClearActiveDownloadState()
		{
			installCts?.Cancel();
			installCts?.Dispose();
			installCts = null;

			activeUid = null;
			startInfo = null;
			transferBuffer = null;
			receivedChunkFlags = null;
			receivedChunks = 0;
			receivedBytes = 0;
			contiguousChunkIndex = -1;
			chunksSinceAck = 0;
			lastAckEvery = 1;
			lastAckSentMs = 0;
			firstUnackedChunkMs = 0;
			lastActivityMs = 0;
			installing = false;
			activeOnSuccess = null;
		}

		public void Dispose()
		{
			if (disposed)
				return;

			disposed = true;
			ClearPendingInfo();
			ClearActiveDownloadState();
		}
	}
}
