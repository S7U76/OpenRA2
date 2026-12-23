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
using OpenRA.Mods.Common.Effects;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.Common.Traits
{
	[TraitLocation(SystemActors.Player)]
	[Desc("A beacon that is constructed from a circle sprite that is animated once and a moving arrow sprite, or an actor marker.")]
	public class PlaceBeaconInfo : TraitInfo
	{
		[ActorReference]
		public readonly string BeaconActor = null;

		public readonly int MaxBeacons = 0;

		public readonly int Duration = 750;

		public readonly string NotificationType = "Sounds";

		[NotificationReference(typeFromField: "NotificationType")]
		public readonly string Notification = "Beacon";

		public readonly bool IsPlayerPalette = true;

		[PaletteReference(nameof(IsPlayerPalette))]
		public readonly string Palette = "player";

		public readonly string BeaconImage = "beacon";

		[SequenceReference(nameof(BeaconImage))]
		public readonly string BeaconSequence = null;

		[SequenceReference(nameof(BeaconImage))]
		public readonly string ArrowSequence = "arrow";

		[SequenceReference(nameof(BeaconImage))]
		public readonly string CircleSequence = "circles";

		public override object Create(ActorInitializer init) { return new PlaceBeacon(init.Self, this); }
	}

	public class PlaceBeacon : IResolveOrder
	{
		readonly PlaceBeaconInfo info;
		readonly RadarPings radarPings;
		readonly List<Actor> activeBeacons = new();
		readonly Dictionary<Actor, RadarPing> activeRadarPings = new();

		Beacon playerBeacon;
		RadarPing playerRadarPing;

		public PlaceBeacon(Actor self, PlaceBeaconInfo info)
		{
			radarPings = self.World.WorldActor.TraitOrDefault<RadarPings>();
			this.info = info;
		}

		public bool CanPlaceBeacon
		{
			get
			{
				activeBeacons.RemoveAll(a => a.Disposed);
				return info.MaxBeacons <= 0 || activeBeacons.Count < info.MaxBeacons;
			}
		}

		public IReadOnlyList<Actor> ActiveBeacons => activeBeacons;

		public void ResolveOrder(Actor self, Order order)
		{
			if (order.OrderString == "PlaceBeacon")
			{
				activeBeacons.RemoveAll(a => a.Disposed);
				if (info.MaxBeacons > 0 && activeBeacons.Count >= info.MaxBeacons)
					return;

				self.World.AddFrameEndTask(w =>
				{
					activeBeacons.RemoveAll(a => a.Disposed);
					if (info.MaxBeacons > 0 && activeBeacons.Count >= info.MaxBeacons)
						return;

					if (!string.IsNullOrEmpty(info.BeaconActor))
					{
						var cell = self.World.Map.CellContaining(order.Target.CenterPosition);
						var beaconActor = self.World.CreateActor(info.BeaconActor, new TypeDictionary
						{
							new LocationInit(cell),
							new OwnerInit(self.Owner),
						});

						activeBeacons.Add(beaconActor);

						if (self.Owner.IsAlliedWith(self.World.RenderPlayer))
							Game.Sound.PlayNotification(self.World.Map.Rules, null, info.NotificationType, info.Notification, self.World.RenderPlayer?.Faction.InternalName);

						if (radarPings != null)
						{
							var ping = radarPings.Add(
								() => self.Owner.IsAlliedWith(self.World.RenderPlayer),
								order.Target.CenterPosition,
								self.Owner.Color,
								info.Duration);

							activeRadarPings[beaconActor] = ping;
						}
					}
					else
					{
						if (playerBeacon != null)
							self.World.Remove(playerBeacon);

						playerBeacon = new Beacon(self.Owner, order.Target.CenterPosition, info.Duration, info.Palette, info.IsPlayerPalette,
							info.BeaconImage, info.BeaconSequence, info.ArrowSequence, info.CircleSequence);

						self.World.Add(playerBeacon);

						if (self.Owner.IsAlliedWith(self.World.RenderPlayer))
							Game.Sound.PlayNotification(self.World.Map.Rules, null, info.NotificationType, info.Notification, self.World.RenderPlayer?.Faction.InternalName);

						if (radarPings != null)
						{
							if (playerRadarPing != null)
								radarPings.Remove(playerRadarPing);

							playerRadarPing = radarPings.Add(
								() => self.Owner.IsAlliedWith(self.World.RenderPlayer),
								order.Target.CenterPosition,
								self.Owner.Color,
								info.Duration);
						}
					}
				});
			}
			else if (order.OrderString == "DeleteBeacon")
			{
				var beaconActor = order.Target.Actor;
				if (beaconActor == null || beaconActor.Disposed)
					return;

				if (beaconActor.Owner != self.Owner)
					return;

				if (!activeBeacons.Contains(beaconActor))
					return;

				self.World.AddFrameEndTask(w =>
				{
					if (beaconActor.Disposed)
						return;

					activeBeacons.Remove(beaconActor);
					if (activeRadarPings.TryGetValue(beaconActor, out var ping))
					{
						radarPings?.Remove(ping);
						activeRadarPings.Remove(beaconActor);
					}

					beaconActor.Dispose();
				});
			}
		}
	}
}
