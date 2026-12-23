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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Network;
using OpenRA.Server;

namespace OpenRA.Test
{
	[TestFixture]
	public class UncappedSpeedTest
	{
		static void Set(object instance, string name, object value)
		{
			instance.GetType().GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).SetValue(instance, value);
		}

		static OrderManager Create(bool uncapped, bool replay = false)
		{
			var manager = (OrderManager)RuntimeHelpers.GetUninitializedObject(typeof(OrderManager));
			var world = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
			var speed = FieldLoader.Load<GameSpeed>(new MiniYaml("", MiniYaml.FromString(
				$"Name: test\nTimestep: 20\nOrderLatency: 6\nUncapped: {uncapped}")));
			Set(world, "GameSpeed", speed);
			Set(world, "Timestep", speed.Timestep);
			Set(world, "ReplayTimestep", speed.Timestep);
			Set(world, "OrderManager", manager);
			Set(manager, "GameSaveLastFrame", -1);
			Set(manager, "tickScale", 1f);
			if (replay)
				Set(manager, "<Connection>k__BackingField", RuntimeHelpers.GetUninitializedObject(typeof(ReplayConnection)));
			manager.World = world;
			return manager;
		}

		[Test]
		public void UncappedGameKeepsPositiveNominalTimestep()
		{
			var manager = Create(true);
			Assert.That(manager.Uncapped, Is.True);
			Assert.That(manager.SuggestedTimestep, Is.EqualTo(20));
			manager.World.SetLocalPauseState(true);
			Assert.That(manager.Uncapped, Is.False);
			manager.World.SetLocalPauseState(false);
			Assert.That(manager.Uncapped, Is.True);
			Set(manager, "GameSaveLastFrame", 10);
			Assert.That(manager.Uncapped, Is.False);
			Assert.That(manager.SuggestedTimestep, Is.EqualTo(1));
		}

		[Test]
		public void ReplayPauseAndPlaybackSpeedsRemainEffective()
		{
			var manager = Create(true, true);
			Assert.That(manager.Uncapped, Is.True);
			foreach (var timestep in new[] { 0, 10, 40, 80 })
			{
				manager.World.ReplayTimestep = timestep;
				Assert.That(manager.Uncapped, Is.False);
				Assert.That(manager.SuggestedTimestep, Is.EqualTo(timestep));
			}
			manager.World.ReplayTimestep = 20;
			Assert.That(manager.Uncapped, Is.True);
		}

		[Test]
		public void ExistingSpeedsAndLobbyRemainCapped()
		{
			var manager = Create(false);
			Assert.That(manager.Uncapped, Is.False);
			Assert.That(manager.SuggestedTimestep, Is.EqualTo(20));
			manager.World = null;
			Assert.That(manager.Uncapped, Is.False);
		}

		[Test]
		public void ProcessedFramesDoNotExhaustFloodBudget()
		{
			var limiter = new ConnectionRateLimiter(80, 150, 20);
			for (var frame = 0; frame < 2000; frame++)
			{
				Assert.That(limiter.CheckPacket(0), Is.EqualTo(RateLimitResult.Allowed));
				limiter.RefundPacket();
			}
			Assert.That(limiter.AvailableTokens, Is.EqualTo(150));
			for (var packet = 0; packet < 150; packet++)
				Assert.That(limiter.CheckPacket(0), Is.EqualTo(RateLimitResult.Allowed));
			Assert.That(limiter.CheckPacket(0), Is.EqualTo(RateLimitResult.Throttled));
		}

		[Test]
		public void ServerCreditsOnlySequentialUncappedFrames()
		{
			var server = (OpenRA.Server.Server)RuntimeHelpers.GetUninitializedObject(typeof(OpenRA.Server.Server));
			var connection = (OpenRA.Server.Connection)RuntimeHelpers.GetUninitializedObject(typeof(OpenRA.Server.Connection));
			var limiter = new ConnectionRateLimiter(80, 150, 20);
			Set(connection, "PlayerIndex", 1);
			Set(connection, "RateLimiter", limiter);
			using var sendQueue = new BlockingCollection<byte[]>();
			Set(connection, "sendQueue", sendQueue);
			connection.Validated = true;
			connection.LastOrdersFrame = 6;
			Set(server, "Conns", new List<OpenRA.Server.Connection> { connection });
			Set(server, "<Uncapped>k__BackingField", true);
			server.State = ServerState.GameStarted;
			server.OrderLatency = 6;
			var buffer = new OrderBuffer();
			buffer.Start(Create(true).World.GameSpeed, new[] { 1 });
			Set(server, "orderBuffer", buffer);
			for (var frame = 1; frame <= 2000; frame++)
			{
				Assert.That(limiter.CheckPacket(0), Is.EqualTo(RateLimitResult.Allowed));
				server.ReceiveOrders(connection, frame, Array.Empty<byte>());
			}
			Assert.That(limiter.AvailableTokens, Is.EqualTo(150));
			Assert.That(connection.LastOrdersFrame, Is.EqualTo(2006));
			foreach (var invalid in new[] { 2000, 100000, 1999 })
			{
				limiter.CheckPacket(0);
				server.ReceiveOrders(connection, invalid, Array.Empty<byte>());
			}
			Assert.That(limiter.AvailableTokens, Is.EqualTo(147));
			Assert.That(connection.LastOrdersFrame, Is.EqualTo(2006));
		}
	}
}
