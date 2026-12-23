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
using System.Numerics;

namespace OpenRA.Mods.RA2.Traits
{
	public static class RocketeerTiming
	{
		// Native match speed5 is internal1: timeGetTime() >> 4, matching the 16 ms RA2 Reference tick.
		public static int Frame(int tick, int step) { return (int)((long)tick * step / 16); }
		public static bool IsStep(int tick, int step) { return tick == 0 || Frame(tick, step) != Frame(tick - 1, step); }
		public static int Frame(World world) { return Frame(world.WorldTick, 16); }
		public static bool IsStep(World world) { return IsStep(world.WorldTick, 16); }
	}

	// Invisible3 zero-speed projectile branch: gravity tick, terrain/bridge collision, and air-snap detonation.
	internal sealed class NativeInvisible3
	{
		// Cell floor: initialized coefficient table, in 104/256-lepton units.
		static readonly int[,] Slopes =
		{
			{ 1, 0, 0, 104 }, { 0, 1, 0, 104 }, { -1, 0, 104, 104 }, { 0, -1, 104, 104 },
			{ 1, 1, -104, 104 }, { -1, 1, 0, 104 }, { -1, -1, 104, 104 }, { 1, -1, 0, 104 },
			{ 1, 1, 0, 104 }, { -1, 1, 104, 104 }, { -1, -1, 208, 104 }, { 1, -1, 104, 104 },
			{ 1, 1, 0, 208 }, { -1, 1, 104, 208 }, { -1, -1, 208, 208 }, { 1, -1, 104, 208 },
			{ 0, 0, 52, 52 }, { 0, 0, 52, 52 }, { 0, 0, 52, 52 }, { 0, 0, 52, 52 }
		};

		internal static int Floor(int level, int ramp, JumpjetPosition position)
		{
			if (ramp == 0) return level * 104;
			if (ramp < 0 || ramp > 20) throw new ArgumentOutOfRangeException(nameof(ramp));
			var i = ramp - 1;
			var offset = ((position.X & 255) * Slopes[i, 0] + (position.Y & 255) * Slopes[i, 1]) * 104 + Slopes[i, 2] * 256;
			return level * 104 + Math.Clamp(offset, 0, Slopes[i, 3] * 256) / 256;
		}

		internal JumpjetPosition Position { get; private set; }
		internal int Velocity { get; private set; }
		internal NativeInvisible3(JumpjetPosition position) { Position = position; }

		internal bool Tick(int floor, JumpjetPosition? target, int targetFloor, bool targetGroundLayer, out JumpjetPosition impact, int? bridgePlane = null)
		{
			var previous = Position;
			Velocity -= 6;
			var next = previous.Z + Velocity;
			var groundHit = next < floor;
			var bridgeHit = bridgePlane.HasValue && previous.Z >= bridgePlane.Value && next < bridgePlane.Value;
			if (bridgeHit) next = bridgePlane.Value;
			Position = new JumpjetPosition(previous.X, previous.Y, groundHit ? floor : next);
			var nearGround = previous.Z - floor < 10 && -Velocity < 10;
			var targetDistance = target.HasValue ? Distance(Position, target.Value) : int.MaxValue;
			var airHit = target.HasValue && target.Value.Z - targetFloor >= 208 && targetDistance < 128;
			impact = Position;
			if (!groundHit && !bridgeHit && !nearGround && !airHit) return false;

			// An airborne target on layer2 still uses the 42-lepton snap gate.
			if (target.HasValue && (targetDistance < 42 || airHit && !targetGroundLayer)) impact = target.Value;
			return true;
		}

		static int Distance(JumpjetPosition a, JumpjetPosition b)
		{
			var x = (double)a.X - b.X;
			var y = (double)a.Y - b.Y;
			var z = (double)a.Z - b.Z;
			return (int)JumpjetMath.Sqrt(x * x + y * y + z * z);
		}
	}

	internal static class NativeRocketeerDamage
	{
		// WarheadType reader: 40 * binary .01, rounded toward zero.
		static readonly double[] Verses = { 1, 1, .7, .6, .39999999999999997, .39999999999999997, .75, .5, .25, 1, 1 };
		internal static int ApplyProne(int raw, bool prone) { return raw > 0 && prone ? Math.Max(1, raw / 2) : raw; }

		internal static int ApplyFirepower(int raw, double house, double personal, bool firepower)
		{
			if (raw <= 0) return raw;
			var (significand, shift) = Product(house, personal);
			var scaled = significand * raw;
			var amount = (int)(shift < 0 ? scaled >> -shift : scaled << shift);
			return firepower ? RocketeerArmament.MultiplyTruncate(amount, 1.1f, 0) : amount;
		}

		internal static int ApplyDefense(int raw, double house, double personal, bool stronger)
		{
			if (raw < 0) return raw;
			var (significand, shift) = Product(house, personal);
			var amount = (int)(shift < 0 ? (new BigInteger(raw) << -shift) / significand : raw / (significand << shift));
			if (stronger) amount = (int)((long)amount * 2 / 3);
			return Math.Max(1, amount);
		}

		// x87 precision=53, rounding toward zero: round the product before the following operation.
		static (BigInteger Significand, int Shift) Product(double a, double b)
		{
			var first = BitConverter.DoubleToInt64Bits(a);
			var second = BitConverter.DoubleToInt64Bits(b);
			var exponentA = (int)((first >> 52) & 2047);
			var exponentB = (int)((second >> 52) & 2047);
			var product = new BigInteger((first & 0xfffffffffffffL) | (exponentA == 0 ? 0 : 1L << 52))
				* ((second & 0xfffffffffffffL) | (exponentB == 0 ? 0 : 1L << 52));
			var bytes = product.ToByteArray(isUnsigned: true, isBigEndian: true);
			var discard = Math.Max(0, (bytes.Length - 1) * 8 + 32 - BitOperations.LeadingZeroCount((uint)bytes[0]) - 53);
			var shift = (exponentA == 0 ? -1074 : exponentA - 1075) + (exponentB == 0 ? -1074 : exponentB - 1075) + discard;
			return (product >> discard, shift);
		}

		// DamageArea: SSA visits its impact cell only; building tolerance is directional.
		internal static int ImpactDistance(JumpjetPosition origin, JumpjetPosition position, JumpjetPosition cellCenter, int kind, bool inAir)
		{
			if (kind == 6 && origin.Z - cellCenter.Z <= 208) return 0;
			var target = kind == 6 ? cellCenter : position;
			var x = (double)origin.X - target.X;
			var y = (double)origin.Y - target.Y;
			var z = (double)origin.Z - target.Z;
			var distance = (int)JumpjetMath.Sqrt(x * x + y * y + z * z);
			if (kind == 6) distance -= 208;
			return kind == 2 && inAir ? distance / 2 : distance;
		}

		// SSA: CellSpread=0, PercentAtMax=1. DamageArea has already accepted distance zero.
		internal static int ApplyVerses(int raw, int armor)
		{
			if ((uint)armor >= Verses.Length) throw new ArgumentOutOfRangeException(nameof(armor));
			if (raw <= 0) return raw;
			return Math.Min(10000, RocketeerArmament.MultiplyTruncate(raw, Verses[armor], 0));
		}
	}

	// RA2 1.006 Infantry_AI/Firing_AI/Animation_AI/Movement_AI, in original 48ms frames.
	internal sealed class NativeRocketeerFiringCycle
	{
		internal int Action { get; private set; }
		internal int Stage { get; private set; }
		internal bool Pending { get; private set; }
		internal bool StartedThisTick { get; private set; }
		int stageStarted;
		internal int Hash => unchecked(((Action * 397 ^ Stage) * 397 ^ stageStarted) * 397 ^ (Pending ? 1 : 0));
		internal int[] Capture() { return new[] { Action, Stage, stageStarted, Pending ? 1 : 0 }; }

		internal void Restore(int[] state)
		{
			Action = state[0];
			Stage = state[1];
			stageStarted = state[2];
			Pending = state[3] != 0;
		}

		internal NativeRocketeerFiringCycle(int action) { Action = action; }
		int Rate => Action == 3 ? 3 : Action == 23 ? 2 : Action == 24 || Action == 26 ? 1 : 0;
		int Count => Action == 0 ? 1 : 6;

		void SetAction(int action, int frame)
		{
			// DoAction retains the stage/timer when the action is unchanged, even with force=true.
			if (Action == action) return;
			Action = action;
			Stage = 0;
			stageStarted = frame;
		}

		internal bool Tick(int frame, bool hasTarget, bool canFire, bool moving, bool movingNow, double speedFraction)
		{
			StartedThisTick = false;
			if (Rate != 0 && frame - stageStarted >= Rate)
			{
				Stage++;
				stageStarted = frame;
			}

			// Infantry_AI cancels pending fire on a zero-rate animation before Firing_AI.
			if (Pending && Rate == 0)
			{
				Pending = false;
				SetAction(0, frame);
			}

			var fired = false;
			if (!hasTarget) Pending = false;
			else
			{
				if (!Pending && canFire)
				{
					StartedThisTick = true;
					SetAction(26, frame);
					Pending = true;
				}

				if (Pending && Stage == 2)
				{
					Pending = false;
					fired = canFire;
					if (!canFire) SetAction(0, frame);
				}
			}

			if (Stage >= Count) SetAction(moving && speedFraction > .1 ? 3 : 0, frame);
			if (movingNow)
			{
				if (!Pending) SetAction(speedFraction > .8 ? 24 : 23, frame);
			}
			else if (Action == 3 || Action == 24 || Action == 23) SetAction(0, frame);
			return fired;
		}
	}
}
