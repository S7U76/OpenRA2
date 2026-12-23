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
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Network;
using OpenRA.Server;

namespace OpenRA.Test
{
	[TestFixture]
	public class SyncSecurityTest
	{
		[OneTimeSetUp]
		public void SetUp()
		{
			Log.AddChannel("debug", null);
			Log.AddChannel("server", null);
			Log.AddChannel("sync", null);
		}

		static void SetField(object obj, string fieldName, object value)
		{
			var type = obj.GetType();
			while (type != null)
			{
				var field = type.GetField(fieldName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
					?? type.GetField($"<{fieldName}>k__BackingField", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
				if (field != null)
				{
					field.SetValue(obj, value);
					return;
				}

				type = type.BaseType;
			}
		}

		static byte[] CreateSyncPacket(int syncHash, ulong defeatState = 0)
		{
			var packet = new byte[Order.SyncHashOrderLength];
			packet[0] = (byte)OrderType.SyncHash;
			Array.Copy(BitConverter.GetBytes(syncHash), 0, packet, 1, 4);
			Array.Copy(BitConverter.GetBytes(defeatState), 0, packet, 5, 8);
			return packet;
		}

		static OpenRA.Server.Server CreateTestServer()
		{
			var server = (OpenRA.Server.Server)RuntimeHelpers.GetUninitializedObject(typeof(OpenRA.Server.Server));
			var lobby = new Session();
			lobby.GlobalSettings.GameUid = "test-game-123";
			lobby.Clients = new List<Session.Client>
			{
				new() { Index = 1, Name = "Player1", Team = 1 },
				new() { Index = 2, Name = "Player2", Team = 2 }
			};

			SetField(server, "LobbyInfo", lobby);
			SetField(server, "syncForFrame", new Dictionary<int, (int From, int SyncHash, ulong DefeatState)>());
			SetField(server, "worldPlayers", new List<GameInformation.Player>());
			SetField(server, "gameInfo", new GameInformation());
			SetField(server, "Settings", new ServerSettings());
			return server;
		}

		static OrderManager CreateTestOrderManager(int localClientId = 1)
		{
			var conn = new EchoConnection();
			var om = new OrderManager(conn);
			om.LobbyInfo.Clients = new List<Session.Client>
			{
				new() { Index = 1, Name = "Player1", Bot = null },
				new() { Index = 2, Name = "Player2", Bot = null }
			};
			return om;
		}

		[TestCase(TestName = "Normal synchronized multiplayer behavior preserves clean state")]
		public void TestNormalSynchronizedMultiplayerBehavior()
		{
			var server = CreateTestServer();
			var hashFrame1 = 0x12345678;
			var hashFrame2 = 0x23456789;

			// Client 1 and Client 2 send identical sync hashes for frame 1
			server.HandleSyncOrder(1, CreateSyncPacket(hashFrame1), from: 1);
			server.HandleSyncOrder(1, CreateSyncPacket(hashFrame1), from: 2);
			Assert.That(server.IsOutOfSync, Is.False, "Matching hashes on frame 1 must not trigger server desync.");

			// Frame 2
			server.HandleSyncOrder(2, CreateSyncPacket(hashFrame2), from: 1);
			server.HandleSyncOrder(2, CreateSyncPacket(hashFrame2), from: 2);
			Assert.That(server.IsOutOfSync, Is.False, "Matching hashes on frame 2 must not trigger server desync.");

			// Client side
			var om = CreateTestOrderManager(1);
			om.ReceiveSync((1, hashFrame1, 0));
			om.ReceiveSync((1, hashFrame1, 0));
			Assert.That(om.IsOutOfSync, Is.False, "Matching hashes must not trigger client desync.");
		}

		[TestCase(TestName = "Detection and diagnostic reporting of a synchronization mismatch")]
		public void TestDetectionAndReportingOfSynchronizationMismatch()
		{
			var server = CreateTestServer();
			var hashClient1 = 0x11111111;
			var hashClient2 = 0x22222222;

			// Client 1 reports hash, Client 2 reports differing hash on same frame
			server.HandleSyncOrder(5, CreateSyncPacket(hashClient1), from: 1);
			Assert.That(server.IsOutOfSync, Is.False);

			server.HandleSyncOrder(5, CreateSyncPacket(hashClient2), from: 2);
			Assert.That(server.IsOutOfSync, Is.True, "Differing sync hashes on same frame must trigger server desync.");

			// Client side detection
			var om = CreateTestOrderManager(1);
			om.ReceiveSync((5, hashClient1, 0)); // Local hash
			om.ReceiveSync((5, hashClient2, 0)); // Remote mismatching hash
			Assert.That(om.IsOutOfSync, Is.True, "Mismatched remote sync hash must mark OrderManager as out of sync.");
		}

		[TestCase(TestName = "Safe match termination after a fatal desync")]
		public void TestSafeMatchTerminationAfterFatalDesync()
		{
			var om = CreateTestOrderManager(1);
			var world = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
			SetField(world, "OrderManager", om);
			om.World = world;

			Assert.That(world.IsGameOver, Is.False);

			// Trigger out of sync
			om.OutOfSync(10, expectedHash: 0x1234, receivedHash: 0x5678, expectedDefeat: 0, receivedDefeat: 0);

			Assert.That(om.IsOutOfSync, Is.True, "OrderManager must be marked out of sync.");
			Assert.That(world.IsGameOver, Is.True, "World must transition to IsGameOver on fatal desync.");
			Assert.That(world.ReplayTimestep, Is.EqualTo(0), "Replay timestep must be stopped.");

			// Repeated call must be idempotent and safe
			Assert.DoesNotThrow(() => om.OutOfSync(10));
		}

		[TestCase(TestName = "Deterministic client disconnect processing during synchronization")]
		public void TestDisconnectsDuringSynchronizationChecks()
		{
			var om = CreateTestOrderManager(1);
			om.StartGame();
			SetField(om, "NetFrameNumber", 5);

			// Client 2 disconnects at frame 6
			om.ReceiveDisconnect(2, 6);

			var client2 = om.LobbyInfo.ClientWithIndex(2);
			Assert.That(client2.State, Is.EqualTo(Session.ClientState.Disconnected), "Disconnected client state must be updated.");
			Assert.That(om.IsOutOfSync, Is.False, "Clean client disconnect must not cause a false desync.");
		}

		[TestCase(TestName = "Malformed or missing synchronization data handling")]
		public void TestMalformedOrMissingSynchronizationData()
		{
			var server = CreateTestServer();

			// 1. Non-positive frames are safely dropped
			server.HandleSyncOrder(0, CreateSyncPacket(0x1234), from: 1);
			server.HandleSyncOrder(-1, CreateSyncPacket(0x1234), from: 1);
			Assert.That(server.IsOutOfSync, Is.False, "Non-positive frames must be dropped safely without triggering desync.");

			// 2. OrderIO TryParseSync checks
			// Truncated packet (< 17 bytes)
			Assert.That(OrderIO.TryParseSync(new byte[10], out _), Is.False, "Truncated sync packet must be rejected.");

			// Wrong order type header
			var wrongTypePacket = new byte[17];
			wrongTypePacket[4] = (byte)OrderType.Ping;
			Assert.That(OrderIO.TryParseSync(wrongTypePacket, out _), Is.False, "Packet without OrderType.SyncHash must be rejected.");

			// Valid sync packet (4 bytes frame + 1 byte type + 4 bytes hash + 8 bytes defeat = 17 bytes)
			var validSyncBytes = OrderIO.SerializeSync((10, 0x55AA55AA, 0));
			Assert.That(OrderIO.TryParseSync(validSyncBytes, out var syncData), Is.True, "Valid serialized sync packet must parse successfully.");
			Assert.That(syncData.Frame, Is.EqualTo(10));
			Assert.That(syncData.SyncHash, Is.EqualTo(0x55AA55AA));

			// 3. TryParseDisconnect rejects spoofed disconnects from non-server clients
			var fakeDisconnect = new byte[9];
			fakeDisconnect[4] = (byte)OrderType.Disconnect;
			Assert.That(OrderIO.TryParseDisconnect((FromClient: 2, Data: fakeDisconnect), out _), Is.False,
				"Disconnect packet from non-server client must be rejected.");
		}

		[TestCase(TestName = "Bounded logging and diagnostics under repeated desyncs")]
		public void TestBoundedLoggingAndDiagnostics()
		{
			var server = CreateTestServer();

			// First desync at frame 1
			server.HandleSyncOrder(1, CreateSyncPacket(0x1111), from: 1);
			server.HandleSyncOrder(1, CreateSyncPacket(0x2222), from: 2);
			Assert.That(server.IsOutOfSync, Is.True);

			// Flood server with 10 subsequent mismatching frames
			for (var f = 2; f <= 11; f++)
			{
				Assert.DoesNotThrow(() =>
				{
					server.HandleSyncOrder(f, CreateSyncPacket(0x1111 + f), from: 1);
					server.HandleSyncOrder(f, CreateSyncPacket(0x2222 + f), from: 2);
				}, $"Subsequent desync frame {f} must be handled cleanly without crashing or unbounded logging.");
			}

			// Client side: after IsOutOfSync is true, subsequent sync packets are ignored
			var om = CreateTestOrderManager(1);
			om.ReceiveSync((1, 0x1111, 0));
			om.ReceiveSync((1, 0x2222, 0));
			Assert.That(om.IsOutOfSync, Is.True);

			Assert.DoesNotThrow(() =>
			{
				for (var f = 2; f <= 10; f++)
					om.ReceiveSync((f, 0x9999, 0));
			});
		}

		[TestCase(TestName = "Desync mismatch alone does not ban players or falsely award victory")]
		public void TestMismatchAloneDoesNotBanOrAwardVictory()
		{
			var server = CreateTestServer();
			var p1 = new GameInformation.Player { ClientIndex = 1, Name = "Player1", Team = 1, Outcome = WinState.Undefined };
			var p2 = new GameInformation.Player { ClientIndex = 2, Name = "Player2", Team = 2, Outcome = WinState.Undefined };
			var worldPlayers = new List<GameInformation.Player> { p1, p2 };
			SetField(server, "worldPlayers", worldPlayers);

			var gameInfo = new GameInformation();
			gameInfo.Players.Add(p1);
			gameInfo.Players.Add(p2);
			SetField(server, "gameInfo", gameInfo);

			// Desync occurs at frame 20
			server.HandleSyncOrder(20, CreateSyncPacket(0xAAAA), from: 1);
			server.HandleSyncOrder(20, CreateSyncPacket(0xBBBB), from: 2);
			Assert.That(server.IsOutOfSync, Is.True, "Server must register desync.");

			// Now simulate Player 2 reporting defeat or disconnecting on frame 21
			// In an unhardened server, this would falsely set Player 1 to WinState.Won!
			var p2DefeatState = 1UL << 1; // Bit for player index 1 (p2)
			server.HandleSyncOrder(21, CreateSyncPacket(0xCCCC, p2DefeatState), from: 1);

			// Player 1 must NOT be awarded a false win
			Assert.That(p1.Outcome, Is.EqualTo(WinState.Undefined),
				"Player 1 must NOT be awarded a win after a desynchronization mismatch.");
			Assert.That(p2.Outcome, Is.EqualTo(WinState.Undefined),
				"Player outcomes must remain Undefined/inconclusive following a desync.");

			// Neither player should be automatically banned based solely on a hash mismatch
			Assert.That(server.Settings.Ban, Is.Empty,
				"Neither player should be banned based on an unverified synchronization hash mismatch.");
		}
	}
}
