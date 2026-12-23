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
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Marker trait identifying a placed beacon actor and handling visibility to allies and spectators only.")]
	public class BeaconMarkerInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) { return new BeaconMarker(this); }
	}

	public class BeaconMarker : IVisibilityModifier, IRenderModifier
	{
		public BeaconMarker(BeaconMarkerInfo info) { }

		public bool IsVisible(Actor self, Player byPlayer)
		{
			return byPlayer == null || byPlayer.Spectating || self.Owner.IsAlliedWith(byPlayer);
		}

		IEnumerable<IRenderable> IRenderModifier.ModifyRender(Actor self, WorldRenderer wr, IEnumerable<IRenderable> renderables)
		{
			return IsVisible(self, self.World.RenderPlayer) ? renderables : SpriteRenderable.None;
		}

		IEnumerable<Rectangle> IRenderModifier.ModifyScreenBounds(Actor self, WorldRenderer wr, IEnumerable<Rectangle> bounds) => bounds;
	}
}
