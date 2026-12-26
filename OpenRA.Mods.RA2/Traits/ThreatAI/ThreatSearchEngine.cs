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
using System.Numerics;
using System.Runtime.CompilerServices;

namespace OpenRA.Mods.RA2.Traits
{
	// RA2 1.006TUC; isolated from the host world RNG by user approval.
	public sealed class NativeHouseRandom : ISync
	{
		static readonly ConditionalWeakTable<World, NativeHouseRandom> Worlds = new();
		internal static NativeHouseRandom For(World world)
		{
			return Worlds.GetValue(world, w => new NativeHouseRandom(w.LobbyInfo.GlobalSettings.RandomSeed));
		}

		static readonly uint[] C1 = { 0xBAA96887, 0x1E17D32C, 0x03BCDC3C, 0x0F33D1B2 };
		static readonly uint[] C2 = { 0x4B0F3B58, 0xE874F0C3, 0x6955C5A6, 0x55A7CA46 };
		readonly uint[] words = new uint[250];
		int first, second = 103;
		[Sync] public int StateHash { get; private set; }

		public NativeHouseRandom(int matchSeed)
		{
			unchecked
			{
				for (uint n = 0; n < words.Length; n++)
				{
					var left = (uint)matchSeed;
					var right = n;
					for (var round = 0; round < 4; round++)
					{
						var x = right ^ C1[round];
						var high = (int)x >> 16;
						var low = (int)(x & 65535);
						var square = ~(high * high) + low * low;
						var next = (((uint)(square >> 16 | square << 16) ^ C2[round]) + (uint)(high * low)) ^ left;
						left = right;
						right = next;
					}

					words[n] = right;
				}
			}

			UpdateHash();
		}

		uint Next()
		{
			var value = words[first] ^= words[second];
			if (++first == words.Length) first = 0;
			if (++second == words.Length) second = 0;
			return value;
		}

		public int NextHouseInterval()
		{
			uint value;
			do value = Next() & 7; while (value > 6);
			UpdateHash();
			return 106 + (int)value;
		}

		void UpdateHash()
		{
			var hash = unchecked(first * 397 ^ second);
			foreach (var word in words) hash = unchecked(hash * 397 ^ (int)word);
			StateHash = hash;
		}

		public (uint[] Words, int First, int Second) Capture()
		{
			return ((uint[])words.Clone(), first, second);
		}

		public void Restore(uint[] values, int firstIndex, int secondIndex)
		{
			if (values.Length != words.Length || firstIndex < 0 || firstIndex >= words.Length
				|| secondIndex < 0 || secondIndex >= words.Length)
				throw new ArgumentException("Invalid native House RNG snapshot.");
			Array.Copy(values, words, words.Length);
			first = firstIndex;
			second = secondIndex;
			UpdateHash();
		}
	}

	// TechnoClass::Greatest_Threat: armed Rocketeer scan, without DistributedFire or wall attacks.
	internal static class NativeThreatSearch
	{
		internal interface IThreatCellScanner
		{
			int? ScoreAir(in RocketeerAirTracker.AirEntry entry);
			(Actor Actor, int Score) ScanGroundCell(CPos cell);
		}

		internal interface ICellCandidateScorer
		{
			int Kind(Actor actor);
			bool IsAllied(Actor actor);
			int? Score(Actor actor);
		}

		struct AirBestVisitor<TScanner> : RocketeerAirTracker.IAirEntryVisitor
			where TScanner : struct, IThreatCellScanner
		{
			public TScanner Scanner;
			public Actor Best;
			public int BestScore;

			public void Visit(in RocketeerAirTracker.AirEntry entry)
			{
				var score = Scanner.ScoreAir(in entry);
				if (score.HasValue && score.Value > BestScore)
				{
					Best = entry.Actor;
					BestScore = score.Value;
				}
			}
		}

		[ThreadStatic]
		static List<Actor> scratchContents;

		internal static (Actor Actor, int Score) FindInCell<TScorer>(Actor self, OpenRA.Traits.ActorMapInfluenceNode head, ref TScorer scorer)
			where TScorer : struct, ICellCandidateScorer
		{
			if (head == null)
				return (null, 0);

			if (head.Next == null)
			{
				var a = head.Actor;
				if (a == self || scorer.IsAllied(a) || scorer.Kind(a) == 0)
					return (null, 0);

				var singleScore = scorer.Score(a);
				return singleScore.HasValue ? (a, singleScore.Value) : (null, 0);
			}

			var anyNonAllied = false;
			for (var node = head; node != null; node = node.Next)
			{
				var a = node.Actor;
				if (a != self && !scorer.IsAllied(a))
				{
					anyNonAllied = true;
					break;
				}
			}

			if (!anyNonAllied)
				return (null, 0);

			var contents = scratchContents ??= new List<Actor>(8);
			contents.Clear();
			for (var node = head; node != null; node = node.Next)
				contents.Add(node.Actor);

			return SelectFromScratch(self, contents, ref scorer);
		}

		internal static (Actor Actor, int Score) FindInCell<TScorer>(Actor self, OpenRA.Traits.ActorsAtEnumerable actors, ref TScorer scorer)
			where TScorer : struct, ICellCandidateScorer
		{
			var contents = scratchContents ??= new List<Actor>(8);
			contents.Clear();
			var anyNonAllied = false;
			foreach (var a in actors)
			{
				contents.Add(a);
				if (a != self && !scorer.IsAllied(a))
					anyNonAllied = true;
			}

			if (contents.Count == 0 || !anyNonAllied)
				return (null, 0);

			return SelectFromScratch(self, contents, ref scorer);
		}

		internal static (Actor Actor, int Score) FindInCell<TScorer>(Actor self, List<Actor> actors, ref TScorer scorer)
			where TScorer : struct, ICellCandidateScorer
		{
			var count = actors.Count;
			if (count == 0)
				return (null, 0);

			var anyNonAllied = false;
			for (var i = 0; i < count; i++)
			{
				var a = actors[i];
				if (a != self && !scorer.IsAllied(a))
				{
					anyNonAllied = true;
					break;
				}
			}

			if (!anyNonAllied)
				return (null, 0);

			return SelectFromScratch(self, actors, ref scorer);
		}

		static (Actor Actor, int Score) SelectFromScratch<TScorer>(Actor self, List<Actor> contents, ref TScorer scorer)
			where TScorer : struct, ICellCandidateScorer
		{
			Actor candidate = null;
			var foundHostile = false;
			var count = contents.Count;
			for (var i = 0; i < count; i++)
			{
				var actor = contents[i];
				var actorKind = scorer.Kind(actor);
				if (actorKind == 6) continue;
				if (actor == self) continue;
				candidate = actorKind == 0 ? null : actor;
				if (candidate != null && !scorer.IsAllied(candidate))
				{
					foundHostile = true;
					break;
				}
			}

			if (!foundHostile)
			{
				for (var i = count - 1; i >= 0; i--)
				{
					var actor = contents[i];
					if (scorer.Kind(actor) != 6) continue;
					if (actor == self) continue;
					candidate = actor;
					if (!scorer.IsAllied(candidate)) break;
				}
			}

			if (candidate == null || scorer.IsAllied(candidate)) return (null, 0);
			var value = scorer.Score(candidate);
			return value.HasValue ? (candidate, value.Value) : (null, 0);
		}

		internal static Actor Find<TScanner>(CPos center, int radius, RocketeerAirTracker airTracker, ref TScanner scanner, bool airOnly = false)
			where TScanner : struct, IThreatCellScanner
		{
			Actor best = null;
			var bestScore = -1;
			if (airTracker != null)
			{
				var visitor = new AirBestVisitor<TScanner> { Scanner = scanner, Best = null, BestScore = -1 };
				airTracker.VisitEntries(center, radius, ref visitor);
				scanner = visitor.Scanner;
				best = visitor.Best;
				bestScore = visitor.BestScore;
			}

			if (airOnly) return best;

			for (var ring = 0; ring < radius; ring++)
			{
				for (var x = -ring; x <= ring; x++)
				{
					var c1 = scanner.ScanGroundCell(new CPos(center.X + x, center.Y - ring));
					if (c1.Actor != null && c1.Score > bestScore) { best = c1.Actor; bestScore = c1.Score; }

					var c2 = scanner.ScanGroundCell(new CPos(center.X + x, center.Y + ring));
					if (c2.Actor != null && c2.Score > bestScore) { best = c2.Actor; bestScore = c2.Score; }
				}

				for (var y = 1 - ring; y < ring; y++)
				{
					var c1 = scanner.ScanGroundCell(new CPos(center.X - ring, center.Y + y));
					if (c1.Actor != null && c1.Score > bestScore) { best = c1.Actor; bestScore = c1.Score; }

					var c2 = scanner.ScanGroundCell(new CPos(center.X + ring, center.Y + y));
					if (c2.Actor != null && c2.Score > bestScore) { best = c2.Actor; bestScore = c2.Score; }
				}

				if (best != null && (ring == radius / 4 || ring == radius / 2)) return best;
			}

			return best;
		}

		// Zero-boxing fast path for single-layer ActorMap queries.
		internal static (Actor Actor, int Score) FindInCell(Actor self, OpenRA.Traits.ActorsAtEnumerable actors,
			Func<Actor, int> kind, Func<Actor, bool> allied, Func<Actor, int?> score)
		{
			var contents = scratchContents ??= new List<Actor>(8);
			contents.Clear();
			var anyNonAllied = false;
			foreach (var a in actors)
			{
				contents.Add(a);
				if (a != self && !allied(a))
					anyNonAllied = true;
			}

			if (contents.Count == 0 || !anyNonAllied)
				return (null, 0);

			Actor candidate = null;
			var foundHostile = false;
			for (var i = 0; i < contents.Count; i++)
			{
				var actor = contents[i];
				var actorKind = kind(actor);
				if (actorKind == 6) continue;
				if (actor == self) continue;
				candidate = actorKind == 0 ? null : actor;
				if (candidate != null && !allied(candidate))
				{
					foundHostile = true;
					break;
				}
			}

			if (!foundHostile)
			{
				for (var i = contents.Count - 1; i >= 0; i--)
				{
					var actor = contents[i];
					if (kind(actor) != 6) continue;
					if (actor == self) continue;
					candidate = actor;
					if (!allied(candidate)) break;
				}
			}

			if (candidate == null || allied(candidate)) return (null, 0);
			var value = score(candidate);
			return value.HasValue ? (candidate, value.Value) : (null, 0);
		}

		// Armed ordinary Rocketeer: upper content wins; choose once before detailed filtering.
		internal static (Actor Actor, int Score) FindInCell(Actor self, IEnumerable<Actor> lower, IEnumerable<Actor> upper,
			Func<Actor, int> kind, Func<Actor, bool> allied, Func<Actor, int?> score)
		{
			var contents = scratchContents ??= new List<Actor>(8);
			contents.Clear();
			var anyNonAllied = false;
			foreach (var a in upper)
			{
				contents.Add(a);
				if (a != self && !allied(a))
					anyNonAllied = true;
			}

			if (contents.Count == 0)
			{
				foreach (var a in lower)
				{
					contents.Add(a);
					if (a != self && !allied(a))
						anyNonAllied = true;
				}
			}

			if (contents.Count == 0 || !anyNonAllied)
				return (null, 0);

			Actor candidate = null;
			var foundHostile = false;
			for (var i = 0; i < contents.Count; i++)
			{
				var actor = contents[i];
				var actorKind = kind(actor);
				if (actorKind == 6) continue;
				if (actor == self) continue;
				candidate = actorKind == 0 ? null : actor;
				if (candidate != null && !allied(candidate))
				{
					foundHostile = true;
					break;
				}
			}

			if (!foundHostile)
			{
				for (var i = contents.Count - 1; i >= 0; i--)
				{
					var actor = contents[i];
					if (kind(actor) != 6) continue;
					if (actor == self) continue;
					candidate = actor;
					if (!allied(candidate)) break;
				}
			}

			if (candidate == null || allied(candidate)) return (null, 0);
			var value = score(candidate);
			return value.HasValue ? (candidate, value.Value) : (null, 0);
		}

		internal static Actor Find(CPos center, int radius, IEnumerable<Actor> airborne,
			Func<Actor, int?> airScore, Func<CPos, (Actor Actor, int Score)> ground, bool airOnly = false)
		{
			Actor best = null;
			var bestScore = -1;
			foreach (var actor in airborne)
			{
				var score = airScore(actor);
				if (score.HasValue && score.Value > bestScore)
				{
					best = actor;
					bestScore = score.Value;
				}
			}

			if (airOnly) return best;

			void Scan(int x, int y)
			{
				var candidate = ground(new CPos(center.X + x, center.Y + y));
				if (candidate.Actor == null || candidate.Score <= bestScore) return;
				best = candidate.Actor;
				bestScore = candidate.Score;
			}

			for (var ring = 0; ring < radius; ring++)
			{
				for (var x = -ring; x <= ring; x++)
				{
					Scan(x, -ring);
					Scan(x, ring);
				}

				for (var y = 1 - ring; y < ring; y++)
				{
					Scan(-ring, y);
					Scan(ring, y);
				}

				if (best != null && (ring == radius / 4 || ring == radius / 2)) return best;
			}

			return best;
		}
	}

	// Data behind HouseClass::Anger and its decay.
	public sealed class NativeThreatRecords
	{
		readonly int[] amounts;
		int decayEpoch;
		public int Preferred { get; private set; } = -1;
		public int Count => amounts.Length;
		public int this[int house] => amounts[house];
		public int StateHash
		{
			get
			{
				var hash = unchecked(decayEpoch * 397 ^ Preferred);
				foreach (var amount in amounts) hash = unchecked(hash * 397 ^ amount);
				return hash;
			}
		}

		public NativeThreatRecords(int houses) { amounts = new int[houses]; }

		public (int[] Amounts, int Epoch, int Preferred) Capture()
		{
			return ((int[])amounts.Clone(), decayEpoch, Preferred);
		}

		public void Restore(int[] values, int epoch, int preferred)
		{
			if (values.Length != amounts.Length || epoch < 0 || preferred < -1 || preferred >= amounts.Length)
				throw new ArgumentException("Invalid native threat record snapshot.");
			Array.Copy(values, amounts, values.Length);
			decayEpoch = epoch;
			Preferred = preferred;
		}

		public void Advance(int epoch)
		{
			var elapsed = epoch - decayEpoch;
			if (elapsed <= 0) return;
			for (var i = 0; i < amounts.Length; i++)
				if (amounts[i] > 1) amounts[i] = Math.Max(1, amounts[i] - elapsed);
			decayEpoch = epoch;
		}

		public void Add(int house, int amount, Func<int, bool> eligible)
		{
			amounts[house] = unchecked(amounts[house] + amount);
			Select(eligible);
		}

		public void ClearAlly(int house, Func<int, bool> eligible)
		{
			amounts[house] = 0;
			Select(eligible);
		}

		public void ClearDefeated(int house)
		{
			amounts[house] = 0;
			Preferred = -1;
		}

		void Select(Func<int, bool> eligible)
		{
			var best = 0;
			Preferred = -1;
			for (var i = 0; i < amounts.Length; i++)
				if (amounts[i] > best && eligible(i)) { best = amounts[i]; Preferred = i; }
		}

		public static int DecayEpoch(int tick, int timestep)
		{
			return (int)(Math.Max(0L, (long)tick * timestep - 1) / 4800);
		}

		public static int Weight(int damage, int strength, int cost)
		{
			if (strength <= 0) throw new ArgumentOutOfRangeException(nameof(strength));
			if (damage == 0 || cost == 0) return 0;
			var numerator = (ulong)Math.Abs((long)damage);
			var denominator = (ulong)strength;
			var exponent = Bits(numerator) - Bits(denominator);
			if (exponent >= 0 ? numerator < (denominator << exponent) : (numerator << -exponent) < denominator) exponent--;
			var shift = exponent - 52;
			var significand = numerator / denominator;
			var remainder = numerator % denominator;

			// Exact division into a 53-bit significand; each remainder shift fits in 63 bits.
			for (var remaining = -shift; remaining > 0;)
			{
				var take = Math.Min(32, remaining);
				var scaled = remainder << take;
				significand = (significand << take) + scaled / denominator;
				remainder = scaled % denominator;
				remaining -= take;
			}

			// Exact 53-by-32-bit multiplication, then the second native 53-bit truncation.
			var multiplier = (ulong)Math.Abs((long)cost);
			var low = (significand & uint.MaxValue) * multiplier;
			var high = (significand >> 32) * multiplier + (low >> 32);
			var discard = Math.Max(0, (high == 0 ? Bits((uint)low) : Bits(high) + 32) - 53);
			significand = discard == 0 ? (high << 32) | (uint)low
				: (high << (32 - discard)) | ((uint)low >> discard);
			shift += discard;
			var result = shift <= -64 ? 0 : shift < 0 ? significand >> -shift : significand << shift;
			return unchecked((int)(Math.Sign(damage) == Math.Sign(cost) ? (long)result : -(long)result));
		}

		static int Bits(ulong value) { return 64 - BitOperations.LeadingZeroCount(value); }
	}
}
