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

using System.Collections.Generic;
using OpenRA.Mods.Common.Orders;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Orders
{
	public class RA2UnitOrderGenerator : ForceModifiersOrderGenerator
	{
		// RA2 PlanMgr limits each unit's planning chain to 16 nodes.
		const int MaxPlanningNodesPerActor = 16;

		readonly List<Order> pending = new();
		readonly Dictionary<Actor, List<WPos>> cachedWaypoints = new();
		readonly Dictionary<Actor, Actor> sharedChainLeader = new();
		World planningWorld;

		public RA2UnitOrderGenerator() : this(Modifiers.None) { }
		RA2UnitOrderGenerator(Modifiers modifiers) : base(modifiers, false) { }

		public bool IsPlanning => Modifiers.HasModifier(Modifiers.Shift) || Game.GetModifierKeys().HasModifier(Modifiers.Shift);
		public IEnumerable<Order> PendingOrders => pending;

		public override UnitOrderGenerator CreateWaypointOrderGenerator()
		{
			return new RA2UnitOrderGenerator(Modifiers.Shift);
		}

		public bool TryGetPendingRenderPath(Actor actor, out WPos[] points, out bool drawNodes)
		{
			if (!cachedWaypoints.TryGetValue(actor, out var list) || list.Count == 0)
			{
				points = null;
				drawNodes = false;
				return false;
			}

			// When multiple units share the exact same planned route, draw the shared chain once
			// on the leader and only the initial link from each follower to node[0] (matching PlanMgr).
			if (sharedChainLeader.TryGetValue(actor, out var leader) && leader != actor)
			{
				points = new[] { actor.CenterPosition, list[0] };
				drawNodes = false;
				return true;
			}

			points = new WPos[list.Count + 1];
			points[0] = actor.CenterPosition;
			for (var i = 0; i < list.Count; i++)
				points[i + 1] = list[i];
			drawNodes = true;
			return true;
		}

		void RebuildCache()
		{
			cachedWaypoints.Clear();
			sharedChainLeader.Clear();
			foreach (var order in pending)
			{
				if (order.Subject == null || order.OrderString == "CreateGroup" || order.Target.Type == TargetType.Invalid)
					continue;

				if (!cachedWaypoints.TryGetValue(order.Subject, out var list))
				{
					list = new List<WPos>();
					cachedWaypoints.Add(order.Subject, list);
				}

				list.Add(order.Target.CenterPosition);
			}

			var seenChains = new List<(List<WPos> Points, Actor Leader)>();
			foreach (var kv in cachedWaypoints)
			{
				var list = kv.Value;
				Actor leader = null;
				foreach (var entry in seenChains)
				{
					if (entry.Points.Count != list.Count)
						continue;

					var match = true;
					for (var i = 0; i < list.Count; i++)
					{
						if (entry.Points[i] != list[i])
						{
							match = false;
							break;
						}
					}

					if (match)
					{
						leader = entry.Leader;
						break;
					}
				}

				if (leader == null)
				{
					leader = kv.Key;
					seenChains.Add((list, leader));
				}

				sharedChainLeader[kv.Key] = leader;
			}
		}

		public override IEnumerable<Order> Order(World world, CPos cell, int2 worldPixel, MouseInput mi)
		{
			foreach (var blocker in world.WorldActor.TraitsImplementing<IWorldInputBlocker>())
			{
				if (blocker.IsWorldInputBlocked)
					yield break;
			}

			var planning = (mi.Modifiers | Modifiers).HasModifier(Modifiers.Shift);
			if (!planning)
				Commit();

			var addedPlanningOrder = false;
			foreach (var generated in base.Order(world, cell, worldPixel, mi))
			{
				var order = generated;
				if (planning && order != null)
				{
					planningWorld = world;
					if (order.Subject != null && order.OrderString != "CreateGroup"
						&& cachedWaypoints.TryGetValue(order.Subject, out var existing)
						&& existing.Count >= MaxPlanningNodesPerActor)
						continue;

					pending.Add(order);
					if (order.OrderString != "CreateGroup")
						addedPlanningOrder = true;
				}
				else
					yield return order;
			}

			if (addedPlanningOrder)
			{
				RebuildCache();
				Game.Sound.PlayNotification(world.Map.Rules, world.LocalPlayer, "Sounds", "PlanningModeAdd", null);
			}
		}

		public override void Tick(World world)
		{
			if (!IsPlanning)
				Commit();
		}

		public override void Deactivate() { Commit(); }

		void Commit()
		{
			if (pending.Count == 0)
				return;

			var started = new HashSet<Actor>();
			foreach (var order in pending)
			{
				var actor = order.Subject;
				if (planningWorld.Disposing || planningWorld.IsGameOver || actor == null
					|| actor.IsDead || actor.Disposed || !actor.IsInWorld || actor.Owner != planningWorld.LocalPlayer)
					continue;

				if (order.OrderString == "CreateGroup")
					planningWorld.IssueOrder(order);
				else
				{
					var move = order.OrderString == "Move" && actor.TraitOrDefault<IMove>() != null;
					planningWorld.IssueOrder(new Order(move ? "RA2Waypoint" : order.OrderString, actor,
						order.Target, !started.Add(actor), order.ExtraActors, order.GroupedActors)
					{
						TargetString = order.TargetString,
						ExtraLocation = order.ExtraLocation,
						ExtraData = order.ExtraData,
						SuppressVisualFeedback = order.SuppressVisualFeedback
					});
				}
			}

			pending.Clear();
			cachedWaypoints.Clear();
			sharedChainLeader.Clear();
			planningWorld = null;
		}
	}
}
