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
using OpenRA.FileFormats;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Mods.RA2.Mods;
using OpenRA.Network;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets
{
	public class RA2ProductionPaletteWidget : ProductionPaletteWidget
	{
		const int CameoWidth = 60;
		const int BuildingSideOrderBand = 5000;
		protected override bool RequireBuildingPlacementClick => true;

		protected override int BuildPaletteOrderFor(ActorInfo actor)
		{
			var order = base.BuildPaletteOrderFor(actor);
			if (CurrentQueue.Info.Type is not ("Building" or "Support") || World.RenderPlayer == null)
				return order;

			// Retail lists the player's own side's buildings first, including after a capture.
			var side = order / BuildingSideOrderBand;
			var ownSide = RA2SideRegistry.GetSideIndex(World.RenderPlayer.Faction.Side);
			return order % BuildingSideOrderBand + (side == ownSide ? 0 : BuildingSideOrderBand);
		}

		sealed class Overlay : IDisposable
		{
			public readonly Sheet Sheet = new(SheetType.BGRA, new Size(64, 64));
			public readonly Sprite Sprite;
			public readonly Color[] Cameo = new Color[64 * 48];
			public (int Frame, int Count, bool Hold, bool Ready, bool Hovered) State = (-1, 0, false, false, false);
			public Overlay() { Sprite = new Sprite(Sheet, new Rectangle(0, 0, CameoWidth, 48), TextureChannel.RGBA); }
			public void Dispose() { Sheet.Dispose(); }
		}

		readonly Dictionary<(Sprite, PaletteReference, int, int), Overlay> overlays = new();
		readonly Dictionary<(string, TextAlign), (Rectangle Strip, bool[] Pixels)> labels = new();
		readonly Png clockMasks;
		readonly WestwoodBitmapFont nativeFont;
		readonly int clockColor;
		readonly int hoverColor;
		readonly Sprite background;

		[ObjectCreator.UseCtor]
		public RA2ProductionPaletteWidget(ModData modData, OrderManager orderManager, World world, WorldRenderer worldRenderer)
			: base(modData, orderManager, world, worldRenderer)
		{
			using (var stream = modData.DefaultFileSystem.Open("ra2|bits/animations/ra2-production-clock.png")) clockMasks = new Png(stream);
			var fontStream = modData.DefaultFileSystem.TryOpen("ra2art|uibits/yr-menu.fnt", out var s)
				? s
				: modData.DefaultFileSystem.Open("ra2|uibits/yr-menu.fnt");
			using (fontStream)
				nativeFont = new WestwoodBitmapFont(fontStream.ReadAllBytes());
			var faction = RA2IngameFrameWidget.ResolveFactionSuffix(world, "sidebar2-");
			RA2Tooltip.SetDefaultColor(world);
			var (sideClockColor, sideHoverColor) = RA2SideRegistry.GetProductionColors(world.LocalPlayer?.Faction.Side);
			clockColor = sideClockColor;
			hoverColor = sideHoverColor;
			background = ChromeProvider.GetImage("sidebar2-" + faction, "background-iconrow");
		}

		bool IsHovered(ProductionIcon icon) => !World.Paused && Ui.MouseOverWidget == this
			&& new Rectangle(icon.Pos.ToInt2(), new Size(IconSize.X, IconSize.Y)).Contains(Viewport.LastMousePos);

		protected override void DrawProductionIcon(ProductionIcon icon)
		{
			base.DrawProductionIcon(icon);
			if (!IsHovered(icon))
				return;

			var topLeft = icon.Pos + IconSpriteOffset + new float2(0.5f, 0.5f);
			var bottomRight = topLeft + IconSize - new int2(1, 1);
			Game.Renderer.RgbaColorRenderer.DrawRect(topLeft, bottomRight, 1, FromRgb565(hoverColor));
		}

		protected override void DrawProductionClock(ProductionIcon icon, int remaining, int total)
		{
			var frame = (int)((long)(total - remaining) * 54 / Math.Max(1, total)).Clamp(0, 54);
			var first = icon.Queued.Count > 0 ? icon.Queued[0] : null;
			var count = first != null && !first.Infinite && (icon.Queued.Count > 1 || (!icon.ProductionQueue.IsProducing(first) && !first.Done)) ? icon.Queued.Count : 0;
			DrawOverlay(icon, frame, count, first != null && first.Paused && !first.Infinite, first != null && first.Done && !first.Infinite);
		}

		protected override void DrawSupportPowerOverlay(ProductionIcon icon)
		{
			var sp = icon.SupportPower;
			var frame = sp.TotalTicks > 0
				? (int)((long)(sp.TotalTicks - sp.RemainingTicks) * 54 / sp.TotalTicks).Clamp(0, 54)
				: 54;
			DrawOverlay(icon, frame, 0, !sp.Active, sp.Ready);
		}

		protected override void DrawProductionText(ProductionIcon icon)
		{
			if (icon.SupportPower != null)
			{
				if (icon.SupportPower.IconOverlayTextOverride() != null)
					base.DrawProductionText(icon);
				return;
			}

			if (icon.Queued.Count > 0 && icon.Queued[0].Infinite)
				base.DrawProductionText(icon);
		}

		protected override void DrawReadyOverlay(ProductionIcon icon, float2 textPos, Color textColor) { DrawOverlay(icon, 54, 0, false, true); }

		(Rectangle Strip, bool[] Pixels) Label(string text, TextAlign align)
		{
			if (labels.TryGetValue((text, align), out var label)) return label;
			var width = Game.Renderer.Fonts["YRMenu"].Measure(text).X;
			var x = align == TextAlign.Right ? CameoWidth - width : align == TextAlign.Left ? 2 : (CameoWidth - width) / 2;
			var pixels = new bool[64 * 48];
			var strip = new Rectangle(x - 2, 0, width + 4, 19);
			foreach (var c in text)
			{
				var glyph = nativeFont.CreateGlyph(c, 16, 1);
				for (var y = 0; y < glyph.Size.Height; y++)
					for (var xx = 0; xx < glyph.Size.Width; xx++)
						if (x + xx >= 0 && x + xx < CameoWidth && glyph.Data[y * glyph.Size.Width + xx] != 0) pixels[(y + 1) * 64 + x + xx] = true;
				x += (int)glyph.Advance;
			}
			label = (strip, pixels); labels.Add((text, align), label); return label;
		}

		static int Darken(int pixel) => ((pixel & 0xF800) * 80 >> 8 & 0xF800) | ((pixel & 0x07E0) * 80 >> 8 & 0x07E0) | ((pixel & 0x001F) * 80 >> 8);

		static Color FromRgb565(int pixel)
		{
			var r = pixel >> 11 & 31;
			var g = pixel >> 5 & 63;
			var b = pixel & 31;
			return Color.FromArgb(r << 3 | r >> 2, g << 2 | g >> 4, b << 3 | b >> 2);
		}

		void DrawOverlay(ProductionIcon icon, int frame, int count, bool hold, bool ready)
		{
			if (frame == 54 && count == 0 && !hold && !ready) return;
			var slotX = (int)(icon.Pos.X + IconSpriteOffset.X) - Parent.RenderOrigin.X;
			var slotY = ((int)(icon.Pos.Y + IconSpriteOffset.Y) - Parent.RenderOrigin.Y) % 50;
			var key = (icon.Sprite, icon.Palette, slotX, slotY);
			if (!overlays.TryGetValue(key, out var overlay))
			{
				overlay = new Overlay();
				var sprite = icon.Sprite;
				var source = sprite.Sheet.GetData();
				// Indexed texture channels are stored in BGRA byte order (Util.FastCopyIntoChannel).
				var channel = sprite.Channel == TextureChannel.Red ? 2 : sprite.Channel == TextureChannel.Blue ? 0 : (int)sprite.Channel;
				var backdrop = background.Sheet.GetData();
				var offsetX = (int)(sprite.Offset.X + (CameoWidth - sprite.Size.X) / 2);
				var offsetY = (int)(sprite.Offset.Y + (48 - sprite.Size.Y) / 2);
				for (var y = 0; y < 48; y++)
					for (var x = 0; x < CameoWidth; x++)
					{
						var sx = x - offsetX; var sy = y - offsetY;
					// Premultiplied zero: Color.Transparent carries white RGB.
					var c = Color.FromArgb(0, 0, 0, 0);
						if (sx >= 0 && sy >= 0 && sx < sprite.Bounds.Width && sy < sprite.Bounds.Height)
						{
							var p = 4 * ((sprite.Bounds.Y + sy) * sprite.Sheet.Size.Width + sprite.Bounds.X + sx);
							c = sprite.Channel == TextureChannel.RGBA ? Color.FromArgb(source[p + 3], source[p + 2], source[p + 1], source[p]) : icon.Palette.Palette.GetColor(source[p + channel]);
						}
						if (c.A < 255)
						{
							var q = 4 * ((background.Bounds.Y + slotY + y) * background.Sheet.Size.Width + background.Bounds.X + slotX + x);
							c = Color.FromArgb(c.R + (backdrop[q + 2] * (255 - c.A) + 127) / 255, c.G + (backdrop[q + 1] * (255 - c.A) + 127) / 255, c.B + (backdrop[q] * (255 - c.A) + 127) / 255);
						}
						overlay.Cameo[y * 64 + x] = c;
					}
				overlays.Add(key, overlay);
			}
			var hovered = IsHovered(icon);
			var state = (frame, count, hold, ready, hovered);
			if (overlay.State != state)
			{
				var data = overlay.Sheet.GetData(); Array.Clear(data, 0, data.Length);
				var number = count > 0 ? Label(count.ToString(), TextAlign.Right) : default;
				var label = ready ? Label(ReadyText, TextAlign.Center) : hold ? Label(HoldText, count > 0 ? TextAlign.Left : TextAlign.Center) : default;
				for (var y = 0; y < 48; y++)
					for (var x = 0; x < CameoWidth; x++)
					{
						var index = y * 64 + x; var c = overlay.Cameo[index]; var pixel = (c.R >> 3 << 11) | (c.G >> 2 << 5) | (c.B >> 3); var changed = false;
						if (hovered && x < IconSize.X && (x == 0 || x == IconSize.X - 1 || y == 0 || y == IconSize.Y - 1))
							pixel = hoverColor;
						// Sidebar.cpp draws the count before GCLOCK2, then Ready/On Hold; preserve its RGB565 truncation and layer order.
						if (count > 0 && number.Strip.Contains(new int2(x, y))) { pixel = Darken(pixel); changed = true; }
						if (count > 0 && number.Pixels[index]) pixel = hoverColor;
						if (frame < 54 && clockMasks.Data[4 * (y * 3300 + frame * CameoWidth + x) + 3] != 0) { pixel = ((pixel & 0xF7DE) >> 1) + ((clockColor & 0xF7DE) >> 1); changed = true; }
						if ((ready || hold) && label.Strip.Contains(new int2(x, y))) { pixel = Darken(pixel); changed = true; }
						if ((ready || hold) && label.Pixels[index]) pixel = hoverColor;
						if (!changed) continue;
						var color = FromRgb565(pixel); var p = 4 * index;
						data[p] = color.B; data[p + 1] = color.G; data[p + 2] = color.R; data[p + 3] = 255;
					}
				overlay.Sheet.CommitBufferedData(); overlay.State = state;
			}
			WidgetUtils.DrawSprite(overlay.Sprite, icon.Pos + IconSpriteOffset);
		}

		public override void Removed()
		{
			foreach (var overlay in overlays.Values) overlay.Dispose();
			nativeFont.Dispose(); base.Removed();
		}
	}
}
