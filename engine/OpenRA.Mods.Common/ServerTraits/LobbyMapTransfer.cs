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
using System.Linq;
using OpenRA.Network;
using OpenRA.Server;
using S = OpenRA.Server.Server;

namespace OpenRA.Mods.Common.Server
{
	public sealed class LobbyMapTransfer
		: ServerTrait,
		IInterpretCommand,
		IClientJoined,
		IClientDisconnected,
		INotifySyncLobbyInfo,
		IStartGame,
		INotifyServerEmpty,
		INotifyServerShutdown,
		OpenRA.Server.ITick
	{
		const int SessionStallTimeoutMs = 30000;

		sealed class TransferSession
		{
			public readonly Connection Conn;
			public readonly string Uid;
			public readonly PackagedMapTransfer Packaged;
			public readonly Dictionary<int, long> SentAtMs = new();
			public int NextToSend;
			public int AckedUpTo = -1;
			public long LastActivityMs;

			public int InFlightChunks => Math.Max(0, NextToSend - 1 - AckedUpTo);

			public TransferSession(Connection conn, PackagedMapTransfer packaged, long nowMs)
			{
				Conn = conn;
				Uid = packaged.Uid;
				Packaged = packaged;
				LastActivityMs = nowMs;
			}
		}

		readonly List<TransferSession> sessions = new();
		readonly MapTransferRateController rateController = new();
		PackagedMapTransfer cachedMap;
		string cachedFailedUid;
		string cachedFailureReason;
		string lastObservedMapUid;
		int roundRobinIndex;

		public void ClientJoined(S server, Connection conn)
		{
			if (server.State != ServerState.WaitingPlayers)
				return;

			server.SendOrderTo(conn, MapTransferProtocol.ReadyOrder, MapTransferProtocol.ProtocolVersion.ToString(CultureInfo.InvariantCulture));
		}

		public void ClientDisconnected(S server, Connection conn)
		{
			RemoveSession(conn);
		}

		public void LobbyInfoSynced(S server)
		{
			var currentUid = server.Map?.Uid;
			if (lastObservedMapUid == currentUid)
				return;

			lastObservedMapUid = currentUid;
			AbortAllSessions(server, "Host changed the map.");
			ClearCache();
		}

		public void GameStarted(S server)
		{
			AbortAllSessions(server, "Game has started.", notifyClients: false);
			ClearCache();
		}

		public void ServerEmpty(S server)
		{
			AbortAllSessions(server, null, notifyClients: false);
			ClearCache();
		}

		public void ServerShutdown(S server)
		{
			AbortAllSessions(server, null, notifyClients: false);
			ClearCache();
		}

		public void Tick(S server)
		{
			if (sessions.Count == 0)
				return;

			if (server.State != ServerState.WaitingPlayers)
			{
				AbortAllSessions(server, null, notifyClients: false);
				ClearCache();
				return;
			}

			var now = Game.RunTime;
			var removed = false;
			for (var i = sessions.Count - 1; i >= 0; i--)
			{
				var session = sessions[i];
				if (!server.Conns.Contains(session.Conn))
				{
					sessions.RemoveAt(i);
					removed = true;
				}
				else if ((now - session.LastActivityMs) > SessionStallTimeoutMs)
				{
					session.Conn.ClearBulkSendQueue();
					server.SendOrderTo(session.Conn, MapTransferProtocol.AbortOrder, $"{session.Uid}|Transfer timed out.");
					sessions.RemoveAt(i);
					removed = true;
				}
			}

			if (removed && sessions.Count > 0)
				PumpTransfers(server);
		}

		public bool InterpretCommand(S server, Connection conn, Session.Client client, string cmd)
		{
			if (server == null || conn == null || client == null || string.IsNullOrEmpty(cmd))
				return false;

			var split = cmd.Split(' ', StringSplitOptions.RemoveEmptyEntries);
			if (split.Length == 0)
				return false;

			switch (split[0])
			{
				case MapTransferProtocol.InfoCommand:
					HandleInfoRequest(server, conn, split.Length > 1 ? split[1] : null);
					return true;

				case MapTransferProtocol.DownloadCommand:
					HandleDownloadRequest(server, conn, split.Length > 1 ? split[1] : null);
					return true;

				case MapTransferProtocol.AckCommand:
					if (split.Length >= 3 && int.TryParse(split[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ackedChunk))
						HandleAck(server, conn, split[1], ackedChunk);
					return true;

				case MapTransferProtocol.CancelCommand:
					RemoveSession(conn);
					return true;

				default:
					return false;
			}
		}

		void HandleInfoRequest(S server, Connection conn, string uid)
		{
			if (server.State != ServerState.WaitingPlayers || string.IsNullOrEmpty(uid))
			{
				server.SendOrderTo(conn, MapTransferProtocol.UnavailableOrder, $"{uid}|Lobby is not accepting map transfers.");
				return;
			}

			if (!TryGetPackagedCurrentMap(server, uid, out var packaged, out var reason))
			{
				server.SendOrderTo(conn, MapTransferProtocol.UnavailableOrder, $"{uid}|{reason}");
				return;
			}

			var info = new MapTransferInfoPayload
			{
				Uid = packaged.Uid,
				Title = packaged.Title,
				Author = packaged.Author,
				Categories = packaged.Categories,
				Players = packaged.Players,
				TileSet = packaged.TileSet,
				Extension = packaged.Extension,
				TransferBytes = packaged.PayloadBytes.Length,
				UncompressedBytes = packaged.UncompressedBytes,
				UnsafeCustomRules = packaged.UnsafeCustomRules,
			};

			server.SendOrderTo(conn, MapTransferProtocol.InfoOrder, info.Serialize());
		}

		void HandleDownloadRequest(S server, Connection conn, string uid)
		{
			if (server.State != ServerState.WaitingPlayers || string.IsNullOrEmpty(uid))
			{
				server.SendOrderTo(conn, MapTransferProtocol.UnavailableOrder, $"{uid}|Lobby is not accepting map transfers.");
				return;
			}

			if (!TryGetPackagedCurrentMap(server, uid, out var packaged, out var reason))
			{
				server.SendOrderTo(conn, MapTransferProtocol.UnavailableOrder, $"{uid}|{reason}");
				return;
			}

			RemoveSession(conn);

			var now = Game.RunTime;
			if (sessions.Count == 0)
			{
				var initRtt = conn.RecentPingMs > 0 ? conn.RecentPingMs / 1000.0 : 0.10;
				rateController.Reset(now, initRtt);
			}
			else
				rateController.SeedLobbyPingMs(conn.RecentPingMs);

			var session = new TransferSession(conn, packaged, now);
			sessions.Add(session);

			var start = new MapTransferStartPayload
			{
				Uid = packaged.Uid,
				Extension = packaged.Extension,
				Compression = packaged.Compression,
				TransferBytes = packaged.PayloadBytes.Length,
				UncompressedBytes = packaged.UncompressedBytes,
				TotalChunks = packaged.TotalChunks,
				ChunkSize = MapTransferProtocol.ChunkSizeBytes,
				Sha256 = packaged.Sha256,
				Title = packaged.Title,
			};

			server.SendOrderTo(conn, MapTransferProtocol.StartOrder, start.Serialize());
			Log.Write("server", $"[MapTransfer] Starting transfer of '{packaged.Title}' ({packaged.Uid}, {packaged.PayloadBytes.Length} bytes, {packaged.TotalChunks} chunks) to client {conn.PlayerIndex}.");
			PumpTransfers(server);
		}

		void HandleAck(S server, Connection conn, string uid, int ackedChunk)
		{
			if (server.State != ServerState.WaitingPlayers)
				return;

			var session = sessions.FirstOrDefault(s => s.Conn == conn && s.Uid == uid);
			if (session == null || ackedChunk <= session.AckedUpTo || ackedChunk >= session.Packaged.TotalChunks)
				return;

			var now = Game.RunTime;
			var newlyAcked = ackedChunk - session.AckedUpTo;
			var sampleRttSec = 0.0;
			if (session.SentAtMs.TryGetValue(ackedChunk, out var sentMs) && now >= sentMs)
				sampleRttSec = (now - sentMs) / 1000.0;

			for (var c = session.AckedUpTo + 1; c <= ackedChunk; c++)
				session.SentAtMs.Remove(c);

			session.AckedUpTo = ackedChunk;
			session.LastActivityMs = now;

			rateController.RecordAck(now, newlyAcked, sampleRttSec);

			if (session.AckedUpTo >= session.Packaged.TotalChunks - 1)
			{
				sessions.Remove(session);
				Log.Write("server", $"[MapTransfer] Completed transfer of '{session.Packaged.Title}' ({session.Uid}) to client {conn.PlayerIndex}.");
			}

			PumpTransfers(server);
		}

		void PumpTransfers(S server)
		{
			if (sessions.Count == 0 || server.State != ServerState.WaitingPlayers)
				return;

			for (var i = sessions.Count - 1; i >= 0; i--)
			{
				if (!server.Conns.Contains(sessions[i].Conn))
					sessions.RemoveAt(i);
			}

			if (sessions.Count == 0)
				return;

			var now = Game.RunTime;
			var totalInFlight = sessions.Sum(s => s.InFlightChunks);
			var globalCap = rateController.SharedCapChunks;
			var perGuestCap = rateController.PerGuestCapChunks(sessions.Count);
			var ackEvery = rateController.AckEveryChunks(sessions.Count);

			while (totalInFlight < globalCap && sessions.Count > 0)
			{
				var sentAny = false;
				var count = sessions.Count;
				for (var offset = 0; offset < count; offset++)
				{
					var idx = (roundRobinIndex + offset) % count;
					var session = sessions[idx];
					if (session.NextToSend >= session.Packaged.TotalChunks || session.InFlightChunks >= perGuestCap)
						continue;

					var chunkIndex = session.NextToSend;
					var byteOffset = chunkIndex * MapTransferProtocol.ChunkSizeBytes;
					var byteCount = Math.Min(MapTransferProtocol.ChunkSizeBytes, session.Packaged.PayloadBytes.Length - byteOffset);
					var msg = MapTransferProtocol.FormatChunkMessage(
						session.Uid,
						chunkIndex,
						ackEvery,
						session.Packaged.PayloadBytes,
						byteOffset,
						byteCount);

					if (!server.SendBulkOrderTo(session.Conn, MapTransferProtocol.ChunkOrder, msg))
					{
						sessions.RemoveAt(idx);
						if (roundRobinIndex >= sessions.Count)
							roundRobinIndex = 0;
						sentAny = true;
						break;
					}

					session.NextToSend++;
					session.SentAtMs[chunkIndex] = now;
					session.LastActivityMs = now;
					totalInFlight++;
					roundRobinIndex = (idx + 1) % sessions.Count;
					sentAny = true;
					break;
				}

				if (!sentAny)
					break;
			}
		}

		bool TryGetPackagedCurrentMap(S server, string uid, out PackagedMapTransfer packaged, out string reason)
		{
			packaged = null;
			reason = null;

			lock (server.LobbyInfo)
			{
				if (server.Map == null || server.Map.Uid != uid)
				{
					reason = "Requested map is not the active lobby map.";
					return false;
				}

				if (server.Map.Status != MapStatus.Available || server.Map.Package == null)
				{
					reason = "Map files are not installed locally on this server.";
					return false;
				}

				if (cachedMap != null && cachedMap.Uid == uid)
				{
					packaged = cachedMap;
					return true;
				}

				if (cachedFailedUid == uid)
				{
					reason = cachedFailureReason ?? "Map cannot be transferred.";
					return false;
				}

				var unsafeCustomRules = (server.LobbyInfo.GlobalSettings.MapStatus & Session.MapStatus.UnsafeCustomRules) != 0;
				if (!MapTransferPackager.TryPackageMap(
					server.Map,
					server.ModData.Manifest.PackageFormats,
					unsafeCustomRules,
					out var built,
					out var error))
				{
					cachedFailedUid = uid;
					cachedFailureReason = error;
					reason = error;
					Log.Write("server", $"[MapTransfer] Map '{uid}' is ineligible for direct transfer: {error}");
					return false;
				}

				cachedMap = built;
				cachedFailedUid = null;
				cachedFailureReason = null;
				lastObservedMapUid = uid;
				packaged = built;
				return true;
			}
		}

		void RemoveSession(Connection conn)
		{
			for (var i = sessions.Count - 1; i >= 0; i--)
			{
				if (sessions[i].Conn == conn)
				{
					sessions[i].Conn.ClearBulkSendQueue();
					sessions.RemoveAt(i);
				}
			}

			if (roundRobinIndex >= sessions.Count)
				roundRobinIndex = 0;
		}

		void AbortAllSessions(S server, string reason, bool notifyClients = true)
		{
			foreach (var session in sessions)
			{
				session.Conn.ClearBulkSendQueue();
				if (notifyClients && server.Conns.Contains(session.Conn))
					server.SendOrderTo(session.Conn, MapTransferProtocol.AbortOrder, $"{session.Uid}|{reason ?? "Aborted"}");
			}

			sessions.Clear();
			roundRobinIndex = 0;
		}

		void ClearCache()
		{
			cachedMap = null;
			cachedFailedUid = null;
			cachedFailureReason = null;
		}
	}
}
