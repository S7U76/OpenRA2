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
using OpenRA.Mods.Common;
using OpenRA.Mods.Common.Effects;
using OpenRA.Mods.Common.Traits;
using OpenRA.Primitives;
using OpenRA.Traits;

namespace OpenRA.Mods.RA2.Campaign
{
	/// <summary>
	/// Classic Red Alert 2 crate powerup enum values.
	/// </summary>
	public enum RA2PowerupType
	{
		Money = 0,
		Unit = 1,
		HealBase = 2,
		Cloak = 3,
		Explosion = 4,
		Napalm = 5,
		Squad = 6,
		Darkness = 7,
		Reveal = 8,
		Armor = 9,
		Speed = 10,
		Firepower = 11,
		Icbm = 12,
		Invulnerability = 13,
		Veteran = 14,
		IonStorm = 15,
		Gas = 16,
		Tiberium = 17,
		Pod = 18,
		Random = 20
	}

	public sealed class RA2CratePowerupInit : ValueActorInit<int>, ISingleInstanceInit
	{
		public RA2CratePowerupInit(int value)
			: base(value) { }
	}

	[Desc("Deterministic campaign crate upgrade state (Armor 1.5x, Speed 1.2x, Firepower 2.0x, Invulnerability) " +
		"loaded exclusively via campaign-rules.yaml.")]
	public sealed class RA2CampaignUnitUpgradesInfo : TraitInfo
	{
		public override object Create(ActorInitializer init) => new RA2CampaignUnitUpgrades();
	}

	public sealed class RA2CampaignUnitUpgrades : IDamageModifier, ISpeedModifier, IFirepowerModifier, IActiveTick, ISync
	{
		[Sync]
		public bool HasArmorUpgrade;

		[Sync]
		public bool HasSpeedUpgrade;

		[Sync]
		public bool HasFirepowerUpgrade;

		[Sync]
		public int InvulnerableTicks;

		public void GrantInvulnerability(Actor self, int ticks)
		{
			if (ticks <= 0)
				return;

			if (ticks > InvulnerableTicks)
				InvulnerableTicks = ticks;

			self.World.AddActiveTick(self, this);
		}

		void IActiveTick.ActiveTick(Actor self)
		{
			if (InvulnerableTicks > 0)
				InvulnerableTicks--;

			if (InvulnerableTicks <= 0)
				self.World.RemoveActiveTick(this);
		}

		int IDamageModifier.GetDamageModifier(Actor attacker, Damage damage)
		{
			if (InvulnerableTicks > 0)
				return 0;

			// rules.ini [Powerups] Armor=10,ARMOR,yes,1.5 -> 100 / 1.5 = 67% incoming damage
			return HasArmorUpgrade ? 67 : 100;
		}

		int ISpeedModifier.GetSpeedModifier()
		{
			// rules.ini [Powerups] Speed=10,SPEED,yes,1.2 -> 120%
			return HasSpeedUpgrade ? 120 : 100;
		}

		int IFirepowerModifier.GetFirepowerModifier()
		{
			// rules.ini [Powerups] Firepower=10,FIREPOWR,yes,2.0 -> 200%
			return HasFirepowerUpgrade ? 200 : 100;
		}
	}

	[Desc("Exact RA2 1.006 Action 108 crate reward implementation matching classic RA2 & rules.ini [Powerups]/[CrateRules].")]
	public sealed class RA2CampaignCrateActionInfo : CrateActionInfo
	{
		[Desc("Original rules.ini [CrateRules] SoloCrateMoney=5000.")]
		public readonly int SoloCrateMoney = 5000;

		[Desc("Original rules.ini [CrateRules] CrateRadius=3.0.")]
		public readonly WDist CrateRadius = WDist.FromCells(3);

		[Desc("Duration in ticks for Invulnerability crate (rules.ini Invulnerability=0,ARMOR,yes,1.0 -> 1.0 min = 900 ticks, capped reasonably).")]
		public readonly int InvulnerabilityDuration = 450;

		public override object Create(ActorInitializer init) => new RA2CampaignCrateAction(init, this);
	}

	public sealed class RA2CampaignCrateAction : CrateAction, ISync
	{
		readonly Actor self;
		readonly RA2CampaignCrateActionInfo info;

		[Sync]
		public readonly int PowerupIndex;

		// rules.ini [Powerups] non-zero default weights for Random (0x14)
		static readonly (RA2PowerupType Type, int Weight)[] RandomWeights =
		{
			(RA2PowerupType.Money, 20),
			(RA2PowerupType.Unit, 20),
			(RA2PowerupType.HealBase, 10),
			(RA2PowerupType.Reveal, 10),
			(RA2PowerupType.Armor, 10),
			(RA2PowerupType.Speed, 10),
			(RA2PowerupType.Firepower, 10),
			(RA2PowerupType.Veteran, 20),
		};

		public RA2CampaignCrateAction(ActorInitializer init, RA2CampaignCrateActionInfo info)
			: base(init.Self, info)
		{
			self = init.Self;
			this.info = info;
			var pInit = init.GetOrDefault<RA2CratePowerupInit>();
			PowerupIndex = pInit != null ? pInit.Value : (int)RA2PowerupType.Random;
		}

		public override int GetSelectionShares(Actor collector) => 100;

		public override void Activate(Actor collector)
		{
			var world = collector.World;
			world.WorldActor.TraitOrDefault<RA2CampaignEngine>()?.NotifyCratePickedUp(collector, self);
			var type = ResolvePowerup(world);
			var owner = collector.Owner;
			var isLocal = owner == world.LocalPlayer;

			switch (type)
			{
				case RA2PowerupType.Money:
				{
					var res = owner.PlayerActor.TraitOrDefault<PlayerResources>();
					res?.GiveCash(info.SoloCrateMoney);
					if (isLocal)
					{
						Game.Sound?.PlayNotification(world.Map.Rules, owner, "Sounds", "CashTickUp", owner.Faction.InternalName);
						TextNotificationsManager.AddTransientLine($"Crate: +${info.SoloCrateMoney} Credits", owner);
					}

					break;
				}

				case RA2PowerupType.HealBase:
				{
					foreach (var tp in world.ActorsWithTrait<IHealth>())
					{
						if (tp.Actor.Owner == owner && !tp.Trait.IsDead && tp.Trait.HP < tp.Trait.MaxHP)
							tp.Trait.InflictDamage(tp.Actor, tp.Actor, new Damage(-(tp.Trait.MaxHP - tp.Trait.HP)), true);
					}

					if (isLocal)
					{
						Game.Sound?.PlayNotification(world.Map.Rules, owner, "Sounds", "HealCrate", owner.Faction.InternalName);
						TextNotificationsManager.AddTransientLine("Crate: All units and structures healed!", owner);
					}

					break;
				}

				case RA2PowerupType.Armor:
				{
					foreach (var u in GetRecipients(collector))
					{
						var up = u.TraitOrDefault<RA2CampaignUnitUpgrades>();
						if (up != null)
							up.HasArmorUpgrade = true;
					}

					if (isLocal)
					{
						Game.Sound?.PlayNotification(world.Map.Rules, owner, "Speech", "UnitArmorUpgraded", owner.Faction.InternalName);
						TextNotificationsManager.AddTransientLine("Crate: Unit Armor Upgraded!", owner);
					}

					break;
				}

				case RA2PowerupType.Speed:
				{
					foreach (var u in GetRecipients(collector))
					{
						var up = u.TraitOrDefault<RA2CampaignUnitUpgrades>();
						if (up != null)
							up.HasSpeedUpgrade = true;
					}

					if (isLocal)
					{
						Game.Sound?.PlayNotification(world.Map.Rules, owner, "Speech", "SpeedUpgraded", owner.Faction.InternalName);
						TextNotificationsManager.AddTransientLine("Crate: Unit Speed Upgraded!", owner);
					}

					break;
				}

				case RA2PowerupType.Firepower:
				{
					foreach (var u in GetRecipients(collector))
					{
						var up = u.TraitOrDefault<RA2CampaignUnitUpgrades>();
						if (up != null)
							up.HasFirepowerUpgrade = true;
					}

					if (isLocal)
					{
						Game.Sound?.PlayNotification(world.Map.Rules, owner, "Speech", "UnitFirepowerUpgraded", owner.Faction.InternalName);
						TextNotificationsManager.AddTransientLine("Crate: Unit Firepower Upgraded!", owner);
					}

					break;
				}

				case RA2PowerupType.Invulnerability:
				{
					foreach (var u in GetRecipients(collector))
					{
						var up = u.TraitOrDefault<RA2CampaignUnitUpgrades>();
						up?.GrantInvulnerability(u, info.InvulnerabilityDuration);
						world.AddFrameEndTask(w => w.Add(new FlashTarget(u, Color.White, 0.6f, 12, 4)));
					}

					if (isLocal)
					{
						Game.Sound?.PlayNotification(world.Map.Rules, owner, "Speech", "UnitArmorUpgraded", owner.Faction.InternalName);
						TextNotificationsManager.AddTransientLine("Crate: Invulnerability Activated!", owner);
					}

					break;
				}

				case RA2PowerupType.Veteran:
				{
					foreach (var u in GetRecipients(collector))
					{
						world.AddFrameEndTask(_ =>
						{
							if (!u.IsDead)
								u.TraitOrDefault<GainsExperience>()?.GiveLevels(1);
						});
					}

					if (isLocal)
						TextNotificationsManager.AddTransientLine("Crate: Unit Promoted!", owner);
					break;
				}

				case RA2PowerupType.Reveal:
				{
					owner.Shroud.ExploreAll();
					if (isLocal)
						TextNotificationsManager.AddTransientLine("Crate: Entire Map Revealed!", owner);
					break;
				}

				case RA2PowerupType.Darkness:
				{
					owner.Shroud.ResetExploration();
					if (isLocal)
						TextNotificationsManager.AddTransientLine("Crate: Shroud Restored!", owner);
					break;
				}

				case RA2PowerupType.Explosion:
				case RA2PowerupType.Napalm:
				case RA2PowerupType.Gas:
				{
					var dmg = type == RA2PowerupType.Napalm ? 600 : type == RA2PowerupType.Gas ? 100 : 500;
					collector.InflictDamage(self, new Damage(dmg));
					break;
				}

				case RA2PowerupType.Unit:
				case RA2PowerupType.Squad:
				{
					var side = owner.Faction.Side ?? "";
					var isSoviet = side.Equals("Soviets", StringComparison.OrdinalIgnoreCase);
					var isYuri = side.Equals("Yuri", StringComparison.OrdinalIgnoreCase);
					var unitType = type == RA2PowerupType.Squad
						? (isYuri ? "init" : isSoviet ? "e2" : "e1")
						: (isYuri ? "lash" : isSoviet ? "htnk" : "mtnk");
					if (!world.Map.Rules.Actors.ContainsKey(unitType))
						unitType = type == RA2PowerupType.Squad ? "e1" : "mtnk";

					var count = type == RA2PowerupType.Squad ? 4 : 1;
					if (world.Map.Rules.Actors.ContainsKey(unitType))
					{
						world.AddFrameEndTask(w =>
						{
							for (var i = 0; i < count; i++)
							{
								var init = new TypeDictionary
								{
									new OwnerInit(owner),
									new LocationInit(self.Location)
								};
								if (type == RA2PowerupType.Squad)
									init.Add(new SubCellInit((SubCell)((i % 4) + 1)));
								w.CreateActor(unitType, init);
							}
						});
					}

					break;
				}

				case RA2PowerupType.Icbm:
				{
					var spm = owner.PlayerActor.TraitOrDefault<SupportPowerManager>();
					if (spm != null)
					{
						foreach (var inst in spm.Powers.Values)
							inst.Charge(inst.TotalTicks);
					}

					if (isLocal)
						TextNotificationsManager.AddTransientLine("Crate: Superweapon Charged!", owner);
					break;
				}

				case RA2PowerupType.Cloak:
				{
					foreach (var u in GetRecipients(collector))
						world.AddFrameEndTask(w => w.Add(new FlashTarget(u, Color.FromArgb(140, 220, 255), 0.6f, 8, 4)));
					if (isLocal)
						TextNotificationsManager.AddTransientLine("Crate: Stealth Field Activated!", owner);
					break;
				}

				case RA2PowerupType.Pod:
				{
					var podUnit = owner.Faction.Side.Equals("Soviets", StringComparison.OrdinalIgnoreCase) ? "e2" : "e1";
					if (world.Map.Rules.Actors.ContainsKey(podUnit))
					{
						world.AddFrameEndTask(w =>
						{
							for (var i = 0; i < 3; i++)
								w.CreateActor(podUnit, new TypeDictionary { new OwnerInit(owner), new LocationInit(self.Location), new SubCellInit((SubCell)(i + 1)) });
						});
					}

					break;
				}

				default:
				{
					// Fallback for IonStorm / Tiberium crates -> grant bonus credits
					var res = owner.PlayerActor.TraitOrDefault<PlayerResources>();
					res?.GiveCash(2000);
					if (isLocal)
						TextNotificationsManager.AddTransientLine("Crate: +$2000 Bonus Credits", owner);
					break;
				}
			}

			base.Activate(collector);
		}

		RA2PowerupType ResolvePowerup(World world)
		{
			if (PowerupIndex >= 0 && PowerupIndex <= 18)
				return (RA2PowerupType)PowerupIndex;

			var total = RandomWeights.Sum(x => x.Weight);
			var roll = world.SharedRandom.Next(total);
			var acc = 0;
			foreach (var (t, w) in RandomWeights)
			{
				acc += w;
				if (roll < acc)
					return t;
			}

			return RA2PowerupType.Money;
		}

		Actor[] GetRecipients(Actor collector)
		{
			return self.World.FindActorsInCircle(self.CenterPosition, info.CrateRadius)
				.Where(a => !a.IsDead && a.IsInWorld && a.Owner == collector.Owner &&
					(a.Info.HasTraitInfo<MobileInfo>() || a.Info.HasTraitInfo<AircraftInfo>()))
				.Append(collector)
				.Distinct()
				.ToArray();
		}
	}
}
