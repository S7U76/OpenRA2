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
				var height = rocketeer.Motion.Position.Z - ((IJumpjetWorld)rocketeer).FloorHeight(rocketeer.Motion.Position);
				var onBridge = ((IJumpjetWorld)rocketeer).IsBridge(rocketeer.Motion.Position) && height >= 416;
				// Jumpjet GetLayer: only effective height zero belongs to a cell list.
				if (height - (onBridge ? 416 : 0) == 0)
					AddGround(actor, new CPos(actor.Location.X, actor.Location.Y, onBridge ? CustomMovementLayerType.ElevatedBridge : (byte)0));
				else RemoveGround(actor);
				// registers on takeoff, before the separate IsInAir=208 weapon threshold.
				if (rocketeer.Motion.State != JumpjetState.Grounded && rocketeer.Motion.State != JumpjetState.Crashed
					&& (rocketeer.Motion.State != JumpjetState.Hovering || height >= 208 || buckets.Contains(actor)))
					buckets.Update(actor, NativeCell(actor.Location));
				else buckets.Remove(actor);
				return;
			}
			if (actor.TraitOrDefault<Aircraft>() != null)
				buckets.Update(actor, NativeCell(actor.Location));
			else
				buckets.Remove(actor);
		}

		void Remove(Actor actor) { buckets.Remove(actor); RemoveGround(actor); }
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
			if (!groundIndices.Remove(actor, out var cell)) return;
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
		internal bool HasGroundContents(CPos cell) => groundContents.ContainsKey(cell);
		internal bool GroundOccupied(CPos cell)
		{
			return groundContents.TryGetValue(cell, out var contents) && contents.Any(a => groundIndices.ContainsKey(a) && !a.IsDead);
		}

		void ITick.Tick(Actor self)
		{
			foreach (var pair in world.ActorsWithTrait<Aircraft>()) Update(pair.Actor);
		}

		public IEnumerable<Actor> Query(CPos cell, int radius)
		{
			return buckets.Query(NativeCell(cell), radius);
		}

		public sealed class Buckets
		{
			readonly int bucketWidth, bucketHeight;
			readonly List<Actor>[] buckets = new List<Actor>[400];
			readonly Dictionary<Actor, int> indices = new();

			public Buckets(int width, int height)
			{
				if (width < 20) throw new ArgumentOutOfRangeException(nameof(width));
				if (height < 20) throw new ArgumentOutOfRangeException(nameof(height));
				bucketWidth = width / 20;
				bucketHeight = height / 20;
				for (var i = 0; i < buckets.Length; i++) buckets[i] = new List<Actor>();
			}

			int Index(int x, int y)
			{
				return Math.Min(19, Math.Max(0, x) / bucketWidth) + 20 * Math.Min(19, Math.Max(0, y) / bucketHeight);
			}

			public void Update(Actor actor, CPos cell)
			{
				var index = Index(cell.X, cell.Y);
				if (indices.TryGetValue(actor, out var previous))
				{
					if (index == previous) return;
					buckets[previous].Remove(actor);
				}

				indices[actor] = index;
				buckets[index].Add(actor);
			}

			public void Remove(Actor actor)
			{
				if (!indices.Remove(actor, out var index)) return;
				buckets[index].Remove(actor);
			}
			internal bool Contains(Actor actor) => indices.ContainsKey(actor);

			public IEnumerable<Actor> Query(CPos cell, int radius)
			{
				if (radius < 0) throw new ArgumentOutOfRangeException(nameof(radius));
				var result = new List<Actor>();
				var center = Index(cell.X, cell.Y);
				result.AddRange(buckets[center]);
				int Ray(int index, int step)
				{
					var distance = 0;
					for (; index != center; index += step, distance++) result.AddRange(buckets[index]);
					return distance;
				}

				var east = Ray(Index(cell.X + radius, cell.Y), -1);
				var north = Ray(Index(cell.X, cell.Y - radius), 20);
				var south = Ray(Index(cell.X, cell.Y + radius), -20);
				var west = Ray(Index(cell.X - radius, cell.Y), 1);
				void Corner(int horizontal, int vertical, int dx, int dy)
				{
					for (var i = 1; i <= Math.Min(horizontal, vertical); i++)
						result.AddRange(buckets[center + i * (dx + 20 * dy)]);
					if (horizontal < 2 || vertical < 2) return;
					result.AddRange(buckets[center + 2 * dx + 20 * dy]);
					result.AddRange(buckets[center + dx + 40 * dy]);
				}

				Corner(west, north, -1, -1);
				Corner(west, south, -1, 1);
				Corner(east, north, 1, -1);
				Corner(east, south, 1, 1);
				return result;
			}
		}
	}
}
