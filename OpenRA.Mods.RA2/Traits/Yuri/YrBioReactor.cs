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
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits
{
	[Desc("Yuri's Revenge Bio Reactor: absorbs up to 5 infantry to boost power output (+100 per occupant) and plays authentic entry audio.")]
	public class YrBioReactorInfo : TraitInfo, Requires<CargoInfo>
	{
		[Desc("Bonus power contributed per garrisoned infantry (reference value; paired with Power@bio* traits).")]
		public readonly int ExtraPowerPerPassenger = 100;

		[Desc("Sounds played when an infantry unit enters the Bio Reactor.")]
		public readonly string[] EnterSounds = { "bbioenta.wav" };

		public override object Create(ActorInitializer init) => new YrBioReactor(init.Self, this);
	}

	public class YrBioReactor : INotifyPassengerEntered, INotifyPassengerExited
	{
		readonly YrBioReactorInfo info;
		readonly Cargo cargo;

		public int OccupantCount => cargo.PassengerCount;
		public int ExtraPower => cargo.PassengerCount * info.ExtraPowerPerPassenger;

		public YrBioReactor(Actor self, YrBioReactorInfo info)
		{
			this.info = info;
			cargo = self.Trait<Cargo>();
		}

		void INotifyPassengerEntered.OnPassengerEntered(Actor self, Actor passenger)
		{
			if (info.EnterSounds.Length > 0)
				Game.Sound.Play(SoundType.World, info.EnterSounds, self.World, self.CenterPosition);

			self.Owner.PlayerActor.TraitOrDefault<PowerManager>()?.UpdateActor(self);
		}

		void INotifyPassengerExited.OnPassengerExited(Actor self, Actor passenger)
		{
			self.Owner.PlayerActor.TraitOrDefault<PowerManager>()?.UpdateActor(self);
		}
	}
}
