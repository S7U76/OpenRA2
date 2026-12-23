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

using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.RA2.Campaign;
using OpenRA.Mods.RA2.Widgets;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets.Logic
{
	// RA2/YR win/lose handler: displays a centered GRFXTXT.SHP banner on mission/match end:
	// frame 0 = "Mission Accomplished", frame 1 = "Mission Failed" (campaign missions),
	// frame 2 = "You Are Victorious!", frame 3 = "Game Over" (skirmish/multiplayer).
	// The EVA line is played by MissionObjectives Win/Lose notifications.
	public sealed class RA2EndBannerLogic : ChromeLogic
	{
		readonly World world;
		readonly RA2ShpImageWidget banner;

		[ObjectCreator.UseCtor]
		public RA2EndBannerLogic(Widget widget, World world, ModData modData)
		{
			this.world = world;
			banner = widget.Get<RA2ShpImageWidget>("END_BANNER");
			banner.SetAsset("grfxtxt.shp", "grfxtxt.pal", transparentIndex0: true);
			banner.GetFrame = () =>
			{
				var campaign = world.WorldActor.TraitOrDefault<RA2CampaignEngine>();
				var isCampaign = campaign != null || world.WorldActor.Info.TraitInfoOrDefault<MissionDataInfo>() != null;
				var player = campaign?.HumanPlayer ?? world.LocalPlayer;
				return ResolveBannerFrame(isCampaign, player?.WinState ?? WinState.Undefined);
			};
			banner.IsVisible = () =>
			{
				var campaign = world.WorldActor.TraitOrDefault<RA2CampaignEngine>();
				var player = campaign?.HumanPlayer ?? world.LocalPlayer;
				return player != null && player.WinState != WinState.Undefined;
			};
		}

		public static int ResolveBannerFrame(bool isCampaign, WinState winState)
		{
			if (isCampaign)
				return winState == WinState.Won ? 0 : 1;

			return winState == WinState.Won ? 2 : 3;
		}
	}
}
