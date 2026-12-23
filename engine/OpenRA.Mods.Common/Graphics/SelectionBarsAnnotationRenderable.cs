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
using OpenRA.Graphics;
using OpenRA.Primitives;
using OpenRA.Traits;
using OpenRA.Mods.Common.Traits.Render;

namespace OpenRA.Mods.Common.Graphics
{
	public class SelectionBarsAnnotationRenderable : IRenderable, IFinalizedRenderable
	{
		const int VehiclePips = 17;
		const int InfantryPips = 8;

		static readonly Color BorderColor = Color.FromArgb(252, 252, 252);
		static readonly Color EmptyDividerColor = Color.FromArgb(56, 56, 56);
		static readonly Color EmptyBgColor = Color.FromArgb(0, 0, 0);

		static readonly PipColors GreenPips = new PipColors(
			Color.FromArgb(0, 252, 0),
			Color.FromArgb(0, 196, 0),
			Color.FromArgb(0, 88, 0));

		static readonly PipColors YellowPips = new PipColors(
			Color.FromArgb(252, 252, 156),
			Color.FromArgb(252, 212, 0),
			Color.FromArgb(252, 136, 0));

		static readonly PipColors RedPips = new PipColors(
			Color.FromArgb(252, 92, 0),
			Color.FromArgb(252, 0, 0),
			Color.FromArgb(100, 0, 0));

		static readonly PipColors DeltaPips = new PipColors(
			Color.FromArgb(252, 136, 0),
			Color.FromArgb(252, 92, 0),
			Color.FromArgb(100, 0, 0));

		readonly struct PipColors
		{
			public readonly Color TopLeft;
			public readonly Color BottomLeft;
			public readonly Color Shadow;

			public PipColors(Color topLeft, Color bottomLeft, Color shadow)
			{
				TopLeft = topLeft;
				BottomLeft = bottomLeft;
				Shadow = shadow;
			}
		}

		readonly Actor actor;
		readonly Rectangle decorationBounds;

		public SelectionBarsAnnotationRenderable(Actor actor, Rectangle decorationBounds, bool displayHealth, bool displayExtra)
			: this(actor.CenterPosition, actor, decorationBounds, displayHealth, displayExtra) { }

		public SelectionBarsAnnotationRenderable(WPos pos, Actor actor, Rectangle decorationBounds)
			: this(pos, actor, decorationBounds, false, false) { }

		public SelectionBarsAnnotationRenderable(WPos pos, Actor actor, Rectangle decorationBounds, bool displayHealth, bool displayExtra)
		{
			Pos = pos;
			this.actor = actor;
			this.decorationBounds = decorationBounds;
			DisplayHealth = displayHealth;
			DisplayExtra = displayExtra;
		}

		public WPos Pos { get; }
		public bool DisplayHealth { get; }
		public bool DisplayExtra { get; }
		public bool DrawDefaultHealth { get; init; } = true;

		public int ZOffset => 0;
		public bool IsDecoration => true;

		public IRenderable WithZOffset(int newOffset) { return this; }
		public IRenderable OffsetBy(in WVec vec)
		{
			return new SelectionBarsAnnotationRenderable(Pos + vec, actor, decorationBounds, DisplayHealth, DisplayExtra) { DrawDefaultHealth = DrawDefaultHealth };
		}
		public IRenderable AsDecoration() { return this; }

		static PipColors DerivePipColors(Color c)
		{
			var tl = c;
			var bl = Color.FromArgb(255, c.R * 3 / 4, c.G * 3 / 4, c.B * 3 / 4);
			var sh = Color.FromArgb(255, c.R / 3, c.G / 3, c.B / 3);
			return new PipColors(tl, bl, sh);
		}

		PipColors GetHealthPipColors(IHealth health)
		{
			if (Game.Settings.Game.UsePlayerStanceColors)
			{
				var stanceColor = actor.Owner.PlayerRelationshipColor(actor);
				return DerivePipColors(stanceColor);
			}

			if (health.DamageState == DamageState.Critical)
				return RedPips;

			if (health.DamageState == DamageState.Heavy)
				return YellowPips;

			return GreenPips;
		}

		static PipColors GetExtraBarPipColors(Color barColor)
		{
			if (barColor.R > 200 && barColor.G < 60 && barColor.B < 60)
				return RedPips;

			if (barColor.R < 60 && barColor.G > 200 && barColor.B < 60)
				return GreenPips;

			if (barColor.R > 200 && barColor.G > 200 && barColor.B < 60)
				return YellowPips;

			return DerivePipColors(barColor);
		}

		static void DrawRA2Bar(int startX, int y, int totalPips, int filledPips, int? deltaPips, PipColors colors)
		{
			var totalWidth = totalPips * 2 + 2;
			var cr = Game.Renderer.RgbaColorRenderer;

			// Outer 1px white border (#FCFCFC)
			cr.FillRect(new float3(startX, y, 0), new float3(startX + totalWidth, y + 1, 0), BorderColor);
			cr.FillRect(new float3(startX, y + 3, 0), new float3(startX + totalWidth, y + 4, 0), BorderColor);
			cr.FillRect(new float3(startX, y + 1, 0), new float3(startX + 1, y + 3, 0), BorderColor);
			cr.FillRect(new float3(startX + totalWidth - 1, y + 1, 0), new float3(startX + totalWidth, y + 3, 0), BorderColor);

			// Interior 2x2 pips
			for (var i = 0; i < totalPips; i++)
			{
				var pipX = startX + 1 + i * 2;
				if (i < filledPips)
				{
					// Filled pip
					cr.FillRect(new float3(pipX, y + 1, 0), new float3(pipX + 1, y + 2, 0), colors.TopLeft);
					cr.FillRect(new float3(pipX, y + 2, 0), new float3(pipX + 1, y + 3, 0), colors.BottomLeft);
					cr.FillRect(new float3(pipX + 1, y + 1, 0), new float3(pipX + 2, y + 3, 0), colors.Shadow);
				}
				else if (deltaPips.HasValue && i < deltaPips.Value)
				{
					// Damage delta pip
					cr.FillRect(new float3(pipX, y + 1, 0), new float3(pipX + 1, y + 2, 0), DeltaPips.TopLeft);
					cr.FillRect(new float3(pipX, y + 2, 0), new float3(pipX + 1, y + 3, 0), DeltaPips.BottomLeft);
					cr.FillRect(new float3(pipX + 1, y + 1, 0), new float3(pipX + 2, y + 3, 0), DeltaPips.Shadow);
				}
				else
				{
					// Empty pip
					cr.FillRect(new float3(pipX, y + 1, 0), new float3(pipX + 1, y + 3, 0), EmptyDividerColor);
					cr.FillRect(new float3(pipX + 1, y + 1, 0), new float3(pipX + 2, y + 3, 0), EmptyBgColor);
				}
			}
		}

		void DrawHealthBar(IHealth health, int startX, int y, int totalPips)
		{
			if (health == null || health.IsDead)
				return;

			var colors = GetHealthPipColors(health);
			var filledPips = (int)Math.Round((float)health.HP / health.MaxHP * totalPips);
			if (health.HP > 0 && filledPips == 0)
				filledPips = 1;

			if (filledPips < 0)
				filledPips = 0;
			else if (filledPips > totalPips)
				filledPips = totalPips;

			int? deltaPips = null;
			if (health.DisplayHP > health.HP)
			{
				var dp = (int)Math.Round((float)health.DisplayHP / health.MaxHP * totalPips);
				if (health.DisplayHP > 0 && dp == 0)
					dp = 1;

				if (dp < 0)
					dp = 0;
				else if (dp > totalPips)
					dp = totalPips;

				if (dp > filledPips)
					deltaPips = dp;
			}

			DrawRA2Bar(startX, y, totalPips, filledPips, deltaPips, colors);
		}

		static void DrawExtraBar(ISelectionBar extraBar, int startX, int y, int totalPips)
		{
			var value = extraBar.GetValue();
			var colors = GetExtraBarPipColors(extraBar.GetColor());
			var filledPips = (int)Math.Round(value * totalPips);
			if (value > 0 && filledPips == 0)
				filledPips = 1;

			if (filledPips < 0)
				filledPips = 0;
			else if (filledPips > totalPips)
				filledPips = totalPips;

			DrawRA2Bar(startX, y, totalPips, filledPips, null, colors);
		}

		public IFinalizedRenderable PrepareRender(WorldRenderer wr) { return this; }

		public void Render(WorldRenderer wr)
		{
			if (!actor.IsInWorld || actor.IsDead)
				return;

			var health = actor.TraitOrDefault<IHealth>();
			var isInfantry = actor.Info.HasTraitInfo<WithInfantryBodyInfo>() || decorationBounds.Width < 24;
			var totalPips = isInfantry ? InfantryPips : VehiclePips;
			var totalWidth = totalPips * 2 + 2;

			var leftTop = wr.Viewport.WorldToViewPx(new float2(decorationBounds.Left, decorationBounds.Top));
			var rightTop = wr.Viewport.WorldToViewPx(new float2(decorationBounds.Right, decorationBounds.Top));
			var centerX = (leftTop.X + rightTop.X) / 2f;
			var startX = (int)Math.Round(centerX - totalWidth / 2f);
			var baseY = leftTop.Y - 5;

			var hasHealthBar = DisplayHealth && health != null && !health.IsDead;
			if (hasHealthBar && DrawDefaultHealth)
				DrawHealthBar(health, startX, baseY, totalPips);

			if (DisplayExtra)
			{
				var extraYOffset = hasHealthBar ? 1 : 0;
				var extraIndex = 0;
				foreach (var extraBar in actor.TraitsImplementing<ISelectionBar>())
				{
					var value = extraBar.GetValue();
					if (value != 0 || extraBar.DisplayWhenEmpty)
					{
						var barY = baseY - 5 * (extraIndex + extraYOffset);
						DrawExtraBar(extraBar, startX, barY, totalPips);
						extraIndex++;
					}
				}
			}
		}

		public void RenderDebugGeometry(WorldRenderer wr) { }
		public Rectangle ScreenBounds(WorldRenderer wr) { return Rectangle.Empty; }
	}
}
