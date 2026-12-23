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

namespace OpenRA.Mods.Common.Pathfinder
{
	internal struct Ra2DriveBudget
	{
		const int PointCost = 7;
		const int ProjectionScale = 4;
		const int FullSpeed = 1000;
		const int SlowSpeed = 300;
		const int Acceleration = 30;

		int remainder;
		int projectionRemainder;
		int speedFactor;

		public int Accelerate(int budget, int baseBudget, bool nearDestination)
		{
			speedFactor = nearDestination
				? Math.Max(SlowSpeed, speedFactor - 2 * baseBudget)
				: Math.Min(FullSpeed, speedFactor + Acceleration);
			return (int)((long)budget * speedFactor / FullSpeed);
		}

		public int Advance(int budget, bool diagonal)
		{
			if (budget <= 0)
				return 0;

			// In quarter WDist units a straight point is 11 leptons, or
			// eight leptons on each isometric axis for a diagonal point.
			var spacing = diagonal ? 181 : 176;
			var previousOffset = spacing * remainder / PointCost;
			var available = budget + remainder;
			var points = (available - 1) / PointCost;
			remainder = available - points * PointCost;

			var distance = points * spacing + spacing * remainder / PointCost - previousOffset;
			return Math.DivRem(distance + projectionRemainder, ProjectionScale, out projectionRemainder);
		}

		public WPos StraightPosition(WPos from, WPos to, int progress, bool diagonal)
		{
			var distance = progress * ProjectionScale + projectionRemainder;
			var numerator = diagonal ? distance * 8 : distance;
			var denominator = diagonal ? 181 : 16;
			var leptons = Math.DivRem(numerator, denominator, out var fraction);

			// A point is still pending when the balance is exactly its cost.
			if (remainder == PointCost && fraction == 0 && leptons > 0)
				leptons--;

			var axisScale = diagonal ? 1448 : 724;
			return new WPos(from.X + ((Math.Sign(to.X - from.X) * leptons * axisScale) >> 8),
				from.Y + ((Math.Sign(to.Y - from.Y) * leptons * axisScale) >> 8), from.Z);
		}
	}

	internal struct Ra2StraightDriveTrack
	{
		const int PointCost = 7;
		const int PointSpacing = 11;
		const int End = 256;
		const int LastPoint = End / PointSpacing;

		int point;
		public int Position { get; private set; }
		public int Balance { get; private set; }

		public Ra2StraightDriveTrack(int balance) : this()
		{
			Balance = balance;
		}

		public bool Advance(int amount)
		{
			Balance += amount;
			while (Balance > PointCost)
			{
				Balance -= PointCost;
				if (point == LastPoint)
				{
					// The end marker costs a point, then refunds the unused part of that point.
					Balance += (PointSpacing - (End - Position)) * PointCost / PointSpacing;
					Position = End;
					return true;
				}

				Position = ++point * PointSpacing;
			}

			if (point < LastPoint && Balance > 0)
			{
				// classic RA2 stores the fraction as a single rounded toward zero.
				var ratio = Balance / (double)PointCost;
				var fraction = (float)ratio;
				if (fraction > ratio)
					fraction = MathF.BitDecrement(fraction);

				Position += (int)(((point + 1) * PointSpacing - Position) * (double)fraction);
			}

			return false;
		}
	}
}
