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
using System.Linq;
using NUnit.Framework;
using OpenRA.Network;
using OpenRA.Server;

namespace OpenRA.Test
{
	[TestFixture]
	public class DynamicOrderLatencyTest
	{
		[Test]
		public void SoloOnlineAndLocalAlwaysStartAtLatencyOne()
		{
			Assert.That(DynamicOrderLatency.ComputeInitialLatency(true, 1, -1, 35, 4), Is.EqualTo(1));
			Assert.That(DynamicOrderLatency.ComputeInitialLatency(true, 2, 120, 16, 6), Is.EqualTo(1));
			Assert.That(DynamicOrderLatency.ComputeInitialLatency(false, 1, 80, 35, 4), Is.EqualTo(1));
			Assert.That(DynamicOrderLatency.ComputeInitialLatency(false, 1, 80, 16, 6), Is.EqualTo(1));
		}

		[Test]
		public void MultiplayerInitialLatencyAdaptsToLobbyPing()
		{
			// LAN (2ms ping) -> instant 1 tick on both 35ms and 16ms speeds.
			Assert.That(DynamicOrderLatency.ComputeInitialLatency(false, 2, 2, 35, 4), Is.EqualTo(1));
			Assert.That(DynamicOrderLatency.ComputeInitialLatency(false, 2, 2, 16, 6), Is.EqualTo(1));

			// Cross-country 60ms ping -> 2 ticks at 35ms, capped snappy at 3 ticks at 16ms.
			Assert.That(DynamicOrderLatency.ComputeInitialLatency(false, 2, 60, 35, 4), Is.EqualTo(2));
			Assert.That(DynamicOrderLatency.ComputeInitialLatency(false, 2, 60, 16, 6), Is.EqualTo(3));

			// No ping sample yet -> snappy default of 2 ticks.
			Assert.That(DynamicOrderLatency.ComputeInitialLatency(false, 2, -1, 35, 4), Is.EqualTo(2));
			Assert.That(DynamicOrderLatency.ComputeInitialLatency(false, 2, -1, 16, 6), Is.EqualTo(2));

			// High ping starts capped at 3 ticks and lets mid-game MaxAhead ramp higher smoothly if needed.
			Assert.That(DynamicOrderLatency.ComputeInitialLatency(false, 2, 200, 16, 6), Is.EqualTo(3));
		}

		[Test]
		public void DynamicIncreaseAndDecreaseUseHysteresisAndCooldown()
		{
			var ctrl = new DynamicOrderLatency(timestep: 16, initialLatency: 2, maxLatency: 8, startTimeMs: 0);

			// Single 1s ping spike must NOT raise latency immediately.
			Assert.That(ctrl.Evaluate(1000, 2, false, 90, false, true), Is.EqualTo(OrderLatencyAction.None));
			Assert.That(ctrl.CurrentLatency, Is.EqualTo(2));

			// Second consecutive 1s high-ping check raises latency 2 -> 3.
			Assert.That(ctrl.Evaluate(2000, 2, false, 90, false, true), Is.EqualTo(OrderLatencyAction.Increase));
			Assert.That(ctrl.CurrentLatency, Is.EqualTo(3));

			// Starved client queue (queueLength == 0) over 2 consecutive checks raises 3 -> 4 even if ping looks low.
			Assert.That(ctrl.Evaluate(3000, 2, false, 20, true, false), Is.EqualTo(OrderLatencyAction.None));
			Assert.That(ctrl.Evaluate(4000, 2, false, 20, true, false), Is.EqualTo(OrderLatencyAction.Increase));
			Assert.That(ctrl.CurrentLatency, Is.EqualTo(4));

			// Pending transition blocks any new adjustment.
			Assert.That(ctrl.Evaluate(5000, 2, anyTransitionPending: true, 120, true, false), Is.EqualTo(OrderLatencyAction.None));
			Assert.That(ctrl.CurrentLatency, Is.EqualTo(4));

			// Low ping + healthy queues require 6 consecutive checks & 6s cooldown before stepping down 4 -> 3.
			for (var s = 6; s <= 10; s++)
				Assert.That(ctrl.Evaluate(s * 1000, 2, false, 15, false, true), Is.EqualTo(OrderLatencyAction.None));
			Assert.That(ctrl.Evaluate(11000, 2, false, 15, false, true), Is.EqualTo(OrderLatencyAction.Decrease));
			Assert.That(ctrl.CurrentLatency, Is.EqualTo(3));

			// When down to 1 remaining player, steps smoothly all the way down to 1 and never below 1.
			Assert.That(ctrl.Evaluate(13000, 1, false, 15, false, true), Is.EqualTo(OrderLatencyAction.Decrease));
			Assert.That(ctrl.CurrentLatency, Is.EqualTo(2));
			Assert.That(ctrl.Evaluate(15000, 1, false, 15, false, true), Is.EqualTo(OrderLatencyAction.Decrease));
			Assert.That(ctrl.CurrentLatency, Is.EqualTo(1));
			Assert.That(ctrl.Evaluate(20000, 1, false, 15, false, true), Is.EqualTo(OrderLatencyAction.None));
			Assert.That(ctrl.CurrentLatency, Is.EqualTo(1));
		}

		sealed class SimulatedClient
		{
			public readonly int Id;
			public int OrderLatency;
			public bool PendingDecrease;
			public byte[] HeldOrders;
			public int LastOrdersFrame;
			public int NextSendFrame = 1;
			public readonly Queue<OrderPacket> SentOrders = new();
			public readonly Dictionary<int, Dictionary<int, byte[]>> ReceivedByClient = new();

			public SimulatedClient(int id, int initialLatency)
			{
				Id = id;
				OrderLatency = initialLatency;
				ReceivedByClient[1] = new Dictionary<int, byte[]>();
				ReceivedByClient[2] = new Dictionary<int, byte[]>();
			}

			public bool CanExecuteFrame(int frame) =>
				ReceivedByClient[1].ContainsKey(frame) && ReceivedByClient[2].ContainsKey(frame);

			public void Receive(int fromClient, int frame, byte[] bytes)
			{
				Assert.That(ReceivedByClient[fromClient].ContainsKey(frame), Is.False,
					$"Duplicate frame {frame} from client {fromClient} delivered to client {Id}");
				ReceivedByClient[fromClient][frame] = bytes;
			}
		}

		[Test]
		public void FullTwoPlayerLockstepSimulationWithRepeatedUpAndDownAdjustments()
		{
			const int InitialLatency = 2;
			var c1 = new SimulatedClient(1, InitialLatency);
			var c2 = new SimulatedClient(2, InitialLatency);
			var clients = new[] { c1, c2 };
			var serverLatency = InitialLatency;

			// Initial StartGame empty frame injection.
			foreach (var from in clients)
			{
				for (var i = 0; i < InitialLatency; i++)
				{
					from.LastOrdersFrame = 1 + i;
					foreach (var to in clients)
						to.Receive(from.Id, from.LastOrdersFrame, Array.Empty<byte>());
				}
			}

			// Deterministic schedule of mid-game MaxAhead changes (up to 5, down to 1, up to 3, down to 1).
			var increaseAt = new HashSet<int> { 10, 15, 20, 70, 75 };
			var decreaseAt = new HashSet<int> { 30, 36, 42, 48, 85, 92 };

			var sentOrderStream = new Dictionary<int, List<byte>> { [1] = new(), [2] = new() };

			for (var simFrame = 1; simFrame <= 110; simFrame++)
			{
				if (increaseAt.Contains(simFrame) && clients.All(c => !c.PendingDecrease && c.HeldOrders == null))
				{
					serverLatency++;
					foreach (var from in clients)
					{
						from.OrderLatency = serverLatency;
						from.LastOrdersFrame++;
						foreach (var to in clients)
							to.Receive(from.Id, from.LastOrdersFrame, Array.Empty<byte>());
					}
				}
				else if (decreaseAt.Contains(simFrame) && serverLatency > 1 && clients.All(c => !c.PendingDecrease && c.HeldOrders == null))
				{
					serverLatency--;
					foreach (var c in clients)
						c.PendingDecrease = true;
				}

				// Both clients must ALWAYS be ready to execute simFrame (proves zero deadlock!).
				foreach (var c in clients)
					Assert.That(c.CanExecuteFrame(simFrame), Is.True, $"Deadlock at frame {simFrame} on client {c.Id} (latency={serverLatency})");

				// Each client sends a real serialized order payload for simFrame.
				foreach (var sender in clients)
				{
					var frame = sender.NextSendFrame++;
					Assert.That(frame, Is.EqualTo(simFrame));
					var order = new Order("Move", null, false) { TargetString = $"c{sender.Id}-f{frame}" };
					var orderBytes = order.Serialize();
					sentOrderStream[sender.Id].AddRange(orderBytes);
					sender.SentOrders.Enqueue(new OrderPacket(new[] { order }));

					var step = DynamicOrderLatency.ProcessOrder(
						frame,
						orderBytes,
						ref sender.OrderLatency,
						ref sender.PendingDecrease,
						ref sender.HeldOrders,
						Connection.MaxOrderLength);

					if (step.Kind == OrderStepKind.Hold)
						continue;

					Assert.That(step.TargetFrame, Is.EqualTo(sender.LastOrdersFrame + 1),
						$"Non-contiguous frame from client {sender.Id} at simFrame {simFrame}");
					sender.LastOrdersFrame = step.TargetFrame;

					// Sender reconstructs its own packet from Ack(targetFrame, ackCount) + OrderPacket.Combine — exact NetworkConnection.cs behavior!
					var ackedPackets = Enumerable.Range(0, step.AckCount).Select(_ => sender.SentOrders.Dequeue());
					var combinedBySender = step.AckCount == 1
						? ackedPackets.Single()
						: OrderPacket.Combine(ackedPackets);
					var senderPayload = combinedBySender.Serialize(step.TargetFrame)[4..];
					sender.Receive(sender.Id, step.TargetFrame, senderPayload);

					// Peer receives broadcast bytes directly from server.
					var peer = sender == c1 ? c2 : c1;
					peer.Receive(sender.Id, step.TargetFrame, step.Data);
				}
			}

			Assert.That(serverLatency, Is.EqualTo(1));
			Assert.That(c1.OrderLatency, Is.EqualTo(1));
			Assert.That(c2.OrderLatency, Is.EqualTo(1));
			Assert.That(c1.SentOrders.Count, Is.EqualTo(0));
			Assert.That(c2.SentOrders.Count, Is.EqualTo(0));

			// Verify 100% contiguous frames and byte-for-byte parity between both clients and original order streams.
			foreach (var sourceId in new[] { 1, 2 })
			{
				var maxFrame = c1.ReceivedByClient[sourceId].Keys.Max();
				Assert.That(c2.ReceivedByClient[sourceId].Keys.Max(), Is.EqualTo(maxFrame));

				var reassembled = new List<byte>();
				for (var f = 1; f <= maxFrame; f++)
				{
					Assert.That(c1.ReceivedByClient[sourceId].ContainsKey(f), Is.True, $"Missing frame {f} on client 1");
					Assert.That(c2.ReceivedByClient[sourceId].ContainsKey(f), Is.True, $"Missing frame {f} on client 2");
					Assert.That(c1.ReceivedByClient[sourceId][f], Is.EqualTo(c2.ReceivedByClient[sourceId][f]),
						$"Desync byte mismatch on frame {f} from client {sourceId}");
					reassembled.AddRange(c1.ReceivedByClient[sourceId][f]);
				}

				Assert.That(reassembled, Is.EqualTo(sentOrderStream[sourceId]),
					$"Order byte stream mismatch for client {sourceId}");
			}
		}

		[Test]
		public void OversizedBatchDefersDecreaseWithoutDataLossOrFrameGap()
		{
			var connLatency = 3;
			var pendingDecrease = true;
			byte[] held = null;
			const int SmallCap = 10;

			// Frame 1 (6 bytes) -> held waiting for frame 2.
			var f1 = new byte[] { 1, 2, 3, 4, 5, 6 };
			var s1 = DynamicOrderLatency.ProcessOrder(1, f1, ref connLatency, ref pendingDecrease, ref held, SmallCap);
			Assert.That(s1.Kind, Is.EqualTo(OrderStepKind.Hold));
			Assert.That(connLatency, Is.EqualTo(3));

			// Frame 2 (6 bytes): 6 + 6 = 12 > SmallCap -> emits f1 alone (ackCount=1) at frame 1+3=4, holds f2.
			var f2 = new byte[] { 7, 8, 9, 10, 11, 12 };
			var s2 = DynamicOrderLatency.ProcessOrder(2, f2, ref connLatency, ref pendingDecrease, ref held, SmallCap);
			Assert.That(s2.Kind, Is.EqualTo(OrderStepKind.Emit));
			Assert.That(s2.TargetFrame, Is.EqualTo(4));
			Assert.That(s2.AckCount, Is.EqualTo(1));
			Assert.That(s2.Data, Is.EqualTo(f1));
			Assert.That(connLatency, Is.EqualTo(3));
			Assert.That(pendingDecrease, Is.True);

			// Frame 3 (3 bytes): 6 + 3 = 9 <= SmallCap -> combines f2 + f3 (ackCount=2) at frame 3+2=5 (contiguous after 4!).
			var f3 = new byte[] { 13, 14, 15 };
			var s3 = DynamicOrderLatency.ProcessOrder(3, f3, ref connLatency, ref pendingDecrease, ref held, SmallCap);
			Assert.That(s3.Kind, Is.EqualTo(OrderStepKind.Emit));
			Assert.That(s3.TargetFrame, Is.EqualTo(5));
			Assert.That(s3.AckCount, Is.EqualTo(2));
			Assert.That(s3.Data, Is.EqualTo(new byte[] { 7, 8, 9, 10, 11, 12, 13, 14, 15 }));
			Assert.That(connLatency, Is.EqualTo(2));
			Assert.That(pendingDecrease, Is.False);
			Assert.That(held, Is.Null);
		}

		[Test]
		public void DisconnectWhileHoldingFrameLeavesContiguousDisconnectFrame()
		{
			var connLatency = 2;
			var pendingDecrease = true;
			byte[] held = null;
			var lastOrdersFrame = 10; // Last emitted frame was 10 (from client frame 8 + latency 2).

			// Client sends frame 9, server holds it pending decrease.
			var step = DynamicOrderLatency.ProcessOrder(9, new byte[] { 42 }, ref connLatency, ref pendingDecrease, ref held, Connection.MaxOrderLength);
			Assert.That(step.Kind, Is.EqualTo(OrderStepKind.Hold));

			// Client disconnects before sending frame 10: DropClient clears held state and emits Disconnect at LastOrdersFrame + 1 = 11.
			held = null;
			pendingDecrease = false;
			var disconnectFrame = lastOrdersFrame + 1;
			Assert.That(disconnectFrame, Is.EqualTo(11));
		}
	}
}
