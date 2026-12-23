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
using System.Collections.Generic;
using System.Linq;
using OpenRA.GameRules;
using OpenRA.Graphics;
using OpenRA.Mods.Common.Graphics;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits.SupportPowers
{
	public class WeatherControlSupportPowerInfo : SupportPowerInfo, IRulesetLoaded
	{
		[Desc("Sound played when the first storm cloud appears.")]
		public readonly string CloudSound = null;

		[WeaponReference]
		[FieldLoader.Require]
		[Desc("What weapon will attack the target in range?")]
		public readonly string Weapon = null;

		[Desc("Corresponds to `Type` from `WeatherEffectPaletteEffect` on the world actor.")]
		public readonly string PaletteEffectType = null;

		[Desc("Active duration during the time clouds can spawn.")]
		public readonly int Duration = 180;

		[Desc("Targeting and attack radius for striking units and buildings.")]
		public readonly WDist StormRadius = new(10240);

		[Desc("Delay between direct hits.")]
		public readonly int HitDelay = 6;

		[Desc("Delay after activation before the first strike (original RA2 LightningDeferment=250 frames).")]
		public readonly int Deferment = 0;

		[Desc("Delay between random cloud spawning.")]
		public readonly int ScatterDelay = 8;

		[Desc("Amount of random clouds spawned.")]
		public readonly int ScatterCount = 1;

		[Desc("Spawn offset interval for the clouds relative to the target in X direction.")]
		public int2 OffsetsX = new(-10240, 10240);

		[Desc("Spawn offset interval for the clouds relative to the target in Y direction.")]
		public int2 OffsetsY = new(-10240, 10240);

		[Desc("Range circle color.")]
		public readonly Color CircleColor = Color.FromArgb(160, 0, 255, 0);

		[Desc("Range circle width in pixel.")]
		public readonly float CircleWidth = 1;

		[Desc("Range circle border color.")]
		public readonly Color CircleBorderColor = Color.FromArgb(40, 0, 255, 0);

		[Desc("Range circle border width in pixel.")]
		public readonly float CircleBorderWidth = 1;

		[Desc("Render circles based on these distance ranges while targeting.")]
		public readonly WDist[] CircleRanges = null;

		public override object Create(ActorInitializer init)
		{
			return new WeatherControlSupportPower(init.Self, this);
		}

		public WeaponInfo WeaponInfo { get; private set; }

		public override void RulesetLoaded(Ruleset rules, ActorInfo ai)
		{
			var weaponToLower = (Weapon ?? string.Empty).ToLowerInvariant();
			if (!rules.Weapons.TryGetValue(weaponToLower, out var weapon))
				throw new YamlException($"Weapons Ruleset does not contain an entry '{weaponToLower}'");

			WeaponInfo = weapon;

			base.RulesetLoaded(rules, ai);
		}
	}

	public class WeatherControlSupportPower : SupportPower
	{
		readonly WeatherControlSupportPowerInfo info;

		public WeatherControlSupportPower(Actor self, WeatherControlSupportPowerInfo info) : base(self, info) { this.info = info; }

		public override void Activate(Actor self, Order order, SupportPowerManager manager)
		{
			base.Activate(self, order, manager);
			PlayLaunchSounds();
			self.World.WorldActor.Trait<Ra2WeatherController>().Launch(self.Owner, info.WeaponInfo,
				order.Target.CenterPosition, info.PaletteEffectType, info.CloudSound);
		}

		public override void SelectTarget(Actor self, string order, SupportPowerManager manager)
		{
			if (info.CircleRanges != null)
				self.World.OrderGenerator = new SelectWeatherControlTarget(order, manager, info, MouseButton.Left);
			else
				base.SelectTarget(self, order, manager);
		}
	}

	public class SelectWeatherControlTarget : SelectGenericPowerTarget
	{
		readonly WeatherControlSupportPowerInfo info;

		public SelectWeatherControlTarget(string order, SupportPowerManager manager, WeatherControlSupportPowerInfo info, MouseButton button)
			: base(order, manager, info.Cursor, button)
		{
			this.info = info;
		}

		protected override IEnumerable<IRenderable> RenderAnnotations(WorldRenderer wr, World world)
		{
			if (info.TargetingCircleRadii != null)
			{
				yield return NativeTargetingCirclesRenderable.AtMouse(wr, info.TargetingCircleRadii, world.LocalPlayer.Color);
				yield break;
			}

			if (info.CircleRanges == null)
				yield break;

			var centerPosition = wr.World.Map.CenterOfCell(wr.Viewport.ViewToWorld(Viewport.LastMousePos));
			foreach (var range in info.CircleRanges)
				yield return new RangeCircleAnnotationRenderable(
					centerPosition,
					range,
					0,
					info.CircleColor,
					info.CircleWidth,
					info.CircleBorderColor,
					info.CircleBorderWidth);
		}
	}
}
