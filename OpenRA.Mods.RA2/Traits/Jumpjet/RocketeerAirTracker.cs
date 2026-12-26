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
using System.Runtime.CompilerServices;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	// RA2 1.006 AirTracker: bucket order breaks equal-score ties.
	public sealed class RocketeerAirTracker : ITick
	{
		public readonly struct AirEntry
		{
			public readonly Actor Actor;
			public readonly Rocketeer Rocketeer;
			public readonly IHealth Health;

			public AirEntry(Actor actor, Rocketeer rocketeer, IHealth health)
			{
				Actor = actor;
				Rocketeer = rocketeer;
				Health = health;
			}
		}

		public interface IAirVisitor
		{
			void Visit(Actor actor);
		}

		public interface IAirEntryVisitor
		{
			void Visit(in AirEntry entry);
		}

		static readonly ConditionalWeakTable<World, RocketeerAirTracker> Worlds = new();
		readonly World world;
		readonly Buckets buckets;
		readonly Dictionary<Actor, CPos> groundIndices = new();
		readonly Dictionary<CPos, List<Actor>> groundContents = new();

		public static RocketeerAirTracker For(World world)
		{
			return Worlds.GetValue(world, w => new RocketeerAirTracker(w));
		}
		internal static bool HasGroundOccupant(World world, CPos cell)
		{
			return Worlds.TryGetValue(world, out var tracker) && tracker.GroundOccupied(cell);
		}

		RocketeerAirTracker(World world)
		{
			this.world = world;
			// MapClass: both native extents are Size.Width + Size.Height - 1.
			var extent = world.Map.MapSize.X + world.Map.MapSize.Y / 2 - 1;
			buckets = new Buckets(extent, extent);
			world.ActorAdded += Update;
			world.ActorRemoved += Remove;
			world.ActorMap.CellUpdated += RefreshGround;
			foreach (var actor in world.Actors.OrderBy(a => a.ActorID)) Update(actor);
			world.WorldActor.AddTrait(this);
		}

		CPos NativeCell(CPos cell)
		{
			// ImportRA2MapCommand 452–455: OpenRA CPos = (RA2.X - 1, RA2.Y - Size.Width).
			return new CPos(cell.X + 1, cell.Y + world.Map.MapSize.X);
		}

		public void Update(Actor actor)
		{
			if (!actor.IsInWorld || actor.IsDead)
			{
				Remove(actor);
				return;
			}

			var rocketeer = actor.TraitOrDefault<Rocketeer>();
			if (rocketeer != null)
			{
				UpdateRocketeer(actor, rocketeer);
				return;
			}

			var aircraft = actor.TraitOrDefault<Aircraft>();
			if (aircraft != null)
				aircraft.AirBucketIndex = buckets.UpdateWithHint(actor, null, NativeCell(actor.Location), aircraft.AirBucketIndex);
			else
				buckets.Remove(actor);
		}

		internal void Update(Actor actor, Rocketeer rocketeer)
		{
			if (!actor.IsInWorld || actor.IsDead)
			{
				Remove(actor);
				rocketeer.AirBucketIndex = -1;
				return;
			}

			var height = rocketeer.Motion.Position.Z - ((IJumpjetWorld)rocketeer).FloorHeight(rocketeer.Motion.Position);
			UpdateRocketeer(actor, rocketeer, height);
		}

		internal void Update(Actor actor, Rocketeer rocketeer, int height)
		{
			if (!actor.IsInWorld || actor.IsDead)
			{
				Remove(actor);
				rocketeer.AirBucketIndex = -1;
				return;
			}

			UpdateRocketeer(actor, rocketeer, height);
		}

		void UpdateRocketeer(Actor actor, Rocketeer rocketeer)
		{
			var height = rocketeer.Motion.Position.Z - ((IJumpjetWorld)rocketeer).FloorHeight(rocketeer.Motion.Position);
			UpdateRocketeer(actor, rocketeer, height);
		}

		void UpdateRocketeer(Actor actor, Rocketeer rocketeer, int height)
		{
			var onBridge = height >= 416 && ((IJumpjetWorld)rocketeer).IsBridge(rocketeer.Motion.Position);
			// Jumpjet GetLayer: only effective height zero belongs to a cell list.
			if (height - (onBridge ? 416 : 0) == 0)
				AddGround(actor, new CPos(actor.Location.X, actor.Location.Y, onBridge ? CustomMovementLayerType.ElevatedBridge : (byte)0));
			else RemoveGround(actor);
			// registers on takeoff, before the separate IsInAir=208 weapon threshold.
			var state = rocketeer.Motion.State;
			if (state != JumpjetState.Grounded && state != JumpjetState.Crashed
				&& (state != JumpjetState.Hovering || height >= 208 || rocketeer.AirBucketIndex >= 0 || buckets.Contains(actor)))
				rocketeer.AirBucketIndex = buckets.UpdateWithHint(actor, rocketeer, NativeCell(actor.Location), rocketeer.AirBucketIndex);
			else if (rocketeer.AirBucketIndex >= 0 || buckets.Contains(actor))
			{
				buckets.Remove(actor);
				rocketeer.AirBucketIndex = -1;
			}
		}

		void Remove(Actor actor)
		{
			buckets.Remove(actor);
			RemoveGround(actor);
			if (!actor.Disposed)
			{
				var rocketeer = actor.TraitOrDefault<Rocketeer>();
				if (rocketeer != null)
					rocketeer.AirBucketIndex = -1;
				else
				{
					var aircraft = actor.TraitOrDefault<Aircraft>();
					if (aircraft != null)
						aircraft.AirBucketIndex = -1;
				}
			}
		}
		IEnumerable<Actor> HostAt(CPos cell)
		{
			var layers = world.GetCustomMovementLayers();
			return cell.Layer == 0 || layers.Length > cell.Layer && layers[cell.Layer] != null
				? world.ActorMap.GetActorsAt(cell) : Enumerable.Empty<Actor>();
		}
		void AddGround(Actor actor, CPos cell)
		{
			if (groundIndices.TryGetValue(actor, out var previous) && previous == cell) return;
			RemoveGround(actor);
			if (!groundContents.TryGetValue(cell, out var contents)) groundContents[cell] = contents = HostAt(cell).ToList();
			groundIndices[actor] = cell;
			contents.Insert(0, actor);
		}
		void RemoveGround(Actor actor)
		{
			if (groundIndices.Count == 0 || !groundIndices.Remove(actor, out var cell)) return;
			var contents = groundContents[cell];
			contents.Remove(actor);
			if (!contents.Any(a => groundIndices.ContainsKey(a))) groundContents.Remove(cell);
		}
		void RefreshGround(CPos cell)
		{
			if (!groundContents.TryGetValue(cell, out var contents)) return;
			var current = HostAt(cell).ToArray();
			contents.RemoveAll(a => !groundIndices.ContainsKey(a) && !current.Contains(a));
			for (var i = current.Length - 1; i >= 0; i--)
				if (!contents.Contains(current[i])) contents.Insert(0, current[i]);
		}
		internal IEnumerable<Actor> GroundAt(CPos cell)
		{
			return groundContents.TryGetValue(cell, out var contents) ? contents : HostAt(cell);
		}
		internal bool HasAnyGroundContents => groundContents.Count > 0;
		internal bool TryGetGroundContents(CPos cell, out List<Actor> contents)
		{
			if (groundContents.Count == 0)
			{
				contents = null;
				return false;
			}

			return groundContents.TryGetValue(cell, out contents);
		}
		internal bool HasGroundContents(CPos cell) => groundContents.Count > 0 && groundContents.ContainsKey(cell);
		internal bool GroundOccupied(CPos cell)
		{
			return groundContents.Count > 0 && groundContents.TryGetValue(cell, out var contents) && contents.Any(a => groundIndices.ContainsKey(a) && !a.IsDead);
		}

		void ITick.Tick(Actor self)
		{
			foreach (var pair in world.ActorsWithTrait<Aircraft>())
			{
				var actor = pair.Actor;
				var aircraft = pair.Trait;
				if (!actor.IsInWorld || actor.IsDead)
				{
					if (aircraft.AirBucketIndex >= 0 || buckets.Contains(actor))
					{
						Remove(actor);
						aircraft.AirBucketIndex = -1;
					}

					continue;
				}

				aircraft.AirBucketIndex = buckets.UpdateWithHint(actor, null, NativeCell(actor.Location), aircraft.AirBucketIndex);
			}
		}

		public IEnumerable<Actor> Query(CPos cell, int radius)
		{
			return buckets.Query(NativeCell(cell), radius);
		}

		internal void VisitQuery<TVisitor>(CPos cell, int radius, ref TVisitor visitor)
			where TVisitor : struct, IAirVisitor
		{
			buckets.VisitQuery(NativeCell(cell), radius, ref visitor);
		}

		internal void VisitEntries<TVisitor>(CPos cell, int radius, ref TVisitor visitor)
			where TVisitor : struct, IAirEntryVisitor
		{
			buckets.VisitEntries(NativeCell(cell), radius, ref visitor);
		}

		public sealed class Buckets
		{
			readonly int bucketWidth, bucketHeight;
			readonly List<AirEntry>[] buckets = new List<AirEntry>[400];
			readonly Dictionary<Actor, int> indices = new();

			public Buckets(int width, int height)
			{
				if (width < 20) throw new ArgumentOutOfRangeException(nameof(width));
				if (height < 20) throw new ArgumentOutOfRangeException(nameof(height));
				bucketWidth = width / 20;
				bucketHeight = height / 20;
				for (var i = 0; i < buckets.Length; i++) buckets[i] = new List<AirEntry>();
			}

			int Index(int x, int y)
			{
				return Math.Min(19, Math.Max(0, x) / bucketWidth) + 20 * Math.Min(19, Math.Max(0, y) / bucketHeight);
			}

			static bool TryRemoveFromBucket(List<AirEntry> bucket, Actor actor, out AirEntry removed)
			{
				for (var i = 0; i < bucket.Count; i++)
				{
					if (bucket[i].Actor == actor)
					{
						removed = bucket[i];
						bucket.RemoveAt(i);
						return true;
					}
				}

				removed = default;
				return false;
			}

			static AirEntry CreateEntry(Actor actor, Rocketeer rocketeer)
			{
				var hasWorld = actor?.World != null;
				return new AirEntry(
					actor,
					rocketeer ?? (hasWorld ? actor.TraitOrDefault<Rocketeer>() : null),
					hasWorld ? actor.TraitOrDefault<IHealth>() : null);
			}

			public void Update(Actor actor, CPos cell)
			{
				var index = Index(cell.X, cell.Y);
				AirEntry entry;
				if (indices.TryGetValue(actor, out var previous))
				{
					if (index == previous) return;
					if (!TryRemoveFromBucket(buckets[previous], actor, out entry))
						entry = CreateEntry(actor, null);
				}
				else
					entry = CreateEntry(actor, null);

				indices[actor] = index;
				buckets[index].Add(entry);
			}

			internal int UpdateWithHint(Actor actor, Rocketeer rocketeer, CPos cell, int cachedIndex)
			{
				var index = Index(cell.X, cell.Y);
				if (index == cachedIndex)
					return index;

				AirEntry entry;
				if (cachedIndex >= 0)
				{
					if (!TryRemoveFromBucket(buckets[cachedIndex], actor, out entry))
						entry = CreateEntry(actor, rocketeer);
				}
				else if (indices.TryGetValue(actor, out var previous))
				{
					if (index == previous)
						return index;
					if (!TryRemoveFromBucket(buckets[previous], actor, out entry))
						entry = CreateEntry(actor, rocketeer);
				}
				else
					entry = CreateEntry(actor, rocketeer);

				indices[actor] = index;
				buckets[index].Add(entry);
				return index;
			}

			public void Remove(Actor actor)
			{
				if (!indices.Remove(actor, out var index)) return;
				TryRemoveFromBucket(buckets[index], actor, out _);
			}
			internal bool Contains(Actor actor) => indices.ContainsKey(actor);

			static void AddBucketActors(List<Actor> result, List<AirEntry> bucket)
			{
				var count = bucket.Count;
				for (var i = 0; i < count; i++)
					result.Add(bucket[i].Actor);
			}

			public IEnumerable<Actor> Query(CPos cell, int radius)
			{
				if (radius < 0) throw new ArgumentOutOfRangeException(nameof(radius));
				var result = new List<Actor>();
				var center = Index(cell.X, cell.Y);
				AddBucketActors(result, buckets[center]);
				int Ray(int index, int step)
				{
					var distance = 0;
					for (; index != center; index += step, distance++) AddBucketActors(result, buckets[index]);
					return distance;
				}

				var east = Ray(Index(cell.X + radius, cell.Y), -1);
				var north = Ray(Index(cell.X, cell.Y - radius), 20);
				var south = Ray(Index(cell.X, cell.Y + radius), -20);
				var west = Ray(Index(cell.X - radius, cell.Y), 1);
				void Corner(int horizontal, int vertical, int dx, int dy)
				{
					for (var i = 1; i <= Math.Min(horizontal, vertical); i++)
						AddBucketActors(result, buckets[center + i * (dx + 20 * dy)]);
					if (horizontal < 2 || vertical < 2) return;
					AddBucketActors(result, buckets[center + 2 * dx + 20 * dy]);
					AddBucketActors(result, buckets[center + dx + 40 * dy]);
				}

				Corner(west, north, -1, -1);
				Corner(west, south, -1, 1);
				Corner(east, north, 1, -1);
				Corner(east, south, 1, 1);
				return result;
			}

			internal void VisitQuery<TVisitor>(CPos cell, int radius, ref TVisitor visitor)
				where TVisitor : struct, IAirVisitor
			{
				if (radius < 0) throw new ArgumentOutOfRangeException(nameof(radius));
				if (indices.Count == 0) return;

				var center = Index(cell.X, cell.Y);
				VisitBucket(buckets[center], ref visitor);

				var east = VisitRay(Index(cell.X + radius, cell.Y), center, -1, ref visitor);
				var north = VisitRay(Index(cell.X, cell.Y - radius), center, 20, ref visitor);
				var south = VisitRay(Index(cell.X, cell.Y + radius), center, -20, ref visitor);
				var west = VisitRay(Index(cell.X - radius, cell.Y), center, 1, ref visitor);

				VisitCorner(center, west, north, -1, -1, ref visitor);
				VisitCorner(center, west, south, -1, 1, ref visitor);
				VisitCorner(center, east, north, 1, -1, ref visitor);
				VisitCorner(center, east, south, 1, 1, ref visitor);
			}

			public void VisitEntries<TVisitor>(CPos cell, int radius, ref TVisitor visitor)
				where TVisitor : struct, IAirEntryVisitor
			{
				if (radius < 0) throw new ArgumentOutOfRangeException(nameof(radius));
				if (indices.Count == 0) return;

				var center = Index(cell.X, cell.Y);
				VisitEntryBucket(buckets[center], ref visitor);

				var east = VisitEntryRay(Index(cell.X + radius, cell.Y), center, -1, ref visitor);
				var north = VisitEntryRay(Index(cell.X, cell.Y - radius), center, 20, ref visitor);
				var south = VisitEntryRay(Index(cell.X, cell.Y + radius), center, -20, ref visitor);
				var west = VisitEntryRay(Index(cell.X - radius, cell.Y), center, 1, ref visitor);

				VisitEntryCorner(center, west, north, -1, -1, ref visitor);
				VisitEntryCorner(center, west, south, -1, 1, ref visitor);
				VisitEntryCorner(center, east, north, 1, -1, ref visitor);
				VisitEntryCorner(center, east, south, 1, 1, ref visitor);
			}

			static void VisitBucket<TVisitor>(List<AirEntry> bucket, ref TVisitor visitor)
				where TVisitor : struct, IAirVisitor
			{
				var count = bucket.Count;
				for (var i = 0; i < count; i++)
					visitor.Visit(bucket[i].Actor);
			}

			static void VisitEntryBucket<TVisitor>(List<AirEntry> bucket, ref TVisitor visitor)
				where TVisitor : struct, IAirEntryVisitor
			{
				var count = bucket.Count;
				for (var i = 0; i < count; i++)
				{
					var entry = bucket[i];
					visitor.Visit(in entry);
				}
			}

			int VisitRay<TVisitor>(int index, int center, int step, ref TVisitor visitor)
				where TVisitor : struct, IAirVisitor
			{
				var distance = 0;
				for (; index != center; index += step, distance++)
					VisitBucket(buckets[index], ref visitor);
				return distance;
			}

			int VisitEntryRay<TVisitor>(int index, int center, int step, ref TVisitor visitor)
				where TVisitor : struct, IAirEntryVisitor
			{
				var distance = 0;
				for (; index != center; index += step, distance++)
					VisitEntryBucket(buckets[index], ref visitor);
				return distance;
			}

			void VisitCorner<TVisitor>(int center, int horizontal, int vertical, int dx, int dy, ref TVisitor visitor)
				where TVisitor : struct, IAirVisitor
			{
				var min = Math.Min(horizontal, vertical);
				for (var i = 1; i <= min; i++)
					VisitBucket(buckets[center + i * (dx + 20 * dy)], ref visitor);
				if (horizontal < 2 || vertical < 2) return;
				VisitBucket(buckets[center + 2 * dx + 20 * dy], ref visitor);
				VisitBucket(buckets[center + dx + 40 * dy], ref visitor);
			}

			void VisitEntryCorner<TVisitor>(int center, int horizontal, int vertical, int dx, int dy, ref TVisitor visitor)
				where TVisitor : struct, IAirEntryVisitor
			{
				var min = Math.Min(horizontal, vertical);
				for (var i = 1; i <= min; i++)
					VisitEntryBucket(buckets[center + i * (dx + 20 * dy)], ref visitor);
				if (horizontal < 2 || vertical < 2) return;
				VisitEntryBucket(buckets[center + 2 * dx + 20 * dy], ref visitor);
				VisitEntryBucket(buckets[center + dx + 40 * dy], ref visitor);
			}
		}
	}
}
