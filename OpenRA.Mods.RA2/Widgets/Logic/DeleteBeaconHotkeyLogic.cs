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
using OpenRA.Mods.Common.Lint;
using OpenRA.Mods.Common.Widgets.Logic;
using OpenRA.Mods.RA2.Traits;
using OpenRA.Traits;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets.Logic
{
	[ChromeLogicArgsHotkeys("DeleteBeaconKey")]
	public class DeleteBeaconHotkeyLogic : SingleHotkeyBaseLogic
	{
		readonly ISelection selection;
		readonly World world;

		[ObjectCreator.UseCtor]
		public DeleteBeaconHotkeyLogic(Widget widget, ModData modData, World world, Dictionary<string, MiniYaml> logicArgs)
			: base(widget, modData, "DeleteBeaconKey", "PLAYER_KEYHANDLER", logicArgs)
		{
			selection = world.Selection;
			this.world = world;
		}

		protected override bool OnHotkeyActivated(KeyInput e)
		{
			if (world.LocalPlayer == null || world.LocalPlayer.Spectating || world.IsReplay)
				return false;

			var selectedBeacons = selection.Actors
				.Where(a => a.IsInWorld && !a.IsDead && a.Owner == world.LocalPlayer && a.TraitOrDefault<BeaconMarker>() != null)
				.ToArray();

			if (selectedBeacons.Length == 0)
				return false;

			foreach (var beacon in selectedBeacons)
				world.IssueOrder(new Order("DeleteBeacon", world.LocalPlayer.PlayerActor, Target.FromActor(beacon), false));

			return true;
		}
	}
}
