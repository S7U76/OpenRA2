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
using System.Linq;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Traits;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets.Logic
{
	public sealed class RA2BattlefieldHotkeysLogic : ChromeLogic
	{
		readonly World world;
		readonly WorldRenderer worldRenderer;
		readonly WPos?[] bookmarks = new WPos?[4];
		Actor followed;

		[ObjectCreator.UseCtor]
		public RA2BattlefieldHotkeysLogic(Widget widget, ModData modData, World world, WorldRenderer worldRenderer)
		{
			this.world = world;
			this.worldRenderer = worldRenderer;

			var keys = (LogicKeyListenerWidget)widget;
			void Bind(string name, Action action, bool repeat = false)
			{
				var hotkey = modData.Hotkeys[name];
				keys.AddHandler(e =>
				{
					if (e.Event != KeyInputEvent.Down || !hotkey.IsActivatedBy(e))
						return false;

					if (repeat || !e.IsRepeat)
						action();
					return true;
				});
			}

			Bind("NextUnit", SelectNextUnit);
			Bind("FollowUnit", () => followed = followed == null ? world.Selection.Actors.FirstOrDefault() : null);
			Bind("CaptureBattlefield", Game.TakeScreenshot);
			for (var i = 0; i < bookmarks.Length; i++)
			{
				var slot = i;
				var viewport = worldRenderer.Viewport;
				Bind("RA2SetView" + (slot + 1), () => bookmarks[slot] = viewport.CenterPosition);
				Bind("RA2View" + (slot + 1), () =>
				{
					if (bookmarks[slot] is { } position)
					{
						followed = null;
						viewport.Center(position);
					}
				});
			}
			Bind("Cheer", () => SendEmote("RA2Cheer", 0));
			for (var number = 1; number <= 8; number++)
			{
				var taunt = (uint)number;
				Bind("Taunt" + number, () => SendEmote("RA2Taunt", taunt));
			}
			Bind("SidebarUp", () => ScrollSidebar(false, false), true);
			Bind("SidebarDown", () => ScrollSidebar(true, false), true);
			Bind("SidebarPageUp", () => ScrollSidebar(false, true), true);
			Bind("SidebarPageDown", () => ScrollSidebar(true, true), true);
			Bind("RightSidebarUp", () => ScrollSidebar(false, false), true);
			Bind("RightSidebarDown", () => ScrollSidebar(true, false), true);
			Bind("LeftSidebarUp", () => ScrollSidebar(false, false), true);
			Bind("LeftSidebarDown", () => ScrollSidebar(true, false), true);
		}

		void SendEmote(string name, uint value)
		{
			var player = world.LocalPlayer;
			if (player is { Spectating: false, NonCombatant: false })
				world.IssueOrder(new Order(name, player.PlayerActor, false) { ExtraData = value });
		}

		void SelectNextUnit()
		{
			var selected = world.Selection.Actors.FirstOrDefault();
			var units = world.Actors.Where(a => a.Owner == world.LocalPlayer && a.IsInWorld && !a.IsDead
				&& a.Info.HasTraitInfo<ISelectableInfo>() && !a.Info.HasTraitInfo<BuildingInfo>()).ToArray();
			if (units.Length == 0)
				return;

			var next = units[(Array.IndexOf(units, selected) + 1) % units.Length];
			followed = null;
			world.Selection.Combine(world, new[] { next }, false, true);
			worldRenderer.Viewport.CenterVisibleArea(worldRenderer.ScreenPxPosition(next.CenterPosition));
		}

		static void ScrollSidebar(bool down, bool page)
		{
			var palette = Ui.Root.GetOrNull<ProductionPaletteWidget>("PRODUCTION_PALETTE");
			if (palette == null)
				return;

			var rows = page ? palette.MaxIconRowOffset : 1;
			for (var row = 0; row < rows; row++)
			{
				if (down && palette.CanScrollDown)
					palette.ScrollDown();
				else if (!down && palette.CanScrollUp)
					palette.ScrollUp();
				else
					break;
			}
		}

		public override void Tick()
		{
			if (followed is not { IsInWorld: true, IsDead: false } || followed.Owner != world.LocalPlayer)
			{
				followed = null;
				return;
			}

			worldRenderer.Viewport.CenterVisibleArea(worldRenderer.ScreenPxPosition(followed.CenterPosition));
		}
	}
}
