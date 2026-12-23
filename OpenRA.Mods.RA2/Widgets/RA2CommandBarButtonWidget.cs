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
using OpenRA.Mods.Common.Widgets;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets
{
	/// <summary>
	/// Classic RA2 bottom command bar button supporting both left-click and right-click
	/// (matching classic RA2 Team button behavior).
	/// </summary>
	public class RA2CommandBarButtonWidget : ButtonWidget
	{
		public Action OnRightClick = () => { };

		[ObjectCreator.UseCtor]
		public RA2CommandBarButtonWidget(ModData modData)
			: base(modData)
		{
			ClickSound = null;
			ClickDisabledSound = null;
		}

		protected RA2CommandBarButtonWidget(RA2CommandBarButtonWidget other)
			: base(other)
		{
			OnRightClick = other.OnRightClick;
		}

		public override bool HandleMouseInput(MouseInput mi)
		{
			var inside = RenderBounds.Contains(mi.Location);
			if (!inside && !HasMouseFocus)
				return false;

			if (mi.Button == MouseButton.Right)
			{
				if (inside && mi.Event == MouseInputEvent.Down && !IsDisabled())
				{
					if (!string.IsNullOrEmpty(ClickSound))
						Game.Sound.PlayNotification(ModRules, null, "Sounds", ClickSound, null);
					OnRightClick();
				}

				return inside;
			}

			// Consume all mouse input over the command bar button even when disabled, on rapid
			// repeat/double clicks, or on MouseUp without focus so clicks never leak to the world.
			var handled = base.HandleMouseInput(mi);
			return handled || inside;
		}

		public override Widget Clone()
		{
			return new RA2CommandBarButtonWidget(this);
		}
	}
}
