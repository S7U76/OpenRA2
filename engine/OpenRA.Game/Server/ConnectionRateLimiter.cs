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
using System.Diagnostics;

namespace OpenRA.Server
{
	public enum RateLimitResult
	{
		Allowed,
		Throttled,
		DroppedForAbuse
	}

	public sealed class ConnectionRateLimiter
	{
		readonly int refillRatePerSecond;
		readonly int maxTokens;
		readonly int maxViolations;

		readonly object sync = new();
		double currentTokens;
		long lastRefillTicks;
		int violationCount;

		public int CurrentViolations => violationCount;
		public double AvailableTokens => currentTokens;

		public ConnectionRateLimiter(int packetsPerSecond, int burstAllowance, int maxViolations)
		{
			if (packetsPerSecond <= 0)
				throw new ArgumentOutOfRangeException(nameof(packetsPerSecond), "Packets per second must be greater than zero.");

			if (burstAllowance <= 0)
				throw new ArgumentOutOfRangeException(nameof(burstAllowance), "Burst allowance must be greater than zero.");

			if (maxViolations <= 0)
				throw new ArgumentOutOfRangeException(nameof(maxViolations), "Max violations must be greater than zero.");

			refillRatePerSecond = packetsPerSecond;
			maxTokens = burstAllowance;
			this.maxViolations = maxViolations;

			currentTokens = burstAllowance;
			lastRefillTicks = Stopwatch.GetTimestamp();
		}

		public RateLimitResult CheckPacket(long timestampTicks = -1)
		{
			lock (sync)
			{
				var now = timestampTicks >= 0 ? timestampTicks : Stopwatch.GetTimestamp();
				var elapsedSeconds = (double)(now - lastRefillTicks) / Stopwatch.Frequency;

				if (elapsedSeconds < 0)
				{
					lastRefillTicks = now;
					elapsedSeconds = 0;
				}

				if (elapsedSeconds > 0)
				{
					currentTokens = Math.Min(maxTokens, currentTokens + elapsedSeconds * refillRatePerSecond);
					lastRefillTicks = now;
				}

				if (currentTokens >= 1.0)
				{
					currentTokens -= 1.0;
					violationCount = 0;
					return RateLimitResult.Allowed;
				}

				violationCount++;
				if (violationCount >= maxViolations)
					return RateLimitResult.DroppedForAbuse;

				return RateLimitResult.Throttled;
			}
		}

		public void Reset()
		{
			lock (sync)
			{
				currentTokens = maxTokens;
				lastRefillTicks = Stopwatch.GetTimestamp();
				violationCount = 0;
			}
		}

		public void RefundPacket()
		{
			lock (sync)
				currentTokens = Math.Min(maxTokens, currentTokens + 1);
		}
	}
}
