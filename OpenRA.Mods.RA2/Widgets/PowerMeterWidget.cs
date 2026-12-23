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
using OpenRA.Mods.Common.Traits;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Widgets;

namespace OpenRA.Mods.RA2.Widgets.Logic
{
	public class PowerMeterWidget : Widget
	{
		Widget sidebarProduction;
		int lastMeterCheck;
		int displayedTotal;
		int displayedUsed;
		int displayedReserve;
		int barHeight;
		bool bypassAnimation;
		int warningFlash;
		int lastProvided;
		int lastDrained;

		protected readonly World World;

		[Desc("The name of the Container Widget to tie the Y axis to")]
		[FieldLoader.Require]
		public readonly string MeterAlongside = "";

		[Desc("The name of the Container with the items to get the height from")]
		[FieldLoader.Require]
		public readonly string ParentContainer = "";

		[Desc("Height of each meter bar")]
		[FieldLoader.Require]
		public readonly int MeterHeight = 3;

		[Desc("How many Ticks to wait before animating the bar")]
		[FieldLoader.Require]
		public readonly int TickWait = 4;

		[Desc("Blank Image for the meter bar")]
		[FieldLoader.Require]
		public readonly string NoPowerImage = "";

		[Desc("When you have access power to use")]
		[FieldLoader.Require]
		public readonly string AvailablePowerImage = "";

		[Desc("Used power image")]
		[FieldLoader.Require]
		public readonly string UsedPowerImage = "";

		[Desc("Image for the first 100 points of surplus power.")]
		[FieldLoader.Require]
		public readonly string ReservePowerImage = "";

		[Desc("Too much poer used meter image")]
		[FieldLoader.Require]
		public readonly string OverUsedPowerImage = "";

		[Desc("How many Ticks to wait before animating the bar")]
		[FieldLoader.Require]
		public readonly string FlashPowerImage = "";

		[Desc("The collection of images to get the meter images from")]
		[FieldLoader.Require]
		public readonly string ImageCollection = "";

		[Desc("Append the local player's faction suffix (e.g. -allies) to the image collection.")]
		public readonly bool UseFactionSuffix = false;

		[ObjectCreator.UseCtor]
		public PowerMeterWidget(World world)
		{
			World = world;
		}

		public void CalculateMeterBarDimensions()
		{
			// Height of power meter in pixels
			var newBarHeight = 0;
			foreach (var child in sidebarProduction.Children)
				if (child.Id == MeterAlongside)
					newBarHeight += child.Bounds.Height;

			if (newBarHeight != barHeight)
			{
				barHeight = newBarHeight;

				// Don't animate the meter after changing sidebars
				bypassAnimation = true;
			}
		}

		public Widget GetSidebar()
		{
			if (Parent == null)
				return null;

			if (sidebarProduction != null)
				return sidebarProduction;

			sidebarProduction = Parent.GetOrNull(ParentContainer);
			return sidebarProduction;
		}

		public void CheckBarNumber()
		{
			var meterDistance = MeterHeight;
			var numberOfBars = barHeight / meterDistance;

			if (Children.Count == numberOfBars)
				return;

			Children.Clear();

			var collection = ImageCollection;
			if (UseFactionSuffix && World.LocalPlayer != null)
			{
				var suffixName = RA2IngameFrameWidget.ResolveFactionSuffix(World, ImageCollection + "-");
				collection += "-" + suffixName;
			}

			// Create a list of new bars
			for (var i = 0; i < numberOfBars; i++)
			{
				var newPower = new ImageWidget
				{
					ImageCollection = collection,
					ImageName = NoPowerImage
				};

				// AddFactionSuffixLogic could be added here
				newPower.Bounds.Y = barHeight - (i + 1) * meterDistance;
				newPower.GetImageName = () => newPower.ImageName;
				AddChild(newPower);
			}
		}

		public override void Tick()
		{
			if (World.LocalPlayer == null || GetSidebar() == null)
				return;

			CalculateMeterBarDimensions();
			CheckBarNumber();
			if (++lastMeterCheck < TickWait)
				return;

			lastMeterCheck = 0;
			var power = World.LocalPlayer.PlayerActor.Trait<PowerManager>();
			var provided = Math.Max(0, power.PowerProvided);
			var drained = Math.Max(0, power.PowerDrained);
			var maximum = Math.Max(provided, drained);
			var total = 0;
			var used = 0;
			var reserve = 0;
			if (maximum > 0 && Children.Count > 0)
			{
				// RA2 1.006 PowerClass: leave headroom using its 400-power scale.
				total = Children.Count - Math.Clamp((int)(Children.Count * 400.0 / ((double)provided + drained + 400)), 0, Children.Count - 1);
				// RA2 PowerClass reserves 100 surplus power for frame 2 and rounds the residual into red.
				var surplus = Math.Max(provided - drained, 0);
				var yellow = Math.Min(surplus, 100);
				var green = surplus - yellow;
				reserve = total - (int)(total * (double)green / maximum);
				used = reserve - (int)(total * (double)yellow / maximum);
			}

			if (lastProvided != provided || lastDrained != drained)
			{
				warningFlash = 10;
				lastProvided = provided;
				lastDrained = drained;
			}

			// Animate numeric boundaries in both directions, including power loss and a new target mid-motion.
			displayedTotal = bypassAnimation ? total : displayedTotal + Math.Sign(total - displayedTotal);
			displayedUsed = bypassAnimation ? used : displayedUsed + Math.Sign(used - displayedUsed);
			displayedReserve = bypassAnimation ? reserve : displayedReserve + Math.Sign(reserve - displayedReserve);
			displayedTotal = Math.Clamp(displayedTotal, 0, Children.Count);
			displayedUsed = Math.Clamp(displayedUsed, 0, displayedTotal);
			displayedReserve = Math.Clamp(displayedReserve, displayedUsed, displayedTotal);
			bypassAnimation = false;

			for (var i = 0; i < Children.Count; i++)
			{
				var image = (ImageWidget)Children[i];
				image.ImageName = i >= displayedTotal ? NoPowerImage
					: i < displayedUsed ? UsedPowerImage
					: i < displayedReserve ? ReservePowerImage : AvailablePowerImage;
				if (i < displayedTotal && power.PowerState != PowerState.Normal)
					image.ImageName = OverUsedPowerImage;
				if (i == displayedTotal - 1 && warningFlash > 0 && warningFlash % 2 != 0)
					image.ImageName = FlashPowerImage;
			}

			if (warningFlash > 0)
				warningFlash--;
		}
	}
}
