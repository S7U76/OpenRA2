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
using OpenRA.Mods.Common.Traits.Render;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits.Render
{
	public class RA2AmmoPipsInfo : WithDecorationBaseInfo, Requires<AmmoPoolInfo>
	{
		public override object Create(ActorInitializer init) => new RA2AmmoPips(init.Self, this);
	}

	public class RA2AmmoPips : WithDecorationBase<RA2AmmoPipsInfo>
	{
		readonly AmmoPool ammo;

		public RA2AmmoPips(Actor self, RA2AmmoPipsInfo info) : base(self, info)
		{
			ammo = self.Trait<AmmoPool>();
		}

		protected override bool ShouldRender(Actor self)
		{
			var selection = self.World.Selection;
			return ammo.HasAmmo && (selection.Contains(self) || selection.RolloverContains(self)) && base.ShouldRender(self);
		}

		protected override IEnumerable<IRenderable> RenderDecoration(Actor self, WorldRenderer wr, int2 screenPos)
		{
			var pip = self.World.Map.Sequences.GetSequence("pips", "pip-aircraft-ammo").GetSprite(0);
			var palette = wr.Palette("ra2-health-pips");

			// RA2: row origin, stride, and filled pips only.
			screenPos += new int2(-15, 7) - pip.Size.XY.ToInt2() / 2;
			for (var i = 0; i < ammo.CurrentAmmoCount; i++)
				yield return new UISpriteRenderable(pip, self.CenterPosition, screenPos + new int2(4 * i, 0), 0, palette);
		}
	}
}
