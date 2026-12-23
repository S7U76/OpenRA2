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

using System.Collections.Generic;
using System.Linq;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Traits.Render;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits.Render
{
	[Desc("Renders RA2-style framed control group number badge on selected units and structures.")]
	public class RA2ControlGroupDecorationInfo : TraitInfo, IRulesetLoaded
	{
		public readonly string Font = "TinyBold";

		[Desc("Position in the actor's selection box to draw the decoration.")]
		public readonly string Position = "TopLeft";

		[Desc("Offset badge position from the selection box edge.")]
		public readonly int2 Margin = int2.Zero;

		void IRulesetLoaded<ActorInfo>.RulesetLoaded(Ruleset rules, ActorInfo info)
		{
			if (!Game.ModData.Manifest.Get<Fonts>().FontList.ContainsKey(Font))
				throw new YamlException($"Font '{Font}' is not listed in the mod.yaml's Fonts section");
		}

		public override object Create(ActorInitializer init) => new RA2ControlGroupDecoration(init.Self, this);
	}

	public class RA2ControlGroupDecoration : IDecoration
	{
		readonly RA2ControlGroupDecorationInfo info;
		readonly SpriteFont font;
		readonly CachedTransform<int, string> label;

		public RA2ControlGroupDecoration(Actor self, RA2ControlGroupDecorationInfo info)
		{
			this.info = info;
			font = Game.Renderer.Fonts[info.Font];
			label = new CachedTransform<int, string>(g => self.World.ControlGroups.Groups[g]);
		}

		bool IDecoration.RequiresSelection => true;

		IEnumerable<IRenderable> IDecoration.RenderDecoration(Actor self, WorldRenderer wr, ISelectionDecorations container)
		{
			var group = self.World.ControlGroups.GetControlGroupForActor(self);
			if (group == null)
				return Enumerable.Empty<IRenderable>();

			var text = label.Update(group.Value);
			var screenPos = container.GetDecorationOrigin(self, wr, info.Position, info.Margin);
			var ownerColor = wr.Palette("player" + self.Owner.InternalName).Palette.GetColor(16);
			var color = Color.FromArgb(ownerColor.R & 248, ownerColor.G & 252, ownerColor.B & 248);

			return new IRenderable[]
			{
				new RA2ControlGroupRenderable(font, self.CenterPosition, screenPos, color, text)
			};
		}

		sealed class RA2ControlGroupRenderable : IRenderable, IFinalizedRenderable
		{
			readonly SpriteFont font;
			readonly int2 origin;
			readonly Color color;
			readonly string text;

			public RA2ControlGroupRenderable(SpriteFont font, WPos pos, int2 origin, Color color, string text)
			{
				this.font = font;
				Pos = pos;
				this.origin = origin;
				this.color = color;
				this.text = text;
			}

			public WPos Pos { get; }
			public int ZOffset => 0;
			public bool IsDecoration => true;

			public IRenderable WithZOffset(int newOffset) => new RA2ControlGroupRenderable(font, Pos, origin, color, text);
			public IRenderable OffsetBy(in WVec vec) => new RA2ControlGroupRenderable(font, Pos + vec, origin, color, text);
			public IRenderable AsDecoration() => this;
			public IFinalizedRenderable PrepareRender(WorldRenderer wr) => this;
			public Rectangle ScreenBounds(WorldRenderer wr) => Rectangle.Empty;
			public void RenderDebugGeometry(WorldRenderer wr) { }

			public void Render(WorldRenderer wr)
			{
				var textSize = font.Measure(text);
				var boxW = textSize.X + 4;
				var boxH = textSize.Y - font.TopOffset + 4;
				// Place the compact black-and-border badge flush above the health bar (y - 5).
				var topLeft = new int2(origin.X, origin.Y - boxH - 6);
				WidgetUtils.FillRectWithColor(new Rectangle(topLeft.X, topLeft.Y, boxW, boxH), color);
				WidgetUtils.FillRectWithColor(new Rectangle(topLeft.X + 1, topLeft.Y + 1, boxW - 2, boxH - 2), Color.Black);
				font.DrawText(text, new int2(topLeft.X + 2, topLeft.Y + 2 - font.TopOffset), color);
			}
		}
	}
}
