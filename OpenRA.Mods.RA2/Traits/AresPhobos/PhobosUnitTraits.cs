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
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Orders;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Traits.AresPhobos
{
	public enum PhobosAutoDeathBehavior
	{
		Kill,
		Vanish,
		Sell
	}

	[Desc("Phobos AutoDeath.* trait: kills, vanishes, or sells an actor after a delay, on ammo depletion, or on tech-tree condition.")]
	public class PhobosAutoDeathInfo : ConditionalTraitInfo
	{
		public readonly PhobosAutoDeathBehavior Behavior = PhobosAutoDeathBehavior.Kill;

		[Desc("Ticks after creation before AutoDeath triggers (AutoDeath.AfterDelay). 0 disables timer.")]
		public readonly int AfterDelay = 0;

		[Desc("Trigger AutoDeath when primary AmmoPool becomes empty (AutoDeath.OnAmmoDepletion).")]
		public readonly bool OnAmmoDepletion = false;

		[Desc("Optional animation played at actor position when vanishing (AutoDeath.VanishAnimation).")]
		public readonly string VanishAnimation = null;

		[PaletteReference]
		public readonly string VanishPalette = "effect";

		[Desc("Trigger AutoDeath if owner owns NONE of these actors (AutoDeath.TechsDontExist).")]
		public readonly string[] TechsDontExist = Array.Empty<string>();

		[Desc("Trigger AutoDeath if owner owns ANY of these actors (AutoDeath.TechsExist).")]
		public readonly string[] TechsExist = Array.Empty<string>();

		public override object Create(ActorInitializer init) => new PhobosAutoDeath(this);
	}

	public class PhobosAutoDeath : ConditionalTrait<PhobosAutoDeathInfo>, ITick, ISync
	{
		[Sync]
		int remainingTicks;

		[Sync]
		bool triggered;

		public PhobosAutoDeath(PhobosAutoDeathInfo info)
			: base(info)
		{
			remainingTicks = info.AfterDelay;
		}

		void ITick.Tick(Actor self)
		{
			if (triggered || IsTraitDisabled || self.IsDead || !self.IsInWorld)
				return;

			var shouldDie = false;
			if (Info.AfterDelay > 0 && --remainingTicks <= 0)
				shouldDie = true;

			if (!shouldDie && Info.OnAmmoDepletion)
			{
				var ammo = self.TraitOrDefault<AmmoPool>();
				if (ammo != null && ammo.CurrentAmmoCount <= 0)
					shouldDie = true;
			}

			if (!shouldDie && Info.TechsDontExist.Length > 0)
			{
				var hasAny = false;
				foreach (var t in Info.TechsDontExist)
				{
					if (self.World.Actors.Any(a => a.Owner == self.Owner && a.IsInWorld && !a.IsDead
						&& a.Info.Name.Equals(t, StringComparison.OrdinalIgnoreCase)))
					{
						hasAny = true;
						break;
					}
				}

				if (!hasAny)
					shouldDie = true;
			}

			if (!shouldDie && Info.TechsExist.Length > 0)
			{
				foreach (var t in Info.TechsExist)
				{
					if (self.World.Actors.Any(a => a.Owner == self.Owner && a.IsInWorld && !a.IsDead
						&& a.Info.Name.Equals(t, StringComparison.OrdinalIgnoreCase)))
					{
						shouldDie = true;
						break;
					}
				}
			}

			if (shouldDie)
				ExecuteDeath(self);
		}

		public void ExecuteDeath(Actor self)
		{
			if (triggered || self.IsDead)
				return;

			triggered = true;
			if (!string.IsNullOrEmpty(Info.VanishAnimation)
				&& self.World.Map.Sequences.Images.Contains(Info.VanishAnimation)
				&& self.World.Map.Sequences.HasSequence(Info.VanishAnimation, "idle"))
			{
				var pos = self.CenterPosition;
				self.World.AddFrameEndTask(w => w.Add(new SpriteEffect(pos, w, Info.VanishAnimation, "idle", Info.VanishPalette)));
			}

			switch (Info.Behavior)
			{
				case PhobosAutoDeathBehavior.Sell:
				{
					var sellable = self.TraitOrDefault<Sellable>();
					if (sellable != null)
						sellable.Sell(self);
					else
						self.World.AddFrameEndTask(w => { if (!self.IsDead) self.Dispose(); });
					break;
				}

				case PhobosAutoDeathBehavior.Vanish:
					self.World.AddFrameEndTask(w => { if (!self.IsDead) self.Dispose(); });
					break;

				case PhobosAutoDeathBehavior.Kill:
				default:
					self.Kill(self);
					break;
			}
		}
	}

	[Desc("Phobos extended Ammo reload manager supporting EmptyReload, ManualReload, and Ammo.AddOnDeploy.")]
	public class PhobosAmmoReloadInfo : PausableConditionalTraitInfo
	{
		[Desc("Name of the AmmoPool to reload.")]
		public readonly string AmmoPool = "primary";

		[Desc("Standard reload delay in ticks when partially loaded (Reload).")]
		public readonly int Delay = 50;

		[Desc("Optional longer reload delay in ticks when completely empty (EmptyReload). 0 = use Delay.")]
		public readonly int EmptyReload = 0;

		[Desc("Number of ammo rounds restored per reload tick.")]
		public readonly int Count = 1;

		[Desc("Reset reload timer when firing.")]
		public readonly bool ResetOnFire = false;

		[Desc("If true, disables passive reloading and adds a manual Deploy reload command (ManualReload=yes).")]
		public readonly bool ManualReload = false;

		[Desc("Ammo added (or removed if negative) whenever the actor deploys (Ammo.AddOnDeploy).")]
		public readonly int AddOnDeploy = 0;

		[Desc("Optional reload sound.")]
		public readonly string Sound = null;

		[CursorReference]
		public readonly string DeployCursor = "deploy";

		public override object Create(ActorInitializer init) => new PhobosAmmoReload(this);
	}

	public class PhobosAmmoReload : PausableConditionalTrait<PhobosAmmoReloadInfo>, ITick, INotifyAttack, INotifyDeployComplete, IIssueOrder, IResolveOrder, IIssueDeployOrder, ISync
	{
		public const string ManualReloadOrderName = "PhobosManualReload";

		AmmoPool ammoPool;
		IReloadAmmoModifier[] modifiers;

		[Sync]
		int remainingTicks;

		[Sync]
		bool manualReloadActive;

		public bool IsManualReloading => manualReloadActive;

		public PhobosAmmoReload(PhobosAmmoReloadInfo info)
			: base(info)
		{
		}

		protected override void Created(Actor self)
		{
			ammoPool = self.TraitsImplementing<AmmoPool>().FirstOrDefault(ap => ap.Info.Name == Info.AmmoPool)
				?? self.TraitOrDefault<AmmoPool>();
			modifiers = self.TraitsImplementing<IReloadAmmoModifier>().ToArray();
			base.Created(self);
			remainingTicks = ComputeDelay();
		}

		int ComputeDelay()
		{
			var baseDelay = ammoPool != null && ammoPool.CurrentAmmoCount <= 0 && Info.EmptyReload > 0
				? Info.EmptyReload
				: Math.Max(1, Info.Delay);
			return Math.Max(1, OpenRA.Mods.Common.Util.ApplyPercentageModifiers(baseDelay, modifiers.Select(m => m.GetReloadAmmoModifier())));
		}

		void INotifyAttack.PreparingAttack(Actor self, in Target target, Armament a, Barrel barrel) { }

		void INotifyAttack.Attacking(Actor self, in Target target, Armament a, Barrel barrel)
		{
			if (Info.ResetOnFire)
				remainingTicks = ComputeDelay();

			if (manualReloadActive)
				manualReloadActive = false;
		}

		void INotifyDeployComplete.FinishedDeploy(Actor self)
		{
			ApplyDeployAmmoDelta(self);
		}

		void INotifyDeployComplete.FinishedUndeploy(Actor self) { }

		public void ApplyDeployAmmoDelta(Actor self)
		{
			if (ammoPool == null || Info.AddOnDeploy == 0)
				return;

			if (Info.AddOnDeploy > 0)
				ammoPool.GiveAmmo(self, Info.AddOnDeploy);
			else
				ammoPool.TakeAmmo(self, -Info.AddOnDeploy);
		}

		public bool TriggerManualReload()
		{
			if (ammoPool == null || ammoPool.HasFullAmmo || IsTraitDisabled)
				return false;

			manualReloadActive = true;
			remainingTicks = ComputeDelay();
			return true;
		}

		void ITick.Tick(Actor self)
		{
			if (ammoPool == null || IsTraitDisabled || IsTraitPaused || ammoPool.HasFullAmmo)
			{
				manualReloadActive = false;
				return;
			}

			if (Info.ManualReload && !manualReloadActive)
				return;

			if (--remainingTicks <= 0)
			{
				var reloadAmt = Info.ManualReload && Info.EmptyReload > 0 && ammoPool.CurrentAmmoCount == 0
					? ammoPool.Info.Ammo
					: Math.Max(1, Info.Count);
				ammoPool.GiveAmmo(self, reloadAmt);
				if (!string.IsNullOrEmpty(Info.Sound))
					Game.Sound.PlayToPlayer(SoundType.World, self.Owner, Info.Sound, self.CenterPosition);

				if (ammoPool.HasFullAmmo)
					manualReloadActive = false;
				else
					remainingTicks = ComputeDelay();
			}
		}

		bool CanUseStandaloneDeploy => !IsTraitDisabled
			&& (Info.ManualReload || Info.AddOnDeploy != 0)
			&& ammoPool != null
			&& (!Info.ManualReload || !ammoPool.HasFullAmmo);

		IEnumerable<IOrderTargeter> IIssueOrder.Orders
		{
			get
			{
				if (Info.ManualReload && !IsTraitDisabled)
					yield return new DeployOrderTargeter(ManualReloadOrderName, 4, () => CanUseStandaloneDeploy ? Info.DeployCursor : "deploy-blocked");
			}
		}

		Order IIssueOrder.IssueOrder(Actor self, IOrderTargeter order, in Target target, bool queued)
		{
			if (order.OrderID == ManualReloadOrderName)
				return new Order(order.OrderID, self, queued);

			return null;
		}

		Order IIssueDeployOrder.IssueDeployOrder(Actor self, bool queued)
		{
			return Info.ManualReload && CanUseStandaloneDeploy
				? new Order(ManualReloadOrderName, self, queued)
				: null;
		}

		bool IIssueDeployOrder.CanIssueDeployOrder(Actor self, bool queued) => Info.ManualReload && CanUseStandaloneDeploy;

		void IResolveOrder.ResolveOrder(Actor self, Order order)
		{
			if (order.OrderString == ManualReloadOrderName)
			{
				if (Info.AddOnDeploy != 0)
					ApplyDeployAmmoDelta(self);
				if (Info.ManualReload)
					TriggerManualReload();
			}
		}
	}

	[Desc("Phobos Experience.FromPassengers and Promote.IncludePassengers trait for transports and garrisonable vehicles.")]
	public class PhobosPassengerExperienceInfo : TraitInfo
	{
		[Desc("Share experience gained by passengers while firing from inside this transport (Experience.FromPassengers).")]
		public readonly bool ExperienceFromPassengers = false;

		[Desc("Percentage of passenger XP forwarded to the transport (default 100).")]
		public readonly int PassengerExperiencePercent = 100;

		[Desc("Automatically promote passengers whenever this transport levels up (Promote.IncludePassengers).")]
		public readonly bool PromoteIncludePassengers = false;

		public override object Create(ActorInitializer init) => new PhobosPassengerExperience(init.Self, this);
	}

	public class PhobosPassengerExperience : ITick, INotifyCreated
	{
		readonly PhobosPassengerExperienceInfo info;
		readonly Dictionary<Actor, int> trackedPassengerXp = new();
		Cargo cargo;
		GainsExperience transportXp;
		int lastTransportLevel;

		public PhobosPassengerExperience(Actor self, PhobosPassengerExperienceInfo info)
		{
			this.info = info;
		}

		void INotifyCreated.Created(Actor self)
		{
			cargo = self.TraitOrDefault<Cargo>();
			transportXp = self.TraitOrDefault<GainsExperience>();
			lastTransportLevel = transportXp?.Level ?? 0;
		}

		void ITick.Tick(Actor self)
		{
			if (self.IsDead || !self.IsInWorld || cargo == null || transportXp == null)
				return;

			// 1. Experience.FromPassengers: forward incremental passenger XP gains to the transport
			if (info.ExperienceFromPassengers && cargo.PassengerCount > 0)
			{
				var alivePassengers = new HashSet<Actor>();
				foreach (var pax in cargo.Passengers)
				{
					if (pax.IsDead || pax.Disposed)
						continue;

					alivePassengers.Add(pax);
					var paxXp = pax.TraitOrDefault<GainsExperience>();
					if (paxXp == null)
						continue;

					if (trackedPassengerXp.TryGetValue(pax, out var prevXp))
					{
						var delta = paxXp.Experience - prevXp;
						if (delta > 0 && transportXp.CanGainLevel)
						{
							var shared = Math.Max(1, delta * Math.Clamp(info.PassengerExperiencePercent, 1, 500) / 100);
							transportXp.GiveExperience(shared);
						}
					}

					trackedPassengerXp[pax] = paxXp.Experience;
				}

				if (trackedPassengerXp.Count > alivePassengers.Count)
				{
					foreach (var stale in trackedPassengerXp.Keys.Where(k => !alivePassengers.Contains(k)).ToList())
						trackedPassengerXp.Remove(stale);
				}
			}

			// 2. Promote.IncludePassengers: when transport levels up, promote passengers to at least the same level
			if (info.PromoteIncludePassengers && transportXp.Level > lastTransportLevel)
			{
				var targetLevel = transportXp.Level;
				lastTransportLevel = targetLevel;
				foreach (var pax in cargo.Passengers)
				{
					if (pax.IsDead || pax.Disposed)
						continue;

					var paxXp = pax.TraitOrDefault<GainsExperience>();
					if (paxXp != null && paxXp.Level < targetLevel)
						paxXp.GiveLevels(targetLevel - paxXp.Level);
				}
			}
			else
			{
				lastTransportLevel = transportXp.Level;
			}
		}
	}
}
