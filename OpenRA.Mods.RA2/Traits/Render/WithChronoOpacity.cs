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
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits.Render
{
	[Desc("Draws an actor at half opacity while it is phasing in or being erased by a temporal weapon.")]
	public sealed class WithChronoOpacityInfo : ConditionalTraitInfo
	{
		public override object Create(ActorInitializer init) => new WithChronoOpacity(this);
	}

	public sealed class WithChronoOpacity : ConditionalTrait<WithChronoOpacityInfo>, IRenderModifier
	{
		ChronoshiftableWithSpriteEffect chronoshiftable;

		public WithChronoOpacity(WithChronoOpacityInfo info)
			: base(info) { }

		protected override void Created(Actor self)
		{
			chronoshiftable = self.TraitOrDefault<ChronoshiftableWithSpriteEffect>();
			base.Created(self);
		}

		IEnumerable<IRenderable> IRenderModifier.ModifyRender(Actor self, WorldRenderer wr, IEnumerable<IRenderable> renderables)
		{
			return IsTraitDisabled && !(chronoshiftable?.IsPhasing ?? false) ? renderables : ApplyOpacity(renderables);
		}

		static IEnumerable<IRenderable> ApplyOpacity(IEnumerable<IRenderable> renderables)
		{
			// Native BeingWarpedOut and WarpingOut set BlitterFlags.TransLucent50 (0x4).
			foreach (var renderable in renderables)
				yield return !renderable.IsDecoration && renderable is IModifyableRenderable r ? r.WithAlpha(r.Alpha * 0.5f) : renderable;
		}

		IEnumerable<Rectangle> IRenderModifier.ModifyScreenBounds(Actor self, WorldRenderer wr, IEnumerable<Rectangle> bounds) => bounds;
	}
}
