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
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;
using OpenRA.Widgets;

namespace OpenRA.Mods.Common.Widgets
{
	public sealed class RadarWidget : Widget, IDisposable
	{
		public readonly int ColorFog = Color.FromArgb(128, Color.Black).ToArgb();
		public readonly int ColorShroud = Color.Black.ToArgb();

		public string WorldInteractionController = null;
		public int AnimationLength = 5;
		public string RadarOnlineSound = null;
		public string RadarOfflineSound = null;
		public bool UseVisibleWorldRectangle = false;
		public bool CameraOnly = false;
		public Color ViewportRectangleColor = Color.White;
		public Color MapBorderColor = Color.Transparent;
		public Func<bool> IsEnabled = () => true;
		public Action AfterOpen = () => { };
		public Action AfterClose = () => { };
		public Action<float> Animating = _ => { };

		readonly World world;
		readonly WorldRenderer worldRenderer;
		readonly RadarPings radarPings;
		readonly IRadarTerrainLayer[] radarTerrainLayers;
		readonly bool isRectangularIsometric;
		readonly int cellWidth;
		readonly int previewWidth;
		readonly int previewHeight;
		readonly List<(CPos Cell, Color Color)> cells = new();
		readonly string worldDefaultCursor = ChromeMetrics.Get<string>("WorldDefaultCursor");

		float radarMinimapHeight;
		int frame;
		bool hasRadar;
		bool cachedEnabled;

		float previewScale = 0;
		Rectangle mapRect = Rectangle.Empty;
		Rectangle layoutBounds = Rectangle.Empty;
		MouseButton panButton;

		const int ActorBufferCount = 3;

		Sheet terrainSheet;
		byte[] terrainData;
		Sheet shroudSheet;
		byte[] shroudData;
		Sheet[] actorSheets;
		byte[][] actorData;
		Sprite[] actorSprites;
		byte[] actorScratch;
		readonly List<int> scratchWrittenIndices = new();
		readonly int[] actorBufferMinRow = new int[ActorBufferCount];
		readonly int[] actorBufferMaxRow = new int[ActorBufferCount];
		int activeActorBuffer;
		bool activeActorBufferDrawn;

		Sprite terrainSprite;
		Sprite shroudSprite;
		Shroud shroud;
		PlayerRadarTerrain playerRadarTerrain;
		Player currentPlayer;

		public string SoundUp { get; private set; }
		public string SoundDown { get; private set; }

		[ObjectCreator.UseCtor]
		public RadarWidget(World world, WorldRenderer worldRenderer)
		{
			this.world = world;
			this.worldRenderer = worldRenderer;

			radarPings = world.WorldActor.TraitOrDefault<RadarPings>();
			radarTerrainLayers = world.WorldActor.TraitsImplementing<IRadarTerrainLayer>().ToArray();
			isRectangularIsometric = world.Map.Grid.Type == MapGridType.RectangularIsometric;
			cellWidth = isRectangularIsometric ? 2 : 1;
			previewWidth = world.Map.MapSize.X;
			previewHeight = world.Map.MapSize.Y;
			if (isRectangularIsometric)
				previewWidth = 2 * previewWidth - 1;
		}

		void CellTerrainColorChanged(MPos uv)
		{
			UpdateTerrainColor(uv);
		}

		void CellTerrainColorChanged(CPos cell)
		{
			UpdateTerrainColor(cell.ToMPos(world.Map));
		}

		public override void Initialize(WidgetArgs args)
		{
			base.Initialize(args);

			// Keep terrain, shroud, and actor layers in separate sheets so small terrain/shroud
			// edits never force a full-sheet actor re-upload, and ring-buffer actor textures so
			// glTexSubImage2D does not stall on a texture the GPU is still sampling.
			var layerSize = new Size(previewWidth, previewHeight).NextPowerOf2();
			terrainSheet = new Sheet(SheetType.BGRA, layerSize);
			terrainSheet.CreateBuffer();
			terrainData = terrainSheet.GetData();

			shroudSheet = new Sheet(SheetType.BGRA, layerSize);
			shroudSheet.CreateBuffer();
			shroudData = shroudSheet.GetData();

			actorSheets = new Sheet[ActorBufferCount];
			actorData = new byte[ActorBufferCount][];
			actorSprites = new Sprite[ActorBufferCount];
			for (var i = 0; i < ActorBufferCount; i++)
			{
				actorSheets[i] = new Sheet(SheetType.BGRA, layerSize);
				actorSheets[i].CreateBuffer();
				actorData[i] = actorSheets[i].GetData();
				actorBufferMinRow[i] = int.MaxValue;
				actorBufferMaxRow[i] = 0;
			}

			actorScratch = new byte[4 * layerSize.Width * layerSize.Height];

			MapBoundsChanged();

			var player = world.Type == WorldType.Regular ? world.LocalPlayer ?? world.RenderPlayer : null;
			SetPlayer(player, true);

			if (player == null)
			{
				// Set initial terrain data
				foreach (var uv in world.Map.AllCells.MapCoords)
					UpdateTerrainColor(uv);
			}

			world.RenderPlayerChanged += WorldOnRenderPlayerChanged;
			worldRenderer.Viewport.DynamicBoundsChanged += OnDynamicBoundsChanged;
		}

		Rectangle ActiveRadarBounds => worldRenderer.Viewport.DynamicCellBounds ?? world.Map.Bounds;

		void OnDynamicBoundsChanged()
		{
			MapBoundsChanged();
			layoutBounds = Rectangle.Empty;
			UpdateLayout();
		}

		void WorldOnRenderPlayerChanged(Player player)
		{
			SetPlayer(player);

			// Set initial terrain data
			foreach (var uv in world.Map.AllCells.MapCoords)
				UpdateTerrainColor(uv);
		}

		void SetPlayer(Player player, bool forceUpdate = false)
		{
			currentPlayer = player;

			var newShroud = player?.Shroud;

			if (newShroud != shroud)
			{
				if (shroud != null)
					shroud.OnShroudChanged -= UpdateShroudCell;

				if (newShroud != null)
				{
					newShroud.OnShroudChanged += UpdateShroudCell;
					foreach (var puv in world.Map.ProjectedCells)
						UpdateShroudCell(puv);
				}

				shroud = newShroud;
			}

			var newPlayerRadarTerrain = currentPlayer?.PlayerActor.TraitOrDefault<PlayerRadarTerrain>();

			if (forceUpdate || newPlayerRadarTerrain != playerRadarTerrain)
			{
				if (playerRadarTerrain != null)
					playerRadarTerrain.CellTerrainColorChanged -= CellTerrainColorChanged;
				else
				{
					world.Map.Tiles.CellEntryChanged -= CellTerrainColorChanged;
					foreach (var rtl in radarTerrainLayers)
						rtl.CellEntryChanged -= CellTerrainColorChanged;
				}

				if (newPlayerRadarTerrain != null)
					newPlayerRadarTerrain.CellTerrainColorChanged += CellTerrainColorChanged;
				else
				{
					world.Map.Tiles.CellEntryChanged += CellTerrainColorChanged;
					foreach (var rtl in radarTerrainLayers)
						rtl.CellEntryChanged += CellTerrainColorChanged;
				}

				playerRadarTerrain = newPlayerRadarTerrain;
			}
		}

		void MapBoundsChanged()
		{
			var map = world.Map;
			var activeBounds = ActiveRadarBounds;

			// The minimap is drawn in cell space, so we need to
			// unproject the bounds to find the extent of the map.
			// TODO: This attempt to find the map bounds accounting for projected cell heights is bogus.
			// When a map with height is involved, the bounds may not be optimal, this needs fixing.
			var projectedLeft = activeBounds.Left;
			var projectedRight = activeBounds.Right;
			var projectedTop = activeBounds.Top;
			var projectedBottom = activeBounds.Bottom;
			var top = int.MaxValue;
			var bottom = int.MinValue;
			var left = projectedLeft * cellWidth;
			var right = projectedRight * cellWidth;

			for (var x = projectedLeft; x < projectedRight; x++)
			{
				// Unprojects check can fail and return an empty list.
				// This happens when the map tile is outside the map projected space,
				// e.g. if a tile on the bottom edge has a height > 0.
				// Guard against this by using the map bounds as a fallback.
				var allTop = map.Unproject(new PPos(x, projectedTop));
				var allBottom = map.Unproject(new PPos(x, projectedBottom));

				if (allTop.Count > 0)
					top = Math.Min(top, allTop.MinBy(uv => uv.V).V);
				else
					top = activeBounds.Top;

				if (allBottom.Count > 0)
					bottom = Math.Max(bottom, allBottom.MaxBy(uv => uv.V).V);
				else
					bottom = activeBounds.Bottom;
			}

			var b = Rectangle.FromLTRB(left, top, right, bottom);
			terrainSprite = new Sprite(terrainSheet, b, TextureChannel.RGBA);
			shroudSprite = new Sprite(shroudSheet, b, TextureChannel.RGBA);
			for (var i = 0; i < ActorBufferCount; i++)
				actorSprites[i] = new Sprite(actorSheets[i], b, TextureChannel.RGBA);
		}

		void UpdateLayout()
		{
			var rb = RenderBounds;
			if (rb == layoutBounds)
				return;

			layoutBounds = rb;
			var b = terrainSprite.Bounds;
			previewScale = Math.Min(rb.Width * 1f / b.Width, rb.Height * 1f / b.Height);
			var width = Math.Max(1, (int)(previewScale * b.Width));
			var height = Math.Max(1, (int)(previewScale * b.Height));
			mapRect = new Rectangle(rb.X + (rb.Width - width) / 2, rb.Y + (rb.Height - height) / 2, width, height);
		}

		void UpdateTerrainColor(MPos uv)
		{
			var (leftColor, rightColor) = playerRadarTerrain != null && playerRadarTerrain.IsInitialized ?
				playerRadarTerrain[uv] : PlayerRadarTerrain.GetColor(world.Map, radarTerrainLayers, uv);

			var stride = terrainSheet.Size.Width;

			unsafe
			{
				fixed (byte* colorBytes = &terrainData[0])
				{
					var colors = (int*)colorBytes;
					if (isRectangularIsometric)
					{
						// Odd rows are shifted right by 1px
						var dx = uv.V & 1;
						if (uv.U + dx > 0)
							WriteLayerPixel(terrainSheet, colors, uv.V * stride + 2 * uv.U + dx - 1, leftColor);

						if (2 * uv.U + dx < stride)
							WriteLayerPixel(terrainSheet, colors, uv.V * stride + 2 * uv.U + dx, rightColor);
					}
					else
						WriteLayerPixel(terrainSheet, colors, uv.V * stride + uv.U, leftColor);
				}
			}
		}

		void UpdateShroudCell(PPos puv)
		{
			var color = 0;
			var cv = currentPlayer.Shroud.GetVisibility(puv);
			if (!cv.HasFlag(Shroud.CellVisibility.Explored))
				color = ColorShroud;
			else if (!cv.HasFlag(Shroud.CellVisibility.Visible))
				color = ColorFog;

			var stride = shroudSheet.Size.Width;
			unsafe
			{
				fixed (byte* colorBytes = &shroudData[0])
				{
					var colors = (int*)colorBytes;
					foreach (var iuv in world.Map.Unproject(puv))
					{
						if (isRectangularIsometric)
						{
							// Odd rows are shifted right by 1px
							var dx = iuv.V & 1;
							if (iuv.U + dx > 0)
								WriteLayerPixel(shroudSheet, colors, iuv.V * stride + 2 * iuv.U + dx - 1, color);

							if (2 * iuv.U + dx < stride)
								WriteLayerPixel(shroudSheet, colors, iuv.V * stride + 2 * iuv.U + dx, color);
						}
						else
							WriteLayerPixel(shroudSheet, colors, iuv.V * stride + iuv.U, color);
					}
				}
			}
		}

		static unsafe void WriteLayerPixel(Sheet sheet, int* colors, int index, int color)
		{
			if (colors[index] == color)
				return;

			colors[index] = color;
			sheet.CommitBufferedRows(index / sheet.Size.Width, 1);
		}

		public override string GetCursor(int2 pos)
		{
			if (CameraOnly)
				return worldDefaultCursor;

			if (world == null || !hasRadar)
				return null;

			UpdateLayout();
			if (!mapRect.Contains(pos))
				return worldDefaultCursor;

			var cell = MinimapPixelToCell(pos);
			var worldPixel = worldRenderer.ScreenPxPosition(world.Map.CenterOfCell(cell));
			var location = worldRenderer.Viewport.WorldToViewPx(worldPixel);

			var mi = new MouseInput
			{
				Location = location,
				Button = Game.Settings.Game.MouseButtonPreference.Action,
				Modifiers = Game.GetModifierKeys()
			};

			var cursor = world.OrderGenerator.GetCursor(world, cell, worldPixel, mi);
			if (cursor == null)
				return worldDefaultCursor;

			return Game.ModData.CursorProvider.HasCursorSequence(cursor + "-minimap") ? cursor + "-minimap" : cursor;
		}

		public override bool HandleMouseInput(MouseInput mi)
		{
			UpdateLayout();
			if (CameraOnly)
			{
				if (HasMouseFocus && mi.Event == MouseInputEvent.Up && mi.Button == MouseButton.Left)
					YieldMouseFocus(mi);
				else if (hasRadar && mi.Event == MouseInputEvent.Down && mi.Button == MouseButton.Left
					&& layoutBounds.Contains(mi.Location) && TakeMouseFocus(mi))
					PanCamera(mi.Location);
				else if (hasRadar && HasMouseFocus && mi.Event == MouseInputEvent.Move && (mi.Button & MouseButton.Left) != 0)
					PanCamera(mi.Location);

				return true;
			}

			if (UseVisibleWorldRectangle)
			{
				if (HasMouseFocus && mi.Event == MouseInputEvent.Up && mi.Button == panButton)
				{
					panButton = MouseButton.None;
					YieldMouseFocus(mi);
					return true;
				}

				if (hasRadar && mi.Event == MouseInputEvent.Down && mi.Button == Game.Settings.Game.MouseButtonPreference.Cancel
					&& layoutBounds.Contains(mi.Location) && TakeMouseFocus(mi))
				{
					panButton = mi.Button;
					PanCamera(mi.Location);
					return true;
				}

				if (HasMouseFocus && mi.Event == MouseInputEvent.Move && (mi.Button & panButton) != 0)
				{
					if (hasRadar)
						PanCamera(mi.Location);
					return true;
				}
			}

			if (!mapRect.Contains(mi.Location))
				return false;

			if (!hasRadar)
				return true;

			var cell = MinimapPixelToCell(mi.Location);
			var pos = world.Map.CenterOfCell(cell);
			if (!UseVisibleWorldRectangle && (mi.Event == MouseInputEvent.Down || mi.Event == MouseInputEvent.Move)
				&& mi.Button == Game.Settings.Game.MouseButtonPreference.Cancel)
			{
				worldRenderer.Viewport.Center(pos);
			}

			if (mi.Event == MouseInputEvent.Down && mi.Button == Game.Settings.Game.MouseButtonPreference.Action)
			{
				// fake a mousedown/mouseup here
				var location = worldRenderer.Viewport.WorldToViewPx(worldRenderer.ScreenPxPosition(pos));
				var fakemi = new MouseInput
				{
					Event = MouseInputEvent.Down,
					Button = Game.Settings.Game.MouseButtonPreference.Action,
					Modifiers = mi.Modifiers,
					Location = location
				};

				if (WorldInteractionController != null)
				{
					var controller = Ui.Root.Get<WorldInteractionControllerWidget>(WorldInteractionController);
					controller.HandleMouseInput(fakemi);
					fakemi.Event = MouseInputEvent.Up;
					controller.HandleMouseInput(fakemi);
				}
			}

			return true;
		}

		void PanCamera(int2 location)
		{
			var point = new int2(location.X.Clamp(mapRect.Left, mapRect.Right - 1), location.Y.Clamp(mapRect.Top, mapRect.Bottom - 1));
			var preview = MinimapPixelToPreview(point) + PreviewWorldOffset;
			var step = PreviewWorldStep;
			worldRenderer.Viewport.CenterVisibleArea(new float2(preview.X * step.X, preview.Y * step.Y).ToInt2());
		}

		public override void Draw()
		{
			if (world == null || radarMinimapHeight == 0)
				return;

			UpdateLayout();

			var o = new float2(mapRect.Location.X, mapRect.Location.Y + ActiveRadarBounds.Height * previewScale * (1 - radarMinimapHeight) / 2);
			var s = new float2(mapRect.Size.Width, mapRect.Size.Height * radarMinimapHeight);

			WidgetUtils.DrawSprite(terrainSprite, o, s);
			WidgetUtils.DrawSprite(actorSprites[activeActorBuffer], o, s);
			activeActorBufferDrawn = true;

			if (shroud != null)
				WidgetUtils.DrawSprite(shroudSprite, o, s);

			// Draw viewport rect
			if (hasRadar)
			{
				var viewport = worldRenderer.Viewport;
				var visible = viewport.VisibleWorldRectangle;
				var tl = UseVisibleWorldRectangle ? WorldPixelToMinimap(visible.TopLeft) :
					CellToMinimapPixel(world.Map.CellContaining(worldRenderer.ProjectedPosition(viewport.TopLeft)));
				var br = UseVisibleWorldRectangle ? WorldPixelToMinimap(visible.BottomRight) :
					CellToMinimapPixel(world.Map.CellContaining(worldRenderer.ProjectedPosition(viewport.BottomRight)));

				Game.Renderer.EnableScissor(mapRect);
				DrawRadarPings();
				Game.Renderer.RgbaColorRenderer.DrawRect(tl, br, 1, ViewportRectangleColor);
				Game.Renderer.DisableScissor();

				if (MapBorderColor.A > 0)
					Game.Renderer.RgbaColorRenderer.DrawRect(
						new float2(mapRect.Left - 1, mapRect.Top - 1),
						new float2(mapRect.Right, mapRect.Bottom),
						1, MapBorderColor);
			}
		}

		void DrawRadarPings()
		{
			if (radarPings == null)
				return;

			foreach (var radarPing in radarPings.Pings.Where(e => e.IsVisible()))
			{
				var pingCell = world.Map.CellContaining(radarPing.Position);
				var center = CellToMinimapPixel(pingCell);
				if (!radarPing.DrawAsCombatAlert)
					Game.Renderer.RgbaColorRenderer.DrawPolygon(radarPing.Points(center).ToArray(), 2, radarPing.Color);
				else if (radarPing.IsCombatAlertVisible)
					Game.Renderer.RgbaColorRenderer.DrawPolygon(radarPing.CombatPoints(center).ToArray(), 1, radarPing.CombatColor);
			}
		}

		public override void Tick()
		{
			// Enable/Disable the radar
			var enabled = IsEnabled();
			if (enabled != cachedEnabled)
				Game.Sound.Play(SoundType.UI, enabled ? RadarOnlineSound : RadarOfflineSound);
			cachedEnabled = enabled;

			if (enabled)
			{
				// Populate current actor pixels into scratch buffer, then copy & upload only changed rows
				// into the next ring-buffered actor sheet so glTexSubImage2D never stalls on a texture in flight.
				var stride = terrainSheet.Size.Width;
				var rowBytes = 4 * stride;
				var newMinRow = int.MaxValue;
				var newMaxRow = 0;

				unsafe
				{
					fixed (byte* scratchBytes = &actorScratch[0])
					{
						var colors = (int*)scratchBytes;
						for (var i = 0; i < scratchWrittenIndices.Count; i++)
							colors[scratchWrittenIndices[i]] = 0;
						scratchWrittenIndices.Clear();

						foreach (var t in world.ActorsWithTrait<IRadarSignature>())
						{
							if (!t.Actor.IsInWorld || world.FogObscures(t.Actor))
								continue;

							cells.Clear();
							t.Trait.PopulateRadarSignatureCells(t.Actor, cells);
							foreach (var cell in cells)
							{
								if (!world.Map.Contains(cell.Cell))
									continue;

								var uv = cell.Cell.ToMPos(world.Map.Grid.Type);
								var row = uv.V;
								if (row < newMinRow)
									newMinRow = row;
								if (row + 1 > newMaxRow)
									newMaxRow = row + 1;

								var color = cell.Color.ToArgb();
								if (isRectangularIsometric)
								{
									// Odd rows are shifted right by 1px
									var dx = uv.V & 1;
									if (uv.U + dx > 0)
									{
										var idx = row * stride + 2 * uv.U + dx - 1;
										if (color != 0 && colors[idx] == 0)
											scratchWrittenIndices.Add(idx);
										colors[idx] = color;
									}

									if (2 * uv.U + dx < stride)
									{
										var idx = row * stride + 2 * uv.U + dx;
										if (color != 0 && colors[idx] == 0)
											scratchWrittenIndices.Add(idx);
										colors[idx] = color;
									}
								}
								else
								{
									var idx = row * stride + uv.U;
									if (color != 0 && colors[idx] == 0)
										scratchWrittenIndices.Add(idx);
									colors[idx] = color;
								}
							}
						}
					}
				}

				var writeBuffer = activeActorBufferDrawn ? (activeActorBuffer + 1) % ActorBufferCount : activeActorBuffer;
				var scanMin = Math.Min(actorBufferMinRow[writeBuffer], newMinRow);
				var scanMax = Math.Max(actorBufferMaxRow[writeBuffer], newMaxRow);
				var dst = actorData[writeBuffer];
				var dirtyFirst = int.MaxValue;
				var dirtyEnd = 0;

				for (var row = scanMin; row < scanMax; row++)
				{
					var byteOffset = row * rowBytes;
					var srcSpan = actorScratch.AsSpan(byteOffset, rowBytes);
					var dstSpan = dst.AsSpan(byteOffset, rowBytes);
					if (!srcSpan.SequenceEqual(dstSpan))
					{
						srcSpan.CopyTo(dstSpan);
						if (row < dirtyFirst)
							dirtyFirst = row;
						dirtyEnd = row + 1;
					}
				}

				actorBufferMinRow[writeBuffer] = newMinRow;
				actorBufferMaxRow[writeBuffer] = newMaxRow;

				if (dirtyFirst < dirtyEnd)
					actorSheets[writeBuffer].CommitBufferedRows(dirtyFirst, dirtyEnd - dirtyFirst);

				if (writeBuffer != activeActorBuffer)
				{
					activeActorBuffer = writeBuffer;
					activeActorBufferDrawn = false;
				}
			}

			var targetFrame = enabled ? AnimationLength : 0;
			hasRadar = enabled && frame == AnimationLength;
			if (AnimationLength == 0)
				radarMinimapHeight = enabled ? 1 : 0;

			if (frame == targetFrame)
				return;

			frame += enabled ? 1 : -1;
			radarMinimapHeight = float2.Lerp(0, 1, (float)frame / AnimationLength);

			Animating(frame * 1f / AnimationLength);

			// Animation is complete
			if (frame == targetFrame)
			{
				if (enabled)
					AfterOpen();
				else
					AfterClose();
			}
		}

		int2 CellToMinimapPixel(CPos p)
		{
			var uv = p.ToMPos(world.Map);
			if (UseVisibleWorldRectangle)
				return PreviewToMinimapPixel(new float2(cellWidth * uv.U + (isRectangularIsometric ? uv.V & 1 : 0.5f), uv.V + 0.5f));

			var activeBounds = ActiveRadarBounds;
			var dx = (int)(previewScale * cellWidth * (uv.U - activeBounds.Left));
			var dy = (int)(previewScale * (uv.V - activeBounds.Top));

			// Odd rows are shifted right by 1px
			if (isRectangularIsometric && (uv.V & 1) == 1)
				dx += 1;

			return new int2(mapRect.X + dx, mapRect.Y + dy);
		}

		CPos MinimapPixelToCell(int2 p)
		{
			if (UseVisibleWorldRectangle)
			{
				var preview = MinimapPixelToPreview(p);
				var row = (int)Math.Floor(preview.Y);
				var column = (int)Math.Floor((preview.X + (isRectangularIsometric ? 1 - (row & 1) : 0)) / cellWidth);
				return world.Map.Clamp(new MPos(column, row)).ToCPos(world.Map);
			}

			var activeBounds = ActiveRadarBounds;
			var u = (int)((p.X - mapRect.X) / (previewScale * cellWidth)) + activeBounds.Left;
			var v = (int)((p.Y - mapRect.Y) / previewScale) + activeBounds.Top;
			return new MPos(u, v).ToCPos(world.Map);
		}

		// The radar texture uses half-tile increments and staggered rows on isometric maps.
		float2 PreviewWorldStep => new float2(worldRenderer.TileSize) * (isRectangularIsometric ? 0.5f : 1f);
		float2 PreviewWorldOffset => isRectangularIsometric ? new float2(1f, 0.5f) : float2.Zero;

		float2 MinimapPixelToPreview(int2 pixel)
		{
			var b = terrainSprite.Bounds;
			return new float2(b.Left + (pixel.X + 0.5f - mapRect.Left) * b.Width / mapRect.Width,
				b.Top + (pixel.Y + 0.5f - mapRect.Top) * b.Height / mapRect.Height);
		}

		int2 PreviewToMinimapPixel(float2 preview)
		{
			var b = terrainSprite.Bounds;
			return new int2(mapRect.Left + (int)Math.Round((preview.X - b.Left) * mapRect.Width / b.Width),
				mapRect.Top + (int)Math.Round((preview.Y - b.Top) * mapRect.Height / b.Height));
		}

		int2 WorldPixelToMinimap(int2 pixel)
		{
			var step = PreviewWorldStep;
			return PreviewToMinimapPixel(new float2(pixel.X / step.X, pixel.Y / step.Y) - PreviewWorldOffset);
		}

		public override void Removed()
		{
			base.Removed();

			if (playerRadarTerrain != null)
				playerRadarTerrain.CellTerrainColorChanged -= CellTerrainColorChanged;

			world.RenderPlayerChanged -= WorldOnRenderPlayerChanged;
			worldRenderer.Viewport.DynamicBoundsChanged -= OnDynamicBoundsChanged;
			Dispose();
		}

		public void Dispose()
		{
			terrainSheet?.Dispose();
			shroudSheet?.Dispose();
			if (actorSheets != null)
				foreach (var s in actorSheets)
					s?.Dispose();
		}
	}
}
