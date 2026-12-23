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

namespace OpenRA.Server
{
	public enum OrderLatencyAction
	{
		None,
		Increase,
		Decrease
	}

	public enum OrderStepKind
	{
		Hold,
		Emit
	}

	public readonly struct OrderStepResult
	{
		public readonly OrderStepKind Kind;
		public readonly int TargetFrame;
		public readonly byte AckCount;
		public readonly byte[] Data;

		public OrderStepResult(OrderStepKind kind, int targetFrame, byte ackCount, byte[] data)
		{
			Kind = kind;
			TargetFrame = targetFrame;
			AckCount = ackCount;
			Data = data;
		}
	}

	public sealed class DynamicOrderLatency
	{
		public const int MinLatency = 1;
		public const int DefaultMaxLatency = 8;
		const int InitialMultiplayerCap = 3;
		const int JitterMarginMs = 8;
		const int EvaluationIntervalMs = 1000;
		const int IncreaseHoldChecks = 2;
		const int DecreaseHoldChecks = 6;
		const int IncreaseCooldownMs = 2000;
		const int DecreaseCooldownMs = 6000;

		readonly int timestep;
		readonly int maxLatency;
		long nextEvalMs;
		long lastChangeMs;
		int highStreak;
		int lowStreak;

		public int CurrentLatency { get; private set; }

		public DynamicOrderLatency(int timestep, int initialLatency, int maxLatency, long startTimeMs = 0)
		{
			this.timestep = Math.Max(1, timestep);
			this.maxLatency = Math.Max(MinLatency, maxLatency);
			CurrentLatency = Math.Clamp(initialLatency, MinLatency, this.maxLatency);
			lastChangeMs = startTimeMs;
			nextEvalMs = startTimeMs + EvaluationIntervalMs;
		}

		public static int ComputeMaxLatency(int configuredOrderLatency)
		{
			return Math.Max(DefaultMaxLatency, Math.Max(MinLatency, configuredOrderLatency));
		}

		public static int ComputeRecentPingMs(int[] pingHistory)
		{
			if (pingHistory == null || pingHistory.Length == 0)
				return -1;

			var count = Math.Min(3, pingHistory.Length);
			var sum = 0L;
			for (var i = pingHistory.Length - count; i < pingHistory.Length; i++)
				sum += Math.Max(0, pingHistory[i]);

			return (int)(sum / count);
		}

		public static int ComputeInitialLatency(
			bool isLocalServer,
			int validatedPlayerCount,
			int maxLobbyPingMs,
			int timestep,
			int configuredOrderLatency)
		{
			if (isLocalServer || validatedPlayerCount <= 1)
				return MinLatency;

			var cap = Math.Min(InitialMultiplayerCap, Math.Max(MinLatency, configuredOrderLatency));
			if (maxLobbyPingMs < 0)
				return Math.Min(2, cap);

			var desired = ComputeTargetFromPing(maxLobbyPingMs, timestep, MinLatency, cap);
			return Math.Clamp(desired, MinLatency, cap);
		}

		public static int ComputeTargetFromPing(int maxPingMs, int timestep, int minLatency, int maxLatency)
		{
			if (timestep <= 0)
				return minLatency;

			var effectiveMs = Math.Max(0, maxPingMs) + JitterMarginMs;
			var frames = (effectiveMs + timestep - 1) / timestep;
			return Math.Clamp(frames, minLatency, maxLatency);
		}

		public OrderLatencyAction Evaluate(
			long nowMs,
			int validatedPlayerCount,
			bool anyTransitionPending,
			int maxRecentPingMs,
			bool anyQueueStarved,
			bool allQueuesHealthy)
		{
			if (nowMs < nextEvalMs)
				return OrderLatencyAction.None;

			nextEvalMs = nowMs + EvaluationIntervalMs;

			if (anyTransitionPending)
				return OrderLatencyAction.None;

			// If only one human player remains in an online session, step down smoothly to 1 (Skirmish speed).
			if (validatedPlayerCount <= 1)
			{
				highStreak = 0;
				if (CurrentLatency > MinLatency && nowMs - lastChangeMs >= IncreaseCooldownMs)
				{
					CurrentLatency--;
					lastChangeMs = nowMs;
					lowStreak = 0;
					return OrderLatencyAction.Decrease;
				}

				return OrderLatencyAction.None;
			}

			var desired = maxRecentPingMs >= 0
				? ComputeTargetFromPing(maxRecentPingMs, timestep, MinLatency, maxLatency)
				: CurrentLatency;

			if (anyQueueStarved && CurrentLatency < maxLatency)
				desired = Math.Max(desired, CurrentLatency + 1);

			if (desired > CurrentLatency && CurrentLatency < maxLatency)
			{
				highStreak++;
				lowStreak = 0;
				if (highStreak >= IncreaseHoldChecks && nowMs - lastChangeMs >= IncreaseCooldownMs)
				{
					CurrentLatency++;
					lastChangeMs = nowMs;
					highStreak = 0;
					return OrderLatencyAction.Increase;
				}
			}
			else if (desired < CurrentLatency && CurrentLatency > MinLatency && allQueuesHealthy && !anyQueueStarved)
			{
				lowStreak++;
				highStreak = 0;
				if (lowStreak >= DecreaseHoldChecks && nowMs - lastChangeMs >= DecreaseCooldownMs)
				{
					CurrentLatency--;
					lastChangeMs = nowMs;
					lowStreak = 0;
					return OrderLatencyAction.Decrease;
				}
			}
			else
			{
				highStreak = 0;
				lowStreak = 0;
			}

			return OrderLatencyAction.None;
		}

		public static OrderStepResult ProcessOrder(
			int incomingFrame,
			byte[] data,
			ref int connOrderLatency,
			ref bool pendingDecrease,
			ref byte[] heldOrders,
			int maxOrderLength)
		{
			if (heldOrders != null)
			{
				var combinedLen = heldOrders.Length + data.Length;
				if (combinedLen <= maxOrderLength)
				{
					var combined = ConcatBytes(heldOrders, data);
					heldOrders = null;
					pendingDecrease = false;
					connOrderLatency--;
					var targetFrame = incomingFrame + connOrderLatency;
					return new OrderStepResult(OrderStepKind.Emit, targetFrame, 2, combined);
				}

				// Oversized combined batch: emit the held frame alone with ackCount=1 and keep pendingDecrease
				// active with the new frame held for the next tick so no order bytes are ever dropped or overflowed.
				var emitted = heldOrders;
				heldOrders = data;
				var emittedFrame = (incomingFrame - 1) + connOrderLatency;
				return new OrderStepResult(OrderStepKind.Emit, emittedFrame, 1, emitted);
			}

			if (pendingDecrease && connOrderLatency > MinLatency)
			{
				heldOrders = data;
				return new OrderStepResult(OrderStepKind.Hold, 0, 0, null);
			}

			pendingDecrease = false;
			return new OrderStepResult(OrderStepKind.Emit, incomingFrame + connOrderLatency, 1, data);
		}

		public static byte[] ConcatBytes(byte[] first, byte[] second)
		{
			if (first.Length == 0)
				return second;
			if (second.Length == 0)
				return first;

			var combined = new byte[first.Length + second.Length];
			Buffer.BlockCopy(first, 0, combined, 0, first.Length);
			Buffer.BlockCopy(second, 0, combined, first.Length, second.Length);
			return combined;
		}
	}
}
