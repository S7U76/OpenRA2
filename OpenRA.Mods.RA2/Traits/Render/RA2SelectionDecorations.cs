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
using OpenRA.Mods.Common.Traits.Render;
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits.Render
{
	public class RA2SelectionDecorationsInfo : IsometricSelectionDecorationsInfo
	{
		public override object Create(ActorInitializer init) => new RA2SelectionDecorations(init.Self, this);
	}

	public class RA2PipsPaletteInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) => new RA2PipsPalette(init.World);
	}

	public class RA2PipsPalette : ILoadsPalettes, IPaletteRemap
	{
		readonly World world;
		public RA2PipsPalette(World world) { this.world = world; }
		public void LoadPalettes(WorldRenderer wr)
		{
			using var stream = world.Map.Open("palette.pal");
			var palette = new ImmutablePalette(stream, new[] { 0 }, Array.Empty<int>());
			wr.AddPalette("ra2-health-pips", new ImmutablePalette(palette, this), false);
			wr.AddPalette("ra2-unit-health-pips", new ImmutablePalette(Enumerable.Range(0, Palette.Size).Select(i =>
			{
				var color = palette.GetColor(i);
				return (uint)Color.FromArgb(color.A, Expand5Bit(color.R), color.G, Expand5Bit(color.B)).ToArgb();
			})), false);
		}

		static int Expand5Bit(int channel) => (channel & 248) | (channel >> 5);

		// The retail renderer stores RGB565 pixels; OpenRA otherwise expands the VGA palette to RGB888.
		public Color GetRemappedColor(Color color, int index) => Color.FromArgb(color.A, color.R & 248, color.G & 252, color.B & 248);
	}

	public class RA2SelectionDecorations : IsometricSelectionDecorations
	{
		readonly IsometricSelectable selectable;

		public RA2SelectionDecorations(Actor self, RA2SelectionDecorationsInfo info) : base(self, info)
		{
			selectable = self.Trait<IsometricSelectable>();
		}

		Polygon NativeBounds(Actor self, WorldRenderer wr)
		{
			var vertices = selectable.DecorationBounds(self, wr).Vertices.ToArray();
			// OpenRA's default interaction footprint extends 1/4 cell beyond the foundation.
			if (self.Info.TraitInfo<IsometricSelectableInfo>().Bounds == null)
			{
				vertices[0] += new int2(0, 1);
				vertices[1] += new int2(2, 0);
				vertices[2] += new int2(2, 0);
				vertices[3] -= new int2(0, 1);
				vertices[4] -= new int2(2, 0);
				vertices[5] -= new int2(2, 0);
			}
			return new Polygon(vertices);
		}

		protected override IEnumerable<IRenderable> RenderSelectionBox(Actor self, WorldRenderer wr, Color color)
		{
			// Retail RA2 renders only the isometric health pips and label, never corner brackets.
			yield break;
		}

		protected override IEnumerable<IRenderable> RenderSelectionBars(Actor self, WorldRenderer wr, bool displayHealth, bool displayExtra)
		{
			if (displayHealth)
				yield return new BuildingInfoRenderable(self, NativeBounds(self, wr));
		}

		sealed class BuildingInfoRenderable : IRenderable, IFinalizedRenderable
		{
			readonly Actor actor;
			readonly Polygon bounds;

			public BuildingInfoRenderable(Actor actor, Polygon bounds)
			{
				this.actor = actor;
				this.bounds = bounds;
			}

			public WPos Pos => actor.CenterPosition;
			public int ZOffset => 0;
			public bool IsDecoration => true;
			public IRenderable WithZOffset(int offset) => this;
			public IRenderable OffsetBy(in WVec offset) => this;
			public IRenderable AsDecoration() => this;
			public IFinalizedRenderable PrepareRender(WorldRenderer wr) => this;
			public Rectangle ScreenBounds(WorldRenderer wr) => Rectangle.Empty;
			public void RenderDebugGeometry(WorldRenderer wr) { }

			public void Render(WorldRenderer wr)
			{
				if (actor.IsDead || !actor.IsInWorld)
					return;

				var health = actor.TraitOrDefault<IHealth>();
				if (health == null || health.IsDead)
					return;

				// Retail TechnoClass: original PIPS.SHP, four pixels left and two down per pip.
				var total = Math.Max(1, (bounds.Vertices[0].X - bounds.Vertices[1].X) / 4);
				var filled = Math.Clamp((int)((double)health.HP / health.MaxHP * total), 1, total);
				var sequence = health.HP * 4L <= health.MaxHP ? "pip-red-building" :
					health.HP * 2L <= health.MaxHP ? "pip-yellow-building" : "pip-green-building";
				var full = actor.World.Map.Sequences.GetSequence("pips", sequence).GetSprite(0);
				var empty = actor.World.Map.Sequences.GetSequence("pips", "pip-empty-building").GetSprite(0);
				var palette = wr.Palette("ra2-health-pips");
				var zoom = wr.Viewport.Zoom;
				for (var i = 0; i < total; i++)
				{
					var sprite = i < filled ? full : empty;
					var point = wr.Viewport.WorldToViewPx(bounds.Vertices[0] + new int2(3 - 4 * i, 4 + 2 * i));
					Game.Renderer.SpriteRenderer.DrawSprite(sprite, palette, point - zoom * sprite.Size.XY / 2, zoom);
				}

				if (!actor.World.Selection.Contains(actor) || actor.Owner != actor.World.LocalPlayer)
					return;
				var primaryBuilding = actor.TraitOrDefault<PrimaryBuilding>();
				var primary = primaryBuilding != null && primaryBuilding.Info.ProductionQueues.Length > 0
					? primaryBuilding.IsPrimary
					: primaryBuilding?.IsPrimary == true || actor.Owner.PlayerActor.TraitsImplementing<ProductionQueue>()
					.Any(q => q.MostLikelyProducer().Actor == actor);
				string label;
				if (primary)
					label = actor.Info.TraitInfo<BuildingInfo>().Dimensions.X == 1 ? "Pri." : "Primary";
				else if (actor.Info.TraitInfos<PowerInfo>().Any(p => p.Amount > 0))
				{
					var power = actor.Owner.PlayerActor.Trait<PowerManager>();
					label = $"Power = {power.PowerProvided} Drain = {power.PowerDrained}";
				}
				else
					return;

				var height = bounds.Vertices[2].Y - bounds.Vertices[1].Y;
				var center = wr.Viewport.WorldToViewPx(wr.ScreenPxPosition(actor.CenterPosition) - new int2(0, height));
				var size = RA2Tooltip.Measure(label);
				var ownerColor = wr.Palette("player" + actor.Owner.InternalName).Palette.GetColor(16);
				var color = Color.FromArgb(ownerColor.R & 248, ownerColor.G & 252, ownerColor.B & 248);
				RA2Tooltip.Draw(label, center - size / 2 + new int2(0, 8), color);
			}
		}
	}
}
