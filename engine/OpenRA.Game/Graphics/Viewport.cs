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
using OpenRA.Primitives;

namespace OpenRA.Graphics
{
	[Flags]
	public enum ScrollDirection { None = 0, Up = 1, Left = 2, Down = 4, Right = 8 }

	public interface INotifyViewportZoomExtentsChanged
	{
		void ViewportZoomExtentsChanged(float minZoom, float maxZoom);
	}

	public static class ViewportExts
	{
		public static bool Includes(this ScrollDirection d, ScrollDirection s)
		{
			// PERF: Enum.HasFlag is slower and requires allocations.
			return (d & s) == s;
		}

		public static ScrollDirection Set(this ScrollDirection d, ScrollDirection s, bool val)
		{
			return (d.Includes(s) != val) ? d ^ s : d;
		}
	}

	public class Viewport
	{
		readonly WorldRenderer worldRenderer;
		readonly WorldViewportSizes viewportSizes;
		readonly GraphicSettings graphicSettings;

		// Map bounds (world-px)
		Rectangle mapBounds;
		readonly Rectangle originalMapBounds;
		readonly Size tileSize;

		// When true the whole visible area is kept inside the map bounds (the black area outside the map can never be scrolled into view).
		readonly bool clampToMapEdges;

		// Camera limits are independent of the usable-cell and shroud boundaries.
		Rectangle clampBounds;
		Rectangle? dynamicClipBounds;
		Rectangle? viewBounds;

		public Rectangle? DynamicCellBounds { get; private set; }
		public event Action DynamicBoundsChanged;

		// Viewport geometry (world-px)
		public int2 CenterLocation { get; private set; }

		public WPos CenterPosition => worldRenderer.ProjectedPosition(CenterLocation);

		public Rectangle Rectangle => new(TopLeft, new Size(viewportSize.X, viewportSize.Y));
		public Rectangle VisibleWorldRectangle
		{
			get
			{
				if (viewBounds is not { } bounds)
					return Rectangle;

				var tl = ViewToWorldPx(bounds.TopLeft);
				var br = ViewToWorldPx(bounds.BottomRight);
				return Rectangle.FromLTRB(tl.X, tl.Y, br.X, br.Y);
			}
		}
		public int2 TopLeft => CenterLocation - viewportSize / 2;
		public int2 BottomRight => CenterLocation + viewportSize / 2;
		int2 viewportSize;
		ProjectedCellRegion cells;
		bool cellsDirty = true;

		ProjectedCellRegion allCells;
		bool allCellsDirty = true;

		WorldViewport lastViewportDistance;
		Size lastNativeResolution;

		float zoom = 1f;
		bool unlockMinZoom;
		float unlockedMinZoomScale;
		float unlockedMinZoom = 1f;

		public float Zoom
		{
			get => zoom;

			private set
			{
				zoom = value;
				viewportSize = (1f / zoom * new float2(Game.Renderer.NativeResolution)).ToInt2();
				if (clampToMapEdges)
					CenterLocation = ClampCenter(CenterLocation);
				cellsDirty = true;
				allCellsDirty = true;
			}
		}

		/// <summary>Returns the valid range of viewport center positions that keep the visible area inside the map.</summary>
		void GetCenterLimits(out int2 min, out int2 max)
		{
			var half = viewportSize / 2;
			var topLeft = int2.Zero;
			var bottomRight = viewportSize;
			if (viewBounds.HasValue)
			{
				var bounds = viewBounds.Value;
				var scale = graphicSettings.UIScale / Zoom;
				topLeft = (scale * new float2(bounds.Left, bounds.Top)).ToInt2();
				bottomRight = (scale * new float2(bounds.Right, bounds.Bottom)).ToInt2();
			}

			var minX = clampBounds.Left + half.X - topLeft.X;
			var maxX = clampBounds.Right + half.X - bottomRight.X;
			if (minX > maxX)
				minX = maxX = (minX + maxX) / 2;

			var minY = clampBounds.Top + half.Y - topLeft.Y;
			var maxY = clampBounds.Bottom + half.Y - bottomRight.Y;
			if (minY > maxY)
				minY = maxY = (minY + maxY) / 2;

			min = new int2(minX, minY);
			max = new int2(maxX, maxY);
		}

		public void SetDynamicBounds(PPos tl, PPos br)
		{
			var map = worldRenderer.World.Map;
			if (map.Grid.Type == MapGridType.RectangularIsometric)
			{
				var projTl = new WPos(tl.U * 1448, tl.V * 724, 0);
				var projBr = new WPos(br.U * 1448 - 1, (br.V + 1) * 724 - 1, 0);
				var pxTl = worldRenderer.ScreenPxPosition(projTl);
				var pxBr = worldRenderer.ScreenPxPosition(projBr);
				mapBounds = Rectangle.FromLTRB(pxTl.X, pxTl.Y, pxBr.X, pxBr.Y);
			}
			else
			{
				var projTl = new WPos(tl.U * 1024, tl.V * 1024, 0);
				var projBr = new WPos(br.U * 1024 - 1, (br.V + 1) * 1024 - 1, 0);
				var pxTl = worldRenderer.ScreenPxPosition(projTl);
				var pxBr = worldRenderer.ScreenPxPosition(projBr);
				mapBounds = Rectangle.FromLTRB(pxTl.X, pxTl.Y, pxBr.X, pxBr.Y);
			}

			clampBounds = mapBounds;
			dynamicClipBounds = mapBounds;
			DynamicCellBounds = Rectangle.FromLTRB(tl.U, tl.V, br.U + 1, br.V + 1);
			ApplyDynamicBoundsZoom();
			if (clampToMapEdges)
				CenterLocation = ClampCenter(CenterLocation);
			cellsDirty = true;
			allCellsDirty = true;
			DynamicBoundsChanged?.Invoke();
		}

		public void ClearDynamicBounds()
		{
			mapBounds = originalMapBounds;
			clampBounds = originalMapBounds;
			dynamicClipBounds = null;
			DynamicCellBounds = null;
			ApplyDynamicBoundsZoom();
			if (clampToMapEdges)
				CenterLocation = ClampCenter(CenterLocation);
			cellsDirty = true;
			allCellsDirty = true;
			DynamicBoundsChanged?.Invoke();
		}

		public void SetViewBounds(Rectangle? bounds)
		{
			if (viewBounds == bounds)
				return;

			viewBounds = bounds;
			ApplyDynamicBoundsZoom();
			if (clampToMapEdges)
				CenterLocation = ClampCenter(CenterLocation);
			cellsDirty = true;
			allCellsDirty = true;
		}

		int2 ClampCenter(int2 center)
		{
			if (!clampToMapEdges)
				return center.Clamp(mapBounds);

			GetCenterLimits(out var min, out var max);
			return new int2(center.X.Clamp(min.X, max.X), center.Y.Clamp(min.Y, max.Y));
		}

		public float MinZoom { get; private set; } = 1f;
		public float MaxZoom { get; private set; } = 2f;
		float baseMinZoom = 1f;
		float? preDynamicZoom;

		public static float CalculateDynamicBoundsMinimumZoom(
			float baseMinZoom,
			float maxZoom,
			Size mapBoundsSize,
			Size visibleViewSize,
			float uiScale)
		{
			if (mapBoundsSize.Width <= 0 || mapBoundsSize.Height <= 0 ||
				visibleViewSize.Width <= 0 || visibleViewSize.Height <= 0 || uiScale <= 0f)
				return baseMinZoom;

			var neededW = visibleViewSize.Width * uiScale / mapBoundsSize.Width;
			var neededH = visibleViewSize.Height * uiScale / mapBoundsSize.Height;
			var needed = Math.Max(neededW, neededH);
			if (needed <= baseMinZoom)
				return baseMinZoom;

			return Math.Min(maxZoom, needed);
		}

		void ApplyDynamicBoundsZoom()
		{
			if (!clampToMapEdges || !dynamicClipBounds.HasValue)
			{
				MinZoom = baseMinZoom;
				if (preDynamicZoom.HasValue)
				{
					var restore = preDynamicZoom.Value;
					preDynamicZoom = null;
					Zoom = restore.Clamp(unlockMinZoom ? unlockedMinZoom : MinZoom, MaxZoom);
				}

				return;
			}

			var visibleSize = viewBounds?.Size ?? Game.Renderer.NativeResolution;
			var requiredMinZoom = CalculateDynamicBoundsMinimumZoom(
				baseMinZoom, MaxZoom, mapBounds.Size, visibleSize, graphicSettings.UIScale);
			MinZoom = requiredMinZoom;

			if (requiredMinZoom > baseMinZoom)
			{
				if (Zoom < requiredMinZoom)
				{
					preDynamicZoom ??= Zoom;
					Zoom = requiredMinZoom;
				}
			}
			else if (preDynamicZoom.HasValue)
			{
				var restore = preDynamicZoom.Value;
				preDynamicZoom = null;
				Zoom = restore.Clamp(unlockMinZoom ? unlockedMinZoom : MinZoom, MaxZoom);
			}
		}

		public void AdjustZoom(float dz)
		{
			// Exponential ensures that equal positive and negative steps have the same effect
			Zoom = (zoom * (float)Math.Exp(dz)).Clamp(unlockMinZoom ? unlockedMinZoom : MinZoom, MaxZoom);
		}

		public void AdjustZoom(float dz, int2 center)
		{
			var oldCenter = worldRenderer.Viewport.ViewToWorldPx(center);
			AdjustZoom(dz);
			var newCenter = worldRenderer.Viewport.ViewToWorldPx(center);
			CenterLocation = ClampCenter(CenterLocation + oldCenter - newCenter);
		}

		public void ToggleZoom()
		{
			// Unlocked zooms always reset to the default zoom
			if (zoom < MinZoom)
				Zoom = MinZoom;
			else
				Zoom = zoom > MinZoom ? MinZoom : MaxZoom;
		}

		public void UnlockMinimumZoom(float scale)
		{
			unlockMinZoom = true;
			unlockedMinZoomScale = scale;
			UpdateViewportZooms(false);
		}

		public static long LastMoveRunTime = 0;
		public static int2 LastMousePos;

		public ScrollDirection GetBlockedDirections()
		{
			var ret = ScrollDirection.None;
			if (clampToMapEdges)
			{
				GetCenterLimits(out var min, out var max);
				if (CenterLocation.Y <= min.Y)
					ret |= ScrollDirection.Up;
				if (CenterLocation.X <= min.X)
					ret |= ScrollDirection.Left;
				if (CenterLocation.Y >= max.Y)
					ret |= ScrollDirection.Down;
				if (CenterLocation.X >= max.X)
					ret |= ScrollDirection.Right;

				return ret;
			}

			if (CenterLocation.Y <= mapBounds.Top)
				ret |= ScrollDirection.Up;
			if (CenterLocation.X <= mapBounds.Left)
				ret |= ScrollDirection.Left;
			if (CenterLocation.Y >= mapBounds.Bottom)
				ret |= ScrollDirection.Down;
			if (CenterLocation.X >= mapBounds.Right)
				ret |= ScrollDirection.Right;

			return ret;
		}

		public Viewport(WorldRenderer wr, Map map)
		{
			worldRenderer = wr;
			var grid = Game.ModData.Manifest.Get<MapGrid>();
			viewportSizes = Game.ModData.Manifest.Get<WorldViewportSizes>();
			graphicSettings = Game.Settings.Graphics;

			// Calculate map bounds in world-px
			if (wr.World.Type == WorldType.Editor)
			{
				// The full map is visible in the editor
				var width = map.MapSize.X * grid.TileSize.Width;
				var height = map.MapSize.Y * grid.TileSize.Height;
				if (wr.World.Map.Grid.Type == MapGridType.RectangularIsometric)
					height /= 2;

				mapBounds = new Rectangle(0, 0, width, height);
				CenterLocation = new int2(width / 2, height / 2);
				clampToMapEdges = false;
			}
			else
			{
				var tl = wr.ScreenPxPosition(map.ProjectedCameraTopLeft);
				var br = wr.ScreenPxPosition(map.ProjectedCameraBottomRight);
				mapBounds = Rectangle.FromLTRB(tl.X, tl.Y, br.X, br.Y);
				CenterLocation = (tl + br) / 2;
				clampToMapEdges = true;
			}

			tileSize = grid.TileSize;
			originalMapBounds = mapBounds;
			clampBounds = mapBounds;

			UpdateViewportZooms();
		}

		public void Tick()
		{
			if (lastViewportDistance != graphicSettings.ViewportDistance)
				UpdateViewportZooms();
			else if (lastNativeResolution != Game.Renderer.NativeResolution)
				UpdateViewportZooms(Zoom == MinZoom);
		}

		static float CalculateMinimumZoom(float minHeight, float maxHeight)
		{
			var h = Game.Renderer.NativeResolution.Height;

			// Check the easy case: the native resolution is within the maximum limit
			// Also catches the case where the user may force a resolution smaller than the minimum window size
			if (h <= maxHeight)
				return 1;

			// Find a clean fraction that brings us within the desired range to reduce aliasing
			var step = 1f;
			while (true)
			{
				var testZoom = 1f;
				while (true)
				{
					var nextZoom = testZoom + step;
					if (h < minHeight * nextZoom)
						break;

					testZoom = nextZoom;
				}

				if (h < maxHeight * testZoom)
					return testZoom;

				step /= 2;
			}
		}

		void UpdateViewportZooms(bool resetCurrentZoom = true)
		{
			lastViewportDistance = graphicSettings.ViewportDistance;
			lastNativeResolution = Game.Renderer.NativeResolution;

			var vd = graphicSettings.ViewportDistance;
			if (viewportSizes.AllowNativeZoom && vd == WorldViewport.Native)
				baseMinZoom = viewportSizes.DefaultScale;
			else
			{
				var range = viewportSizes.GetSizeRange(vd);
				baseMinZoom = CalculateMinimumZoom(range.X, range.Y) * viewportSizes.DefaultScale;
			}

			MinZoom = baseMinZoom;

			MaxZoom = Math.Max(MinZoom, Math.Min(MinZoom * viewportSizes.MaxZoomScale,
				lastNativeResolution.Height * viewportSizes.DefaultScale / viewportSizes.MaxZoomWindowHeight));

			if (clampToMapEdges && dynamicClipBounds.HasValue)
			{
				var visibleSize = viewBounds?.Size ?? lastNativeResolution;
				MinZoom = CalculateDynamicBoundsMinimumZoom(
					baseMinZoom, MaxZoom, mapBounds.Size, visibleSize, graphicSettings.UIScale);
			}

			if (unlockMinZoom)
			{
				// Spectators and the map editor support zooming out by an extra factor of two.
				// TODO: Allow zooming out until the full map is visible
				// We need to improve our viewport scroll handling to center the map as we zoom out
				// before this will work well enough to enable
				var nativeMinimum = clampToMapEdges && viewportSizes.LimitMatchZoomOutToNativeScale ? viewportSizes.DefaultScale : 0f;
				unlockedMinZoom = Math.Max(nativeMinimum, MinZoom * unlockedMinZoomScale);
			}

			if (resetCurrentZoom)
				Zoom = MinZoom;
			else
				Zoom = Zoom.Clamp(unlockMinZoom ? unlockedMinZoom : MinZoom, MaxZoom);

			var maxSize = 1f / (unlockMinZoom ? unlockedMinZoom : MinZoom) * new float2(Game.Renderer.NativeResolution);
			Game.Renderer.SetMaximumViewportSize(new Size((int)maxSize.X, (int)maxSize.Y));

			foreach (var t in worldRenderer.World.WorldActor.TraitsImplementing<INotifyViewportZoomExtentsChanged>())
				t.ViewportZoomExtentsChanged(MinZoom, MaxZoom);
		}

		public CPos ViewToWorld(int2 view)
		{
			var world = worldRenderer.Viewport.ViewToWorldPx(view);
			var map = worldRenderer.World.Map;
			var candidates = CandidateMouseoverCells(world).ToList();

			foreach (var uv in candidates)
			{
				// Coarse filter to nearby cells
				var p = map.CenterOfCell(uv.ToCPos(map.Grid.Type));
				var s = worldRenderer.ScreenPxPosition(p);
				if (Math.Abs(s.X - world.X) <= tileSize.Width && Math.Abs(s.Y - world.Y) <= tileSize.Height)
				{
					var ramp = map.Grid.Ramps[map.Ramp.Contains(uv) ? map.Ramp[uv] : 0];
					var pos = map.CenterOfCell(uv.ToCPos(map)) - new WVec(0, 0, ramp.CenterHeightOffset);
					var screen = ramp.Corners.Select(c => worldRenderer.ScreenPxPosition(pos + c)).ToArray();
					if (screen.PolygonContains(world))
						return uv.ToCPos(map);
				}
			}

			// Mouse is not directly over a cell (perhaps on a cliff)
			// Try and find the closest cell
			if (candidates.Count > 0)
			{
				return candidates.MinBy(uv =>
				{
					var p = map.CenterOfCell(uv.ToCPos(map.Grid.Type));
					var s = worldRenderer.ScreenPxPosition(p);
					var dx = Math.Abs(s.X - world.X);
					var dy = Math.Abs(s.Y - world.Y);

					return dx * dx + dy * dy;
				}).ToCPos(map);
			}

			// Something is very wrong, but lets return something that isn't completely bogus and hope the caller can recover
			return worldRenderer.World.Map.CellContaining(worldRenderer.ProjectedPosition(ViewToWorldPx(view)));
		}

		/// <summary>Returns an unfiltered list of all cells that could potentially contain the mouse cursor.</summary>
		IEnumerable<MPos> CandidateMouseoverCells(int2 world)
		{
			var map = worldRenderer.World.Map;
			var minPos = worldRenderer.ProjectedPosition(world);

			// Find all the cells that could potentially have been clicked
			var a = map.CellContaining(minPos - new WVec(1024, 0, 0)).ToMPos(map.Grid.Type);
			var b = map.CellContaining(minPos + new WVec(512, 512 * map.Grid.MaximumTerrainHeight, 0)).ToMPos(map.Grid.Type);

			for (var v = b.V; v >= a.V; v--)
				for (var u = b.U; u >= a.U; u--)
					yield return new MPos(u, v);
		}

		public int2 ViewToWorldPx(int2 view) { return (graphicSettings.UIScale / Zoom * view.ToFloat2()).ToInt2() + TopLeft; }
		public int2 WorldToViewPx(int2 world) { return (Zoom / graphicSettings.UIScale * (world - TopLeft).ToFloat2()).ToInt2(); }
		public int2 WorldToViewPx(in float3 world) { return (Zoom / graphicSettings.UIScale * (world - TopLeft).XY).ToInt2(); }

		public void Center(IEnumerable<Actor> actors)
		{
			if (!actors.Any())
				return;

			Center(actors.Select(a => a.CenterPosition).Average());
		}

		public void Center(WPos pos)
		{
			CenterLocation = ClampCenter(worldRenderer.ScreenPxPosition(pos));
			cellsDirty = true;
			allCellsDirty = true;
		}

		public void CenterVisibleArea(int2 worldPixel)
		{
			var visible = VisibleWorldRectangle;
			var visibleCenter = visible.Location + new int2(visible.Width / 2, visible.Height / 2);
			CenterLocation = ClampCenter(CenterLocation + worldPixel - visibleCenter);
			cellsDirty = true;
			allCellsDirty = true;
		}

		public void Scroll(float2 delta, bool ignoreBorders)
		{
			// Convert scroll delta from world-px to viewport-px
			CenterLocation += (1f / Zoom * delta).ToInt2();
			cellsDirty = true;
			allCellsDirty = true;

			if (!ignoreBorders)
				CenterLocation = ClampCenter(CenterLocation);
		}

		// Rectangle (in viewport coords) that contains things to be drawn
		public Rectangle GetScissorBounds(bool insideBounds)
		{
			// Visible rectangle in world coordinates (expanded to the corners of the cells)
			var map = worldRenderer.World.Map;
			var bounds = insideBounds && map.Grid.Type != MapGridType.RectangularIsometric ? VisibleCellsInsideBounds : AllVisibleCells;
			var ctl = map.CenterOfCell(((MPos)bounds.TopLeft).ToCPos(map)) - new WVec(512, 512, 0);
			var cbr = map.CenterOfCell(((MPos)bounds.BottomRight).ToCPos(map)) + new WVec(512, 512, 0);

			// Convert to screen coordinates
			var tl = worldRenderer.ScreenPxPosition(ctl - new WVec(0, 0, ctl.Z)) - TopLeft;
			var br = worldRenderer.ScreenPxPosition(cbr - new WVec(0, 0, cbr.Z)) - TopLeft;

			// Add an extra half-cell fudge to avoid clipping isometric tiles
			var scissor = Rectangle.FromLTRB(tl.X - tileSize.Width / 2, tl.Y - tileSize.Height / 2,
				br.X + tileSize.Width / 2, br.Y + tileSize.Height / 2);

			if (insideBounds && dynamicClipBounds.HasValue)
			{
				var db = dynamicClipBounds.Value;
				var clip = Rectangle.FromLTRB(db.Left - TopLeft.X, db.Top - TopLeft.Y,
					db.Right - TopLeft.X, db.Bottom - TopLeft.Y);
				scissor = Rectangle.Intersect(scissor, clip);
			}

			return scissor;
		}

		ProjectedCellRegion CalculateVisibleCells(bool insideBounds)
		{
			var map = worldRenderer.World.Map;

			// Calculate the projected cell position at the corners of the visible area
			var tl = (PPos)map.CellContaining(worldRenderer.ProjectedPosition(TopLeft)).ToMPos(map);
			var br = (PPos)map.CellContaining(worldRenderer.ProjectedPosition(BottomRight)).ToMPos(map);

			// RectangularIsometric maps don't have straight edges, and so we need an additional
			// cell margin to include the cells that are half visible on each edge.
			if (map.Grid.Type == MapGridType.RectangularIsometric)
			{
				tl = new PPos(tl.U - 1, tl.V - 1);
				br = new PPos(br.U + 1, br.V + 1);
			}

			// Clamp to the visible map bounds, if requested
			if (insideBounds)
			{
				tl = map.Clamp(tl);
				br = map.Clamp(br);
			}

			return new ProjectedCellRegion(map, tl, br);
		}

		public ProjectedCellRegion VisibleCellsInsideBounds
		{
			get
			{
				if (cellsDirty)
				{
					cells = CalculateVisibleCells(true);
					cellsDirty = false;
				}

				return cells;
			}
		}

		public ProjectedCellRegion AllVisibleCells
		{
			get
			{
				if (allCellsDirty)
				{
					allCells = CalculateVisibleCells(false);
					allCellsDirty = false;
				}

				return allCells;
			}
		}
	}
}
