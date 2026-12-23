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
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Activities;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Activities;
using OpenRA.Mods.Common.Orders;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Primitives;
using OpenRA.Traits;
using OpenRA.Widgets;

namespace OpenRA.Test
{
	[TestFixture]
	[NonParallelizable]
	public class Ra2RepeatedMoveClickTest
	{
		static void SetField(object instance, string name, object value)
		{
			var type = instance.GetType();
			FieldInfo field = null;
			while (type != null && field == null)
			{
				field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
					?? type.GetField($"<{name}>k__BackingField", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
				type = type.BaseType;
			}

			Assert.That(field, Is.Not.Null, $"Field {name} not found on {instance.GetType().Name}");
			field.SetValue(instance, value);
		}

		sealed class DummyActivity : Activity
		{
			public override bool Tick(Actor self) => false;
		}

		sealed class CountingOrderGenerator : UnitOrderGenerator
		{
			public int OrderCalls;

			public override bool InputOverridesSelection(World world, int2 xy, MouseInput mi) => true;

			public override IEnumerable<Order> Order(World world, CPos cell, int2 worldPixel, MouseInput mi)
			{
				OrderCalls++;
				return Array.Empty<Order>();
			}
		}

		static (Actor Actor, Mobile Mobile, Map Map) CreateUnit(bool sharesCell, bool useRa2PathFinder)
		{
			var fixture = new PathReachabilityTest.MovementFixture(16);
			var world = fixture.World;
			var map = world.Map;

			var actor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			var mobile = (Mobile)RuntimeHelpers.GetUninitializedObject(typeof(Mobile));
			var mobileInfo = new MobileInfo();
			var locomotorInfo = fixture.Locomotor.Info;
			SetField(locomotorInfo, "SharesCell", sharesCell);
			SetField(locomotorInfo, "MoveIntoShroud", true);
			SetField(mobileInfo, "locomotor", fixture.Locomotor);
			SetField(mobileInfo, "<LocomotorInfo>k__BackingField", locomotorInfo);

			SetField(actor, "World", world);
			SetField(actor, "created", true);
			SetField(actor, "<Owner>k__BackingField", RuntimeHelpers.GetUninitializedObject(typeof(Player)));
			SetField(actor, "<OccupiesSpace>k__BackingField", mobile);

			SetField(mobile, "Info", mobileInfo);
			SetField(mobile, "self", actor);
			SetField(mobile, "<Locomotor>k__BackingField", fixture.Locomotor);
			SetField(mobile, "moveWrappers", Array.Empty<IWrapMove>());
			SetField(mobile, "<FromCell>k__BackingField", new CPos(2, 2));
			SetField(mobile, "<ToCell>k__BackingField", new CPos(2, 2));
			SetField(mobile, "<PathFinder>k__BackingField", useRa2PathFinder
				? (IPathFinder)new Ra2PathFinder(actor)
				: new PathFinder(actor));

			return (actor, mobile, map);
		}

		static Move StartActiveMove(Actor actor, CPos dest, List<CPos> fakePath)
		{
			var move = new Move(actor, dest, WDist.FromCells(8), null, true);
			SetField(move, "path", fakePath);
			SetField(move, "<State>k__BackingField", ActivityState.Active);
			actor.QueueActivity(false, move);
			return move;
		}

		static void ResolveMoveOrder(Actor actor, Mobile mobile, CPos targetCell, bool queued = false)
		{
			var pos = new WPos(targetCell.X * 1024 + 512, targetCell.Y * 1024 + 512, 0);
			var order = new Order("Move", actor, Target.FromPos(pos), queued);
			((IResolveOrder)mobile).ResolveOrder(actor, order);
		}

		static List<CPos> GetStoredPath(Move move)
		{
			var field = typeof(Move).GetField("path", BindingFlags.Instance | BindingFlags.NonPublic);
			Assert.That(field, Is.Not.Null);
			return (List<CPos>)field.GetValue(move);
		}

		[Test]
		public void VehicleReusesActiveMoveOnRepeatedSameCellClickAndClearsQueuedWaypoints()
		{
			var (actor, mobile, _) = CreateUnit(sharesCell: false, useRa2PathFinder: true);
			var dest = new CPos(10, 10);
			var cachedPath = new List<CPos> { new(10, 10), new(9, 9), new(8, 8) };
			var initialMove = StartActiveMove(actor, dest, cachedPath);
			initialMove.Queue(new DummyActivity());

			Assert.That(initialMove.NextActivity, Is.Not.Null);

			ResolveMoveOrder(actor, mobile, dest, queued: false);

			Assert.That(actor.CurrentActivity, Is.SameAs(initialMove));
			Assert.That(initialMove.IsCanceling, Is.False);
			var storedPath = GetStoredPath(initialMove);
			Assert.That(storedPath, Is.SameAs(cachedPath));
			Assert.That(storedPath.Count, Is.EqualTo(3));
			Assert.That(initialMove.NextActivity, Is.Null);
		}

		[Test]
		public void VehicleReplacesMoveWhenDestinationChanges()
		{
			var (actor, mobile, _) = CreateUnit(sharesCell: false, useRa2PathFinder: true);
			var initialMove = StartActiveMove(actor, new CPos(10, 10), new List<CPos> { new(10, 10) });

			ResolveMoveOrder(actor, mobile, new CPos(11, 10), queued: false);

			Assert.That(initialMove.IsCanceling, Is.True);
			Assert.That(initialMove.NextActivity, Is.TypeOf<Move>());
			Assert.That(((Move)initialMove.NextActivity).Destination, Is.EqualTo(new CPos(11, 10)));
		}

		[Test]
		public void VehicleQueuesNormallyWhenShiftQueuedToSameCell()
		{
			var (actor, mobile, _) = CreateUnit(sharesCell: false, useRa2PathFinder: true);
			var dest = new CPos(10, 10);
			var initialMove = StartActiveMove(actor, dest, new List<CPos> { dest });

			ResolveMoveOrder(actor, mobile, dest, queued: true);

			Assert.That(initialMove.IsCanceling, Is.False);
			Assert.That(initialMove.NextActivity, Is.TypeOf<Move>());
		}

		[Test]
		public void InfantryDoesNotShortCircuitRepeatedSameCellClick()
		{
			var (actor, mobile, _) = CreateUnit(sharesCell: true, useRa2PathFinder: true);
			var dest = new CPos(10, 10);
			var initialMove = StartActiveMove(actor, dest, new List<CPos> { dest });

			ResolveMoveOrder(actor, mobile, dest, queued: false);

			Assert.That(initialMove.IsCanceling, Is.True);
			Assert.That(initialMove.NextActivity, Is.TypeOf<Move>());
		}

		[Test]
		public void NonRa2PathFinderDoesNotShortCircuit()
		{
			var (actor, mobile, _) = CreateUnit(sharesCell: false, useRa2PathFinder: false);
			var dest = new CPos(10, 10);
			var initialMove = StartActiveMove(actor, dest, new List<CPos> { dest });

			ResolveMoveOrder(actor, mobile, dest, queued: false);

			Assert.That(initialMove.IsCanceling, Is.True);
			Assert.That(initialMove.NextActivity, Is.TypeOf<Move>());
		}

		[Test]
		public void ClassicMouseRepeatedRapidLeftClicksOnTerrainAlwaysIssueOrders()
		{
			var (actor, _, map) = CreateUnit(sharesCell: false, useRa2PathFinder: true);
			var world = actor.World;
			var owner = actor.Owner;
			var selection = new Selection();
			var actorsField = typeof(Selection).GetField("actors", BindingFlags.Instance | BindingFlags.NonPublic);
			Assert.That(actorsField, Is.Not.Null);
			((HashSet<Actor>)actorsField.GetValue(selection)).Add(actor);

			var grid = new MapGrid(new MiniYaml("", MiniYaml.FromString("Type: RectangularIsometric\nTileSize: 60,30")));
			SetField(map, "Grid", grid);
			SetField(map, "Height", new CellLayer<byte>(grid.Type, new Size(16, 16)));
			SetField(map, "Ramp", new CellLayer<byte>(grid.Type, new Size(16, 16)));

			var renderer = (WorldRenderer)RuntimeHelpers.GetUninitializedObject(typeof(WorldRenderer));
			SetField(renderer, "World", world);
			SetField(renderer, "TileSize", new Size(60, 30));
			SetField(renderer, "TileScale", 1448);

			var viewport = (Viewport)RuntimeHelpers.GetUninitializedObject(typeof(Viewport));
			SetField(viewport, "worldRenderer", renderer);
			SetField(viewport, "tileSize", new Size(60, 30));
			SetField(viewport, "zoom", 1f);
			SetField(viewport, "graphicSettings", new GraphicSettings { UIScale = 1f });
			SetField(renderer, "Viewport", viewport);

			var screenMap = (ScreenMap)RuntimeHelpers.GetUninitializedObject(typeof(ScreenMap));
			SetField(screenMap, "partitionedMouseActors", new SpatiallyPartitioned<Actor>(1000, 1000, 50));
			SetField(screenMap, "worldRenderer", renderer);
			SetField(screenMap, "actorIsInWorld", (Func<Actor, bool>)(a => a.IsInWorld));
			SetField(screenMap, "selectActorAndBounds", (Func<Actor, ActorBoundsPair>)(a => new ActorBoundsPair(a, Polygon.Empty)));

			var orderGenerator = (CountingOrderGenerator)RuntimeHelpers.GetUninitializedObject(typeof(CountingOrderGenerator));
			SetField(world, "ScreenMap", screenMap);
			SetField(world, "Selection", selection);
			SetField(world, "orderGenerator", orderGenerator);
			SetField(world, "LocalPlayer", owner);
			SetField(world, "renderPlayer", owner);

			var controller = (WorldInteractionControllerWidget)RuntimeHelpers.GetUninitializedObject(typeof(WorldInteractionControllerWidget));
			SetField(controller, "World", world);
			SetField(controller, "worldRenderer", renderer);

			var previousSettings = Game.Settings;
			var previousSound = Game.Sound;
			var previousMouseFocus = Ui.MouseFocusWidget;
			Game.Settings = (Settings)RuntimeHelpers.GetUninitializedObject(typeof(Settings));
			SetField(Game.Settings, "Game", new GameSettings { UseClassicMouseStyle = true });
			var dummySound = (Sound)RuntimeHelpers.GetUninitializedObject(typeof(Sound));
			dummySound.DisableAllSounds = true;
			Game.Sound = dummySound;
			Ui.MouseFocusWidget = null;

			try
			{
				var clickLocation = new int2(120, 120);
				var tapCounts = new[] { 1, 2, 3, 3, 3 };
				foreach (var tapCount in tapCounts)
				{
					controller.HandleMouseInput(new MouseInput(MouseInputEvent.Down, MouseButton.Left, clickLocation, int2.Zero, Modifiers.None, tapCount));
					controller.HandleMouseInput(new MouseInput(MouseInputEvent.Up, MouseButton.Left, clickLocation, int2.Zero, Modifiers.None, tapCount));
				}

				Assert.That(orderGenerator.OrderCalls, Is.EqualTo(tapCounts.Length));
			}
			finally
			{
				Ui.MouseFocusWidget = previousMouseFocus;
				Game.Sound = previousSound;
				Game.Settings = previousSettings;
			}
		}
	}
}
