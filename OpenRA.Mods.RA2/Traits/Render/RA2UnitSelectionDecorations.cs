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
using OpenRA.Mods.Common.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Traits.Render;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits.Render
{
	public sealed class RA2UnitSelectionDecorationsInfo : SelectionDecorationsInfo
	{
		[Desc("Use the retail infantry health display.")]
		public readonly bool Infantry = false;

		public override object Create(ActorInitializer init) => new RA2UnitSelectionDecorations(init.Self, this);
	}

	public sealed class RA2UnitSelectionDecorations : SelectionDecorations
	{
		static readonly BitSet<DetectionType> Underwater = new("Underwater");
		static readonly BitSet<TargetableType> Submerged = new("Underwater");
		readonly Interactable interactable;
		readonly bool infantry;

		public RA2UnitSelectionDecorations(Actor self, RA2UnitSelectionDecorationsInfo info)
			: base(self, info)
		{
			interactable = self.Trait<Interactable>();
			infantry = info.Infantry;
		}

		protected override bool ShowHealthBar(Actor self, bool selected, bool displayHealth)
		{
			var world = self.World;
			if (selected || (world.Selection is Selection selection && !selection.RolloverIsDragPreview && selection.RolloverContains(self)))
				return true;

			// TechnoClass checks the sensor field below terrain. RA2 ships encode submersion in their target type.
			var viewer = world.RenderPlayer;
			if (viewer == null || (!self.GetEnabledTargetTypes().Overlaps(Submerged)
				&& world.Map.DistanceAboveTerrain(self.CenterPosition).Length * 104L >= -20 * 724))
				return false;

			return world.ActorsWithTrait<DetectCloaked>().Any(sensor => sensor.Actor.Owner == viewer
				&& sensor.Actor.IsInWorld && !sensor.Actor.IsDead
				&& !sensor.Trait.IsTraitDisabled && sensor.Trait.Info.DetectionTypes.Overlaps(Underwater)
				&& (sensor.Actor.CenterPosition - self.CenterPosition).HorizontalLengthSquared <= sensor.Trait.Range.LengthSquared);
		}

		protected override IEnumerable<IRenderable> RenderSelectionBox(Actor self, WorldRenderer wr, Color color)
		{
			// Retail RA2 renders only the health bar/pips, never white corner brackets.
			yield break;
		}

		protected override IEnumerable<IRenderable> RenderSelectionBars(Actor self, WorldRenderer wr, bool displayHealth, bool displayExtra)
		{
			if (interactable is not Selectable)
				yield break;

			if (displayHealth)
				yield return new HealthBarRenderable(self, infantry);

			if (displayExtra)
				yield return new SelectionBarsAnnotationRenderable(self, interactable.DecorationBounds(self, wr), displayHealth, true) { DrawDefaultHealth = false };
		}

		static (int Frame, int Filled) HealthPips(int hp, int maxHP, int count)
		{
			var frame = hp * 4L <= maxHP ? 2 : hp * 2L <= maxHP ? 1 : 0;
			return (frame, Math.Clamp((int)((long)hp * count / maxHP), 1, count));
		}

		sealed class HealthBarRenderable : IRenderable, IFinalizedRenderable
		{
			readonly Actor actor;
			readonly bool infantry;

			public HealthBarRenderable(Actor actor, bool infantry)
			{
				this.actor = actor;
				this.infantry = infantry;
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
				if (!actor.IsInWorld || actor.IsDead)
					return;

				var health = actor.TraitOrDefault<IHealth>();
				if (health == null || health.IsDead)
					return;

				// TechnoClass: the board is selection-only and pips use the actor's projected draw point.
				var basePos = wr.ScreenPxPosition(Pos);
				var zoom = wr.Viewport.Zoom;
				var palette = wr.Palette("ra2-unit-health-pips");
				var sequences = actor.World.Map.Sequences;
				if (actor.World.Selection.Contains(actor))
				{
					var border = sequences.GetSequence("pips", "unit-health-border").GetSprite(infantry ? 1 : 0);
					var borderAnchor = wr.Viewport.WorldToViewPx(basePos + (infantry ? new int2(11, -25) : new int2(1, -26)));
					Game.Renderer.SpriteRenderer.DrawSprite(border, palette, borderAnchor - zoom * border.Size.XY / 2, zoom);
				}

				var (frame, filled) = HealthPips(health.HP, health.MaxHP, infantry ? 8 : 17);
				var pip = sequences.GetSequence("pips", "unit-health").GetSprite(frame);
				var pipBase = basePos + (infantry ? new int2(-5, -24) : new int2(-15, -25));
				for (var i = 0; i < filled; i++)
				{
					var pipPos = wr.Viewport.WorldToViewPx(pipBase + new int2(2 * i, 0)) - zoom * pip.Size.XY / 2;
					Game.Renderer.SpriteRenderer.DrawSprite(pip, palette, pipPos, zoom);
				}
			}
		}
	}
}
