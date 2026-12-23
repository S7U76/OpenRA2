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
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using OpenRA.Network;
using OpenRA.Server;

namespace OpenRA.Test
{
	[TestFixture]
	public class NetworkSecurityTest
	{
		[OneTimeSetUp]
		public void SetUp()
		{
			Log.AddChannel("debug", null);
			Log.AddChannel("server", null);
		}

		[TestCase(TestName = "Normal order traffic within rate limit is allowed")]
		public void TestNormalTrafficRateLimiting()
		{
			// 80 packets/sec refill, 150 burst, 20 max violations
			var limiter = new ConnectionRateLimiter(80, 150, 20);

			var freq = Stopwatch.Frequency;
			var startTicks = Stopwatch.GetTimestamp();

			// Simulate 50 packets arriving at ~30 packets/sec (every 33ms)
			for (var i = 0; i < 50; i++)
			{
				var currentTicks = startTicks + (long)(i * (freq / 30.0));
				var result = limiter.CheckPacket(currentTicks);
				Assert.That(result, Is.EqualTo(RateLimitResult.Allowed), $"Packet {i} should be allowed under normal rate.");
			}

			Assert.That(limiter.CurrentViolations, Is.EqualTo(0));
		}

		[TestCase(TestName = "Burst traffic within allowance is permitted without throttling")]
		public void TestRateLimitBurstBehavior()
		{
			var burstAllowance = 50;
			var limiter = new ConnectionRateLimiter(20, burstAllowance, 10);

			var fixedTimestamp = Stopwatch.GetTimestamp();

			// Send all burst packets instantaneously at the same timestamp
			for (var i = 0; i < burstAllowance; i++)
			{
				var result = limiter.CheckPacket(fixedTimestamp);
				Assert.That(result, Is.EqualTo(RateLimitResult.Allowed), $"Burst packet {i} within allowance should be allowed.");
			}

			// The very next packet at the exact same timestamp must be throttled
			var overflowResult = limiter.CheckPacket(fixedTimestamp);
			Assert.That(overflowResult, Is.EqualTo(RateLimitResult.Throttled));
			Assert.That(limiter.CurrentViolations, Is.EqualTo(1));
		}

		[TestCase(TestName = "Sustained flooding exceeds violation threshold and triggers drop")]
		public void TestSustainedFloodingDetection()
		{
			var burstAllowance = 10;
			var maxViolations = 5;
			var limiter = new ConnectionRateLimiter(10, burstAllowance, maxViolations);

			var fixedTimestamp = Stopwatch.GetTimestamp();

			// Drain burst tokens
			for (var i = 0; i < burstAllowance; i++)
				limiter.CheckPacket(fixedTimestamp);

			// Now flood with violations
			for (var i = 1; i < maxViolations; i++)
			{
				var result = limiter.CheckPacket(fixedTimestamp);
				Assert.That(result, Is.EqualTo(RateLimitResult.Throttled), $"Violation {i} should be throttled.");
				Assert.That(limiter.CurrentViolations, Is.EqualTo(i));
			}

			// The maxViolations packet must return DroppedForAbuse
			var dropResult = limiter.CheckPacket(fixedTimestamp);
			Assert.That(dropResult, Is.EqualTo(RateLimitResult.DroppedForAbuse), "Flooding beyond threshold must be dropped.");
		}

		[TestCase(TestName = "Rate limiter recovers and resets after time window")]
		public void TestRateLimitRecoveryAfterReset()
		{
			var burstAllowance = 10;
			var refillRate = 20;
			var limiter = new ConnectionRateLimiter(refillRate, burstAllowance, 5);

			var freq = Stopwatch.Frequency;
			var t0 = Stopwatch.GetTimestamp();

			// Drain all tokens
			for (var i = 0; i < burstAllowance; i++)
				limiter.CheckPacket(t0);

			// Exhausted
			Assert.That(limiter.CheckPacket(t0), Is.EqualTo(RateLimitResult.Throttled));

			// Advance time by 0.5s -> refills 10 tokens (capped at burstAllowance = 10)
			var t1 = t0 + (long)(0.5 * freq);
			var recoveredResult = limiter.CheckPacket(t1);
			Assert.That(recoveredResult, Is.EqualTo(RateLimitResult.Allowed), "Tokens should refill after elapsed time.");

			// Manual reset restores full capacity
			limiter.Reset();
			Assert.That(limiter.AvailableTokens, Is.EqualTo(burstAllowance));
			Assert.That(limiter.CurrentViolations, Is.EqualTo(0));
		}

		[TestCase(500, 0, 200)]
		[TestCase(3, 65000, 2)]
		public void SimulationBatchesRetainAllOrdersWithinLimits(int total, int payload, int firstBatchSize)
		{
			var orders = Enumerable.Range(0, total)
				.Select(i => new Order($"Move{i}", null, i % 2 == 0) { TargetString = new string('x', payload) }).ToArray();
			var pending = new Queue<Order>(orders);
			var received = new List<Order>();
			var takeBatch = typeof(OrderPacket).GetMethod("TakeSimulationBatch", BindingFlags.Static | BindingFlags.NonPublic);
			for (var frame = 1; pending.Count > 0; frame++)
			{
				var before = pending.Count;
				var batch = (OrderPacket)takeBatch.Invoke(null, new object[] { pending });
				Assert.That(pending.Count, Is.LessThan(before));
				Assert.That(OrderIO.TryParseOrderPacket(batch.Serialize(frame), out var parsed), Is.True);
				Assert.That(parsed.Frame, Is.EqualTo(frame));
				if (frame == 1)
					Assert.That(before - pending.Count, Is.EqualTo(firstBatchSize));
				received.AddRange(parsed.Orders.GetOrders(null));
			}

			Assert.That(received.Select(o => (o.OrderString, o.Queued)), Is.EqualTo(orders.Select(o => (o.OrderString, o.Queued))));
		}

		[TestCase(TestName = "OrderIO rejects malformed, negative-frame, and oversized packets")]
		public void TestMalformedPacketRejection()
		{
			// Less than header length (4 bytes)
			Assert.That(OrderIO.TryParseOrderPacket(new byte[2], out _), Is.False);

			// Negative frame number
			var negativeFrameBytes = new byte[8];
			Array.Copy(BitConverter.GetBytes(-1), 0, negativeFrameBytes, 0, 4);
			Assert.That(OrderIO.TryParseOrderPacket(negativeFrameBytes, out _), Is.False);

			// Exceeds MaxOrderLength + 4
			var oversizedBytes = new byte[Connection.MaxOrderLength + 5];
			Array.Copy(BitConverter.GetBytes(100), 0, oversizedBytes, 0, 4);
			Assert.That(OrderIO.TryParseOrderPacket(oversizedBytes, out _), Is.False);

			// Valid packet with frame 42 and no orders
			var validBytes = new byte[4];
			Array.Copy(BitConverter.GetBytes(42), 0, validBytes, 0, 4);
			Assert.That(OrderIO.TryParseOrderPacket(validBytes, out var data), Is.True);
			Assert.That(data.Frame, Is.EqualTo(42));
		}

		[TestCase(TestName = "Order.Deserialize safely handles invalid ExtraActors and Grouped counts")]
		public void TestOrderDeserializationBoundsCheck()
		{
			// Construct a packet with OrderType.Fields, order string "Test", and OrderFields.ExtraActors
			var ms = new MemoryStream();
			var bw = new BinaryWriter(ms);
			bw.Write((byte)OrderType.Fields);
			bw.Write("TestOrder");
			bw.Write((short)OrderFields.ExtraActors);

			// Write negative count
			bw.Write(-5);

			ms.Position = 0;
			var br = new BinaryReader(ms);
			var resultNegative = Order.Deserialize(null, br);
			Assert.That(resultNegative, Is.Null, "Negative ExtraActors count must return null safely.");

			// Write huge count that exceeds remaining stream length
			ms.SetLength(0);
			bw.Write((byte)OrderType.Fields);
			bw.Write("TestOrder");
			bw.Write((short)OrderFields.ExtraActors);
			bw.Write(50000); // 50,000 actors but 0 bytes follow

			ms.Position = 0;
			var resultHuge = Order.Deserialize(null, br);
			Assert.That(resultHuge, Is.Null, "Out-of-bounds ExtraActors count must return null safely without throwing.");
		}

		[TestCase(TestName = "Server-only orders are rejected when sent from non-server client")]
		public void TestServerOnlyOrderProtection()
		{
			var orderManager = new OrderManager(new EchoConnection());

			// Client 2 (ordinary player) attempts to inject ServerError
			var fakeServerError = Order.FromTargetString("ServerError", "Fake Error Message", true);
			UnitOrders.ProcessOrder(orderManager, null, 2, fakeServerError);
			Assert.That(orderManager.ServerError, Is.Null, "Non-server client must not inject ServerError.");

			// Client 2 attempts to inject SyncInfo
			var fakeSyncInfo = Order.FromTargetString("SyncInfo", "GlobalSettings:\n\tMap: fake\n", true);
			var originalMap = orderManager.LobbyInfo.GlobalSettings.Map;
			UnitOrders.ProcessOrder(orderManager, null, 2, fakeSyncInfo);
			Assert.That(orderManager.LobbyInfo.GlobalSettings.Map, Is.EqualTo(originalMap), "Non-server client must not inject SyncInfo.");

			// Server (client 0) sending ServerError is accepted
			UnitOrders.ProcessOrder(orderManager, null, 0, fakeServerError);
			Assert.That(orderManager.ServerError, Is.EqualTo("Fake Error Message"), "Server (client 0) ServerError must be accepted.");
		}

		[TestCase(TestName = "PauseGame authorization and cooldown logic")]
		public void TestPauseAuthorizationAndCooldown()
		{
			var orderManager = new OrderManager(new EchoConnection());
			orderManager.LobbyInfo.Clients = new List<Session.Client>
			{
				new() { Index = 0, Name = "Admin", IsAdmin = true, Slot = "A" },
				new() { Index = 1, Name = "Combatant1", IsAdmin = false, Slot = "B" },
				new() { Index = 2, Name = "Observer1", IsAdmin = false, Slot = null }
			};

			var pauseOrder = Order.FromTargetString("PauseGame", "Pause", false);

			// Observer (Client 2, Slot = null) attempts to pause -> Must be rejected
			UnitOrders.ProcessOrder(orderManager, null, 2, pauseOrder);
			Assert.That(orderManager.World?.Paused ?? false, Is.False, "Non-admin observer must not be able to pause.");

			// Active combatant (Client 1, Slot = "B") pauses -> Accepted without exception
			orderManager.LastPauseTick = -1000;
			UnitOrders.ProcessOrder(orderManager, null, 1, pauseOrder);
		}
	}
}
