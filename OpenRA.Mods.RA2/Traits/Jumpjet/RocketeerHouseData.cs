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

namespace OpenRA.Mods.RA2.Traits
{
	// Event-maintained inputs for the original House record calculation. No bot or unit orders.
	internal sealed class RocketeerHouseData
	{
		static readonly ConditionalWeakTable<World, RocketeerHouseData> Worlds = new();
		internal static RocketeerHouseData For(World world, Dictionary<ActorInfo, int> costs)
		{
			return Worlds.GetValue(world, w => new RocketeerHouseData(w, costs));
		}

		readonly World world;
		readonly Dictionary<ActorInfo, int> costs;
		readonly Dictionary<Actor, int> owners = new();
		readonly HashSet<int> pendingCenters = new();
		HashSet<Actor>[] buildings;
		RocketeerPlayerThreatData[] records;
		NativeHouseThreatAI.House[] houses;
		NativeHouseThreatAI[] ai;
		bool queued;
		int lastFrame = -1;
		internal int LastFrame => lastFrame;
		internal RocketeerHouseData(World world, Dictionary<ActorInfo, int> costs)
		{
			this.world = world;
			this.costs = costs;
		}

		internal void Initialize()
		{
			if (houses != null) return;
			var players = world.Players;
			records = players.Select(p => p.PlayerActor.Trait<RocketeerPlayerThreatData>()).ToArray();
			buildings = players.Select(_ => new HashSet<Actor>()).ToArray();
			ai = players.Select(_ => new NativeHouseThreatAI()).ToArray();
			houses = players.Select(p => new NativeHouseThreatAI.House(new JumpjetPosition(0, 0, 0),
				human: p.Playable && !p.IsBot, passive: p.NonCombatant, defeated: p.WinState == WinState.Lost)).ToArray();
			world.ActorAdded += Added;
			world.ActorRemoved += Removed;
			foreach (var pair in world.ActorsWithTrait<Building>().OrderBy(p => p.Actor.ActorID)) Added(pair.Actor);
		}

		void Added(Actor actor)
		{
			if (actor.IsDead || !costs.ContainsKey(actor.Info) || owners.ContainsKey(actor)) return;
			var index = Array.IndexOf(world.Players, actor.Owner);
			if (index < 0) return;
			owners.Add(actor, index);
			buildings[index].Add(actor);
			QueueCenter(index);
		}

		void Removed(Actor actor)
		{
			if (!owners.TryGetValue(actor, out var index)) return;
			owners.Remove(actor);
			buildings[index].Remove(actor);
			QueueCenter(index);
		}

		void QueueCenter(int index)
		{
			if (!pendingCenters.Add(index)) return;
			// World add/remove events precede the actor's occupancy-map notifications.
			world.AddFrameEndTask(_ =>
			{
				pendingCenters.Remove(index);
				Recalculate(index);
			});
		}

		internal void Damaged(Actor victim)
		{
			if (victim.IsDead && houses != null) Removed(victim);
		}

		CPos Cell(JumpjetPosition point)
		{
			return new CPos(point.X / 256 - 1, point.Y / 256 - world.Map.MapSize.X);
		}

		bool CanEnter(JumpjetPosition point)
		{
			var cell = Cell(point);
			if (!world.Map.ContainsPlayableCell(cell)) return false;
			var bridge = (JumpjetBridgeMap.For(world).Flags(cell) & 0x100) != 0;
			if (RocketeerAirTracker.HasGroundOccupant(world, new CPos(cell.X, cell.Y,
				bridge ? CustomMovementLayerType.ElevatedBridge : (byte)0))) return false;
			if (!bridge && world.Map.GetTerrainInfo(cell).Type is "Water" or "Beach" or "Cliff" or "Impassable") return false;
			if (bridge)
			{
				var layers = world.GetCustomMovementLayers();
				var upper = CustomMovementLayerType.ElevatedBridge;
				if (layers.Length > upper)
					foreach (var actor in world.ActorMap.GetActorsAt(new CPos(cell.X, cell.Y, upper)))
						if (!actor.IsDead && (actor.Info.HasTraitInfo<BuildingInfo>() || actor.Info.HasTraitInfo<MobileInfo>())) return false;
			}
			return Rocketeer.DestinationMask(world, null, cell) == 0;
		}

		bool Preferred(JumpjetPosition point)
		{
			var cell = Cell(point);
			var projected = JumpjetCellPosition.ProjectedCell(point,
				p => { var c = Cell(p); return world.Map.Contains(c) ? world.Map.Height[c] : 0; },
				p => (JumpjetBridgeMap.For(world).Flags(Cell(p)) & 0x100) != 0,
				(JumpjetBridgeMap.For(world).Flags(cell) & 0x1000) != 0);
			return projected.SameCell(point);
		}

		void Recalculate(int index)
		{
			var offsetX = 256;
			var offsetY = world.Map.MapSize.X * 256;
			var center = NativeHouseCenter.Calculate(buildings[index].Where(a => !a.IsDead && a.IsInWorld)
				.Select(a =>
				{
					var p = Rocketeer.FromWorld(a.CenterPosition);
					return new NativeHouseCenter.Building(new JumpjetPosition(p.X + offsetX, p.Y + offsetY, p.Z), costs[a.Info]);
				}), RocketeerTiming.Frame(world.WorldTick, world.Timestep), world.Map.MapSize.X + world.Map.MapSize.Y / 2, CanEnter, Preferred);
			var previous = houses[index];
			houses[index] = new NativeHouseThreatAI.House(center, previous.Human, previous.Passive, previous.Defeated);
		}

		internal void QueueSimulation()
		{
			if (houses == null || queued || RocketeerTiming.Frame(world.WorldTick, world.Timestep) <= lastFrame) return;
			queued = true;
			world.AddFrameEndTask(_ =>
			{
				queued = false;
				var frame = RocketeerTiming.Frame(world.WorldTick, world.Timestep);
				if (frame <= lastFrame) return;
				for (var i = 0; i < houses.Length; i++)
				{
					var h = houses[i];
					houses[i] = new NativeHouseThreatAI.House(h.Center, h.Human, h.Passive, world.Players[i].WinState == WinState.Lost);
				}
				for (var i = 0; i < records.Length; i++) records[i].SimulateHouse(frame, i, houses, ai[i]);
				lastFrame = frame;
			});
		}

		internal (JumpjetPosition Center, int NextPoll, int Frame) Capture(int owner)
		{
			return (houses[owner].Center, ai[owner].NextPoll, lastFrame);
		}

		internal void Restore(int owner, JumpjetPosition center, int nextPoll, int frame)
		{
			var h = houses[owner];
			houses[owner] = new NativeHouseThreatAI.House(center, h.Human, h.Passive, h.Defeated);
			ai[owner].Restore(nextPoll);
			lastFrame = frame;
		}

		internal int StateHash(int owner)
		{
			if (houses == null) return 0;
			var p = houses[owner].Center;
			return unchecked((((lastFrame * 397 ^ ai[owner].NextPoll) * 397 ^ p.X) * 397 ^ p.Y) * 397 ^ p.Z);
		}
	}
}
