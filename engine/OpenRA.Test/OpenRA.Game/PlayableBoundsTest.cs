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

using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenRA.Graphics;
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Pathfinder;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Test
{
	[TestFixture]
	public class PlayableBoundsTest
	{
		static void Set(object instance, string name, object value)
		{
			instance.GetType().GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).SetValue(instance, value);
		}

		static Map CreateMap(int width, int height, Rectangle playableBounds, bool includePlayableBounds = true,
			MapGridType gridType = MapGridType.RectangularIsometric)
		{
			var grid = new MapGrid(new MiniYaml("", MiniYaml.FromString($"Type: {gridType}")));
			var map = (Map)RuntimeHelpers.GetUninitializedObject(typeof(Map));
			Set(map, "Grid", grid);
			Set(map, "<MapSize>k__BackingField", new int2(width, height));
			Set(map, "Bounds", includePlayableBounds ? new Rectangle(1, 1, width - 2, height - 2) : playableBounds);
			Set(map, "PlayableBounds", includePlayableBounds ? playableBounds : Rectangle.Empty);
			Set(map, "<Height>k__BackingField", new CellLayer<byte>(gridType, new Size(width, height)));
			Set(map, "<Ramp>k__BackingField", new CellLayer<byte>(gridType, new Size(width, height)));
			Set(map, "<CustomTerrain>k__BackingField", new CellLayer<byte>(gridType, new Size(width, height)));
			return map;
		}

		[Test]
		public void SamiUsesNativeMarginsWithoutMapMetadata()
		{
			var map = CreateMap(182, 178, new Rectangle(1, 17, 180, 160), false);
			Assert.That(map.UsableBounds, Is.EqualTo(new Rectangle(2, 17, 178, 151)));
			Assert.That(map.ProjectedCameraTopLeft, Is.EqualTo(new WPos(2 * 1448, 11 * 724, 0)));
			Assert.That(map.ProjectedCameraBottomRight, Is.EqualTo(new WPos(180 * 1448, 169 * 724, 0)));
			foreach (var uv in new[] { new MPos(2, 18), new MPos(179, 62), new MPos(90, 17), new MPos(90, 167) })
				Assert.That(map.ContainsPlayableCell(uv.ToCPos(map)), Is.True);
			foreach (var uv in new[] { new MPos(1, 62), new MPos(180, 62), new MPos(90, 16), new MPos(90, 168) })
				Assert.That(map.ContainsPlayableCell(uv.ToCPos(map)), Is.False);
			Assert.That(map.ContainsShroudCell(new PPos(90, 11)), Is.True, "The camera's terrain margin must not be permanently shrouded.");
			Assert.That(map.ContainsShroudCell(new PPos(-1, 11)), Is.False);
		}

		[TestCase(90, 98, 2, 4, 86, 88)]
		[TestCase(120, 125, 4, 5, 111, 114)]
		[TestCase(68, 78, 2, 4, 64, 68)]
		public void CameraExtentMatchesNativeClamp(int width, int height, int x, int y, int w, int h)
		{
			var map = CreateMap(width, height * 2, new Rectangle(x, y * 2, w, h * 2 + 2));
			// before the importer's origin translation; subtracts half the viewport.
			var nativeLeft = (2 * x - width) * 30;
			var nativeTop = (width + 2 * y - 5) * 15;
			var offsetX = width * 30;
			var offsetY = -(width + 1) * 15;
			Assert.That(map.ProjectedCameraTopLeft.X * 60 / 1448, Is.EqualTo(nativeLeft + offsetX));
			Assert.That(map.ProjectedCameraTopLeft.Y * 30 / 1448, Is.EqualTo(nativeTop + offsetY));
			Assert.That(map.ProjectedCameraBottomRight.X * 60 / 1448, Is.EqualTo(nativeLeft + 60 * w + offsetX));
			Assert.That(map.ProjectedCameraBottomRight.Y * 30 / 1448, Is.EqualTo(nativeTop + 30 * h + 135 + offsetY));
		}

		[Test]
		public void TerrainMarginUsesNormalFogWithoutRevealingTheInterior()
		{
			var map = CreateMap(182, 178, new Rectangle(1, 17, 180, 160), false);
			map.SetBounds(new PPos(1, 17), new PPos(180, 176));
			var world = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
			Set(world, "Map", map);
			var actor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
			Set(player, "PlayerActor", actor);
			Set(actor, "World", world);
			Set(actor, "<Owner>k__BackingField", player);
			var shroud = new Shroud(actor, new ShroudInfo());
			Set(shroud, "fogEnabled", true);
			shroud.OnShroudChanged += _ => { };
			var margin = new PPos(90, 11);
			var inside = new PPos(90, 50);
			var untouched = new PPos(91, 50);
			Assert.That(shroud.GetVisibility(margin), Is.EqualTo(Shroud.CellVisibility.Hidden));
			var source = new object();
			shroud.AddSource(source, Shroud.SourceType.Visibility, new[] { margin, inside });
			((ITick)shroud).Tick(actor);
			Assert.That(shroud.GetVisibility(margin), Is.EqualTo(Shroud.CellVisibility.Explored | Shroud.CellVisibility.Visible));
			Assert.That(shroud.GetVisibility(inside), Is.EqualTo(shroud.GetVisibility(margin)));
			Assert.That(shroud.GetVisibility(untouched), Is.EqualTo(Shroud.CellVisibility.Hidden));
			Assert.That(shroud.RevealedCells, Is.EqualTo(1), "The terrain margin must not affect exploration statistics.");
			shroud.RemoveSource(source);
			((ITick)shroud).Tick(actor);
			Assert.That(shroud.GetVisibility(margin), Is.EqualTo(Shroud.CellVisibility.Explored));
			Assert.That(shroud.GetVisibility(inside), Is.EqualTo(Shroud.CellVisibility.Explored));
			Assert.That(shroud.RevealedCells, Is.Zero);
			shroud.ResetExploration();
			((ITick)shroud).Tick(actor);
			Assert.That(shroud.GetVisibility(margin), Is.EqualTo(Shroud.CellVisibility.Hidden));
		}


		sealed class TestRevealsMap : RevealsMap
		{
			public TestRevealsMap() : base(new RevealsMapInfo()) { }

			public PPos[] Cells(Actor self) { return ProjectedCells(self); }
		}

		[TestCase(MapGridType.RectangularIsometric, 182, 178)]
		[TestCase(MapGridType.RectangularIsometric, 362, 356)]
		[TestCase(MapGridType.Rectangular, 20, 40)]
		public void FullMapRevealIncludesTerrainMargins(MapGridType gridType, int width, int height)
		{
			var map = CreateMap(width, height, new Rectangle(2, 17, width - 4, height - 27), false, gridType);
			map.SetBounds(new PPos(2, 17), new PPos(width - 3, height - 11));
			var world = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
			Set(world, "Map", map);
			var actor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			var player = (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player));
			Set(player, "PlayerActor", actor);
			Set(actor, "World", world);
			Set(actor, "<Owner>k__BackingField", player);
			var shroud = new Shroud(actor, new ShroudInfo());
			Set(shroud, "fogEnabled", true);
			shroud.OnShroudChanged += _ => { };
			var reveal = new TestRevealsMap();
			var cells = reveal.Cells(actor);
			// Spy Satellite uses passive visibility so enemy gap generators still work.
			shroud.AddSource(reveal, Shroud.SourceType.PassiveVisibility, cells);
			((ITick)shroud).Tick(actor);
			foreach (var cell in map.ShroudCells)
				Assert.That(shroud.GetVisibility(cell), Is.EqualTo(Shroud.CellVisibility.Explored | Shroud.CellVisibility.Visible), $"Unrevealed terrain: {cell}");
			Assert.That(shroud.RevealedCells, Is.EqualTo(map.ProjectedCells.Length));

			var margin = gridType == MapGridType.RectangularIsometric ? new PPos(width / 2, 11) : new PPos(2, 17);
			var gap = new object();
			shroud.AddSource(gap, Shroud.SourceType.Shroud, new[] { margin });
			((ITick)shroud).Tick(actor);
			Assert.That(shroud.GetVisibility(margin), Is.EqualTo(Shroud.CellVisibility.Hidden));
			shroud.RemoveSource(gap);
			((ITick)shroud).Tick(actor);
			Assert.That(shroud.GetVisibility(margin), Is.EqualTo(Shroud.CellVisibility.Explored | Shroud.CellVisibility.Visible));

			shroud.RemoveSource(reveal);
			((ITick)shroud).Tick(actor);
			foreach (var cell in map.ShroudCells)
				Assert.That(shroud.GetVisibility(cell), Is.EqualTo(Shroud.CellVisibility.Explored), $"Visibility retained after disabling: {cell}");
			Assert.That(shroud.GetVisibility(new PPos(-1, 11)), Is.EqualTo(Shroud.CellVisibility.Hidden));
		}

		[TestCase(1f, 1f)]
		[TestCase(0.5f, 1f)]
		[TestCase(2f, 1f)]
		[TestCase(1f, 1.5f)]
		[TestCase(0.5f, 1.5f)]
		public void CameraEdgesAccountForTheVisibleAreaAtEveryZoom(float zoom, float uiScale)
		{
			var viewport = (Viewport)RuntimeHelpers.GetUninitializedObject(typeof(Viewport));
			var native = new int2(1920, 1080);
			var size = (1f / zoom * new float2(native)).ToInt2();
			var visible = new Rectangle(0, 0, (int)(native.X / uiScale) - 168, (int)(native.Y / uiScale) - 32);
			var mapBounds = Rectangle.FromLTRB(60, 255, 10860, 2670);
			Set(viewport, "graphicSettings", new GraphicSettings { UIScale = uiScale });
			Set(viewport, "zoom", zoom);
			Set(viewport, "viewportSize", size);
			Set(viewport, "clampBounds", mapBounds);
			viewport.SetViewBounds(visible);
			var limits = new object[] { int2.Zero, int2.Zero };
			typeof(Viewport).GetMethod("GetCenterLimits", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(viewport, limits);
			var min = (int2)limits[0];
			var max = (int2)limits[1];
			var visibleSize = (uiScale / zoom * new float2(visible.Right, visible.Bottom)).ToInt2();
			Assert.That(min - size / 2, Is.EqualTo(mapBounds.TopLeft));
			Assert.That(max - size / 2 + visibleSize, Is.EqualTo(mapBounds.BottomRight));
			viewport.SetViewBounds(null);
			typeof(Viewport).GetMethod("GetCenterLimits", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(viewport, limits);
			Assert.That((int2)limits[1] - size / 2 + size, Is.EqualTo(mapBounds.BottomRight), "Observer/full-screen view must restore the full viewport.");
		}

		[Test]
		public void RectangularMapsUseTheirOwnBoundsWithoutConfiguration()
		{
			var map = CreateMap(20, 40, new Rectangle(2, 4, 16, 32), false, MapGridType.Rectangular);
			for (var y = 0; y < 40; y++)
				for (var x = 0; x < 20; x++)
					Assert.That(map.ContainsPlayableCell(new CPos(x, y)), Is.EqualTo(map.Bounds.Contains(x, y)));
			var world = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
			Set(world, "Map", map);
			var building = new BuildingInfo();
			Set(building, "AllowInvalidPlacement", true);
			Set(building, "Footprint", new System.Collections.Generic.Dictionary<CVec, FootprintCellType>
			{
				[CVec.Zero] = FootprintCellType.Occupied,
				[new CVec(1, 0)] = FootprintCellType.Occupied
			});
			Assert.That(world.CanPlaceBuilding(new CPos(17, 12), null, building, null), Is.False);
			Assert.That(world.CanPlaceBuilding(new CPos(16, 12), null, building, null), Is.True);
		}

		// Direct translation of classic YR, before the importer's coordinate transform.
		static bool OriginalContains(int x, int y, int width, Rectangle local, int level, bool ramp)
		{
			if (ramp && x + y < width + 2 * local.Y + 4 + level)
				level++;
			return x + y > width + 2 * local.Y + level
				&& x + y <= width + 2 * (local.Y + local.Height) + 2 + level
				&& x - y < 2 * (local.X + local.Width) - width
				&& y - x < width - 2 * local.X;
		}

		[TestCase(90, 98, 2, 4, 86, 88)]
		[TestCase(120, 125, 4, 5, 111, 114)]
		[TestCase(68, 78, 2, 4, 64, 68)]
		public void EveryCellAndHeightMatchesOriginalUsableArea(int width, int height, int left, int top, int localWidth, int localHeight)
		{
			var local = new Rectangle(left, top, localWidth, localHeight);
			var map = CreateMap(width, 2 * height, new Rectangle(left, 2 * top, localWidth, 2 * localHeight + 2));
			for (var v = 0; v < 2 * height; v++)
				for (var u = 0; u < width; u++)
					for (byte level = 0; level <= 16; level++)
						for (byte ramp = 0; ramp <= 1; ramp++)
						{
							var uv = new MPos(u, v);
							var cell = uv.ToCPos(map);
							map.Height[cell] = level;
							map.Ramp[cell] = ramp;
							var x = (2 * u + (v & 1) + v) / 2 + 1;
							var y = v - x + width + 1;
							var expected = OriginalContains(x, y, width, local, level, ramp != 0);
							if (map.ContainsPlayableCell(cell) != expected)
								Assert.Fail($"Original boundary mismatch: {uv}, height {level}, ramp {ramp}");
						}
		}

		[TestCase(true)]
		[TestCase(false)]
		public void StaggeredRightEdgeAndWholeBuildingFootprintAreChecked(bool includePlayableBounds)
		{
			var map = CreateMap(20, 40, new Rectangle(2, 4, 16, 32), includePlayableBounds);
			var edge = new MPos(17, 12).ToCPos(map);
			Assert.That(map.ContainsPlayableCell(edge), Is.True);
			Assert.That(map.ContainsPlayableCell(edge + new CVec(1, 0)), Is.False);
			var world = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
			Set(world, "Map", map);
			var building = new BuildingInfo();
			Set(building, "AllowInvalidPlacement", true);
			Set(building, "Footprint", new System.Collections.Generic.Dictionary<CVec, FootprintCellType>
			{
				[CVec.Zero] = FootprintCellType.Occupied,
				[new CVec(1, 0)] = FootprintCellType.OccupiedPassable
			});
			Assert.That(world.CanPlaceBuilding(edge, null, building, null), Is.False);
			Assert.That(world.CanPlaceBuilding(edge - new CVec(2, 0), null, building, null), Is.True);
		}

		[TestCase(true)]
		[TestCase(false)]
		public void OffMapMoveOrdersPreserveCurrentActivityAndSettledState(bool includePlayableBounds)
		{
			var map = CreateMap(20, 40, new Rectangle(2, 4, 16, 32), includePlayableBounds);
			var world = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
			Set(world, "Map", map);
			var actor = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
			Set(actor, "World", world);
			var activity = new OpenRA.Mods.Common.Activities.Wait(100);
			Set(actor, "currentActivity", activity);
			var mobile = (Mobile)RuntimeHelpers.GetUninitializedObject(typeof(Mobile));
			Set(mobile, "self", actor);
			mobile.IsSettled = true;
			var outside = new MPos(17, 13).ToCPos(map);
			foreach (var queued in new[] { false, true })
				((IResolveOrder)mobile).ResolveOrder(actor, new Order("Move", actor, Target.FromPos(map.CenterOfCell(outside)), queued));
			Assert.That(actor.CurrentActivity, Is.SameAs(activity));
			Assert.That(mobile.IsSettled, Is.True);
			var inside = new MPos(10, 12).ToCPos(map);
			Set(actor, "<IsInWorld>k__BackingField", true);
			Set(actor, "<OccupiesSpace>k__BackingField", mobile);
			Set(mobile, "<ToCell>k__BackingField", inside);
			Set(mobile, "<CenterPosition>k__BackingField", map.CenterOfCell(inside));
			Assert.That(mobile.MoveTo(outside), Is.TypeOf<OpenRA.Mods.Common.Activities.Wait>());
			Set(mobile, "moveWrappers", System.Array.Empty<IWrapMove>());
			Set(mobile, "<CenterPosition>k__BackingField", map.CenterOfCell(inside) + new WVec(0, 0, 1000));
			Assert.That(mobile.MoveTo(outside), Is.TypeOf<OpenRA.Mods.Common.Activities.Move>(), "Airborne/parachuting movement must keep its previous activity.");
		}

		[TestCase(true)]
		[TestCase(false)]
		public void GroundPathAndLandingUseSeparateBounds(bool includePlayableBounds)
		{
			var map = CreateMap(20, 40, new Rectangle(2, 4, 16, 32), includePlayableBounds);
			var world = (World)RuntimeHelpers.GetUninitializedObject(typeof(World));
			Set(world, "Map", map);
			var locomotor = (Locomotor)RuntimeHelpers.GetUninitializedObject(typeof(Locomotor));
			Set(locomotor, "world", world);
			var costs = new CellLayer<short>(MapGridType.RectangularIsometric, new Size(20, 40));
			costs.Clear(100);
			Set(locomotor, "cellsCost", new[] { costs });
			var outside = new MPos(17, 13).ToCPos(map);
			var inside = new MPos(16, 13).ToCPos(map);
			var actorMap = (ActorMap)RuntimeHelpers.GetUninitializedObject(typeof(ActorMap));
			actorMap.CustomMovementLayers = new ICustomMovementLayer[1];
			Set(world, "ActorMap", actorMap);
			Assert.That(map.Contains(outside), Is.True, "The flight/storage margin must remain available.");
			Assert.That(locomotor.MovementCostForCell(outside), Is.EqualTo(PathGraph.MovementCostForUnreachableCell));
			Assert.That(PathSearch.CellAllowsMovement(world, locomotor, outside, null), Is.True, "An edge reinforcement may enter the playable area from its spawn cell.");
			Assert.That(locomotor.MovementCostForCell(inside), Is.EqualTo(100));
			Assert.That(PathSearch.CellAllowsMovement(world, locomotor, inside, null), Is.True);
			using (var outward = PathSearch.ToTargetCell(world, locomotor, null, new[] { inside }, outside,
				BlockedByActor.None, 100, laneBias: false, heuristic: (_, _) => 0))
				Assert.That(outward.FindPath(), Is.Empty);
			using (var inward = PathSearch.ToTargetCell(world, locomotor, null, new[] { outside }, inside,
				BlockedByActor.None, 100, laneBias: false, heuristic: (_, _) => 0))
				Assert.That(inward.FindPath(), Is.Not.Empty, "An edge reinforcement must still enter the map.");
			Assert.That(locomotor.MovementCostToEnterCell(null, outside, BlockedByActor.None, null, checkPlayableBounds: false), Is.EqualTo(100));
			var mobileInfo = new MobileInfo();
			Set(mobileInfo, "locomotor", locomotor);
			Assert.That(mobileInfo.CanEnterCell(world, null, outside, check: BlockedByActor.None), Is.False);
			Assert.That(mobileInfo.CanEnterCell(world, null, outside, SubCell.FullCell, null, BlockedByActor.None, false), Is.True);
			Set(actorMap, "map", map);
			var nodeType = typeof(ActorMap).GetNestedType("InfluenceNode", BindingFlags.NonPublic);
			var layerType = typeof(CellLayer<>).MakeGenericType(nodeType);
			var layers = System.Array.CreateInstance(layerType, 1);
			layers.SetValue(System.Activator.CreateInstance(layerType, map), 0);
			Set(actorMap, "influence", layers);
			Set(locomotor, "sharesCell", true);
			Assert.That(locomotor.GetAvailableSubCell(null, outside, BlockedByActor.All), Is.EqualTo(SubCell.Invalid));
			Assert.That(locomotor.GetAvailableSubCell(null, outside, BlockedByActor.All, checkPlayableBounds: false), Is.EqualTo(map.Grid.DefaultSubCell));
			costs[outside] = PathGraph.MovementCostForUnreachableCell;
			Assert.That(locomotor.MovementCostToEnterCell(null, outside, BlockedByActor.None, null, checkPlayableBounds: false), Is.EqualTo(PathGraph.MovementCostForUnreachableCell));
		}
	}
}
