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
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Orders;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Test
{
	[TestFixture]
	[NonParallelizable]
	public class ScreenMapSelectionTest
	{
		sealed class Position : IOccupySpace
		{
			public WPos CenterPosition { get; set; }
			public CPos TopLeft { get; set; }
			public (CPos Cell, SubCell SubCell)[] OccupiedCells() => Array.Empty<(CPos, SubCell)>();
		}

		static void Set(object instance, string name, object value)
		{
			var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
			var field = instance.GetType().GetField(name, flags) ?? instance.GetType().GetField($"<{name}>k__BackingField", flags);
			field.SetValue(instance, value);
		}

		static (ScreenMap Map, Actor Tank) Create(int x = 100, int y = 100, int z = 0)
		{
			var renderer = (WorldRenderer)RuntimeHelpers.GetUninitializedObject(typeof(WorldRenderer));
			Set(renderer, "TileSize", new Size(60, 30));
			Set(renderer, "TileScale", 1448);
			var actor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			Set(actor, "IsInWorld", true);
			Set(actor, "Info", new ActorInfo("tank", Array.Empty<TraitInfo>()));
			Set(actor, "OccupiesSpace", new Position { CenterPosition = new WPos(x * 1448 / 60, y * 1448 / 30, z * 1448 / 30) });
			var bounds = new Polygon(new Rectangle(70, 40, 60, 70));
			var partition = new SpatiallyPartitioned<Actor>(1000, 1000, 50);
			partition.Add(actor, bounds.BoundingRect);
			var map = (ScreenMap)RuntimeHelpers.GetUninitializedObject(typeof(ScreenMap));
			Set(map, "partitionedMouseActors", partition);
			Set(map, "worldRenderer", renderer);
			Set(map, "actorIsInWorld", (Func<Actor, bool>)(a => a.IsInWorld));
			Set(map, "selectActorAndBounds", (Func<Actor, ActorBoundsPair>)(a => new ActorBoundsPair(a, bounds)));
			return (map, actor);
		}

		static IEnumerable<Actor> Drag(ScreenMap map, int2 a, int2 b) => map.ActorsInSelectionBox(a, b);

		[Test]
		public void OverlappingTankBodyDoesNotSelectAnOutsideCenter()
		{
			var (map, tank) = Create();
			CollectionAssert.DoesNotContain(Drag(map, new int2(60, 50), new int2(90, 90)), tank);
		}

		[TestCase(90, 90, 100, 100)]
		[TestCase(100, 100, 90, 90)]
		[TestCase(100, 90, 110, 100)]
		[TestCase(90, 100, 100, 110)]
		[TestCase(90, 100, 110, 100)]
		public void DragIncludesBothEndpointsInEveryDirection(int ax, int ay, int bx, int by)
		{
			var (map, tank) = Create();
			CollectionAssert.Contains(Drag(map, new int2(ax, ay), new int2(bx, by)), tank);
		}

		[Test]
		public void CenterCanBeOutsideAnOffsetClickRectangle()
		{
			var (map, tank) = Create(150, 150);
			CollectionAssert.Contains(Drag(map, new int2(145, 145), new int2(155, 155)), tank);
		}

		[Test]
		public void DragUsesProjectedHeightAndSkipsRemovedActors()
		{
			var (map, tank) = Create(100, 100, 30);
			CollectionAssert.Contains(Drag(map, new int2(95, 65), new int2(105, 75)), tank);
			CollectionAssert.IsEmpty(Drag(map, new int2(95, 95), new int2(105, 105)));
			Set(tank, "IsInWorld", false);
			CollectionAssert.IsEmpty(Drag(map, new int2(95, 65), new int2(105, 75)));
		}

		[Test]
		public void SingleClickStillUsesTheWholeTankBody()
		{
			var (map, tank) = Create();
			CollectionAssert.Contains(map.ActorsAtMouse(new int2(75, 45)).Select(x => x.Actor), tank);
			CollectionAssert.IsEmpty(map.ActorsAtMouse(new int2(69, 45)));
		}

		[TestCase(1, 1, null)]
		[TestCase(1, 2, null)]
		[TestCase(1, 3, null)]
		[TestCase(1, 4, null)]
		[TestCase(2, 1, null)]
		[TestCase(2, 2, null)]
		[TestCase(2, 3, null)]
		[TestCase(2, 5, null)]
		[TestCase(2, 6, null)]
		[TestCase(3, 1, null)]
		[TestCase(3, 2, null)]
		[TestCase(3, 3, null)]
		[TestCase(3, 3, "xxx x_x xxx")]
		[TestCase(3, 4, null)]
		[TestCase(3, 5, null)]
		[TestCase(4, 2, null)]
		[TestCase(4, 3, "xxx= xxx= xxx=")]
		[TestCase(4, 4, null)]
		[TestCase(5, 3, "xxxx= xxxx= xxxx=")]
		[TestCase(5, 4, null)]
		[TestCase(6, 4, "====== ====== ====== ======")]
		public void BuildingHoverCursorAndClickUseOnlyOccupiedFoundation(int width, int depth, string foundation)
		{
			foundation ??= new string('x', width * depth);
			var (screenMap, actor) = Create();
			var grid = new MapGrid(new MiniYaml("", MiniYaml.FromString("Type: RectangularIsometric\nTileSize: 60,30")));
			var map = (Map)RuntimeHelpers.GetUninitializedObject(typeof(Map));
			Set(map, "Grid", grid);
			Set(map, "Height", new CellLayer<byte>(grid.Type, new Size(24, 24)));
			Set(map, "Ramp", new CellLayer<byte>(grid.Type, new Size(24, 24)));

			var world = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
			Set(world, "Map", map);
			Set(world, "ScreenMap", screenMap);
			Set(world, "Selection", new Selection());
			Set(actor, "World", world);
			Set(actor, "Owner", RuntimeHelpers.GetUninitializedObject(typeof(Player)));
			var origin = new CPos(12, 5);
			Set(actor, "OccupiesSpace", new Position { TopLeft = origin, CenterPosition = map.CenterOfCell(origin) });

			var building = new BuildingInfo();
			FieldLoader.Load(building, new MiniYaml("", MiniYaml.FromString($"Dimensions: {width},{depth}\nFootprint: {foundation}")));
			var info = new IsometricSelectableInfo();
			FieldLoader.Load(info, new MiniYaml("", MiniYaml.FromString("UseFootprintForMouseover: true")));
			Set(actor, "Info", new ActorInfo("building", new TraitInfo[] { building, info, new TargetableInfo() }));

			var renderer = (WorldRenderer)typeof(ScreenMap).GetField("worldRenderer", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(screenMap);
			var view = (Viewport)RuntimeHelpers.GetUninitializedObject(typeof(Viewport));
			Set(view, "zoom", 1f);
			Set(view, "graphicSettings", new GraphicSettings { UIScale = 1f });
			Set(renderer, "Viewport", view);
			var bounds = ((IMouseBounds)new IsometricSelectable(actor, info)).MouseoverBounds(actor, renderer);
			var partition = new SpatiallyPartitioned<Actor>(1000, 1000, 50);
			partition.Add(actor, bounds.BoundingRect);
			Set(screenMap, "partitionedMouseActors", partition);
			Set(screenMap, "selectActorAndBounds", (Func<Actor, ActorBoundsPair>)(a => new ActorBoundsPair(a, bounds)));

			var orders = (UnitOrderGenerator)RuntimeHelpers.GetUninitializedObject(typeof(UnitOrderGenerator));
			Set(orders, "worldSelectCursor", "select");
			Set(orders, "worldDefaultCursor", "default");
			var previousSettings = Game.Settings;
			Game.Settings = (Settings)RuntimeHelpers.GetUninitializedObject(typeof(Settings));
			Set(Game.Settings, "Game", new GameSettings());
			Set(Game.Settings, "Debug", new DebugSettings());
			try
			{
				void Check(int2 pixel, bool hit)
				{
					var found = hit ? actor : null;
					Assert.That(SelectionUtils.SelectHighestPriorityActorAtPoint(world, pixel, Modifiers.None).SingleOrDefault(), Is.SameAs(found), $"hover at {pixel}");
					Assert.That(orders.GetCursor(world, origin, pixel, new MouseInput { Location = pixel }), Is.EqualTo(hit ? "select" : "default"), $"cursor at {pixel}");
					Assert.That(SelectionUtils.SelectActorsInBoxWithDeadzone(world, pixel, pixel, Modifiers.None).SingleOrDefault(), Is.SameAs(found), $"click at {pixel}");
				}

				foreach (var cell in building.Footprint)
					Check(renderer.ScreenPxPosition(map.CenterOfCell(origin + cell.Key)), cell.Value != FootprintCellType.Empty);

				var center = renderer.ScreenPxPosition(map.CenterOfCell(origin));
				var halfHeight = grid.TileSize.Height / 2;
				Check(center - new int2(0, halfHeight - 1), true);
				Check(center - new int2(0, halfHeight + 1), false);
			}
			finally
			{
				Game.Settings = previousSettings;
			}
		}

		[TestCase(89, 100)]
		[TestCase(111, 100)]
		[TestCase(100, 89)]
		[TestCase(100, 111)]
		public void CenterOnePixelOutsideAnyEdgeIsExcluded(int x, int y)
		{
			var (map, tank) = Create(x, y);
			CollectionAssert.DoesNotContain(Drag(map, new int2(90, 90), new int2(110, 110)), tank);
		}

		[Test]
		public void SelectionControllerUsesCentersForDragsAndBodyBoundsWithinTheDeadzone()
		{
			var (map, tank) = Create();
			var world = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
			Set(world, "ScreenMap", map);
			Set(tank, "World", world);
			Set(tank, "Owner", RuntimeHelpers.GetUninitializedObject(typeof(Player)));
			Set(tank, "Info", new ActorInfo("tank", new TraitInfo[] { new SelectableInfo() }));
			var previousSettings = Game.Settings;
			Game.Settings = (Settings)RuntimeHelpers.GetUninitializedObject(typeof(Settings));
			Set(Game.Settings, "Game", new GameSettings());
			Set(Game.Settings, "Debug", new DebugSettings());
			try
			{
				CollectionAssert.IsEmpty(SelectionUtils.SelectActorsInBoxWithDeadzone(world, new int2(60, 50), new int2(90, 90), Modifiers.None));
				CollectionAssert.Contains(SelectionUtils.SelectActorsInBoxWithDeadzone(world, new int2(90, 90), new int2(110, 110), Modifiers.None), tank);
				CollectionAssert.Contains(SelectionUtils.SelectActorsInBoxWithDeadzone(world, new int2(74, 44), new int2(75, 45), Modifiers.None), tank);
			}
			finally
			{
				Game.Settings = previousSettings;
			}
		}

		[Test]
		public void EqualPriorityMixedUnitsSelectTogetherAndShiftCombineAddsUnits()
		{
			var owner = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
			var world = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
			var traitDictType = typeof(World).GetField("TraitDict", BindingFlags.Instance | BindingFlags.NonPublic).FieldType;
			Set(world, "TraitDict", Activator.CreateInstance(traitDictType, true));

			var renderer = (WorldRenderer)RuntimeHelpers.GetUninitializedObject(typeof(WorldRenderer));
			Set(renderer, "TileSize", new Size(60, 30));
			Set(renderer, "TileScale", 1448);

			var partition = new SpatiallyPartitioned<Actor>(1000, 1000, 50);
			var boundsByActor = new Dictionary<Actor, Polygon>();
			var map = (ScreenMap)RuntimeHelpers.GetUninitializedObject(typeof(ScreenMap));
			Set(map, "partitionedMouseActors", partition);
			Set(map, "worldRenderer", renderer);
			Set(map, "actorIsInWorld", (Func<Actor, bool>)(a => a.IsInWorld));
			Set(map, "selectActorAndBounds", (Func<Actor, ActorBoundsPair>)(a => new ActorBoundsPair(a, boundsByActor[a])));
			Set(world, "ScreenMap", map);

			uint nextActorId = 1;
			Actor AddUnit(string name, int x, int y, int priority)
			{
				var info = new ActorInfo(name, new TraitInfo[]
				{
					FieldLoader.Load<SelectableInfo>(new MiniYaml(null, MiniYaml.FromString($"Priority: {priority}")))
				});
				var a = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
				Set(a, "ActorID", nextActorId++);
				Set(a, "World", world);
				Set(a, "Owner", owner);
				Set(a, "Info", info);
				Set(a, "IsInWorld", true);
				Set(a, "OccupiesSpace", new Position { CenterPosition = new WPos(x * 1448 / 60, y * 1448 / 30, 0) });
				var poly = new Polygon(new Rectangle(x - 10, y - 10, 20, 20));
				boundsByActor[a] = poly;
				partition.Add(a, poly.BoundingRect);
				return a;
			}

			var tank = AddUnit("mtnk", 100, 100, 10);
			var harvester = AddUnit("cmin", 130, 100, 10);
			var mcv = AddUnit("amcv", 160, 100, 10);
			var building = AddUnit("gaweap", 190, 100, 3);

			var previousSettings = Game.Settings;
			Game.Settings = (Settings)RuntimeHelpers.GetUninitializedObject(typeof(Settings));
			Set(Game.Settings, "Game", new GameSettings());
			Set(Game.Settings, "Debug", new DebugSettings());
			try
			{
				// Mixed box selection includes tanks, harvesters, and MCVs together while excluding lower-priority buildings.
				var boxed = SelectionUtils.SelectActorsInBoxWithDeadzone(world, new int2(80, 80), new int2(210, 120), Modifiers.None).ToList();
				CollectionAssert.AreEquivalent(new[] { tank, harvester, mcv }, boxed);
				CollectionAssert.DoesNotContain(boxed, building);

				// Shift+click combines a harvester and MCV onto an existing tank selection.
				Set(world, "orderGenerator", RuntimeHelpers.GetUninitializedObject(typeof(UnitOrderGenerator)));
				var selection = new Selection();
				Set(selection, "worldNotifySelection", Array.Empty<INotifySelection>());
				selection.Combine(world, new[] { tank }, false, false);
				selection.Combine(world, new[] { harvester }, true, true);
				selection.Combine(world, new[] { mcv }, true, true);
				CollectionAssert.AreEquivalent(new[] { tank, harvester, mcv }, selection.Actors);
			}
			finally
			{
				Game.Settings = previousSettings;
			}
		}
	}
}
