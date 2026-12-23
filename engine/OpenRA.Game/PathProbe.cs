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

#if RA2_PATH_PROBE
using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.IO;

namespace OpenRA
{
	public static class PathProbe
	{
		public static Action<World, long> TickCompleted;
		public static int Queries, AbstractSearches, StockLocalSearches, Ra2LocalSearches;
		public static long QueryTime;
		static bool recording;

		static StreamWriter replayLog, replayQueries;
		static readonly HashSet<uint> rallied = new();
		static readonly string ReplayPath = Environment.GetEnvironmentVariable("RA2_REPLAY_PROFILE");
		static int producedThisTick, ralliedThisTick, rallyQueries;
		static long rallyQueryTime;
		public static int LocalNodes;

		internal static long BeginTick(World world)
		{
			if (world.IsReplay && ReplayPath != null && replayLog == null)
			{
				replayLog = new StreamWriter(ReplayPath) { AutoFlush = true };
				replayQueries = new StreamWriter(ReplayPath + ".queries") { AutoFlush = true };
				replayQueries.WriteLine("tick,actor,source_x,source_y,target_x,target_y,block,nodes,rally");
				replayLog.WriteLine("tick,timestep,frequency,world_clock,query_clock,queries,ra2_nodes,produced,rallied,rally_queries,rally_query_clock,hash");
				world.ReplayTimestep = 1;
				TickCompleted = (w, elapsed) => replayLog.WriteLine(
					$"{w.WorldTick},{w.Timestep},{Stopwatch.Frequency},{elapsed},{QueryTime},{Queries},{LocalNodes},{producedThisTick},{ralliedThisTick},{rallyQueries},{rallyQueryTime},{w.SyncHash()}");
			}

			recording = TickCompleted != null;
			LocalNodes = producedThisTick = ralliedThisTick = rallyQueries = 0;
			rallyQueryTime = 0;
			Queries = AbstractSearches = StockLocalSearches = Ra2LocalSearches = 0;
			QueryTime = 0;
			return recording ? Stopwatch.GetTimestamp() : 0;
		}

		internal static void EndTick(World world, long start)
		{
			recording = false;
			if (start != 0)
				TickCompleted(world, Stopwatch.GetTimestamp() - start);
		}

		public static void StartSearch(bool abstractSearch)
		{
			if (!recording)
				return;

			if (abstractSearch)
				AbstractSearches++;
			else
				StockLocalSearches++;
		}

		public static void StartRa2Search()
		{
			if (recording)
				Ra2LocalSearches++;
		}

		public static void RecordProduction(Actor actor, bool hasRally)
		{
			if (replayLog == null)
				return;

			producedThisTick++;
			if (hasRally)
			{
				rallied.Add(actor.ActorID);
				ralliedThisTick++;
			}
		}

		public static QueryScope MeasureQuery(Actor actor, CPos source = default, CPos target = default, int blocking = -1) =>
			new(recording ? Stopwatch.GetTimestamp() : 0, actor, source, target, blocking);

		public readonly struct QueryScope : IDisposable
		{
			readonly long start;

			readonly bool rally;

			readonly Actor actor;
			readonly CPos source, target;
			readonly int blocking, initialNodes;

			internal QueryScope(long start, Actor actor, CPos source, CPos target, int blocking)
			{
				this.start = start;
				this.actor = actor;
				this.source = source;
				this.target = target;
				this.blocking = blocking;
				initialNodes = LocalNodes;
				rally = replayLog != null && actor != null && rallied.Contains(actor.ActorID);
			}

			public void Dispose()
			{
				if (start != 0)
				{
					Queries++;
					var elapsed = Stopwatch.GetTimestamp() - start;
					QueryTime += elapsed;
					if (replayQueries != null && blocking >= 0 && LocalNodes - initialNodes >= 1000)
						replayQueries.WriteLine($"{actor.World.WorldTick},{actor.ActorID},{source.X},{source.Y},{target.X},{target.Y},{blocking},{LocalNodes - initialNodes},{rally}");
					if (rally)
					{
						rallyQueries++;
						rallyQueryTime += elapsed;
					}
				}
			}
		}
	}
}
#endif
