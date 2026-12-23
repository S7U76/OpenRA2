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

using System.Linq;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Primitives;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets
{
	public class RA2WorldTooltipWidget : Widget
	{
		readonly World world;
		bool actorTooltip;
		string text;

		[ObjectCreator.UseCtor]
		public RA2WorldTooltipWidget(ModData modData, World world,
			TooltipContainerWidget tooltipContainer, ViewportControllerWidget viewport)
		{
			this.world = world;
			using var stream = modData.DefaultFileSystem.Open("ra2|chrome/building-tooltip-names.yaml");
			var names = MiniYaml.FromStream(stream).ToDictionary(n => n.Key, n => n.Value.Value);
			using var prodStream = modData.DefaultFileSystem.Open("ra2|chrome/production-tooltip-names.yaml");
			foreach (var node in MiniYaml.FromStream(prodStream))
				names.TryAdd(node.Key, node.Value.Value);

			var fallback = Ui.LoadWidget("WORLD_TOOLTIP", this, new WidgetArgs
			{
				{ "world", world },
				{ "tooltipContainer", tooltipContainer }, { "viewport", viewport }
			});
			var updateFallback = tooltipContainer.BeforeRender;
			var fallbackVisible = fallback.IsVisible;
			fallback.IsVisible = () => !actorTooltip && fallbackVisible();
			IsVisible = () => viewport.TooltipType != WorldTooltipType.None;

			string ResolveActorTooltip(ActorInfo info, Player owner, OpenRA.Traits.ITooltipInfo tooltipInfo)
			{
				var stance = owner == null || world.RenderPlayer == null
					? OpenRA.Traits.PlayerRelationship.None
					: owner.RelationshipWith(world.RenderPlayer);
				var stanceText = tooltipInfo.TooltipForPlayerStance(stance);
				var defaultName = info.TraitInfos<TooltipInfo>().FirstOrDefault(t => t.EnabledByDefault)?.Name;
				if ((string.IsNullOrEmpty(stanceText) || stanceText == defaultName) && names.TryGetValue(info.Name, out var retailName))
					return retailName;

				return string.IsNullOrEmpty(stanceText) ? (defaultName ?? info.Name) : stanceText;
			}

			tooltipContainer.BeforeRender = () =>
			{
				actorTooltip = false;
				text = null;

				if (viewport.TooltipType == WorldTooltipType.Actor && viewport.ActorTooltip != null)
				{
					var actor = world.ScreenMap.ActorsAtMouse(new MouseInput { Location = Viewport.LastMousePos }).Select(a => a.Actor)
						.FirstOrDefault(a => a.TraitsImplementing<OpenRA.Traits.ITooltip>().Contains(viewport.ActorTooltip));
					if (actor != null)
					{
						actorTooltip = true;
						text = ResolveActorTooltip(actor.Info, viewport.ActorTooltip.Owner, viewport.ActorTooltip.TooltipInfo);
					}
				}
				else if (viewport.TooltipType == WorldTooltipType.FrozenActor && viewport.FrozenActorTooltip != null)
				{
					actorTooltip = true;
					text = ResolveActorTooltip(viewport.FrozenActorTooltip.Info, viewport.FrozenActorTooltip.TooltipOwner, viewport.FrozenActorTooltip.TooltipInfo);
				}

				if (actorTooltip)
				{
					var size = RA2Tooltip.Measure(text);
					Bounds.Width = size.X;
					Bounds.Height = size.Y;
				}
				else
				{
					updateFallback();
					Bounds = fallback.Bounds;
				}
			};
		}

		public override int2 RenderOrigin => actorTooltip
			? RA2Tooltip.Position(Viewport.LastMousePos, new int2(Bounds.Width, Bounds.Height),
				Ui.Root.GetOrNull("WORLD_VIEWPORT_AREA")?.RenderBounds ?? new Rectangle(int2.Zero, Game.Renderer.Resolution))
			: base.RenderOrigin;

		public override void Draw()
		{
			if (actorTooltip && !string.IsNullOrEmpty(text))
				RA2Tooltip.Draw(text, RenderOrigin, RA2Tooltip.ForWorld(world));
		}

		public override bool EventBoundsContains(int2 location) => false;
	}
}
