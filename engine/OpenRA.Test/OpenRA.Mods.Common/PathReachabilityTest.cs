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
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;

namespace OpenRA.Test
{
	[TestFixture]
	public class PathReachabilityTest
	{
		static void SetField(object instance, string name, object value)
		{
			instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).SetValue(instance, value);
		}

		internal sealed class MovementFixture
		{
			public readonly World World;
			public readonly Locomotor Locomotor;
			public readonly HierarchicalPathFinder Finder;
			public readonly CellLayer<short> Costs;
			public readonly ActorMap ActorMap;
			readonly object blockingCache;
			readonly Type cacheType;
			readonly PropertyInfo cacheIndexer;
			readonly Func<Actor, IReadOnlyCollection<CPos>, CPos, BlockedByActor, Actor, bool> hasIncoming;

			public MovementFixture(int length = 8)
			{
				var size = new Size(length, length);
				var grid = (MapGrid)RuntimeHelpers.GetUninitializedObject(typeof(MapGrid));
				SetField(grid, "MaximumTerrainHeight", (byte)8);
				var map = (Map)RuntimeHelpers.GetUninitializedObject(typeof(Map));
				SetField(map, "Grid", grid);
				SetField(map, "<MapSize>k__BackingField", new int2(length, length));
				SetField(map, "Bounds", new Rectangle(0, 0, length, length));
				SetField(map, "projectionSafeBounds", map.Bounds);
				SetField(map, "<Height>k__BackingField", new CellLayer<byte>(MapGridType.Rectangular, size));
				SetField(map, "<CustomTerrain>k__BackingField", new CellLayer<byte>(MapGridType.Rectangular, size));
				World = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
				SetField(World, "Map", map);
				ActorMap = (ActorMap)RuntimeHelpers.GetUninitializedObject(typeof(ActorMap));
				ActorMap.CustomMovementLayers = new ICustomMovementLayer[1];
				SetField(World, "ActorMap", ActorMap);
				Locomotor = (Locomotor)RuntimeHelpers.GetUninitializedObject(typeof(Locomotor));
				SetField(Locomotor, "world", World);
				var locomotorInfo = new LocomotorInfo();
				SetField(locomotorInfo, "Name", "tracked");
				SetField(Locomotor, "Info", locomotorInfo);
				SetField(Locomotor, "dirtyCells", new HashSet<CPos>());
				Costs = new CellLayer<short>(map);
				Costs.Clear(100);
				SetField(Locomotor, "cellsCost", new[] { Costs });
				cacheType = typeof(Locomotor).GetNestedType("CellCache", BindingFlags.NonPublic);
				var layerType = typeof(CellLayer<>).MakeGenericType(cacheType);
				blockingCache = Activator.CreateInstance(layerType, MapGridType.Rectangular, size);
				cacheIndexer = layerType.GetProperty("Item", new[] { typeof(CPos) });
				var layers = Array.CreateInstance(layerType, 1);
				layers.SetValue(blockingCache, 0);
				SetField(Locomotor, "blockingCache", layers);
				Finder = (HierarchicalPathFinder)RuntimeHelpers.GetUninitializedObject(typeof(HierarchicalPathFinder));
				SetField(Finder, "world", World);
				SetField(Finder, "locomotor", Locomotor);
				SetField(Finder, "costEstimator", (Func<CPos, CPos, int>)((_, _) => 0));
				hasIncoming = (Func<Actor, IReadOnlyCollection<CPos>, CPos, BlockedByActor, Actor, bool>)typeof(HierarchicalPathFinder)
					.GetMethod("TargetHasIncomingConnections", BindingFlags.Instance | BindingFlags.NonPublic)
					.CreateDelegate(typeof(Func<Actor, IReadOnlyCollection<CPos>, CPos, BlockedByActor, Actor, bool>), Finder);
			}

			public bool HasIncoming(CPos[] sources, CPos target) => hasIncoming(null, sources, target, BlockedByActor.All, null);

			public void Block(CPos cell, bool blocked = true)
			{
				var cache = Activator.CreateInstance(cacheType);
				SetField(cache, "CellFlag", blocked ? CellFlag.HasStationaryActor : CellFlag.HasFreeSpace);
				cacheIndexer.SetValue(blockingCache, cache, new object[] { cell });
			}

			public List<CPos> FullSearch(CPos[] sources, CPos target)
			{
				using (var search = PathSearch.ToTargetCell(World, Locomotor, null, sources, target, BlockedByActor.All, 125,
					heuristic: (cell, _) => 100 * ((cell - target).Length)))
					return search.FindPath();
			}
		}

		sealed class ExitLayer : ICustomMovementLayer
		{
			public byte Index => 1;
			public bool InteractsWithDefaultLayer => true;
			public bool ReturnToGroundLayerOnIdle => true;
			public bool EnabledForLocomotor(LocomotorInfo info) => true;
			public short EntryMovementCost(LocomotorInfo info, CPos cell) => short.MaxValue;
			public short ExitMovementCost(LocomotorInfo info, CPos cell) => 0;
			public byte GetTerrainIndex(CPos cell) => 0;
			public WPos CenterOfCell(CPos cell) => WPos.Zero;
		}

		[Test]
		public void SurroundedTankReturnsNoPathWithoutSearchingTheWholeMap()
		{
			var fixture = new MovementFixture();
			var target = new CPos(4, 4);
			var sources = new[] { new CPos(0, 0), new CPos(0, 1) };
			foreach (var direction in CVec.Directions)
				fixture.Block(target + direction);

			Assert.That(fixture.FullSearch(sources, target), Is.Empty);
			Assert.That(fixture.HasIncoming(sources, target), Is.False);
			Assert.That(fixture.Finder.FindPath(null, sources, target, BlockedByActor.All, 125, null, null, true, null), Is.Empty);
			fixture.Block(target + CVec.Directions[0], false);
			Assert.That(fixture.HasIncoming(sources, target), Is.True);
			Assert.That(fixture.FullSearch(sources, target), Is.Not.Empty);
		}

		[Test]
		public void OccupiedInitialSourceAndBridgeExitMustKeepTheOriginalSearch()
		{
			var fixture = new MovementFixture();
			var target = new CPos(4, 4);
			foreach (var direction in CVec.Directions)
				fixture.Block(target + direction);

			var adjacentSources = new[] { target + CVec.Directions[0] };
			Assert.That(fixture.HasIncoming(adjacentSources, target), Is.True);
			Assert.That(fixture.FullSearch(adjacentSources, target), Is.Not.Empty);
			Assert.That(fixture.HasIncoming(new[] { target }, target), Is.True);
			fixture.ActorMap.CustomMovementLayers = new ICustomMovementLayer[] { null, new ExitLayer() };
			Assert.That(fixture.HasIncoming(new[] { CPos.Zero }, target), Is.True);
			Assert.That(fixture.HasIncoming(new[] { CPos.Zero }, new CPos(4, 4, 1)), Is.True);
		}

		[Test]
		public void EnclosedByCliffsOrMapEdgesIsUnreachable()
		{
			var fixture = new MovementFixture();
			var target = CPos.Zero;
			var sources = new[] { new CPos(7, 7), new CPos(6, 7) };
			fixture.World.Map.Height[target] = 3;
			Assert.That(fixture.HasIncoming(sources, target), Is.False);
			Assert.That(fixture.FullSearch(sources, target), Is.Empty);
			fixture.World.Map.Height[new CPos(1, 1)] = 3;
			Assert.That(fixture.HasIncoming(sources, target), Is.True);
		}

		[Test]
		public void EarlyRejectionNeverRemovesAnExistingPathAcrossRandomObstaclesAndHeights()
		{
			var random = new Random(1729);
			var rejected = 0;
			for (var run = 0; run < 100; run++)
			{
				var fixture = new MovementFixture();
				for (var y = 0; y < 8; y++)
					for (var x = 0; x < 8; x++)
					{
						var cell = new CPos(x, y);
						fixture.Block(cell, random.Next(4) == 0);
						fixture.World.Map.Height[cell] = (byte)(random.Next(3) == 0 ? 3 : 0);
					}

				var target = new CPos(random.Next(8), random.Next(8));
				fixture.Block(target, false);
				var sources = new[] { new CPos(random.Next(8), random.Next(8)), new CPos(random.Next(8), random.Next(8)) };
				if (fixture.HasIncoming(sources, target))
					continue;

				rejected++;
				Assert.That(fixture.FullSearch(sources, target), Is.Empty, $"Scenario {run}");
			}

			Assert.That(rejected, Is.GreaterThan(0));
		}

		[Test, Explicit("Measures pathfinding only; does not launch gameplay or a replay.")]
		public void MeasureSurroundedTankSearch()
		{
			var fixture = new MovementFixture(128);
			var target = new CPos(64, 64);
			var sources = new[] { new CPos(1, 1), new CPos(1, 2), new CPos(2, 1) };
			foreach (var direction in CVec.Directions)
				fixture.Block(target + direction);
			Assert.That(fixture.FullSearch(sources, target), Is.Empty);
			var watch = Stopwatch.StartNew();
			for (var i = 0; i < 20; i++)
				Assert.That(fixture.FullSearch(sources, target), Is.Empty);
			TestContext.WriteLine($"Original full search, 20 tanks: {watch.Elapsed.TotalMilliseconds:F2} ms");
			watch.Restart();
			for (var i = 0; i < 20; i++)
				Assert.That(fixture.Finder.FindPath(null, sources, target, BlockedByActor.All, 125, null, null, true, null), Is.Empty);
			TestContext.WriteLine($"Early rejection, 20 tanks: {watch.Elapsed.TotalMilliseconds:F2} ms");
		}
	}
}
