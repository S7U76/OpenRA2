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

using OpenRA.Graphics;
using OpenRA.Mods.RA2.Graphics;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets.Logic
{
	public class RA2IngameViewportLogic : ChromeLogic
	{
		readonly Widget widget;
		readonly Viewport viewport;

		[ObjectCreator.UseCtor]
		public RA2IngameViewportLogic(Widget widget, WorldRenderer worldRenderer)
		{
			this.widget = widget;
			viewport = worldRenderer.Viewport;
			RA2Tooltip.SetDefaultColor(worldRenderer.World);
		}

		public override void Tick() { viewport.SetViewBounds(widget.RenderBounds); }

		protected override void Dispose(bool disposing)
		{
			if (disposing)
			{
				viewport.SetViewBounds(null);
				RA2Tooltip.SetDefaultColor(null);
			}
			base.Dispose(disposing);
		}
	}
}
